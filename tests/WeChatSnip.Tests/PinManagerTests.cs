using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WeChatSnip.Overlay;

namespace WeChatSnip.Tests;

/// <summary>
/// 贴图管理只做登记和计数，不涉及真实显示，所以可以在测试里直接建窗口对象。
/// </summary>
public static class PinManagerTests
{
    public static void Register(TestRunner runner)
    {
        runner.Section("PinManager 贴图管理");

        runner.Test("新建贴图会登记，关闭后自动移除", () =>
        {
            var before = PinManager.Count;

            var first = new PinWindow(Bitmap());
            var second = new PinWindow(Bitmap());
            Assert.Equal(before + 2, PinManager.Count);

            first.Close();
            Assert.Equal(before + 1, PinManager.Count);

            second.Close();
            Assert.Equal(before, PinManager.Count);
        });

        runner.Test("关闭全部贴图后列表清空", () =>
        {
            var a = new PinWindow(Bitmap());
            var b = new PinWindow(Bitmap());
            var c = new PinWindow(Bitmap());

            PinManager.CloseAll();

            Assert.Equal(0, PinManager.Count);
            Assert.False(a.IsVisible || b.IsVisible || c.IsVisible);
        });

        runner.Test("贴图标题带尺寸，方便在列表里区分", () =>
        {
            var pin = new PinWindow(Bitmap(120, 48));

            Assert.Equal("120 × 48", pin.DisplayTitle);
            pin.Close();
        });

        runner.Test("没有贴图时摘要提示为空", () =>
        {
            PinManager.CloseAll();
            Assert.Equal("贴图（暂无）", PinManager.Describe());
        });
    }

    private static BitmapSource Bitmap(int width = 40, int height = 30)
    {
        var stride = width * 4;
        var pixels = new byte[stride * height];
        for (var i = 0; i < pixels.Length; i++) pixels[i] = 200;

        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        bitmap.Freeze();
        return bitmap;
    }
}
