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
/// 选区相关的全部行为：拖拽 / 缩放 / 吸附 / 全屏、遮罩、放大镜定位、悬停高亮。
/// </summary>
public partial class OverlayWindow
{
    private void UpdatePointerFromCursor(bool updateHover = true)
    {
        if (!NativeMethods.GetCursorPos(out var cursor)) return;

        var local = new Point(cursor.X - _monitor.Bounds.X, cursor.Y - _monitor.Bounds.Y);
        if (local.X < 0 || local.Y < 0 ||
            local.X >= _monitor.Bounds.Width || local.Y >= _monitor.Bounds.Height) return;

        if (updateHover) UpdateHover(local);
        UpdateMagnifier(local);
    }

    private Point ClampToMonitor(Point point) => new(
        Math.Clamp(point.X, 0, _monitor.Bounds.Width),
        Math.Clamp(point.Y, 0, _monitor.Bounds.Height));

    /// <summary>把点限制在选区里，避免标注画到选区外面被裁掉。</summary>
    private Point ClampToSelection(Point point)
    {
        if (_selection.IsEmpty) return point;

        return new Point(
            Math.Clamp(point.X, _selection.Left, _selection.Right),
            Math.Clamp(point.Y, _selection.Top, _selection.Bottom));
    }

    private void ResizeSelection(Point point)
    {
        var selection = _selectionAtDragStart;
        var left = selection.Left;
        var top = selection.Top;
        var right = selection.Right;
        var bottom = selection.Bottom;

        switch (_resizeHandle)
        {
            case 0:
                left = point.X;
                top = point.Y;
                break;
            case 1:
                top = point.Y;
                break;
            case 2:
                right = point.X;
                top = point.Y;
                break;
            case 3:
                right = point.X;
                break;
            case 4:
                right = point.X;
                bottom = point.Y;
                break;
            case 5:
                bottom = point.Y;
                break;
            case 6:
                left = point.X;
                bottom = point.Y;
                break;
            case 7:
                left = point.X;
                break;
        }

        left = Math.Clamp(left, 0, _monitor.Bounds.Width);
        right = Math.Clamp(right, 0, _monitor.Bounds.Width);
        top = Math.Clamp(top, 0, _monitor.Bounds.Height);
        bottom = Math.Clamp(bottom, 0, _monitor.Bounds.Height);

        if (left > right) (left, right) = (right, left);
        if (top > bottom) (top, bottom) = (bottom, top);

        _selection = new Rect(left, top, right - left, bottom - top);
    }

    private static Point[] GetHandleCenters(Rect selection) => new[]
    {
        new Point(selection.Left, selection.Top),
        new Point(selection.Left + selection.Width / 2, selection.Top),
        new Point(selection.Right, selection.Top),
        new Point(selection.Right, selection.Top + selection.Height / 2),
        new Point(selection.Right, selection.Bottom),
        new Point(selection.Left + selection.Width / 2, selection.Bottom),
        new Point(selection.Left, selection.Bottom),
        new Point(selection.Left, selection.Top + selection.Height / 2)
    };

    private int HitTestHandle(Point point)
    {
        if (!_hasSelection) return -1;

        var centers = GetHandleCenters(_selection);
        for (var i = 0; i < centers.Length; i++)
        {
            if (Math.Abs(point.X - centers[i].X) <= 7 &&
                Math.Abs(point.Y - centers[i].Y) <= 7)
            {
                return i;
            }
        }

        return -1;
    }

    private static Cursor CursorForHandle(int handle) => handle switch
    {
        0 or 4 => Cursors.SizeNWSE,
        1 or 5 => Cursors.SizeNS,
        2 or 6 => Cursors.SizeNESW,
        3 or 7 => Cursors.SizeWE,
        _ => Cursors.Cross
    };

    private static Rect NormalizeRect(Point a, Point b)
    {
        var left = Math.Min(a.X, b.X);
        var top = Math.Min(a.Y, b.Y);
        var right = Math.Max(a.X, b.X);
        var bottom = Math.Max(a.Y, b.Y);
        return new Rect(left, top, right - left, bottom - top);
    }

    private static double Distance(Point a, Point b)
    {
        var dx = a.X - b.X;
        var dy = a.Y - b.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    /// <summary>单击（几乎不拖动）时，光标贴近屏幕边缘就当作「全屏」。</summary>
    private bool IsNearScreenEdge(Point local) =>
        local.X <= EdgeSnapThreshold ||
        local.Y <= EdgeSnapThreshold ||
        local.X >= _monitor.Bounds.Width - EdgeSnapThreshold ||
        local.Y >= _monitor.Bounds.Height - EdgeSnapThreshold;

    /// <summary>把光标下的窗口边界吸附成选区。光标下没有窗口时返回 false。</summary>
    private bool TrySnapWindow(Point local, out Rect rect)
    {
        rect = Rect.Empty;

        var screenX = _monitor.Bounds.X + (int)Math.Round(local.X);
        var screenY = _monitor.Bounds.Y + (int)Math.Round(local.Y);

        var hwnd = WindowFinder.FindAt(screenX, screenY, (uint)Environment.ProcessId);
        if (hwnd == IntPtr.Zero || !WindowFinder.TryGetBounds(hwnd, out var bounds)) return false;

        var candidate = new Rect(
            bounds.X - _monitor.Bounds.X,
            bounds.Y - _monitor.Bounds.Y,
            bounds.Width,
            bounds.Height);

        candidate.Intersect(new Rect(0, 0, _monitor.Bounds.Width, _monitor.Bounds.Height));
        if (candidate.IsEmpty || candidate.Width < 2 || candidate.Height < 2) return false;

        rect = candidate;
        return true;
    }

    /// <summary>
    /// 切换「选择方式」。apply 为 false 时只更新高亮（例如用户直接拖出了自由选区）。
    /// </summary>
    private void SetSelectionMode(SelectionMode mode, bool apply = true)
    {
        var changed = mode != _selectionMode;
        _selectionMode = mode;
        UpdateModeButtons();

        if (!apply) return;
        if (!changed && mode != SelectionMode.FullScreen) return;

        // 点「选择方式」说明用户要重新定选区，顺手退出正在用的绘制工具，
        // 免得矩形/箭头还粘着，在选区里一点就多画一个图形。
        SetTool(ActiveTool.None);

        switch (mode)
        {
            case SelectionMode.FullScreen:
                ApplyFullScreenSelection();
                break;

            case SelectionMode.Window:
                if (_hasSelection) ClearSelection();
                ShowToast("单击要截取的窗口；也可以直接拖拽框选");
                break;

            default:
                if (_hasSelection) ClearSelection();
                break;
        }
    }

    private void ApplyFullScreenSelection()
    {
        CommitTextEditor();
        CloseEmojiPalette();
        ClearAnnotations();
        SetTool(ActiveTool.None);

        _hasSelection = true;
        _selection = new Rect(0, 0, _monitor.Bounds.Width, _monitor.Bounds.Height);

        ClearHover();
        ShowToolbar();
        UpdateSelectionVisuals();
        UpdateMask();
    }

    private void UpdateModeButtons()
    {
        SetModeButtonState(FreeSelectButton, _selectionMode == SelectionMode.Free);
        SetModeButtonState(WindowModeButton, _selectionMode == SelectionMode.Window);
        SetModeButtonState(FullScreenButton, _selectionMode == SelectionMode.FullScreen);
    }

    private static void SetModeButtonState(Button button, bool active) =>
        ToolButtonState.SetIsActive(button, active);

    /// <summary>单击（几乎不拖动）时，光标贴近屏幕边缘就当作「全屏」。</summary>

    private void ClearSelection()
    {
        CancelTextEditor();
        ClearAnnotations();
        _hasSelection = false;
        _selection = Rect.Empty;
        UpdateSelectionVisuals();
        ClearHover();
        UpdateMask();
        ShowToolbar();
        UpdatePointerFromCursor();
    }

    private void UpdateSelectionVisuals()
    {
        if (!_hasSelection || _selection.IsEmpty || _selection.Width < 0.5 || _selection.Height < 0.5)
        {
            _selectionBorder.Visibility = Visibility.Collapsed;
            foreach (var handle in _handleRects) handle.Visibility = Visibility.Collapsed;
            _sizeLabel.Visibility = Visibility.Collapsed;
            _annotationLayer.ClipRect = Rect.Empty;
            _annotationLayer.Visibility = Visibility.Collapsed;
            return;
        }

        var selection = _selection;

        _selectionBorder.Visibility = Visibility.Visible;
        Canvas.SetLeft(_selectionBorder, selection.X);
        Canvas.SetTop(_selectionBorder, selection.Y);
        _selectionBorder.Width = selection.Width;
        _selectionBorder.Height = selection.Height;

        var centers = GetHandleCenters(selection);
        for (var i = 0; i < _handleRects.Length; i++)
        {
            var handle = _handleRects[i];
            handle.Visibility = Visibility.Visible;
            Canvas.SetLeft(handle, centers[i].X - HandleSize / 2);
            Canvas.SetTop(handle, centers[i].Y - HandleSize / 2);
        }

        _sizeText.Text = $"{Math.Round(selection.Width)} × {Math.Round(selection.Height)}";
        _sizeLabel.Visibility = Visibility.Visible;
        _sizeLabel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var labelSize = _sizeLabel.DesiredSize;

        var labelX = selection.X;
        var labelY = selection.Top - labelSize.Height - 4;
        if (labelY < 0) labelY = selection.Top + 4;

        labelX = Math.Clamp(labelX, 0,
            Math.Max(0, _monitor.Bounds.Width - labelSize.Width));

        Canvas.SetLeft(_sizeLabel, labelX);
        Canvas.SetTop(_sizeLabel, labelY);

        _annotationLayer.ClipRect = selection;
        _annotationLayer.Visibility = Visibility.Visible;
    }

    /// <summary>
    /// 选区中心落在哪块物理屏幕上。长截图控制面板要贴着这块屏放，
    /// 否则在"合并成一块大覆盖层"的多屏环境下面板会被丢到虚拟桌面角落。
    /// </summary>
    private MonitorInfo GetMonitorForSelection()
    {
        var centerX = _monitor.Bounds.X + (int)Math.Round(_selection.X + _selection.Width / 2);
        var centerY = _monitor.Bounds.Y + (int)Math.Round(_selection.Y + _selection.Height / 2);

        foreach (var monitor in ScreenCapture.GetMonitors())
        {
            var bounds = monitor.Bounds;
            if (centerX >= bounds.X && centerX < bounds.X + bounds.Width &&
                centerY >= bounds.Y && centerY < bounds.Y + bounds.Height)
            {
                return monitor;
            }
        }

        return _monitor;
    }

    private void UpdateMask()
    {
        var width = (double)_monitor.Bounds.Width;
        var height = (double)_monitor.Bounds.Height;

        var clear = Rect.Empty;
        if (_hasSelection && !_selection.IsEmpty)
        {
            clear = _selection;
        }
        else if (!_hoverRect.IsEmpty)
        {
            clear = _hoverRect;
        }

        if (clear.IsEmpty)
        {
            SetMaskRect(0, 0, 0, width, height);
            SetMaskRect(1, 0, 0, 0, 0);
            SetMaskRect(2, 0, 0, 0, 0);
            SetMaskRect(3, 0, 0, 0, 0);
            return;
        }

        clear.Intersect(new Rect(0, 0, width, height));
        if (clear.IsEmpty)
        {
            SetMaskRect(0, 0, 0, width, height);
            SetMaskRect(1, 0, 0, 0, 0);
            SetMaskRect(2, 0, 0, 0, 0);
            SetMaskRect(3, 0, 0, 0, 0);
            return;
        }

        SetMaskRect(0, 0, 0, width, clear.Top);
        SetMaskRect(1, 0, clear.Bottom, width, height - clear.Bottom);
        SetMaskRect(2, 0, clear.Top, clear.Left, clear.Height);
        SetMaskRect(3, clear.Right, clear.Top, width - clear.Right, clear.Height);
    }

    private void SetMaskRect(int index, double x, double y, double width, double height)
    {
        var rectangle = _maskRects[index];

        if (width <= 0.5 || height <= 0.5 || double.IsNaN(width) || double.IsNaN(height))
        {
            rectangle.Visibility = Visibility.Collapsed;
            return;
        }

        rectangle.Visibility = Visibility.Visible;
        Canvas.SetLeft(rectangle, x);
        Canvas.SetTop(rectangle, y);
        rectangle.Width = width;
        rectangle.Height = height;
    }

    private void UpdateHover(Point local)
    {
        if (_hasSelection)
        {
            ClearHover();
            return;
        }

        var screenX = _monitor.Bounds.X + (int)Math.Round(local.X);
        var screenY = _monitor.Bounds.Y + (int)Math.Round(local.Y);

        var hwnd = WindowFinder.FindAt(screenX, screenY, (uint)Environment.ProcessId);
        if (hwnd == IntPtr.Zero || !WindowFinder.TryGetBounds(hwnd, out var bounds))
        {
            ClearHover();
            return;
        }

        var rect = new Rect(
            bounds.X - _monitor.Bounds.X,
            bounds.Y - _monitor.Bounds.Y,
            bounds.Width,
            bounds.Height);

        rect.Intersect(new Rect(0, 0, _monitor.Bounds.Width, _monitor.Bounds.Height));
        SetHoverRect(rect);
    }

    private void SetHoverRect(Rect rect)
    {
        if (rect.IsEmpty || rect.Width < 2 || rect.Height < 2)
        {
            ClearHover();
            return;
        }

        if (rect == _hoverRect) return;

        _hoverRect = rect;
        _hoverBorder.Visibility = Visibility.Visible;
        Canvas.SetLeft(_hoverBorder, rect.X);
        Canvas.SetTop(_hoverBorder, rect.Y);
        _hoverBorder.Width = rect.Width;
        _hoverBorder.Height = rect.Height;

        UpdateMask();
    }

    private void ClearHover()
    {
        if (_hoverRect.IsEmpty) return;

        _hoverRect = Rect.Empty;
        _hoverBorder.Visibility = Visibility.Collapsed;
        UpdateMask();
    }
}
