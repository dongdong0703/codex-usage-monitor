using System.Text.Json;

namespace CodexUsageMonitor;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            var command = args.FirstOrDefault()?.ToLowerInvariant() ?? "--app";
            return command switch
            {
                "--mcp" => new McpServer().RunAsync(Console.OpenStandardInput(), Console.OpenStandardOutput()).GetAwaiter().GetResult(),
                "--app" => RunDesktop(true),
                "--tray" => RunDesktop(false),
                "--diagnose" => RunDiagnoseAsync().GetAwaiter().GetResult(),
                "--self-test" => SelfTests.RunAsync().GetAwaiter().GetResult(),
                "--uninstall" => Installer.UninstallAsync().GetAwaiter().GetResult(),
                _ => ShowUsage(command)
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(JsonSerializer.Serialize(new { error = ex.Message, type = ex.GetType().Name }));
            return 1;
        }
    }

    private static int RunDesktop(bool showWindow)
    {
        var existing = TrayController.SendAsync(showWindow ? "open" : "status", 800).GetAwaiter().GetResult();
        if (existing is not null && existing.Url is null) return 0;
        if (existing?.Url is not null)
        {
            TrayController.SendAsync("shutdown", 1000).GetAwaiter().GetResult();
            Thread.Sleep(700);
        }

        var application = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
        using var host = new DesktopHost(application, showWindow);
        if (!host.IsPrimary) return 0;
        return application.Run();
    }

    private static async Task<int> RunDiagnoseAsync()
    {
        var result = await new UsageService().DiagnoseAsync();
        Console.WriteLine(JsonSerializer.Serialize(result, JsonDefaults.Pretty));
        return result.IsHealthy ? 0 : 2;
    }

    private static int ShowUsage(string command)
    {
        Console.Error.WriteLine($"Unknown command: {command}");
        Console.Error.WriteLine("Usage: codex-usage-monitor.exe --app|--mcp|--tray|--diagnose|--self-test|--uninstall");
        return 64;
    }
}
