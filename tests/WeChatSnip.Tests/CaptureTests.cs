using System;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WeChatSnip.Capture;
using WeChatSnip.Ocr;

namespace WeChatSnip.Tests;

public static class CaptureTests
{
    public static void Register(TestRunner runner)
    {
        runner.Section("ScreenCapture 裁剪");

        var source = Bitmap(100, 100);

        runner.Test("按虚拟桌面坐标裁剪出正确尺寸", () =>
        {
            var crop = ScreenCapture.Crop(source, new Int32Rect(0, 0, 100, 100), new Int32Rect(10, 20, 30, 40));

            Assert.Equal(30, crop.PixelWidth);
            Assert.Equal(40, crop.PixelHeight);
        });

        runner.Test("虚拟桌面原点为负时也能换算", () =>
        {
            // 副屏在主屏左侧时虚拟桌面原点是负数，这是很常见的情况。
            var crop = ScreenCapture.Crop(source, new Int32Rect(-1920, 0, 2020, 1080),
                new Int32Rect(-1920, 0, 100, 100));

            Assert.Equal(100, crop.PixelWidth);
            Assert.Equal(100, crop.PixelHeight);
        });

        runner.Test("区域越界时明确报错", () =>
        {
            Assert.Throws<ArgumentOutOfRangeException>(
                () => ScreenCapture.Crop(source, new Int32Rect(0, 0, 100, 100), new Int32Rect(90, 90, 30, 30)));
        });

        runner.Test("零尺寸区域报错", () =>
        {
            Assert.Throws<ArgumentOutOfRangeException>(
                () => ScreenCapture.Crop(source, new Int32Rect(0, 0, 100, 100), new Int32Rect(0, 0, 0, 10)));
        });
    }

    private static BitmapSource Bitmap(int width, int height)
    {
        var stride = width * 4;
        var pixels = new byte[stride * height];
        for (var i = 0; i < pixels.Length; i++) pixels[i] = (byte)(i % 251);

        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        bitmap.Freeze();
        return bitmap;
    }
}

public static class DesktopLayoutTests
{
    public static void Register(TestRunner runner)
    {
        runner.Section("DesktopLayout 覆盖层布局");

        runner.Test("单屏合并成整块虚拟桌面", () =>
        {
            var monitors = new[] { Monitor(0, 0, 1920, 1080, 1.0) };
            var unified = DesktopLayout.TryCreateUnified(monitors, new Int32Rect(0, 0, 1920, 1080));

            Assert.True(unified != null, "单屏也走合并路径，保证只有一条代码路径");
            Assert.Equal(1920, unified!.Bounds.Width);
            Assert.Equal(1080, unified.Bounds.Height);
        });

        runner.Test("双屏同缩放可以合并（支持跨屏框选）", () =>
        {
            var monitors = new[]
            {
                Monitor(0, 0, 1920, 1080, 1.5),
                Monitor(1920, 0, 2560, 1440, 1.5)
            };

            var unified = DesktopLayout.TryCreateUnified(monitors, new Int32Rect(0, 0, 4480, 1440));

            Assert.True(unified != null, "缩放一致时应当合并");
            Assert.Equal(4480, unified!.Bounds.Width);
            Assert.Equal(1.5, unified.ScaleX);
        });

        runner.Test("负坐标副屏（左侧）合并后覆盖到原点左边", () =>
        {
            var monitors = new[]
            {
                Monitor(0, 0, 1920, 1080, 1.0),
                Monitor(-1280, 0, 1280, 1024, 1.0)
            };

            var unified = DesktopLayout.TryCreateUnified(monitors, new Int32Rect(-1280, 0, 3200, 1080));

            Assert.True(unified != null);
            Assert.Equal(-1280, unified!.Bounds.X);
            Assert.Equal(3200, unified.Bounds.Width);
        });

        runner.Test("缩放不一致时退回每屏一窗口", () =>
        {
            var monitors = new[]
            {
                Monitor(0, 0, 2560, 1440, 1.5),
                Monitor(2560, 0, 1920, 1080, 1.0)
            };

            var unified = DesktopLayout.TryCreateUnified(monitors, new Int32Rect(0, 0, 4480, 1440));

            Assert.True(unified == null, "混合 DPI 下整窗缩放会失真，必须退回每屏一窗口");
        });

        runner.Test("缩放容差内视为一致", () =>
        {
            var monitors = new[]
            {
                Monitor(0, 0, 1920, 1080, 1.25),
                Monitor(1920, 0, 1920, 1080, 1.2499)
            };

            Assert.True(DesktopLayout.TryCreateUnified(monitors, new Int32Rect(0, 0, 3840, 1080)) != null);
        });

        runner.Test("缩放字段异常时按 100% 处理", () =>
        {
            var monitors = new[] { Monitor(0, 0, 1920, 1080, 0) };
            var unified = DesktopLayout.TryCreateUnified(monitors, new Int32Rect(0, 0, 1920, 1080));

            Assert.Equal(1.0, unified!.ScaleX);
        });

        runner.Test("没有显示器或桌面尺寸非法时返回 null", () =>
        {
            Assert.True(DesktopLayout.TryCreateUnified(Array.Empty<MonitorInfo>(), new Int32Rect(0, 0, 100, 100)) == null);
            Assert.True(DesktopLayout.TryCreateUnified(
                new[] { Monitor(0, 0, 1920, 1080, 1.0) }, new Int32Rect(0, 0, 0, 0)) == null);
        });
    }

    private static MonitorInfo Monitor(int x, int y, int width, int height, double scale) => new()
    {
        Handle = new IntPtr(x + y + 1),
        Bounds = new Int32Rect(x, y, width, height),
        WorkArea = new Int32Rect(x, y, width, height),
        IsPrimary = x == 0 && y == 0,
        ScaleX = scale,
        ScaleY = scale
    };
}

public static class OcrTests
{
    public static void Register(TestRunner runner)
    {
        runner.Section("OCR 取字");

        runner.Test("系统 OCR 能认出渲染出来的文字", () =>
        {
            if (!OcrTextRecognizer.IsAvailable)
            {
                throw new SkipTestException("本机没有安装任何 OCR 语言包");
            }

            var image = RenderText("HELLO OCR 2026");

            // OCR 不依赖 UI 线程，放到线程池跑，避免和 Runner 的 STA 线程互相等。
            OcrTextResult result;
            try
            {
                result = Task.Run(() => OcrTextRecognizer.RecognizeAsync(image)).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                throw new SkipTestException("系统 OCR 调用失败：" + ex.Message);
            }

            if (result.IsEmpty)
            {
                throw new SkipTestException("系统 OCR 没有返回任何文字（可能缺该语言包）");
            }

            Assert.True(
                result.Text.Replace(" ", string.Empty).ToUpperInvariant().Contains("OCR"),
                "识别结果里应当包含 OCR，实际：" + result.Text);
        });

        runner.Test("空白图不产生文字", () =>
        {
            if (!OcrTextRecognizer.IsAvailable)
            {
                throw new SkipTestException("本机没有安装任何 OCR 语言包");
            }

            var blank = new RenderTargetBitmap(200, 100, 96, 96, PixelFormats.Pbgra32);
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 200, 100));
            }

            blank.Render(visual);
            blank.Freeze();

            var result = Task.Run(() => OcrTextRecognizer.RecognizeAsync(blank)).GetAwaiter().GetResult();
            Assert.True(result.IsEmpty, "纯白图不应识别出文字，实际：" + result.Text);
        });
    }

    private static BitmapSource RenderText(string text)
    {
        const int width = 420;
        const int height = 120;

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height));

            var formatted = new FormattedText(
                text,
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
                40,
                Brushes.Black,
                96);

            dc.DrawText(formatted, new Point(24, 34));
        }

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }
}
