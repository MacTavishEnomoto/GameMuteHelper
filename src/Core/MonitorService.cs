using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using GameMuteHelper.Models;
using GameMuteHelper.Storage;
using GameMuteHelper.Win32;

namespace GameMuteHelper.Core
{
    // 与 UI 完全解耦的监控协调器：负责配置规则管理、进程/音频对账、CPU/挂起限流调度
    internal sealed class MonitorService
    {
        private readonly AudioController _audio = new AudioController();
        private readonly Dictionary<string, AppRule> _rules =
            new Dictionary<string, AppRule>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<int, int> _cpuApplied = new Dictionary<int, int>();
        private readonly HashSet<string> _suspendWarned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _fallbackFromSuspend = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, DateTime> _inactiveSince =
            new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, AppStatusBadge> _liveState =
            new Dictionary<string, AppStatusBadge>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _liveProcessNames =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private ConfigData _config;
        private bool _paused;

        public event Action<string> StatusMessage;

        public ConfigData Config { get { return _config; } }
        public bool IsPaused { get { return _paused; } }
        public int RuleCount { get { return _rules.Count; } }

        public bool IsThrottling
        {
            get
            {
                return _audio.HasActiveInterventions
                    || _cpuApplied.Count > 0
                    || ProcessSuspender.HasActiveWorkers();
            }
        }

        public MonitorService()
        {
            _audio.StatusMessage += Emit;
            LoadConfig();
        }

        private void Emit(string msg)
        {
            if (StatusMessage != null && !string.IsNullOrEmpty(msg)) StatusMessage(msg);
        }

        public void LoadConfig()
        {
            _config = ConfigStore.Load();
            _rules.Clear();
            for (int i = 0; i < _config.Apps.Count; i++)
            {
                AppRule r = _config.Apps[i];
                if (!string.IsNullOrEmpty(r.Name)) _rules[r.Name] = r;
            }
            _audio.FadeMs = _config.FadeMs;
        }

        public void SaveConfig()
        {
            _config.Apps = _rules.Values.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();
            ConfigStore.Save(_config);
        }

        public bool HasRule(string procName)
        {
            return !string.IsNullOrEmpty(procName) && _rules.ContainsKey(procName);
        }

        public AppRule GetRule(string procName)
        {
            AppRule r;
            return (!string.IsNullOrEmpty(procName) && _rules.TryGetValue(procName, out r)) ? r : null;
        }

        public List<string> GetManagedNamesSorted()
        {
            return _rules.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public bool AddRule(string procName)
        {
            if (string.IsNullOrEmpty(procName) || _rules.ContainsKey(procName)) return false;
            _rules[procName] = new AppRule { Name = procName, Mute = true, LimitFps = false, Fps = 5 };
            SaveConfig();
            return true;
        }

        public bool RemoveRule(string procName)
        {
            if (!_rules.ContainsKey(procName)) return false;
            _rules.Remove(procName);
            _audio.RestoreImmediateForApp(procName);
            RestoreLimitsForProcess(procName);
            _inactiveSince.Remove(procName);
            _liveState.Remove(procName);
            SaveConfig();
            return true;
        }

        public void UpdateAudioRule(string procName, bool audioOn, string audioMode, int volumePercent)
        {
            AppRule r;
            if (!_rules.TryGetValue(procName, out r)) return;

            bool muteChanged = (r.Mute != audioOn);
            string normalizedMode = AudioModes.Normalize(audioMode);
            bool modeChanged = !normalizedMode.Equals(AudioModes.Normalize(r.AudioMode), StringComparison.OrdinalIgnoreCase);

            r.Mute = audioOn;
            r.AudioMode = normalizedMode;
            r.AudioVolume = AudioModes.ClampVolume(volumePercent);

            if (muteChanged || modeChanged) _audio.RestoreImmediateForApp(procName);
            SaveConfig();

            string modeText = AudioModes.IsAttenuate(r.AudioMode)
                ? string.Format("后台降至 {0}%", r.EffectiveVolumePercent)
                : "后台完全静音";
            Emit(string.Format("已更新 {0}：{1}", procName, audioOn ? modeText : "音频干预关闭"));
        }

        public void UpdateLimitRule(string procName, bool limitFps, int value, string method, bool suspendFallbackCpu)
        {
            AppRule r;
            if (!_rules.TryGetValue(procName, out r)) return;

            string newMethod = LimitMethods.Normalize(method);
            bool methodChanged = !newMethod.Equals(LimitMethods.Normalize(r.Method), StringComparison.OrdinalIgnoreCase);
            bool fallbackChanged = r.FallbackToCpu != suspendFallbackCpu;

            r.Method = newMethod;
            r.Fps = LimitMethods.Clamp(newMethod, value);
            r.LimitFps = limitFps;
            r.SuspendFallbackCpu = suspendFallbackCpu;

            if (methodChanged || fallbackChanged) _fallbackFromSuspend.Remove(procName);
            if (methodChanged || !r.LimitFps) RestoreLimitsForProcess(procName);

            SaveConfig();
            if (!r.LimitFps)
            {
                Emit(string.Format("已关闭 {0} 后台限帧", procName));
            }
            else
            {
                Emit(string.Format("已更新 {0} 限帧（{1} {2}{3}）", procName,
                    LimitMethods.ShortLabel(r.Method),
                    LimitMethods.DisplayValue(r.Method, r.Fps),
                    newMethod == LimitMethods.Suspend ? (suspendFallbackCpu ? " · 失败回退CPU" : " · 不回退") : ""));
            }
        }

        public void SetDebounceMs(int ms)
        {
            _config.DebounceMs = Math.Max(0, Math.Min(5000, ms));
            SaveConfig();
            Emit("失焦防抖已更新为 " + _config.DebounceMs + " ms");
        }

        public void SetFadeMs(int ms)
        {
            _config.FadeMs = Math.Max(0, Math.Min(5000, ms));
            _audio.FadeMs = _config.FadeMs;
            SaveConfig();
            Emit(_config.FadeMs == 0 ? "音量过渡已设为瞬间切换" : "音量渐变时长已更新为 " + _config.FadeMs + " ms");
        }

        public void SetPaused(bool paused)
        {
            _paused = paused;
            if (paused)
            {
                _audio.RestoreAllImmediate(false);
                RestoreAllLimits();
                _inactiveSince.Clear();
                _liveState.Clear();
                Emit("已暂停监控，并恢复所有音量与限速");
            }
            else
            {
                Emit("已恢复后台监控");
            }
        }

        public void RestoreAllForShutdown()
        {
            _audio.RestoreAllImmediate(true);
            RestoreAllLimits();
        }

        public void StepFades()
        {
            _audio.StepFades();
        }

        public AppStatusBadge GetAppBadge(string procName, bool isManagedView, bool fallbackRunning)
        {
            if (_paused && isManagedView) return new AppStatusBadge("已暂停", AppStatusTone.Neutral);

            AppStatusBadge badge;
            if (_liveState.TryGetValue(procName, out badge)) return badge;

            bool running = _liveProcessNames.Count > 0
                ? _liveProcessNames.Contains(procName)
                : fallbackRunning;
            return running
                ? new AppStatusBadge("运行中", AppStatusTone.Active)
                : new AppStatusBadge("未运行", AppStatusTone.Neutral);
        }

        public void Tick()
        {
            if (_paused || _rules.Count == 0) return;

            Dictionary<string, List<int>> procsByName = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
            HashSet<int> livePids = new HashSet<int>();
            _liveProcessNames.Clear();

            Process[] allProcs = Process.GetProcesses();
            for (int i = 0; i < allProcs.Length; i++)
            {
                Process p = allProcs[i];
                try
                {
                    livePids.Add(p.Id);
                    string pn = p.ProcessName;
                    if (!string.IsNullOrEmpty(pn)) _liveProcessNames.Add(pn);
                    if (_rules.ContainsKey(pn))
                    {
                        List<int> list;
                        if (!procsByName.TryGetValue(pn, out list))
                        {
                            list = new List<int>();
                            procsByName[pn] = list;
                        }
                        list.Add(p.Id);
                    }
                }
                catch { }
                finally { p.Dispose(); }
            }

            if (procsByName.Count == 0)
            {
                foreach (string name in _rules.Keys)
                {
                    _inactiveSince.Remove(name);
                    _liveState[name] = new AppStatusBadge("未运行", AppStatusTone.Neutral);
                }
                _audio.RestoreAllImmediate(true);
                RestoreAllLimits();
                return;
            }

            List<AudioSessionInfo> sessions = AudioEngine.GetSessions();
            Dictionary<int, List<AudioSessionInfo>> byPid = new Dictionary<int, List<AudioSessionInfo>>();
            HashSet<string> aliveSessionIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < sessions.Count; i++)
            {
                AudioSessionInfo s = sessions[i];
                if (!string.IsNullOrEmpty(s.InstanceId)) aliveSessionIds.Add(s.InstanceId);
                if (s.Pid > 0 && !string.IsNullOrEmpty(s.InstanceId))
                {
                    List<AudioSessionInfo> list;
                    if (!byPid.TryGetValue((int)s.Pid, out list))
                    {
                        list = new List<AudioSessionInfo>();
                        byPid[(int)s.Pid] = list;
                    }
                    list.Add(s);
                }
            }

            int fgPid = NativeMethods.GetActiveForegroundPid();
            DateTime now = DateTime.UtcNow;

            foreach (KeyValuePair<string, AppRule> kv in _rules)
            {
                string name = kv.Key;
                AppRule rule = kv.Value;

                List<int> pids;
                if (!procsByName.TryGetValue(name, out pids))
                {
                    _inactiveSince.Remove(name);
                    _fallbackFromSuspend.Remove(name);
                    _suspendWarned.Remove(name);
                    _liveState[name] = new AppStatusBadge("未运行", AppStatusTone.Neutral);
                    continue;
                }

                // 判定是否在前台（窗口最小化或切到桌面/启动器均视为后台）
                bool active = false;
                if (fgPid > 0)
                {
                    for (int i = 0; i < pids.Count; i++)
                    {
                        if (pids[i] == fgPid || ProcessKinship.SameApp(fgPid, pids[i]))
                        {
                            active = true;
                            break;
                        }
                    }
                }

                bool shouldTrigger;
                if (active)
                {
                    _inactiveSince.Remove(name);
                    shouldTrigger = false;
                }
                else
                {
                    DateTime since;
                    if (!_inactiveSince.TryGetValue(name, out since))
                    {
                        since = now;
                        _inactiveSince[name] = since;
                    }
                    shouldTrigger = (now - since).TotalMilliseconds >= _config.DebounceMs;
                }

                // 收集目标进程及其同应用子/兄弟进程的音频会话（兼容窗口进程与音频进程分离）
                List<AudioSessionInfo> appSessions = CollectAppSessions(pids, byPid);
                bool mutedNow = false;
                int attNowPct = 0;
                for (int i = 0; i < appSessions.Count; i++)
                {
                    AudioSessionInfo s = appSessions[i];
                    if (shouldTrigger && rule.Mute)
                    {
                        bool m;
                        int pct;
                        _audio.EnforceBackground(s, name, rule, now, out m, out pct);
                        if (m) mutedNow = true;
                        if (pct > 0) attNowPct = pct;
                    }
                    else
                    {
                        _audio.EnforceForeground(s, name, rule.Mute, active, now);
                    }
                }

                int appliedCpu, appliedSuspend;
                bool suspendFailed, fallbackActive;
                EnforceResourceLimits(name, rule, pids, shouldTrigger,
                    out appliedCpu, out appliedSuspend, out suspendFailed, out fallbackActive);

                _liveState[name] = BuildBadge(active, mutedNow, attNowPct, appliedCpu, appliedSuspend, suspendFailed, fallbackActive);
            }

            _audio.CleanupExpired(aliveSessionIds, livePids, now);
            CpuQuotaLimiter.Cleanup(livePids);
            ProcessSuspender.Cleanup(livePids);

            if (_cpuApplied.Count > 0)
            {
                List<int> dead = _cpuApplied.Keys.Where(k => !livePids.Contains(k)).ToList();
                for (int i = 0; i < dead.Count; i++) _cpuApplied.Remove(dead[i]);
            }
        }

        private List<AudioSessionInfo> CollectAppSessions(List<int> pids, Dictionary<int, List<AudioSessionInfo>> byPid)
        {
            List<AudioSessionInfo> result = new List<AudioSessionInfo>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1. 直接匹配 PID
            for (int i = 0; i < pids.Count; i++)
            {
                List<AudioSessionInfo> list;
                if (!byPid.TryGetValue(pids[i], out list)) continue;
                for (int j = 0; j < list.Count; j++)
                {
                    if (seen.Add(list[j].InstanceId)) result.Add(list[j]);
                }
            }

            // 2. 亲缘匹配：同一应用家族的音频子进程（如用户接管了 MuMuPlayer 而声音在 MuMuNxDevice）
            foreach (KeyValuePair<int, List<AudioSessionInfo>> kv in byPid)
            {
                int audioPid = kv.Key;
                bool related = false;
                for (int i = 0; i < pids.Count; i++)
                {
                    if (audioPid == pids[i]) { related = false; break; }
                    if (ProcessKinship.SameApp(audioPid, pids[i])) { related = true; break; }
                }
                if (!related) continue;
                for (int j = 0; j < kv.Value.Count; j++)
                {
                    if (seen.Add(kv.Value[j].InstanceId)) result.Add(kv.Value[j]);
                }
            }
            return result;
        }

        private void EnforceResourceLimits(string name, AppRule rule, List<int> pids, bool shouldTrigger,
            out int appliedCpu, out int appliedSuspend, out bool suspendFailed, out bool fallbackActive)
        {
            appliedCpu = 0;
            appliedSuspend = 0;
            suspendFailed = false;
            fallbackActive = false;

            string method = LimitMethods.Normalize(rule.Method);
            if (rule.LimitFps && method == LimitMethods.Suspend && _fallbackFromSuspend.Contains(name))
            {
                fallbackActive = true;
                method = LimitMethods.Cpu;
            }

            if (rule.LimitFps && method == LimitMethods.Cpu)
            {
                for (int i = 0; i < pids.Count; i++) ProcessSuspender.Stop(pids[i]);
                int pct = LimitMethods.Clamp(LimitMethods.Cpu, rule.Fps);
                if (shouldTrigger)
                {
                    bool anyApplied = false;
                    bool changed = false;
                    for (int i = 0; i < pids.Count; i++)
                    {
                        int cur;
                        if (_cpuApplied.TryGetValue(pids[i], out cur) && cur == pct)
                        {
                            anyApplied = true;
                            continue;
                        }
                        if (CpuQuotaLimiter.SetRate(pids[i], pct))
                        {
                            _cpuApplied[pids[i]] = pct;
                            anyApplied = true;
                            changed = true;
                        }
                    }
                    if (anyApplied) appliedCpu = pct;
                    if (changed)
                    {
                        Emit(fallbackActive
                            ? string.Format("{0} 挂起被拒 · 已回退 CPU 配额 {1}%", name, pct)
                            : string.Format("{0} 切至后台 · CPU 配额 {1}%", name, pct));
                    }
                }
                else
                {
                    for (int i = 0; i < pids.Count; i++) RestoreQuotaForPid(pids[i]);
                }
            }
            else if (rule.LimitFps && method == LimitMethods.Suspend)
            {
                for (int i = 0; i < pids.Count; i++) RestoreQuotaForPid(pids[i]);
                int suspendFps = LimitMethods.Clamp(LimitMethods.Suspend, rule.Fps);
                if (shouldTrigger)
                {
                    int started = 0;
                    for (int i = 0; i < pids.Count; i++)
                    {
                        bool changed;
                        if (ProcessSuspender.Start(pids[i], suspendFps, out changed))
                        {
                            started++;
                            if (changed) Emit(string.Format("{0} 切至后台 · 挂起循环 {1} 次/秒", name, suspendFps));
                        }
                    }

                    bool anyFailed = false;
                    for (int i = 0; i < pids.Count; i++)
                    {
                        if (ProcessSuspender.HasFailed(pids[i])) anyFailed = true;
                    }

                    if (started > 0 && !anyFailed)
                    {
                        appliedSuspend = suspendFps;
                        _suspendWarned.Remove(name);
                    }
                    else
                    {
                        suspendFailed = true;
                        if (rule.FallbackToCpu)
                        {
                            _fallbackFromSuspend.Add(name);
                            for (int i = 0; i < pids.Count; i++) ProcessSuspender.Stop(pids[i]);
                            Emit(name + " 挂起失败：进程受保护，已自动改用 CPU 配额");
                            AppLogger.Log("Suspend fallback to CPU for " + name, "WARN");
                        }
                        else if (_suspendWarned.Add(name))
                        {
                            Emit(name + " 挂起失败：进程可能受反作弊保护（自动回退已关闭）");
                            AppLogger.Log("Suspend unsupported for " + name + " (fallback disabled)", "WARN");
                        }
                    }
                }
                else
                {
                    for (int i = 0; i < pids.Count; i++) ProcessSuspender.Stop(pids[i]);
                }
            }
            else
            {
                for (int i = 0; i < pids.Count; i++)
                {
                    RestoreQuotaForPid(pids[i]);
                    ProcessSuspender.Stop(pids[i]);
                }
            }
        }

        private static AppStatusBadge BuildBadge(bool active, bool mutedNow, int attNowPct,
            int appliedCpu, int appliedSuspend, bool suspendFailed, bool fallbackActive)
        {
            string cpuTag = fallbackActive ? "回退CPU" : "CPU";
            if (active) return new AppStatusBadge("前台", AppStatusTone.Active);
            if (attNowPct > 0 && suspendFailed) return new AppStatusBadge(string.Format("降音量{0}%·挂起失败", attNowPct), AppStatusTone.Throttled);
            if (attNowPct > 0 && appliedSuspend > 0) return new AppStatusBadge(string.Format("降音量{0}%·挂起{1}", attNowPct, appliedSuspend), AppStatusTone.Throttled);
            if (attNowPct > 0 && appliedCpu > 0) return new AppStatusBadge(string.Format("降音量{0}%·{1}{2}%", attNowPct, cpuTag, appliedCpu), AppStatusTone.Throttled);
            if (attNowPct > 0) return new AppStatusBadge(string.Format("降音量{0}%", attNowPct), AppStatusTone.Throttled);
            if (mutedNow && suspendFailed) return new AppStatusBadge("静音·挂起失败", AppStatusTone.Throttled);
            if (mutedNow && appliedSuspend > 0) return new AppStatusBadge(string.Format("静音·挂起{0}", appliedSuspend), AppStatusTone.Throttled);
            if (mutedNow && appliedCpu > 0) return new AppStatusBadge(string.Format("静音·{0}{1}%", cpuTag, appliedCpu), AppStatusTone.Throttled);
            if (mutedNow) return new AppStatusBadge("已静音", AppStatusTone.Throttled);
            if (suspendFailed) return new AppStatusBadge("挂起失败", AppStatusTone.Throttled);
            if (fallbackActive && appliedCpu == 0) return new AppStatusBadge("回退失败", AppStatusTone.Throttled);
            if (appliedSuspend > 0) return new AppStatusBadge(string.Format("挂起 {0}", appliedSuspend), AppStatusTone.Throttled);
            if (appliedCpu > 0) return new AppStatusBadge(string.Format("{0} {1}%", cpuTag, appliedCpu), AppStatusTone.Throttled);
            return new AppStatusBadge("后台", AppStatusTone.Neutral);
        }

        private void RestoreQuotaForPid(int pid)
        {
            CpuQuotaLimiter.RestorePid(pid);
            _cpuApplied.Remove(pid);
        }

        private void RestoreLimitsForProcess(string procName)
        {
            try
            {
                Process[] ps = Process.GetProcessesByName(procName);
                for (int i = 0; i < ps.Length; i++)
                {
                    try
                    {
                        RestoreQuotaForPid(ps[i].Id);
                        ProcessSuspender.Stop(ps[i].Id);
                    }
                    finally { ps[i].Dispose(); }
                }
            }
            catch { }
            _suspendWarned.Remove(procName);
            _fallbackFromSuspend.Remove(procName);
        }

        private void RestoreAllLimits()
        {
            CpuQuotaLimiter.RestoreAll();
            ProcessSuspender.StopAll();
            _cpuApplied.Clear();
            _suspendWarned.Clear();
            _fallbackFromSuspend.Clear();
        }
    }
}
