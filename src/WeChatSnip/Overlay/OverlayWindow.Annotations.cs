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

namespace WeChatSnip.Overlay;

/// <summary>
/// 标注的创建、命中测试、移动缩放、删除撤销，以及样式条（颜色 / 粗细 / 空心）状态。
/// </summary>
public partial class OverlayWindow
{
    private void BeginDraw(Point point)
    {
        _drawStart = point;
        _drawing = true;

        switch (_tool)
        {
            case ActiveTool.Rectangle:
                _draft = new RectangleAnnotation { Rect = new Rect(point, point) };
                break;
            case ActiveTool.Ellipse:
                _draft = new EllipseAnnotation { Rect = new Rect(point, point) };
                break;
            case ActiveTool.Arrow:
                _draft = new ArrowAnnotation { Start = point, End = point };
                break;
            case ActiveTool.Pen:
                var pen = new PenAnnotation();
                pen.Points.Add(point);
                _draft = pen;
                break;
            case ActiveTool.Mosaic:
                var mosaic = new MosaicAnnotation();
                mosaic.Points.Add(point);
                _draft = mosaic;
                break;
            default:
                _drawing = false;
                return;
        }

        ApplyCurrentStyle(_draft);
        _annotations.Add(_draft);
        _annotationLayer.InvalidateVisual();
        Mouse.Capture(this);
    }

    private void UpdateDraft(Point point)
    {
        switch (_draft)
        {
            case RectangleAnnotation rectangle:
                rectangle.Rect = NormalizeRect(_drawStart, point);
                break;
            case EllipseAnnotation ellipse:
                ellipse.Rect = NormalizeRect(_drawStart, point);
                break;
            case ArrowAnnotation arrow:
                arrow.End = point;
                break;
            case PenAnnotation pen:
                if (pen.Points.Count == 0 ||
                    Distance(pen.Points[^1], point) > 1.2)
                {
                    pen.Points.Add(point);
                }
                break;
            case MosaicAnnotation mosaic:
                if (mosaic.Points.Count == 0 ||
                    Distance(mosaic.Points[^1], point) > 3)
                {
                    mosaic.Points.Add(point);
                }
                break;
        }

        _annotationLayer.InvalidateVisual();
    }

    private void EndDraw()
    {
        if (!_drawing) return;

        _drawing = false;
        Mouse.Capture(null);

        var remove = _draft switch
        {
            RectangleAnnotation rectangle => rectangle.Rect.Width < 3 || rectangle.Rect.Height < 3,
            EllipseAnnotation ellipse => ellipse.Rect.Width < 3 || ellipse.Rect.Height < 3,
            PenAnnotation pen => pen.Points.Count < 2,
            MosaicAnnotation mosaic => mosaic.Points.Count == 0,
            _ => false
        };

        var finished = _draft;

        if (remove && _draft != null)
        {
            _annotations.Remove(_draft);
            finished = null;
        }

        _draft = null;
        _annotationLayer.InvalidateVisual();

        if (finished != null)
        {
            // 画完保持当前工具：按钮继续高亮，下一个图形可以直接画，不用每次回来点一次。
            // 想调整刚画的那个，按 Esc（或再点一次同一个工具按钮）退出工具，再点选图形即可。
            _selectedAnnotation = null;
            RefreshStyleBar();
        }
    }

    private void BeginTextEditor(Point point)
    {
        CommitTextEditor();

        var width = Math.Max(60, _selection.Right - point.X - 6);

        var editor = new TextBox
        {
            Text = string.Empty,
            Foreground = new SolidColorBrush(_annotationColor),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            FontSize = FontSizes[_fontLevel],
            FontFamily = new FontFamily("Microsoft YaHei UI"),
            CaretBrush = new SolidColorBrush(_annotationColor),
            MinWidth = 60,
            MaxWidth = width,
            AcceptsReturn = false,
            TextWrapping = TextWrapping.NoWrap
        };

        editor.PreviewKeyDown += TextEditor_PreviewKeyDown;
        editor.LostFocus += TextEditor_LostFocus;

        InputMethod.SetIsInputMethodEnabled(this, true);
        InputMethod.SetIsInputMethodEnabled(editor, true);
        InputMethod.SetPreferredImeState(editor, InputMethodState.On);

        Canvas.SetLeft(editor, point.X);
        Canvas.SetTop(editor, point.Y - 2);
        Root.Children.Add(editor);

        _textEditor = editor;
        _textPosition = point;
        editor.Focus();
        Keyboard.Focus(editor);
    }

    private void TextEditor_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            CancelTextEditor();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            CommitTextEditor();
            e.Handled = true;
        }
    }

    private void TextEditor_LostFocus(object sender, RoutedEventArgs e)
    {
        CommitTextEditor();
    }

    private void CommitTextEditor()
    {
        var editor = _textEditor;
        if (editor == null) return;

        _textEditor = null;

        var text = editor.Text.Trim();
        Root.Children.Remove(editor);
        InputMethod.SetIsInputMethodEnabled(this, false);

        if (_finishing || text.Length == 0)
        {
            Focus();
            Keyboard.Focus(this);
            return;
        }

        var annotation = new TextAnnotation
        {
            Text = text,
            Position = _textPosition,
            FontSize = FontSizes[_fontLevel]
        };
        ApplyCurrentStyle(annotation);

        _annotations.Add(annotation);
        _annotationLayer.InvalidateVisual();

        // 文字工具同样保持选中，方便在同一张图上连着写几处注释。
        _selectedAnnotation = null;
        RefreshStyleBar();

        Focus();
        Keyboard.Focus(this);
    }

    private void CancelTextEditor()
    {
        var editor = _textEditor;
        if (editor == null) return;

        _textEditor = null;
        Root.Children.Remove(editor);
        InputMethod.SetIsInputMethodEnabled(this, false);

        if (!_finishing)
        {
            Focus();
            Keyboard.Focus(this);
        }
    }

    private void ClearAnnotations()
    {
        CloseEmojiPalette();
        CancelTextEditor();
        _annotations.Clear();
        _draft = null;
        _drawing = false;
        _selectedAnnotation = null;
        _draggingAnnotation = false;
        _annotationLayer.InvalidateVisual();
        SetTool(ActiveTool.None);
    }

    private void Undo()
    {
        if (_textEditor != null)
        {
            CancelTextEditor();
            return;
        }

        if (_drawing || _annotations.Count == 0) return;

        var removed = _annotations[^1];
        _annotations.RemoveAt(_annotations.Count - 1);

        if (ReferenceEquals(removed, _selectedAnnotation))
        {
            _selectedAnnotation = null;
            RefreshStyleBar();
        }

        _annotationLayer.InvalidateVisual();
    }

    // ---------- 标注样式条 ----------

    private static ActiveTool ToolOf(Annotation annotation) => annotation switch
    {
        RectangleAnnotation => ActiveTool.Rectangle,
        EllipseAnnotation => ActiveTool.Ellipse,
        ArrowAnnotation => ActiveTool.Arrow,
        PenAnnotation => ActiveTool.Pen,
        MosaicAnnotation => ActiveTool.Mosaic,
        TextAnnotation => ActiveTool.Text,
        EmojiAnnotation => ActiveTool.Emoji,
        _ => ActiveTool.None
    };

    private static int NearestIndex(IReadOnlyList<double> values, double value)
    {
        var best = 0;
        var bestDelta = double.MaxValue;

        for (var i = 0; i < values.Count; i++)
        {
            var delta = Math.Abs(values[i] - value);
            if (delta < bestDelta)
            {
                bestDelta = delta;
                best = i;
            }
        }

        return best;
    }

    /// <summary>当前工具（或选中标注）对应的「粗细 / 字号 / 马赛克块」档位。</summary>
    private int CurrentWidthLevel(ActiveTool tool) => tool switch
    {
        ActiveTool.Mosaic => _mosaicLevel,
        ActiveTool.Text or ActiveTool.Emoji => _fontLevel,
        _ => _strokeLevel
    };

    /// <summary>按当前工具 / 选中标注刷新样式条（可见性、档位高亮、颜色、位置）。</summary>
    private void RefreshStyleBar()
    {
        var tool = _selectedAnnotation != null ? ToolOf(_selectedAnnotation) : _tool;

        if (_selectedAnnotation == null && _tool == ActiveTool.None)
        {
            StyleBar.Visibility = Visibility.Collapsed;
            UpdateAnnotationSelectionVisuals();
            return;
        }

        var isShape = tool is ActiveTool.Rectangle or ActiveTool.Ellipse;
        var isMosaic = tool == ActiveTool.Mosaic;
        var isText = tool is ActiveTool.Text or ActiveTool.Emoji;

        StyleBar.Visibility = Visibility.Visible;

        var labels = isText
            ? new[] { "字号 小", "字号 中", "字号 大" }
            : isMosaic
                ? new[] { "马赛克 小块", "马赛克 中块", "马赛克 大块" }
                : new[] { "线宽 细", "线宽 中", "线宽 粗" };

        WidthButton0.ToolTip = labels[0];
        WidthButton1.ToolTip = labels[1];
        WidthButton2.ToolTip = labels[2];

        FillButton.Visibility = isShape ? Visibility.Visible : Visibility.Collapsed;
        FillSeparator.Visibility = isShape ? Visibility.Visible : Visibility.Collapsed;

        ColorPanel.Visibility = isMosaic ? Visibility.Collapsed : Visibility.Visible;
        ColorSeparator.Visibility = isMosaic ? Visibility.Collapsed : Visibility.Visible;

        var width = CurrentWidthLevel(tool);
        SetModeButtonState(WidthButton0, width == 0);
        SetModeButtonState(WidthButton1, width == 1);
        SetModeButtonState(WidthButton2, width == 2);
        SetModeButtonState(FillButton, _filledShape);

        FillIcon.Fill = _filledShape
            ? new SolidColorBrush(Color.FromRgb(0x4E, 0x51, 0x56))
            : Brushes.Transparent;

        var normalStroke = new SolidColorBrush(Color.FromRgb(0xD0, 0xD3, 0xD7));
        var activeStroke = new SolidColorBrush(Color.FromRgb(0x1B, 0x1B, 0x1B));

        for (var i = 0; i < _colorButtons.Length; i++)
        {
            var active = i < PaletteColors.Length && PaletteColors[i] == _annotationColor;
            _colorSwatches[i].Stroke = active ? activeStroke : normalStroke;
            _colorSwatches[i].StrokeThickness = active ? 2.2 : 1.0;
            SetModeButtonState(_colorButtons[i], active);
        }

        UpdateStyleBarPosition();
        UpdateAnnotationSelectionVisuals();
    }

    private void UpdateStyleBarPosition()
    {
        if (StyleBar.Visibility != Visibility.Visible) return;

        StyleBar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = StyleBar.DesiredSize;

        var x = Canvas.GetLeft(Toolbar);
        var y = Canvas.GetTop(Toolbar);

        if (double.IsNaN(x)) x = 0;
        if (double.IsNaN(y)) y = 0;

        var toolbarHeight = Toolbar.DesiredSize.Height;
        y += toolbarHeight + StyleBarGap;

        if (y + size.Height > _monitor.Bounds.Height)
        {
            var above = Canvas.GetTop(Toolbar) - size.Height - StyleBarGap;
            y = above >= 0 ? above : Math.Max(0, _monitor.Bounds.Height - size.Height);
        }

        x = Math.Clamp(x, 0, Math.Max(0, _monitor.Bounds.Width - size.Width));

        Canvas.SetLeft(StyleBar, x);
        Canvas.SetTop(StyleBar, y);
    }

    private void StyleButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string tag) return;

        if (tag.StartsWith("color-", StringComparison.Ordinal))
        {
            _annotationColor = ParseHexColor(tag[6..], _annotationColor);
        }
        else if (tag == "fill")
        {
            _filledShape = !_filledShape;
        }
        else if (tag.StartsWith("width-", StringComparison.Ordinal) &&
                 int.TryParse(tag[6..], out var level))
        {
            level = Math.Clamp(level, 0, 2);

            switch (_selectedAnnotation != null ? ToolOf(_selectedAnnotation) : _tool)
            {
                case ActiveTool.Mosaic:
                    _mosaicLevel = level;
                    break;
                case ActiveTool.Text:
                case ActiveTool.Emoji:
                    _fontLevel = level;
                    break;
                default:
                    _strokeLevel = level;
                    break;
            }
        }

        ApplyStyleToSelection();
        RefreshStyleBar();
    }

    private static Color ParseHexColor(string hex, Color fallback)
    {
        if (hex.Length != 6) return fallback;

        try
        {
            return Color.FromRgb(
                Convert.ToByte(hex[..2], 16),
                Convert.ToByte(hex.Substring(2, 2), 16),
                Convert.ToByte(hex.Substring(4, 2), 16));
        }
        catch
        {
            return fallback;
        }
    }

    /// <summary>把当前样式应用到选中的标注（改颜色 / 粗细 / 字号 / 空心实心）。</summary>
    private void ApplyStyleToSelection()
    {
        if (_selectedAnnotation == null) return;

        ApplyCurrentStyle(_selectedAnnotation);
        _annotationLayer.InvalidateVisual();
        UpdateAnnotationSelectionVisuals();
    }

    /// <summary>把样式条当前的设置写到指定标注上。</summary>
    private void ApplyCurrentStyle(Annotation annotation)
    {
        annotation.Color = _annotationColor;

        switch (annotation)
        {
            case RectangleAnnotation rectangle:
                rectangle.Thickness = StrokeSizes[_strokeLevel];
                rectangle.Filled = _filledShape;
                break;
            case EllipseAnnotation ellipse:
                ellipse.Thickness = StrokeSizes[_strokeLevel];
                ellipse.Filled = _filledShape;
                break;
            case ArrowAnnotation arrow:
                arrow.Thickness = StrokeSizes[_strokeLevel];
                break;
            case PenAnnotation pen:
                pen.Thickness = StrokeSizes[_strokeLevel];
                break;
            case MosaicAnnotation mosaic:
                mosaic.BlockSize = (int)MosaicBlockSizes[_mosaicLevel];
                break;
            case TextAnnotation text:
                text.FontSize = FontSizes[_fontLevel];
                break;
            case EmojiAnnotation emoji:
                emoji.FontSize = FontSizes[_fontLevel] * 1.8;
                break;
        }
    }

    /// <summary>把选中标注的样式读回样式条，保证打开时高亮就是它当前的样子。</summary>
    private void LoadStyleFromSelection()
    {
        if (_selectedAnnotation == null) return;

        _annotationColor = _selectedAnnotation.Color;

        switch (_selectedAnnotation)
        {
            case RectangleAnnotation rectangle:
                _strokeLevel = NearestIndex(StrokeSizes, rectangle.Thickness);
                _filledShape = rectangle.Filled;
                break;
            case EllipseAnnotation ellipse:
                _strokeLevel = NearestIndex(StrokeSizes, ellipse.Thickness);
                _filledShape = ellipse.Filled;
                break;
            case ArrowAnnotation arrow:
                _strokeLevel = NearestIndex(StrokeSizes, arrow.Thickness);
                break;
            case PenAnnotation pen:
                _strokeLevel = NearestIndex(StrokeSizes, pen.Thickness);
                break;
            case MosaicAnnotation mosaic:
                _mosaicLevel = NearestIndex(MosaicBlockSizes, mosaic.BlockSize);
                break;
            case TextAnnotation text:
                _fontLevel = NearestIndex(FontSizes, text.FontSize);
                break;
            case EmojiAnnotation emoji:
                _fontLevel = NearestIndex(FontSizes, emoji.FontSize / 1.8);
                break;
        }
    }

    // ---------- 标注选中 / 移动 / 缩放 ----------

    private static Point[] AnnotationHandleCenters(Rect bounds)
    {
        var left = bounds.Left;
        var top = bounds.Top;
        var right = bounds.Right;
        var bottom = bounds.Bottom;
        var midX = (left + right) / 2;
        var midY = (top + bottom) / 2;

        return new[]
        {
            new Point(left, top), new Point(midX, top), new Point(right, top),
            new Point(right, midY), new Point(right, bottom), new Point(midX, bottom),
            new Point(left, bottom), new Point(left, midY)
        };
    }

    private int HitTestAnnotationHandle(Point point)
    {
        if (_selectedAnnotation == null) return -1;

        var bounds = _selectedAnnotation.Bounds;
        if (bounds.IsEmpty) return -1;

        var centers = AnnotationHandleCenters(bounds);
        var tolerance = AnnotationHandleSize / 2 + 3;

        for (var i = 0; i < centers.Length; i++)
        {
            if (Math.Abs(centers[i].X - point.X) <= tolerance &&
                Math.Abs(centers[i].Y - point.Y) <= tolerance)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>鼠标按下时先看有没有点中标注（控制点 → 缩放，本体 → 移动）。</summary>
    private bool TryBeginAnnotationDrag(Point point)
    {
        if (_selectedAnnotation != null)
        {
            var handle = HitTestAnnotationHandle(point);
            if (handle >= 0)
            {
                _draggingAnnotation = true;
                _annotationHandle = handle;
                _annotationBoundsAtDragStart = _selectedAnnotation.Bounds;
                _dragStart = point;
                return true;
            }
        }

        for (var i = _annotations.Count - 1; i >= 0; i--)
        {
            var annotation = _annotations[i];
            if (!annotation.HitTest(point, AnnotationHitTolerance)) continue;

            _selectedAnnotation = annotation;
            LoadStyleFromSelection();

            _draggingAnnotation = true;
            _annotationHandle = -1;
            _annotationBoundsAtDragStart = annotation.Bounds;
            _dragStart = point;

            RefreshStyleBar();
            return true;
        }

        return false;
    }

    private static Rect ResizeAnnotationBounds(Rect bounds, int handle, double dx, double dy)
    {
        var left = bounds.Left;
        var top = bounds.Top;
        var right = bounds.Right;
        var bottom = bounds.Bottom;
        const double min = 2;

        switch (handle)
        {
            case 0: left += dx; top += dy; break;
            case 1: top += dy; break;
            case 2: right += dx; top += dy; break;
            case 3: right += dx; break;
            case 4: right += dx; bottom += dy; break;
            case 5: bottom += dy; break;
            case 6: left += dx; bottom += dy; break;
            case 7: left += dx; break;
        }

        if (right - left < min)
        {
            if (handle is 0 or 6 or 7) left = right - min;
            else right = left + min;
        }

        if (bottom - top < min)
        {
            if (handle is 0 or 1 or 2) top = bottom - min;
            else bottom = top + min;
        }

        return new Rect(left, top, right - left, bottom - top);
    }

    private void DragSelectedAnnotation(Point point)
    {
        if (!_draggingAnnotation || _selectedAnnotation == null) return;

        var current = ClampToMonitor(point);
        var dx = current.X - _dragStart.X;
        var dy = current.Y - _dragStart.Y;
        var bounds = _annotationBoundsAtDragStart;
        Rect target;

        if (_annotationHandle < 0)
        {
            // 整体移动：限制外框不越出选区，避免被裁掉后看不见。
            var minDx = _selection.Left - bounds.Left;
            var maxDx = _selection.Right - bounds.Right;
            var minDy = _selection.Top - bounds.Top;
            var maxDy = _selection.Bottom - bounds.Bottom;

            if (minDx <= maxDx) dx = Math.Clamp(dx, minDx, maxDx);
            if (minDy <= maxDy) dy = Math.Clamp(dy, minDy, maxDy);

            target = new Rect(bounds.X + dx, bounds.Y + dy, bounds.Width, bounds.Height);
        }
        else
        {
            target = ResizeAnnotationBounds(bounds, _annotationHandle, dx, dy);

            var left = Math.Max(target.Left, _selection.Left);
            var top = Math.Max(target.Top, _selection.Top);
            var right = Math.Min(target.Right, _selection.Right);
            var bottom = Math.Min(target.Bottom, _selection.Bottom);

            if (right - left >= 2 && bottom - top >= 2)
            {
                target = new Rect(left, top, right - left, bottom - top);
            }
        }

        _selectedAnnotation.ResizeTo(target);

        _annotationLayer.InvalidateVisual();
        UpdateAnnotationSelectionVisuals();
    }

    private void EndAnnotationDrag()
    {
        _draggingAnnotation = false;
        _annotationHandle = -1;
        Mouse.Capture(null);
        _annotationLayer.InvalidateVisual();
        UpdateAnnotationSelectionVisuals();
    }

    private void UpdateAnnotationSelectionVisuals()
    {
        var bounds = _selectedAnnotation?.Bounds ?? Rect.Empty;

        if (_selectedAnnotation == null || _tool != ActiveTool.None ||
            bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0)
        {
            AnnotationSelectLayer.Visibility = Visibility.Collapsed;
            return;
        }

        AnnotationSelectLayer.Visibility = Visibility.Visible;

        Canvas.SetLeft(_annotationSelectBorder, bounds.X);
        Canvas.SetTop(_annotationSelectBorder, bounds.Y);
        _annotationSelectBorder.Width = Math.Max(1, bounds.Width);
        _annotationSelectBorder.Height = Math.Max(1, bounds.Height);
        _annotationSelectBorder.Visibility = Visibility.Visible;

        var centers = AnnotationHandleCenters(bounds);
        for (var i = 0; i < _annotationHandles.Length; i++)
        {
            var handle = _annotationHandles[i];
            handle.Visibility = Visibility.Visible;
            Canvas.SetLeft(handle, centers[i].X - AnnotationHandleSize / 2);
            Canvas.SetTop(handle, centers[i].Y - AnnotationHandleSize / 2);
        }
    }

    private void DeselectAnnotation()
    {
        if (_selectedAnnotation == null) return;

        _selectedAnnotation = null;
        RefreshStyleBar();
    }

    private void DeleteSelectedAnnotation()
    {
        if (_selectedAnnotation == null) return;

        _annotations.Remove(_selectedAnnotation);
        _selectedAnnotation = null;

        _annotationLayer.InvalidateVisual();
        RefreshStyleBar();
    }
}
