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
                    data.Version = "4.0";
                    data.Watch = null;
                    data.TargetFps = null;
                    data.LimitFps = null;

                    DataContractJsonSerializerSettings settings = new DataContractJsonSerializerSettings();
                    settings.UseSimpleDictionaryFormat = true;
                    DataContractJsonSerializer ser = new DataContractJsonSerializer(typeof(ConfigData), settings);
                    using (MemoryStream ms = new MemoryStream())
                    {
                        ser.WriteObject(ms, data);
                        byte[] bytes = ms.ToArray();
                        string tmpPath = AppLogger.ConfigPath + ".tmp";
                        File.WriteAllBytes(tmpPath, bytes);
                        if (File.Exists(AppLogger.ConfigPath))
                        {
                            try
                            {
                                File.Replace(tmpPath, AppLogger.ConfigPath, null);
                            }
                            catch
                            {
                                File.Copy(tmpPath, AppLogger.ConfigPath, true);
                                try { File.Delete(tmpPath); } catch { }
                            }
                        }
                        else
                        {
                            File.Move(tmpPath, AppLogger.ConfigPath);
                        }
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Log("Save config failed: " + ex.Message, "ERROR");
                }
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
                int legacyFps = (data.TargetFps.HasValue && data.TargetFps.Value >= 1 && data.TargetFps.Value <= 240)
                    ? data.TargetFps.Value : 5;
                bool legacyLimit = data.LimitFps.HasValue && data.LimitFps.Value;
                for (int i = 0; i < data.Watch.Count; i++)
                {
                    string w = data.Watch[i];
                    if (string.IsNullOrEmpty(w)) continue;
                    data.Apps.Add(new AppRule { Name = w, Mute = true, LimitFps = legacyLimit, Fps = legacyFps });
                }
                data.Watch = null;
                data.TargetFps = null;
                data.LimitFps = null;
            }

            for (int i = 0; i < data.Apps.Count; i++)
            {
                AppRule r = data.Apps[i];
                r.Method = LimitMethods.Normalize(r.Method);
                r.Fps = LimitMethods.Clamp(r.Fps);
                // 旧配置里的完全静音自动迁移为 1% 音量
                bool wasLegacyMute = string.Equals(r.AudioMode, "mute", StringComparison.OrdinalIgnoreCase);
                r.AudioMode = AudioModes.Attenuate;
                r.AudioVolume = wasLegacyMute
                    ? AudioModes.MinVolumePercent
                    : AudioModes.ClampVolume(r.AudioVolume.HasValue ? r.AudioVolume.Value : AudioModes.DefaultVolume);
                if (!r.AutoMinimize.HasValue) r.AutoMinimize = false;
            }
        }
    }
}
