using System;
using Microsoft.Win32;

namespace WeChatSnip;

/// <summary>
/// 开机自启动：写入 / 删除当前用户注册表的 Run 键。
/// 程序按普通权限运行（manifest 未声明 requireAdministrator），HKCU Run 键即可，无需管理员。
/// </summary>
public static class AutoStart
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "WeChatSnip";

    /// <summary>启动项是否存在（不校验路径是否仍然有效，路径漂移由 RepairPathIfNeeded 处理）。</summary>
    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
            return key?.GetValue(ValueName) is string value && !string.IsNullOrWhiteSpace(value);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>写入/更新/删除启动项。返回 null 表示成功（状态已达成），否则为失败原因。</summary>
    public static string? SetEnabled(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (key == null) return "无法打开注册表的启动项。";

            if (!enabled)
            {
                // 值本来就不存在也算成功（目标状态已达成）。
                key.DeleteValue(ValueName, throwOnMissingValue: false);
                AppLog.Write("已关闭开机自启动");
                return null;
            }

            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return "无法定位程序自身路径。";

            key.SetValue(ValueName, "\"" + exe + "\"", RegistryValueKind.String);
            AppLog.Write("已开启开机自启动: " + exe);
            return null;
        }
        catch (Exception ex)
        {
            AppLog.Write("设置开机自启动失败: " + ex);
            return "写入注册表失败：" + ex.Message;
        }
    }

    /// <summary>
    /// 启动时调用：如果之前开启过但程序换了安装位置，自动把路径改成本次运行的 exe，
    /// 避免登录时 Windows 还去启动旧位置（或已删除）的程序。
    /// </summary>
    public static void RepairPathIfNeeded()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return;

            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key == null) return;

            if (key.GetValue(ValueName) is string value && value.Trim('"') != exe)
            {
                key.SetValue(ValueName, "\"" + exe + "\"", RegistryValueKind.String);
                AppLog.Write("开机自启动路径已更新: " + exe);
            }
        }
        catch
        {
            // 修正失败不影响正常启动。
        }
    }
}
