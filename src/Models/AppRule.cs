using System;
using System.Collections.Generic;
using System.Runtime.Serialization;

namespace GameMuteHelper.Models
{
    internal static class LimitMethods
    {
        public const string Smart = "smart";
        public const int DefaultBudgetPercent = 15;

        public static string Normalize(string m)
        {
            return Smart;
        }

        public static int Clamp(int v)
        {
            if (v < 1) v = 1;
            if (v > 100) v = 100;
            return v;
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
        [DataMember(EmitDefaultValue = false)] public bool? AutoMinimize { get; set; }
        [DataMember(EmitDefaultValue = false)] public string AudioMode { get; set; }
        [DataMember(EmitDefaultValue = false)] public int? AudioVolume { get; set; }

        public AppRule()
        {
            Name = "";
            Method = LimitMethods.Smart;
            Mute = true;
            LimitFps = false;
            Fps = LimitMethods.DefaultBudgetPercent;
            AutoMinimize = false;
            AudioMode = AudioModes.Mute;
            AudioVolume = AudioModes.DefaultVolume;
        }

        public bool MinimizeOnBackground
        {
            get { return AutoMinimize.HasValue && AutoMinimize.Value; }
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
            Version = "4.1";
            DebounceMs = 500;
            FadeMs = 500;
            Apps = new List<AppRule>();
        }
    }
}
