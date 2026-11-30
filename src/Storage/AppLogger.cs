using System;
using System.IO;
using System.Text;

namespace GameMuteHelper.Storage
{
    internal static class AppLogger
    {
        public static string DataDir { get; private set; }
        public static string ConfigPath { get; private set; }
        public static string LogPath { get; private set; }

        private static readonly object Sync = new object();

        public static void Init()
        {
            lock (Sync)
            {
                DataDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "GameMuteHelper");
                if (!Directory.Exists(DataDir)) Directory.CreateDirectory(DataDir);
                ConfigPath = Path.Combine(DataDir, "config.json");
                LogPath = Path.Combine(DataDir, "app.log");
            }
        }

        public static void Log(string msg, string level)
        {
            lock (Sync)
            {
                try
                {
                    if (string.IsNullOrEmpty(LogPath)) Init();
                    if (File.Exists(LogPath))
                    {
                        FileInfo fi = new FileInfo(LogPath);
                        if (fi.Length > 524288)
                        {
                            string bak = LogPath + ".old";
                            if (File.Exists(bak)) File.Delete(bak);
                            File.Move(LogPath, bak);
                        }
                    }
                    string line = string.Format("[{0}] [{1}] {2}{3}",
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), level, msg, Environment.NewLine);
                    File.AppendAllText(LogPath, line, Encoding.UTF8);
                }
                catch { }
            }
        }

        public static void Log(string msg) { Log(msg, "INFO"); }
    }
}
