using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Media.Imaging;
using WeChatSnip.Capture;

namespace WeChatSnip.Tests;

/// <summary>
/// 开发自检用：启动主程序打开设置窗口，把这扇窗口截成 PNG，再关掉进程。
/// 纯粹为了"改完界面能眼见为实"，不参与功能测试。
/// </summary>
internal static class UiSnapshot
{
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

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, System.Text.StringBuilder text, int maxCount);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter,
        int x, int y, int cx, int cy, uint flags);

    // DWM 的真实边框：GetWindowRect 会带上一圈不可见的阴影，截出来两侧是黑边。
    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out RECT value, int size);

    private static readonly IntPtr HwndTopmost = new(-1);
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;

    /// <summary>从已有截图里裁一块并放大，用来看清按钮、图标的实际像素效果。</summary>
    public static int Crop(string sourcePath, string outputPath, int x, int y, int width, int height, double scale)
    {
        var decoder = BitmapDecoder.Create(new Uri(Path.GetFullPath(sourcePath)), BitmapCreateOptions.None,
            BitmapCacheOption.OnLoad);

        var frame = decoder.Frames[0];
        var cropped = new CroppedBitmap(frame, new System.Windows.Int32Rect(x, y, width, height));
        cropped.Freeze();

        var targetWidth = Math.Max(1, (int)Math.Round(width * scale));
        var targetHeight = Math.Max(1, (int)Math.Round(height * scale));

        var visual = new System.Windows.Media.DrawingVisual();
        System.Windows.Media.RenderOptions.SetBitmapScalingMode(
            visual, System.Windows.Media.BitmapScalingMode.NearestNeighbor);

        using (var dc = visual.RenderOpen())
        {
            dc.DrawImage(cropped, new System.Windows.Rect(0, 0, targetWidth, targetHeight));
        }

        var bitmap = new RenderTargetBitmap(targetWidth, targetHeight, 96, 96,
            System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));

        using (var stream = File.Create(outputPath))
        {
            encoder.Save(stream);
        }

        Console.WriteLine($"已保存 {outputPath}（{targetWidth}x{targetHeight}）");
        return 0;
    }

    /// <summary>整屏截图，用来看桌面图标之类的东西。</summary>
    public static int Screen(string outputPath)
    {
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

    public static int CaptureOverlay(string exePath, string outputPath)
    {
        if (!File.Exists(exePath))
        {
            Console.WriteLine("找不到可执行文件：" + exePath);
            return 2;
        }

        var process = Process.Start(new ProcessStartInfo(exePath, "--capture")
        {
            UseShellExecute = false
        });

        try
        {
            // 覆盖层全屏铺开需要一点时间（抓屏 + 多窗口布局 + 首次 JIT）。
            Thread.Sleep(2600);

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
                // 收尾失败不影响截图结果。
            }
        }
    }

    /// <summary>用 UI Automation 选中第 index 个标签页，避免靠坐标点击的脆弱做法。</summary>
    private static void SelectTab(IntPtr handle, int index)
    {
        try
        {
            var root = System.Windows.Automation.AutomationElement.FromHandle(handle);
            var condition = new System.Windows.Automation.PropertyCondition(
                System.Windows.Automation.AutomationElement.ControlTypeProperty,
                System.Windows.Automation.ControlType.TabItem);

            var tabs = root.FindAll(System.Windows.Automation.TreeScope.Descendants, condition);
            if (index < 0 || index >= tabs.Count)
            {
                Console.WriteLine($"标签页数量不足（只有 {tabs.Count} 个）");
                return;
            }

            if (tabs[index].GetCurrentPattern(System.Windows.Automation.SelectionItemPattern.Pattern)
                is System.Windows.Automation.SelectionItemPattern pattern)
            {
                pattern.Select();
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine("切换标签失败：" + ex.Message);
        }
    }

    public static int Run(string exePath, string outputPath, int tabIndex = 0, string startArgs = "--settings")
    {
        if (!File.Exists(exePath))
        {
            Console.WriteLine("找不到可执行文件：" + exePath);
            return 2;
        }

        var process = Process.Start(new ProcessStartInfo(exePath, startArgs)
        {
            UseShellExecute = false
        });

        try
        {
            // 等窗口完成布局（WPF 首帧 + 字体加载），首次 JIT 会慢一些。
            Thread.Sleep(3200);

            process?.Refresh();
            var handle = process?.MainWindowHandle ?? IntPtr.Zero;

            if (handle == IntPtr.Zero)
            {
                Console.WriteLine("没有拿到设置窗口句柄（可能被单实例拦截）。");
                return 3;
            }

            var title = new System.Text.StringBuilder(256);
            GetWindowText(handle, title, title.Capacity);

            // 即使抓第一页也要走一次选中：这一步会把窗口真正激活到前台，
            // 否则可能截到盖在上面的浏览器。tabIndex < 0 表示这扇窗口没有标签页。
            if (tabIndex >= 0)
            {
                SelectTab(handle, tabIndex);
            }

            SetForegroundWindow(handle);
            Thread.Sleep(700);

            // 先置顶再截，避免截到盖在上面的浏览器/资源管理器。
            SetWindowPos(handle, HwndTopmost, 0, 0, 0, 0,
                SwpNoMove | SwpNoSize | SwpNoActivate | SwpShowWindow);
            SetForegroundWindow(handle);
            Thread.Sleep(700);

            if (!GetWindowRect(handle, out var rect))
            {
                Console.WriteLine("GetWindowRect 失败");
                return 4;
            }

            const int DwmwaExtendedFrameBounds = 9;
            if (DwmGetWindowAttribute(handle, DwmwaExtendedFrameBounds, out var frame,
                    Marshal.SizeOf<RECT>()) == 0)
            {
                rect = frame;
            }

            var width = rect.Right - rect.Left;
            var height = rect.Bottom - rect.Top;
            if (width <= 0 || height <= 0)
            {
                Console.WriteLine($"窗口尺寸异常：{width}x{height}");
                return 5;
            }

            // 再往里收一点：DWM 边界仍可能带上几像素边框/阴影，抓进来就是一圈黑边。
            const int inset = 7;
            var image = ScreenCapture.CaptureRegion(
                new System.Windows.Int32Rect(rect.Left + inset, rect.Top + inset,
                    width - inset * 2, height - inset * 2));

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));

            var directory = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

            using (var stream = File.Create(outputPath))
            {
                encoder.Save(stream);
            }

            Console.WriteLine($"已保存 {outputPath}（{width}x{height}，窗口标题「{title}」）");
            return 0;
        }
        finally
        {
            try
            {
                process?.CloseMainWindow();
                if (process != null && !process.WaitForExit(1500)) process.Kill();
            }
            catch
            {
                // 收尾失败不影响截图结果。
            }
        }
    }
}
