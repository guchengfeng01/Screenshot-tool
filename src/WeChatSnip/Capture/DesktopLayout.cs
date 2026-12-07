using System;
using System.Collections.Generic;
using System.Windows;

namespace WeChatSnip.Capture;

/// <summary>
/// 决定覆盖层怎么铺：一块大窗口盖住整个虚拟桌面，还是每块屏各一个窗口。
///
/// 为什么不一概用一块大窗口？Windows 的每显示器 DPI 是"窗口级"的——一块跨屏窗口
/// 只按它所处的那块屏的缩放比例渲染，跑到缩放比例不同的另一块屏上就会被系统整体拉伸，
/// 冻结的截图跟着变模糊、坐标也会偏。所以：
///   · 所有屏缩放一致（绝大多数情况，含单屏）→ 一块窗口，天然支持跨屏框选、跨屏标注；
///   · 缩放不一致 → 退回每屏一块窗口，跨屏框选暂时不可用，但不至于画错。
/// </summary>
public static class DesktopLayout
{
    /// <summary>缩放比例的比较容差：125% 与 125%（1.25 与 1.2499）视为一致。</summary>
    private const double ScaleTolerance = 0.01;

    /// <summary>
    /// 缩放统一时返回一个"合成显示器"（覆盖整个虚拟桌面），否则返回 null。
    /// 单显示器也会返回合成对象——和原来的单屏窗口完全等价，但代码路径只有一条。
    /// </summary>
    public static MonitorInfo? TryCreateUnified(IReadOnlyList<MonitorInfo> monitors, Int32Rect virtualBounds)
    {
        if (monitors.Count == 0) return null;
        if (virtualBounds.Width <= 0 || virtualBounds.Height <= 0) return null;

        var scaleX = Normalize(monitors[0].ScaleX);
        var scaleY = Normalize(monitors[0].ScaleY);

        for (var i = 1; i < monitors.Count; i++)
        {
            if (Math.Abs(Normalize(monitors[i].ScaleX) - scaleX) > ScaleTolerance) return null;
            if (Math.Abs(Normalize(monitors[i].ScaleY) - scaleY) > ScaleTolerance) return null;
        }

        return new MonitorInfo
        {
            // 虚拟桌面没有 HMONITOR，用零句柄表示"合成显示器"。
            Handle = IntPtr.Zero,
            Bounds = virtualBounds,
            WorkArea = virtualBounds,
            IsPrimary = true,
            ScaleX = scaleX,
            ScaleY = scaleY
        };
    }

    private static double Normalize(double scale) => scale > 0.1 ? scale : 1.0;
}
