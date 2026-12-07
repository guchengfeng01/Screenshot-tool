using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using WeChatSnip.Capture;
using WeChatSnip.Interop;
using WeChatSnip.Library;
using WeChatSnip.Output;
using WeChatSnip.Overlay;
using WeChatSnip.Settings;
namespace WeChatSnip;

public partial class App : Application
{
    private const int HotkeyId = 0x57A1;

    /// <summary>贴图全部隐藏 / 显示的全局热键。固定 Ctrl+Alt+H，不和截图热键抢。</summary>
    private const int PinHotkeyId = 0x57A2;

    private Mutex? _mutex;
    private bool _ownsMutex;
    private HwndSource? _hotkeySource;
    private TrayIcon? _tray;
    private MainWindow? _main;
    private LibraryWindow? _library;
    private bool _registered;
    private bool _busy;
    private bool _exiting;
    private KeyboardHook? _keyboardHook;
    private string? _keyboardHookError;

    /// <summary>上次触发截图的时间戳，用于给"钩子 + 系统热键"双触发去重。</summary>
    private long _lastTriggerAt;

    public AppSettings Settings { get; private set; } = new();
    public HotkeyDefinition? CurrentHotkey { get; private set; }
    public string? HotkeyError { get; private set; }
    public bool IsExiting => _exiting;

    /// <summary>低级键盘钩子是否已安装。</summary>
    public bool IsHookActive => _keyboardHook?.IsActive == true;

    /// <summary>当前快捷键是否正被钩子保护（截图时不会打断其他软件的弹窗）。</summary>
    public bool IsShortcutProtected => _keyboardHook?.HandlesTrigger == true;

    /// <summary>
    /// 由设置界面切换开机自启动。返回 null 表示成功，否则为失败原因。
    /// </summary>
    public string? ApplyAutoStart(bool enabled) => AutoStart.SetEnabled(enabled);

    /// <summary>钩子安装失败时的原因，供设置界面显示。</summary>
    public string? KeyboardHookError => _keyboardHookError;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _mutex = new Mutex(true, @"Global\WeChatSnip.SingleInstance", out var createdNew);
        _ownsMutex = createdNew;
        if (!createdNew)
        {
            MessageBox.Show("截图助手已经在运行，请查看屏幕右下角的托盘图标。", "截图助手");
            Shutdown();
            return;
        }

        DispatcherUnhandledException += OnDispatcherUnhandledException;

        Settings = SettingsStore.Load();
        CaptureLibrary.Initialize();
        AppLog.Write("应用启动（托盘模式）");
        AutoStart.RepairPathIfNeeded();
        CreateHotkeyWindow();
        RegisterInitialHotkey();
        RegisterPinHotkey();

        _main = new MainWindow(this);
        _tray = new TrayIcon(this);
        StartKeyboardHook();
        _main.RefreshHotkeyUi();

        // 启动时静默驻留托盘，只有点托盘“设置”才显示设置窗口。
        if (!string.IsNullOrEmpty(HotkeyError))
        {
            AppLog.Write("快捷键不可用: " + HotkeyError);
            _tray.ShowBalloon("快捷键注册失败", HotkeyError!);
        }

        if (HasArgument(e.Args, "--settings"))
        {
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(ShowSettings));
        }
        else if (HasArgument(e.Args, "--library"))
        {
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(ShowLibrary));
        }
        else if (HasArgument(e.Args, "--capture"))
        {
            AppLog.Write("命令行触发截图");
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(StartCapture));
        }
    }

    private static bool HasArgument(string[] args, string expected)
    {
        foreach (var arg in args)
        {
            if (string.Equals(arg, expected, StringComparison.OrdinalIgnoreCase)) return true;
        }

        return false;
    }

    private void CreateHotkeyWindow()
    {
        var parameters = new HwndSourceParameters("WeChatSnip.HotkeyWindow")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0,
            ExtendedWindowStyle = NativeMethods.WS_EX_TOOLWINDOW
        };

        _hotkeySource = new HwndSource(parameters);
        _hotkeySource.AddHook(HotkeyWndProc);
    }

    /// <summary>
    /// 注册贴图显隐热键。失败不影响启动：托盘菜单的「贴图」子菜单是等价入口。
    /// </summary>
    private void RegisterPinHotkey()
    {
        if (_hotkeySource == null) return;

        var modifiers = ToWin32Modifiers(ModifierKeys.Control | ModifierKeys.Alt) | NativeMethods.MOD_NOREPEAT;
        var virtualKey = KeyInterop.VirtualKeyFromKey(Key.H);

        if (NativeMethods.RegisterHotKey(_hotkeySource.Handle, PinHotkeyId, modifiers, virtualKey))
        {
            AppLog.Write("注册贴图显隐热键成功: Ctrl+Alt+H");
            return;
        }

        var code = Marshal.GetLastWin32Error();
        AppLog.Write($"注册贴图显隐热键失败（错误码 {code}），改用托盘菜单操作贴图");
    }

    private void RegisterInitialHotkey()
    {
        if (!HotkeyDefinition.TryParse(Settings.Hotkey, out var hotkey) || hotkey == null)
        {
            // 兜底不用 Alt+A：Alt 组合会被前台程序当成“进入菜单模式”，从而关掉弹窗。
            hotkey = new HotkeyDefinition(ModifierKeys.Control | ModifierKeys.Alt, Key.A);
        }

        CurrentHotkey = hotkey;
        if (RegisterInternal(hotkey, out var error))
        {
            HotkeyError = null;
        }
        else
        {
            HotkeyError = error;
        }
    }

    /// <summary>
    /// 启动低级键盘钩子。装不上（杀软拦截等）时退回系统热键并记下原因。
    /// </summary>
    private bool StartKeyboardHook()
    {
        if (_keyboardHook != null) return true;
        if (Settings.CompatibilityMode) return false;

        var hook = new KeyboardHook();
        if (hook.Start())
        {
            _keyboardHook = hook;
            _keyboardHookError = null;
            SyncHookHotkey();
            return true;
        }

        hook.Dispose();

        _keyboardHookError = "低级键盘钩子安装失败（错误码 " + hook.InstallError +
                             "），可能被杀毒软件拦截，已改用系统热键。";
        AppLog.Write(_keyboardHookError);

        Settings.CompatibilityMode = true;
        SettingsStore.Save(Settings);
        _tray?.ShowBalloon("键盘钩子不可用", _keyboardHookError);
        return false;
    }

    /// <summary>
    /// 把当前热键同步给钩子。暂停注册（录键期间）时传 null，钩子就不拦截任何按键。
    /// </summary>
    private void SyncHookHotkey()
    {
        var hook = _keyboardHook;
        if (hook == null) return;

        var active = _registered && CurrentHotkey != null;
        hook.SetHotkey(active ? CurrentHotkey : null, _hotkeySource?.Handle ?? IntPtr.Zero);
    }

    /// <summary>
    /// 由设置界面切换兼容模式。返回 false 表示切换失败（钩子装不上）。
    /// </summary>
    public bool ApplyCompatibilityMode(bool enabled, out string error)
    {
        error = string.Empty;

        if (enabled)
        {
            _keyboardHook?.Dispose();
            _keyboardHook = null;
            _keyboardHookError = null;
            Settings.CompatibilityMode = true;
            SettingsStore.Save(Settings);
            AppLog.Write("已切换到系统热键模式（兼容模式）");
            return true;
        }

        Settings.CompatibilityMode = false;

        if (StartKeyboardHook())
        {
            SettingsStore.Save(Settings);
            AppLog.Write("已切换到键盘钩子模式");
            return true;
        }

        error = _keyboardHookError ?? "低级键盘钩子安装失败。";
        return false;
    }

    private IntPtr HotkeyWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // 休眠唤醒后低级钩子可能被系统摘掉，主动重装一次。
        if (msg == NativeMethods.WM_POWERBROADCAST)
        {
            _keyboardHook?.Restart();
            return IntPtr.Zero;
        }

        // 钩子识别到热键后发来的通知（Alt 的按下被钩子吞掉，RegisterHotKey 这时已经认不出组合了）。
        if (msg == KeyboardHook.TriggerMessage)
        {
            handled = true;
            TriggerCapture("键盘钩子");
            return IntPtr.Zero;
        }

        // 贴图批量显隐：不参与截图流程，注册失败也不影响主功能（托盘菜单同样能做）。
        if (msg == NativeMethods.WM_HOTKEY && wParam.ToInt32() == PinHotkeyId)
        {
            handled = true;

            if (PinManager.Count == 0)
            {
                _tray?.ShowBalloon("还没有贴图", "截图后点工具栏的“贴图”就能把截图钉在屏幕上。");
            }
            else
            {
                var visible = PinManager.ToggleVisibility();
                AppLog.Write(visible ? "贴图已全部显示" : "贴图已全部隐藏");
            }

            return IntPtr.Zero;
        }

        if (msg == NativeMethods.WM_HOTKEY && wParam.ToInt32() == HotkeyId)
        {
            handled = true;

            // 热键带 Alt 时本该由钩子接管（钩子吞掉 Alt 的按下，RegisterHotKey 就收不到这个组合）。
            // 这里反而收到了系统热键，说明钩子多半已经被系统摘掉了：
            // 顺手重装恢复“不打断其它软件弹窗”的保护，但这次截图照常进行，不让用户干等。
            if (_keyboardHook?.HandlesTrigger == true)
            {
                AppLog.Write("收到系统热键而非钩子触发，钩子可能已失效，正在重装");
                _keyboardHook.Restart();
            }

            TriggerCapture("系统热键");
        }

        return IntPtr.Zero;
    }

    /// <summary>
    /// 热键的统一入口。钩子和系统热键可能各响一次，300 ms 内只认一次。
    /// 以前是用“钩子接管就忽略系统热键”来去重——一旦钩子被系统摘掉，
    /// 系统热键也会被一起忽略，热键彻底失灵而且日志里什么都没有。
    /// </summary>
    private void TriggerCapture(string source)
    {
        var now = Environment.TickCount64;
        if (now - _lastTriggerAt < 300) return;

        _lastTriggerAt = now;
        AppLog.Write("触发热键（" + source + "）");
        StartCapture();
    }

    private static int ToWin32Modifiers(ModifierKeys modifiers)
    {
        var result = 0;
        if ((modifiers & ModifierKeys.Alt) != 0) result |= NativeMethods.MOD_ALT;
        if ((modifiers & ModifierKeys.Control) != 0) result |= NativeMethods.MOD_CONTROL;
        if ((modifiers & ModifierKeys.Shift) != 0) result |= NativeMethods.MOD_SHIFT;
        if ((modifiers & ModifierKeys.Windows) != 0) result |= NativeMethods.MOD_WIN;
        return result;
    }

    private bool RegisterInternal(HotkeyDefinition hotkey, out string error)
    {
        error = string.Empty;

        if (_hotkeySource == null)
        {
            error = "热键窗口尚未创建。";
            return false;
        }

        UnregisterInternal();

        var modifiers = ToWin32Modifiers(hotkey.Modifiers) | NativeMethods.MOD_NOREPEAT;
        if (!NativeMethods.RegisterHotKey(_hotkeySource.Handle, HotkeyId, modifiers, hotkey.VirtualKey))
        {
            var code = Marshal.GetLastWin32Error();
            error = code == 1409
                ? $"快捷键 {hotkey} 已被其他程序占用（最常见的是微信自己的 Alt+A）。请换一个组合键，或先在微信设置中关闭截图快捷键。"
                : $"注册快捷键 {hotkey} 失败（错误码 {code}）。";
            AppLog.Write("注册快捷键失败: " + hotkey + " code=" + code + " " + error);
            _registered = false;
            SyncHookHotkey();
            return false;
        }

        _registered = true;
        CurrentHotkey = hotkey;
        SyncHookHotkey();
        AppLog.Write("注册快捷键成功: " + hotkey);
        return true;
    }

    private void UnregisterInternal()
    {
        if (_registered && _hotkeySource != null)
        {
            NativeMethods.UnregisterHotKey(_hotkeySource.Handle, HotkeyId);
        }

        _registered = false;
        SyncHookHotkey();
    }

    public void SuspendHotkey() => UnregisterInternal();

    public bool ResumeHotkey(out string error)
    {
        if (CurrentHotkey == null)
        {
            error = "没有可用的快捷键。";
            return false;
        }

        var ok = RegisterInternal(CurrentHotkey, out error);
        HotkeyError = ok ? null : error;
        return ok;
    }

    public bool TryApplyHotkey(HotkeyDefinition hotkey, out string error)
    {
        var previous = CurrentHotkey;

        if (RegisterInternal(hotkey, out error))
        {
            Settings.Hotkey = hotkey.ToString();
            SettingsStore.Save(Settings);
            HotkeyError = null;
            _tray?.UpdateHotkey(Settings.Hotkey);
            return true;
        }

        if (previous != null)
        {
            RegisterInternal(previous, out _);
        }

        HotkeyError = error;
        return false;
    }

    public void StartCapture()
    {
        if (_exiting) return;

        // 标志位必须在同步路径上抢到：热键走 PostMessage、托盘走菜单点击，
        // 两者都可能在上一次流程真正开始（进入 await）之前再次进来。
        if (_busy) return;
        _busy = true;

        _ = CaptureFlowAsync();
    }

    private async Task CaptureFlowAsync()
    {
        var restoreMain = _main != null && _main.IsVisible;
        PinWindow? pin = null;
        var pinRect = new Int32Rect();
        try
        {
            AppLog.Write("截图开始");

            // 只有设置窗口真的显示着才需要等它消失。否则立即冻结——越早越好，
            // 这样热键组合里 Alt 的“松开”还没送到前台程序，弹窗/菜单就已经被抓下来了。
            if (restoreMain && _main != null)
            {
                _main.Hide();
                await WaitForMainHiddenAsync(_main);
            }

            var frozen = ScreenCapture.CaptureVirtualScreen(out var virtualBounds);
            var manager = new OverlayManager(frozen, virtualBounds, Settings);
            var result = await manager.ShowAsync();

            if (result != null)
            {
                // 每张截图都留一份历史，写文档时可以回头挑。
                CaptureLibrary.Add(result.Image);

                if (result.PinImage != null)
                {
                    pin = new PinWindow(result.PinImage);
                    pinRect = result.PinRect;
                    AppLog.Write("截图已转为贴图");
                }
                else
                {
                    if (result.CopyToClipboard) ClipboardHelper.Copy(result.Image);
                    if (!string.IsNullOrEmpty(result.SavePath)) ImageSaver.Save(result.Image, result.SavePath!);
                    AppLog.Write(result.SavePath != null ? "截图已保存: " + result.SavePath : "截图已复制到剪贴板");
                }
            }
            else
            {
                AppLog.Write("截图已取消");
            }
        }
        catch (Exception ex)
        {
            AppLog.Write("截图异常: " + ex);
            MessageBox.Show("截图失败：" + ex.Message, "截图助手",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _busy = false;

            if (pin != null)
            {
                // 贴图时不要让设置窗口压住贴图。
                if (_main != null) _main.Hide();
            }
            else if (restoreMain && _main != null && !_exiting)
            {
                _main.Show();
                _main.Activate();
            }

            if (pin != null && !_exiting)
            {
                pin.ShowAt(pinRect);
                pin.Activate();
            }
        }
    }

    /// <summary>
    /// 等设置窗口真正从画面里消失。隐藏本身是同步的，这里主要是让 DWM 把这一帧合成掉，
    /// 避免把还没消失的设置窗口截进截图。
    /// </summary>
    private static async Task WaitForMainHiddenAsync(Window main)
    {
        for (var i = 0; i < 20 && main.IsVisible; i++)
        {
            await Task.Delay(8);
        }

        NativeMethods.DwmFlush();
    }

    public void ShowSettings()
    {
        if (_main == null) return;
        if (_main.WindowState == WindowState.Minimized) _main.WindowState = WindowState.Normal;
        _main.Show();
        _main.Activate();
    }

    /// <summary>打开截图历史面板（单例，关掉只是隐藏）。</summary>
    public void ShowLibrary()
    {
        if (_library == null)
        {
            _library = new LibraryWindow();
        }

        if (_library.WindowState == WindowState.Minimized) _library.WindowState = WindowState.Normal;
        _library.Show();
        _library.Activate();
    }

    public void ExitApp()
    {
        if (_exiting) return;
        _exiting = true;

        UnregisterInternal();
        _keyboardHook?.Dispose();
        _keyboardHook = null;

        if (_tray != null)
        {
            _tray.Dispose();
            _tray = null;
        }

        if (_hotkeySource != null)
        {
            _hotkeySource.RemoveHook(HotkeyWndProc);
            _hotkeySource.Dispose();
            _hotkeySource = null;
        }

        if (_main != null)
        {
            _main.AllowClose = true;
            try
            {
                if (_main.IsLoaded) _main.Close();
            }
            catch
            {
                // 窗口从未显示或已关闭时忽略。
            }
        }

        if (_library != null)
        {
            _library.AllowClose = true;
            try
            {
                if (_library.IsLoaded) _library.Close();
            }
            catch
            {
                // 关闭历史面板的异常不影响退出。
            }
        }

        Shutdown();
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        AppLog.Write("未处理异常: " + e.Exception);
        MessageBox.Show(e.Exception.ToString(), "截图助手 - 未处理错误",
            MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        UnregisterInternal();
        _keyboardHook?.Dispose();
        _keyboardHook = null;
        _tray?.Dispose();
        _tray = null;
        _hotkeySource?.Dispose();
        _hotkeySource = null;

        if (_ownsMutex)
        {
            try
            {
                _mutex?.ReleaseMutex();
            }
            catch
            {
                // 忽略退出阶段的互斥量异常。
            }
        }

        _mutex?.Dispose();
        _mutex = null;

        base.OnExit(e);
    }
}
