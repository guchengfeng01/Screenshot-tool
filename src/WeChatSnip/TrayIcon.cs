using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using WeChatSnip.Interop;
using WeChatSnip.Overlay;

namespace WeChatSnip;

public sealed class TrayIcon : IDisposable
{
    private readonly App _app;
    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _menu;
    private readonly ToolStripMenuItem _captureItem;
    private IntPtr _iconHandle;
    private Icon? _loadedIcon;
    private bool _disposed;

    public TrayIcon(App app)
    {
        _app = app;

        _captureItem = new ToolStripMenuItem("截图  " + app.Settings.Hotkey);
        _captureItem.Click += (_, _) => _app.StartCapture();

        var settingsItem = new ToolStripMenuItem("设置");
        settingsItem.Click += (_, _) => _app.ShowSettings();

        // 贴图列表：数量、显隐状态和批量操作都在打开时现算，不用到处同步。
        var pinItem = new ToolStripMenuItem("贴图");
        pinItem.DropDownOpening += (_, _) => RebuildPinMenu(pinItem);

        var libraryItem = new ToolStripMenuItem("截图历史");
        libraryItem.Click += (_, _) => _app.ShowLibrary();

        var exitItem = new ToolStripMenuItem("退出");
        exitItem.Click += (_, _) => _app.ExitApp();

        _menu = new ContextMenuStrip();
        _menu.Items.Add(_captureItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(libraryItem);
        _menu.Items.Add(pinItem);
        _menu.Items.Add(settingsItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(exitItem);

        _notifyIcon = new NotifyIcon
        {
            Text = "截图助手 v" + AppInfo.Version + " · " + app.Settings.Hotkey,
            Icon = CreateIcon(),
            ContextMenuStrip = _menu,
            Visible = true
        };

        _notifyIcon.DoubleClick += (_, _) => _app.ShowSettings();
    }

    public void UpdateHotkey(string hotkey)
    {
        _captureItem.Text = "截图  " + hotkey;
        _notifyIcon.Text = "截图助手 v" + AppInfo.Version + " · " + hotkey;
    }

    /// <summary>
    /// 贴图子菜单：每次展开时重建，保证数量和显隐状态是最新的。
    /// </summary>
    private static void RebuildPinMenu(ToolStripMenuItem menu)
    {
        menu.DropDownItems.Clear();
        menu.Text = PinManager.Describe();

        if (PinManager.Count == 0)
        {
            menu.DropDownItems.Add(new ToolStripMenuItem("暂无贴图") { Enabled = false });
            return;
        }

        var toggleItem = new ToolStripMenuItem(
            PinManager.AnyVisible ? "隐藏全部 (Ctrl+Alt+H)" : "显示全部 (Ctrl+Alt+H)");
        toggleItem.Click += (_, _) => PinManager.ToggleVisibility();
        menu.DropDownItems.Add(toggleItem);

        var closeAllItem = new ToolStripMenuItem("关闭全部贴图");
        closeAllItem.Click += (_, _) => PinManager.CloseAll();
        menu.DropDownItems.Add(closeAllItem);

        menu.DropDownItems.Add(new ToolStripSeparator());

        var index = 1;
        foreach (var pin in PinManager.All)
        {
            var target = pin;
            var label = $"{index}. {target.DisplayTitle}" + (target.IsVisible ? string.Empty : "（已隐藏）");
            var item = new ToolStripMenuItem(label);
            item.Click += (_, _) => target.TogglePinned();
            menu.DropDownItems.Add(item);
            index++;
        }
    }

    public void ShowBalloon(string title, string text)
    {
        try
        {
            _notifyIcon.BalloonTipTitle = title;
            _notifyIcon.BalloonTipText = text;
            _notifyIcon.BalloonTipIcon = ToolTipIcon.Warning;
            _notifyIcon.ShowBalloonTip(4000);
        }
        catch
        {
            // 系统关闭气泡通知时忽略。
        }
    }

    private Icon CreateIcon()
    {
        try
        {
            var resource = System.Windows.Application.GetResourceStream(
                new Uri("pack://application:,,,/Assets/app.ico"));
            if (resource?.Stream != null)
            {
                using var stream = resource.Stream;
                var icon = new Icon(stream, new Size(32, 32));
                _loadedIcon = icon;
                return icon;
            }
        }
        catch
        {
            // 资源图标加载失败时使用备用绘制图标。
        }

        try
        {
            var executable = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(executable))
            {
                var icon = Icon.ExtractAssociatedIcon(executable);
                if (icon != null)
                {
                    _loadedIcon = icon;
                    return icon;
                }
            }
        }
        catch
        {
            // 忽略，继续使用绘制图标。
        }

        using var bitmap = new Bitmap(32, 32);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.Clear(Color.Transparent);

            using var blue = new SolidBrush(Color.FromArgb(30, 159, 255));
            using var pen = new Pen(Color.FromArgb(30, 159, 255), 2.4f);
            using var whitePen = new Pen(Color.White, 1.6f);

            graphics.FillRectangle(blue, 11, 3, 10, 7);
            graphics.DrawRectangle(pen, 5, 8, 22, 18);
            graphics.DrawLine(whitePen, 10, 17, 22, 17);
            graphics.DrawLine(whitePen, 16, 11, 16, 23);
        }

        _iconHandle = bitmap.GetHicon();
        return Icon.FromHandle(_iconHandle);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _menu.Dispose();
        }
        catch
        {
            // 退出阶段忽略托盘清理异常。
        }

        if (_loadedIcon != null)
        {
            _loadedIcon.Dispose();
            _loadedIcon = null;
        }

        if (_iconHandle != IntPtr.Zero)
        {
            NativeMethods.DestroyIcon(_iconHandle);
            _iconHandle = IntPtr.Zero;
        }
    }
}
