using System;
using System.Collections.Generic;
using GameMuteHelper.Models;
using GameMuteHelper.Storage;

namespace GameMuteHelper.Core
{
    // 单线程声明式自愈音频控制器（仅在 MonitorEngine 线程中运行，无锁、无竞态）：
    // - 每次对账直接比对 Windows Core Audio 真实音量与期望音量；游戏切场景重置音量时自动纠偏。
    // - 持久化未恢复应用的真实原音量（recovery.json），即使本程序强杀/重启后先开游戏再开本程序，也能恢复真实原音量。
    // - 诚实汇报状态：仅当音量实际已降低或成功写入渐变时才上报生效百分比，不向 UI 谎报状态。
    internal sealed class AudioController
    {
        private sealed class SessionTrack
        {
            public string DeviceId;
            public string InstanceId;
            public uint Pid;
            public string AppName;
            public bool OriginalMuted;
            public float OriginalVolume;
            public bool WeAttenuated;
            public bool Fading;
            public float FadeFrom;
            public float FadeTo;
            public float LastWrittenVolume = -1f;
            public DateTime FadeStartUtc;
            public DateTime FadeRetryAfterUtc;
            public bool RemoveAfterFade;
            public DateTime LastSeenUtc;
        }

        private const float VolumeEpsilon = 0.015f;

        private readonly Dictionary<string, SessionTrack> _tracks =
            new Dictionary<string, SessionTrack>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, RecoveryEntry> _recovery;

        public int FadeMs { get; set; }
        public event Action<string> StatusMessage;

        public bool HasActiveInterventions
        {
            get
            {
                foreach (SessionTrack t in _tracks.Values)
                {
                    if (t.WeAttenuated || t.Fading) return true;
                }
                return false;
            }
        }

        public bool HasActiveFades
        {
            get
            {
                foreach (SessionTrack t in _tracks.Values)
                {
                    if (t.Fading) return true;
                }
                return false;
            }
        }

        public AudioController()
        {
            FadeMs = 500;
            _recovery = RecoveryStore.Load();
        }

        private void Emit(string msg)
        {
            if (StatusMessage != null && !string.IsNullOrEmpty(msg)) StatusMessage(msg);
        }

        private SessionTrack FindLiveTrackByPid(uint pid, DateTime now)
        {
            if (pid == 0) return null;
            foreach (SessionTrack t in _tracks.Values)
            {
                if (t.Pid == pid && (now - t.LastSeenUtc).TotalSeconds <= 5.0) return t;
            }
            return null;
        }

        private void MarkRecoveryPending(string appName, float origVol, bool origMuted)
        {
            if (string.IsNullOrEmpty(appName)) return;
            RecoveryEntry existing;
            if (_recovery.TryGetValue(appName, out existing)
                && Math.Abs(existing.OriginalVolume - origVol) < 0.01f
                && existing.OriginalMuted == origMuted)
            {
                return;
            }
            _recovery[appName] = new RecoveryEntry
            {
                AppName = appName,
                OriginalVolume = origVol,
                OriginalMuted = origMuted,
                SavedUtcTicks = DateTime.UtcNow.Ticks
            };
            RecoveryStore.Save(_recovery);
        }

        private void ClearRecoveryIfNoActiveTrack(string appName)
        {
            if (string.IsNullOrEmpty(appName) || !_recovery.ContainsKey(appName)) return;
            foreach (SessionTrack t in _tracks.Values)
            {
                if (string.Equals(t.AppName, appName, StringComparison.OrdinalIgnoreCase) && (t.WeAttenuated || t.Fading))
                    return;
            }
            _recovery.Remove(appName);
            RecoveryStore.Save(_recovery);
        }

        // 后台降音量对账：返回当前是否已实际生效（诚实反馈，不谎报）
        public bool EnforceBackground(AudioSessionInfo s, string appName, AppRule rule, DateTime now, out int appliedPct)
        {
            appliedPct = 0;
            if (string.IsNullOrEmpty(s.InstanceId)) return false;

            SessionTrack track;
            if (!_tracks.TryGetValue(s.InstanceId, out track))
            {
                track = CreateTrackForSession(s, appName, now);
                _tracks[s.InstanceId] = track;
            }
            track.DeviceId = s.DeviceId;
            track.AppName = appName;
            track.LastSeenUtc = now;

            // 若用户手动在音量合成器里静音了该程序，保持原状不覆盖
            if (track.OriginalMuted && s.Muted)
            {
                return false;
            }

            int wantPct = rule.EffectiveVolumePercent;
            float target = Math.Min(track.OriginalVolume, wantPct / 100f);
            track.RemoveAfterFade = false;

            if (Math.Abs(s.Volume - target) < VolumeEpsilon)
            {
                track.WeAttenuated = true;
                track.Fading = false;
                track.LastWrittenVolume = s.Volume;
                MarkRecoveryPending(appName, track.OriginalVolume, track.OriginalMuted);
                appliedPct = wantPct;
                return true;
            }

            bool alreadyFadingToTarget = track.Fading && Math.Abs(track.FadeTo - target) < VolumeEpsilon;
            if (!alreadyFadingToTarget)
            {
                if (FadeMs <= 0)
                {
                    if (AudioEngine.SetVolume(s.DeviceId, s.InstanceId, target))
                    {
                        track.LastWrittenVolume = target;
                        track.WeAttenuated = true;
                        track.Fading = false;
                        MarkRecoveryPending(appName, track.OriginalVolume, track.OriginalMuted);
                        Emit(string.Format("{0} 切至后台 · 音量已降至 {1}%", appName, wantPct));
                        appliedPct = wantPct;
                        return true;
                    }
                    return false;
                }
                else
                {
                    // 立即先写第一帧渐变步进，确认 COM 可写后再进入渐变态
                    float firstStep = s.Volume + (target - s.Volume) * Math.Min(1f, 50f / FadeMs);
                    if (AudioEngine.SetVolume(s.DeviceId, s.InstanceId, firstStep))
                    {
                        track.WeAttenuated = true;
                        track.Fading = true;
                        track.FadeFrom = s.Volume;
                        track.FadeTo = target;
                        track.LastWrittenVolume = firstStep;
                        track.FadeStartUtc = now;
                        track.FadeRetryAfterUtc = DateTime.MinValue;
                        MarkRecoveryPending(appName, track.OriginalVolume, track.OriginalMuted);
                        Emit(string.Format("{0} 切至后台 · 音量渐降至 {1}%", appName, wantPct));
                        appliedPct = wantPct;
                        return true;
                    }
                    return false;
                }
            }

            // 已在渐变中：仅当最近一次写入未失败时才汇报生效
            if (track.LastWrittenVolume >= 0f && now >= track.FadeRetryAfterUtc)
            {
                appliedPct = wantPct;
                return true;
            }
            return false;
        }

        // 前台或关闭降音量开关时的恢复对账
        public void EnforceForeground(AudioSessionInfo s, string appName, bool ruleAudioEnabled, bool appActive, DateTime now)
        {
            if (string.IsNullOrEmpty(s.InstanceId)) return;

            SessionTrack track;
            if (!_tracks.TryGetValue(s.InstanceId, out track))
            {
                // 崩溃/重启后残留清理：如果 recovery.json 记录了上次未恢复的原音量，且当前程序在前台，自动恢复一次
                RecoveryEntry rec;
                if (ruleAudioEnabled && appActive && _recovery.TryGetValue(appName, out rec))
                {
                    bool needUnmute = s.Muted && !rec.OriginalMuted;
                    bool needVol = s.Volume + VolumeEpsilon < rec.OriginalVolume;
                    if (needUnmute || needVol)
                    {
                        bool ok1 = !needUnmute || AudioEngine.SetMute(s.DeviceId, s.InstanceId, rec.OriginalMuted);
                        bool ok2 = !needVol || AudioEngine.SetVolume(s.DeviceId, s.InstanceId, rec.OriginalVolume);
                        if (ok1 && ok2)
                        {
                            _recovery.Remove(appName);
                            RecoveryStore.Save(_recovery);
                            AppLogger.Log(string.Format("Recovered leftover audio on foreground: {0} pid={1} -> vol={2:0.00}",
                                appName, s.Pid, rec.OriginalVolume), "INFO");
                            Emit(appName + " · 已自动恢复上次残留音量");
                        }
                    }
                    else
                    {
                        _recovery.Remove(appName);
                        RecoveryStore.Save(_recovery);
                    }
                }
                return;
            }

            track.DeviceId = s.DeviceId;
            track.LastSeenUtc = now;

            // 若意外被静音且原值非静音，先解除
            bool muteOk = true;
            if (s.Muted && !track.OriginalMuted)
            {
                muteOk = AudioEngine.SetMute(s.DeviceId, s.InstanceId, false);
            }

            bool volNeedsRestore = Math.Abs(s.Volume - track.OriginalVolume) >= VolumeEpsilon;
            if (track.WeAttenuated || volNeedsRestore)
            {
                if (FadeMs <= 0 || !volNeedsRestore)
                {
                    if (!volNeedsRestore || AudioEngine.SetVolume(s.DeviceId, s.InstanceId, track.OriginalVolume))
                    {
                        track.WeAttenuated = false;
                        track.Fading = false;
                        track.LastWrittenVolume = track.OriginalVolume;
                    }
                    else
                    {
                        return;
                    }
                }
                else
                {
                    bool alreadyFadingUp = track.Fading && track.RemoveAfterFade
                        && Math.Abs(track.FadeTo - track.OriginalVolume) < VolumeEpsilon;
                    if (!alreadyFadingUp)
                    {
                        track.Fading = true;
                        track.FadeFrom = s.Volume;
                        track.FadeTo = track.OriginalVolume;
                        track.FadeStartUtc = now;
                        track.FadeRetryAfterUtc = DateTime.MinValue;
                        track.RemoveAfterFade = true;
                        Emit(appName + " 切回前台 · 音量恢复中");
                    }
                    return;
                }
            }

            if (muteOk)
            {
                _tracks.Remove(s.InstanceId);
                ClearRecoveryIfNoActiveTrack(appName);
                Emit(appName + " 切回前台 · 已恢复音量");
            }
        }

        // 高频渐变步进（由 MonitorEngine 线程在有活跃渐变时每 35ms 推进）
        public void StepFades()
        {
            if (_tracks.Count == 0) return;

            DateTime now = DateTime.UtcNow;
            List<SessionTrack> fading = null;
            foreach (SessionTrack t in _tracks.Values)
            {
                if (t.Fading)
                {
                    if (fading == null) fading = new List<SessionTrack>();
                    fading.Add(t);
                }
            }
            if (fading == null) return;

            int dur = FadeMs > 0 ? FadeMs : 1;
            for (int i = 0; i < fading.Count; i++)
            {
                SessionTrack t = fading[i];
                if (now < t.FadeRetryAfterUtc) continue;

                double progress = (now - t.FadeStartUtc).TotalMilliseconds / dur;
                if (progress > 1.0) progress = 1.0;
                float level = progress >= 1.0 ? t.FadeTo : (t.FadeFrom + (t.FadeTo - t.FadeFrom) * (float)progress);

                if (AudioEngine.SetVolume(t.DeviceId, t.InstanceId, level))
                {
                    t.LastWrittenVolume = level;
                }
                else
                {
                    t.FadeFrom = t.LastWrittenVolume >= 0f ? t.LastWrittenVolume : t.FadeFrom;
                    t.FadeStartUtc = now;
                    t.FadeRetryAfterUtc = now.AddMilliseconds(400);
                    continue;
                }

                if (progress >= 1.0)
                {
                    t.Fading = false;
                    t.FadeFrom = t.FadeTo;
                    if (t.RemoveAfterFade)
                    {
                        t.WeAttenuated = false;
                        _tracks.Remove(t.InstanceId);
                        ClearRecoveryIfNoActiveTrack(t.AppName);
                        Emit((string.IsNullOrEmpty(t.AppName) ? "应用" : t.AppName) + " · 音量已恢复");
                    }
                }
            }
        }

        public void RestoreImmediateForApp(string appName)
        {
            List<string> done = new List<string>();
            foreach (KeyValuePair<string, SessionTrack> kv in _tracks)
            {
                SessionTrack t = kv.Value;
                if (!string.Equals(t.AppName, appName, StringComparison.OrdinalIgnoreCase)) continue;
                t.Fading = false;
                if (!t.WeAttenuated || AudioEngine.SetVolume(t.DeviceId, t.InstanceId, t.OriginalVolume))
                {
                    t.WeAttenuated = false;
                    done.Add(kv.Key);
                }
            }
            for (int i = 0; i < done.Count; i++) _tracks.Remove(done[i]);
            ClearRecoveryIfNoActiveTrack(appName);
        }

        public void RestoreAllImmediate(bool clearAll)
        {
            List<string> done = new List<string>();
            foreach (KeyValuePair<string, SessionTrack> kv in _tracks)
            {
                SessionTrack t = kv.Value;
                t.Fading = false;
                if (!t.WeAttenuated || AudioEngine.SetVolume(t.DeviceId, t.InstanceId, t.OriginalVolume))
                {
                    t.WeAttenuated = false;
                    done.Add(kv.Key);
                }
            }
            for (int i = 0; i < done.Count; i++) _tracks.Remove(done[i]);
            if (clearAll) _tracks.Clear();
            if (_tracks.Count == 0 && _recovery.Count > 0)
            {
                _recovery.Clear();
                RecoveryStore.Save(_recovery);
            }
        }

        public void CleanupExpired(HashSet<string> aliveSessionIds, HashSet<int> livePids, DateTime now)
        {
            DateTime staleCutoff = now.AddSeconds(-15);
            List<string> expired = null;
            foreach (KeyValuePair<string, SessionTrack> kv in _tracks)
            {
                if (aliveSessionIds.Contains(kv.Key)) continue;
                bool pidDead = kv.Value.Pid > 0 && !livePids.Contains((int)kv.Value.Pid);
                if (pidDead || kv.Value.LastSeenUtc < staleCutoff)
                {
                    if (expired == null) expired = new List<string>();
                    expired.Add(kv.Key);
                }
            }
            if (expired == null) return;
            for (int i = 0; i < expired.Count; i++)
            {
                string id = expired[i];
                SessionTrack t = _tracks[id];
                t.Fading = false;
                if (t.WeAttenuated) AudioEngine.SetVolume(t.DeviceId, t.InstanceId, t.OriginalVolume);
                _tracks.Remove(id);
            }
        }

        private SessionTrack CreateTrackForSession(AudioSessionInfo s, string appName, DateTime now)
        {
            SessionTrack track = new SessionTrack
            {
                DeviceId = s.DeviceId,
                InstanceId = s.InstanceId,
                Pid = s.Pid,
                AppName = appName,
                OriginalMuted = s.Muted,
                OriginalVolume = s.Volume,
                LastSeenUtc = now
            };

            // 1. 同 PID 短暂重建音频会话：继承原值
            SessionTrack legacy = FindLiveTrackByPid(s.Pid, now);
            if (legacy != null)
            {
                track.OriginalMuted = legacy.OriginalMuted;
                track.OriginalVolume = legacy.OriginalVolume;
                if (s.Volume + VolumeEpsilon < track.OriginalVolume) track.WeAttenuated = true;
                return track;
            }

            // 2. 持久化崩溃恢复记录：即使本程序重启后再打开，也能还原真实原音量
            RecoveryEntry rec;
            if (_recovery.TryGetValue(appName, out rec))
            {
                if (s.Volume + VolumeEpsilon < rec.OriginalVolume)
                {
                    track.OriginalMuted = rec.OriginalMuted;
                    track.OriginalVolume = rec.OriginalVolume;
                    track.WeAttenuated = true;
                }
            }

            return track;
        }
    }
}
