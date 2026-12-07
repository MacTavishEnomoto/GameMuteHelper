using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using GameMuteHelper.Models;
using GameMuteHelper.Storage;
using GameMuteHelper.Win32;

namespace GameMuteHelper.Core
{
    // 单一写者、独立 MTA 线程监控引擎：
    // - 独占所有规则状态、AudioEngine COM 调用、AudioController 与 PerformanceGovernor，杜绝跨线程 COM 损坏与 UI 卡顿；
    // - 由 Win32 WindowFocusWatcher 与 UI 命令队列毫秒级唤醒，空闲时 450ms 对账，渐变时 35ms 平滑步进；
    // - 通过不可变 EngineSnapshot 将状态单向推送给 UI。
    internal sealed class MonitorEngine : IDisposable
    {
        private const int IdleIntervalMs = 450;
        private const int FadeIntervalMs = 35;
        private const int RunningScanIntervalMs = 3000;

        private readonly string _selfProcName;
        private readonly AudioController _audio = new AudioController();
        private readonly ConcurrentQueue<Action> _commands = new ConcurrentQueue<Action>();
        private readonly AutoResetEvent _wakeEvent = new AutoResetEvent(false);

        // 以下状态严格只允许引擎线程读写
        private readonly Dictionary<string, AppRule> _rules =
            new Dictionary<string, AppRule>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, DateTime> _inactiveSince =
            new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, AppStatusBadge> _liveState =
            new Dictionary<string, AppStatusBadge>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _liveProcessNames =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, RunningAppInfo> _runningApps =
            new Dictionary<string, RunningAppInfo>(StringComparer.OrdinalIgnoreCase);

        private ConfigData _config;
        private bool _paused;
        private bool _forceRunningScan = true;
        private DateTime _lastReconcileUtc = DateTime.MinValue;
        private DateTime _lastRunningScanUtc = DateTime.MinValue;

        private Thread _thread;
        private volatile bool _stopRequested;
        private volatile EngineSnapshot _latestSnapshot;

        public event Action<EngineSnapshot> SnapshotUpdated;
        public event Action<string> StatusMessage;

        public EngineSnapshot LatestSnapshot { get { return _latestSnapshot; } }

        public MonitorEngine(string selfProcName)
        {
            _selfProcName = selfProcName ?? "";
            _audio.StatusMessage += Emit;
            LoadInitialConfig();
            PublishSnapshot();
        }

        private void Emit(string msg)
        {
            if (StatusMessage != null && !string.IsNullOrEmpty(msg)) StatusMessage(msg);
        }

        private void LoadInitialConfig()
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

        public void Start()
        {
            if (_thread != null) return;
            _stopRequested = false;
            _thread = new Thread(EngineLoop);
            _thread.Name = "GameMuteHelper.MonitorEngine";
            _thread.IsBackground = true;
            _thread.SetApartmentState(ApartmentState.MTA);
            _thread.Start();
        }

        public void StopAndRestore()
        {
            _stopRequested = true;
            try { _wakeEvent.Set(); } catch { }
            if (_thread != null && _thread.IsAlive)
            {
                try { _thread.Join(2500); } catch { }
            }
            // 兜底确保退出时全部恢复
            try { _audio.RestoreAllImmediate(true); } catch { }
            try { PerformanceGovernor.RestoreAll(); } catch { }
        }

        public void Dispose()
        {
            StopAndRestore();
            try { _wakeEvent.Close(); } catch { }
        }

        // --- 来自 UI / WindowFocusWatcher 的线程安全指令入口 ---

        public void NotifyFocusActivity(int hwndPid, bool isRestoreOrInteract)
        {
            // 若用户点击或还原了一个正在后台让路的进程，毫秒级立即解除限制，绝不阻塞窗口切回前台
            if (isRestoreOrInteract && hwndPid > 0)
            {
                PerformanceGovernor.EnsureResponsiveNow(hwndPid);
            }
            Enqueue(delegate { _lastReconcileUtc = DateTime.MinValue; });
        }

        public void RequestRunningScan()
        {
            Enqueue(delegate
            {
                _forceRunningScan = true;
                _lastReconcileUtc = DateTime.MinValue;
            });
        }

        public void AddRule(string procName)
        {
            if (string.IsNullOrEmpty(procName)) return;
            Enqueue(delegate
            {
                if (_rules.ContainsKey(procName)) return;
                _rules[procName] = new AppRule { Name = procName, Mute = true, LimitFps = false };
                SaveConfigInternal();
                _lastReconcileUtc = DateTime.MinValue;
                Emit("已接管 " + procName + "（默认开启后台降音量）");
            });
        }

        public void AddRules(List<string> procNames)
        {
            if (procNames == null || procNames.Count == 0) return;
            Enqueue(delegate
            {
                int added = 0;
                for (int i = 0; i < procNames.Count; i++)
                {
                    string pn = procNames[i];
                    if (string.IsNullOrEmpty(pn) || pn.Equals(_selfProcName, StringComparison.OrdinalIgnoreCase)) continue;
                    if (_rules.ContainsKey(pn)) continue;
                    _rules[pn] = new AppRule { Name = pn, Mute = true, LimitFps = false };
                    added++;
                }
                if (added > 0)
                {
                    SaveConfigInternal();
                    _lastReconcileUtc = DateTime.MinValue;
                    Emit(string.Format("已添加 {0} 个程序并即时生效", added));
                }
            });
        }

        public void RemoveRule(string procName)
        {
            if (string.IsNullOrEmpty(procName)) return;
            Enqueue(delegate
            {
                if (!_rules.ContainsKey(procName)) return;
                _rules.Remove(procName);
                _audio.RestoreImmediateForApp(procName);
                RestoreLimitsForProcess(procName);
                _inactiveSince.Remove(procName);
                _liveState.Remove(procName);
                SaveConfigInternal();
                _lastReconcileUtc = DateTime.MinValue;
                Emit("已移除 " + procName);
            });
        }

        public void UpdateAudioRule(string procName, bool audioOn, int volumePercent)
        {
            Enqueue(delegate
            {
                AppRule r;
                if (!_rules.TryGetValue(procName, out r)) return;
                bool muteChanged = (r.Mute != audioOn);
                r.Mute = audioOn;
                r.AudioVolume = AudioModes.ClampVolume(volumePercent);
                if (muteChanged && !audioOn) _audio.RestoreImmediateForApp(procName);
                SaveConfigInternal();
                _lastReconcileUtc = DateTime.MinValue;
                Emit(string.Format("已更新 {0}：{1}", procName,
                    audioOn ? string.Format("后台音量降至 {0}%", r.EffectiveVolumePercent) : "后台降音量已关闭"));
            });
        }

        public void UpdateLimitRule(string procName, bool enabled, bool autoMinimize)
        {
            Enqueue(delegate
            {
                AppRule r;
                if (!_rules.TryGetValue(procName, out r)) return;
                r.LimitFps = enabled;
                r.AutoMinimize = autoMinimize;
                if (!r.LimitFps) RestoreLimitsForProcess(procName);
                SaveConfigInternal();
                _lastReconcileUtc = DateTime.MinValue;
                Emit(!r.LimitFps
                    ? string.Format("已关闭 {0} 智能让路", procName)
                    : string.Format("已开启 {0} 智能让路（后台安全让核+EcoQoS{1} / 前台加速）",
                        procName, autoMinimize ? " · 自动最小化" : ""));
            });
        }

        public void SetDebounceMs(int ms)
        {
            Enqueue(delegate
            {
                _config.DebounceMs = Math.Max(0, Math.Min(5000, ms));
                SaveConfigInternal();
                _lastReconcileUtc = DateTime.MinValue;
                Emit("失焦防抖已更新为 " + _config.DebounceMs + " ms");
            });
        }

        public void SetFadeMs(int ms)
        {
            Enqueue(delegate
            {
                _config.FadeMs = Math.Max(0, Math.Min(5000, ms));
                _audio.FadeMs = _config.FadeMs;
                SaveConfigInternal();
                Emit(_config.FadeMs == 0 ? "音量过渡已设为瞬间切换" : "音量渐变时长已更新为 " + _config.FadeMs + " ms");
                PublishSnapshot();
            });
        }

        public void SetPaused(bool paused)
        {
            Enqueue(delegate
            {
                _paused = paused;
                if (paused)
                {
                    _audio.RestoreAllImmediate(false);
                    PerformanceGovernor.RestoreAll();
                    _inactiveSince.Clear();
                    _liveState.Clear();
                    Emit("已暂停监控，并恢复所有音量与性能调度");
                }
                else
                {
                    _lastReconcileUtc = DateTime.MinValue;
                    Emit("已恢复后台监控");
                }
                PublishSnapshot();
            });
        }

        private void Enqueue(Action act)
        {
            if (_stopRequested) return;
            _commands.Enqueue(act);
            try { _wakeEvent.Set(); } catch { }
        }

        // --- 专用 MTA 引擎主循环 ---
        private void EngineLoop()
        {
            while (!_stopRequested)
            {
                try
                {
                    Action cmd;
                    while (_commands.TryDequeue(out cmd))
                    {
                        try { cmd(); }
                        catch (Exception ex) { AppLogger.Log("Engine command error: " + ex.Message, "ERROR"); }
                    }

                    DateTime now = DateTime.UtcNow;

                    // 1. 优先推进正在进行的音量渐变
                    if (_audio.HasActiveFades)
                    {
                        _audio.StepFades();
                    }

                    // 2. 按需执行完整进程与音频对账（首次启动立即执行，焦点变化立即执行，稳态每 450ms 兜底）
                    bool needReconcile = (now - _lastReconcileUtc).TotalMilliseconds >= IdleIntervalMs;
                    bool needRunningScan = _forceRunningScan || (now - _lastRunningScanUtc).TotalMilliseconds >= RunningScanIntervalMs;

                    if (needReconcile || needRunningScan)
                    {
                        ReconcileOnce(now, needRunningScan);
                        _lastReconcileUtc = now;
                        if (needRunningScan)
                        {
                            _lastRunningScanUtc = now;
                            _forceRunningScan = false;
                        }
                        PublishSnapshot();
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Log("MonitorEngine loop error: " + ex.Message, "ERROR");
                }

                if (_stopRequested) break;

                int waitMs = ComputeNextWaitMs();
                _wakeEvent.WaitOne(waitMs);
            }

            try { _audio.RestoreAllImmediate(true); } catch { }
            try { PerformanceGovernor.RestoreAll(); } catch { }
        }

        private int ComputeNextWaitMs()
        {
            if (_audio.HasActiveFades) return FadeIntervalMs;

            // 若有后台进程正处于防抖倒计时中，精准唤醒以免额外等待 450ms
            if (!_paused && _inactiveSince.Count > 0 && _config.DebounceMs > 0)
            {
                DateTime now = DateTime.UtcNow;
                int minRemain = IdleIntervalMs;
                foreach (DateTime since in _inactiveSince.Values)
                {
                    int rem = _config.DebounceMs - (int)(now - since).TotalMilliseconds;
                    if (rem > 0 && rem < minRemain) minRemain = Math.Max(20, rem);
                }
                return minRemain;
            }
            return IdleIntervalMs;
        }

        private void ReconcileOnce(DateTime now, bool refreshRunningList)
        {
            List<AudioSessionInfo> sessions = AudioEngine.GetSessions();
            Dictionary<int, List<AudioSessionInfo>> byPid = new Dictionary<int, List<AudioSessionInfo>>();
            HashSet<string> aliveSessionIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HashSet<int> audioPids = new HashSet<int>();

            for (int i = 0; i < sessions.Count; i++)
            {
                AudioSessionInfo s = sessions[i];
                if (!string.IsNullOrEmpty(s.InstanceId)) aliveSessionIds.Add(s.InstanceId);
                if (s.Pid > 0 && !string.IsNullOrEmpty(s.InstanceId))
                {
                    audioPids.Add((int)s.Pid);
                    List<AudioSessionInfo> list;
                    if (!byPid.TryGetValue((int)s.Pid, out list))
                    {
                        list = new List<AudioSessionInfo>();
                        byPid[(int)s.Pid] = list;
                    }
                    list.Add(s);
                }
            }

            Dictionary<string, List<int>> procsByName = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
            HashSet<int> livePids = new HashSet<int>();
            _liveProcessNames.Clear();

            Dictionary<string, RunningAppInfo> scannedRunning = refreshRunningList
                ? new Dictionary<string, RunningAppInfo>(StringComparer.OrdinalIgnoreCase)
                : null;

            Process[] allProcs = Process.GetProcesses();
            for (int i = 0; i < allProcs.Length; i++)
            {
                Process p = allProcs[i];
                try
                {
                    int pid = p.Id;
                    livePids.Add(pid);
                    string pn = p.ProcessName;
                    if (string.IsNullOrEmpty(pn)) continue;
                    _liveProcessNames.Add(pn);

                    if (_rules.ContainsKey(pn))
                    {
                        List<int> list;
                        if (!procsByName.TryGetValue(pn, out list))
                        {
                            list = new List<int>();
                            procsByName[pn] = list;
                        }
                        list.Add(pid);
                    }

                    if (scannedRunning != null && !pn.Equals(_selfProcName, StringComparison.OrdinalIgnoreCase))
                    {
                        bool hasWin = p.MainWindowHandle != IntPtr.Zero;
                        bool hasAudio = audioPids.Contains(pid);
                        if (hasWin || hasAudio)
                        {
                            string title = "";
                            if (hasWin)
                            {
                                title = p.MainWindowTitle;
                                if (string.IsNullOrEmpty(title)) title = NativeMethods.GetWindowTitle(p.MainWindowHandle);
                            }

                            RunningAppInfo info;
                            if (!scannedRunning.TryGetValue(pn, out info))
                            {
                                scannedRunning[pn] = new RunningAppInfo
                                {
                                    ProcessName = pn,
                                    WindowTitle = title ?? "",
                                    ExePath = ProcessKinship.GetExePath(pid),
                                    HasAudioSession = hasAudio
                                };
                            }
                            else
                            {
                                if (string.IsNullOrEmpty(info.WindowTitle) && !string.IsNullOrEmpty(title))
                                    info.WindowTitle = title;
                                if (string.IsNullOrEmpty(info.ExePath))
                                    info.ExePath = ProcessKinship.GetExePath(pid);
                                if (hasAudio) info.HasAudioSession = true;
                            }
                        }
                    }
                }
                catch { }
                finally { p.Dispose(); }
            }

            if (scannedRunning != null) _runningApps = scannedRunning;

            if (_paused || _rules.Count == 0) return;

            if (procsByName.Count == 0)
            {
                foreach (string name in _rules.Keys)
                {
                    _inactiveSince.Remove(name);
                    _liveState[name] = new AppStatusBadge("未运行", AppStatusTone.Neutral);
                }
                _audio.RestoreAllImmediate(true);
                PerformanceGovernor.RestoreAll();
                return;
            }

            int fgPid = NativeMethods.GetActiveForegroundPid();

            foreach (KeyValuePair<string, AppRule> kv in _rules)
            {
                string name = kv.Key;
                AppRule rule = kv.Value;

                List<int> pids;
                if (!procsByName.TryGetValue(name, out pids))
                {
                    _inactiveSince.Remove(name);
                    _liveState[name] = new AppStatusBadge("未运行", AppStatusTone.Neutral);
                    continue;
                }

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

                List<AudioSessionInfo> appSessions = CollectAppSessions(pids, byPid);
                int appliedVolPct = 0;
                for (int i = 0; i < appSessions.Count; i++)
                {
                    AudioSessionInfo s = appSessions[i];
                    if (shouldTrigger && rule.Mute)
                    {
                        int pct;
                        if (_audio.EnforceBackground(s, name, rule, now, out pct) && pct > 0)
                            appliedVolPct = pct;
                    }
                    else
                    {
                        _audio.EnforceForeground(s, name, rule.Mute, active, now);
                    }
                }

                bool appliedSmart = false;
                bool foregroundBoosted = false;
                if (rule.LimitFps)
                {
                    if (active)
                    {
                        for (int i = 0; i < pids.Count; i++)
                        {
                            if (PerformanceGovernor.ApplyForegroundBoost(pids[i])) foregroundBoosted = true;
                        }
                    }
                    else if (shouldTrigger)
                    {
                        for (int i = 0; i < pids.Count; i++)
                        {
                            if (PerformanceGovernor.ApplyBackground(pids[i], rule.MinimizeOnBackground))
                                appliedSmart = true;
                        }
                    }
                }
                else
                {
                    for (int i = 0; i < pids.Count; i++) PerformanceGovernor.RestorePid(pids[i]);
                }

                _liveState[name] = BuildBadge(active, foregroundBoosted, appliedVolPct, appliedSmart,
                    rule.Mute && shouldTrigger && appSessions.Count == 0);
            }

            _audio.CleanupExpired(aliveSessionIds, livePids, now);
            PerformanceGovernor.Cleanup(livePids);
        }

        private static List<AudioSessionInfo> CollectAppSessions(List<int> pids, Dictionary<int, List<AudioSessionInfo>> byPid)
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

            // 2. 亲缘匹配同应用家族的音频子/兄弟进程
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

        private static AppStatusBadge BuildBadge(bool active, bool foregroundBoosted,
            int appliedVolPct, bool appliedSmart, bool noAudioSession)
        {
            if (active) return new AppStatusBadge(foregroundBoosted ? "前台加速" : "前台", AppStatusTone.Active);
            if (appliedVolPct > 0 && appliedSmart) return new AppStatusBadge(string.Format("降音量{0}%·让路", appliedVolPct), AppStatusTone.Throttled);
            if (appliedVolPct > 0) return new AppStatusBadge(string.Format("降音量{0}%", appliedVolPct), AppStatusTone.Throttled);
            if (appliedSmart) return new AppStatusBadge("后台让路", AppStatusTone.Throttled);
            if (noAudioSession) return new AppStatusBadge("后台·无音频", AppStatusTone.Neutral);
            return new AppStatusBadge("后台", AppStatusTone.Neutral);
        }

        private void SaveConfigInternal()
        {
            _config.Apps = _rules.Values.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();
            ConfigStore.Save(_config);
        }

        private static void RestoreLimitsForProcess(string procName)
        {
            try
            {
                Process[] ps = Process.GetProcessesByName(procName);
                for (int i = 0; i < ps.Length; i++)
                {
                    try { PerformanceGovernor.RestorePid(ps[i].Id); }
                    finally { ps[i].Dispose(); }
                }
            }
            catch { }
        }

        private void PublishSnapshot()
        {
            Dictionary<string, AppRule> rulesCopy = new Dictionary<string, AppRule>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, AppRule> kv in _rules) rulesCopy[kv.Key] = kv.Value.Clone();

            Dictionary<string, AppStatusBadge> badgesCopy = new Dictionary<string, AppStatusBadge>(_liveState, StringComparer.OrdinalIgnoreCase);
            HashSet<string> liveCopy = new HashSet<string>(_liveProcessNames, StringComparer.OrdinalIgnoreCase);
            Dictionary<string, RunningAppInfo> runningCopy = new Dictionary<string, RunningAppInfo>(_runningApps, StringComparer.OrdinalIgnoreCase);

            EngineSnapshot snap = new EngineSnapshot
            {
                IsPaused = _paused,
                IsThrottling = _audio.HasActiveInterventions || PerformanceGovernor.HasBackgroundThrottled(),
                RuleCount = _rules.Count,
                DebounceMs = _config.DebounceMs,
                FadeMs = _config.FadeMs,
                Rules = rulesCopy,
                Badges = badgesCopy,
                LiveProcessNames = liveCopy,
                RunningApps = runningCopy
            };

            _latestSnapshot = snap;
            Action<EngineSnapshot> handler = SnapshotUpdated;
            if (handler != null) handler(snap);
        }
    }
}
