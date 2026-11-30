using System;
using System.Diagnostics;
using System.Windows.Forms;
using GameMuteHelper.Storage;

namespace GameMuteHelper.Win32
{
    internal static class AutostartManager
    {
        private const string TaskName = "GameMuteHelper";

        private static int RunSchtasks(string args)
        {
            ProcessStartInfo psi = new ProcessStartInfo("schtasks.exe", args);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            using (Process p = Process.Start(psi))
            {
                if (!p.WaitForExit(5000))
                {
                    try { p.Kill(); } catch { }
                    return -1;
                }
                return p.ExitCode;
            }
        }

        private static string RunSchtasksOutput(string args, out int exitCode)
        {
            exitCode = -1;
            ProcessStartInfo psi = new ProcessStartInfo("schtasks.exe", args);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            using (Process p = Process.Start(psi))
            {
                string output = p.StandardOutput.ReadToEnd();
                if (!p.WaitForExit(5000))
                {
                    try { p.Kill(); } catch { }
                    return "";
                }
                exitCode = p.ExitCode;
                return output ?? "";
            }
        }

        public static bool IsEnabled()
        {
            try { return RunSchtasks("/Query /TN \"" + TaskName + "\"") == 0; }
            catch { return false; }
        }

        public static string GetRegisteredExePath()
        {
            try
            {
                int code;
                string xml = RunSchtasksOutput("/Query /TN \"" + TaskName + "\" /XML", out code);
                if (code != 0 || string.IsNullOrEmpty(xml)) return "";
                int s = xml.IndexOf("<Command>", StringComparison.OrdinalIgnoreCase);
                if (s < 0) return "";
                s += "<Command>".Length;
                int e = xml.IndexOf("</Command>", s, StringComparison.OrdinalIgnoreCase);
                if (e < 0) return "";
                return xml.Substring(s, e - s).Trim().Trim('"');
            }
            catch { return ""; }
        }

        public static bool SyncPathIfEnabled(bool isAdmin)
        {
            try
            {
                if (!IsEnabled()) return false;
                string currentExe = (Application.ExecutablePath ?? "").Trim().Trim('"');
                string registered = GetRegisteredExePath();
                if (string.IsNullOrEmpty(currentExe)) return false;
                if (string.Equals(registered, currentExe, StringComparison.OrdinalIgnoreCase)) return false;

                bool ok = SetEnabled(true, isAdmin);
                AppLogger.Log(string.Format("Autostart path synced: '{0}' -> '{1}' (ok={2})",
                    registered, currentExe, ok), ok ? "INFO" : "WARN");
                return ok;
            }
            catch (Exception ex)
            {
                AppLogger.Log("Autostart sync error: " + ex.Message, "WARN");
                return false;
            }
        }

        public static bool SetEnabled(bool enable, bool isAdmin)
        {
            try
            {
                if (enable)
                {
                    string exe = Application.ExecutablePath;
                    string rl = isAdmin ? "HIGHEST" : "LIMITED";
                    string args = string.Format("/Create /F /SC ONLOGON /RL {0} /TN \"{1}\" /TR \"\\\"{2}\\\" -Background\"",
                        rl, TaskName, exe);
                    return RunSchtasks(args) == 0;
                }
                else
                {
                    RunSchtasks("/Delete /F /TN \"" + TaskName + "\"");
                    return true;
                }
            }
            catch (Exception ex)
            {
                AppLogger.Log("Autostart error: " + ex.Message, "ERROR");
                return false;
            }
        }
    }
}
