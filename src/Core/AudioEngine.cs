using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using GameMuteHelper.Models;

namespace GameMuteHelper.Core
{
    internal static class AudioEngine
    {
        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class MMDeviceEnumeratorComObject { }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
        private interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
            [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
            [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
            [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr client);
            [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr client);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E")]
        private interface IMMDeviceCollection
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int Item(uint index, out IMMDevice device);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("D666063F-1587-4E43-81F1-B948E807363F")]
        private interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
            [PreserveSig] int OpenPropertyStore(int access, out IntPtr props);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
            [PreserveSig] int GetState(out int state);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8")]
        private interface IAudioSessionEnumerator
        {
            [PreserveSig] int GetCount(out int count);
            [PreserveSig] int GetSession(int index, out IAudioSessionControl session);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD")]
        private interface IAudioSessionControl
        {
            [PreserveSig] int GetState(out int state);
            [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
            [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string name, ref Guid eventContext);
            [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string path);
            [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string path, ref Guid eventContext);
            [PreserveSig] int GetGroupingParam(out Guid grouping);
            [PreserveSig] int SetGroupingParam(ref Guid grouping, ref Guid eventContext);
            [PreserveSig] int RegisterAudioSessionNotification(IntPtr client);
            [PreserveSig] int UnregisterAudioSessionNotification(IntPtr client);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D")]
        private interface IAudioSessionControl2
        {
            [PreserveSig] int GetState(out int state);
            [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
            [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string name, ref Guid eventContext);
            [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string path);
            [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string path, ref Guid eventContext);
            [PreserveSig] int GetGroupingParam(out Guid grouping);
            [PreserveSig] int SetGroupingParam(ref Guid grouping, ref Guid eventContext);
            [PreserveSig] int RegisterAudioSessionNotification(IntPtr client);
            [PreserveSig] int UnregisterAudioSessionNotification(IntPtr client);
            [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
            [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
            [PreserveSig] int GetProcessId(out uint pid);
            [PreserveSig] int IsSystemSoundsSession();
            [PreserveSig] int SetDuckingPreference(bool optOut);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F")]
        private interface IAudioSessionManager2
        {
            [PreserveSig] int GetAudioSessionControl(ref Guid audioSessionGuid, int streamFlags, out IAudioSessionControl sessionControl);
            [PreserveSig] int GetSimpleAudioVolume(ref Guid audioSessionGuid, int streamFlags, out ISimpleAudioVolume audioVolume);
            [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessionEnum);
            [PreserveSig] int RegisterSessionNotification(IntPtr client);
            [PreserveSig] int UnregisterSessionNotification(IntPtr client);
            [PreserveSig] int RegisterDuckNotification([MarshalAs(UnmanagedType.LPWStr)] string sessionId, IntPtr client);
            [PreserveSig] int UnregisterDuckNotification(IntPtr client);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8")]
        private interface ISimpleAudioVolume
        {
            [PreserveSig] int SetMasterVolume(float level, ref Guid eventContext);
            [PreserveSig] int GetMasterVolume(out float level);
            [PreserveSig] int SetMute(bool mute, ref Guid eventContext);
            [PreserveSig] int GetMute(out bool mute);
        }

        private static void SafeRelease(object comObj)
        {
            if (comObj != null && Marshal.IsComObject(comObj))
            {
                try { Marshal.ReleaseComObject(comObj); } catch { }
            }
        }

        private static void CollectDeviceSessions(IMMDevice device, List<AudioSessionInfo> result)
        {
            IAudioSessionManager2 mgr = null;
            IAudioSessionEnumerator se = null;
            try
            {
                object obj;
                Guid iid = typeof(IAudioSessionManager2).GUID;
                if (device.Activate(ref iid, 0x17, IntPtr.Zero, out obj) != 0 || obj == null) return;
                mgr = obj as IAudioSessionManager2;
                if (mgr == null) return;
                if (mgr.GetSessionEnumerator(out se) != 0 || se == null) return;

                int count;
                se.GetCount(out count);
                for (int i = 0; i < count; i++)
                {
                    IAudioSessionControl ctl = null;
                    try
                    {
                        if (se.GetSession(i, out ctl) != 0 || ctl == null) continue;
                        int state;
                        if (ctl.GetState(out state) == 0 && state == 2) continue; // Skip expired
                        IAudioSessionControl2 c2 = ctl as IAudioSessionControl2;
                        uint pid = 0;
                        string inst = "";
                        if (c2 != null)
                        {
                            c2.GetProcessId(out pid);
                            c2.GetSessionInstanceIdentifier(out inst);
                        }
                        ISimpleAudioVolume vol = ctl as ISimpleAudioVolume;
                        bool muted = false;
                        float volume = 1f;
                        if (vol != null)
                        {
                            vol.GetMute(out muted);
                            vol.GetMasterVolume(out volume);
                        }
                        result.Add(new AudioSessionInfo
                        {
                            Pid = pid,
                            InstanceId = inst ?? "",
                            Muted = muted,
                            Volume = volume
                        });
                    }
                    finally { SafeRelease(ctl); }
                }
            }
            catch { }
            finally
            {
                SafeRelease(se);
                SafeRelease(mgr);
            }
        }

        public static List<AudioSessionInfo> GetSessions()
        {
            List<AudioSessionInfo> result = new List<AudioSessionInfo>();
            IMMDeviceEnumerator enumerator = null;
            IMMDeviceCollection collection = null;
            try
            {
                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                if (enumerator.EnumAudioEndpoints(0, 1, out collection) == 0 && collection != null)
                {
                    uint devCount;
                    if (collection.GetCount(out devCount) == 0 && devCount > 0)
                    {
                        for (uint d = 0; d < devCount; d++)
                        {
                            IMMDevice device = null;
                            try
                            {
                                if (collection.Item(d, out device) == 0 && device != null)
                                    CollectDeviceSessions(device, result);
                            }
                            finally { SafeRelease(device); }
                        }
                        return result;
                    }
                }

                IMMDevice defDevice = null;
                try
                {
                    if (enumerator.GetDefaultAudioEndpoint(0, 1, out defDevice) == 0 && defDevice != null)
                        CollectDeviceSessions(defDevice, result);
                }
                finally { SafeRelease(defDevice); }
            }
            catch { }
            finally
            {
                SafeRelease(collection);
                SafeRelease(enumerator);
            }
            return result;
        }

        public static bool SetMute(string instanceId, bool mute)
        {
            return ApplyToSession(instanceId, delegate(ISimpleAudioVolume vol)
            {
                Guid ctx = Guid.Empty;
                return vol.SetMute(mute, ref ctx) == 0;
            });
        }

        public static bool SetVolume(string instanceId, float level)
        {
            if (level < 0f) level = 0f;
            if (level > 1f) level = 1f;
            return ApplyToSession(instanceId, delegate(ISimpleAudioVolume vol)
            {
                Guid ctx = Guid.Empty;
                return vol.SetMasterVolume(level, ref ctx) == 0;
            });
        }

        private static bool ApplyToDeviceSession(IMMDevice device, string instanceId, Func<ISimpleAudioVolume, bool> action, out bool found)
        {
            found = false;
            IAudioSessionManager2 mgr = null;
            IAudioSessionEnumerator se = null;
            try
            {
                object obj;
                Guid iid = typeof(IAudioSessionManager2).GUID;
                if (device.Activate(ref iid, 0x17, IntPtr.Zero, out obj) != 0 || obj == null) return false;
                mgr = obj as IAudioSessionManager2;
                if (mgr == null) return false;
                if (mgr.GetSessionEnumerator(out se) != 0 || se == null) return false;

                int count;
                se.GetCount(out count);
                for (int i = 0; i < count; i++)
                {
                    IAudioSessionControl ctl = null;
                    try
                    {
                        if (se.GetSession(i, out ctl) != 0 || ctl == null) continue;
                        IAudioSessionControl2 c2 = ctl as IAudioSessionControl2;
                        if (c2 == null) continue;
                        string inst;
                        c2.GetSessionInstanceIdentifier(out inst);
                        if (inst != instanceId) continue;
                        found = true;
                        ISimpleAudioVolume vol = ctl as ISimpleAudioVolume;
                        return vol != null && action(vol);
                    }
                    finally { SafeRelease(ctl); }
                }
            }
            catch { return false; }
            finally
            {
                SafeRelease(se);
                SafeRelease(mgr);
            }
            return false;
        }

        private static bool ApplyToSession(string instanceId, Func<ISimpleAudioVolume, bool> action)
        {
            if (string.IsNullOrEmpty(instanceId)) return false;
            IMMDeviceEnumerator enumerator = null;
            IMMDeviceCollection collection = null;
            try
            {
                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                if (enumerator.EnumAudioEndpoints(0, 1, out collection) == 0 && collection != null)
                {
                    uint devCount;
                    if (collection.GetCount(out devCount) == 0 && devCount > 0)
                    {
                        for (uint d = 0; d < devCount; d++)
                        {
                            IMMDevice device = null;
                            try
                            {
                                if (collection.Item(d, out device) != 0 || device == null) continue;
                                bool found;
                                bool ok = ApplyToDeviceSession(device, instanceId, action, out found);
                                if (found) return ok;
                            }
                            finally { SafeRelease(device); }
                        }
                        return false;
                    }
                }

                IMMDevice defDevice = null;
                try
                {
                    if (enumerator.GetDefaultAudioEndpoint(0, 1, out defDevice) == 0 && defDevice != null)
                    {
                        bool found;
                        return ApplyToDeviceSession(defDevice, instanceId, action, out found);
                    }
                }
                finally { SafeRelease(defDevice); }
            }
            catch { return false; }
            finally
            {
                SafeRelease(collection);
                SafeRelease(enumerator);
            }
            return false;
        }
    }
}
