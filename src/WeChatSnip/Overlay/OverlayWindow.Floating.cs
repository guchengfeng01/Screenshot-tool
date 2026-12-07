using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using WeChatSnip.Capture;
using WeChatSnip.Interop;
using WeChatSnip.Output;
using WeChatSnip.Settings;

using System.Windows.Threading;

namespace WeChatSnip.Overlay;

/// <summary>
/// 浮层与长截图宿主：工具栏 / 样式条定位、表情面板、Toast、放大镜绘制、长截图启动。
/// </summary>
public partial class OverlayWindow
{
    private void BuildMagnifierGrid()
    {
        var gridBrush = new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
        gridBrush.Freeze();

        const double size = 112.0;
        const int cells = 14;
        var cell = size / cells;

        for (var i = 0; i <= cells; i++)
        {
            var p = i * cell;
            MagnifierGrid.Children.Add(new Line
            {
                X1 = p, Y1 = 0, X2 = p, Y2 = size,
                Stroke = gridBrush, StrokeThickness = 0.5
            });
            MagnifierGrid.Children.Add(new Line
            {
                X1 = 0, Y1 = p, X2 = size, Y2 = p,
                Stroke = gridBrush, StrokeThickness = 0.5
            });
        }

        var crossBrush = new SolidColorBrush(Color.FromArgb(0xCC, 0xFF, 0x5A, 0x5A));
        crossBrush.Freeze();

        MagnifierCross.Children.Add(new Line
        {
            X1 = size / 2, Y1 = 0, X2 = size / 2, Y2 = size,
            Stroke = crossBrush, StrokeThickness = 1
        });
        MagnifierCross.Children.Add(new Line
        {
            X1 = 0, Y1 = size / 2, X2 = size, Y2 = size / 2,
            Stroke = crossBrush, StrokeThickness = 1
        });
    }

    private void UpdateMagnifier(Point local)
    {
        if (!_manager.Settings.ShowMagnifier)
        {
            MagnifierLayer.Visibility = Visibility.Collapsed;
            return;
        }

        if (_toolbarVisible && (_hasSelection || IsInsideToolbar(local)))
        {
            MagnifierLayer.Visibility = Visibility.Collapsed;
            return;
        }

        var width = _monitor.Bounds.Width;
        var height = _monitor.Bounds.Height;
        if (width < 1 || height < 1) return;

        var px = Math.Clamp((int)Math.Floor(local.X), 0, width - 1);
        var py = Math.Clamp((int)Math.Floor(local.Y), 0, height - 1);

        var pixel = new byte[4];
        _pixelReader.CopyPixels(new Int32Rect(px, py, 1, 1), pixel, 4, 0);
        var b = pixel[0];
        var g = pixel[1];
        var r = pixel[2];

        MagnifierHexText.Text = $"#{r:X2}{g:X2}{b:X2}";
        MagnifierColorText.Text = $"RGB({r}, {g}, {b})";
        MagnifierPosText.Text = $"X {_monitor.Bounds.X + px}  Y {_monitor.Bounds.Y + py}";

        var boxX = Math.Clamp(px - 7, 0, Math.Max(0, width - 14));
        var boxY = Math.Clamp(py - 7, 0, Math.Max(0, height - 14));
        MagnifierBrush.Viewbox = new Rect(boxX, boxY, 14, 14);

        const double box = 120.0;
        const double gap = 4.0;
        const double infoHeight = 52.0;

        var x = local.X + 24;
        var y = local.Y + 24;

        if (x + box > width) x = local.X - box - 24;
        if (y + box + gap + infoHeight > height) y = local.Y - box - gap - infoHeight - 24;

        x = Math.Clamp(x, 4, Math.Max(4, width - box - 4));
        y = Math.Clamp(y, 4, Math.Max(4, height - box - gap - infoHeight - 4));

        Canvas.SetLeft(Magnifier, x);
        Canvas.SetTop(Magnifier, y);
        Canvas.SetLeft(MagnifierInfo, x);
        Canvas.SetTop(MagnifierInfo, y + box + gap);

        MagnifierLayer.Visibility = Visibility.Visible;
    }

    private void ToggleEmojiPalette()
    {
        if (_emojiPalette != null)
        {
            CloseEmojiPalette();
            return;
        }

        if (!_hasSelection) return;

        var emojis = new[]
        {
            "😀", "😂", "😍", "😎",
            "👍", "👏", "❤️", "🔥",
            "⭐", "🎉", "✅", "❓",
            "❗", "💯", "🤔", "😭"
        };

        var panel = new WrapPanel
        {
            Width = 4 * 44,
            Orientation = Orientation.Horizontal
        };

        foreach (var emoji in emojis)
        {
            var content = new TextBlock
            {
                Text = emoji,
                FontFamily = new FontFamily("Segoe UI Emoji"),
                FontSize = 22,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

            var button = new Button
            {
                Width = 40,
                Height = 40,
                Margin = new Thickness(2),
                Padding = new Thickness(0),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Focusable = false,
                Cursor = Cursors.Hand,
                Content = content
            };
            button.Click += (_, _) => AddEmoji(emoji);
            panel.Children.Add(button);
        }

        var border = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0xF9, 0xFA, 0xFB)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xE4, 0xE7, 0xEA)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(4),
            Child = panel,
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                BlurRadius = 14,
                ShadowDepth = 2,
                Opacity = 0.22,
                Color = Colors.Black
            }
        };

        Root.Children.Add(border);
        border.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));

        var size = border.DesiredSize;
        var x = Canvas.GetLeft(Toolbar) + (Toolbar.DesiredSize.Width - size.Width) / 2;
        var y = Canvas.GetTop(Toolbar) - size.Height - 6;

        if (y < 0)
        {
            y = Canvas.GetTop(Toolbar) + Toolbar.DesiredSize.Height + 6;
        }

        x = Math.Clamp(x, 4, Math.Max(4, _monitor.Bounds.Width - size.Width - 4));

        Canvas.SetLeft(border, x);
        Canvas.SetTop(border, y);
        _emojiPalette = border;
    }

    private void AddEmoji(string emoji)
    {
        if (!_hasSelection) return;

        var center = new Point(
            _selection.X + _selection.Width / 2,
            _selection.Y + _selection.Height / 2);

        var size = FontSizes[_fontLevel] * 1.8;

        var annotation = new EmojiAnnotation
        {
            Emoji = emoji,
            Position = new Point(center.X - size / 2, center.Y - size / 2),
            FontSize = size
        };
        ApplyCurrentStyle(annotation);
        annotation.FontSize = size;

        _annotations.Add(annotation);
        _annotationLayer.InvalidateVisual();
        CloseEmojiPalette();

        // 表情工具也保持选中，可以连着贴好几个。
        _selectedAnnotation = null;
        RefreshStyleBar();
    }

    private void CloseEmojiPalette()
    {
        if (_emojiPalette == null) return;

        Root.Children.Remove(_emojiPalette);
        _emojiPalette = null;
    }

    private void StartScrollCapture()
    {
        CommitTextEditor();
        if (!HasUsableSelection()) return;
        if (_scrollSession != null) return;   // 已经在长截图了，别叠第二个定时器

        CloseEmojiPalette();

        var rect = GetSelectionPixelRect();
        var screenRect = new Int32Rect(
            _monitor.Bounds.X + rect.X,
            _monitor.Bounds.Y + rect.Y,
            rect.Width,
            rect.Height);

        _manager.HideAll();

        var session = new ScrollCaptureSession(screenRect, GetMonitorForSelection(), image =>
        {
            _scrollSession = null;

            if (image != null)
            {
                Finish(new CaptureResult { Image = image, CopyToClipboard = true });
            }
            else
            {
                Finish(null);
            }
        });

        _scrollSession = session;
        session.Start();
    }

    private void ShowToast(string text)
    {
        _toastTimer?.Stop();

        if (_toast != null)
        {
            Root.Children.Remove(_toast);
            _toast = null;
        }

        var block = new TextBlock
        {
            Text = text,
            Foreground = Brushes.White,
            FontSize = 12,
            FontFamily = new FontFamily("Microsoft YaHei UI")
        };

        var border = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x2A, 0x2A, 0x2A)),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(14, 8, 14, 8),
            Child = block,
            IsHitTestVisible = false
        };

        Root.Children.Add(border);
        border.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));

        Canvas.SetLeft(border,
            Math.Clamp((_monitor.Bounds.Width - border.DesiredSize.Width) / 2, 8,
                Math.Max(8, _monitor.Bounds.Width - border.DesiredSize.Width - 8)));
        Canvas.SetTop(border, _monitor.Bounds.Height - border.DesiredSize.Height - 80);

        Panel.SetZIndex(border, 40);
        _toast = border;
        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.6) };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer?.Stop();
            if (_toast != null)
            {
                Root.Children.Remove(_toast);
                _toast = null;
            }
        };
        _toastTimer.Start();
    }

    private void ShowToolbar()
    {
        _toolbarVisible = true;
        Toolbar.Visibility = Visibility.Visible;
        UpdateToolbarPosition();
    }

    private void HideToolbar()
    {
        _toolbarVisible = false;
        Toolbar.Visibility = Visibility.Collapsed;
    }

    private void UpdateToolbarPosition()
    {
        Toolbar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = Toolbar.DesiredSize;

        double x;
        double y;

        if (_hasSelection && !_selection.IsEmpty)
        {
            // 和微信一样：工具条右边沿对齐选区右边沿，贴在选区正下方。
            x = _selection.Right - size.Width;
            y = _selection.Bottom + ToolbarGap;

            if (y + size.Height > _monitor.Bounds.Height)
            {
                y = _selection.Top - size.Height - ToolbarGap;
            }

            if (y < 0)
            {
                y = Math.Max(0, _selection.Bottom - size.Height - ToolbarGap);
            }
        }
        else
        {
            // 没有选区时工具栏常驻：首次贴近光标，之后保持原位（免得点按钮时工具栏乱跳）。
            var currentX = Canvas.GetLeft(Toolbar);
            var currentY = Canvas.GetTop(Toolbar);

            if (!double.IsNaN(currentX) && !double.IsNaN(currentY) &&
                currentX >= 0 && currentY >= 0 &&
                currentX <= _monitor.Bounds.Width - size.Width &&
                currentY <= _monitor.Bounds.Height - size.Height)
            {
                x = currentX;
                y = currentY;
            }
            else
            {
                var cursor = GetCursorLocal();
                x = cursor.X + 18;
                y = cursor.Y + 18;

                if (x + size.Width > _monitor.Bounds.Width) x = cursor.X - size.Width - 18;
                if (y + size.Height > _monitor.Bounds.Height) y = cursor.Y - size.Height - 18;
            }
        }

        x = Math.Clamp(x, 0, Math.Max(0, _monitor.Bounds.Width - size.Width));
        y = Math.Clamp(y, 0, Math.Max(0, _monitor.Bounds.Height - size.Height));

        Canvas.SetLeft(Toolbar, x);
        Canvas.SetTop(Toolbar, y);

        UpdateStyleBarPosition();
    }

    private Point GetCursorLocal()
    {
        if (NativeMethods.GetCursorPos(out var cursor))
        {
            return new Point(
                cursor.X - _monitor.Bounds.X,
                cursor.Y - _monitor.Bounds.Y);
        }

        return new Point(_monitor.Bounds.Width / 2.0, _monitor.Bounds.Height / 2.0);
    }

    private bool IsInsideToolbar(Point point)
    {
        if (!_toolbarVisible) return false;

        return IsInsideVisual(Toolbar, point) ||
               (StyleBar.Visibility == Visibility.Visible && IsInsideVisual(StyleBar, point));
    }

    private static bool IsInsideVisual(FrameworkElement element, Point point)
    {
        if (element.Visibility != Visibility.Visible) return false;

        element.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = element.DesiredSize;
        var x = Canvas.GetLeft(element);
        var y = Canvas.GetTop(element);

        if (double.IsNaN(x) || double.IsNaN(y)) return false;

        return point.X >= x && point.X <= x + size.Width &&
               point.Y >= y && point.Y <= y + size.Height;
    }

    private static bool MatchesShortcut(KeyEventArgs e, HotkeyDefinition? shortcut)
    {
        if (shortcut == null) return false;

        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        return key == shortcut.Key && Keyboard.Modifiers == shortcut.Modifiers;
    }

    private static HotkeyDefinition ParseOverlayShortcut(string? value,
        ModifierKeys fallbackModifiers, Key fallbackKey) =>
        HotkeyDefinition.TryParseAny(value, out var parsed) && parsed != null
            ? parsed
            : new HotkeyDefinition(fallbackModifiers, fallbackKey);
}
