using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WeChatSnip.Capture;
using WeChatSnip.Interop;

namespace WeChatSnip.Overlay;

public partial class ScrollCaptureWindow : Window
{
    private readonly Action _done;
    private readonly Action _cancel;
    private bool _allowClose;

    public bool CoversSelection { get; private set; }

    public ScrollCaptureWindow(Action done, Action cancel)
    {
        _done = done;
        _cancel = cancel;

        InitializeComponent();
        VersionText.Text = "v" + AppInfo.Version;
        Closing += OnClosing;

        MouseLeftButtonDown += OnMouseLeftButtonDown;
        SourceInitialized += OnSourceInitialized;
    }

    public void SetPreview(BitmapSource image) => PreviewImage.Source = image;

    public void SetStatus(string text) => StatusText.Text = text;

    public void Place(MonitorInfo monitor, Int32Rect selection)
    {
        Show();

        var dpi = VisualTreeHelper.GetDpi(this);
        var width = Math.Max(160, (ActualWidth > 0 ? ActualWidth : Width) * dpi.DpiScaleX);
        var height = Math.Max(220, (ActualHeight > 0 ? ActualHeight : Height) * dpi.DpiScaleY);
        var work = monitor.WorkArea;

        var margin = 16.0;
        var maxX = Math.Max(work.X + margin, work.X + work.Width - width - margin);
        var maxY = Math.Max(work.Y + margin, work.Y + work.Height - height - margin);

        var candidates = new[]
        {
            new Point(maxX, work.Y + margin),
            new Point(work.X + margin, work.Y + margin),
            new Point(maxX, maxY),
            new Point(work.X + margin, maxY)
        };

        var selectionRect = new Rect(selection.X, selection.Y, selection.Width, selection.Height);
        var chosen = candidates[0];

        foreach (var candidate in candidates)
        {
            var panelRect = new Rect(candidate.X, candidate.Y, width, height);
            if (!panelRect.IntersectsWith(selectionRect))
            {
                chosen = candidate;
                CoversSelection = false;
                break;
            }
        }

        if (CoversSelection == false)
        {
            var panelRect = new Rect(chosen.X, chosen.Y, width, height);
            CoversSelection = panelRect.IntersectsWith(selectionRect);
        }

        var hwnd = new WindowInteropHelper(this).Handle;
        NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_TOPMOST,
            (int)Math.Round(chosen.X), (int)Math.Round(chosen.Y), 0, 0,
            NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
    }

    public void ClosePanel()
    {
        _allowClose = true;
        Close();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var style = NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE);
        NativeMethods.SetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE,
            style | NativeMethods.WS_EX_TOOLWINDOW | 0x08000000); // WS_EX_NOACTIVATE
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_allowClose) return;

        e.Cancel = true;
        _cancel();
    }

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            _cancel();
            return;
        }

        if (e.LeftButton != MouseButtonState.Pressed) return;

        try
        {
            DragMove();
        }
        catch
        {
            // 拖动失败不影响截图。
        }
    }

    private void DoneButton_Click(object sender, RoutedEventArgs e) => _done();

    private void CancelButton_Click(object sender, RoutedEventArgs e) => _cancel();
}
