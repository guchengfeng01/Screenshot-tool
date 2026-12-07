using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WeChatSnip.Tests;

/// <summary>
/// 把一张方形图片打成多尺寸 .ico（每个尺寸用 PNG 压缩存放，Vista 以后的 Windows 都认）。
/// 开发自检用：换了图标素材之后跑一次，不用再找第三方工具。
/// </summary>
internal static class IcoTool
{
    private static readonly int[] Sizes = { 16, 20, 24, 32, 40, 48, 64, 128, 256 };

    /// <summary>
    /// 生成多尺寸 ico。
    /// <paramref name="logoMode"/> = false：把整张图当成圆角卡片（截图助手以前的红绿手绘图那种）。
    /// <paramref name="logoMode"/> = true：这张图是"透明背景的纯图形"，先裁掉四周空白再居中放大，不加圆角。
    /// </summary>
    public static int Run(string sourcePath, string outputPath, bool logoMode = false)
    {
        if (!File.Exists(sourcePath))
        {
            Console.WriteLine("找不到图片：" + sourcePath);
            return 2;
        }

        // Uri 构造要求绝对路径，相对路径传进来会直接抛。
        var absoluteSource = Path.GetFullPath(sourcePath);
        var decoder = BitmapDecoder.Create(new Uri(absoluteSource), BitmapCreateOptions.None,
            BitmapCacheOption.OnLoad);
        var frame = decoder.Frames[0];

        BitmapSource prepared;

        if (logoMode)
        {
            // 纯图形素材通常是在白/米白画布上导出的（哪怕扩展名是 png、也可能没有 alpha 通道）。
            // 先按"和背景色的距离"做一次软抠图，让背景真正透明——否则图标在深色任务栏上会是一个白方块。
            var transparent = MakeBackgroundTransparent(frame);
            var content = FindContent(transparent, out var bounds);

            Console.WriteLine($"原图 {frame.PixelWidth}×{frame.PixelHeight}，" +
                              $"内容区域 {bounds.X},{bounds.Y} {bounds.Width}×{bounds.Height}");

            prepared = content;
        }
        else
        {
            // 居中裁成正方形：图标必须是方的，源图不是正方形时两侧留白会显得偏。
            var side = Math.Min(frame.PixelWidth, frame.PixelHeight);
            var cropX = (frame.PixelWidth - side) / 2;
            var cropY = (frame.PixelHeight - side) / 2;

            var square = new CroppedBitmap(frame, new Int32Rect(cropX, cropY, side, side));
            square.Freeze();
            prepared = square;
        }

        var images = new List<byte[]>(Sizes.Length);
        foreach (var size in Sizes) images.Add(RenderPng(prepared, size, logoMode));

        WriteIco(outputPath, images);

        // 顺手把 256 和 32 两个尺寸单独存成 PNG，方便肉眼检查图标实际长什么样。
        var baseName = Path.Combine(
            Path.GetDirectoryName(outputPath) ?? ".",
            Path.GetFileNameWithoutExtension(outputPath));

        File.WriteAllBytes(baseName + "-256.png", images[^1]);
        File.WriteAllBytes(baseName + "-32.png", images[Array.IndexOf(Sizes, 32)]);

        Console.WriteLine($"已生成 {outputPath}");
        Console.WriteLine($"尺寸：{string.Join(" / ", Sizes)}");
        Console.WriteLine($"大小：{new FileInfo(outputPath).Length / 1024.0:0.0} KB");
        return 0;
    }

    /// <summary>
    /// 取"资源管理器实际会显示"的图标（走 shell 图标缓存，和桌面看到的一致）。
    /// 用来判断到底是文件里真没换图标，还是缓存还挂着旧的。
    /// </summary>
    public static int ShellIcon(string path, string outputPath)
    {
        if (!File.Exists(path))
        {
            Console.WriteLine("找不到文件：" + path);
            return 2;
        }

        var info = new SHFILEINFO();
        var result = SHGetFileInfo(Path.GetFullPath(path), 0, ref info,
            (uint)System.Runtime.InteropServices.Marshal.SizeOf<SHFILEINFO>(), SHGFI_ICON | SHGFI_LARGEICON);

        if (result == IntPtr.Zero || info.hIcon == IntPtr.Zero)
        {
            Console.WriteLine("取不到 shell 图标。");
            return 3;
        }

        try
        {
            var bitmap = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(
                info.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            bitmap.Freeze();

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));

            using (var stream = File.Create(outputPath))
            {
                encoder.Save(stream);
            }

            Console.WriteLine($"已导出 shell 图标 {outputPath}（{bitmap.PixelWidth}x{bitmap.PixelHeight}）");
            return 0;
        }
        finally
        {
            DestroyIcon(info.hIcon);
        }
    }

    [System.Runtime.InteropServices.StructLayout(
        System.Runtime.InteropServices.LayoutKind.Sequential,
        CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;

        [System.Runtime.InteropServices.MarshalAs(
            System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;

        [System.Runtime.InteropServices.MarshalAs(
            System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    }

    private const uint SHGFI_ICON = 0x000000100;
    private const uint SHGFI_LARGEICON = 0x000000000;

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(string path, uint fileAttributes, ref SHFILEINFO info,
        uint fileInfoSize, uint flags);

    /// <summary>
    /// 把图标贴在指定颜色的底上导出，用来模拟"深色任务栏 / 浅色桌面"下到底好不好看。
    /// <paramref name="scale"/> 用来把小尺寸放大观察（用最近邻，保持像素边缘清晰）。
    /// </summary>
    public static int MockPreview(string iconPath, string outputPath, string backgroundHex, int scale = 1)
    {
        var decoder = BitmapDecoder.Create(new Uri(Path.GetFullPath(iconPath)), BitmapCreateOptions.None,
            BitmapCacheOption.OnLoad);
        var icon = decoder.Frames[0];

        var width = icon.PixelWidth * Math.Max(1, scale);
        var height = icon.PixelHeight * Math.Max(1, scale);

        Color background;
        try
        {
            background = (Color)ColorConverter.ConvertFromString(backgroundHex);
        }
        catch
        {
            background = Color.FromRgb(0x20, 0x20, 0x20);
        }

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(background), null, new Rect(0, 0, width, height));
            RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.NearestNeighbor);
            dc.DrawImage(icon, new Rect(0, 0, width, height));
        }

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));

        using (var stream = File.Create(outputPath))
        {
            encoder.Save(stream);
        }

        Console.WriteLine($"已保存 {outputPath}（{width}x{height}，底色 {backgroundHex}）");
        return 0;
    }

    /// <summary>
    /// 把和左上角背景色接近的像素改成透明（带一段过渡区间，边缘才不会有白边或锯齿）。
    /// 图形内部的颜色离背景很远，不会被误伤。
    /// </summary>
    private static BitmapSource MakeBackgroundTransparent(BitmapSource frame)
    {
        var converted = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        converted.Freeze();

        var width = converted.PixelWidth;
        var height = converted.PixelHeight;
        var stride = width * 4;
        var pixels = new byte[stride * height];
        converted.CopyPixels(pixels, stride, 0);

        var backgroundB = pixels[0];
        var backgroundG = pixels[1];
        var backgroundR = pixels[2];

        // 距离 <= 16 全透明，>= 42 全保留，中间线性过渡。
        const double fullyTransparent = 16;
        const double fullyOpaque = 42;

        for (var i = 0; i < pixels.Length; i += 4)
        {
            var b = pixels[i];
            var g = pixels[i + 1];
            var r = pixels[i + 2];

            var dr = r - backgroundR;
            var dg = g - backgroundG;
            var db = b - backgroundB;
            var distance = Math.Sqrt(dr * dr + dg * dg + db * db);

            double alpha;
            if (distance <= fullyTransparent) alpha = 0;
            else if (distance >= fullyOpaque) alpha = 1;
            else alpha = (distance - fullyTransparent) / (fullyOpaque - fullyTransparent);

            pixels[i + 3] = (byte)Math.Round(alpha * 255);
        }

        var result = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        result.Freeze();
        return result;
    }

    /// <summary>
    /// 找出画面里"真正有内容"的那一块：透明背景看 alpha，不透明背景看和左上角底色的差异。
    /// 纯图形的图标素材四周通常留了大片空白，不裁掉的话图标会显得又小又偏。
    /// </summary>
    private static BitmapSource FindContent(BitmapSource frame, out Int32Rect bounds)
    {
        var converted = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        converted.Freeze();

        var width = converted.PixelWidth;
        var height = converted.PixelHeight;
        var stride = width * 4;
        var pixels = new byte[stride * height];
        converted.CopyPixels(pixels, stride, 0);

        // 左上角像素作为背景色参照；判断这张图到底是不是透明底。
        var bgB = pixels[0];
        var bgG = pixels[1];
        var bgR = pixels[2];
        var bgA = pixels[3];
        var hasAlpha = bgA < 16;

        int minX = width, minY = height, maxX = -1, maxY = -1;

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var index = y * stride + x * 4;
                var b = pixels[index];
                var g = pixels[index + 1];
                var r = pixels[index + 2];
                var a = pixels[index + 3];

                var visible = hasAlpha
                    ? a > 8
                    : (a > 8 && (Math.Abs(r - bgR) + Math.Abs(g - bgG) + Math.Abs(b - bgB) > 30));

                if (!visible) continue;

                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }
        }

        if (maxX < 0)
        {
            // 整张图都等于背景色，退回原图，别生成一个空图标。
            bounds = new Int32Rect(0, 0, width, height);
            return converted;
        }

        bounds = new Int32Rect(minX, minY, maxX - minX + 1, maxY - minY + 1);

        var cropped = new CroppedBitmap(converted, bounds);
        cropped.Freeze();
        return cropped;
    }

    /// <summary>把 exe 里嵌入的图标取出来存成 PNG，用来确认打包时图标真的换进去了。</summary>
    public static int ExtractExeIcon(string exePath, string outputPath, int size = 256)
    {
        if (!File.Exists(exePath))
        {
            Console.WriteLine("找不到文件：" + exePath);
            return 2;
        }

        var icons = new IntPtr[1];
        var ids = new uint[1];

        var count = PrivateExtractIcons(exePath, 0, size, size, icons, ids, 1, 0);
        if (count == 0 || icons[0] == IntPtr.Zero)
        {
            Console.WriteLine("这个 exe 里没有可提取的图标。");
            return 3;
        }

        try
        {
            var bitmap = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(
                icons[0], Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            bitmap.Freeze();

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));

            using (var stream = File.Create(outputPath))
            {
                encoder.Save(stream);
            }

            Console.WriteLine($"已导出 exe 图标 {outputPath}（{bitmap.PixelWidth}x{bitmap.PixelHeight}）");
            return 0;
        }
        finally
        {
            DestroyIcon(icons[0]);
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern uint PrivateExtractIcons(string fileName, int iconIndex, int cx, int cy,
        IntPtr[] icons, uint[] iconIds, uint iconCount, uint flags);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    private static byte[] RenderPng(BitmapSource source, int size, bool logoMode)
    {
        var visual = new DrawingVisual();

        using (var dc = visual.RenderOpen())
        {
            RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);

            if (logoMode)
            {
                // 纯图形：等比放到画布里、四周留 5% 呼吸空间，不做圆角裁切
                // （透明底的图形本来就没有卡片轮廓，加圆角只会把图形边缘啃掉）。
                var margin = size * 0.05;
                var box = size - margin * 2;
                var scale = Math.Min(box / source.PixelWidth, box / source.PixelHeight);

                var width = source.PixelWidth * scale;
                var height = source.PixelHeight * scale;

                dc.DrawImage(source, new Rect((size - width) / 2, (size - height) / 2, width, height));
            }
            else
            {
                // 卡片式：铺满画布，圆角裁切，让图标在深色任务栏 / 开始菜单上不会露出四个白直角。
                var radius = size * 0.2;
                dc.PushClip(new RectangleGeometry(new Rect(0, 0, size, size), radius, radius));
                dc.DrawImage(source, new Rect(0, 0, size, size));
                dc.Pop();
            }
        }

        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));

        using var buffer = new MemoryStream();
        encoder.Save(buffer);
        return buffer.ToArray();
    }

    /// <summary>ICONDIR + ICONDIRENTRY[] + 各尺寸 PNG 数据。</summary>
    private static void WriteIco(string path, IReadOnlyList<byte[]> images)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream);

        writer.Write((ushort)0);                 // reserved
        writer.Write((ushort)1);                 // type: 1 = icon
        writer.Write((ushort)images.Count);

        var offset = 6 + 16 * images.Count;

        for (var i = 0; i < images.Count; i++)
        {
            var size = Sizes[i];

            writer.Write((byte)(size >= 256 ? 0 : size));   // 0 表示 256
            writer.Write((byte)(size >= 256 ? 0 : size));
            writer.Write((byte)0);                          // 调色板数量
            writer.Write((byte)0);                          // reserved
            writer.Write((ushort)1);                        // planes
            writer.Write((ushort)32);                       // bpp
            writer.Write(images[i].Length);
            writer.Write(offset);

            offset += images[i].Length;
        }

        foreach (var data in images) writer.Write(data);
    }
}
