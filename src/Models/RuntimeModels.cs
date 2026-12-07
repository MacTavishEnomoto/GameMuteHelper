using System;
using System.Collections.Generic;

namespace GameMuteHelper.Models
{
    internal sealed class AudioSessionInfo
    {
        public string DeviceId;
        public string InstanceId;
        public uint Pid;
        public int State; // 0=Inactive, 1=Active, 2=Expired
        public bool Muted;
        public float Volume;
    }

    internal enum AppStatusTone
    {
        Neutral,
        Active,
        Throttled
    }

    internal sealed class AppStatusBadge
    {
        public readonly string Text;
        public readonly AppStatusTone Tone;

        public AppStatusBadge(string text, AppStatusTone tone)
        {
            Text = text ?? "—";
            Tone = tone;
        }
    }

    internal sealed class RunningAppInfo
    {
        public string ProcessName;
        public string WindowTitle;
        public string ExePath;
        public bool HasAudioSession;
    }

    // 引擎发布给 UI 的不可变状态快照（杜绝 UI 线程与引擎线程共享可变集合）
    internal sealed class EngineSnapshot
    {
        public bool IsPaused;
        public bool IsThrottling;
        public int RuleCount;
        public int DebounceMs;
        public int FadeMs;
        public Dictionary<string, AppRule> Rules;
        public Dictionary<string, AppStatusBadge> Badges;
        public HashSet<string> LiveProcessNames;
        public Dictionary<string, RunningAppInfo> RunningApps;
    }
}
