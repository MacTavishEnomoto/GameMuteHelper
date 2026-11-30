using System;

namespace GameMuteHelper.Models
{
    internal sealed class AudioSessionInfo
    {
        public uint Pid;
        public string InstanceId;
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
        public string Text;
        public AppStatusTone Tone;

        public AppStatusBadge(string text, AppStatusTone tone)
        {
            Text = text ?? "—";
            Tone = tone;
        }
    }
}
