using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WeChatSnip.Capture;

namespace WeChatSnip.Overlay;

/// <summary>
/// 长截图会话：隐藏截图覆盖层，按固定节奏抓取选区，交给 ScrollStitcher 拼接。
/// </summary>
public sealed class ScrollCaptureSession
{
    private readonly Int32Rect _region;
    private readonly MonitorInfo _monitor;
    private readonly Action<BitmapSource?> _finished;
    private readonly DispatcherTimer _timer;
    private readonly ScrollCaptureWindow _panel;

    private ScrollStitcher? _stitcher;
    private bool _busy;
    private bool _finishing;
    private int _appendedFrames;

    public ScrollCaptureSession(Int32Rect region, MonitorInfo monitor, Action<BitmapSource?> finished)
    {
        _region = region;
        _monitor = monitor;
        _finished = finished;

        _panel = new ScrollCaptureWindow(OnDone, OnCancel);
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(280) };
        _timer.Tick += OnTick;
    }

    public async void Start()
    {
        // 等覆盖层真正隐藏、下面的窗口恢复绘制。
        await Task.Delay(180);

        try
        {
            var frame = ScreenCapture.CaptureRegion(_region);
            _stitcher = new ScrollStitcher(_region.Width, _region.Height);
            _stitcher.AddFrame(frame, out _);

            _panel.SetPreview(_stitcher.CreatePreview(240, 240));
            _panel.SetStatus("等待滚动…");
            _panel.Place(_monitor, _region);

            _timer.Start();
            AppLog.Write($"长截图开始 {_region.Width}x{_region.Height} 面板覆盖选区={_panel.CoversSelection}");
        }
        catch (Exception ex)
        {
            AppLog.Write("长截图启动失败: " + ex);
            _finished(null);
        }
    }

    private async void OnTick(object? sender, EventArgs e)
    {
        if (_busy || _finishing || _stitcher == null) return;

        _busy = true;
        var hidden = false;

        try
        {
            if (_panel.CoversSelection)
            {
                _panel.Visibility = Visibility.Hidden;
                hidden = true;
                await Task.Delay(35);
            }

            var frame = ScreenCapture.CaptureRegion(_region);

            if (hidden)
            {
                _panel.Visibility = Visibility.Visible;
                hidden = false;
            }

            if (_stitcher.AddFrame(frame, out var rows))
            {
                _appendedFrames++;
                _panel.SetPreview(_stitcher.CreatePreview(240, 240));
                _panel.SetStatus($"已拼接 {_appendedFrames} 段 · {_stitcher.CurrentHeight} px");
                AppLog.Write($"长截图 +{rows}px = {_stitcher.CurrentHeight}px");
            }
            else if (_stitcher.IsFull)
            {
                _panel.SetStatus("已达到最大长度，点完成");
            }
        }
        catch (Exception ex)
        {
            AppLog.Write("长截图抓帧失败: " + ex.Message);
            _panel.SetStatus("抓取失败，继续滚动重试…");
        }
        finally
        {
            if (hidden) _panel.Visibility = Visibility.Visible;
            _busy = false;
        }
    }

    /// <summary>
    /// 停止抓帧并关掉控制面板，<b>不</b>回调 <c>_finished</c>。
    /// 用于会话被外部打断（覆盖层异常关闭、重复触发）时收尾，避免定时器继续抓屏。
    /// </summary>
    public void Stop()
    {
        if (_finishing) return;

        _finishing = true;
        _timer.Stop();
        _panel.ClosePanel();
        AppLog.Write("长截图会话被外部停止");
    }

    private void OnDone()
    {
        if (_finishing) return;

        _finishing = true;
        _timer.Stop();

        BitmapSource? image = null;
        try
        {
            image = _stitcher?.CreateFinal();
        }
        catch (Exception ex)
        {
            AppLog.Write("长截图生成失败: " + ex);
        }

        _panel.ClosePanel();
        _finished(image);
    }

    private void OnCancel()
    {
        if (_finishing) return;

        _finishing = true;
        _timer.Stop();
        AppLog.Write("长截图取消");

        _panel.ClosePanel();
        _finished(null);
    }
}
