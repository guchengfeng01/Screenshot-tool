using System;
using System.Windows;

namespace WeChatSnip.Capture;

public sealed class MonitorInfo
{
    public IntPtr Handle { get; init; }
    public Int32Rect Bounds { get; init; }
    public Int32Rect WorkArea { get; init; }
    public bool IsPrimary { get; init; }
    public double ScaleX { get; init; } = 1.0;
    public double ScaleY { get; init; } = 1.0;
}
