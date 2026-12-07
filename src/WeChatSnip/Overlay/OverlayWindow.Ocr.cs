using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WeChatSnip.Ocr;

namespace WeChatSnip.Overlay;

/// <summary>
/// 取字：把选区交给系统 OCR 识别成可复制的文本。
/// 结果用一张贴近选区的小卡片展示，避免"识别完直接盖剪贴板"却看不到对不对。
/// </summary>
public partial class OverlayWindow
{
    private bool _ocrRunning;
    private Border? _ocrPanel;

    private async void OcrButton_Click(object sender, RoutedEventArgs e) => await StartOcrAsync();

    private async Task StartOcrAsync()
    {
        CommitTextEditor();

        if (_ocrRunning) return;

        if (!HasUsableSelection())
        {
            ShowToast("先框选要识别的区域");
            return;
        }

        if (!OcrTextRecognizer.IsAvailable)
        {
            ShowToast("系统里没有 OCR 语言包，无法识别文字");
            return;
        }

        CloseOcrPanel();
        _ocrRunning = true;
        OcrButton.IsEnabled = false;
        ShowToast("正在识别文字…");

        try
        {
            // 用原图识别，不合成标注（画上去的箭头和文字会干扰识别）。
            var rect = GetSelectionPixelRect();
            var crop = new CroppedBitmap(_pixelReader,
                new Int32Rect(rect.X, rect.Y, rect.Width, rect.Height));
            crop.Freeze();

            var result = await OcrTextRecognizer.RecognizeAsync(crop);

            if (result.IsEmpty)
            {
                ShowToast("这块区域没认出文字");
                return;
            }

            var copied = TryCopyText(result.Text);
            ShowToast(copied
                ? $"已识别 {result.LineCount} 行，文字已复制"
                : $"已识别 {result.LineCount} 行，但剪贴板被占用");

            ShowOcrPanel(result);
        }
        catch (Exception ex)
        {
            AppLog.Write("OCR 失败: " + ex);
            ShowToast("识别失败：" + ex.Message);
        }
        finally
        {
            _ocrRunning = false;
            OcrButton.IsEnabled = true;
        }
    }

    private static bool TryCopyText(string text)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                Clipboard.SetText(text);
                return true;
            }
            catch
            {
                // 剪贴板被别的进程占着时重试几次。
                System.Threading.Thread.Sleep(30);
            }
        }

        return false;
    }

    private void ShowOcrPanel(OcrTextResult result)
    {
        CloseOcrPanel();

        var title = new TextBlock
        {
            Text = $"识别结果 · {result.Language} · {result.LineCount} 行",
            FontSize = 11.5,
            Foreground = new SolidColorBrush(Color.FromRgb(0x8A, 0x8F, 0x98)),
            VerticalAlignment = VerticalAlignment.Center
        };

        var body = new TextBox
        {
            Text = result.Text,
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            FontSize = 12.5,
            FontFamily = new FontFamily("Microsoft YaHei UI"),
            Foreground = new SolidColorBrush(Color.FromRgb(0x2B, 0x2F, 0x33)),
            MaxHeight = 190,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0),
            // 别抢覆盖层的键盘焦点：Esc / Enter 仍归覆盖层处理。
            Focusable = false,
            IsTabStop = false
        };

        var copyButton = MakePanelButton("复制", true);
        copyButton.Click += (_, _) =>
        {
            ShowToast(TryCopyText(result.Text) ? "文字已复制到剪贴板" : "剪贴板被占用，复制失败");
        };

        var closeButton = MakePanelButton("关闭", false);
        closeButton.Click += (_, _) => CloseOcrPanel();

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 8, 0, 0)
        };
        buttons.Children.Add(copyButton);
        buttons.Children.Add(closeButton);

        var content = new StackPanel();
        content.Children.Add(title);
        content.Children.Add(new Border { Height = 1, Background = new SolidColorBrush(Color.FromRgb(0xEC, 0xEE, 0xF1)), Margin = new Thickness(0, 6, 0, 8) });
        content.Children.Add(body);
        content.Children.Add(buttons);

        var panel = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xE2, 0xE5, 0xE9)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(12, 10, 12, 10),
            Child = content,
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                BlurRadius = 16,
                ShadowDepth = 2,
                Opacity = 0.22,
                Color = Colors.Black
            }
        };

        Root.Children.Add(panel);
        Panel.SetZIndex(panel, 30);

        var width = Math.Clamp(_selection.Width, 260, 460);
        panel.Width = width;
        panel.Measure(new Size(width, double.PositiveInfinity));
        var height = panel.DesiredSize.Height;

        var x = _selection.Left;
        var y = _selection.Bottom + 6;
        if (y + height > _monitor.Bounds.Height)
        {
            y = _selection.Top - height - 6;
        }

        x = Math.Clamp(x, 4, Math.Max(4, _monitor.Bounds.Width - width - 4));
        y = Math.Clamp(y, 4, Math.Max(4, _monitor.Bounds.Height - height - 4));

        Canvas.SetLeft(panel, x);
        Canvas.SetTop(panel, y);
        _ocrPanel = panel;
    }

    private static Button MakePanelButton(string text, bool primary)
    {
        var button = new Button
        {
            Content = text,
            Padding = new Thickness(12, 4, 12, 4),
            Margin = new Thickness(8, 0, 0, 0),
            FontSize = 12,
            FontFamily = new FontFamily("Microsoft YaHei UI"),
            Cursor = System.Windows.Input.Cursors.Hand,
            Focusable = false,
            BorderThickness = new Thickness(1),
            Background = new SolidColorBrush(primary
                ? Color.FromRgb(0x07, 0xC1, 0x60)
                : Color.FromRgb(0xF7, 0xF8, 0xFA)),
            Foreground = new SolidColorBrush(primary ? Colors.White : Color.FromRgb(0x4E, 0x51, 0x56)),
            BorderBrush = new SolidColorBrush(primary
                ? Color.FromRgb(0x07, 0xC1, 0x60)
                : Color.FromRgb(0xDC, 0xDE, 0xE2))
        };

        return button;
    }

    private void CloseOcrPanel()
    {
        if (_ocrPanel == null) return;

        Root.Children.Remove(_ocrPanel);
        _ocrPanel = null;
    }

    private bool IsOcrPanelOpen => _ocrPanel != null;
}
