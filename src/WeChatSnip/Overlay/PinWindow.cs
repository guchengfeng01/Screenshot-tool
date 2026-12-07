using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using WeChatSnip.Interop;
using WeChatSnip.Output;

namespace WeChatSnip.Overlay;

/// <summary>
/// 微信式的“贴图”：把截图变成无边框、置顶、可拖动的小窗口。
/// </summary>
public sealed class PinWindow : Window
{
    private readonly BitmapSource _image;
    private Int32Rect _pinRect;

    public PinWindow(BitmapSource image)
    {
        _image = image;
        PinManager.Register(this);

        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        ShowActivated = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = -20000;
        Top = -20000;
        Width = 100;
        Height = 100;

        var imageControl = new Image
        {
            Source = image,
            Stretch = Stretch.Fill
        };

        RenderOptions.SetBitmapScalingMode(imageControl, BitmapScalingMode.NearestNeighbor);

        Content = new Border
        {
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 0x00, 0x00, 0x00)),
            BorderThickness = new Thickness(1),
            Child = imageControl
        };

        ContextMenu = BuildContextMenu();

        MouseLeftButtonDown += OnMouseLeftButtonDown;
        MouseWheel += OnMouseWheel;
        KeyDown += OnKeyDown;
        SourceInitialized += OnSourceInitialized;
        Closed += (_, _) =>
        {
            PinManager.Unregister(this);
            AppLog.Write("贴图窗口已关闭");
        };

        AppLog.Write("贴图窗口已创建 " + image.PixelWidth + "x" + image.PixelHeight);
    }

    /// <summary>贴图原图，供列表预览或"复制"用。</summary>
    public BitmapSource Image => _image;

    /// <summary>列表里显示的名字：尺寸 + 缩略信息。</summary>
    public string DisplayTitle => $"{_image.PixelWidth} × {_image.PixelHeight}";

    /// <summary>重新显示（保持原来的位置和大小）。</summary>
    public void ShowPinned()
    {
        if (IsVisible) return;

        if (_pinRect.Width > 0 && _pinRect.Height > 0)
        {
            ShowAt(_pinRect);
        }
        else
        {
            Show();
        }
    }

    public void HidePinned()
    {
        if (IsVisible) Hide();
    }

    public void TogglePinned()
    {
        if (IsVisible) HidePinned();
        else ShowPinned();
    }

    public void ShowAt(Int32Rect screenRect)
    {
        _pinRect = screenRect;
        Show();

        var hwnd = new WindowInteropHelper(this).Handle;
        NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_TOPMOST,
            screenRect.X, screenRect.Y, screenRect.Width, screenRect.Height,
            NativeMethods.SWP_SHOWWINDOW);

        NativeMethods.GetWindowRect(hwnd, out var actual);
        AppLog.Write($"贴图窗口显示 hwnd={hwnd} 目标={screenRect.X},{screenRect.Y},{screenRect.Width}x{screenRect.Height} 实际={actual.Left},{actual.Top},{actual.Width}x{actual.Height}");
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var style = NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE);
        NativeMethods.SetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE,
            style | NativeMethods.WS_EX_TOOLWINDOW);
    }

    private ContextMenu BuildContextMenu()
    {
        var copyItem = new MenuItem { Header = "复制" };
        copyItem.Click += (_, _) =>
        {
            try
            {
                ClipboardHelper.Copy(_image);
            }
            catch
            {
                // 剪贴板被占用时忽略。
            }
        };

        var saveItem = new MenuItem { Header = "另存为…" };
        saveItem.Click += (_, _) => SaveAs();

        var closeItem = new MenuItem { Header = "关闭" };
        closeItem.Click += (_, _) => Close();

        var toggleAllItem = new MenuItem
        {
            Header = PinManager.AnyVisible ? "隐藏全部贴图 (Ctrl+Alt+H)" : "显示全部贴图 (Ctrl+Alt+H)"
        };
        toggleAllItem.Click += (_, _) => PinManager.ToggleVisibility();

        var closeAllItem = new MenuItem { Header = "关闭全部贴图" };
        closeAllItem.Click += (_, _) => PinManager.CloseAll();

        var menu = new ContextMenu();
        menu.Items.Add(copyItem);
        menu.Items.Add(saveItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(toggleAllItem);
        menu.Items.Add(closeAllItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(closeItem);
        return menu;
    }

    private void SaveAs()
    {
        var dialog = new SaveFileDialog
        {
            Title = "保存贴图",
            Filter = "PNG 图片 (*.png)|*.png|JPEG 图片 (*.jpg)|*.jpg",
            FileName = ImageSaver.DefaultFileName(),
            DefaultExt = ".png",
            AddExtension = true
        };

        if (dialog.ShowDialog(this) != true) return;

        try
        {
            ImageSaver.Save(_image, dialog.FileName);
        }
        catch (Exception ex)
        {
            MessageBox.Show("保存失败：" + ex.Message, "截图助手",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            Close();
            return;
        }

        if (e.LeftButton != MouseButtonState.Pressed) return;

        try
        {
            DragMove();
        }
        catch
        {
            // 拖动阶段的异常忽略。
        }
    }

    private void OnMouseWheel(object sender, MouseWheelEventArgs e)
    {
        var delta = e.Delta > 0 ? 0.05 : -0.05;
        Opacity = Math.Clamp(Opacity + delta, 0.25, 1.0);
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
        }
    }
}
