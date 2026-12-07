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

using Microsoft.Win32;

namespace WeChatSnip.Overlay;

/// <summary>
/// 截图结果输出：合成标注、裁切物理像素、复制 / 保存 / 贴图。
/// </summary>
public partial class OverlayWindow
{
    private void UndoButton_Click(object sender, RoutedEventArgs e)
    {
        CommitTextEditor();
        Undo();
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e) => SaveSelection();

    private void PinButton_Click(object sender, RoutedEventArgs e)
    {
        CommitTextEditor();
        if (!HasUsableSelection()) return;

        try
        {
            var image = ComposeSelection();
            var rect = GetSelectionPixelRect();
            var screenRect = new Int32Rect(
                _monitor.Bounds.X + rect.X,
                _monitor.Bounds.Y + rect.Y,
                rect.Width,
                rect.Height);

            Finish(new CaptureResult
            {
                Image = image,
                PinImage = image,
                PinRect = screenRect
            });
        }
        catch (Exception ex)
        {
            ShowToast("贴图失败：" + ex.Message);
        }
    }

    private void ShareButton_Click(object sender, RoutedEventArgs e)
    {
        CommitTextEditor();
        if (!HasUsableSelection()) return;

        try
        {
            var image = ComposeSelection();
            ClipboardHelper.Copy(image);
            ShowToast("已复制到剪贴板");
        }
        catch (Exception ex)
        {
            ShowToast("复制失败：" + ex.Message);
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e) => Finish(null);

    private void ConfirmButton_Click(object sender, RoutedEventArgs e) => CopySelection();

    private void CopySelection()
    {
        if (!HasUsableSelection()) return;

        try
        {
            var image = ComposeSelection();
            Finish(new CaptureResult { Image = image, CopyToClipboard = true });
        }
        catch (Exception ex)
        {
            ShowToast("生成截图失败：" + ex.Message);
        }
    }

    private void SaveSelection()
    {
        if (!HasUsableSelection()) return;

        // 默认格式跟着设置走，另一种格式仍然可选。
        var preferJpg = string.Equals(_manager.Settings.SaveFormat, "jpg", StringComparison.OrdinalIgnoreCase);
        var extension = preferJpg ? ".jpg" : ".png";

        var dialog = new SaveFileDialog
        {
            Title = "保存截图",
            Filter = preferJpg
                ? "JPEG 图片 (*.jpg)|*.jpg|PNG 图片 (*.png)|*.png"
                : "PNG 图片 (*.png)|*.png|JPEG 图片 (*.jpg)|*.jpg",
            FileName = ImageSaver.DefaultFileName(extension),
            InitialDirectory = _manager.Settings.SaveFolder,
            DefaultExt = extension,
            AddExtension = true
        };

        if (dialog.ShowDialog(this) != true) return;

        var folder = System.IO.Path.GetDirectoryName(dialog.FileName);
        if (!string.IsNullOrEmpty(folder))
        {
            _manager.Settings.SaveFolder = folder;
            SettingsStore.Save(_manager.Settings);
        }

        try
        {
            var image = ComposeSelection();
            Finish(new CaptureResult { Image = image, CopyToClipboard = false, SavePath = dialog.FileName });
        }
        catch (Exception ex)
        {
            ShowToast("保存失败：" + ex.Message);
        }
    }

    private bool HasUsableSelection() =>
        _hasSelection && !_selection.IsEmpty && _selection.Width >= 1 && _selection.Height >= 1;

    private BitmapSource ComposeSelection()
    {
        CommitTextEditor();

        var rect = GetSelectionPixelRect();
        var crop = new CroppedBitmap(_pixelReader,
            new Int32Rect(rect.X, rect.Y, rect.Width, rect.Height));
        crop.Freeze();

        if (_annotations.Count == 0) return crop;

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawImage(crop, new Rect(0, 0, rect.Width, rect.Height));
            dc.PushClip(new RectangleGeometry(new Rect(0, 0, rect.Width, rect.Height)));
            dc.PushTransform(new TranslateTransform(-rect.X, -rect.Y));

            foreach (var annotation in _annotations)
            {
                annotation.Draw(dc, _mosaicSource);
            }

            dc.Pop();
            dc.Pop();
        }

        var bitmap = new RenderTargetBitmap(rect.Width, rect.Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    private Int32Rect GetSelectionPixelRect()
    {
        var monitor = _monitor.Bounds;

        var left = (int)Math.Round(_selection.Left);
        var top = (int)Math.Round(_selection.Top);
        var right = (int)Math.Round(_selection.Right);
        var bottom = (int)Math.Round(_selection.Bottom);

        left = Math.Clamp(left, 0, monitor.Width - 1);
        top = Math.Clamp(top, 0, monitor.Height - 1);
        right = Math.Clamp(right, left + 1, monitor.Width);
        bottom = Math.Clamp(bottom, top + 1, monitor.Height);

        return new Int32Rect(left, top, right - left, bottom - top);
    }
}
