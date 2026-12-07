using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace GameMuteHelper.Win32
{
    // 进程亲缘判定：
    // 1) 支持窗口进程与音频进程分离（如 MuMuPlayer\shell 与 MuMuPlayer\nx_device\12.0\shell、UE4/UE5 Client\Binaries\Win64）
    // 2) 严格排除系统外壳与常见游戏启动器（explorer、steam 等），避免切到桌面或启动器时误判游戏仍在前台
    // 3) 严格排除公共根目录（System32、Program Files、Desktop、Games 等），避免两个不同游戏误判同应用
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

        private static readonly HashSet<string> StructuralSubDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "shell", "nx_main", "nx_device", "vms", "bin", "bin32", "bin64", "binaries",
            "win", "win32", "win64", "x86", "x64", "x86_64", "client", "engine",
            "app", "resources", "runtime", "launcher", "game"
        };

        private static readonly HashSet<string> GenericLibraryFolderNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "games", "game", "steamapps", "common", "program files", "program files (x86)",
            "downloads", "desktop", "users", "windows", "system32", "syswow64", "appdata", "local", "roaming"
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

        private static bool IsSharedOrGenericDir(string dir)
        {
            if (string.IsNullOrEmpty(dir)) return true;
            string d = dir.TrimEnd('\\', '/');
            if (d.Length <= 2 && d.EndsWith(":")) return true;

            string leaf = Path.GetFileName(d);
            if (!string.IsNullOrEmpty(leaf) && GenericLibraryFolderNames.Contains(leaf))
                return true;

            string winDir = (Environment.GetFolderPath(Environment.SpecialFolder.Windows) ?? "").TrimEnd('\\', '/');
            if (winDir.Length > 0 && d.StartsWith(winDir, StringComparison.OrdinalIgnoreCase))
                return true;

            return false;
        }

        public static bool SameApp(int pidA, int pidB)
        {
            if (pidA <= 0 || pidB <= 0) return false;
            if (pidA == pidB) return true;

            string pathA = GetExePath(pidA);
            string pathB = GetExePath(pidB);

            // 只要任一方是系统外壳或通用启动器，绝不视为同一应用
            if (IsShellOrLauncher(pathA) || IsShellOrLauncher(pathB)) return false;

            if (pathA.Length > 0 && pathB.Length > 0)
            {
                if (string.Equals(pathA, pathB, StringComparison.OrdinalIgnoreCase)) return true;
                string rootA = ResolveAppRoot(Path.GetDirectoryName(pathA) ?? "");
                string rootB = ResolveAppRoot(Path.GetDirectoryName(pathB) ?? "");
                if (rootA.Length > 0 && !IsSharedOrGenericDir(rootA)
                    && string.Equals(rootA, rootB, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            if (OnAncestry(pidA, pidB) || OnAncestry(pidB, pidA)) return true;
            return false;
        }

        private static bool OnAncestry(int childPid, int ancestorPid)
        {
            int cur = childPid;
            for (int i = 0; i < 4 && cur > 0; i++)
            {
                cur = GetParentPid(cur);
                if (cur <= 0) break;
                if (cur == ancestorPid) return true;
                if (IsShellOrLauncher(GetExePath(cur))) break;
            }
            return false;
        }

        private static bool IsVersionFolder(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            if (char.IsDigit(name[0])) return true;
            if ((name[0] == 'v' || name[0] == 'V') && name.Length >= 2 && char.IsDigit(name[1])) return true;
            if (name.StartsWith("app-", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        // 向上最多 4 级剥离引擎/版本/架构子目录，定位到应用独立安装根目录
        private static string ResolveAppRoot(string dir)
        {
            if (string.IsNullOrEmpty(dir)) return "";
            string d = dir.TrimEnd('\\', '/');
            for (int i = 0; i < 4; i++)
            {
                string parent = Path.GetDirectoryName(d);
                if (string.IsNullOrEmpty(parent) || IsSharedOrGenericDir(parent)) break;
                string leaf = Path.GetFileName(d);
                if (StructuralSubDirs.Contains(leaf) || IsVersionFolder(leaf))
                {
                    d = parent;
                }
                else break;
            }
            return d;
        }
    }
}
