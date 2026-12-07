using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using WeChatSnip.Settings;

namespace WeChatSnip;

public partial class MainWindow : Window
{
    private static readonly Brush AccentBrush = Freeze(Color.FromRgb(0x1E, 0x9F, 0xFF));
    private static readonly Brush DefaultBorderBrush = Freeze(Color.FromRgb(0xD5, 0xD8, 0xDD));
    private static readonly Brush HintBrush = Freeze(Color.FromRgb(0x8A, 0x8F, 0x98));
    private static readonly Brush ErrorBrush = Freeze(Color.FromRgb(0xD9, 0x3A, 0x3A));

    private enum RecordTarget
    {
        None,
        GlobalHotkey,
        FullScreen,
        WindowMode
    }

    private readonly App _app;

    /// <summary>界面上正在编辑的副本。点「应用 / 确定」才写回，点「取消」直接丢掉。</summary>
    private AppSettings _draft;

    private bool _draftAutoStart;
    private bool _suppressEvents;
    private bool _recording;
    private bool _hotkeySuspended;
    private RecordTarget _recordTarget = RecordTarget.None;

    private CheckBox[] _toolChecks = Array.Empty<CheckBox>();
    private Border[] _swatches = Array.Empty<Border>();

    public bool AllowClose { get; set; }

    public MainWindow(App app)
    {
        _app = app;
        _draft = Clone(app.Settings);

        InitializeComponent();

        _toolChecks = new[]
        {
            ToolFreeCheck, ToolWindowCheck, ToolFullScreenCheck,
            ToolRectCheck, ToolEllipseCheck, ToolEmojiCheck, ToolArrowCheck, ToolPenCheck,
            ToolMosaicCheck, ToolTextCheck, ToolScrollCheck,
            ToolUndoCheck, ToolSaveCheck, ToolPinCheck, ToolOcrCheck, ToolCopyCheck
        };

        _swatches = new[]
        {
            ColorSwatch0, ColorSwatch1, ColorSwatch2, ColorSwatch3, ColorSwatch4, ColorSwatch5
        };

        VersionText.Text = "v" + AppInfo.Version;

        var dataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WeChatSnip");
        ConfigPathText.Text = Path.Combine(dataDir, "settings.json");
        LogPathText.Text = Path.Combine(dataDir, "app.log");

        // 设置窗口每次从托盘重新打开时都重新读一遍，避免显示过期状态。
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) ReloadFromSettings();
        };

        ReloadFromSettings();
    }

    private static Brush Freeze(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    /// <summary>用 App 里的真实设置重置草稿，并刷新整个界面。</summary>
    private void ReloadFromSettings()
    {
        if (_recording) EndRecording(resumePrevious: true);

        _draft = Clone(_app.Settings);
        _draftAutoStart = AutoStart.IsEnabled();
        RefreshUi();
    }

    private void Window_Loaded(object sender, RoutedEventArgs e) => RefreshUi();

    private void RefreshUi()
    {
        _suppressEvents = true;

        try
        {
            RefreshToolChecks();
            RefreshHotkeyUi();
            RefreshAutoStartUi();

            SelectionModeCombo.SelectedIndex = _draft.DefaultSelectionMode switch
            {
                "window" => 1,
                "fullscreen" => 2,
                _ => 0
            };

            SnapWindowCheck.IsChecked = _draft.SnapWindowOnClick;
            SnapEdgeCheck.IsChecked = _draft.SnapScreenEdge;
            MagnifierCheck.IsChecked = _draft.ShowMagnifier;

            SaveFolderText.Text = _draft.SaveFolder;
            FormatCombo.SelectedIndex = string.Equals(_draft.SaveFormat, "jpg", StringComparison.OrdinalIgnoreCase) ? 1 : 0;

            StrokeCombo.SelectedIndex = Math.Clamp(_draft.StrokeLevel, 0, 2);
            FontCombo.SelectedIndex = Math.Clamp(_draft.FontLevel, 0, 2);
            FilledCheck.IsChecked = _draft.FilledShape;

            RefreshSwatchSelection();
        }
        finally
        {
            _suppressEvents = false;
        }
    }

    private void RefreshToolChecks()
    {
        var hidden = new HashSet<string>(
            (_draft.HiddenTools ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries),
            StringComparer.OrdinalIgnoreCase);

        foreach (var check in _toolChecks)
        {
            var key = check.Tag as string ?? string.Empty;
            check.IsChecked = !hidden.Contains(key);
        }
    }

    public void RefreshHotkeyUi()
    {
        RefreshTriggerModeUi();

        if (_recording) return;

        HotkeyText.Text = DisplayOverlayShortcut(_draft.Hotkey, "Ctrl+Alt+A");
        FullScreenText.Text = DisplayOverlayShortcut(_draft.FullScreenShortcut, "Ctrl+A");
        WindowModeText.Text = DisplayOverlayShortcut(_draft.WindowModeShortcut, "W");
        SaveFolderText.Text = _draft.SaveFolder;

        if (!string.IsNullOrEmpty(_app.HotkeyError))
        {
            HotkeyBorder.BorderBrush = ErrorBrush;
            HotkeyHint.Foreground = ErrorBrush;
            HotkeyHint.Text = _app.HotkeyError;
        }
        else
        {
            HotkeyBorder.BorderBrush = DefaultBorderBrush;
            HotkeyHint.Foreground = HintBrush;
            HotkeyHint.Text = "点击“修改”后按下新的组合键，Esc 取消。改完要点「应用」或「确定」才生效。";
        }

        OverlayShortcutHint.Foreground = HintBrush;
        OverlayShortcutHint.Text = "截图时使用：全屏 = 选中整块屏幕，窗口方式 = 进入选窗口状态（悬停高亮、单击选中窗口）。可以只按一个键（如 W）。";
    }

    private static string DisplayOverlayShortcut(string? value, string fallback) =>
        HotkeyDefinition.TryParseAny(value, out var parsed) && parsed != null
            ? parsed.ToString()
            : fallback;

    private void SetOverlayHint(Brush brush, string text)
    {
        OverlayShortcutHint.Foreground = brush;
        OverlayShortcutHint.Text = text;
    }

    private void RefreshTriggerModeUi()
    {
        CompatCheck.IsChecked = _draft.CompatibilityMode;

        var hotkey = HotkeyDefinition.TryParseAny(_draft.Hotkey, out var parsed) && parsed != null
            ? parsed
            : _app.CurrentHotkey;

        var hasAlt = hotkey != null && (hotkey.Modifiers & ModifierKeys.Alt) != 0;

        if (_draft.CompatibilityMode)
        {
            TriggerModeText.Foreground = hasAlt ? ErrorBrush : HintBrush;
            TriggerModeText.Text = hasAlt
                ? "当前：系统热键（兼容模式）。快捷键带 Alt，会把其他软件的右键菜单、下拉框、tooltip 关掉。取消勾选可改回键盘钩子，或改用不含 Alt 的组合。"
                : "当前：系统热键（兼容模式）。这个快捷键不含 Alt，不会打断其他软件的弹窗，无需额外保护。";
            return;
        }

        TriggerModeText.Foreground = HintBrush;
        TriggerModeText.Text = "当前：键盘钩子。按快捷键不会打断其他软件的弹窗、菜单和下拉框" +
                               "（Alt 的按下会被暂时收住，没凑成快捷键时再原样送回去）。带 Alt 的组合请先按 Ctrl 再按 Alt。";
    }

    private void RefreshAutoStartUi()
    {
        AutoStartCheck.IsChecked = _draftAutoStart;
        AutoStartHint.Foreground = HintBrush;
        AutoStartHint.Text = _draftAutoStart
            ? "已开启：登录 Windows 后静默驻留托盘（当前用户的注册表启动项，无需管理员）。"
            : "已关闭：重启电脑后需要手动启动，可以在托盘菜单或这里打开。";
    }

    // ── 界面事件：只改草稿，不写磁盘 ──────────────────────────────

    private void ToolToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;

        var hidden = new List<string>();
        foreach (var check in _toolChecks)
        {
            if (check.IsChecked != true) hidden.Add(check.Tag as string ?? string.Empty);
        }

        _draft.HiddenTools = string.Join(",", hidden);
    }

    private void ScreenshotOption_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;

        _draft.DefaultSelectionMode = SelectionModeCombo.SelectedIndex switch
        {
            1 => "window",
            2 => "fullscreen",
            _ => "free"
        };

        _draft.SnapWindowOnClick = SnapWindowCheck.IsChecked == true;
        _draft.SnapScreenEdge = SnapEdgeCheck.IsChecked == true;
        _draft.ShowMagnifier = MagnifierCheck.IsChecked == true;
    }

    private void SaveOption_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;

        _draft.SaveFormat = FormatCombo.SelectedIndex == 1 ? "jpg" : "png";
    }

    private void AnnotationOption_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;

        _draft.StrokeLevel = Math.Clamp(StrokeCombo.SelectedIndex, 0, 2);
        _draft.FontLevel = Math.Clamp(FontCombo.SelectedIndex, 0, 2);
        _draft.FilledShape = FilledCheck.IsChecked == true;
    }

    private void ColorSwatch_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Border border) return;

        _draft.AnnotationColor = border.Tag as string ?? "#FA5151";
        RefreshSwatchSelection();
    }

    private void RefreshSwatchSelection()
    {
        foreach (var swatch in _swatches)
        {
            var selected = string.Equals(swatch.Tag as string, _draft.AnnotationColor,
                StringComparison.OrdinalIgnoreCase);

            swatch.BorderBrush = selected
                ? new SolidColorBrush(Color.FromRgb(0x1E, 0x9F, 0xFF))
                : new SolidColorBrush(Color.FromRgb(0xE0, 0xE3, 0xE7));
            swatch.BorderThickness = new Thickness(selected ? 2.5 : 1);
        }
    }

    // ── 快捷键录制 ────────────────────────────────────────────────

    private void RecordButton_Click(object sender, RoutedEventArgs e) =>
        ToggleRecording(RecordTarget.GlobalHotkey);

    private void FullScreenRecordButton_Click(object sender, RoutedEventArgs e) =>
        ToggleRecording(RecordTarget.FullScreen);

    private void WindowModeRecordButton_Click(object sender, RoutedEventArgs e) =>
        ToggleRecording(RecordTarget.WindowMode);

    private void ToggleRecording(RecordTarget target)
    {
        if (_recording)
        {
            var wasTarget = _recordTarget;
            EndRecording(resumePrevious: false);
            if (wasTarget == target) return;   // 再点一次同一个 = 取消
        }

        _recording = true;
        _recordTarget = target;

        RecordButton.Content = "修改";
        FullScreenRecordButton.Content = "修改";
        WindowModeRecordButton.Content = "修改";
        HotkeyBorder.BorderBrush = DefaultBorderBrush;
        FullScreenBorder.BorderBrush = DefaultBorderBrush;
        WindowModeBorder.BorderBrush = DefaultBorderBrush;

        switch (target)
        {
            case RecordTarget.GlobalHotkey:
                // 录键期间必须先把旧热键摘掉，否则按到旧组合会被系统直接吞掉。
                _app.SuspendHotkey();
                _hotkeySuspended = true;
                RecordButton.Content = "取消";
                HotkeyBorder.BorderBrush = AccentBrush;
                HotkeyText.Text = "请按下组合键…";
                HotkeyHint.Foreground = AccentBrush;
                HotkeyHint.Text = "支持 Ctrl / Alt / Shift / Win 的组合，例如 Ctrl+Alt+A。带 Alt 的组合请先按 Ctrl 再按 Alt。Esc 取消。";
                Keyboard.Focus(RecordButton);
                break;

            case RecordTarget.FullScreen:
                FullScreenRecordButton.Content = "取消";
                FullScreenBorder.BorderBrush = AccentBrush;
                FullScreenText.Text = "请按键…";
                SetOverlayHint(AccentBrush, "按下新的「全屏」快捷键，可以只按一个键（如 Ctrl+A 或 F1）。Esc 取消。");
                Keyboard.Focus(FullScreenRecordButton);
                break;

            case RecordTarget.WindowMode:
                WindowModeRecordButton.Content = "取消";
                WindowModeBorder.BorderBrush = AccentBrush;
                WindowModeText.Text = "请按键…";
                SetOverlayHint(AccentBrush, "按下新的「窗口方式」快捷键，可以只按一个键（如 W 或 F2）。Esc 取消。");
                Keyboard.Focus(WindowModeRecordButton);
                break;
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_recording) return;

        e.Handled = true;

        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape)
        {
            EndRecording(resumePrevious: true);
            return;
        }

        if (key == Key.None || HotkeyDefinition.IsModifierKey(key)) return;

        var modifiers = Keyboard.Modifiers;
        var candidate = new HotkeyDefinition(modifiers, key);

        if (_recordTarget == RecordTarget.GlobalHotkey)
        {
            if (!HotkeyDefinition.IsSupported(modifiers, key, out var validationError))
            {
                HotkeyHint.Foreground = ErrorBrush;
                HotkeyHint.Text = validationError;
                return;
            }

            // 先记到草稿，等「应用 / 确定」再真正向系统注册，这样「取消」能完整回滚。
            _draft.Hotkey = candidate.ToString();
            EndRecording(resumePrevious: false);
            HotkeyHint.Foreground = AccentBrush;
            HotkeyHint.Text = $"已选择 {candidate}，点「应用」或「确定」后生效。";
            return;
        }

        if (!HotkeyDefinition.IsSupportedOverlay(modifiers, key, out var overlayError))
        {
            SetOverlayHint(ErrorBrush, overlayError);
            return;
        }

        if (!ValidateOverlayShortcut(_recordTarget, candidate, out var conflictError))
        {
            SetOverlayHint(ErrorBrush, conflictError);
            return;
        }

        if (_recordTarget == RecordTarget.FullScreen) _draft.FullScreenShortcut = candidate.ToString();
        else _draft.WindowModeShortcut = candidate.ToString();

        EndRecording(resumePrevious: false);
        SetOverlayHint(AccentBrush, $"已设置为 {candidate}，点「应用」或「确定」后生效。");
    }

    private bool ValidateOverlayShortcut(RecordTarget target, HotkeyDefinition candidate, out string error)
    {
        error = string.Empty;

        if (candidate.Key == Key.Enter || candidate.Key == Key.Escape)
        {
            error = "Enter / Esc 是固定操作，请换一个。";
            return false;
        }

        if (candidate.Modifiers == ModifierKeys.Control &&
            candidate.Key is Key.Z or Key.S or Key.C or Key.O)
        {
            error = $"{candidate} 已被撤销 / 保存 / 复制 / 取字占用，请换一个。";
            return false;
        }

        if (candidate.Modifiers == ModifierKeys.None &&
            candidate.Key is Key.R or Key.O or Key.A or Key.P or Key.M or Key.T or Key.L)
        {
            error = $"{HotkeyDefinition.KeyName(candidate.Key)} 已被绘制工具占用，请换一个。";
            return false;
        }

        var otherText = target == RecordTarget.FullScreen
            ? _draft.WindowModeShortcut
            : _draft.FullScreenShortcut;

        if (HotkeyDefinition.TryParseAny(otherText, out var other) && other != null &&
            other.Key == candidate.Key && other.Modifiers == candidate.Modifiers)
        {
            error = $"{candidate} 已被另一个截图内快捷键占用，请换一个。";
            return false;
        }

        return true;
    }

    private void EndRecording(bool resumePrevious)
    {
        if (!_recording) return;

        var target = _recordTarget;
        _recording = false;
        _recordTarget = RecordTarget.None;

        RecordButton.Content = "修改";
        FullScreenRecordButton.Content = "修改";
        WindowModeRecordButton.Content = "修改";
        HotkeyBorder.BorderBrush = DefaultBorderBrush;
        FullScreenBorder.BorderBrush = DefaultBorderBrush;
        WindowModeBorder.BorderBrush = DefaultBorderBrush;

        // 只有用户主动放弃时才把旧热键装回去；录到一个新键后保持挂起，
        // 等「应用 / 确定」时再按草稿注册。
        if (resumePrevious && _hotkeySuspended)
        {
            _app.ResumeHotkey(out _);
            _hotkeySuspended = false;
        }

        RefreshHotkeyUi();
    }

    // ── 系统级设置 ────────────────────────────────────────────────

    private void AutoStartCheck_Click(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;

        _draftAutoStart = AutoStartCheck.IsChecked == true;
        RefreshAutoStartUi();
    }

    private void CompatCheck_Click(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;

        _draft.CompatibilityMode = CompatCheck.IsChecked == true;
        RefreshTriggerModeUi();
    }

    // ── 底部按钮 ──────────────────────────────────────────────────

    private void ApplyButton_Click(object sender, RoutedEventArgs e) => ApplyDraft();

    private void OkButton_Click(object sender, RoutedEventArgs e)
    {
        if (!ApplyDraft()) return;

        Hide();
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e) => CancelAndHide();

    private void ResetButton_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show("把所有设置恢复成默认值？\n（点「应用」或「确定」之后才会生效）",
                "恢复默认设置", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }

        if (_recording) EndRecording(resumePrevious: true);

        _draft = new AppSettings();
        _draftAutoStart = false;
        RefreshUi();
    }

    /// <summary>把草稿写回真实设置。返回 false 表示有项没应用成功（界面停在原地）。</summary>
    private bool ApplyDraft()
    {
        if (_recording) EndRecording(resumePrevious: false);

        var settings = _app.Settings;
        var hotkeyChanged = !string.Equals(_draft.Hotkey, settings.Hotkey, StringComparison.OrdinalIgnoreCase);

        if (hotkeyChanged)
        {
            if (!HotkeyDefinition.TryParseAny(_draft.Hotkey, out var parsed) || parsed == null)
            {
                MessageBox.Show("快捷键格式无法识别，请重新录一次。", "无法应用",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }

            if (!_app.TryApplyHotkey(parsed, out var error))
            {
                MessageBox.Show(error, "快捷键不可用", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }

            _hotkeySuspended = false;
        }
        else if (_hotkeySuspended)
        {
            // 录过键但又改回了原值：把原来那个装回去。
            _app.ResumeHotkey(out _);
            _hotkeySuspended = false;
        }

        if (_draft.CompatibilityMode != settings.CompatibilityMode)
        {
            _app.ApplyCompatibilityMode(_draft.CompatibilityMode, out _);
        }

        if (_draftAutoStart != AutoStart.IsEnabled())
        {
            var error = _app.ApplyAutoStart(_draftAutoStart);
            if (error != null)
            {
                MessageBox.Show(error, "无法设置开机启动", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        settings.DefaultSelectionMode = _draft.DefaultSelectionMode;
        settings.SnapWindowOnClick = _draft.SnapWindowOnClick;
        settings.SnapScreenEdge = _draft.SnapScreenEdge;
        settings.ShowMagnifier = _draft.ShowMagnifier;
        settings.AnnotationColor = _draft.AnnotationColor;
        settings.StrokeLevel = _draft.StrokeLevel;
        settings.FontLevel = _draft.FontLevel;
        settings.FilledShape = _draft.FilledShape;
        settings.SaveFormat = _draft.SaveFormat;
        settings.SaveFolder = _draft.SaveFolder;
        settings.FullScreenShortcut = _draft.FullScreenShortcut;
        settings.WindowModeShortcut = _draft.WindowModeShortcut;
        settings.CompatibilityMode = _draft.CompatibilityMode;

        SettingsStore.Save(settings);
        _draft = Clone(settings);

        AppLog.Write("设置已保存");
        return true;
    }

    private void CancelAndHide()
    {
        if (_recording) EndRecording(resumePrevious: true);

        if (_hotkeySuspended)
        {
            _app.ResumeHotkey(out _);
            _hotkeySuspended = false;
        }

        _draft = Clone(_app.Settings);
        RefreshUi();
        Hide();
    }

    // ── 其它 ──────────────────────────────────────────────────────

    private void BrowseButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "选择截图保存位置",
            InitialDirectory = _draft.SaveFolder
        };

        if (dialog.ShowDialog(this) != true) return;

        _draft.SaveFolder = dialog.FolderName;
        SaveFolderText.Text = dialog.FolderName;
    }

    private void CaptureButton_Click(object sender, RoutedEventArgs e)
    {
        if (_recording) EndRecording(resumePrevious: true);
        Hide();
        _app.StartCapture();
    }

    private void OpenPathButton_Click(object sender, RoutedEventArgs e)
    {
        var target = (sender as Button)?.Tag as string == "log" ? LogPathText.Text : ConfigPathText.Text;

        try
        {
            if (File.Exists(target))
            {
                // 选中文件而不是直接按扩展名打开，避免把 json 交给不明程序。
                Process.Start("explorer.exe", $"/select,\"{target}\"");
                return;
            }

            var folder = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder))
            {
                Process.Start("explorer.exe", $"\"{folder}\"");
                return;
            }

            MessageBox.Show("还没有生成这个文件。", "打不开", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show("打开失败：" + ex.Message, "截图助手", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_recording) EndRecording(resumePrevious: true);

        if (AllowClose) return;

        // 关窗口 = 取消未应用的改动，保持"对话框"语义。
        if (_hotkeySuspended)
        {
            _app.ResumeHotkey(out _);
            _hotkeySuspended = false;
        }

        e.Cancel = true;
        Hide();
    }

    private static AppSettings Clone(AppSettings source) =>
        JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(source)) ?? new AppSettings();
}
