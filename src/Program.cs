using System;
using System.Diagnostics;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;
using GameMuteHelper.Core;
using GameMuteHelper.Storage;
using GameMuteHelper.UI;
using GameMuteHelper.Win32;

[assembly: System.Reflection.AssemblyTitle("GameMuteHelper")]
[assembly: System.Reflection.AssemblyDescription("后台失焦自动静音/降音量与 CPU 配额限帧助手")]
[assembly: System.Reflection.AssemblyProduct("GameMuteHelper")]
[assembly: System.Reflection.AssemblyVersion("4.0.0.0")]
[assembly: System.Reflection.AssemblyFileVersion("4.0.0.0")]

namespace GameMuteHelper
{
    internal static class Program
    {
        private const string MutexName = @"Local\GameMuteHelper_CSharp_v3_Mutex";
        private const string ShowEventName = @"Local\GameMuteHelper_CSharp_v3_Show";

        [STAThread]
        private static void Main(string[] args)
        {
            bool background = false;
            bool noElevate = false;
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i] ?? "";
                if (a.Equals("-Background", StringComparison.OrdinalIgnoreCase) || a.Equals("--background", StringComparison.OrdinalIgnoreCase))
                    background = true;
                if (a.Equals("-NoElevate", StringComparison.OrdinalIgnoreCase) || a.Equals("--no-elevate", StringComparison.OrdinalIgnoreCase))
                    noElevate = true;
            }

            if (!IsAdministrator() && !noElevate)
            {
                try
                {
                    ProcessStartInfo psi = new ProcessStartInfo();
                    psi.FileName = Application.ExecutablePath;
                    psi.UseShellExecute = true;
                    psi.Verb = "runas";
                    if (background) psi.Arguments = "-Background";
                    Process.Start(psi);
                    return;
                }
                catch { }
            }

            bool createdNew;
            using (Mutex mutex = new Mutex(true, MutexName, out createdNew))
            using (EventWaitHandle showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName))
            {
                if (!createdNew)
                {
                    try { showEvent.Set(); } catch { }
                    return;
                }

                NativeMethods.EnableDpiAwareness();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs ue)
                {
                    try { AppLogger.Log("Fatal: " + (ue != null && ue.ExceptionObject != null ? ue.ExceptionObject.ToString() : "?"), "ERROR"); } catch { }
                    try { ProcessSuspender.StopAll(); } catch { }
                    try { CpuQuotaLimiter.RestoreAll(); } catch { }
                };
                Application.ThreadException += delegate(object s, ThreadExceptionEventArgs te)
                {
                    try { AppLogger.Log("UI error: " + (te != null && te.Exception != null ? te.Exception.ToString() : "?"), "ERROR"); } catch { }
                    try { ProcessSuspender.StopAll(); } catch { }
                };
                AppDomain.CurrentDomain.ProcessExit += delegate
                {
                    try { ProcessSuspender.StopAll(); } catch { }
                    try { CpuQuotaLimiter.RestoreAll(); } catch { }
                };

                bool debugPriv = ProcessPrivileges.EnableDebugPrivilege();
                AppLogger.Init();
                AppLogger.Log(string.Format("Starting GameMuteHelper v4.0 (Admin={0}, Background={1}, 64Bit={2}, SeDebug={3})",
                    IsAdministrator(), background, Environment.Is64BitProcess, debugPriv));

                MainForm form = new MainForm(showEvent, background, IsAdministrator());
                if (background)
                {
                    Application.Run();
                }
                else
                {
                    Application.Run(form);
                }
            }
        }

        public static bool IsAdministrator()
        {
            try
            {
                using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                {
                    WindowsPrincipal principal = new WindowsPrincipal(id);
                    return principal.IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch { return false; }
        }
    }
}
