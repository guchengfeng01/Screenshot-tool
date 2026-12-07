using System;
using System.Collections.Generic;

namespace WeChatSnip.Overlay;

/// <summary>
/// 所有贴图窗口的登记处。
/// 贴图通常是"看一眼就关"，但对照场景（一边看设计稿一边写代码）会同时开好几张，
/// 挨个点关闭太烦，于是统一在这里做列表、批量显隐和一键关闭。
/// </summary>
public static class PinManager
{
    private static readonly List<PinWindow> Pins = new();

    public static IReadOnlyList<PinWindow> All => Pins;

    public static int Count => Pins.Count;

    /// <summary>是否至少有一张贴图正显示着。</summary>
    public static bool AnyVisible
    {
        get
        {
            foreach (var pin in Pins)
            {
                if (pin.IsVisible) return true;
            }

            return false;
        }
    }

    public static void Register(PinWindow pin)
    {
        if (!Pins.Contains(pin)) Pins.Add(pin);
    }

    public static void Unregister(PinWindow pin) => Pins.Remove(pin);

    /// <summary>全部隐藏 ↔ 全部显示。返回操作之后是否处于显示状态。</summary>
    public static bool ToggleVisibility()
    {
        var show = !AnyVisible;

        foreach (var pin in Pins.ToArray())
        {
            if (show) pin.ShowPinned();
            else pin.HidePinned();
        }

        return show;
    }

    public static void ShowAll()
    {
        foreach (var pin in Pins.ToArray()) pin.ShowPinned();
    }

    public static void HideAll()
    {
        foreach (var pin in Pins.ToArray()) pin.HidePinned();
    }

    public static void CloseAll()
    {
        foreach (var pin in Pins.ToArray())
        {
            try
            {
                pin.Close();
            }
            catch
            {
                // 贴图已关闭时忽略。
            }
        }
    }

    /// <summary>托盘菜单用的摘要文字。</summary>
    public static string Describe()
    {
        if (Pins.Count == 0) return "贴图（暂无）";

        var visible = 0;
        foreach (var pin in Pins)
        {
            if (pin.IsVisible) visible++;
        }

        return visible == Pins.Count
            ? $"贴图（{Pins.Count} 张）"
            : $"贴图（{visible}/{Pins.Count} 显示）";
    }
}
