using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using GameMuteHelper.Storage;
using GameMuteHelper.Win32;

namespace GameMuteHelper.Core
{
    // 双开安全性能调度器：
    // - 后台让路：BELOW_NORMAL 优先级 + EcoQoS（能效核/低功耗）+ 低内存/IO 优先级 + 安全尾核隔离（>=8 核时保留至少 25% 且不少于 2 核，绝不锁死单核 IDLE 导致窗口消息泵饿死点不回前台！）
    // - 前台加速：立即恢复全核 + HighQoS + ABOVE_NORMAL 优先级 + 正常内存/IO 优先级
    // - 零延迟响应：WindowFocusWatcher 监听到点击或还原窗口时，瞬间调用 EnsureResponsiveNow 解除限制
    internal static class PerformanceGovernor
    {
        private const uint ProcessSetInformation = 0x0200;
        private const uint ProcessQueryLimitedInformation = 0x1000;

        private const uint NormalPriorityClass = 0x00000020;
        private const uint BelowNormalPriorityClass = 0x00004000;
        private const uint AboveNormalPriorityClass = 0x00008000;

        private const int ProcessMemoryPriorityClass = 0;
        private const int ProcessPowerThrottlingClass = 4;
        private const int ProcessIoPriorityClass = 33;

        private const uint MemoryPriorityLow = 2;
        private const uint MemoryPriorityNormal = 5;

        private const int IoPriorityLow = 1;
        private const int IoPriorityNormal = 2;

        private const uint PowerThrottlingCurrentVersion = 1;
        private const uint PowerThrottlingExecutionSpeed = 0x1;

        private const int SwMinimize = 6;

        [StructLayout(LayoutKind.Sequential)]
        private struct PowerThrottlingState
        {
            public uint Version;
            public uint ControlMask;
            public uint StateMask;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MemoryPriorityInfo
        {
            public uint MemoryPriority;
        }

        private enum AppliedMode { None, Background, ForegroundBoost }

        private sealed class PidState
        {
            public uint OriginalPriority;
            public ulong OriginalAffinity;
            public bool HasOriginalAffinity;
            public AppliedMode Mode;
            public bool MinimizedOnce;
        }

        private static readonly Dictionary<int, PidState> States = new Dictionary<int, PidState>();
        private static readonly HashSet<int> DeniedPids = new HashSet<int>();
        private static readonly object Sync = new object();

        // 零延迟唤醒：当用户点击、聚焦或从任务栏还原一个正在后台让路的进程时，立刻恢复全核与正常优先级
        public static void EnsureResponsiveNow(int pid)
        {
            if (pid <= 0) return;
            lock (Sync)
            {
                PidState st;
                if (!States.TryGetValue(pid, out st) || st.Mode != AppliedMode.Background) return;
                ApplyForegroundBoostUnlocked(pid, st);
            }
        }

        public static bool ApplyBackground(int pid, bool autoMinimize)
        {
            if (pid <= 0) return false;

            lock (Sync)
            {
                if (DeniedPids.Contains(pid)) return false;

                PidState st;
                if (States.TryGetValue(pid, out st) && st.Mode == AppliedMode.Background)
                {
                    if (autoMinimize && !st.MinimizedOnce)
                    {
                        TryMinimizeProcessWindow(pid);
                        st.MinimizedOnce = true;
                    }
                    return true;
                }

                IntPtr h = NativeMethods.OpenProcess(ProcessSetInformation | ProcessQueryLimitedInformation, false, pid);
                if (h == IntPtr.Zero)
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err == 5)
                    {
                        DeniedPids.Add(pid);
                        AppLogger.Log(string.Format("PerformanceGovernor OpenProcess denied (anti-cheat/PPL): pid={0}", pid), "WARN");
                    }
                    return false;
                }

                try
                {
                    if (st == null)
                    {
                        st = CaptureOriginal(h);
                        States[pid] = st;
                    }

                    bool anyOk = false;
                    // 使用 BELOW_NORMAL 而非 IDLE：让出前台算力同时保证窗口消息泵永不饿死，随时可一键点回前台
                    if (NativeMethods.SetPriorityClass(h, BelowNormalPriorityClass)) anyOk = true;
                    if (SetPowerThrottling(h, PowerThrottlingExecutionSpeed, PowerThrottlingExecutionSpeed)) anyOk = true;
                    SetMemoryPriority(h, MemoryPriorityLow);
                    SetIoPriority(h, IoPriorityLow);

                    // 安全尾核隔离：仅在 >= 8 逻辑核 CPU 上启用，且至少保留 25%（下限 2 核、上限 4 核），绝不锁死单核
                    if (st.HasOriginalAffinity)
                    {
                        ulong restricted = ComputeSafeTailAffinityMask(st.OriginalAffinity);
                        if (restricted != 0 && restricted != st.OriginalAffinity)
                        {
                            if (NativeMethods.SetProcessAffinityMask(h, new UIntPtr(restricted))) anyOk = true;
                        }
                    }

                    if (anyOk)
                    {
                        st.Mode = AppliedMode.Background;
                    }

                    if (autoMinimize && !st.MinimizedOnce)
                    {
                        TryMinimizeProcessWindow(pid);
                        st.MinimizedOnce = true;
                    }

                    return anyOk;
                }
                finally { NativeMethods.CloseHandle(h); }
            }
        }

        public static bool ApplyForegroundBoost(int pid)
        {
            if (pid <= 0) return false;
            lock (Sync)
            {
                if (DeniedPids.Contains(pid)) return false;
                PidState st;
                if (States.TryGetValue(pid, out st) && st.Mode == AppliedMode.ForegroundBoost)
                    return true;
                return ApplyForegroundBoostUnlocked(pid, st);
            }
        }

        private static bool ApplyForegroundBoostUnlocked(int pid, PidState st)
        {
            IntPtr h = NativeMethods.OpenProcess(ProcessSetInformation | ProcessQueryLimitedInformation, false, pid);
            if (h == IntPtr.Zero)
            {
                int err = Marshal.GetLastWin32Error();
                if (err == 5) DeniedPids.Add(pid);
                return false;
            }

            try
            {
                if (st == null)
                {
                    st = CaptureOriginal(h);
                    States[pid] = st;
                }

                bool anyOk = false;
                if (st.HasOriginalAffinity && NativeMethods.SetProcessAffinityMask(h, new UIntPtr(st.OriginalAffinity)))
                    anyOk = true;
                if (NativeMethods.SetPriorityClass(h, AboveNormalPriorityClass)) anyOk = true;
                if (SetPowerThrottling(h, PowerThrottlingExecutionSpeed, 0)) anyOk = true;
                SetMemoryPriority(h, MemoryPriorityNormal);
                SetIoPriority(h, IoPriorityNormal);

                if (anyOk)
                {
                    st.Mode = AppliedMode.ForegroundBoost;
                    st.MinimizedOnce = false;
                }
                return anyOk;
            }
            finally { NativeMethods.CloseHandle(h); }
        }

        public static void RestorePid(int pid)
        {
            lock (Sync) { RestorePidUnlocked(pid); }
        }

        private static void RestorePidUnlocked(int pid)
        {
            PidState st;
            if (!States.TryGetValue(pid, out st)) return;
            States.Remove(pid);

            IntPtr h = NativeMethods.OpenProcess(ProcessSetInformation | ProcessQueryLimitedInformation, false, pid);
            if (h == IntPtr.Zero) return;
            try
            {
                if (st.HasOriginalAffinity)
                    NativeMethods.SetProcessAffinityMask(h, new UIntPtr(st.OriginalAffinity));
                uint prio = st.OriginalPriority != 0 ? st.OriginalPriority : NormalPriorityClass;
                NativeMethods.SetPriorityClass(h, prio);
                SetPowerThrottling(h, 0, 0);
                SetMemoryPriority(h, MemoryPriorityNormal);
                SetIoPriority(h, IoPriorityNormal);
            }
            catch { }
            finally { NativeMethods.CloseHandle(h); }
        }

        public static void RestoreAll()
        {
            lock (Sync)
            {
                List<int> pids = new List<int>(States.Keys);
                for (int i = 0; i < pids.Count; i++) RestorePidUnlocked(pids[i]);
                DeniedPids.Clear();
            }
        }

        public static void Cleanup(HashSet<int> livePids)
        {
            lock (Sync)
            {
                if (States.Count > 0)
                {
                    List<int> dead = null;
                    foreach (int pid in States.Keys)
                    {
                        if (!livePids.Contains(pid))
                        {
                            if (dead == null) dead = new List<int>();
                            dead.Add(pid);
                        }
                    }
                    if (dead != null)
                    {
                        for (int i = 0; i < dead.Count; i++) States.Remove(dead[i]);
                    }
                }
                if (DeniedPids.Count > 0)
                {
                    DeniedPids.RemoveWhere(delegate(int pid) { return !livePids.Contains(pid); });
                }
            }
        }

        public static bool HasBackgroundThrottled()
        {
            lock (Sync)
            {
                foreach (PidState st in States.Values)
                {
                    if (st.Mode == AppliedMode.Background) return true;
                }
                return false;
            }
        }

        private static PidState CaptureOriginal(IntPtr h)
        {
            PidState st = new PidState();
            st.OriginalPriority = NativeMethods.GetPriorityClass(h);
            if (st.OriginalPriority == 0) st.OriginalPriority = NormalPriorityClass;

            UIntPtr procMask, sysMask;
            if (NativeMethods.GetProcessAffinityMask(h, out procMask, out sysMask))
            {
                st.OriginalAffinity = procMask.ToUInt64();
                st.HasOriginalAffinity = st.OriginalAffinity != 0;
            }
            return st;
        }

        // 安全尾核掩码：仅在 >= 8 逻辑核 CPU 上隔离核心，至少保留 2 核（最多 4 核），防止多线程游戏消息泵死锁
        private static ulong ComputeSafeTailAffinityMask(ulong originalMask)
        {
            List<int> bits = new List<int>();
            for (int bit = 0; bit < 64; bit++)
            {
                if (((originalMask >> bit) & 1UL) != 0) bits.Add(bit);
            }
            if (bits.Count < 8) return originalMask;

            int keep = Math.Max(2, Math.Min(4, bits.Count / 4));
            ulong mask = 0;
            for (int i = bits.Count - keep; i < bits.Count; i++)
            {
                mask |= (1UL << bits[i]);
            }
            return mask;
        }

        private static bool SetPowerThrottling(IntPtr h, uint controlMask, uint stateMask)
        {
            PowerThrottlingState info = new PowerThrottlingState
            {
                Version = PowerThrottlingCurrentVersion,
                ControlMask = controlMask,
                StateMask = stateMask
            };
            int size = Marshal.SizeOf(typeof(PowerThrottlingState));
            IntPtr buf = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(info, buf, false);
                return NativeMethods.SetProcessInformation(h, ProcessPowerThrottlingClass, buf, (uint)size);
            }
            catch { return false; }
            finally { Marshal.FreeHGlobal(buf); }
        }

        private static void SetMemoryPriority(IntPtr h, uint priority)
        {
            MemoryPriorityInfo info = new MemoryPriorityInfo { MemoryPriority = priority };
            int size = Marshal.SizeOf(typeof(MemoryPriorityInfo));
            IntPtr buf = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(info, buf, false);
                NativeMethods.SetProcessInformation(h, ProcessMemoryPriorityClass, buf, (uint)size);
            }
            catch { }
            finally { Marshal.FreeHGlobal(buf); }
        }

        private static void SetIoPriority(IntPtr h, int priority)
        {
            try
            {
                int p = priority;
                NativeMethods.NtSetInformationProcess(h, ProcessIoPriorityClass, ref p, sizeof(int));
            }
            catch { }
        }

        private static void TryMinimizeProcessWindow(int pid)
        {
            try
            {
                using (Process p = Process.GetProcessById(pid))
                {
                    IntPtr h = p.MainWindowHandle;
                    if (h != IntPtr.Zero && !NativeMethods.IsIconic(h))
                        NativeMethods.ShowWindowAsync(h, SwMinimize);
                }
            }
            catch { }
        }
    }
}
