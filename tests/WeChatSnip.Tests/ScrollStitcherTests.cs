using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WeChatSnip.Overlay;

namespace WeChatSnip.Tests;

/// <summary>
/// 长截图拼接的核心是"在上一帧里找一条横带、到当前帧里搜它的新位置"。
/// 这块逻辑不依赖任何窗口，最适合先钉死在测试里。
/// </summary>
public static class ScrollStitcherTests
{
    private const int Width = 200;
    private const int Height = 120;

    public static void Register(TestRunner runner)
    {
        runner.Section("ScrollStitcher 长图拼接");

        runner.Test("首帧整帧写入画布", () =>
        {
            var stitcher = new ScrollStitcher(Width, Height);
            var added = stitcher.AddFrame(Frame(0), out var rows);

            Assert.True(added, "首帧应当被接收");
            Assert.Equal(Height, rows);
            Assert.Equal(Height, stitcher.CurrentHeight);
            Assert.False(stitcher.IsFull);
        });

        runner.Test("内容没变的帧不重复拼接", () =>
        {
            var stitcher = new ScrollStitcher(Width, Height);
            stitcher.AddFrame(Frame(0), out _);

            var added = stitcher.AddFrame(Frame(0), out var rows);

            Assert.False(added, "完全相同的帧不应产生新内容");
            Assert.Equal(0, rows);
            Assert.Equal(Height, stitcher.CurrentHeight);
        });

        runner.Test("向下滚动 20 px 只追加 20 行", () =>
        {
            var stitcher = new ScrollStitcher(Width, Height);
            stitcher.AddFrame(Frame(0), out _);

            var added = stitcher.AddFrame(Frame(20), out var rows);

            Assert.True(added, "滚动后应当拼上新内容");
            Assert.Equal(20, rows);
            Assert.Equal(Height + 20, stitcher.CurrentHeight);
        });

        runner.Test("连续滚动多次的累计高度正确", () =>
        {
            var stitcher = new ScrollStitcher(Width, Height);
            stitcher.AddFrame(Frame(0), out _);
            stitcher.AddFrame(Frame(20), out _);
            stitcher.AddFrame(Frame(45), out var rows);

            // 第三帧相对第二帧滚了 25 px。基准帧会按上一次抓到的帧算，所以是 25 而不是 45。
            Assert.Equal(25, rows);
            Assert.Equal(Height + 45, stitcher.CurrentHeight);
        });

        runner.Test("纯色横带没有纹理时不乱拼", () =>
        {
            var stitcher = new ScrollStitcher(Width, Height);
            stitcher.AddFrame(Solid(120), out _);

            var added = stitcher.AddFrame(Solid(150), out var rows);

            Assert.False(added, "纯色画面找不到可靠的重叠位置，应当放弃拼接");
            Assert.Equal(0, rows);
        });

        runner.Test("到达最大高度后不再增长", () =>
        {
            var stitcher = new ScrollStitcher(Width, Height, maxHeight: 150);
            stitcher.AddFrame(Frame(0), out _);
            stitcher.AddFrame(Frame(20), out _);
            stitcher.AddFrame(Frame(40), out var rows);

            // 只剩 10 px 空间，最多补 10 行。
            Assert.Equal(10, rows);
            Assert.Equal(150, stitcher.CurrentHeight);
            Assert.True(stitcher.IsFull, "已经顶到上限");
        });

        runner.Test("导出图高度等于已拼接高度", () =>
        {
            var stitcher = new ScrollStitcher(Width, Height);
            stitcher.AddFrame(Frame(0), out _);
            stitcher.AddFrame(Frame(15), out _);

            var final = stitcher.CreateFinal();

            Assert.Equal(Width, final.PixelWidth);
            Assert.Equal(Height + 15, final.PixelHeight);
        });

        runner.Test("帧尺寸不一致时直接拒绝", () =>
        {
            var stitcher = new ScrollStitcher(Width, Height);
            var wrongSize = CreateBitmap(Width / 2, Height, (x, y) => 200);

            var added = stitcher.AddFrame(wrongSize, out var rows);

            Assert.False(added);
            Assert.Equal(0, rows);
        });

        runner.Test("构造参数非法时报错", () =>
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new ScrollStitcher(0, 100));
        });
    }

    /// <summary>
    /// 造一张"内容整体上移 offset 行"的下一帧：上半部分是原图的第 offset.. 行，
    /// 底部补上从没出现过的新图案，模拟滚动出来的新内容。
    /// </summary>
    private static BitmapSource Frame(int offset) =>
        CreateBitmap(Width, Height, (x, y) =>
        {
            var sourceRow = y + offset;
            return sourceRow < Height ? Pattern(x, sourceRow) : Pattern(x, sourceRow + 1000);
        });

    private static BitmapSource Solid(byte value) => CreateBitmap(Width, Height, (_, _) => value);

    /// <summary>逐像素的确定性伪随机图案，保证平移后能唯一匹配。</summary>
    private static byte Pattern(int x, int y)
    {
        var mixed = ((x * 37) ^ (y * 91)) + (x * y) % 13;
        return (byte)(mixed % 211 + 20);
    }

    private static BitmapSource CreateBitmap(int width, int height, Func<int, int, byte> pixel)
    {
        var stride = width * 4;
        var bytes = new byte[stride * height];

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var value = pixel(x, y);
                var offset = y * stride + x * 4;
                bytes[offset] = value;
                bytes[offset + 1] = value;
                bytes[offset + 2] = value;
                bytes[offset + 3] = 255;
            }
        }

        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, bytes, stride);
        bitmap.Freeze();
        return bitmap;
    }
}
