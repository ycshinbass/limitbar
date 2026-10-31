// Windows 화면 배율/작업표시줄 변경 감지.
// 주기적인 DPI 조회 대신 시스템 메시지와 Explorer 위치 이벤트를 사용합니다.
// 이벤트 폭주는 250ms 단발 타이머로 합치며 유휴 시 타이머는 멈춥니다.

using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace LimitBar
{
    internal static class WindowsNative
    {
        [StructLayout(LayoutKind.Sequential)] internal struct Rect { internal int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] internal static extern bool SetProcessDpiAwarenessContext(IntPtr context);
        [DllImport("user32.dll")] internal static extern bool SetProcessDPIAware();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll")] internal static extern uint GetDpiForWindow(IntPtr hwnd);
        [DllImport("user32.dll")] internal static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
        [DllImport("user32.dll")] internal static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr wp, IntPtr lp);
        internal static void EnableDpi()
        {
            try { SetProcessDpiAwarenessContext(new IntPtr(-4)); }
            catch (EntryPointNotFoundException) { SetProcessDPIAware(); }
        }
        // 물리 작업표시줄 높이를 DPI로 나눈 논리 높이로 작은/기본형을 결정합니다.
        internal static DisplayMetrics Metrics()
        {
            IntPtr hwnd = FindWindow("Shell_TrayWnd", null);
            int dpi = hwnd == IntPtr.Zero ? 0 : (int)GetDpiForWindow(hwnd);
            if (dpi <= 0) using (var g = Graphics.FromHwnd(IntPtr.Zero)) dpi = (int)g.DpiX;
            Rect rect; int height = 0;
            if (hwnd != IntPtr.Zero && GetWindowRect(hwnd, out rect)) height = Math.Min(rect.Right - rect.Left, rect.Bottom - rect.Top);
            return new DisplayMetrics { Dpi = dpi, Pixels = Math.Max(16, Math.Min(128, (int)Math.Round(16 * dpi / 96.0))), Small = DisplayMetrics.SmallLayout(height, dpi), TaskbarPixels = height };
        }
    }

    internal sealed class DisplayWatcher : NativeWindow, IDisposable
    {
        private delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time);
        [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint pid, uint thread, uint flags);
        [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessage(string name);
        private readonly WinEventProc callback;
        private readonly uint taskbarCreated;
        private readonly Timer debounce = new Timer { Interval = 250 };
        private IntPtr hook, taskbar;
        internal event EventHandler Changed;
        internal bool HookAttached { get { return hook != IntPtr.Zero; } }
        internal bool DebounceRunning { get { return debounce.Enabled; } }
        internal DisplayWatcher()
        {
            callback = OnWinEvent;
            taskbarCreated = RegisterWindowMessage("TaskbarCreated");
            debounce.Tick += delegate { debounce.Stop(); var handler = Changed; if (handler != null) handler(this, EventArgs.Empty); };
            CreateHandle(new CreateParams { Caption = "LimitBar.DisplayEvents", Style = unchecked((int)0x80000000) });
            AttachTaskbar();
        }
        // Explorer가 다시 시작되면 기존 훅을 해제하고 새 작업표시줄에 연결합니다.
        private void AttachTaskbar()
        {
            if (hook != IntPtr.Zero) { UnhookWinEvent(hook); hook = IntPtr.Zero; }
            taskbar = WindowsNative.FindWindow("Shell_TrayWnd", null);
            if (taskbar != IntPtr.Zero)
            {
                uint pid; GetWindowThreadProcessId(taskbar, out pid);
                hook = SetWinEventHook(0x800B, 0x800B, IntPtr.Zero, callback, pid, 0, 0);
            }
        }
        private void SignalChange() { debounce.Stop(); debounce.Start(); }
        private void OnWinEvent(IntPtr h, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time)
        {
            if (hwnd == taskbar && obj == 0 && child == 0) SignalChange();
        }
        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if ((uint)m.Msg == taskbarCreated && taskbarCreated != 0) { AttachTaskbar(); SignalChange(); }
            else if (m.Msg == 0x1A || m.Msg == 0x7E || m.Msg == 0x2E0) SignalChange();
        }
        public void Dispose()
        {
            debounce.Stop(); debounce.Dispose();
            if (hook != IntPtr.Zero) { UnhookWinEvent(hook); hook = IntPtr.Zero; }
            DestroyHandle();
        }
    }
}
