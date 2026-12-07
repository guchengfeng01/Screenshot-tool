using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WeChatSnip.Capture;
using WeChatSnip.Interop;
using WeChatSnip.Settings;

namespace WeChatSnip.Overlay;

public sealed class CaptureResult
{
    public BitmapSource Image { get; init; } = null!;
    public bool CopyToClipboard { get; init; }
    public string? SavePath { get; init; }

    /// <summary>非空时，截图流程结束后把它作为贴图窗口显示。</summary>
    public BitmapSource? PinImage { get; init; }

    public Int32Rect PinRect { get; init; }
}

public sealed class OverlayManager
{
    private readonly BitmapSource _frozen;
    private readonly Int32Rect _virtualBounds;
    private readonly AppSettings _settings;
    private readonly List<OverlayWindow> _windows = new();

    private readonly TaskCompletionSource<CaptureResult?> _completion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public AppSettings Settings => _settings;

    public OverlayManager(BitmapSource frozen, Int32Rect virtualBounds, AppSettings settings)
    {
        _frozen = frozen;
        _virtualBounds = virtualBounds;
        _settings = settings;
    }

    public async Task<CaptureResult?> ShowAsync()
    {
        var monitors = ScreenCapture.GetMonitors();
        if (monitors.Count == 0)
        {
            throw new InvalidOperationException("没有找到可用的显示器。");
        }

        // 所有屏缩放一致时只开一块窗口盖住整个虚拟桌面：
        // 选区、标注、悬停吸附、输出全部天然跨屏，坐标系也只有虚拟桌面这一套。
        var unified = DesktopLayout.TryCreateUnified(monitors, _virtualBounds);
        if (unified != null)
        {
            AppLog.Write($"覆盖层合并为单窗口：{monitors.Count} 块屏，虚拟桌面 " +
                         $"{_virtualBounds.X},{_virtualBounds.Y} {_virtualBounds.Width}x{_virtualBounds.Height}，缩放 {unified.ScaleX:0.##}");

            var window = new OverlayWindow(this, unified, _frozen);
            _windows.Add(window);
            window.ShowOverlay();

            await Dispatcher.Yield(DispatcherPriority.Loaded);
            window.ActivateOverlay();

            return await _completion.Task;
        }

        // 混合 DPI：只能一屏一窗口（跨屏框选在 Windows 上做不到不失真，就不硬做）。
        AppLog.Write("显示器缩放比例不一致，按屏幕分别创建覆盖层（不支持跨屏框选）：" +
                     string.Join("; ", monitors.Select(
                         m => $"{m.Bounds.X},{m.Bounds.Y} {m.Bounds.Width}x{m.Bounds.Height} @{m.ScaleX:0.##}")));

        foreach (var monitor in monitors)
        {
            var crop = ScreenCapture.Crop(_frozen, _virtualBounds, monitor.Bounds);
            var window = new OverlayWindow(this, monitor, crop);
            _windows.Add(window);
            window.ShowOverlay();
        }

        // 等所有覆盖窗口完成首次布局，再激活光标所在的那一块。
        await Dispatcher.Yield(DispatcherPriority.Loaded);

        NativeMethods.GetCursorPos(out var cursor);
        var current = monitors.FirstOrDefault(m => Contains(m.Bounds, cursor.X, cursor.Y)) ?? monitors[0];
        var active = _windows.FirstOrDefault(w => w.Monitor.Handle == current.Handle) ?? _windows[0];
        active.ActivateOverlay();
        active.ShowOverlayHint("显示器缩放比例不一致，本次只能在单块屏幕内框选");

        return await _completion.Task;
    }

    /// <summary>从完整冻结图里按虚拟桌面坐标裁剪，供跨屏输出使用。</summary>
    public BitmapSource CropVirtual(Int32Rect virtualRect) =>
        ScreenCapture.Crop(_frozen, _virtualBounds, virtualRect);

    public void HideAll()
    {
        foreach (var window in _windows)
        {
            window.Visibility = Visibility.Hidden;
        }
    }

    public void Finish(CaptureResult? result)
    {
        if (!_completion.TrySetResult(result)) return;

        foreach (var window in _windows.ToArray())
        {
            try
            {
                window.Close();
            }
            catch
            {
                // 关闭覆盖层时的异常不影响截图结果。
            }
        }

        _windows.Clear();
    }

    private static bool Contains(Int32Rect rect, int x, int y) =>
        x >= rect.X && x < rect.X + rect.Width &&
        y >= rect.Y && y < rect.Y + rect.Height;
}
