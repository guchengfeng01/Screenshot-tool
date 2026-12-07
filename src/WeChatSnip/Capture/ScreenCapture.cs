using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using WeChatSnip.Interop;

namespace WeChatSnip.Capture;

public static class ScreenCapture
{
    private const int MONITORINFOF_PRIMARY = 1;

    public static IReadOnlyList<MonitorInfo> GetMonitors()
    {
        var monitors = new List<MonitorInfo>();
        var handle = GCHandle.Alloc(monitors);
        try
        {
            NativeMethods.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, MonitorEnumCallback,
                GCHandle.ToIntPtr(handle));
        }
        finally
        {
            handle.Free();
        }

        return monitors;
    }

    private static bool MonitorEnumCallback(IntPtr hMonitor, IntPtr hdc,
        ref NativeMethods.RECT lprcMonitor, IntPtr dwData)
    {
        try
        {
            var handle = GCHandle.FromIntPtr(dwData);
            if (handle.Target is not List<MonitorInfo> monitors) return true;

            var info = new NativeMethods.MONITORINFO
            {
                cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>()
            };

            if (!NativeMethods.GetMonitorInfo(hMonitor, ref info)) return true;

            uint dpiX = 96, dpiY = 96;
            try
            {
                NativeMethods.GetDpiForMonitor(hMonitor, 0, out dpiX, out dpiY);
            }
            catch
            {
                dpiX = 96;
                dpiY = 96;
            }

            if (dpiX == 0) dpiX = 96;
            if (dpiY == 0) dpiY = 96;

            var bounds = info.rcMonitor;
            var work = info.rcWork;

            monitors.Add(new MonitorInfo
            {
                Handle = hMonitor,
                Bounds = new Int32Rect(bounds.Left, bounds.Top, bounds.Width, bounds.Height),
                WorkArea = new Int32Rect(work.Left, work.Top, work.Width, work.Height),
                IsPrimary = (info.dwFlags & MONITORINFOF_PRIMARY) != 0,
                ScaleX = dpiX / 96.0,
                ScaleY = dpiY / 96.0
            });
        }
        catch
        {
            // 单个显示器枚举失败时继续枚举其他显示器。
        }

        return true;
    }

    /// <summary>
    /// 一次性抓取整个虚拟桌面（所有显示器）到一张位图。必须在显示遮罩窗口之前调用。
    /// </summary>
    public static BitmapSource CaptureVirtualScreen(out Int32Rect virtualBounds)
    {
        var x = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN);
        var y = NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN);
        var width = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN);
        var height = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN);

        if (width <= 0 || height <= 0)
        {
            throw new InvalidOperationException("无法获取屏幕尺寸。");
        }

        virtualBounds = new Int32Rect(x, y, width, height);
        return CaptureArea(x, y, width, height);
    }

    /// <summary>
    /// 抓取屏幕上的一个物理像素区域（用于滚动长截图的连续抓帧）。
    /// </summary>
    public static BitmapSource CaptureRegion(Int32Rect screenRect)
    {
        if (screenRect.Width <= 0 || screenRect.Height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(screenRect));
        }

        return CaptureArea(screenRect.X, screenRect.Y, screenRect.Width, screenRect.Height);
    }

    private static BitmapSource CaptureArea(int x, int y, int width, int height)
    {
        var screenDc = NativeMethods.GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero)
        {
            throw new InvalidOperationException("无法获取屏幕设备上下文。");
        }

        var memDc = IntPtr.Zero;
        var bitmap = IntPtr.Zero;
        var oldObject = IntPtr.Zero;

        try
        {
            memDc = NativeMethods.CreateCompatibleDC(screenDc);
            bitmap = NativeMethods.CreateCompatibleBitmap(screenDc, width, height);
            if (memDc == IntPtr.Zero || bitmap == IntPtr.Zero)
            {
                throw new InvalidOperationException("创建屏幕位图失败。");
            }

            oldObject = NativeMethods.SelectObject(memDc, bitmap);
            if (!NativeMethods.BitBlt(memDc, 0, 0, width, height, screenDc, x, y,
                    NativeMethods.SRCCOPY | NativeMethods.CAPTUREBLT))
            {
                throw new InvalidOperationException("抓取屏幕失败。");
            }

            var source = Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero,
                Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions())
                ?? throw new InvalidOperationException("无法从屏幕位图创建图像。");
            source.Freeze();
            return source;
        }
        finally
        {
            if (memDc != IntPtr.Zero && oldObject != IntPtr.Zero)
            {
                NativeMethods.SelectObject(memDc, oldObject);
            }

            if (bitmap != IntPtr.Zero) NativeMethods.DeleteObject(bitmap);
            if (memDc != IntPtr.Zero) NativeMethods.DeleteDC(memDc);
            NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    public static BitmapSource Crop(BitmapSource source, Int32Rect virtualBounds, Int32Rect area)
    {
        var rect = new Int32Rect(
            area.X - virtualBounds.X,
            area.Y - virtualBounds.Y,
            area.Width,
            area.Height);

        if (rect.Width <= 0 || rect.Height <= 0 ||
            rect.X < 0 || rect.Y < 0 ||
            rect.X + rect.Width > source.PixelWidth ||
            rect.Y + rect.Height > source.PixelHeight)
        {
            throw new ArgumentOutOfRangeException(nameof(area), "截图区域超出屏幕范围。");
        }

        var crop = new CroppedBitmap(source, rect);
        crop.Freeze();
        return crop;
    }
}
