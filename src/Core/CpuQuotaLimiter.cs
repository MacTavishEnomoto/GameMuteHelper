using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using GameMuteHelper.Win32;

namespace GameMuteHelper.Core
{
    // CPU 配额限速（Windows Job Object）— 线程安全
    internal static class CpuQuotaLimiter
    {
        private const int JobObjectCpuRateControlInformation = 15;
        private const uint CpuRateControlEnable = 0x1;
        private const uint CpuRateControlHardCap = 0x4;
        private const uint ProcessSetQuota = 0x0100;
        private const uint ProcessTerminate = 0x0001;

        [StructLayout(LayoutKind.Sequential)]
        private struct CpuRateInfo
        {
            public uint ControlFlags;
            public uint CpuRate; // 1..10000 (0.01%)
        }

        private static readonly Dictionary<int, IntPtr> Jobs = new Dictionary<int, IntPtr>();
        private static readonly object Sync = new object();

        public static bool SetRate(int pid, int percent)
        {
            if (pid <= 0) return false;
            if (percent < 1) percent = 1;
            if (percent > 100) percent = 100;

            lock (Sync)
            {
                if (percent >= 100)
                {
                    RestorePidUnlocked(pid);
                    return true;
                }

                IntPtr job;
                if (!Jobs.TryGetValue(pid, out job) || job == IntPtr.Zero)
                {
                    job = NativeMethods.CreateJobObject(IntPtr.Zero, null);
                    if (job == IntPtr.Zero) return false;

                    IntPtr hProc = NativeMethods.OpenProcess(ProcessSetQuota | ProcessTerminate, false, pid);
                    if (hProc == IntPtr.Zero)
                    {
                        NativeMethods.CloseHandle(job);
                        return false;
                    }
                    bool assigned;
                    try { assigned = NativeMethods.AssignProcessToJobObject(job, hProc); }
                    finally { NativeMethods.CloseHandle(hProc); }
                    if (!assigned)
                    {
                        NativeMethods.CloseHandle(job);
                        return false;
                    }
                    Jobs[pid] = job;
                }
                return ApplyRate(job, percent);
            }
        }

        private static void RestorePidUnlocked(int pid)
        {
            IntPtr job;
            if (!Jobs.TryGetValue(pid, out job)) return;
            ApplyRate(job, 100);
            NativeMethods.CloseHandle(job);
            Jobs.Remove(pid);
        }

        public static void RestorePid(int pid)
        {
            lock (Sync) { RestorePidUnlocked(pid); }
        }

        public static void RestoreAll()
        {
            lock (Sync)
            {
                foreach (KeyValuePair<int, IntPtr> kv in Jobs) ApplyRate(kv.Value, 100);
                foreach (KeyValuePair<int, IntPtr> kv in Jobs) NativeMethods.CloseHandle(kv.Value);
                Jobs.Clear();
            }
        }

        public static void Cleanup(HashSet<int> livePids)
        {
            lock (Sync)
            {
                if (Jobs.Count == 0) return;
                List<int> dead = null;
                foreach (int pid in Jobs.Keys)
                {
                    if (!livePids.Contains(pid))
                    {
                        if (dead == null) dead = new List<int>();
                        dead.Add(pid);
                    }
                }
                if (dead == null) return;
                for (int i = 0; i < dead.Count; i++) RestorePidUnlocked(dead[i]);
            }
        }

        private static bool ApplyRate(IntPtr job, int percent)
        {
            CpuRateInfo info = new CpuRateInfo();
            if (percent >= 100)
            {
                info.ControlFlags = 0;
                info.CpuRate = 0;
            }
            else
            {
                info.ControlFlags = CpuRateControlEnable | CpuRateControlHardCap;
                info.CpuRate = (uint)(percent * 100);
            }

            int size = Marshal.SizeOf(typeof(CpuRateInfo));
            IntPtr buf = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(info, buf, false);
                return NativeMethods.SetInformationJobObject(job, JobObjectCpuRateControlInformation, buf, (uint)size);
            }
            catch { return false; }
            finally { Marshal.FreeHGlobal(buf); }
        }
    }
}
