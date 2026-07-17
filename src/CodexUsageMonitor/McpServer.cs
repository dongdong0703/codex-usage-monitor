using System.Text;
using System.Text.Json;

namespace CodexUsageMonitor;

internal sealed class McpServer
{
    private readonly UsageService _service = new();

    public async Task<int> RunAsync(Stream input, Stream output, CancellationToken cancellationToken = default)
    {
        using var reader = new StreamReader(input, Encoding.UTF8, false, 64 * 1024, true);
        await using var writer = new StreamWriter(output, new UTF8Encoding(false), 64 * 1024, true) { AutoFlush = true };
        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            JsonElement? id = null;
            try
            {
                using var document = JsonDocument.Parse(line);
                var root = document.RootElement;
                if (root.TryGetProperty("id", out var requestId)) id = requestId.Clone();
                var method = root.GetProperty("method").GetString() ?? "";
                if (id is null) continue;
                object result = method switch
                {
                    "initialize" => Initialize(root),
                    "ping" => new { },
                    "tools/list" => new { tools = ToolDefinitions },
                    "tools/call" => await CallToolAsync(root, cancellationToken),
                    _ => throw new McpException(-32601, $"Method not found: {method}")
                };
                await writer.WriteLineAsync(JsonSerializer.Serialize(new { id, result }, JsonDefaults.Compact));
            }
            catch (McpException ex)
            {
                if (id is not null) await writer.WriteLineAsync(JsonSerializer.Serialize(new { id, error = new { code = ex.Code, message = ex.Message } }, JsonDefaults.Compact));
            }
            catch (Exception ex)
            {
                if (id is not null) await writer.WriteLineAsync(JsonSerializer.Serialize(new { id, error = new { code = -32603, message = ex.Message } }, JsonDefaults.Compact));
            }
        }
        return 0;
    }

    private static object Initialize(JsonElement root)
    {
        var version = "2025-06-18";
        if (root.TryGetProperty("params", out var parameters) && parameters.TryGetProperty("protocolVersion", out var requested) && requested.ValueKind == JsonValueKind.String)
            version = requested.GetString() ?? version;
        return new
        {
            protocolVersion = version,
            capabilities = new { tools = new { listChanged = false } },
            serverInfo = new { name = "codex-usage-monitor", title = "Codex 用量监控", version = "0.3.0" },
            instructions = "Local-only Codex token analytics. Quota values are local snapshots, not guaranteed live account balances."
        };
    }

    private async Task<object> CallToolAsync(JsonElement root, CancellationToken cancellationToken)
    {
        var parameters = root.GetProperty("params");
        var name = parameters.GetProperty("name").GetString() ?? throw new McpException(-32602, "Missing tool name.");
        var args = parameters.TryGetProperty("arguments", out var value) && value.ValueKind == JsonValueKind.Object ? value : default;
        object payload = name switch
        {
            "usage_overview" => await _service.GetOverviewAsync(Arg(args, "period"), Arg(args, "project"), cancellationToken),
            "project_usage" => await _service.GetProjectsAsync(Arg(args, "period"), Arg(args, "project"), Arg(args, "sort"), Int(args, "limit", 50), cancellationToken),
            "token_activity" => await _service.GetActivitiesAsync(Arg(args, "project"), Date(args, "since"), Date(args, "until"),
                Arg(args, "model"), Arg(args, "source"), Int(args, "cursor", 0), Int(args, "limit", 100), cancellationToken),
            "open_dashboard" => await TrayController.EnsureRunningAsync(true),
            "configure_monitor" => await Installer.InstallAsync(Bool(args, "autostart", true), Doubles(args, "alert_thresholds")),
            "export_usage" => new { path = await _service.ExportAsync(Arg(args, "format") ?? "csv", Arg(args, "period"), Arg(args, "project"), cancellationToken) },
            "diagnose" => await _service.DiagnoseAsync(cancellationToken),
            _ => throw new McpException(-32602, $"Unknown tool: {name}")
        };
        var json = JsonSerializer.Serialize(payload, JsonDefaults.Pretty);
        var structured = JsonSerializer.SerializeToElement(payload, JsonDefaults.Compact);
        return new { content = new[] { new { type = "text", text = json } }, structuredContent = structured, isError = false };
    }

    private static string? Arg(JsonElement args, string name) => args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    private static int Int(JsonElement args, string name, int fallback) => args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var value) && value.TryGetInt32(out var number) ? number : fallback;
    private static bool Bool(JsonElement args, string name, bool fallback) => args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : fallback;
    private static DateTimeOffset? Date(JsonElement args, string name) => DateTimeOffset.TryParse(Arg(args, name), out var parsed) ? parsed : null;
    private static double[]? Doubles(JsonElement args, string name) => args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array
        ? value.EnumerateArray().Where(x => x.TryGetDouble(out _)).Select(x => x.GetDouble()).ToArray() : null;

    private static readonly object[] ToolDefinitions =
    [
        Tool("usage_overview", "Return local Codex quota snapshot freshness and token totals for today, 7d, 30d, or all time.", new
        {
            type = "object", properties = new { period = Enum(["today", "7d", "30d", "all"]), project = Text("Optional project name or path filter.") }, additionalProperties = false
        }),
        Tool("project_usage", "Rank local projects by token usage.", new
        {
            type = "object", properties = new { period = Enum(["today", "7d", "30d", "all"]), project = Text("Optional project filter."), sort = Enum(["tokens", "calls", "recent", "name"]), limit = Integer(1, 500) }, additionalProperties = false
        }),
        Tool("token_activity", "List individual local model-call token activity with input, cached input, output, and reasoning fields.", new
        {
            type = "object", properties = new { project = Text("Optional project filter."), since = Text("Optional ISO-8601 start time."), until = Text("Optional exclusive ISO-8601 end time."), model = Text("Optional model filter."), source = Text("Optional source filter."), cursor = Integer(0, int.MaxValue), limit = Integer(1, 500) }, additionalProperties = false
        }),
        Tool("open_dashboard", "Start the Windows desktop process if necessary and open the native usage dashboard.", new { type = "object", properties = new { }, additionalProperties = false }),
        Tool("configure_monitor", "Install the stable per-user tray executable and configure Windows autostart and local alert thresholds.", new
        {
            type = "object", properties = new { autostart = new { type = "boolean", description = "Start the tray at Windows sign-in." }, alert_thresholds = new { type = "array", items = new { type = "number", minimum = 0, maximum = 100 }, description = "Remaining-percent alert thresholds." } }, additionalProperties = false
        }),
        Tool("export_usage", "Export filtered token activity to the plugin-owned local exports directory.", new
        {
            type = "object", properties = new { format = Enum(["csv", "json"]), period = Enum(["today", "7d", "30d", "all"]), project = Text("Optional project filter.") }, additionalProperties = false
        }),
        Tool("diagnose", "Inspect local data-source, parser, cache, activity, and quota freshness health without reading conversation content.", new { type = "object", properties = new { }, additionalProperties = false })
    ];

    private static object Tool(string name, string description, object schema) => new { name, title = name.Replace('_', ' '), description, inputSchema = schema };
    private static object Text(string description) => new { type = "string", description };
    private static object Enum(string[] values) => new { type = "string", @enum = values };
    private static object Integer(int minimum, int maximum) => new { type = "integer", minimum, maximum };

    private sealed class McpException(int code, string message) : Exception(message) { public int Code { get; } = code; }
}
