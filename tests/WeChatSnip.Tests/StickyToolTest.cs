using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Media.Imaging;
using WeChatSnip.Capture;

namespace WeChatSnip.Tests;

/// <summary>
/// 开发自检：验证"绘制工具画完之后仍然保持选中"。
/// 流程：框出选区 → 点一次矩形按钮 → 在选区内连着拖两次。
/// 如果工具真的粘住了，第二笔不用再点按钮也能画出矩形。
/// </summary>
internal static class StickyToolTest
{
    private const uint MouseLeftDown = 0x0002;
    private const uint MouseLeftUp = 0x0004;

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extraInfo);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, System.Text.StringBuilder text, int maxCount);

    public static int Run(string exePath, string outputPath)
    {
        if (!File.Exists(exePath))
        {
            Console.WriteLine("找不到可执行文件：" + exePath);
            return 2;
        }

        var process = Process.Start(new ProcessStartInfo(exePath, "--capture") { UseShellExecute = false });

        try
        {
            // 等覆盖层铺开（抓屏 + 布局 + 首次 JIT）。
            Thread.Sleep(2800);

            var overlay = GetForegroundWindow();
            var title = new System.Text.StringBuilder(128);
            GetWindowText(overlay, title, title.Capacity);
            Console.WriteLine($"前台窗口：{title}");

            if (overlay == IntPtr.Zero)
            {
                Console.WriteLine("没拿到覆盖层窗口。");
                return 3;
            }

            SetForegroundWindow(overlay);
            Thread.Sleep(300);

            // 1. 先框一块选区（这时还没有工具，拖拽就是选范围）
            Console.WriteLine("框选区域…");
            Drag(360, 260, 1200, 820);
            Thread.Sleep(500);

            // 2. 点一次矩形按钮
            if (!InvokeButton(overlay, "RectangleButton"))
            {
                Console.WriteLine("没找到矩形按钮（AutomationId=RectangleButton）。");
                return 4;
            }

            Console.WriteLine("已点击矩形工具，开始画第一笔…");
            Thread.Sleep(350);
            Drag(450, 340, 700, 520);
            Thread.Sleep(350);

            Console.WriteLine("不点按钮，直接画第二笔…");
            Drag(780, 340, 1030, 520);
            Thread.Sleep(600);

            var image = ScreenCapture.CaptureVirtualScreen(out var bounds);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));

            var directory = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

            using (var stream = File.Create(outputPath))
            {
                encoder.Save(stream);
            }

            Console.WriteLine($"已保存 {outputPath}（{bounds.Width}x{bounds.Height}）");
            return 0;
        }
        finally
        {
            try
            {
                if (process != null && !process.WaitForExit(600)) process.Kill();
            }
            catch
            {
                // 收尾失败不影响结论。
            }
        }
    }

    private static bool InvokeButton(IntPtr window, string automationId)
    {
        try
        {
            var root = System.Windows.Automation.AutomationElement.FromHandle(window);
            var condition = new System.Windows.Automation.AndCondition(
                new System.Windows.Automation.PropertyCondition(
                    System.Windows.Automation.AutomationElement.AutomationIdProperty, automationId),
                new System.Windows.Automation.PropertyCondition(
                    System.Windows.Automation.AutomationElement.ControlTypeProperty,
                    System.Windows.Automation.ControlType.Button));

            var element = root.FindFirst(System.Windows.Automation.TreeScope.Descendants, condition);
            if (element == null) return false;

            if (element.GetCurrentPattern(System.Windows.Automation.InvokePattern.Pattern)
                is System.Windows.Automation.InvokePattern invoke)
            {
                invoke.Invoke();
                return true;
            }

            return false;
        }
        catch (Exception ex)
        {
            Console.WriteLine("UIA 调用失败：" + ex.Message);
            return false;
        }
    }

    /// <summary>按下 → 分几步移动（WPF 需要 MouseMove 才更新预览）→ 松开。</summary>
    private static void Drag(int x1, int y1, int x2, int y2)
    {
        SetCursorPos(x1, y1);
        Thread.Sleep(120);

        mouse_event(MouseLeftDown, 0, 0, 0, UIntPtr.Zero);
        Thread.Sleep(120);

        const int steps = 6;
        for (var i = 1; i <= steps; i++)
        {
            SetCursorPos(x1 + (x2 - x1) * i / steps, y1 + (y2 - y1) * i / steps);
            Thread.Sleep(45);
        }

        mouse_event(MouseLeftUp, 0, 0, 0, UIntPtr.Zero);
        Thread.Sleep(120);
    }
}
