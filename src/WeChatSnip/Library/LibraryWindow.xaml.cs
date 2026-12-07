using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WeChatSnip.Overlay;
using WeChatSnip.Output;

namespace WeChatSnip.Library;

/// <summary>
/// 截图历史面板：网格缩略图，双击直接贴到屏幕上，也可以复制或另存。
/// </summary>
public partial class LibraryWindow : Window
{
    private static readonly Brush NormalBorder = Freeze(Color.FromRgb(0xE0, 0xE3, 0xE7));
    private static readonly Brush SelectedBorder = Freeze(Color.FromRgb(0x1E, 0x9F, 0xFF));
    private static readonly Brush HintBrush = Freeze(Color.FromRgb(0x8A, 0x8F, 0x98));

    private readonly List<Border> _cards = new();
    private LibraryItem? _selected;

    public bool AllowClose { get; set; }

    public LibraryWindow()
    {
        InitializeComponent();

        CaptureLibrary.Changed += OnLibraryChanged;
        BuildList();
    }

    private static Brush Freeze(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private void OnLibraryChanged()
    {
        if (!IsLoaded) return;
        BuildList();
    }

    private void BuildList()
    {
        ItemPanel.Children.Clear();
        _cards.Clear();
        _selected = null;

        foreach (var item in CaptureLibrary.All)
        {
            ItemPanel.Children.Add(CreateCard(item));
        }

        CountText.Text = CaptureLibrary.Count > 0 ? $"共 {CaptureLibrary.Count} 张" : string.Empty;
        EmptyHint.Visibility = CaptureLibrary.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearButton.IsEnabled = CaptureLibrary.Count > 0;
        UpdateButtons();
    }

    private Border CreateCard(LibraryItem item)
    {
        var image = new Image
        {
            Source = item.Thumbnail,
            Height = 84,
            Stretch = Stretch.Uniform,
            Margin = new Thickness(6, 6, 6, 0)
        };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);

        var caption = new TextBlock
        {
            Text = item.Caption,
            FontSize = 11,
            Foreground = HintBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(2, 4, 2, 6)
        };

        var stack = new StackPanel();
        stack.Children.Add(image);
        stack.Children.Add(caption);

        var card = new Border
        {
            Width = 148,
            Height = 122,
            Margin = new Thickness(5),
            Background = Brushes.White,
            BorderBrush = NormalBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Child = stack,
            Cursor = Cursors.Hand,
            ToolTip = $"{item.CreatedAt:yyyy-MM-dd HH:mm:ss}  {item.Width} × {item.Height}\n双击贴到屏幕"
        };

        card.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2)
            {
                _selected = item;
                PinSelected();
                return;
            }

            Select(item, card);
        };

        card.MouseRightButtonUp += (_, _) =>
        {
            Select(item, card);
            ShowItemMenu(card, item);
        };

        _cards.Add(card);
        return card;
    }

    private void Select(LibraryItem item, Border card)
    {
        _selected = item;

        foreach (var other in _cards)
        {
            var selected = ReferenceEquals(other, card);
            other.BorderBrush = selected ? SelectedBorder : NormalBorder;
            other.BorderThickness = new Thickness(selected ? 2 : 1);
        }

        UpdateButtons();
    }

    private void UpdateButtons()
    {
        var hasSelection = _selected != null;
        PinButton.IsEnabled = hasSelection;
        CopyButton.IsEnabled = hasSelection;
        DeleteButton.IsEnabled = hasSelection;
        ClearButton.IsEnabled = CaptureLibrary.Count > 0;
    }

    private void ShowItemMenu(Border card, LibraryItem item)
    {
        var pinItem = new MenuItem { Header = "贴到屏幕" };
        pinItem.Click += (_, _) => PinSelected();

        var copyItem = new MenuItem { Header = "复制到剪贴板" };
        copyItem.Click += (_, _) => Copy(item);

        var saveItem = new MenuItem { Header = "另存为…" };
        saveItem.Click += (_, _) => SaveAs(item);

        var deleteItem = new MenuItem { Header = "从历史中删除" };
        deleteItem.Click += (_, _) => Delete(item);

        var menu = new ContextMenu();
        menu.Items.Add(pinItem);
        menu.Items.Add(copyItem);
        menu.Items.Add(saveItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(deleteItem);
        menu.PlacementTarget = card;
        menu.IsOpen = true;
    }

    private void PinSelected()
    {
        if (_selected == null) return;

        var image = CaptureLibrary.LoadImage(_selected);
        if (image == null)
        {
            MessageBox.Show("这张图已经不在了（可能被清理掉了）。", "截图历史",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        // 太大的图先缩到屏幕能放下的尺寸，免得贴图一出屏就找不回来。
        var maxWidth = Math.Max(320.0, SystemParameters.PrimaryScreenWidth * 0.8);
        var scale = Math.Min(1.0, maxWidth / Math.Max(1, image.PixelWidth));

        var width = Math.Max(40, (int)Math.Round(image.PixelWidth * scale));
        var height = Math.Max(30, (int)Math.Round(image.PixelHeight * scale));

        var x = Math.Max(0, ((int)SystemParameters.PrimaryScreenWidth - width) / 2);
        var y = Math.Max(0, ((int)SystemParameters.PrimaryScreenHeight - height) / 2);

        var pin = new PinWindow(image);
        pin.ShowAt(new Int32Rect(x, y, width, height));
        pin.Activate();
    }

    private void Copy(LibraryItem item)
    {
        var image = CaptureLibrary.LoadImage(item);
        if (image == null) return;

        try
        {
            ClipboardHelper.Copy(image);
        }
        catch (Exception ex)
        {
            MessageBox.Show("复制失败：" + ex.Message, "截图历史",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void SaveAs(LibraryItem item)
    {
        var image = CaptureLibrary.LoadImage(item);
        if (image == null) return;

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "保存历史截图",
            Filter = "PNG 图片 (*.png)|*.png|JPEG 图片 (*.jpg)|*.jpg",
            FileName = ImageSaver.DefaultFileName(),
            DefaultExt = ".png",
            AddExtension = true
        };

        if (dialog.ShowDialog(this) != true) return;

        try
        {
            ImageSaver.Save(image, dialog.FileName);
        }
        catch (Exception ex)
        {
            MessageBox.Show("保存失败：" + ex.Message, "截图历史",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Delete(LibraryItem item)
    {
        if (MessageBox.Show("从历史里删掉这张？（磁盘上的缓存文件也会删除）", "截图历史",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }

        CaptureLibrary.Remove(item);
    }

    private void PinButton_Click(object sender, RoutedEventArgs e) => PinSelected();

    private void CopyButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selected != null) Copy(_selected);
    }

    private void DeleteButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selected != null) Delete(_selected);
    }

    private void ClearButton_Click(object sender, RoutedEventArgs e)
    {
        if (CaptureLibrary.Count == 0) return;

        if (MessageBox.Show($"清空全部 {CaptureLibrary.Count} 张历史截图？\n（磁盘上的缓存文件也会删除）",
                "截图历史", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }

        CaptureLibrary.Clear();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Hide();

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        CaptureLibrary.Changed -= OnLibraryChanged;

        if (AllowClose) return;

        e.Cancel = true;
        Hide();
    }
}
