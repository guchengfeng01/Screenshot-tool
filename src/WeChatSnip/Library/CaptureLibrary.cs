using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WeChatSnip.Library;

/// <summary>历史里的一张截图。原图在磁盘上，内存里只留缩略图。</summary>
public sealed class LibraryItem
{
    public string FilePath { get; init; } = string.Empty;
    public DateTime CreatedAt { get; init; }
    public BitmapSource Thumbnail { get; init; } = null!;
    public int Width { get; init; }
    public int Height { get; init; }

    public string Caption => $"{CreatedAt:HH:mm}  {Width} × {Height}";
}

/// <summary>
/// 截图历史：每次截图都留一份，写文档时可以从列表里挑出来重新贴图或复制。
/// 原图存磁盘（%AppData%\WeChatSnip\library），内存只放缩略图，避免几十张 4K 图把内存吃光。
/// </summary>
public static class CaptureLibrary
{
    private const int MaxItems = 30;
    private const int ThumbnailWidth = 320;

    private static readonly List<LibraryItem> Items = new();

    /// <summary>测试用：把缓存目录指到临时路径；传 null 恢复默认目录。</summary>
    private static string? _overrideDirectory;

    public static IReadOnlyList<LibraryItem> All => Items;

    public static int Count => Items.Count;

    /// <summary>列表发生变化（新增 / 删除 / 清空）时触发，供界面刷新。</summary>
    public static event Action? Changed;

    private static string DirectoryPath => _overrideDirectory ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WeChatSnip", "library");

    /// <summary>把历史目录换到别处（测试用），并清空当前内存列表。</summary>
    public static void UseDirectory(string? path)
    {
        _overrideDirectory = path;
        Items.Clear();
    }

    /// <summary>启动时把磁盘上已有的历史读回内存（按时间倒序，最多 MaxItems 张）。</summary>
    public static void Initialize()
    {
        Items.Clear();

        try
        {
            if (!Directory.Exists(DirectoryPath)) return;

            var files = Directory.GetFiles(DirectoryPath, "*.png")
                .Select(path => new FileInfo(path))
                .OrderByDescending(info => info.LastWriteTime)
                .ToList();

            foreach (var file in files.Take(MaxItems))
            {
                var item = TryLoad(file.FullName);
                if (item != null) Items.Add(item);
            }

            // 超出上限的旧文件顺手清掉，别让缓存目录无限长。
            foreach (var stale in files.Skip(MaxItems))
            {
                TryDelete(stale.FullName);
            }

            AppLog.Write($"截图历史已加载 {Items.Count} 张");
        }
        catch (Exception ex)
        {
            AppLog.Write("截图历史加载失败: " + ex.Message);
        }
    }

    /// <summary>新增一张截图（原图落盘 + 生成缩略图）。</summary>
    public static LibraryItem? Add(BitmapSource image)
    {
        try
        {
            Directory.CreateDirectory(DirectoryPath);

            var now = DateTime.Now;
            var path = Path.Combine(DirectoryPath, $"{now:yyyyMMdd_HHmmss_fff}.png");

            using (var stream = File.Create(path))
            {
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(image));
                encoder.Save(stream);
            }

            var item = new LibraryItem
            {
                FilePath = path,
                CreatedAt = now,
                Thumbnail = MakeThumbnail(image),
                Width = image.PixelWidth,
                Height = image.PixelHeight
            };

            Items.Insert(0, item);
            Trim();
            Changed?.Invoke();
            AppLog.Write($"截图已存入历史（共 {Items.Count} 张）");
            return item;
        }
        catch (Exception ex)
        {
            AppLog.Write("截图存入历史失败: " + ex.Message);
            return null;
        }
    }

    /// <summary>按需从磁盘读原图（贴图 / 复制 / 另存时用），读不到返回 null。</summary>
    public static BitmapSource? LoadImage(LibraryItem item)
    {
        try
        {
            if (!File.Exists(item.FilePath)) return null;

            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.UriSource = new Uri(item.FilePath);
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception ex)
        {
            AppLog.Write("读取历史截图失败: " + ex.Message);
            return null;
        }
    }

    public static void Remove(LibraryItem item)
    {
        Items.Remove(item);
        TryDelete(item.FilePath);
        Changed?.Invoke();
    }

    public static void Clear()
    {
        foreach (var item in Items.ToArray()) TryDelete(item.FilePath);
        Items.Clear();
        Changed?.Invoke();
        AppLog.Write("截图历史已清空");
    }

    private static void Trim()
    {
        while (Items.Count > MaxItems)
        {
            var last = Items[^1];
            Items.RemoveAt(Items.Count - 1);
            TryDelete(last.FilePath);
        }
    }

    private static LibraryItem? TryLoad(string path)
    {
        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.UriSource = new Uri(path);
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.EndInit();
            bitmap.Freeze();

            return new LibraryItem
            {
                FilePath = path,
                CreatedAt = File.GetLastWriteTime(path),
                Thumbnail = MakeThumbnail(bitmap),
                Width = bitmap.PixelWidth,
                Height = bitmap.PixelHeight
            };
        }
        catch
        {
            // 文件损坏就跳过，不影响其它历史。
            return null;
        }
    }

    private static BitmapSource MakeThumbnail(BitmapSource image)
    {
        var sourceWidth = Math.Max(1, image.PixelWidth);
        var scale = Math.Min(1.0, ThumbnailWidth / (double)sourceWidth);

        if (scale >= 0.999) return image;

        var scaled = new TransformedBitmap(image, new ScaleTransform(scale, scale));
        scaled.Freeze();
        return scaled;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // 文件被占用时留到下次启动再清。
        }
    }
}
