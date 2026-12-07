using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Input;
using WeChatSnip.Settings;

namespace WeChatSnip.Interop;

/// <summary>
/// 低级键盘钩子。
///
/// 为什么需要它（结论来自 .tmp/altprobe 的实测，日志见该目录下 key-*.txt）：
///   - 带 Alt 的组合键之所以会把前台的右键菜单 / 下拉框 / tooltip 弄消失，根因是
///     前台窗口收到了 Alt 的“按下”。实测：按下 Alt 后约 15ms 菜单就关了。
///   - 只吞“松开”事件没用（menu.Visible 依然是 False）。
///   - 吞掉 Alt 的“按下”能保住弹窗（menu.Visible = True），
///     但代价是 RegisterHotKey 不再触发——系统是拿它收到的按键事件流来判定修饰键状态的。
///
/// 所以本类自己负责识别热键，并：
///   1. 在“本热键的另一个修饰键已经按住”时，吞掉 Alt 的按下（以及它的松开）；
///   2. 一旦凑齐修饰键 + 触发键，就通知 App 截图，并吞掉触发键的按下/松开；
///   3. 如果用户按的其实是别的组合（比如 Photoshop 的 Ctrl+Alt+Z），
///      就把之前吞掉的修饰键按原顺序补发回去，再把当前这个事件也补发一遍，
///      并吞掉原始事件——这样前台程序看到的事件顺序才是对的。
///
/// 安全边界：
///   - 单独按 Alt、Alt+Tab、Alt+鼠标点击这些日常操作完全不受影响，
///     因为只有在“另一个热键修饰键已按住”时才会介入。
///   - 触发器只在热键带 Alt 且至少有两个修饰键时才启用，否则一律不拦截，退回系统热键。
///   - 前台窗口属于本进程时一律不拦截，免得设置窗口里的录键器收不到按键。
///   - 自己补发的事件带 dwExtraInfo 标记，不会被二次处理。
/// </summary>
internal sealed class KeyboardHook : IDisposable
{
    /// <summary>钩子识别到热键后发给 App 的自定义消息（WM_APP + 1）。</summary>
    public const uint TriggerMessage = 0x8001;

    /// <summary>发给钩子线程、要求重装钩子的自定义消息（WM_APP + 2）。</summary>
    private const uint ReloadMessage = 0x8002;

    /// <summary>状态最长存活时间；超时就丢弃，避免很久以后才补发、变成一次莫名其妙的 Alt 敲击。</summary>
    private const int StateTimeoutMs = 1200;

    /// <summary>补发事件的身份标记，写进 dwExtraInfo。</summary>
    private static readonly IntPtr OwnInjectionMark = (IntPtr)0x57534E50;

    private readonly object _gate = new();
    private readonly ManualResetEventSlim _started = new(false);

    // 被吞掉“按下”的修饰键；它们的“松开”也要一起吞，保证前后一致。
    private readonly HashSet<uint> _suppressedMods = new();

    // 已经确认触发热键，还等着收尾的“松开”事件。
    private readonly HashSet<uint> _pendingUps = new();

    private HotkeyDefinition? _hotkey;
    private IntPtr _notifyWindow;
    private uint _triggerVk;
    private uint[][] _modGroups = Array.Empty<uint[]>();

    /// <summary>是否由钩子负责触发热键（热键含 Alt 且至少两个修饰键）。</summary>
    private volatile bool _handlesTrigger;

    private bool _armed;
    private long _stateAt;
    private uint _ownProcessId;

    private NativeMethods.LowLevelKeyboardProc? _proc;
    private Thread? _thread;
    private uint _threadId;
    private IntPtr _hook = IntPtr.Zero;
    private int _installError;
    private volatile bool _stopping;

    public bool IsActive => _hook != IntPtr.Zero;

    public int InstallError => _installError;

    /// <summary>当前是否由钩子负责触发热键。false 表示走 RegisterHotKey。</summary>
    public bool HandlesTrigger => _handlesTrigger;

    /// <summary>启动钩子线程。返回 false 表示装不上（例如被杀软拦截）。</summary>
    public bool Start()
    {
        if (_thread != null) return IsActive;

        _thread = new Thread(HookLoop)
        {
            IsBackground = true,
            Name = "WeChatSnip.KeyboardHook"
        };
        _thread.Start();

        _started.Wait(TimeSpan.FromSeconds(3));
        return IsActive;
    }

    /// <summary>
    /// 设置当前热键。<paramref name="notifyWindow"/> 是接收 <see cref="TriggerMessage"/> 的窗口句柄。
    /// 传 null 表示暂停拦截（例如正在设置窗口里录制新快捷键）。
    /// </summary>
    public void SetHotkey(HotkeyDefinition? hotkey, IntPtr notifyWindow)
    {
        lock (_gate)
        {
            _hotkey = hotkey;
            _notifyWindow = notifyWindow;
            _triggerVk = hotkey == null ? 0u : (uint)hotkey.VirtualKey;
            _modGroups = hotkey == null ? Array.Empty<uint[]>() : BuildModifierGroups(hotkey.Modifiers);

            // 只有一个修饰键（例如 Alt+A）时没法区分“Alt 单击”和“Alt+热键”，
            // 强行介入会破坏单独的 Alt 操作，所以这种情况不接管，退回系统热键。
            _handlesTrigger = hotkey != null
                              && (hotkey.Modifiers & ModifierKeys.Alt) != 0
                              && _modGroups.Length >= 2;

            ResetState();
        }
    }

    /// <summary>
    /// 让钩子线程重装钩子。
    /// Windows 会在几种情况下静默摘掉低级钩子：回调超时（LowLevelHooksTimeout）、
    /// 休眠唤醒、切换用户会话。摘掉之后 <see cref="IsActive"/> 仍是 true（句柄还在），
    /// 程序自己发现不了——所以要在"收到系统热键"这种信号出现时主动重装。
    /// </summary>
    public void Restart()
    {
        if (_threadId == 0) return;
        NativeMethods.PostThreadMessage(_threadId, ReloadMessage, IntPtr.Zero, IntPtr.Zero);
    }

    private void HookLoop()
    {
        try
        {
            _ownProcessId = NativeMethods.GetCurrentProcessId();
            _threadId = NativeMethods.GetCurrentThreadId();
            _proc = HookProc;   // 必须保存到字段，否则委托被 GC 回收后钩子会失效
            _hook = NativeMethods.SetWindowsHookEx(
                NativeMethods.WH_KEYBOARD_LL, _proc, NativeMethods.GetModuleHandle(null), 0);

            if (_hook == IntPtr.Zero)
            {
                _installError = Marshal.GetLastWin32Error();
                AppLog.Write("低级键盘钩子安装失败 code=" + _installError);
            }
            else
            {
                AppLog.Write("低级键盘钩子已安装");
            }

            _started.Set();

            if (_hook == IntPtr.Zero) return;

            // 低级钩子要求安装线程自己跑消息循环，否则系统会判定钩子超时并把它摘掉。
            while (!_stopping && NativeMethods.GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                if (msg.message == ReloadMessage)
                {
                    Reload();
                    continue;
                }

                NativeMethods.TranslateMessage(ref msg);
                NativeMethods.DispatchMessage(ref msg);
            }
        }
        catch (Exception ex)
        {
            AppLog.Write("键盘钩子线程异常: " + ex);
            _started.Set();
        }
        finally
        {
            if (_hook != IntPtr.Zero)
            {
                NativeMethods.UnhookWindowsHookEx(_hook);
                _hook = IntPtr.Zero;
            }
        }
    }

    /// <summary>卸掉再装上，等价于"重新注册钩子"。只在钩子线程上调用。</summary>
    private void Reload()
    {
        try
        {
            if (_hook != IntPtr.Zero)
            {
                NativeMethods.UnhookWindowsHookEx(_hook);
                _hook = IntPtr.Zero;
            }

            _proc ??= HookProc;
            _hook = NativeMethods.SetWindowsHookEx(
                NativeMethods.WH_KEYBOARD_LL, _proc, NativeMethods.GetModuleHandle(null), 0);

            if (_hook == IntPtr.Zero)
            {
                _installError = Marshal.GetLastWin32Error();
                AppLog.Write("键盘钩子重装失败 code=" + _installError);
            }
            else
            {
                AppLog.Write("键盘钩子已重装");
            }
        }
        catch (Exception ex)
        {
            AppLog.Write("键盘钩子重装异常: " + ex.Message);
        }
    }

    private IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode < 0) return NativeMethods.CallNextHookEx(_hook, nCode, wParam, lParam);

        var info = Marshal.PtrToStructure<NativeMethods.KBDLLHOOKSTRUCT>(lParam);

        // 自己补发出去的注入事件不再处理，否则会无限套娃。
        if (info.dwExtraInfo == OwnInjectionMark)
        {
            return NativeMethods.CallNextHookEx(_hook, nCode, wParam, lParam);
        }

        if (!_handlesTrigger) return NativeMethods.CallNextHookEx(_hook, nCode, wParam, lParam);

        // 前台窗口属于本进程时不拦截（设置窗口、托盘菜单、截图层都是自己的窗口）。
        if (IsForegroundOwnProcess())
        {
            return NativeMethods.CallNextHookEx(_hook, nCode, wParam, lParam);
        }

        var message = unchecked((uint)wParam.ToInt64());
        var isUp = message == NativeMethods.WM_KEYUP || message == NativeMethods.WM_SYSKEYUP;

        bool swallow;
        lock (_gate)
        {
            swallow = Process(info.vkCode, isUp);
        }

        return swallow ? new IntPtr(1) : NativeMethods.CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    /// <summary>返回 true 表示吞掉这个事件。调用方必须持有 <see cref="_gate"/>。</summary>
    private bool Process(uint vk, bool isUp)
    {
        ExpireState();

        if (_armed)
        {
            if (isUp && _pendingUps.Remove(vk))
            {
                _stateAt = Environment.TickCount64;
                if (_pendingUps.Count == 0) ResetState();
                return true;
            }

            return false;
        }

        var groupIndex = FindModifierGroup(vk);

        if (groupIndex >= 0)
        {
            if (!isUp)
            {
                // 只有本热键的另一个修饰键已经按住时才吞。
                // 这样单独按 Alt、Alt+Tab、Alt+鼠标点击等日常操作完全不受影响。
                if (!AnyOtherGroupDown(groupIndex)) return false;

                _suppressedMods.Add(vk);
                _stateAt = Environment.TickCount64;
                return true;
            }

            if (_suppressedMods.Remove(vk))
            {
                _stateAt = Environment.TickCount64;
                return true;
            }

            return false;
        }

        if (!isUp && vk == _triggerVk)
        {
            if (!AllGroupsDown()) return false;

            // 触发键的“按下”不吞的话前台会收到一个孤零零的字母；
            // 但我们自己吞，不依赖 RegisterHotKey（Alt 按下被吞之后它已经认不出这个组合了）。
            _armed = true;
            _stateAt = Environment.TickCount64;
            _pendingUps.Clear();
            foreach (var mod in _suppressedMods) _pendingUps.Add(mod);
            _pendingUps.Add(_triggerVk);
            _suppressedMods.Clear();

            if (_notifyWindow != IntPtr.Zero)
            {
                NativeMethods.PostMessage(_notifyWindow, TriggerMessage, IntPtr.Zero, IntPtr.Zero);
            }

            return true;
        }

        // 组合没凑成，用户按的是别的键 → 把吞掉的修饰键原样补回去。
        if (_suppressedMods.Count > 0)
        {
            GiveBack(vk, isUp);
            return true;
        }

        return false;
    }

    /// <summary>
    /// 先补发被吞掉的修饰键按下，再补发当前事件，顺序才和用户真实操作一致。
    /// 原始事件由调用方吞掉，避免前台收到重复的按键。
    /// </summary>
    private void GiveBack(uint vk, bool isUp)
    {
        var inputs = new List<NativeMethods.INPUT>(_suppressedMods.Count + 1);

        foreach (var mod in _suppressedMods) inputs.Add(KeyInput(mod, false));
        inputs.Add(KeyInput(vk, isUp));

        ResetState();

        NativeMethods.SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<NativeMethods.INPUT>());
    }

    private void ExpireState()
    {
        if (_stateAt == 0) return;
        if (Environment.TickCount64 - _stateAt <= StateTimeoutMs) return;

        ResetState();
    }

    private void ResetState()
    {
        _suppressedMods.Clear();
        _pendingUps.Clear();
        _armed = false;
        _stateAt = 0;
    }

    private int FindModifierGroup(uint vk)
    {
        for (var i = 0; i < _modGroups.Length; i++)
        {
            foreach (var candidate in _modGroups[i])
            {
                if (candidate == vk) return i;
            }
        }

        return -1;
    }

    private bool AnyOtherGroupDown(int excludeIndex)
    {
        for (var i = 0; i < _modGroups.Length; i++)
        {
            if (i == excludeIndex) continue;
            if (IsGroupDown(_modGroups[i])) return true;
        }

        return false;
    }

    private bool AllGroupsDown()
    {
        foreach (var group in _modGroups)
        {
            if (!IsGroupDown(group)) return false;
        }

        return true;
    }

    private static bool IsGroupDown(uint[] group)
    {
        foreach (var vk in group)
        {
            if ((NativeMethods.GetAsyncKeyState((int)vk) & 0x8000) != 0) return true;
        }

        return false;
    }

    private static uint[][] BuildModifierGroups(ModifierKeys modifiers)
    {
        var groups = new List<uint[]>();

        if ((modifiers & ModifierKeys.Control) != 0)
        {
            groups.Add(new[]
            {
                (uint)NativeMethods.VK_CONTROL,
                (uint)NativeMethods.VK_LCONTROL,
                (uint)NativeMethods.VK_RCONTROL
            });
        }

        if ((modifiers & ModifierKeys.Alt) != 0)
        {
            groups.Add(new[]
            {
                (uint)NativeMethods.VK_MENU,
                (uint)NativeMethods.VK_LMENU,
                (uint)NativeMethods.VK_RMENU
            });
        }

        if ((modifiers & ModifierKeys.Shift) != 0)
        {
            groups.Add(new[]
            {
                (uint)NativeMethods.VK_SHIFT,
                (uint)NativeMethods.VK_LSHIFT,
                (uint)NativeMethods.VK_RSHIFT
            });
        }

        if ((modifiers & ModifierKeys.Windows) != 0)
        {
            groups.Add(new[]
            {
                (uint)NativeMethods.VK_LWIN,
                (uint)NativeMethods.VK_RWIN
            });
        }

        return groups.ToArray();
    }

    private static NativeMethods.INPUT KeyInput(uint vk, bool isUp) => new()
    {
        type = NativeMethods.INPUT_KEYBOARD,
        u = new NativeMethods.INPUTUNION
        {
            ki = new NativeMethods.KEYBDINPUT
            {
                wVk = (ushort)vk,
                wScan = 0,
                dwFlags = isUp ? NativeMethods.KEYEVENTF_KEYUP : 0u,
                time = 0,
                dwExtraInfo = OwnInjectionMark
            }
        }
    };

    private bool IsForegroundOwnProcess()
    {
        var hwnd = NativeMethods.GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return false;

        NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
        return pid == _ownProcessId;
    }

    public void Stop()
    {
        var thread = _thread;
        if (thread == null) return;

        _stopping = true;

        if (_threadId != 0)
        {
            NativeMethods.PostThreadMessage(_threadId, NativeMethods.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        }

        try
        {
            thread.Join(TimeSpan.FromSeconds(1));
        }
        catch
        {
            // 退出阶段忽略。
        }

        _thread = null;
        _proc = null;
    }

    public void Dispose() => Stop();
}
