using System;
using GameMuteHelper.Storage;

namespace GameMuteHelper.Win32
{
    // 基于 Win32 SetWinEventHook 的零延迟窗口焦点/最小化/还原监听器。
    // 用户点击或 Alt-Tab 切回游戏、或从任务栏还原最小化窗口的瞬间（<1ms）即可收到通知，
    // 彻底解决轮询延迟与后台游戏点不回前台的问题。
    internal sealed class WindowFocusWatcher : IDisposable
    {
        private const uint EventSystemForeground = 0x0003;
        private const uint EventSystemCaptureStart = 0x0008;
        private const uint EventSystemMinimizeStart = 0x0016;
        private const uint EventSystemMinimizeEnd = 0x0017;
        private const uint WineventOutOfContext = 0x0000;
        private const uint WineventSkipOwnProcess = 0x0002;

        // 必须持有强引用，防止 GC 回收传给原生 Win32 的委托
        private readonly NativeMethods.WinEventDelegate _callback;
        private IntPtr _hookForeground;
        private IntPtr _hookCapture;
        private IntPtr _hookMinimize;
        private bool _disposed;

        // 参数：触发事件的窗口所属 PID（0 表示无法解析，调用方按当前 GetActiveForegroundPid 处理）
        public event Action<int, bool> FocusActivity;

        public WindowFocusWatcher()
        {
            _callback = OnWinEvent;
            try
            {
                _hookForeground = NativeMethods.SetWinEventHook(
                    EventSystemForeground, EventSystemForeground, IntPtr.Zero, _callback, 0, 0,
                    WineventOutOfContext);
                _hookCapture = NativeMethods.SetWinEventHook(
                    EventSystemCaptureStart, EventSystemCaptureStart, IntPtr.Zero, _callback, 0, 0,
                    WineventOutOfContext | WineventSkipOwnProcess);
                _hookMinimize = NativeMethods.SetWinEventHook(
                    EventSystemMinimizeStart, EventSystemMinimizeEnd, IntPtr.Zero, _callback, 0, 0,
                    WineventOutOfContext | WineventSkipOwnProcess);
            }
            catch (Exception ex)
            {
                AppLogger.Log("WindowFocusWatcher hook error: " + ex.Message, "WARN");
            }
        }

        private void OnWinEvent(IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
            int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
        {
            if (_disposed) return;
            try
            {
                bool isRestoreOrInteract = (eventType == EventSystemMinimizeEnd || eventType == EventSystemCaptureStart || eventType == EventSystemForeground);
                int pid = hwnd != IntPtr.Zero ? NativeMethods.ResolveWindowPid(hwnd) : 0;
                if (FocusActivity != null) FocusActivity(pid, isRestoreOrInteract);
            }
            catch { }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { if (_hookForeground != IntPtr.Zero) NativeMethods.UnhookWinEvent(_hookForeground); } catch { }
            try { if (_hookCapture != IntPtr.Zero) NativeMethods.UnhookWinEvent(_hookCapture); } catch { }
            try { if (_hookMinimize != IntPtr.Zero) NativeMethods.UnhookWinEvent(_hookMinimize); } catch { }
            _hookForeground = IntPtr.Zero;
            _hookCapture = IntPtr.Zero;
            _hookMinimize = IntPtr.Zero;
        }
    }
}
