using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization.Json;
using GameMuteHelper.Models;

namespace GameMuteHelper.Storage
{
    internal static class ConfigStore
    {
        private static readonly object Sync = new object();

        public static ConfigData Load()
        {
            ConfigData data = new ConfigData();
            lock (Sync)
            {
                try
                {
                    if (string.IsNullOrEmpty(AppLogger.ConfigPath)) AppLogger.Init();
                    if (!File.Exists(AppLogger.ConfigPath)) return data;
                    byte[] bytes = File.ReadAllBytes(AppLogger.ConfigPath);
                    if (bytes.Length == 0) return data;

                    int offset = (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) ? 3 : 0;
                    DataContractJsonSerializerSettings settings = new DataContractJsonSerializerSettings();
                    settings.UseSimpleDictionaryFormat = true;
                    DataContractJsonSerializer ser = new DataContractJsonSerializer(typeof(ConfigData), settings);
                    using (MemoryStream ms = new MemoryStream(bytes, offset, bytes.Length - offset))
                    {
                        ConfigData loaded = ser.ReadObject(ms) as ConfigData;
                        if (loaded != null) data = loaded;
                    }

                    Normalize(data);
                }
                catch (Exception ex)
                {
                    AppLogger.Log("Load config failed: " + ex.Message, "ERROR");
                }
            }
            return data;
        }

        public static void Save(ConfigData data)
        {
            if (data == null) return;
            lock (Sync)
            {
                try
                {
                    if (string.IsNullOrEmpty(AppLogger.ConfigPath)) AppLogger.Init();
                    data.Version = "5.0";
                    data.Watch = null;
                    data.TargetFps = null;
                    data.LimitFps = null;

                    DataContractJsonSerializerSettings settings = new DataContractJsonSerializerSettings();
                    settings.UseSimpleDictionaryFormat = true;
                    DataContractJsonSerializer ser = new DataContractJsonSerializer(typeof(ConfigData), settings);
                    using (MemoryStream ms = new MemoryStream())
                    {
                        ser.WriteObject(ms, data);
                        AtomicWrite(AppLogger.ConfigPath, ms.ToArray());
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Log("Save config failed: " + ex.Message, "ERROR");
                }
            }
        }

        public static void AtomicWrite(string path, byte[] bytes)
        {
            string tmpPath = path + ".tmp";
            File.WriteAllBytes(tmpPath, bytes);
            if (File.Exists(path))
            {
                try
                {
                    File.Replace(tmpPath, path, null);
                }
                catch
                {
                    File.Copy(tmpPath, path, true);
                    try { File.Delete(tmpPath); } catch { }
                }
            }
            else
            {
                File.Move(tmpPath, path);
            }
        }

        private static void Normalize(ConfigData data)
        {
            if (data.Apps == null) data.Apps = new List<AppRule>();

            if (data.DebounceMs < 0) data.DebounceMs = 0;
            if (data.DebounceMs > 5000) data.DebounceMs = 5000;
            if (data.FadeMs < 0) data.FadeMs = 0;
            if (data.FadeMs > 5000) data.FadeMs = 5000;

            if (data.Apps.Count == 0 && data.Watch != null && data.Watch.Count > 0)
            {
                bool legacyLimit = data.LimitFps.HasValue && data.LimitFps.Value;
                for (int i = 0; i < data.Watch.Count; i++)
                {
                    string w = data.Watch[i];
                    if (string.IsNullOrEmpty(w)) continue;
                    data.Apps.Add(new AppRule { Name = w, Mute = true, LimitFps = legacyLimit });
                }
                data.Watch = null;
                data.TargetFps = null;
                data.LimitFps = null;
            }

            for (int i = 0; i < data.Apps.Count; i++)
            {
                AppRule r = data.Apps[i];
                bool wasLegacyMute = string.Equals(r.AudioMode, "mute", StringComparison.OrdinalIgnoreCase);
                r.AudioVolume = wasLegacyMute
                    ? AudioModes.MinVolumePercent
                    : AudioModes.ClampVolume(r.AudioVolume.HasValue ? r.AudioVolume.Value : AudioModes.DefaultVolume);
                if (!r.AutoMinimize.HasValue) r.AutoMinimize = false;
                // 清理旧版残留字段，下次保存即输出干净 JSON
                r.Method = null;
                r.Fps = 0;
                r.AudioMode = null;
            }
        }
    }
}
