using System;
using System.Collections.Generic;
using GameMuteHelper.Models;

namespace GameMuteHelper.Core
{
    // 极简确定性音频控制器（零猜测、永不卡死）：
    // - 开启降音量后：前台一律目标 100%（并取消静音），后台一律目标设定百分比（1%–90%，并取消静音）；
    // - 暂停/移除/关闭开关/退出时：立即将干预过的会话恢复到 100%；
    // - 仅由 MonitorEngine 的单一 MTA 线程调用，无锁无竞态。
    internal sealed class AudioController
    {
        private sealed class FadeTrack
        {
            public string DeviceId;
            public string InstanceId;
            public uint Pid;
            public string AppName;
            public bool TouchedByUs;
            public bool Fading;
            public float FadeFrom;
            public float FadeTo;
            public float LastWritten = -1f;
            public DateTime FadeStartUtc;
            public DateTime RetryAfterUtc;
            public DateTime LastSeenUtc;
        }

        private const float VolumeEpsilon = 0.015f;

        private readonly Dictionary<string, FadeTrack> _tracks =
            new Dictionary<string, FadeTrack>(StringComparer.OrdinalIgnoreCase);

        public int FadeMs { get; set; }
        public event Action<string> StatusMessage;

        public bool HasActiveInterventions
        {
            get
            {
                foreach (FadeTrack t in _tracks.Values)
                {
                    if (t.TouchedByUs && (t.Fading || (t.LastWritten >= 0f && t.LastWritten < 0.985f)))
                        return true;
                }
                return false;
            }
        }

        public bool HasActiveFades
        {
            get
            {
                foreach (FadeTrack t in _tracks.Values)
                {
                    if (t.Fading) return true;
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

        // 后台目标：设定百分比（1%–90%）
        public bool EnforceBackground(AudioSessionInfo s, string appName, AppRule rule, DateTime now, out int appliedPct)
        {
            appliedPct = 0;
            int wantPct = rule.EffectiveVolumePercent;
            float target = wantPct / 100f;
            bool ok = DriveToTarget(s, appName, target, now,
                string.Format("{0} 切至后台 · 音量降至 {1}%", appName, wantPct));
            if (ok) appliedPct = wantPct;
            return ok;
        }

        // 前台目标：开启降音量规则时一律 100%；关闭规则时仅把我们动过的会话恢复到 100%
        public void EnforceForeground(AudioSessionInfo s, string appName, bool ruleAudioEnabled, DateTime now)
        {
            if (string.IsNullOrEmpty(s.InstanceId)) return;
            if (!ruleAudioEnabled && !_tracks.ContainsKey(s.InstanceId)) return;

            DriveToTarget(s, appName, 1.0f, now, appName + " 切回前台 · 音量恢复 100%");

            FadeTrack t;
            if (!ruleAudioEnabled && _tracks.TryGetValue(s.InstanceId, out t) && !t.Fading && t.LastWritten >= 0.985f)
            {
                _tracks.Remove(s.InstanceId);
            }
        }

        private bool DriveToTarget(AudioSessionInfo s, string appName, float target, DateTime now, string statusMsg)
        {
            if (string.IsNullOrEmpty(s.InstanceId)) return false;

            FadeTrack track;
            if (!_tracks.TryGetValue(s.InstanceId, out track))
            {
                track = new FadeTrack
                {
                    DeviceId = s.DeviceId,
                    InstanceId = s.InstanceId,
                    Pid = s.Pid,
                    AppName = appName,
                    LastSeenUtc = now
                };
                _tracks[s.InstanceId] = track;
            }
            track.DeviceId = s.DeviceId;
            track.AppName = appName;
            track.LastSeenUtc = now;

            // 统一取消静音，确保纯靠音量百分比生效（1% 即接近静音，前台 100% 必有声音）
            if (s.Muted)
            {
                AudioEngine.SetMute(s.DeviceId, s.InstanceId, false);
            }

            if (Math.Abs(s.Volume - target) < VolumeEpsilon)
            {
                track.Fading = false;
                track.LastWritten = s.Volume;
                if (target < 0.985f) track.TouchedByUs = true;
                else track.TouchedByUs = false;
                return true;
            }

            bool alreadyFadingToTarget = track.Fading && Math.Abs(track.FadeTo - target) < VolumeEpsilon;
            if (!alreadyFadingToTarget)
            {
                if (FadeMs <= 0)
                {
                    if (AudioEngine.SetVolume(s.DeviceId, s.InstanceId, target))
                    {
                        track.Fading = false;
                        track.LastWritten = target;
                        track.TouchedByUs = (target < 0.985f);
                        Emit(statusMsg);
                        return true;
                    }
                    return false;
                }
                else
                {
                    float firstStep = s.Volume + (target - s.Volume) * Math.Min(1f, 50f / FadeMs);
                    if (AudioEngine.SetVolume(s.DeviceId, s.InstanceId, firstStep))
                    {
                        track.TouchedByUs = true;
                        track.Fading = true;
                        track.FadeFrom = s.Volume;
                        track.FadeTo = target;
                        track.LastWritten = firstStep;
                        track.FadeStartUtc = now;
                        track.RetryAfterUtc = DateTime.MinValue;
                        Emit(statusMsg);
                        return true;
                    }
                    return false;
                }
            }

            return track.LastWritten >= 0f && now >= track.RetryAfterUtc;
        }

        // 高频渐变步进（由 MonitorEngine 线程每 35ms 推进）
        public void StepFades()
        {
            if (_tracks.Count == 0) return;

            DateTime now = DateTime.UtcNow;
            List<FadeTrack> fading = null;
            foreach (FadeTrack t in _tracks.Values)
            {
                if (t.Fading)
                {
                    if (fading == null) fading = new List<FadeTrack>();
                    fading.Add(t);
                }
            }
            if (fading == null) return;

            int dur = FadeMs > 0 ? FadeMs : 1;
            for (int i = 0; i < fading.Count; i++)
            {
                FadeTrack t = fading[i];
                if (now < t.RetryAfterUtc) continue;

                double progress = (now - t.FadeStartUtc).TotalMilliseconds / dur;
                if (progress > 1.0) progress = 1.0;
                float level = progress >= 1.0 ? t.FadeTo : (t.FadeFrom + (t.FadeTo - t.FadeFrom) * (float)progress);

                if (AudioEngine.SetVolume(t.DeviceId, t.InstanceId, level))
                {
                    t.LastWritten = level;
                }
                else
                {
                    t.FadeFrom = t.LastWritten >= 0f ? t.LastWritten : t.FadeFrom;
                    t.FadeStartUtc = now;
                    t.RetryAfterUtc = now.AddMilliseconds(400);
                    continue;
                }

                if (progress >= 1.0)
                {
                    t.Fading = false;
                    t.FadeFrom = t.FadeTo;
                    if (t.FadeTo >= 0.985f)
                    {
                        t.TouchedByUs = false;
                        _tracks.Remove(t.InstanceId);
                    }
                }
            }
        }

        public void RestoreImmediateForApp(string appName)
        {
            List<string> done = new List<string>();
            foreach (KeyValuePair<string, FadeTrack> kv in _tracks)
            {
                FadeTrack t = kv.Value;
                if (!string.Equals(t.AppName, appName, StringComparison.OrdinalIgnoreCase)) continue;
                t.Fading = false;
                if (AudioEngine.SetVolume(t.DeviceId, t.InstanceId, 1.0f))
                {
                    t.TouchedByUs = false;
                    t.LastWritten = 1.0f;
                    done.Add(kv.Key);
                }
            }
            for (int i = 0; i < done.Count; i++) _tracks.Remove(done[i]);
        }

        public void RestoreAllImmediate(bool clearAll)
        {
            List<string> done = new List<string>();
            foreach (KeyValuePair<string, FadeTrack> kv in _tracks)
            {
                FadeTrack t = kv.Value;
                t.Fading = false;
                if (AudioEngine.SetVolume(t.DeviceId, t.InstanceId, 1.0f))
                {
                    t.TouchedByUs = false;
                    t.LastWritten = 1.0f;
                    done.Add(kv.Key);
                }
            }
            for (int i = 0; i < done.Count; i++) _tracks.Remove(done[i]);
            if (clearAll) _tracks.Clear();
        }

        public void CleanupExpired(HashSet<string> aliveSessionIds, HashSet<int> livePids, DateTime now)
        {
            DateTime staleCutoff = now.AddSeconds(-15);
            List<string> expired = null;
            foreach (KeyValuePair<string, FadeTrack> kv in _tracks)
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
                FadeTrack t = _tracks[id];
                t.Fading = false;
                if (t.TouchedByUs) AudioEngine.SetVolume(t.DeviceId, t.InstanceId, 1.0f);
                _tracks.Remove(id);
            }
        }
    }
}
