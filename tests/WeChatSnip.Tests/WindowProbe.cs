using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace WeChatSnip.Tests;

/// <summary>开发自检：列出某个进程的所有顶层窗口，用来看截图覆盖层是不是挂在那儿没关。</summary>
internal static class WindowProbe
{
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int maxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder name, int maxCount);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

    public static int Run(uint processId)
    {
        var found = new List<string>();

        EnumWindows((hWnd, _) =>
        {
            GetWindowThreadProcessId(hWnd, out var pid);
            if (pid != processId) return true;

            var title = new StringBuilder(256);
            GetWindowText(hWnd, title, title.Capacity);

            var className = new StringBuilder(256);
            GetClassName(hWnd, className, className.Capacity);

            GetWindowRect(hWnd, out var rect);
            var size = $"{rect.Right - rect.Left}x{rect.Bottom - rect.Top}";

            found.Add($"hwnd={hWnd} visible={IsWindowVisible(hWnd)} class=\"{className}\" " +
                      $"title=\"{title}\" size={size} pos=({rect.Left},{rect.Top})");

            return true;
        }, IntPtr.Zero);

        if (found.Count == 0)
        {
            Console.WriteLine($"进程 {processId} 没有顶层窗口。");
            return 1;
        }

        foreach (var line in found) Console.WriteLine(line);
        return 0;
    }
}
