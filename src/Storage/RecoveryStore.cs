using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace GameMuteHelper.Storage
{
    [DataContract]
    internal sealed class RecoveryEntry
    {
        [DataMember] public string AppName { get; set; }
        [DataMember] public float OriginalVolume { get; set; }
        [DataMember] public bool OriginalMuted { get; set; }
        [DataMember] public long SavedUtcTicks { get; set; }
    }

    [DataContract]
    internal sealed class RecoveryFile
    {
        [DataMember] public List<RecoveryEntry> Entries { get; set; }
        public RecoveryFile() { Entries = new List<RecoveryEntry>(); }
    }

    // 崩溃安全恢复存储：记录我们尚未恢复的应用原始音量。
    // 即使程序被任务管理器强杀或电脑断电，重启后依然能识别被污染的音量并恢复到真实原值。
    internal static class RecoveryStore
    {
        private static readonly object Sync = new object();

        private static string GetPath()
        {
            if (string.IsNullOrEmpty(AppLogger.DataDir)) AppLogger.Init();
            return Path.Combine(AppLogger.DataDir, "recovery.json");
        }

        public static Dictionary<string, RecoveryEntry> Load()
        {
            Dictionary<string, RecoveryEntry> result = new Dictionary<string, RecoveryEntry>(StringComparer.OrdinalIgnoreCase);
            lock (Sync)
            {
                try
                {
                    string path = GetPath();
                    if (!File.Exists(path)) return result;
                    byte[] bytes = File.ReadAllBytes(path);
                    if (bytes.Length == 0) return result;

                    DataContractJsonSerializer ser = new DataContractJsonSerializer(typeof(RecoveryFile));
                    using (MemoryStream ms = new MemoryStream(bytes))
                    {
                        RecoveryFile file = ser.ReadObject(ms) as RecoveryFile;
                        if (file != null && file.Entries != null)
                        {
                            DateTime cutoff = DateTime.UtcNow.AddDays(-7);
                            for (int i = 0; i < file.Entries.Count; i++)
                            {
                                RecoveryEntry e = file.Entries[i];
                                if (e == null || string.IsNullOrEmpty(e.AppName)) continue;
                                if (e.SavedUtcTicks > 0 && new DateTime(e.SavedUtcTicks, DateTimeKind.Utc) < cutoff) continue;
                                if (e.OriginalVolume < 0.05f || e.OriginalVolume > 1f) e.OriginalVolume = 1f;
                                result[e.AppName] = e;
                            }
                        }
                    }
                }
                catch { }
            }
            return result;
        }

        public static void Save(Dictionary<string, RecoveryEntry> entries)
        {
            lock (Sync)
            {
                try
                {
                    string path = GetPath();
                    if (entries == null || entries.Count == 0)
                    {
                        if (File.Exists(path)) File.Delete(path);
                        return;
                    }

                    RecoveryFile file = new RecoveryFile();
                    foreach (RecoveryEntry e in entries.Values) file.Entries.Add(e);

                    DataContractJsonSerializer ser = new DataContractJsonSerializer(typeof(RecoveryFile));
                    using (MemoryStream ms = new MemoryStream())
                    {
                        ser.WriteObject(ms, file);
                        ConfigStore.AtomicWrite(path, ms.ToArray());
                    }
                }
                catch { }
            }
        }
    }
}
