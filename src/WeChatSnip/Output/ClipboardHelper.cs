using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WeChatSnip.Output;

/// <summary>
/// 把截图写成“最通用”的剪贴板格式。
///
/// 不能直接用 WPF 的 <c>Clipboard.SetDataObject(DataObject.SetImage(...), true)</c>：
/// 它写出的 CF_DIB 是 BI_BITFIELDS，还会附带 DataObject / System.Drawing.Bitmap /
/// System.Windows.Media.Imaging.BitmapSource / Ole Private Data 等 .NET 私有序列化格式。
/// Word、WPS、微信/QQ 输入框这类非 .NET 程序会挑到无法解析的格式，表现为粘贴后没有图、
/// 或得到一个 0 尺寸的坏图片。
///
/// 这里改成手写标准格式，和微信截图工具的做法一致：
/// CF_DIB(32bpp, BI_RGB) + CF_DIBV5 + PNG + image/png。
///
/// 不写 CF_BITMAP：32bpp 的 DIB section 句柄在本进程内可读，但别的进程通过 OLE
/// 读剪贴板时会失败（WPF/WinForms 的 Clipboard.GetImage 会报内存不足）。系统本来
/// 就会按需从 CF_DIB 合成 CF_BITMAP，所以不写它反而兼容性更好。
/// </summary>
public static class ClipboardHelper
{
    private const uint CF_DIB = 8;
    private const uint CF_DIBV5 = 17;

    private const uint GMEM_MOVEABLE = 0x0002;
    private const uint BI_RGB = 0;
    private const uint LCS_sRGB = 0x73524742;
    private const uint LCS_GM_IMAGES = 4;

    private const int Attempts = 10;
    private const int RetryDelayMs = 60;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool OpenClipboard(IntPtr owner);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetClipboardData(uint format, IntPtr memory);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RegisterClipboardFormat(string name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalFree(IntPtr memory);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr memory);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalUnlock(IntPtr memory);

    public static void Copy(BitmapSource image)
    {
        if (image == null) throw new ArgumentNullException(nameof(image));

        var converted = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        converted.Freeze();

        var width = converted.PixelWidth;
        var height = converted.PixelHeight;
        if (width <= 0 || height <= 0) throw new InvalidOperationException("截图尺寸无效。");

        var stride = width * 4;
        var pixels = new byte[stride * height];
        converted.CopyPixels(pixels, stride, 0);

        // 截图本来就是不透明图片；统一把 alpha 补成 255，避免 32bpp DIB 被当成全透明。
        for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 255;

        var dpi = converted.DpiX > 1 && converted.DpiX < 1000 ? converted.DpiX : 96;
        var pelsPerMeter = (int)Math.Round(dpi / 0.0254);

        var png = EncodePng(converted);
        var dib = BuildDib(width, height, pixels, pelsPerMeter);

        Exception? last = null;
        for (var attempt = 0; attempt < Attempts; attempt++)
        {
            if (!OpenClipboard(IntPtr.Zero))
            {
                last = new InvalidOperationException("打开剪贴板失败。");
                Thread.Sleep(RetryDelayMs);
                continue;
            }

            try
            {
                if (!EmptyClipboard())
                {
                    last = new InvalidOperationException("清空剪贴板失败。");
                    continue;
                }

                var wroteImage = TrySet(CF_DIB, dib);

                TrySet(CF_DIBV5, BuildDibV5(width, height, pixels, pelsPerMeter));

                if (png != null)
                {
                    var pngFormat = RegisterClipboardFormat("PNG");
                    if (pngFormat != 0) TrySet(pngFormat, png);

                    var imagePngFormat = RegisterClipboardFormat("image/png");
                    if (imagePngFormat != 0) TrySet(imagePngFormat, png);
                }

                if (wroteImage) return;

                last = new InvalidOperationException("写入剪贴板图像失败。");
            }
            finally
            {
                CloseClipboard();
            }

            Thread.Sleep(RetryDelayMs);
        }

        throw new InvalidOperationException("无法写入剪贴板，可能被其他程序占用。", last);
    }

    private static bool TrySet(uint format, byte[] data)
    {
        var handle = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)data.Length);
        if (handle == IntPtr.Zero) return false;

        var pointer = GlobalLock(handle);
        if (pointer == IntPtr.Zero)
        {
            GlobalFree(handle);
            return false;
        }

        try
        {
            Marshal.Copy(data, 0, pointer, data.Length);
        }
        finally
        {
            GlobalUnlock(handle);
        }

        if (SetClipboardData(format, handle) != IntPtr.Zero) return true;

        GlobalFree(handle);
        return false;
    }

    private static byte[] BuildDib(int width, int height, byte[] pixels, int pelsPerMeter)
    {
        var stride = width * 4;
        var header = new byte[40];
        WriteInt(header, 0, 40);
        WriteInt(header, 4, width);
        WriteInt(header, 8, height);
        WriteShort(header, 12, 1);
        WriteShort(header, 14, 32);
        WriteInt(header, 16, (int)BI_RGB);
        WriteInt(header, 20, stride * height);
        WriteInt(header, 24, pelsPerMeter);
        WriteInt(header, 28, pelsPerMeter);

        return Combine(header, FlipRows(pixels, width, height));
    }

    private static byte[] BuildDibV5(int width, int height, byte[] pixels, int pelsPerMeter)
    {
        var stride = width * 4;
        var header = new byte[124];
        WriteInt(header, 0, 124);
        WriteInt(header, 4, width);
        WriteInt(header, 8, height);
        WriteShort(header, 12, 1);
        WriteShort(header, 14, 32);
        WriteInt(header, 16, (int)BI_RGB);
        WriteInt(header, 20, stride * height);
        WriteInt(header, 24, pelsPerMeter);
        WriteInt(header, 28, pelsPerMeter);
        WriteInt(header, 40, unchecked((int)0x00FF0000));
        WriteInt(header, 44, 0x0000FF00);
        WriteInt(header, 48, 0x000000FF);
        WriteInt(header, 52, unchecked((int)0xFF000000));
        WriteInt(header, 56, unchecked((int)LCS_sRGB));
        WriteInt(header, 108, (int)LCS_GM_IMAGES);

        return Combine(header, FlipRows(pixels, width, height));
    }

    private static byte[] FlipRows(byte[] pixels, int width, int height)
    {
        var stride = width * 4;
        var flipped = new byte[pixels.Length];
        for (var y = 0; y < height; y++)
        {
            Buffer.BlockCopy(pixels, y * stride, flipped, (height - 1 - y) * stride, stride);
        }

        return flipped;
    }

    private static byte[] Combine(byte[] first, byte[] second)
    {
        var result = new byte[first.Length + second.Length];
        Buffer.BlockCopy(first, 0, result, 0, first.Length);
        Buffer.BlockCopy(second, 0, result, first.Length, second.Length);
        return result;
    }

    private static void WriteInt(byte[] buffer, int offset, int value) =>
        BitConverter.GetBytes(value).CopyTo(buffer, offset);

    private static void WriteShort(byte[] buffer, int offset, int value) =>
        BitConverter.GetBytes((short)value).CopyTo(buffer, offset);

    private static byte[]? EncodePng(BitmapSource image)
    {
        try
        {
            using var stream = new MemoryStream();
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            encoder.Save(stream);
            return stream.ToArray();
        }
        catch
        {
            // PNG 只是兼容性补充，失败时还有 DIB 可以粘贴。
            return null;
        }
    }
}
