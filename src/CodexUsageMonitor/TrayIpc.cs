using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace CodexUsageMonitor;

internal sealed record PipeResponse(bool Ok, string? Url = null, string? Message = null, bool? WindowVisible = null);

internal sealed class TrayIpcServer : IDisposable
{
    private readonly Func<Task> _openWindow;
    private readonly Func<Task> _scan;
    private readonly Action _shutdown;
    private readonly Func<bool> _isWindowVisible;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;

    public TrayIpcServer(Func<Task> openWindow, Func<Task> scan, Action shutdown, Func<bool> isWindowVisible)
    {
        _openWindow = openWindow;
        _scan = scan;
        _shutdown = shutdown;
        _isWindowVisible = isWindowVisible;
        _loop = Task.Run(ListenAsync);
    }

    private async Task ListenAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(AppPaths.PipeName, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                await pipe.WaitForConnectionAsync(_stop.Token);
                using var reader = new StreamReader(pipe, Encoding.UTF8, false, 4096, true);
                using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, true) { AutoFlush = true };
                var command = await reader.ReadLineAsync(_stop.Token) ?? "status";
                PipeResponse response;
                var shutdown = false;
                switch (command)
                {
                    case "open": await _openWindow(); response = new PipeResponse(true, Message: "window_opened", WindowVisible: true); break;
                    case "scan": await _scan(); response = new PipeResponse(true, Message: "scan_complete"); break;
                    case "shutdown": response = new PipeResponse(true, Message: "shutting_down"); shutdown = true; break;
                    default: response = new PipeResponse(true, Message: "running", WindowVisible: _isWindowVisible()); break;
                }
                await writer.WriteLineAsync(JsonSerializer.Serialize(response, JsonDefaults.Compact));
                if (shutdown) _shutdown();
            }
            catch (OperationCanceledException) { break; }
            catch (IOException) when (_stop.IsCancellationRequested) { break; }
            catch { await Task.Delay(200); }
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _stop.Dispose();
    }
}

internal static class TrayController
{
    public static async Task<PipeResponse?> SendAsync(string command, int timeoutMs = 1200)
    {
        try
        {
            await using var pipe = new NamedPipeClientStream(".", AppPaths.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            using var cts = new CancellationTokenSource(timeoutMs);
            await pipe.ConnectAsync(cts.Token);
            using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, true) { AutoFlush = true };
            using var reader = new StreamReader(pipe, Encoding.UTF8, false, 4096, true);
            await writer.WriteLineAsync(command);
            var line = await reader.ReadLineAsync(cts.Token);
            return line is null ? null : JsonSerializer.Deserialize<PipeResponse>(line, JsonDefaults.Compact);
        }
        catch { return null; }
    }

    public static async Task<PipeResponse> EnsureRunningAsync(bool openWindow)
    {
        var existing = await SendAsync(openWindow ? "open" : "status");
        if (existing is not null && existing.Url is null)
        {
            return existing;
        }

        if (existing?.Url is not null)
        {
            await SendAsync("shutdown", 1000);
            await Task.Delay(700);
        }

        var executable = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(executable) && File.Exists(AppPaths.StableExePath)) executable = AppPaths.StableExePath;
        if (string.IsNullOrWhiteSpace(executable)) return new PipeResponse(false, Message: "Cannot locate executable.");
        Process.Start(new ProcessStartInfo(executable, openWindow ? "--app" : "--tray") { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden });
        for (var i = 0; i < 30; i++)
        {
            await Task.Delay(100);
            var response = await SendAsync(openWindow ? "open" : "status", 500);
            if (response is null) continue;
            return response;
        }
        return new PipeResponse(false, Message: "Desktop process did not become ready.");
    }
}
