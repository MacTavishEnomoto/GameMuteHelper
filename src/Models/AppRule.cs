using System;
using System.Collections.Generic;
using System.Runtime.Serialization;

namespace GameMuteHelper.Models
{
    internal static class AudioModes
    {
        public const string Attenuate = "attenuate";

        public const int MinVolumePercent = 1;
        public const int MaxVolumePercent = 90;
        public const int DefaultVolume = 30;

        public static int ClampVolume(int v)
        {
            if (v < MinVolumePercent) v = MinVolumePercent;
            if (v > MaxVolumePercent) v = MaxVolumePercent;
            return v;
        }
    }

    [DataContract]
    internal class AppRule
    {
        [DataMember] public string Name { get; set; }
        [DataMember] public bool Mute { get; set; }
        [DataMember] public bool LimitFps { get; set; }
        [DataMember(EmitDefaultValue = false)] public bool? AutoMinimize { get; set; }
        [DataMember(EmitDefaultValue = false)] public int? AudioVolume { get; set; }

        // Legacy fields kept only for smooth migration from older configs
        [DataMember(EmitDefaultValue = false)] public string Method { get; set; }
        [DataMember(EmitDefaultValue = false)] public int Fps { get; set; }
        [DataMember(EmitDefaultValue = false)] public string AudioMode { get; set; }

        public AppRule()
        {
            Name = "";
            Mute = true;
            LimitFps = false;
            AutoMinimize = false;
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

        public AppRule Clone()
        {
            return new AppRule
            {
                Name = Name,
                Mute = Mute,
                LimitFps = LimitFps,
                AutoMinimize = AutoMinimize,
                AudioVolume = AudioVolume
            };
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
            Version = "5.0";
            DebounceMs = 500;
            FadeMs = 500;
            Apps = new List<AppRule>();
        }
    }
}
