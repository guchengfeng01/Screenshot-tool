using System;
using System.IO;
using System.Text.Json;

namespace WeChatSnip.Settings;

public sealed class AppSettings
{
    public string Hotkey { get; set; } = "Ctrl+Alt+A";

    public string SaveFolder { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots");

    /// <summary>截图覆盖层里「全屏」的快捷键（选中当前显示器整屏）。</summary>
    public string FullScreenShortcut { get; set; } = "Ctrl+A";

    /// <summary>截图覆盖层里切到「窗口」选择方式的快捷键（悬停高亮 + 单击选中窗口）。</summary>
    public string WindowModeShortcut { get; set; } = "W";

    /// <summary>
    /// 兼容模式：只注册系统热键，不用低级键盘钩子收住组合的“松开”事件。
    /// 个别环境（杀软拦截钩子等）可以打开它退回老行为。
    /// </summary>
    public bool CompatibilityMode { get; set; }

    /// <summary>配置结构版本，用于把旧版的 Alt+A 迁移到 Ctrl+Alt+A。</summary>
    public int HotkeySchemeVersion { get; set; }

    // ── 截图行为 ───────────────────────────────────────────────

    /// <summary>进入截图时的默认选择方式：free / window / fullscreen。</summary>
    public string DefaultSelectionMode { get; set; } = "free";

    /// <summary>单击（几乎不拖动）光标下的窗口就吸附它。</summary>
    public bool SnapWindowOnClick { get; set; } = true;

    /// <summary>单击屏幕边缘吸附整块屏幕。</summary>
    public bool SnapScreenEdge { get; set; } = true;

    /// <summary>截图时显示放大镜（像素网格 + RGB）。</summary>
    public bool ShowMagnifier { get; set; } = true;

    // ── 标注默认样式 ───────────────────────────────────────────

    /// <summary>新画标注的默认颜色，#RRGGBB。</summary>
    public string AnnotationColor { get; set; } = "#FA5151";

    /// <summary>默认粗细档位：0 细 / 1 中 / 2 粗。</summary>
    public int StrokeLevel { get; set; }

    /// <summary>文字和表情的默认字号档位：0 小 / 1 中 / 2 大。</summary>
    public int FontLevel { get; set; } = 1;

    /// <summary>矩形 / 圆形是否默认实心。</summary>
    public bool FilledShape { get; set; }

    // ── 保存 ──────────────────────────────────────────────────

    /// <summary>保存对话框的默认格式：png / jpg。</summary>
    public string SaveFormat { get; set; } = "png";

    // ── 工具栏 ────────────────────────────────────────────────

    /// <summary>不在工具栏上显示的按钮，逗号分隔（rect,arrow,...）。「完成 / 取消」始终显示。</summary>
    public string HiddenTools { get; set; } = string.Empty;
}

public static class SettingsStore
{
    /// <summary>当前配置结构版本。1 = 默认 Ctrl+Alt+A。</summary>
    private const int CurrentSchemeVersion = 1;

    private static string DirectoryPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WeChatSnip");

    private static string FilePath => Path.Combine(DirectoryPath, "settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static AppSettings Load()
    {
        AppSettings? settings = null;

        try
        {
            if (File.Exists(FilePath))
            {
                var json = File.ReadAllText(FilePath);
                settings = JsonSerializer.Deserialize<AppSettings>(json);
            }
        }
        catch
        {
            // 配置损坏时回退到默认值，不阻断启动。
        }

        settings ??= new AppSettings();

        if (Migrate(settings)) Save(settings);

        return settings;
    }

    public static void Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(DirectoryPath);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(settings, JsonOptions));
        }
        catch
        {
            // 配置写失败不影响当前会话。
        }
    }

    /// <summary>返回 true 表示配置被改过，需要写回。</summary>
    private static bool Migrate(AppSettings settings)
    {
        if (settings.HotkeySchemeVersion >= CurrentSchemeVersion) return false;

        // 旧版默认值是 Alt+A。Alt 组合会让前台程序以为用户要进菜单模式，
        // 从而把右键菜单 / 下拉框 / tooltip 关掉，截图就抓不到弹窗。
        // 迁移到 Ctrl+Alt+A（和 QQ 截图同款），配合低级键盘钩子不再打断弹窗。
        if (string.Equals(settings.Hotkey, "Alt+A", StringComparison.OrdinalIgnoreCase))
        {
            settings.Hotkey = "Ctrl+Alt+A";
        }

        settings.HotkeySchemeVersion = CurrentSchemeVersion;
        return true;
    }
}
