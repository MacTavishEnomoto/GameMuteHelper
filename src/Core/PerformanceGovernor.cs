using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using GameMuteHelper.Win32;

namespace GameMuteHelper.Core
{
    // 双开友好型性能调度器：
    // 后台进程：IDLE 优先级 + EcoQoS（调度至能效核/低功耗）+ 极低内存/IO 优先级 + 尾核隔离（不与前台抢性能核与缓存）
    // 前台进程：ABOVE_NORMAL 优先级 + HighQoS（满血性能核）+ 完整核心亲和性 + 正常内存/IO 优先级
    // 全程使用标准 Windows 调度 API，无 DLL 注入、无反作弊冲突、不会像强行挂起/1%硬限那样卡死 DWM。
    internal static class PerformanceGovernor
    {
        private const uint ProcessSetInformation = 0x0200;
        private const uint ProcessQueryLimitedInformation = 0x1000;

        private const uint IdlePriorityClass = 0x00000040;
        private const uint NormalPriorityClass = 0x00000020;
        private const uint AboveNormalPriorityClass = 0x00008000;

        private const int ProcessMemoryPriorityClass = 0;
        private const int ProcessPowerThrottlingClass = 4;
        private const int ProcessIoPriorityClass = 33;

        private const uint MemoryPriorityVeryLow = 1;
        private const uint MemoryPriorityNormal = 5;

        private const int IoPriorityVeryLow = 0;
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
        private static readonly object Sync = new object();

        public static bool ApplyBackground(int pid, bool autoMinimize)
        {
            if (pid <= 0) return false;

            lock (Sync)
            {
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
                if (h == IntPtr.Zero) return false;

                try
                {
                    if (st == null)
                    {
                        st = CaptureOriginal(h);
                        States[pid] = st;
                    }

                    bool anyOk = false;
                    if (NativeMethods.SetPriorityClass(h, IdlePriorityClass)) anyOk = true;
                    if (SetPowerThrottling(h, PowerThrottlingExecutionSpeed, PowerThrottlingExecutionSpeed)) anyOk = true;
                    SetMemoryPriority(h, MemoryPriorityVeryLow);
                    SetIoPriority(h, IoPriorityVeryLow);

                    // 核隔离：默认最低，系统逻辑核心 >= 4 时仅分配末尾 1 个逻辑核
                    // （Intel 大小核上末尾核即 E-Core，把其余性能核完整留给前台游戏）
                    if (st.HasOriginalAffinity)
                    {
                        ulong restricted = ComputeMinimalTailAffinityMask(st.OriginalAffinity);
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
                PidState st;
                if (States.TryGetValue(pid, out st) && st.Mode == AppliedMode.ForegroundBoost)
                    return true;

                IntPtr h = NativeMethods.OpenProcess(ProcessSetInformation | ProcessQueryLimitedInformation, false, pid);
                if (h == IntPtr.Zero) return false;

                try
                {
                    if (st == null)
                    {
                        st = CaptureOriginal(h);
                        States[pid] = st;
                    }

                    // 恢复全部核心亲和性 + HighQoS + AboveNormal 优先级 + 正常内存/IO
                    if (st.HasOriginalAffinity)
                        NativeMethods.SetProcessAffinityMask(h, new UIntPtr(st.OriginalAffinity));

                    NativeMethods.SetPriorityClass(h, AboveNormalPriorityClass);
                    SetPowerThrottling(h, PowerThrottlingExecutionSpeed, 0); // HighQoS: 关闭节能限速
                    SetMemoryPriority(h, MemoryPriorityNormal);
                    SetIoPriority(h, IoPriorityNormal);

                    st.Mode = AppliedMode.ForegroundBoost;
                    st.MinimizedOnce = false;
                    return true;
                }
                finally { NativeMethods.CloseHandle(h); }
            }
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
                SetPowerThrottling(h, 0, 0); // 交还给 Windows 默认调度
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
            }
        }

        public static void Cleanup(HashSet<int> livePids)
        {
            lock (Sync)
            {
                if (States.Count == 0) return;
                List<int> dead = null;
                foreach (int pid in States.Keys)
                {
                    if (!livePids.Contains(pid))
                    {
                        if (dead == null) dead = new List<int>();
                        dead.Add(pid);
                    }
                }
                if (dead == null) return;
                for (int i = 0; i < dead.Count; i++) States.Remove(dead[i]);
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

        private static ulong ComputeMinimalTailAffinityMask(ulong originalMask)
        {
            int count = 0;
            int lastBit = -1;
            for (int bit = 0; bit < 64; bit++)
            {
                if (((originalMask >> bit) & 1UL) != 0)
                {
                    count++;
                    lastBit = bit;
                }
            }
            if (count < 4 || lastBit < 0) return originalMask;
            return 1UL << lastBit;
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
