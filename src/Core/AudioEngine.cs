using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using GameMuteHelper.Models;
using GameMuteHelper.Storage;

namespace GameMuteHelper.Core
{
    // Windows Core Audio COM 封装：
    // 仅由 MonitorEngine 的单一专用 MTA 线程调用（内部仍加锁兜底），彻底消除跨线程释放 RCW 导致的静默失效；
    // 按 DeviceId 精准定位目标音频端点，并跳过已过期会话（AudioSessionStateExpired）。
    internal static class AudioEngine
    {
        private const int AudioSessionStateExpired = 2;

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

        private static readonly object ComSync = new object();
        private static DateTime _lastErrorLogUtc = DateTime.MinValue;

        private static void LogComErrorThrottled(string context, string detail)
        {
            DateTime now = DateTime.UtcNow;
            if ((now - _lastErrorLogUtc).TotalSeconds < 5.0) return;
            _lastErrorLogUtc = now;
            AppLogger.Log("AudioEngine " + context + ": " + detail, "WARN");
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
                string devId = "";
                device.GetId(out devId);

                object obj;
                Guid iid = typeof(IAudioSessionManager2).GUID;
                int hr = device.Activate(ref iid, 0x17, IntPtr.Zero, out obj);
                if (hr != 0 || obj == null) return;
                mgr = obj as IAudioSessionManager2;
                if (mgr == null) return;
                if (mgr.GetSessionEnumerator(out se) != 0 || se == null) return;

                int count;
                if (se.GetCount(out count) != 0) return;

                for (int i = 0; i < count; i++)
                {
                    IAudioSessionControl ctl = null;
                    try
                    {
                        if (se.GetSession(i, out ctl) != 0 || ctl == null) continue;
                        int state = 0;
                        if (ctl.GetState(out state) == 0 && state == AudioSessionStateExpired) continue;

                        IAudioSessionControl2 c2 = ctl as IAudioSessionControl2;
                        uint pid = 0;
                        string inst = "";
                        if (c2 != null)
                        {
                            c2.GetProcessId(out pid);
                            c2.GetSessionInstanceIdentifier(out inst);
                        }
                        if (string.IsNullOrEmpty(inst)) continue;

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
                            DeviceId = devId ?? "",
                            InstanceId = inst,
                            Pid = pid,
                            State = state,
                            Muted = muted,
                            Volume = volume
                        });
                    }
                    finally { SafeRelease(ctl); }
                }
            }
            catch (Exception ex)
            {
                LogComErrorThrottled("CollectDeviceSessions", ex.Message);
            }
            finally
            {
                SafeRelease(se);
                SafeRelease(mgr);
            }
        }

        public static List<AudioSessionInfo> GetSessions()
        {
            List<AudioSessionInfo> result = new List<AudioSessionInfo>();
            lock (ComSync)
            {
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
                catch (Exception ex)
                {
                    LogComErrorThrottled("GetSessions", ex.Message);
                }
                finally
                {
                    SafeRelease(collection);
                    SafeRelease(enumerator);
                }
            }
            return result;
        }

        public static bool SetMute(string deviceId, string instanceId, bool mute)
        {
            return ApplyToSession(deviceId, instanceId, delegate(ISimpleAudioVolume vol)
            {
                Guid ctx = Guid.Empty;
                int hr = vol.SetMute(mute, ref ctx);
                if (hr != 0) LogComErrorThrottled("SetMute", string.Format("hr=0x{0:X8}", hr));
                return hr == 0;
            });
        }

        public static bool SetVolume(string deviceId, string instanceId, float level)
        {
            if (level < 0f) level = 0f;
            if (level > 1f) level = 1f;
            return ApplyToSession(deviceId, instanceId, delegate(ISimpleAudioVolume vol)
            {
                Guid ctx = Guid.Empty;
                int hr = vol.SetMasterVolume(level, ref ctx);
                if (hr != 0) LogComErrorThrottled("SetVolume", string.Format("hr=0x{0:X8}", hr));
                return hr == 0;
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
                if (se.GetCount(out count) != 0) return false;
                for (int i = 0; i < count; i++)
                {
                    IAudioSessionControl ctl = null;
                    try
                    {
                        if (se.GetSession(i, out ctl) != 0 || ctl == null) continue;
                        int state;
                        if (ctl.GetState(out state) == 0 && state == AudioSessionStateExpired) continue;

                        IAudioSessionControl2 c2 = ctl as IAudioSessionControl2;
                        if (c2 == null) continue;
                        string inst;
                        if (c2.GetSessionInstanceIdentifier(out inst) != 0) continue;
                        if (!string.Equals(inst, instanceId, StringComparison.OrdinalIgnoreCase)) continue;

                        found = true;
                        ISimpleAudioVolume vol = ctl as ISimpleAudioVolume;
                        return vol != null && action(vol);
                    }
                    finally { SafeRelease(ctl); }
                }
            }
            catch (Exception ex)
            {
                LogComErrorThrottled("ApplyToDeviceSession", ex.Message);
                return false;
            }
            finally
            {
                SafeRelease(se);
                SafeRelease(mgr);
            }
            return false;
        }

        private static bool ApplyToSession(string deviceId, string instanceId, Func<ISimpleAudioVolume, bool> action)
        {
            if (string.IsNullOrEmpty(instanceId)) return false;
            lock (ComSync)
            {
                IMMDeviceEnumerator enumerator = null;
                IMMDeviceCollection collection = null;
                try
                {
                    enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();

                    // 快速路径：直接定位已知音频端点，避免高频渐变时遍历全部 4+ 个端点
                    if (!string.IsNullOrEmpty(deviceId))
                    {
                        IMMDevice targetDev = null;
                        try
                        {
                            if (enumerator.GetDevice(deviceId, out targetDev) == 0 && targetDev != null)
                            {
                                bool found;
                                bool ok = ApplyToDeviceSession(targetDev, instanceId, action, out found);
                                if (found) return ok;
                            }
                        }
                        finally { SafeRelease(targetDev); }
                    }

                    // 回退路径：遍历全部活跃端点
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
                                    {
                                        bool found;
                                        bool ok = ApplyToDeviceSession(device, instanceId, action, out found);
                                        if (found) return ok;
                                    }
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
                catch (Exception ex)
                {
                    LogComErrorThrottled("ApplyToSession", ex.Message);
                    return false;
                }
                finally
                {
                    SafeRelease(collection);
                    SafeRelease(enumerator);
                }
            }
            return false;
        }
    }
}
