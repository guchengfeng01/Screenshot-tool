using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using WeChatSnip.Interop;

namespace WeChatSnip.Capture;

/// <summary>
/// 在遮罩窗口覆盖屏幕的情况下，按 Z 序找到光标下面的真实窗口。
/// </summary>
public static class WindowFinder
{
    private const int WS_EX_TRANSPARENT = 0x00000020;

    private static readonly HashSet<string> ShellClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "DV2ControlHost",
        "MsgrIMEWindowClass",
        "SysShadow",
        "TaskListThumbnailWnd"
    };

    public static IntPtr FindAt(int screenX, int screenY, uint ownProcessId)
    {
        for (var hwnd = NativeMethods.GetTopWindow(IntPtr.Zero);
             hwnd != IntPtr.Zero;
             hwnd = NativeMethods.GetWindow(hwnd, NativeMethods.GW_HWNDNEXT))
        {
            if (!NativeMethods.IsWindowVisible(hwnd) || NativeMethods.IsIconic(hwnd)) continue;

            NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == ownProcessId) continue;

            var exStyle = NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE);
            if ((exStyle & NativeMethods.WS_EX_TOOLWINDOW) != 0) continue;
            if ((exStyle & WS_EX_TRANSPARENT) != 0) continue;

            var className = new StringBuilder(256);
            NativeMethods.GetClassName(hwnd, className, className.Capacity);
            if (ShellClasses.Contains(className.ToString())) continue;

            if (!NativeMethods.GetWindowRect(hwnd, out var rect)) continue;
            if (rect.Width <= 1 || rect.Height <= 1) continue;
            if (screenX < rect.Left || screenX >= rect.Right ||
                screenY < rect.Top || screenY >= rect.Bottom) continue;

            if (NativeMethods.DwmGetWindowAttribute(hwnd, NativeMethods.DWMWA_CLOAKED,
                    out int cloaked, sizeof(int)) == 0 && cloaked != 0)
            {
                continue;
            }

            return hwnd;
        }

        return IntPtr.Zero;
    }

    public static bool TryGetBounds(IntPtr hwnd, out Int32Rect bounds)
    {
        bounds = default;
        var rect = new NativeMethods.RECT();
        var hr = NativeMethods.DwmGetWindowAttribute(hwnd,
            NativeMethods.DWMWA_EXTENDED_FRAME_BOUNDS, out rect,
            Marshal.SizeOf<NativeMethods.RECT>());

        if (hr != 0 || rect.Width <= 0 || rect.Height <= 0)
        {
            if (!NativeMethods.GetWindowRect(hwnd, out rect)) return false;
        }

        if (rect.Width <= 0 || rect.Height <= 0) return false;
        bounds = new Int32Rect(rect.Left, rect.Top, rect.Width, rect.Height);
        return true;
    }
}
