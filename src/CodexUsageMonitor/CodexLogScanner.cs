using Microsoft.Data.Sqlite;
using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;

namespace CodexUsageMonitor;

internal sealed class CodexLogScanner
{
    private readonly string _codexHome;
    private readonly string _cachePath;
    private readonly ProjectResolver _projects = new();

    public CodexLogScanner(string? codexHome = null, string? cachePath = null)
    {
        _codexHome = Path.GetFullPath(codexHome ?? AppPaths.CodexHome);
        _cachePath = cachePath ?? AppPaths.CachePath;
    }

    public async Task<UsageDataset> ScanAsync(bool force = false, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_cachePath)!);
        var dataset = new UsageDataset { CodexHome = _codexHome, GeneratedAt = DateTimeOffset.Now };
        if (!Directory.Exists(_codexHome))
        {
            dataset.Errors.Add($"Codex data directory does not exist: {_codexHome}");
            return dataset;
        }

        List<FileInfo> files = [];
        foreach (var directory in new[] { Path.Combine(_codexHome, "sessions"), Path.Combine(_codexHome, "archived_sessions") })
        {
            try
            {
                if (Directory.Exists(directory))
                    files.AddRange(new DirectoryInfo(directory).EnumerateFiles("*.jsonl", SearchOption.AllDirectories));
            }
            catch (Exception ex)
            {
                dataset.Errors.Add($"Cannot enumerate {directory}: {ex.Message}");
            }
        }

        using var cache = new UsageCache(_cachePath);
        if (force) cache.Clear();
        List<FileParseResult> parsed = [];
        foreach (var file in files.OrderBy(f => f.FullName, StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var result = force ? null : cache.TryGet(file);
                if (result is null)
                {
                    result = await ParseFileAsync(file, cancellationToken);
                    cache.Put(file, result);
                    dataset.FilesScanned++;
                }
                else
                {
                    dataset.FilesFromCache++;
                }
                parsed.Add(result);
            }
            catch (Exception ex)
            {
                dataset.Errors.Add($"{file.Name}: {ex.Message}");
            }
        }

        var activityKeys = new HashSet<string>(StringComparer.Ordinal);
        var threads = new Dictionary<string, ThreadUsage>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in parsed)
        {
            dataset.Errors.AddRange(file.Errors.Take(Math.Max(0, 100 - dataset.Errors.Count)));
            if (file.Quota is not null && (dataset.Quota is null || file.Quota.CapturedAt > dataset.Quota.CapturedAt))
                dataset.Quota = file.Quota;

            foreach (var activity in file.Activities)
            {
                var key = $"{activity.ThreadId}|{activity.Timestamp:O}|{activity.CumulativeTotal}";
                if (activityKeys.Add(key)) dataset.Activities.Add(activity);
            }

            if (string.IsNullOrWhiteSpace(file.ThreadId) || file.LatestTotal.Total <= 0) continue;
            var projectPath = _projects.Resolve(file.Cwd);
            var thread = new ThreadUsage(file.ThreadId, file.Cwd, projectPath, ProjectResolver.DisplayName(projectPath),
                file.Model, file.Source, file.LastUpdated, file.LatestTotal, "jsonl");
            if (!threads.TryGetValue(file.ThreadId, out var existing) || thread.LastUpdated >= existing.LastUpdated)
                threads[file.ThreadId] = thread;
        }

        AddStateDatabaseFallback(threads, dataset.Errors);
        dataset.Threads.AddRange(threads.Values.OrderByDescending(x => x.LastUpdated));
        dataset.Activities.Sort((a, b) => b.Timestamp.CompareTo(a.Timestamp));
        return dataset;
    }

    private async Task<FileParseResult> ParseFileAsync(FileInfo file, CancellationToken cancellationToken)
    {
        var result = new FileParseResult
        {
            Path = file.FullName,
            Length = file.Length,
            LastWriteTicks = file.LastWriteTimeUtc.Ticks,
            LastUpdated = file.LastWriteTimeUtc
        };
        string? turnId = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var lineNumber = 0;

        await using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var reader = new StreamReader(stream, new UTF8Encoding(false, false), true, 128 * 1024);
        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            lineNumber++;
            if (line.Length == 0) continue;
            try
            {
                using var document = JsonDocument.Parse(line);
                var root = document.RootElement;
                if (!TryString(root, "type", out var type) || !TryElement(root, "payload", out var payload)) continue;
                var timestamp = ParseTimestamp(root, file.LastWriteTimeUtc);

                if (type == "session_meta")
                {
                    result.ThreadId = String(payload, "id") ?? String(payload, "session_id") ?? result.ThreadId;
                    result.Cwd = String(payload, "cwd") ?? result.Cwd;
                    result.Source = Scalar(payload, "source") ?? Scalar(payload, "thread_source") ?? result.Source;
                    result.LastUpdated = timestamp;
                    continue;
                }

                if (type == "turn_context")
                {
                    turnId = String(payload, "turn_id") ?? turnId;
                    result.Cwd = String(payload, "cwd") ?? result.Cwd;
                    result.Model = String(payload, "model") ?? result.Model;
                    result.LastUpdated = timestamp;
                    continue;
                }

                if (!TryString(payload, "type", out var payloadType) || payloadType != "token_count") continue;
                if (TryElement(payload, "info", out var info))
                {
                    if (TryElement(info, "total_token_usage", out var total)) result.LatestTotal = ParseMetrics(total);
                    if (TryElement(info, "last_token_usage", out var last))
                    {
                        var metrics = ParseMetrics(last);
                        if (metrics.Total > 0)
                        {
                            var projectPath = _projects.Resolve(result.Cwd);
                            var activity = new TokenActivity(timestamp, result.ThreadId, turnId, result.Cwd,
                                projectPath, ProjectResolver.DisplayName(projectPath), result.Model, result.Source,
                                metrics, result.LatestTotal.Total);
                            var key = $"{timestamp:O}|{activity.CumulativeTotal}";
                            if (seen.Add(key)) result.Activities.Add(activity);
                        }
                    }
                }

                if (TryElement(payload, "rate_limits", out var limits) && limits.ValueKind == JsonValueKind.Object)
                    result.Quota = ParseQuota(timestamp, limits);
                result.LastUpdated = timestamp;
            }
            catch (JsonException ex)
            {
                if (result.Errors.Count < 20) result.Errors.Add($"{file.Name}:{lineNumber}: invalid JSON ({ex.Message})");
            }
        }

        return result;
    }

    private void AddStateDatabaseFallback(Dictionary<string, ThreadUsage> threads, List<string> errors)
    {
        try
        {
            var state = new DirectoryInfo(_codexHome).EnumerateFiles("state_*.sqlite", SearchOption.TopDirectoryOnly)
                .OrderByDescending(x => x.LastWriteTimeUtc).FirstOrDefault();
            if (state is null) return;
            var builder = new SqliteConnectionStringBuilder { DataSource = state.FullName, Mode = SqliteOpenMode.ReadOnly, Cache = SqliteCacheMode.Shared };
            using var connection = new SqliteConnection(builder.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT id,cwd,tokens_used,updated_at,source,COALESCE(model,'unknown') FROM threads WHERE tokens_used > 0";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var id = reader.GetString(0);
                if (threads.ContainsKey(id)) continue;
                var cwd = NormalizePath(reader.GetString(1));
                var tokens = reader.GetInt64(2);
                var updated = DateTimeOffset.FromUnixTimeSeconds(reader.GetInt64(3));
                var source = reader.IsDBNull(4) ? "unknown" : reader.GetString(4);
                var model = reader.IsDBNull(5) ? "unknown" : reader.GetString(5);
                var project = _projects.Resolve(cwd);
                threads[id] = new ThreadUsage(id, cwd, project, ProjectResolver.DisplayName(project), model, source,
                    updated, new TokenMetrics(0, 0, 0, 0, tokens), "state_db_fallback");
            }
        }
        catch (Exception ex)
        {
            errors.Add($"State database fallback unavailable: {ex.Message}");
        }
    }

    private static QuotaSnapshot ParseQuota(DateTimeOffset timestamp, JsonElement element)
    {
        RateWindow? Window(string name)
        {
            if (!TryElement(element, name, out var value) || value.ValueKind != JsonValueKind.Object) return null;
            return new RateWindow(Number(value, "used_percent", "usedPercent"),
                (int)Long(value, "window_minutes", "windowDurationMins"), NullableLong(value, "resets_at", "resetsAt"));
        }

        bool? hasCredits = null, unlimited = null;
        string? balance = null;
        if (TryElement(element, "credits", out var credits) && credits.ValueKind == JsonValueKind.Object)
        {
            hasCredits = Boolean(credits, "has_credits", "hasCredits");
            unlimited = Boolean(credits, "unlimited");
            balance = Scalar(credits, "balance");
        }
        return new QuotaSnapshot(timestamp, String(element, "limit_id") ?? String(element, "limitId") ?? "codex",
            String(element, "limit_name") ?? String(element, "limitName"), Window("primary"), Window("secondary"),
            hasCredits, unlimited, balance);
    }

    private static TokenMetrics ParseMetrics(JsonElement element) => new(
        Long(element, "input_tokens", "inputTokens"),
        Long(element, "cached_input_tokens", "cachedInputTokens"),
        Long(element, "output_tokens", "outputTokens"),
        Long(element, "reasoning_output_tokens", "reasoningOutputTokens"),
        Long(element, "total_tokens", "totalTokens"));

    private static DateTimeOffset ParseTimestamp(JsonElement root, DateTime fallback)
    {
        var value = String(root, "timestamp");
        return DateTimeOffset.TryParse(value, out var parsed) ? parsed : new DateTimeOffset(fallback, TimeSpan.Zero);
    }

    private static bool TryElement(JsonElement element, string name, out JsonElement value)
    {
        value = default;
        return element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out value);
    }
    private static bool TryString(JsonElement element, string name, out string value) { value = String(element, name) ?? ""; return value.Length > 0; }
    private static string? String(JsonElement element, string name) => TryElement(element, name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    private static string? Scalar(JsonElement element, string name)
    {
        if (!TryElement(element, name, out var value) || value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return null;
        return value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString();
    }
    private static long Long(JsonElement element, params string[] names) => NullableLong(element, names) ?? 0;
    private static long? NullableLong(JsonElement element, params string[] names)
    {
        foreach (var name in names)
            if (TryElement(element, name, out var value) && (value.TryGetInt64(out var number) || long.TryParse(value.ToString(), out number))) return number;
        return null;
    }
    private static double Number(JsonElement element, params string[] names)
    {
        foreach (var name in names)
            if (TryElement(element, name, out var value) && (value.TryGetDouble(out var number) || double.TryParse(value.ToString(), out number))) return number;
        return 0;
    }
    private static bool? Boolean(JsonElement element, params string[] names)
    {
        foreach (var name in names)
            if (TryElement(element, name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False) return value.GetBoolean();
        return null;
    }

    internal static string NormalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "(unknown)";
        if (path.StartsWith("\\\\?\\UNC\\", StringComparison.OrdinalIgnoreCase)) path = "\\\\" + path[8..];
        else if (path.StartsWith("\\\\?\\", StringComparison.OrdinalIgnoreCase)) path = path[4..];
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); }
        catch { return path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
    }
}

internal sealed class ProjectResolver
{
    private readonly ConcurrentDictionary<string, string> _cache = new(StringComparer.OrdinalIgnoreCase);

    public string Resolve(string cwd)
    {
        var normalized = CodexLogScanner.NormalizePath(cwd);
        return _cache.GetOrAdd(normalized, FindRoot);
    }

    private static string FindRoot(string path)
    {
        if (!Directory.Exists(path)) return path;
        try
        {
            var current = new DirectoryInfo(path);
            while (current is not null)
            {
                if (Directory.Exists(Path.Combine(current.FullName, ".git")) || File.Exists(Path.Combine(current.FullName, ".git")))
                    return current.FullName;
                current = current.Parent;
            }
        }
        catch { }
        return path;
    }

    public static string DisplayName(string path)
    {
        if (path == "(unknown)") return path;
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        return string.IsNullOrWhiteSpace(name) ? path : name;
    }
}
