using System.Reflection;

namespace WeChatSnip;

public static class AppInfo
{
    public static string Version { get; } = ReadVersion();

    private static string ReadVersion()
    {
        var version = typeof(AppInfo).Assembly.GetName().Version;
        if (version == null) return "1.1.1";

        return $"{version.Major}.{version.Minor}.{version.Build}";
    }
}
