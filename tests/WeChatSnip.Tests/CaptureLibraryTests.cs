using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WeChatSnip.Library;

namespace WeChatSnip.Tests;

/// <summary>
/// 截图历史要落盘、要能读回来，还要在超出上限时清掉最旧的——这些都值得钉住。
/// </summary>
public static class CaptureLibraryTests
{
    public static void Register(TestRunner runner)
    {
        runner.Section("CaptureLibrary 截图历史");

        runner.Test("新增后落盘并能按原尺寸读回", () =>
        {
            WithTempLibrary(dir =>
            {
                CaptureLibrary.Initialize();

                var item = CaptureLibrary.Add(Bitmap(160, 90));

                Assert.True(item != null, "应当返回一条历史记录");
                Assert.Equal(1, CaptureLibrary.Count);
                Assert.True(File.Exists(item!.FilePath), "原图应当写到磁盘");
                Assert.Equal(160, item.Width);

                var loaded = CaptureLibrary.LoadImage(item);
                Assert.True(loaded != null, "应当能从磁盘读回原图");
                Assert.Equal(160, loaded!.PixelWidth);
                Assert.Equal(90, loaded.PixelHeight);
            });
        });

        runner.Test("缩略图按宽度等比缩小，不变形", () =>
        {
            WithTempLibrary(_ =>
            {
                CaptureLibrary.Initialize();
                var item = CaptureLibrary.Add(Bitmap(1280, 720));

                Assert.True(item!.Thumbnail.PixelWidth <= 320, "缩略图宽度不应超过 320");
                var ratioSource = 1280.0 / 720.0;
                var ratioThumb = item.Thumbnail.PixelWidth / (double)item.Thumbnail.PixelHeight;
                Assert.True(Math.Abs(ratioSource - ratioThumb) < 0.02,
                    $"缩放后比例应当保持，实际 {ratioThumb:0.###} vs {ratioSource:0.###}");
            });
        });

        runner.Test("删除会同时清掉磁盘文件", () =>
        {
            WithTempLibrary(_ =>
            {
                CaptureLibrary.Initialize();
                var item = CaptureLibrary.Add(Bitmap(40, 30))!;
                var path = item.FilePath;

                CaptureLibrary.Remove(item);

                Assert.Equal(0, CaptureLibrary.Count);
                Assert.False(File.Exists(path), "磁盘上的缓存也应当被删除");
            });
        });

        runner.Test("清空后列表为空且目录里没有残留", () =>
        {
            WithTempLibrary(dir =>
            {
                CaptureLibrary.Initialize();
                CaptureLibrary.Add(Bitmap(50, 40));
                CaptureLibrary.Add(Bitmap(50, 40));

                CaptureLibrary.Clear();

                Assert.Equal(0, CaptureLibrary.Count);
                Assert.Equal(0, Directory.GetFiles(dir, "*.png").Length);
            });
        });

        runner.Test("超出上限时自动淘汰最旧的", () =>
        {
            WithTempLibrary(dir =>
            {
                CaptureLibrary.Initialize();

                // 上限 30 张：多塞 5 张，应当只留 30 张、磁盘上也只剩 30 个文件。
                for (var i = 0; i < 35; i++)
                {
                    CaptureLibrary.Add(Bitmap(20, 20));
                }

                Assert.Equal(30, CaptureLibrary.Count);
                Assert.Equal(30, Directory.GetFiles(dir, "*.png").Length);
            });
        });

        runner.Test("重启后能从磁盘恢复历史", () =>
        {
            WithTempLibrary(dir =>
            {
                CaptureLibrary.Initialize();
                CaptureLibrary.Add(Bitmap(64, 48));

                // 模拟重启：丢掉内存列表（目录不变），再重新加载一遍。
                CaptureLibrary.UseDirectory(dir);
                Assert.Equal(0, CaptureLibrary.Count);
                CaptureLibrary.Initialize();

                Assert.Equal(1, CaptureLibrary.Count);
                Assert.Equal(64, CaptureLibrary.All[0].Width);
            });
        });

        runner.Test("文件缺失时读取返回 null 而不是抛异常", () =>
        {
            WithTempLibrary(_ =>
            {
                CaptureLibrary.Initialize();
                var item = CaptureLibrary.Add(Bitmap(30, 20))!;
                File.Delete(item.FilePath);

                var loaded = CaptureLibrary.LoadImage(item);

                Assert.True(loaded == null, "文件没了应当返回 null");
            });
        });
    }

    private static void WithTempLibrary(Action<string> body)
    {
        var directory = Path.Combine(Path.GetTempPath(), "wechatsnip-lib-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        CaptureLibrary.UseDirectory(directory);

        try
        {
            body(directory);
        }
        finally
        {
            CaptureLibrary.UseDirectory(null);

            try
            {
                if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
            }
            catch
            {
                // 临时目录清不掉不影响测试结论。
            }
        }
    }

    private static BitmapSource Bitmap(int width, int height)
    {
        var stride = width * 4;
        var pixels = new byte[stride * height];

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var offset = y * stride + x * 4;
                pixels[offset] = (byte)(x % 256);
                pixels[offset + 1] = (byte)(y % 256);
                pixels[offset + 2] = 180;
                pixels[offset + 3] = 255;
            }
        }

        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        bitmap.Freeze();
        return bitmap;
    }
}
