using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using WeChatSnip.Capture;
using WeChatSnip.Interop;
using WeChatSnip.Output;
using WeChatSnip.Settings;

namespace WeChatSnip.Overlay;

public partial class OverlayWindow : Window
{
    private enum DragMode
    {
        None,
        Creating,
        Moving,
        Resizing
    }

    private enum ActiveTool
    {
        None,
        Rectangle,
        Ellipse,
        Arrow,
        Pen,
        Mosaic,
        Text,
        Emoji
    }

    private enum SelectionMode
    {
        Free,
        Window,
        FullScreen
    }

    private static readonly Color AccentColor = Color.FromRgb(0x8B, 0xD9, 0x6B);
    private static readonly Color MaskColor = Color.FromArgb(0x8C, 0x00, 0x00, 0x00);
    private static readonly Color AnnotationColor = Color.FromRgb(0xFA, 0x51, 0x51);
    private const double HandleSize = 9.0;
    private const double EdgeSnapThreshold = 8.0;

    /// <summary>工具栏与选区之间的贴合间距。</summary>
    private const double ToolbarGap = 4.0;

    /// <summary>标注选中框与样式条之间的间距。</summary>
    private const double StyleBarGap = 4.0;

    /// <summary>标注控制点尺寸。</summary>
    private const double AnnotationHandleSize = 9.0;

    private static readonly double[] StrokeSizes = { 2.0, 4.0, 7.0 };
    private static readonly double[] FontSizes = { 14, 18, 26 };
    private static readonly double[] MosaicBlockSizes = { 5, 8, 12 };

    /// <summary>样式条颜色板（和 XAML 里的色块顺序一一对应）。</summary>
    private static readonly Color[] PaletteColors =
    {
        Color.FromRgb(0xFA, 0x51, 0x51),
        Color.FromRgb(0xFF, 0xC3, 0x00),
        Color.FromRgb(0x07, 0xC1, 0x60),
        Color.FromRgb(0x10, 0xAE, 0xFF),
        Color.FromRgb(0x1B, 0x1B, 0x1B),
        Color.FromRgb(0xFF, 0xFF, 0xFF)
    };

    private const double AnnotationHitTolerance = 6.0;

    private readonly OverlayManager _manager;
    private readonly MonitorInfo _monitor;
    private readonly FormatConvertedBitmap _pixelReader;
    private readonly ScaleTransform _rootScale = new(1.0, 1.0);
    private readonly byte[] _pixels;
    private readonly MosaicSource _mosaicSource;
    private readonly List<Annotation> _annotations = new();

    private readonly Rectangle[] _maskRects = new Rectangle[4];
    private readonly Ellipse[] _handleRects = new Ellipse[8];
    private Rectangle _hoverBorder = null!;
    private Rectangle _selectionBorder = null!;
    private Border _sizeLabel = null!;
    private TextBlock _sizeText = null!;
    private AnnotationLayer _annotationLayer = null!;

    private double _dpiScale;
    private Rect _selection = Rect.Empty;
    private bool _hasSelection;
    private Rect _hoverRect = Rect.Empty;
    private DragMode _drag = DragMode.None;
    private Point _dragStart;
    private Rect _selectionAtDragStart = Rect.Empty;
    private int _resizeHandle = -1;
    private bool _toolbarVisible;
    private bool _finishing;
    private IntPtr _hwnd;
    private Point _activationCursor = new(-1000, -1000);
    private bool _hoverArmed;

    private ActiveTool _tool = ActiveTool.None;
    private Button? _activeToolButton;
    private Annotation? _draft;
    private bool _drawing;
    private Point _drawStart;
    private TextBox? _textEditor;
    private Point _textPosition;
    private Border? _toast;
    private DispatcherTimer? _toastTimer;
    private Border? _emojiPalette;
    private ScrollCaptureSession? _scrollSession;

    private readonly Rectangle[] _annotationHandles = new Rectangle[8];
    private Rectangle _annotationSelectBorder = null!;
    private Button[] _colorButtons = null!;
    private Rectangle[] _colorSwatches = null!;
    private Annotation? _selectedAnnotation;
    private bool _draggingAnnotation;
    private int _annotationHandle = -1;
    private Rect _annotationBoundsAtDragStart = Rect.Empty;

    private Color _annotationColor = AnnotationColor;
    private int _strokeLevel;
    private int _fontLevel = 1;
    private int _mosaicLevel = 1;
    private bool _filledShape;

    private SelectionMode _selectionMode = SelectionMode.Free;
    private HotkeyDefinition? _fullScreenShortcut;
    private HotkeyDefinition? _windowModeShortcut;

    public MonitorInfo Monitor => _monitor;

    /// <summary>由管理器推一条一次性提示（例如混合 DPI 下不能跨屏框选）。</summary>
    public void ShowOverlayHint(string text) => ShowToast(text);

    /// <summary>
    /// 把设置窗口里的偏好应用到本次截图：工具栏显示哪些按钮、标注默认样式、放大镜开关。
    /// </summary>
    private void ApplyUserPreferences()
    {
        var settings = _manager.Settings;

        ApplyToolbarVisibility(settings.HiddenTools);

        if (TryParseColor(settings.AnnotationColor, out var color))
        {
            _annotationColor = color;
        }

        _strokeLevel = Math.Clamp(settings.StrokeLevel, 0, 2);
        _fontLevel = Math.Clamp(settings.FontLevel, 0, 2);
        _filledShape = settings.FilledShape;

        RefreshStyleBar();

        if (!settings.ShowMagnifier)
        {
            MagnifierLayer.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>按设置隐藏不需要的工具栏按钮；「完成 / 取消」永远保留。</summary>
    private void ApplyToolbarVisibility(string? hiddenTools)
    {
        var hidden = new HashSet<string>(
            (hiddenTools ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries),
            StringComparer.OrdinalIgnoreCase);

        Apply("mode-free", FreeSelectButton);
        Apply("mode-window", WindowModeButton);
        Apply("mode-fullscreen", FullScreenButton);
        Apply("rect", RectangleButton);
        Apply("ellipse", EllipseButton);
        Apply("emoji", EmojiButton);
        Apply("arrow", ArrowButton);
        Apply("pen", PenButton);
        Apply("mosaic", MosaicButton);
        Apply("text", TextButton);
        Apply("scroll", ScrollButton);
        Apply("undo", UndoButton);
        Apply("save", SaveButton);
        Apply("pin", PinButton);
        Apply("ocr", OcrButton);
        Apply("copy", ShareButton);

        void Apply(string key, Button button) =>
            button.Visibility = hidden.Contains(key) ? Visibility.Collapsed : Visibility.Visible;

        if (hidden.Count > 0)
        {
            AppLog.Write("工具栏按设置隐藏: " + string.Join(",", hidden));
        }
    }

    private static bool TryParseColor(string? text, out Color color)
    {
        color = AnnotationColor;
        if (string.IsNullOrWhiteSpace(text)) return false;

        try
        {
            if (ColorConverter.ConvertFromString(text) is Color parsed)
            {
                color = parsed;
                return true;
            }
        }
        catch
        {
            // 配置里写了非法颜色时退回默认红。
        }

        return false;
    }

    public OverlayWindow(OverlayManager manager, MonitorInfo monitor, BitmapSource screen)
    {
        _manager = manager;
        _monitor = monitor;

        InitializeComponent();

        InputMethod.SetIsInputMethodEnabled(this, false);

        _dpiScale = monitor.ScaleX > 0.1 ? monitor.ScaleX : 1.0;

        _pixelReader = new FormatConvertedBitmap(screen, PixelFormats.Bgra32, null, 0);
        _pixelReader.Freeze();

        var stride = _pixelReader.PixelWidth * 4;
        _pixels = new byte[stride * _pixelReader.PixelHeight];
        _pixelReader.CopyPixels(_pixels, stride, 0);
        _mosaicSource = new MosaicSource
        {
            Image = _pixelReader,
            Pixels = _pixels,
            Width = _pixelReader.PixelWidth,
            Height = _pixelReader.PixelHeight
        };

        Root.Width = monitor.Bounds.Width;
        Root.Height = monitor.Bounds.Height;
        Root.RenderTransform = _rootScale;
        Root.RenderTransformOrigin = new Point(0, 0);
        _rootScale.ScaleX = 1.0 / _dpiScale;
        _rootScale.ScaleY = 1.0 / _dpiScale;

        ScreenImage.Source = screen;
        ScreenImage.Width = monitor.Bounds.Width;
        ScreenImage.Height = monitor.Bounds.Height;

        MaskLayer.Width = monitor.Bounds.Width;
        MaskLayer.Height = monitor.Bounds.Height;
        HintLayer.Width = monitor.Bounds.Width;
        HintLayer.Height = monitor.Bounds.Height;
        SelectionLayer.Width = monitor.Bounds.Width;
        SelectionLayer.Height = monitor.Bounds.Height;
        AnnotationSelectLayer.Width = monitor.Bounds.Width;
        AnnotationSelectLayer.Height = monitor.Bounds.Height;
        MagnifierLayer.Width = monitor.Bounds.Width;
        MagnifierLayer.Height = monitor.Bounds.Height;

        MagnifierBrush.ImageSource = _pixelReader;

        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = -20000;
        Top = -20000;
        Width = 300;
        Height = 200;

        BuildVisuals();
        BuildMagnifierGrid();

        _annotationLayer = new AnnotationLayer
        {
            Width = monitor.Bounds.Width,
            Height = monitor.Bounds.Height,
            IsHitTestVisible = false,
            Source = _mosaicSource,
            Items = _annotations,
            ClipRect = Rect.Empty,
            Visibility = Visibility.Collapsed
        };
        Root.Children.Insert(3, _annotationLayer);

        _fullScreenShortcut = ParseOverlayShortcut(manager.Settings.FullScreenShortcut,
            ModifierKeys.Control, Key.A);
        _windowModeShortcut = ParseOverlayShortcut(manager.Settings.WindowModeShortcut,
            ModifierKeys.None, Key.W);
        UpdateModeButtons();

        UpdateMask();
        UpdateSelectionVisuals();

        _colorButtons = new[]
        {
            ColorButton0, ColorButton1, ColorButton2, ColorButton3, ColorButton4, ColorButton5
        };
        _colorSwatches = new[]
        {
            ColorSwatch0, ColorSwatch1, ColorSwatch2, ColorSwatch3, ColorSwatch4, ColorSwatch5
        };

        // 工具栏和样式条始终盖在放大镜上面。
        Panel.SetZIndex(Toolbar, 20);
        Panel.SetZIndex(StyleBar, 20);

        ApplyUserPreferences();

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        DpiChanged += OnDpiChanged;
    }

    public void ShowOverlay()
    {
        Show();

        if (_hwnd == IntPtr.Zero)
        {
            _hwnd = new WindowInteropHelper(this).Handle;
        }

        var bounds = _monitor.Bounds;
        NativeMethods.SetWindowPos(_hwnd, NativeMethods.HWND_TOPMOST,
            bounds.X, bounds.Y, bounds.Width, bounds.Height,
            NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);

        AppLog.Write($"覆盖层显示 hwnd={_hwnd} rect={bounds.X},{bounds.Y},{bounds.Width},{bounds.Height} dpi={_dpiScale}");
    }

    public void ActivateOverlay()
    {
        try
        {
            Activate();
            Focus();
            Keyboard.Focus(this);
        }
        catch
        {
            // 覆盖窗口激活失败时仍可继续操作。
        }

        if (NativeMethods.GetCursorPos(out var cursor))
        {
            _activationCursor = new Point(
                cursor.X - _monitor.Bounds.X,
                cursor.Y - _monitor.Bounds.Y);
        }

        _hoverArmed = false;
        ShowToolbar();
        UpdatePointerFromCursor(updateHover: false);
        ApplyDefaultSelectionMode();
    }

    /// <summary>按设置里的「默认选择方式」准备进入截图的样子。</summary>
    private void ApplyDefaultSelectionMode()
    {
        switch (_manager.Settings.DefaultSelectionMode)
        {
            case "fullscreen":
                ApplyFullScreenSelection();
                break;

            case "window":
                SetSelectionMode(SelectionMode.Window);
                break;
        }
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        var style = NativeMethods.GetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE);
        NativeMethods.SetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE,
            style | NativeMethods.WS_EX_TOOLWINDOW);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ApplyDpiScale(VisualTreeHelper.GetDpi(this).DpiScaleX);
    }

    private void OnDpiChanged(object? sender, DpiChangedEventArgs e)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded,
            new Action(() => ApplyDpiScale(VisualTreeHelper.GetDpi(this).DpiScaleX)));
    }

    private void ApplyDpiScale(double dpiScale)
    {
        if (dpiScale <= 0.1) return;

        _dpiScale = dpiScale;
        _rootScale.ScaleX = 1.0 / _dpiScale;
        _rootScale.ScaleY = 1.0 / _dpiScale;
    }

    private void BuildVisuals()
    {
        var maskBrush = new SolidColorBrush(MaskColor);
        maskBrush.Freeze();

        for (var i = 0; i < _maskRects.Length; i++)
        {
            var rectangle = new Rectangle
            {
                Fill = maskBrush,
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false
            };
            _maskRects[i] = rectangle;
            MaskLayer.Children.Add(rectangle);
        }

        var accentBrush = new SolidColorBrush(AccentColor);
        accentBrush.Freeze();

        _hoverBorder = new Rectangle
        {
            Stroke = accentBrush,
            StrokeThickness = 2,
            Fill = Brushes.Transparent,
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false
        };
        HintLayer.Children.Add(_hoverBorder);

        _selectionBorder = new Rectangle
        {
            Stroke = accentBrush,
            StrokeThickness = 2,
            Fill = Brushes.Transparent,
            IsHitTestVisible = false
        };
        SelectionLayer.Children.Add(_selectionBorder);

        for (var i = 0; i < _handleRects.Length; i++)
        {
            var handle = new Ellipse
            {
                Width = HandleSize,
                Height = HandleSize,
                Fill = accentBrush,
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false
            };
            _handleRects[i] = handle;
            SelectionLayer.Children.Add(handle);
        }

        _sizeText = new TextBlock
        {
            Foreground = Brushes.White,
            FontSize = 12.5,
            FontFamily = new FontFamily("Microsoft YaHei UI"),
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 4,
                ShadowDepth = 0,
                Opacity = 0.65
            }
        };

        _sizeLabel = new Border
        {
            Background = Brushes.Transparent,
            Padding = new Thickness(0),
            Child = _sizeText,
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false
        };
        SelectionLayer.Children.Add(_sizeLabel);

        _annotationSelectBorder = new Rectangle
        {
            Stroke = accentBrush,
            StrokeThickness = 1.5,
            StrokeDashArray = new DoubleCollection { 4, 3 },
            Fill = Brushes.Transparent,
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false
        };
        AnnotationSelectLayer.Children.Add(_annotationSelectBorder);

        for (var i = 0; i < _annotationHandles.Length; i++)
        {
            var handle = new Rectangle
            {
                Width = AnnotationHandleSize,
                Height = AnnotationHandleSize,
                RadiusX = 1.5,
                RadiusY = 1.5,
                Fill = Brushes.White,
                Stroke = accentBrush,
                StrokeThickness = 1.6,
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false
            };
            _annotationHandles[i] = handle;
            AnnotationSelectLayer.Children.Add(handle);
        }
    }

    private void Window_MouseMove(object sender, MouseEventArgs e)
    {
        var point = e.GetPosition(Root);

        if (_drawing)
        {
            UpdateDraft(ClampToSelection(ClampToMonitor(point)));
            return;
        }

        if (_draggingAnnotation)
        {
            DragSelectedAnnotation(point);
            return;
        }

        if (_drag == DragMode.None)
        {
            if (_toolbarVisible && IsInsideToolbar(point))
            {
                Cursor = Cursors.Arrow;
                return;
            }

            var clamped = ClampToMonitor(point);

            if (_hasSelection && _tool != ActiveTool.None)
            {
                var handle = HitTestHandle(point);
                Cursor = handle >= 0
                    ? CursorForHandle(handle)
                    : _tool == ActiveTool.Text ? Cursors.IBeam : Cursors.Cross;
                return;
            }

            if (_hasSelection)
            {
                var handle = HitTestHandle(point);
                Cursor = handle >= 0
                    ? CursorForHandle(handle)
                    : _selection.Contains(point) ? Cursors.SizeAll : Cursors.Cross;
                UpdateMagnifier(clamped);
                return;
            }

            if (!_hoverArmed)
            {
                var dx = clamped.X - _activationCursor.X;
                var dy = clamped.Y - _activationCursor.Y;
                if (dx * dx + dy * dy < 9)
                {
                    Cursor = Cursors.Cross;
                    UpdateMagnifier(clamped);
                    return;
                }

                _hoverArmed = true;
            }

            Cursor = Cursors.Cross;
            UpdateHover(clamped);
            UpdateMagnifier(clamped);
            return;
        }

        var current = ClampToMonitor(point);
        switch (_drag)
        {
            case DragMode.Creating:
                _selection = NormalizeRect(_dragStart, current);
                break;

            case DragMode.Moving:
                var dx = current.X - _dragStart.X;
                var dy = current.Y - _dragStart.Y;
                var x = Math.Clamp(_selectionAtDragStart.X + dx, 0,
                    Math.Max(0, _monitor.Bounds.Width - _selectionAtDragStart.Width));
                var y = Math.Clamp(_selectionAtDragStart.Y + dy, 0,
                    Math.Max(0, _monitor.Bounds.Height - _selectionAtDragStart.Height));
                _selection = new Rect(x, y, _selectionAtDragStart.Width, _selectionAtDragStart.Height);
                break;

            case DragMode.Resizing:
                ResizeSelection(current);
                break;
        }

        UpdateSelectionVisuals();
        UpdateMask();
        UpdateMagnifier(current);
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        ActivateOverlay();

        var point = ClampToMonitor(e.GetPosition(Root));

        if (_toolbarVisible && IsInsideToolbar(point)) return;

        CloseEmojiPalette();
        CommitTextEditor();

        if (_tool != ActiveTool.None && _hasSelection)
        {
            var handle = HitTestHandle(point);
            if (handle >= 0)
            {
                _drag = DragMode.Resizing;
                _resizeHandle = handle;
                _selectionAtDragStart = _selection;
                _dragStart = point;
                Mouse.Capture(this);
                HideToolbar();
                e.Handled = true;
                return;
            }

            if (_selection.Contains(point))
            {
                if (_tool == ActiveTool.Text)
                {
                    BeginTextEditor(point);
                }
                else
                {
                    BeginDraw(point);
                }

                e.Handled = true;
                return;
            }
        }

        if (e.ClickCount == 2 && _tool == ActiveTool.None && _hasSelection && _selection.Contains(point))
        {
            CopySelection();
            e.Handled = true;
            return;
        }

        // 无工具时：先看有没有点中已有标注（控制点 → 缩放，本体 → 移动），点空白则取消选中。
        if (_tool == ActiveTool.None && _hasSelection && _selection.Contains(point))
        {
            if (TryBeginAnnotationDrag(point))
            {
                Mouse.Capture(this);
                e.Handled = true;
                return;
            }

            DeselectAnnotation();
        }

        HideToolbar();
        ClearHover();

        var hitHandle = HitTestHandle(point);

        if (hitHandle >= 0)
        {
            _drag = DragMode.Resizing;
            _resizeHandle = hitHandle;
            _selectionAtDragStart = _selection;
        }
        else if (_hasSelection && _selection.Contains(point) && _tool == ActiveTool.None)
        {
            _drag = DragMode.Moving;
            _dragStart = point;
            _selectionAtDragStart = _selection;
        }
        else
        {
            _drag = DragMode.Creating;
            _dragStart = point;
            _selectionAtDragStart = _hasSelection ? _selection : Rect.Empty;

            if (_hasSelection)
            {
                ClearAnnotations();
            }

            SetTool(ActiveTool.None);
            _selection = new Rect(point, point);
            _hasSelection = true;
            UpdateSelectionVisuals();
        }

        _dragStart = point;
        Mouse.Capture(this);
        UpdateSelectionVisuals();
        UpdateMask();
        e.Handled = true;
    }

    private void Window_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_draggingAnnotation)
        {
            EndAnnotationDrag();
            e.Handled = true;
            return;
        }

        if (_drawing)
        {
            EndDraw();
            e.Handled = true;
            return;
        }

        if (_drag == DragMode.None) return;

        Mouse.Capture(null);

        var wasCreating = _drag == DragMode.Creating;
        _drag = DragMode.None;
        _resizeHandle = -1;

        if (wasCreating && (_selection.Width < 3 || _selection.Height < 3))
        {
            var clickPoint = ClampToMonitor(e.GetPosition(Root));
            var snapEdge = _manager.Settings.SnapScreenEdge;
            var snapWindow = _manager.Settings.SnapWindowOnClick;

            if (snapEdge && IsNearScreenEdge(clickPoint))
            {
                SetSelectionMode(SelectionMode.FullScreen);
            }
            else if (snapWindow && TrySnapWindow(clickPoint, out var windowRect))
            {
                _selection = windowRect;
                _hasSelection = true;
                ShowToolbar();
            }
            else if (!_selectionAtDragStart.IsEmpty && _selectionAtDragStart.Width >= 1)
            {
                _selection = _selectionAtDragStart;
                _hasSelection = true;
                ShowToolbar();
            }
            else
            {
                ClearSelection();
            }
        }
        else
        {
            ShowToolbar();

            if (wasCreating)
            {
                // 拖出了自由选区 → 方式回到“鼠标画范围”。
                SetSelectionMode(SelectionMode.Free, apply: false);
            }
        }

        UpdateSelectionVisuals();
        UpdateMask();
        e.Handled = true;
    }

    private void Window_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_selectedAnnotation != null)
        {
            DeselectAnnotation();
        }
        else if (_hasSelection)
        {
            ClearSelection();
        }
        else
        {
            Finish(null);
        }

        e.Handled = true;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_textEditor != null) return;

        // 取字面板开着时，Esc 先关面板，不要顺手把整次截图取消掉。
        if (IsOcrPanelOpen && e.Key == Key.Escape)
        {
            CloseOcrPanel();
            e.Handled = true;
            return;
        }

        // Ctrl+Shift+O：识别选区文字（覆盖层内拦下来，不会漏给下面其它程序）。
        if (e.Key == Key.O &&
            Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            _ = StartOcrAsync();
            e.Handled = true;
            return;
        }

        if (MatchesShortcut(e, _fullScreenShortcut))
        {
            SetSelectionMode(SelectionMode.FullScreen);
            e.Handled = true;
            return;
        }

        if (MatchesShortcut(e, _windowModeShortcut))
        {
            SetSelectionMode(SelectionMode.Window);
            e.Handled = true;
            return;
        }

        if (_toolbarVisible && Keyboard.Modifiers == ModifierKeys.None)
        {
            switch (e.Key)
            {
                case Key.R:
                    SetTool(ActiveTool.Rectangle, RectangleButton);
                    e.Handled = true;
                    return;
                case Key.O:
                    SetTool(ActiveTool.Ellipse, EllipseButton);
                    e.Handled = true;
                    return;
                case Key.A:
                    SetTool(ActiveTool.Arrow, ArrowButton);
                    e.Handled = true;
                    return;
                case Key.P:
                    SetTool(ActiveTool.Pen, PenButton);
                    e.Handled = true;
                    return;
                case Key.M:
                    SetTool(ActiveTool.Mosaic, MosaicButton);
                    e.Handled = true;
                    return;
                case Key.T:
                    SetTool(ActiveTool.Text, TextButton);
                    e.Handled = true;
                    return;
                case Key.L:
                    StartScrollCapture();
                    e.Handled = true;
                    return;
            }
        }

        switch (e.Key)
        {
            case Key.Escape:
                if (_tool != ActiveTool.None)
                {
                    SetTool(ActiveTool.None);
                }
                else if (_selectedAnnotation != null)
                {
                    DeselectAnnotation();
                }
                else
                {
                    Finish(null);
                }

                e.Handled = true;
                break;

            case Key.Delete:
            case Key.Back:
                if (_selectedAnnotation != null)
                {
                    DeleteSelectedAnnotation();
                    e.Handled = true;
                }

                break;

            case Key.Enter:
                CopySelection();
                e.Handled = true;
                break;

            case Key.C when Keyboard.Modifiers == ModifierKeys.Control:
                CopySelection();
                e.Handled = true;
                break;

            case Key.S when Keyboard.Modifiers == ModifierKeys.Control:
                SaveSelection();
                e.Handled = true;
                break;

            case Key.Z when Keyboard.Modifiers == ModifierKeys.Control:
                Undo();
                e.Handled = true;
                break;
        }
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_finishing) return;

        e.Cancel = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(() => Finish(null)));
    }

    private void Window_Closed(object? sender, EventArgs e)
    {
        Mouse.Capture(null);
    }

    private void ToolButton_Click(object sender, RoutedEventArgs e)
    {
        CommitTextEditor();

        if (sender is not Button button) return;
        if (button.Tag is not string tag) return;

        if (tag == "emoji")
        {
            ToggleEmojiPalette();
            return;
        }

        var tool = tag switch
        {
            "rect" => ActiveTool.Rectangle,
            "ellipse" => ActiveTool.Ellipse,
            "arrow" => ActiveTool.Arrow,
            "pen" => ActiveTool.Pen,
            "mosaic" => ActiveTool.Mosaic,
            "text" => ActiveTool.Text,
            _ => ActiveTool.None
        };

        if (tool != ActiveTool.None)
        {
            SetTool(_tool == tool ? ActiveTool.None : tool, button);
            return;
        }

        switch (tag)
        {
            case "scroll":
                StartScrollCapture();
                break;

            case "mode-free":
                SetSelectionMode(SelectionMode.Free);
                break;

            case "mode-window":
                SetSelectionMode(SelectionMode.Window);
                break;

            case "mode-fullscreen":
                SetSelectionMode(SelectionMode.FullScreen);
                break;
        }
    }

    /// <summary>
    /// 切换「选择方式」。apply 为 false 时只更新高亮（例如用户直接拖出了自由选区）。
    /// </summary>

    private void SetTool(ActiveTool tool, Button? button = null)
    {
        CloseEmojiPalette();
        _tool = tool;

        if (_activeToolButton != null)
        {
            ToolButtonState.SetIsActive(_activeToolButton, false);
        }

        _activeToolButton = tool != ActiveTool.None ? button : null;
        if (_activeToolButton != null)
        {
            ToolButtonState.SetIsActive(_activeToolButton, true);
        }

        if (tool != ActiveTool.None)
        {
            _selectedAnnotation = null;
        }

        Cursor = tool switch
        {
            ActiveTool.Text => Cursors.IBeam,
            ActiveTool.None => Cursors.Arrow,
            _ => Cursors.Cross
        };

        RefreshStyleBar();
    }

    private void Finish(CaptureResult? result)
    {
        if (_finishing) return;

        _finishing = true;

        // 长截图期间覆盖层是隐藏的，正常路径下会话自己回调；这里兜住异常路径，
        // 保证定时器不会在窗口关闭后继续抓屏。
        _scrollSession?.Stop();
        _scrollSession = null;

        CancelTextEditor();
        _manager.Finish(result);
    }
}
