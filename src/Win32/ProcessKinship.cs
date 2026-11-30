using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace GameMuteHelper.Win32
{
    // 进程亲缘判定：处理「主窗口进程与音频进程分离」的场景（如 MuMuPlayer 与 MuMuNxDevice），
    // 同时严格排除系统外壳与常见游戏启动器（explorer、steam 等），避免切到桌面或启动器时误判仍在游戏前台。
    internal static class ProcessKinship
    {
        private const uint ProcessQueryLimitedInformation = 0x1000;

        private static readonly HashSet<string> ShellAndLauncherNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "explorer", "shellexperiencehost", "startmenuexperiencehost", "searchhost", "searchapp",
            "applicationframehost", "dwm", "taskmgr", "svchost", "services", "winlogon", "csrss",
            "cmd", "powershell", "pwsh", "windowsterminal", "wt", "conhost",
            "steam", "steamwebhelper", "epicgameslauncher", "wegame", "tgp_daemon",
            "battle.net", "eaapp", "eadesktop", "upc", "ubisoftconnect", "gog galaxy",
            "hyp", "launcher", "mihoyolauncher"
        };

        private static readonly object Sync = new object();
        private static readonly Dictionary<int, string> ExePathByPid = new Dictionary<int, string>();
        private static readonly Dictionary<int, int> ParentByPid = new Dictionary<int, int>();
        private static DateTime _cacheClearedUtc = DateTime.UtcNow;

        private static void EnsureCacheFreshUnlocked()
        {
            if ((DateTime.UtcNow - _cacheClearedUtc).TotalSeconds > 30)
            {
                ExePathByPid.Clear();
                ParentByPid.Clear();
                _cacheClearedUtc = DateTime.UtcNow;
            }
        }

        public static int GetParentPid(int pid)
        {
            if (pid <= 0) return 0;
            lock (Sync)
            {
                EnsureCacheFreshUnlocked();
                int cached;
                if (ParentByPid.TryGetValue(pid, out cached)) return cached;
            }

            int ppid = 0;
            IntPtr h = NativeMethods.OpenProcess(ProcessQueryLimitedInformation, false, pid);
            if (h != IntPtr.Zero)
            {
                try
                {
                    NativeMethods.ProcessBasicInformation pbi = new NativeMethods.ProcessBasicInformation();
                    int size;
                    if (NativeMethods.NtQueryInformationProcess(
                        h, 0, ref pbi, Marshal.SizeOf(typeof(NativeMethods.ProcessBasicInformation)), out size) == 0)
                    {
                        ppid = (int)pbi.InheritedFromUniquePid;
                    }
                }
                catch { }
                finally { NativeMethods.CloseHandle(h); }
            }

            lock (Sync) { ParentByPid[pid] = ppid; }
            return ppid;
        }

        public static string GetExePath(int pid)
        {
            if (pid <= 0) return "";
            lock (Sync)
            {
                EnsureCacheFreshUnlocked();
                string cached;
                if (ExePathByPid.TryGetValue(pid, out cached)) return cached;
            }

            string path = "";
            IntPtr h = NativeMethods.OpenProcess(ProcessQueryLimitedInformation, false, pid);
            if (h != IntPtr.Zero)
            {
                try
                {
                    StringBuilder sb = new StringBuilder(1024);
                    int len = sb.Capacity;
                    if (NativeMethods.QueryFullProcessImageName(h, 0, sb, ref len))
                        path = sb.ToString();
                }
                catch { }
                finally { NativeMethods.CloseHandle(h); }
            }

            lock (Sync) { ExePathByPid[pid] = path; }
            return path;
        }

        private static bool IsShellOrLauncher(string exePath)
        {
            if (string.IsNullOrEmpty(exePath)) return false;
            string name = Path.GetFileNameWithoutExtension(exePath);
            return !string.IsNullOrEmpty(name) && ShellAndLauncherNames.Contains(name);
        }

        private static bool IsSharedSystemOrRootDir(string dir)
        {
            if (string.IsNullOrEmpty(dir)) return true;
            string d = dir.TrimEnd('\\', '/');
            if (d.Length <= 2 && d.EndsWith(":")) return true;

            string winDir = (Environment.GetFolderPath(Environment.SpecialFolder.Windows) ?? "").TrimEnd('\\', '/');
            if (winDir.Length > 0 &&
                (d.Equals(winDir, StringComparison.OrdinalIgnoreCase)
                 || d.Equals(Path.Combine(winDir, "System32"), StringComparison.OrdinalIgnoreCase)
                 || d.Equals(Path.Combine(winDir, "SysWOW64"), StringComparison.OrdinalIgnoreCase)))
                return true;

            string pf = (Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) ?? "").TrimEnd('\\', '/');
            string pf86 = (Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) ?? "").TrimEnd('\\', '/');
            string desktop = (Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory) ?? "").TrimEnd('\\', '/');
            string localApp = (Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) ?? "").TrimEnd('\\', '/');
            if ((pf.Length > 0 && d.Equals(pf, StringComparison.OrdinalIgnoreCase))
                || (pf86.Length > 0 && d.Equals(pf86, StringComparison.OrdinalIgnoreCase))
                || (desktop.Length > 0 && d.Equals(desktop, StringComparison.OrdinalIgnoreCase))
                || (localApp.Length > 0 && d.Equals(localApp, StringComparison.OrdinalIgnoreCase)))
                return true;

            return false;
        }

        public static bool SameApp(int fgPid, int targetPid)
        {
            if (fgPid <= 0 || targetPid <= 0) return false;
            if (fgPid == targetPid) return true;

            string fgPath = GetExePath(fgPid);
            string myPath = GetExePath(targetPid);

            // 前台是桌面/资源管理器/Steam/通用启动器时，绝不视为游戏本身仍在前台
            if (IsShellOrLauncher(fgPath)) return false;

            if (fgPath.Length > 0 && myPath.Length > 0)
            {
                if (string.Equals(fgPath, myPath, StringComparison.OrdinalIgnoreCase)) return true;
                string fgDir = Path.GetDirectoryName(fgPath) ?? "";
                string myDir = Path.GetDirectoryName(myPath) ?? "";
                string fgRoot = RootOf(fgDir);
                string myRoot = RootOf(myDir);
                if (fgRoot.Length > 0 && !IsSharedSystemOrRootDir(fgRoot)
                    && string.Equals(fgRoot, myRoot, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            // 仅在非外壳/非启动器进程之间检查父子链（最多 3 级）
            if (OnAncestry(fgPid, targetPid) || OnAncestry(targetPid, fgPid)) return true;
            return false;
        }

        private static bool OnAncestry(int childPid, int ancestorPid)
        {
            int cur = childPid;
            for (int i = 0; i < 3 && cur > 0; i++)
            {
                cur = GetParentPid(cur);
                if (cur <= 0) break;
                if (cur == ancestorPid) return true;
                if (IsShellOrLauncher(GetExePath(cur))) break;
            }
            return false;
        }

        private static string RootOf(string dir)
        {
            if (dir.Length == 0) return "";
            string d = dir.TrimEnd('\\', '/');
            for (int i = 0; i < 2; i++)
            {
                string parent = Path.GetDirectoryName(d);
                if (string.IsNullOrEmpty(parent)) break;
                string leaf = Path.GetFileName(d);
                if (leaf.Equals("shell", StringComparison.OrdinalIgnoreCase)
                    || leaf.Equals("nx_main", StringComparison.OrdinalIgnoreCase)
                    || leaf.Equals("nx_device", StringComparison.OrdinalIgnoreCase)
                    || leaf.Equals("bin", StringComparison.OrdinalIgnoreCase)
                    || leaf.Equals("win", StringComparison.OrdinalIgnoreCase)
                    || leaf.Equals("x64", StringComparison.OrdinalIgnoreCase)
                    || leaf.Equals("bin64", StringComparison.OrdinalIgnoreCase))
                {
                    d = parent;
                }
                else break;
            }
            return d;
        }
    }
}
