namespace CodexUsageMonitor;

internal static class AppPaths
{
    public static string CodexHome => Environment.GetEnvironmentVariable("CODEX_HOME") is { Length: > 0 } value
        ? Path.GetFullPath(Environment.ExpandEnvironmentVariables(value))
        : Path.Combine(UserProfile, ".codex");

    public static string DataDirectory => Environment.GetEnvironmentVariable("CODEX_USAGE_DATA_DIR") is { Length: > 0 } value
        ? Path.GetFullPath(Environment.ExpandEnvironmentVariables(value))
        : Path.Combine(LocalAppData, "CodexUsageMonitor");

    private static string UserProfile => Environment.GetEnvironmentVariable("USERPROFILE") is { Length: > 0 } profile
        ? profile : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    private static string LocalAppData => Environment.GetEnvironmentVariable("LOCALAPPDATA") is { Length: > 0 } local
        ? local : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    public static string CachePath => Path.Combine(DataDirectory, "data", "usage-index.sqlite");
    public static string ConfigPath => Path.Combine(DataDirectory, "config.json");
    public static string ExportDirectory => Path.Combine(DataDirectory, "exports");
    public static string StableExePath => Path.Combine(DataDirectory, "codex-usage-monitor.exe");
    public const string PipeName = "codex-usage-monitor-v1";

    public static void EnsureDataDirectories()
    {
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(Path.GetDirectoryName(CachePath)!);
        Directory.CreateDirectory(ExportDirectory);
    }
}
