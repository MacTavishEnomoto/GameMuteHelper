using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using GameMuteHelper.Models;
using GameMuteHelper.Storage;
using GameMuteHelper.Win32;

namespace GameMuteHelper.Core
{
    // 挂起进程限速（NtSuspendProcess）— 实验性，周期性挂起/放行
    internal static class ProcessSuspender
    {
        private const uint ProcessSuspendResume = 0x0800;
        private const uint Synchronize = 0x00100000;
        private const uint ProcessQueryLimitedInformation = 0x1000;
        private const int StatusProcessIsTerminating = unchecked((int)0xC000010A);

        private sealed class Worker
        {
            public int Pid;
            public IntPtr Handle;
            public int Fps;
            public ManualResetEvent Stop;
            public Thread Thread;
            public volatile bool Failed;
            public volatile bool Exited;
            public DateTime RetryAfterUtc;
            public bool LoggedOk;
        }

        private static readonly Dictionary<int, Worker> Workers = new Dictionary<int, Worker>();
        private static readonly object Sync = new object();

        public static bool Start(int pid, int fps, out bool changed)
        {
            changed = false;
            if (pid <= 0) return false;
            fps = LimitMethods.Clamp(LimitMethods.Suspend, fps);

            lock (Sync)
            {
                Worker w;
                if (Workers.TryGetValue(pid, out w))
                {
                    if (!w.Failed && !w.Exited && w.Fps == fps) return true;
                    if (w.Failed && DateTime.UtcNow < w.RetryAfterUtc) return false;
                    StopUnlocked(pid);
                }

                IntPtr h = NativeMethods.OpenProcess(
                    ProcessSuspendResume | Synchronize | ProcessQueryLimitedInformation, false, pid);
                if (h == IntPtr.Zero)
                {
                    int err = Marshal.GetLastWin32Error();
                    AppLogger.Log(string.Format("Suspend OpenProcess failed: pid={0} err={1}", pid, err), "WARN");
                    return false;
                }

                w = new Worker
                {
                    Pid = pid,
                    Handle = h,
                    Fps = fps,
                    Stop = new ManualResetEvent(false)
                };
                w.Thread = new Thread(delegate() { Loop(w); });
                w.Thread.IsBackground = true;
                Workers[pid] = w;
                w.Thread.Start();
                changed = true;
                return true;
            }
        }

        private static void Loop(Worker w)
        {
            int cycle = 1000 / w.Fps;
            if (cycle < 2) cycle = 2;
            int run = Math.Max(1, cycle / 10);
            int suspend = Math.Max(1, cycle - run);

            while (!w.Stop.WaitOne(0))
            {
                if (NativeMethods.WaitForSingleObject(w.Handle, 0) == 0)
                {
                    w.Exited = true;
                    break;
                }

                int st = NativeMethods.NtSuspendProcess(w.Handle);
                if (st != 0)
                {
                    if (st == StatusProcessIsTerminating)
                    {
                        // 进程正在正常退出，不视为挂起被反作弊拒绝
                        w.Exited = true;
                        break;
                    }
                    w.Failed = true;
                    w.RetryAfterUtc = DateTime.UtcNow.AddSeconds(10);
                    AppLogger.Log(string.Format("Suspend failed: pid={0} status=0x{1:X8}", w.Pid, st), "WARN");
                    break;
                }
                if (!w.LoggedOk)
                {
                    w.LoggedOk = true;
                    AppLogger.Log(string.Format("Suspend active: pid={0} fps={1}", w.Pid, w.Fps), "INFO");
                }

                bool stopping = w.Stop.WaitOne(suspend);
                NativeMethods.NtResumeProcess(w.Handle);
                if (stopping) break;
                if (w.Stop.WaitOne(run)) break;
            }
        }

        public static void Stop(int pid)
        {
            lock (Sync) { StopUnlocked(pid); }
        }

        private static void StopUnlocked(int pid)
        {
            Worker w;
            if (!Workers.TryGetValue(pid, out w)) return;
            Workers.Remove(pid);

            try { w.Stop.Set(); } catch { }
            try { w.Thread.Join(2000); } catch { }
            try { NativeMethods.NtResumeProcess(w.Handle); } catch { }
            try { NativeMethods.CloseHandle(w.Handle); } catch { }
            try { w.Stop.Close(); } catch { }
        }

        public static void StopAll()
        {
            lock (Sync)
            {
                List<int> pids = new List<int>(Workers.Keys);
                for (int i = 0; i < pids.Count; i++) StopUnlocked(pids[i]);
            }
        }

        public static void Cleanup(HashSet<int> livePids)
        {
            lock (Sync)
            {
                List<int> dead = null;
                foreach (KeyValuePair<int, Worker> kv in Workers)
                {
                    if (!livePids.Contains(kv.Key) || kv.Value.Exited)
                    {
                        if (dead == null) dead = new List<int>();
                        dead.Add(kv.Key);
                    }
                }
                if (dead == null) return;
                for (int i = 0; i < dead.Count; i++) StopUnlocked(dead[i]);
            }
        }

        public static bool HasActiveWorkers()
        {
            lock (Sync)
            {
                foreach (Worker w in Workers.Values)
                {
                    if (!w.Failed && !w.Exited) return true;
                }
                return false;
            }
        }

        public static bool HasFailed(int pid)
        {
            lock (Sync)
            {
                Worker w;
                return Workers.TryGetValue(pid, out w) && w.Failed;
            }
        }
    }
}
