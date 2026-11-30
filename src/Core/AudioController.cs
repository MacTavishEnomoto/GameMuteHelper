using System;
using System.Collections.Generic;
using GameMuteHelper.Models;
using GameMuteHelper.Storage;

namespace GameMuteHelper.Core
{
    // 声明式、自愈型音频控制器：
    // 每次监控周期直接比对「期望状态」与 Windows Core Audio 的「真实状态」——
    // 即使游戏/模拟器在后台自行取消静音、重置音量或重建音频会话，也能在下一拍自动纠正，不会卡死。
    internal sealed class AudioController
    {
        private sealed class SessionTrack
        {
            public uint Pid;
            public string AppName;
            public bool OriginalMuted;
            public float OriginalVolume;
            public bool WeMuted;
            public bool WeAttenuated;
            public bool Fading;
            public float FadeFrom;
            public float FadeTo;
            public float LastWrittenVolume = -1f;
            public DateTime FadeStartUtc;
            public DateTime FadeRetryAfterUtc;
            public bool RemoveAfterFade;
            public bool MuteAfterFade;
            public DateTime LastSeenUtc;
        }

        private sealed class OriginalSnapshot
        {
            public bool Muted;
            public float Volume;
            public bool Intervened;
            public DateTime TimeUtc;
        }

        private const int SnapshotTtlMinutes = 30;
        private const float VolumeEpsilon = 0.015f;

        private readonly Dictionary<string, SessionTrack> _tracks =
            new Dictionary<string, SessionTrack>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, OriginalSnapshot> _snapshots =
            new Dictionary<string, OriginalSnapshot>(StringComparer.OrdinalIgnoreCase);

        public int FadeMs { get; set; }
        public event Action<string> StatusMessage;

        public bool HasActiveInterventions
        {
            get
            {
                foreach (SessionTrack t in _tracks.Values)
                {
                    if (t.WeMuted || t.WeAttenuated || t.Fading) return true;
                }
                return false;
            }
        }

        public AudioController()
        {
            FadeMs = 500;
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

        private OriginalSnapshot GetOrCreateSnapshot(string appName, bool origMuted, float origVol, DateTime now)
        {
            OriginalSnapshot snap;
            if (!_snapshots.TryGetValue(appName, out snap))
            {
                snap = new OriginalSnapshot();
                _snapshots[appName] = snap;
            }
            snap.Muted = origMuted;
            snap.Volume = origVol;
            snap.TimeUtc = now;
            return snap;
        }

        // 后台期望状态对账：静音或降音量
        public void EnforceBackground(AudioSessionInfo s, string appName, AppRule rule, DateTime now,
            out bool isMuted, out int attenuatedPct)
        {
            isMuted = false;
            attenuatedPct = 0;
            if (string.IsNullOrEmpty(s.InstanceId)) return;

            SessionTrack track;
            if (!_tracks.TryGetValue(s.InstanceId, out track))
            {
                track = CreateTrackForSession(s, appName, now);
                _tracks[s.InstanceId] = track;
            }
            track.AppName = appName;
            track.LastSeenUtc = now;

            OriginalSnapshot snap = GetOrCreateSnapshot(appName, track.OriginalMuted, track.OriginalVolume, now);
            bool attenuate = AudioModes.IsAttenuate(rule.AudioMode);

            if (attenuate)
            {
                int wantPct = rule.EffectiveVolumePercent;
                // 若之前是我们静音的，先解除静音
                if (track.WeMuted && s.Muted)
                {
                    if (AudioEngine.SetMute(s.InstanceId, false)) track.WeMuted = false;
                }
                else if (!s.Muted)
                {
                    track.WeMuted = false;
                }

                // 若用户原本就手动静音了该应用，保持原样不强行取消静音
                if (track.OriginalMuted)
                {
                    isMuted = true;
                    return;
                }

                float target = Math.Min(track.OriginalVolume, wantPct / 100f);
                track.RemoveAfterFade = false;
                track.MuteAfterFade = false;

                // 关键自愈：无论之前是否已降过，只要真实音量偏离目标（例如游戏切场景重置为 100%），立刻重新拉回目标
                if (Math.Abs(s.Volume - target) >= VolumeEpsilon)
                {
                    bool alreadyFadingToTarget = track.Fading && Math.Abs(track.FadeTo - target) < VolumeEpsilon;
                    if (!alreadyFadingToTarget)
                    {
                        if (FadeMs <= 0)
                        {
                            if (AudioEngine.SetVolume(s.InstanceId, target))
                            {
                                track.LastWrittenVolume = target;
                                track.WeAttenuated = true;
                                track.Fading = false;
                                snap.Intervened = true;
                                Emit(string.Format("{0} 切至后台 · 音量已降至 {1}%", appName, wantPct));
                            }
                        }
                        else
                        {
                            track.WeAttenuated = true;
                            track.Fading = true;
                            track.FadeFrom = s.Volume;
                            track.FadeTo = target;
                            track.FadeStartUtc = now;
                            track.FadeRetryAfterUtc = DateTime.MinValue;
                            snap.Intervened = true;
                            Emit(string.Format("{0} 切至后台 · 音量渐降至 {1}%", appName, wantPct));
                        }
                    }
                }
                else
                {
                    track.WeAttenuated = true;
                    track.LastWrittenVolume = s.Volume;
                    snap.Intervened = true;
                }

                attenuatedPct = wantPct;
                isMuted = true;
            }
            else
            {
                // 完全静音模式：如果之前降过音量，先恢复音量再静音；如果游戏自己取消了静音，立刻重新静音
                if (track.WeAttenuated && Math.Abs(s.Volume - track.OriginalVolume) >= VolumeEpsilon)
                {
                    if (FadeMs <= 0)
                    {
                        if (AudioEngine.SetVolume(s.InstanceId, track.OriginalVolume))
                        {
                            track.LastWrittenVolume = track.OriginalVolume;
                            track.WeAttenuated = false;
                            track.Fading = false;
                        }
                    }
                    else if (!track.Fading || !track.MuteAfterFade)
                    {
                        track.Fading = true;
                        track.FadeFrom = s.Volume;
                        track.FadeTo = track.OriginalVolume;
                        track.FadeStartUtc = now;
                        track.FadeRetryAfterUtc = DateTime.MinValue;
                        track.RemoveAfterFade = false;
                        track.MuteAfterFade = true;
                    }
                }
                else
                {
                    track.WeAttenuated = false;
                }

                if (!track.WeAttenuated && !track.Fading)
                {
                    if (!s.Muted)
                    {
                        if (AudioEngine.SetMute(s.InstanceId, true))
                        {
                            track.WeMuted = true;
                            snap.Intervened = true;
                            Emit(appName + " 切至后台 · 已静音");
                        }
                    }
                    else
                    {
                        if (!track.OriginalMuted) track.WeMuted = true;
                        snap.Intervened = true;
                    }
                }

                isMuted = true;
            }
        }

        // 前台或关闭音频接管时的恢复对账
        public void EnforceForeground(AudioSessionInfo s, string appName, bool ruleAudioEnabled, bool appActive, DateTime now)
        {
            if (string.IsNullOrEmpty(s.InstanceId)) return;

            SessionTrack track;
            if (!_tracks.TryGetValue(s.InstanceId, out track))
            {
                // 仅在开启音频接管、确实在前台、且本程序此前干预过该应用时，清理重启残留状态
                if (ruleAudioEnabled && appActive)
                {
                    OriginalSnapshot snap;
                    if (_snapshots.TryGetValue(appName, out snap)
                        && snap.Intervened
                        && (now - snap.TimeUtc).TotalMinutes <= SnapshotTtlMinutes)
                    {
                        bool needUnmute = s.Muted && !snap.Muted;
                        bool needVol = s.Volume + VolumeEpsilon < snap.Volume;
                        if (needUnmute || needVol)
                        {
                            bool ok1 = !needUnmute || AudioEngine.SetMute(s.InstanceId, snap.Muted);
                            bool ok2 = !needVol || AudioEngine.SetVolume(s.InstanceId, snap.Volume);
                            if (ok1 && ok2)
                            {
                                snap.Intervened = false;
                                AppLogger.Log(string.Format("Cleared leftover audio on foreground: {0} pid={1} -> vol={2:0.00}",
                                    appName, s.Pid, snap.Volume), "INFO");
                            }
                        }
                    }
                }
                return;
            }

            track.LastSeenUtc = now;
            track.MuteAfterFade = false;

            // 先解除静音（若有）
            bool muteOk = true;
            if ((track.WeMuted || s.Muted) && !track.OriginalMuted)
            {
                if (AudioEngine.SetMute(s.InstanceId, false)) track.WeMuted = false;
                else muteOk = false;
            }

            // 再恢复音量（若有偏差）
            bool volNeedsRestore = Math.Abs(s.Volume - track.OriginalVolume) >= VolumeEpsilon;
            if (track.WeAttenuated || volNeedsRestore)
            {
                if (FadeMs <= 0 || !volNeedsRestore)
                {
                    if (!volNeedsRestore || AudioEngine.SetVolume(s.InstanceId, track.OriginalVolume))
                    {
                        track.WeAttenuated = false;
                        track.Fading = false;
                        track.LastWrittenVolume = track.OriginalVolume;
                    }
                    else
                    {
                        return; // 下拍重试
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
                OriginalSnapshot snap;
                if (_snapshots.TryGetValue(appName, out snap)) snap.Intervened = false;
                Emit(appName + " 切回前台 · 已恢复音量");
            }
        }

        // 高频渐变步进（50ms 调用一次，无渐变时零开销）
        public void StepFades()
        {
            if (_tracks.Count == 0) return;

            DateTime now = DateTime.UtcNow;
            List<KeyValuePair<string, SessionTrack>> fading = null;
            foreach (KeyValuePair<string, SessionTrack> kv in _tracks)
            {
                if (kv.Value.Fading)
                {
                    if (fading == null) fading = new List<KeyValuePair<string, SessionTrack>>();
                    fading.Add(kv);
                }
            }
            if (fading == null) return;

            int dur = FadeMs > 0 ? FadeMs : 1;
            for (int i = 0; i < fading.Count; i++)
            {
                string id = fading[i].Key;
                SessionTrack t = fading[i].Value;
                if (now < t.FadeRetryAfterUtc) continue;

                double progress = (now - t.FadeStartUtc).TotalMilliseconds / dur;
                if (progress > 1.0) progress = 1.0;
                float level = progress >= 1.0 ? t.FadeTo : (t.FadeFrom + (t.FadeTo - t.FadeFrom) * (float)progress);

                if (AudioEngine.SetVolume(id, level))
                {
                    t.LastWrittenVolume = level;
                }
                else
                {
                    t.FadeFrom = t.LastWrittenVolume >= 0f ? t.LastWrittenVolume : t.FadeFrom;
                    t.FadeStartUtc = now;
                    t.FadeRetryAfterUtc = now.AddMilliseconds(500);
                    continue;
                }

                if (progress >= 1.0)
                {
                    t.Fading = false;
                    t.FadeFrom = t.FadeTo;
                    FinishFade(id, t);
                }
            }
        }

        private void FinishFade(string id, SessionTrack t)
        {
            if (t.RemoveAfterFade)
            {
                t.WeAttenuated = false;
                bool ok = !t.WeMuted || AudioEngine.SetMute(id, t.OriginalMuted);
                if (ok)
                {
                    t.WeMuted = false;
                    _tracks.Remove(id);
                    OriginalSnapshot snap;
                    if (!string.IsNullOrEmpty(t.AppName) && _snapshots.TryGetValue(t.AppName, out snap))
                        snap.Intervened = false;
                    Emit((string.IsNullOrEmpty(t.AppName) ? "应用" : t.AppName) + " · 音量已恢复");
                }
            }
            else if (t.MuteAfterFade)
            {
                t.WeAttenuated = false;
                t.MuteAfterFade = false;
                if (!t.OriginalMuted && AudioEngine.SetMute(id, true))
                {
                    t.WeMuted = true;
                    Emit((string.IsNullOrEmpty(t.AppName) ? "应用" : t.AppName) + " 切至后台 · 已静音");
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
                bool ok = true;
                if (t.WeAttenuated)
                {
                    if (AudioEngine.SetVolume(kv.Key, t.OriginalVolume)) t.WeAttenuated = false;
                    else ok = false;
                }
                if (t.WeMuted)
                {
                    if (AudioEngine.SetMute(kv.Key, t.OriginalMuted)) t.WeMuted = false;
                    else ok = false;
                }
                if (ok) done.Add(kv.Key);
            }
            for (int i = 0; i < done.Count; i++) _tracks.Remove(done[i]);
            OriginalSnapshot snap;
            if (_snapshots.TryGetValue(appName, out snap)) snap.Intervened = false;
        }

        public void RestoreAllImmediate(bool clearFailed)
        {
            List<string> done = new List<string>();
            foreach (KeyValuePair<string, SessionTrack> kv in _tracks)
            {
                SessionTrack t = kv.Value;
                t.Fading = false;
                if (t.WeAttenuated && AudioEngine.SetVolume(kv.Key, t.OriginalVolume)) t.WeAttenuated = false;
                if (t.WeMuted && AudioEngine.SetMute(kv.Key, t.OriginalMuted)) t.WeMuted = false;
                if (!t.WeAttenuated && !t.WeMuted) done.Add(kv.Key);
            }
            for (int i = 0; i < done.Count; i++) _tracks.Remove(done[i]);
            if (clearFailed) _tracks.Clear();
            foreach (OriginalSnapshot snap in _snapshots.Values) snap.Intervened = false;
        }

        public void CleanupExpired(HashSet<string> aliveSessionIds, HashSet<int> livePids, DateTime now)
        {
            DateTime staleCutoff = now.AddSeconds(-20);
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
                if (t.WeAttenuated) AudioEngine.SetVolume(id, t.OriginalVolume);
                if (t.WeMuted) AudioEngine.SetMute(id, t.OriginalMuted);
                _tracks.Remove(id);
            }
        }

        private SessionTrack CreateTrackForSession(AudioSessionInfo s, string appName, DateTime now)
        {
            SessionTrack track = new SessionTrack
            {
                Pid = s.Pid,
                AppName = appName,
                OriginalMuted = s.Muted,
                OriginalVolume = s.Volume,
                LastSeenUtc = now
            };

            SessionTrack legacy = FindLiveTrackByPid(s.Pid, now);
            if (legacy != null)
            {
                track.OriginalMuted = legacy.OriginalMuted;
                track.OriginalVolume = legacy.OriginalVolume;
                if (legacy.WeMuted && s.Muted) track.WeMuted = true;
                if (s.Volume + VolumeEpsilon < track.OriginalVolume) track.WeAttenuated = true;
                return track;
            }

            OriginalSnapshot snap;
            if (_snapshots.TryGetValue(appName, out snap)
                && snap.Intervened
                && (now - snap.TimeUtc).TotalMinutes <= SnapshotTtlMinutes)
            {
                bool suspicious = (s.Muted && !snap.Muted) || (s.Volume + VolumeEpsilon < snap.Volume);
                if (suspicious)
                {
                    track.OriginalMuted = snap.Muted;
                    track.OriginalVolume = snap.Volume;
                    if (s.Muted && !track.OriginalMuted) track.WeMuted = true;
                    if (s.Volume + VolumeEpsilon < track.OriginalVolume) track.WeAttenuated = true;
                }
            }

            return track;
        }
    }
}
