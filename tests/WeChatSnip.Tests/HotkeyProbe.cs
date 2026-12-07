using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace WeChatSnip.Tests;

/// <summary>
/// 开发自检：真实模拟一次 Ctrl+Alt+A，看截图流程有没有被触发。
/// 只读日志、只发按键，不改任何配置。
/// </summary>
internal static class HotkeyProbe
{
    private const byte VkControl = 0x11;
    private const byte VkMenu = 0x12;
    private const byte VkA = 0x41;
    private const byte VkEscape = 0x1B;
    private const uint KeyUp = 0x0002;

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte virtualKey, byte scanCode, uint flags, UIntPtr extraInfo);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    /// <summary>当前前台窗口是谁（解释注入为什么可能被 UIPI 拦掉）。</summary>
    public static int DescribeForeground()
    {
        var handle = GetForegroundWindow();
        if (handle == IntPtr.Zero)
        {
            Console.WriteLine("没有前台窗口。");
            return 1;
        }

        GetWindowThreadProcessId(handle, out var pid);

        try
        {
            var process = System.Diagnostics.Process.GetProcessById((int)pid);
            Console.WriteLine($"前台 hwnd={handle} pid={pid} 进程={process.ProcessName} 标题={process.MainWindowTitle}");
        }
        catch
        {
            Console.WriteLine($"前台 hwnd={handle} pid={pid}（取不到进程信息）");
        }

        return 0;
    }

    /// <summary>
    /// 直接往热键窗口投一条 WM_HOTKEY，绕开键盘捕获这一层。
    /// 能触发说明「消息处理 + 截图流程」是通的，问题只在按键捕获。
    /// </summary>
    public static int PostHotkey(IntPtr hotkeyWindow, int hotkeyId)
    {
        const uint WmHotkey = 0x0312;
        var before = LogLength();

        var ok = PostMessage(hotkeyWindow, WmHotkey, (IntPtr)hotkeyId, IntPtr.Zero);
        Console.WriteLine($"PostMessage WM_HOTKEY id={hotkeyId} → {(ok ? "已投递" : "投递失败")}");
        Thread.Sleep(1800);

        var after = ReadLogTail();
        var started = LogLength() > before && after.Contains("截图开始");
        Console.WriteLine(started ? "结果：截图流程被触发了。" : "结果：投递后截图流程仍未启动。");

        if (started)
        {
            Thread.Sleep(300);
            keybd_event(VkEscape, 0, 0, UIntPtr.Zero);
            Thread.Sleep(60);
            keybd_event(VkEscape, 0, KeyUp, UIntPtr.Zero);
            Console.WriteLine("已发送 Esc 关闭覆盖层。");
        }

        return started ? 0 : 1;
    }

    private static string LogPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WeChatSnip", "app.log");

    public static int Run(string combination)
    {
        var before = LogLength();

        Console.WriteLine("发送 Ctrl+Alt+A（先 Ctrl 再 Alt）…");
        keybd_event(VkControl, 0, 0, UIntPtr.Zero);
        Thread.Sleep(40);
        keybd_event(VkMenu, 0, 0, UIntPtr.Zero);
        Thread.Sleep(40);
        keybd_event(VkA, 0, 0, UIntPtr.Zero);
        Thread.Sleep(60);
        keybd_event(VkA, 0, KeyUp, UIntPtr.Zero);
        Thread.Sleep(30);
        keybd_event(VkMenu, 0, KeyUp, UIntPtr.Zero);
        Thread.Sleep(30);
        keybd_event(VkControl, 0, KeyUp, UIntPtr.Zero);

        Thread.Sleep(2200);

        var after = ReadLogTail();
        var started = LogLength() > before && after.Contains("截图开始");
        var overlay = after.Contains("覆盖层显示");

        Console.WriteLine(started ? "结果：日志里出现了新的「截图开始」——热键被程序收到了。"
                                  : "结果：日志没有变化——程序没收到这次热键。");

        if (started && overlay)
        {
            // 覆盖层已经铺开了，发 Esc 收掉，别把用户的屏幕留在遮罩状态。
            Thread.Sleep(300);
            keybd_event(VkEscape, 0, 0, UIntPtr.Zero);
            Thread.Sleep(60);
            keybd_event(VkEscape, 0, KeyUp, UIntPtr.Zero);
            Console.WriteLine("已发送 Esc 关闭覆盖层。");
        }

        return started ? 0 : 1;
    }

    private static long LogLength()
    {
        try
        {
            var info = new FileInfo(LogPath);
            return info.Exists ? info.Length : 0;
        }
        catch
        {
            return 0;
        }
    }

    private static string ReadLogTail()
    {
        try
        {
            if (!File.Exists(LogPath)) return string.Empty;

            using var stream = new FileStream(LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var length = stream.Length;
            var take = (int)Math.Min(4096, length);
            stream.Seek(-take, SeekOrigin.End);

            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        catch
        {
            return string.Empty;
        }
    }
}
