using Microsoft.Win32;
using System.Diagnostics;
using System.Text.Json;

namespace CodexUsageMonitor;

internal sealed record InstallResult(bool Success, string Executable, bool Autostart, double[] AlertThresholds, string Message);

internal static class Installer
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "CodexUsageMonitor";

    public static async Task<InstallResult> InstallAsync(bool autostart, double[]? thresholds)
    {
        AppPaths.EnsureDataDirectories();
        var source = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot locate the running executable.");
        var target = AppPaths.StableExePath;
        var normalizedThresholds = (thresholds is { Length: > 0 } ? thresholds : [20d, 5d])
            .Where(x => x is > 0 and < 100).Distinct().OrderByDescending(x => x).ToArray();
        if (normalizedThresholds.Length == 0) normalizedThresholds = [20d, 5d];

        if (!Path.GetFullPath(source).Equals(Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
        {
            await TrayController.SendAsync("shutdown", 500);
            await Task.Delay(400);
            File.Copy(source, target, true);
        }

        SetAutostart(autostart);
        var existing = MonitorConfigStore.Load();
        MonitorConfigStore.Save(existing with { Autostart = autostart, AlertThresholds = normalizedThresholds });
        Process.Start(new ProcessStartInfo(target, "--tray") { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden });
        return new InstallResult(true, target, autostart, normalizedThresholds, "Monitor installed for the current Windows user.");
    }

    public static void SetAutostart(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey, true);
        if (enabled) key.SetValue(RunValue, $"\"{AppPaths.StableExePath}\" --tray", RegistryValueKind.String);
        else key.DeleteValue(RunValue, false);
        var config = MonitorConfigStore.Load();
        MonitorConfigStore.Save(config with { Autostart = enabled });
    }

    public static bool IsAutostartEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, false);
        return key?.GetValue(RunValue) is string;
    }

    public static async Task<int> UninstallAsync()
    {
        await TrayController.SendAsync("shutdown", 500);
        await Task.Delay(500);
        SetAutostart(false);
        var current = Environment.ProcessPath;
        try
        {
            if (File.Exists(AppPaths.StableExePath) && !Path.GetFullPath(AppPaths.StableExePath).Equals(Path.GetFullPath(current ?? ""), StringComparison.OrdinalIgnoreCase))
                File.Delete(AppPaths.StableExePath);
            var data = AppPaths.DataDirectory;
            if (Directory.Exists(data) && !Path.GetFullPath(current ?? "").StartsWith(Path.GetFullPath(data), StringComparison.OrdinalIgnoreCase))
                Directory.Delete(data, true);
            Console.WriteLine(JsonSerializer.Serialize(new { success = true, removed = data }));
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(JsonSerializer.Serialize(new { success = false, error = ex.Message }));
            return 1;
        }
    }
}
