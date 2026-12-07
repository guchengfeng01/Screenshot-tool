using System;

namespace WeChatSnip.Tests;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;

        // 开发自检：--ui-snapshot <输出png> <主程序exe> [标签序号] [启动参数]
        if (args.Length >= 3 && args[0] == "--ui-snapshot")
        {
            var tab = args.Length >= 4 && int.TryParse(args[3], out var parsedTab) ? parsedTab : 0;
            var startArgs = args.Length >= 5 ? args[4] : "--settings";
            return UiSnapshot.Run(args[2], args[1], tab, startArgs);
        }

        // 开发自检：--capture-snapshot <输出png> <主程序exe>（拍一张截图工具栏）
        if (args.Length >= 3 && args[0] == "--capture-snapshot")
        {
            return UiSnapshot.CaptureOverlay(args[2], args[1]);
        }

        // 开发自检：--crop <源png> <输出png> <x> <y> <w> <h> <放大倍数>
        if (args.Length >= 8 && args[0] == "--crop")
        {
            return UiSnapshot.Crop(args[1], args[2],
                int.Parse(args[3]), int.Parse(args[4]), int.Parse(args[5]), int.Parse(args[6]),
                double.Parse(args[7], System.Globalization.CultureInfo.InvariantCulture));
        }

        // 开发自检：--send-hotkey 真实模拟一次 Ctrl+Alt+A，看截图流程有没有被触发
        if (args.Length >= 1 && args[0] == "--send-hotkey")
        {
            return HotkeyProbe.Run(args.Length >= 2 ? args[1] : "Ctrl+Alt+A");
        }

        // 开发自检：--list-windows <pid> 列出该进程的顶层窗口
        if (args.Length >= 2 && args[0] == "--list-windows")
        {
            return WindowProbe.Run(uint.Parse(args[1]));
        }

        // 开发自检：--foreground 看前台是谁；--post-hotkey <hwnd> 直接投递 WM_HOTKEY
        if (args.Length >= 1 && args[0] == "--foreground")
        {
            return HotkeyProbe.DescribeForeground();
        }

        if (args.Length >= 3 && args[0] == "--post-hotkey")
        {
            return HotkeyProbe.PostHotkey(new IntPtr(long.Parse(args[1])), int.Parse(args[2]));
        }

        // 开发自检：--make-ico <源图片> <输出ico> [--logo]
        // --logo 表示源图是透明底的纯图形：自动裁掉四周空白再居中，不做圆角卡片处理。
        if (args.Length >= 3 && args[0] == "--make-ico")
        {
            var logoMode = args.Length >= 4 && args[3] == "--logo";
            return IcoTool.Run(args[1], args[2], logoMode);
        }

        // 开发自检：--exe-icon <exe> <输出png> [尺寸]
        if (args.Length >= 3 && args[0] == "--exe-icon")
        {
            var size = args.Length >= 4 && int.TryParse(args[3], out var s) ? s : 256;
            return IcoTool.ExtractExeIcon(args[1], args[2], size);
        }

        // 开发自检：--screen <输出png> 整屏截图
        if (args.Length >= 2 && args[0] == "--screen")
        {
            return UiSnapshot.Screen(args[1]);
        }

        // 开发自检：--icon-mock <图标png> <输出png> <底色#RRGGBB> [放大倍数]
        if (args.Length >= 4 && args[0] == "--icon-mock")
        {
            var scale = args.Length >= 5 && int.TryParse(args[4], out var k) ? k : 1;
            return IcoTool.MockPreview(args[1], args[2], args[3], scale);
        }

        // 开发自检：--shell-icon <文件路径> <输出png> 取资源管理器实际显示的图标
        if (args.Length >= 3 && args[0] == "--shell-icon")
        {
            return IcoTool.ShellIcon(args[1], args[2]);
        }

        // 开发自检：--sticky-test <主程序exe> <输出png> 验证绘制工具画完仍保持选中
        if (args.Length >= 3 && args[0] == "--sticky-test")
        {
            return StickyToolTest.Run(args[1], args[2]);
        }

        var runner = new TestRunner();

        ScrollStitcherTests.Register(runner);
        CaptureTests.Register(runner);
        DesktopLayoutTests.Register(runner);
        PinManagerTests.Register(runner);
        CaptureLibraryTests.Register(runner);
        OcrTests.Register(runner);

        return runner.Summarize();
    }
}
