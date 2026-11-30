using System;
using System.Collections.Generic;
using System.Runtime.Serialization;

namespace GameMuteHelper.Models
{
    internal static class LimitMethods
    {
        public const string Cpu = "cpu";
        public const string Suspend = "suspend";

        public static string Normalize(string m)
        {
            if (string.Equals(m, Cpu, StringComparison.OrdinalIgnoreCase)) return Cpu;
            if (string.Equals(m, Suspend, StringComparison.OrdinalIgnoreCase)) return Suspend;
            return Cpu;
        }

        public static bool IsCpu(string m) { return Normalize(m) == Cpu; }
        public static bool IsSuspend(string m) { return Normalize(m) == Suspend; }

        public static int Clamp(string m, int v)
        {
            int max = IsCpu(m) ? 100 : 240;
            if (v < 1) v = 1;
            if (v > max) v = max;
            return v;
        }

        public static string ShortLabel(string m)
        {
            return IsSuspend(m) ? "挂起" : "CPU";
        }

        public static string DisplayValue(string m, int v)
        {
            return IsCpu(m) ? v + "%" : v.ToString();
        }
    }

    internal static class AudioModes
    {
        public const string Mute = "mute";
        public const string Attenuate = "attenuate";

        public const int MinVolumePercent = 5;
        public const int MaxVolumePercent = 90;
        public const int DefaultVolume = 30;

        public static string Normalize(string m)
        {
            return string.Equals(m, Attenuate, StringComparison.OrdinalIgnoreCase) ? Attenuate : Mute;
        }

        public static bool IsAttenuate(string m)
        {
            return Normalize(m) == Attenuate;
        }

        public static int ClampVolume(int v)
        {
            if (v < MinVolumePercent) v = MinVolumePercent;
            if (v > MaxVolumePercent) v = MaxVolumePercent;
            return v;
        }

        public static string ShortLabel(string m)
        {
            return IsAttenuate(m) ? "降低音量" : "完全静音";
        }
    }

    [DataContract]
    internal class AppRule
    {
        [DataMember] public string Name { get; set; }
        [DataMember] public string Method { get; set; }
        [DataMember] public bool Mute { get; set; }
        [DataMember] public bool LimitFps { get; set; }
        [DataMember] public int Fps { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool? SuspendFallbackCpu { get; set; }
        [DataMember(EmitDefaultValue = false)] public string AudioMode { get; set; }
        [DataMember(EmitDefaultValue = false)] public int? AudioVolume { get; set; }

        public AppRule()
        {
            Name = "";
            Method = LimitMethods.Cpu;
            Mute = true;
            LimitFps = false;
            Fps = 5;
            SuspendFallbackCpu = true;
            AudioMode = AudioModes.Mute;
            AudioVolume = AudioModes.DefaultVolume;
        }

        public bool FallbackToCpu
        {
            get { return !SuspendFallbackCpu.HasValue || SuspendFallbackCpu.Value; }
        }

        public int EffectiveVolumePercent
        {
            get { return AudioModes.ClampVolume(AudioVolume.HasValue ? AudioVolume.Value : AudioModes.DefaultVolume); }
        }
    }

    [DataContract]
    internal class ConfigData
    {
        [DataMember] public string Version { get; set; }
        [DataMember] public int DebounceMs { get; set; }
        [DataMember] public int FadeMs { get; set; }
        [DataMember] public List<AppRule> Apps { get; set; }

        // Legacy fields kept only for automatic migration
        [DataMember(EmitDefaultValue = false)] public List<string> Watch { get; set; }
        [DataMember(EmitDefaultValue = false)] public int? TargetFps { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool? LimitFps { get; set; }

        public ConfigData()
        {
            Version = "4.0";
            DebounceMs = 500;
            FadeMs = 500;
            Apps = new List<AppRule>();
        }
    }
}
