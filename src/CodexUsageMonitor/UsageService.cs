using System.Globalization;
using System.Text;
using System.Text.Json;

namespace CodexUsageMonitor;

internal sealed class UsageService
{
    private readonly CodexLogScanner _scanner;
    private readonly SemaphoreSlim _scanLock = new(1, 1);
    private UsageDataset? _cached;

    public UsageService(CodexLogScanner? scanner = null) => _scanner = scanner ?? new CodexLogScanner();

    public async Task<UsageDataset> GetDatasetAsync(bool force = false, CancellationToken cancellationToken = default)
    {
        if (!force && _cached is not null && DateTimeOffset.Now - _cached.GeneratedAt < TimeSpan.FromSeconds(2)) return _cached;
        await _scanLock.WaitAsync(cancellationToken);
        try
        {
            if (!force && _cached is not null && DateTimeOffset.Now - _cached.GeneratedAt < TimeSpan.FromSeconds(2)) return _cached;
            _cached = await _scanner.ScanAsync(force, cancellationToken);
            return _cached;
        }
        finally { _scanLock.Release(); }
    }

    public async Task<UsageOverview> GetOverviewAsync(string? period = null, string? project = null, CancellationToken cancellationToken = default)
    {
        var data = await GetDatasetAsync(false, cancellationToken);
        var normalizedPeriod = NormalizePeriod(period);
        var start = PeriodStart(normalizedPeriod, DateTimeOffset.Now);
        var activities = FilterActivities(data.Activities, start, project, null, null);
        TokenMetrics tokens;
        int threadCount;
        if (normalizedPeriod == "all")
        {
            var threads = FilterThreads(data.Threads, project).ToArray();
            tokens = threads.Aggregate(TokenMetrics.Empty, (sum, item) => sum + item.Tokens);
            threadCount = threads.Length;
        }
        else
        {
            tokens = activities.Aggregate(TokenMetrics.Empty, (sum, item) => sum + item.Tokens);
            threadCount = activities.Select(x => x.ThreadId).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        }
        var now = DateTimeOffset.Now;
        var quota = data.Quota is null ? null : new QuotaSnapshotView(
            "local_snapshot",
            data.Quota.CapturedAt,
            data.Quota.Freshness(now),
            QuotaWarning(data.Quota, now),
            data.Quota.LimitId,
            data.Quota.LimitName,
            WindowView(data.Quota.Primary, now),
            WindowView(data.Quota.Secondary, now),
            new QuotaCreditsView(data.Quota.HasCredits, data.Quota.Unlimited, data.Quota.Balance));
        return new UsageOverview(
            data.GeneratedAt,
            normalizedPeriod,
            project,
            new UsageTotals(
                tokens,
                activities.Count,
                threadCount,
                activities.Select(x => x.ProjectPath).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                tokens.CacheHitPercent),
            quota,
            data.Activities.FirstOrDefault()?.Timestamp,
            true,
            data.CodexHome,
            data.Errors.Take(10).ToArray());
    }

    public async Task<IReadOnlyList<ProjectUsageRow>> GetProjectsAsync(string? period = null, string? project = null,
        string? sort = null, int limit = 50, CancellationToken cancellationToken = default)
    {
        var data = await GetDatasetAsync(false, cancellationToken);
        var normalizedPeriod = NormalizePeriod(period);
        var start = PeriodStart(normalizedPeriod, DateTimeOffset.Now);
        IEnumerable<ProjectUsageRow> rows;
        if (normalizedPeriod == "all")
        {
            var calls = data.Activities.GroupBy(x => x.ProjectPath, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(x => x.Key, x => x.Count(), StringComparer.OrdinalIgnoreCase);
            rows = FilterThreads(data.Threads, project).GroupBy(x => x.ProjectPath, StringComparer.OrdinalIgnoreCase)
                .Select(group => new ProjectUsageRow(group.First().ProjectName, group.Key, group.Count(),
                    calls.GetValueOrDefault(group.Key), group.Aggregate(TokenMetrics.Empty, (sum, item) => sum + item.Tokens),
                    group.Max(x => x.LastUpdated)));
        }
        else
        {
            rows = FilterActivities(data.Activities, start, project, null, null)
                .GroupBy(x => x.ProjectPath, StringComparer.OrdinalIgnoreCase)
                .Select(group => new ProjectUsageRow(group.First().ProjectName, group.Key,
                    group.Select(x => x.ThreadId).Distinct(StringComparer.OrdinalIgnoreCase).Count(), group.Count(),
                    group.Aggregate(TokenMetrics.Empty, (sum, item) => sum + item.Tokens), group.Max(x => x.Timestamp)));
        }

        rows = (sort ?? "tokens").ToLowerInvariant() switch
        {
            "name" => rows.OrderBy(x => x.ProjectName, StringComparer.CurrentCultureIgnoreCase),
            "calls" => rows.OrderByDescending(x => x.Calls),
            "recent" => rows.OrderByDescending(x => x.LastActivity),
            _ => rows.OrderByDescending(x => x.Tokens.Total)
        };
        return rows.Take(Math.Clamp(limit, 1, 500)).ToArray();
    }

    public async Task<ActivityPage> GetActivitiesAsync(string? project, DateTimeOffset? since, DateTimeOffset? until,
        string? model, string? source, int cursor, int limit, CancellationToken cancellationToken = default)
    {
        var data = await GetDatasetAsync(false, cancellationToken);
        var filtered = FilterActivities(data.Activities, since, project, model, source)
            .Where(x => until is null || x.Timestamp < until).ToArray();
        var safeLimit = Math.Clamp(limit, 1, 500);
        var safeCursor = Math.Clamp(cursor, 0, filtered.Length);
        var page = filtered.Skip(safeCursor).Take(safeLimit).ToArray();
        return new ActivityPage(
            filtered.Length,
            safeCursor,
            safeCursor + page.Length < filtered.Length ? safeCursor + page.Length : null,
            page);
    }

    public async Task<IReadOnlyList<DailyUsageRow>> GetDailyAsync(int days = 30, string? project = null, CancellationToken cancellationToken = default)
    {
        var data = await GetDatasetAsync(false, cancellationToken);
        var startDate = DateOnly.FromDateTime(DateTime.Now.Date.AddDays(-Math.Clamp(days, 1, 3650) + 1));
        return DailyRows(data, startDate, DateOnly.FromDateTime(DateTime.Now), project);
    }

    public async Task<IReadOnlyList<DailyUsageRow>> GetDailyRangeAsync(DateOnly startDate, DateOnly endDate,
        string? project = null, CancellationToken cancellationToken = default)
    {
        if (endDate < startDate) return [];
        var data = await GetDatasetAsync(false, cancellationToken);
        return DailyRows(data, startDate, endDate, project);
    }

    private static IReadOnlyList<DailyUsageRow> DailyRows(UsageDataset data, DateOnly startDate, DateOnly endDate, string? project) =>
        data.Activities.Where(x =>
                DateOnly.FromDateTime(x.Timestamp.LocalDateTime) >= startDate
                && DateOnly.FromDateTime(x.Timestamp.LocalDateTime) <= endDate
                && MatchesProject(x.ProjectName, x.ProjectPath, project))
            .GroupBy(x => DateOnly.FromDateTime(x.Timestamp.LocalDateTime)).OrderBy(x => x.Key)
            .Select(group => new DailyUsageRow(group.Key, group.Count(), group.Aggregate(TokenMetrics.Empty, (sum, item) => sum + item.Tokens))).ToArray();

    public async Task<string> ExportAsync(string format, string? period, string? project, CancellationToken cancellationToken = default) =>
        await ExportAsync(format, period, project, null, null, null, null, cancellationToken);

    public async Task<string> ExportAsync(string format, string? period, string? project, DateTimeOffset? since,
        DateTimeOffset? until, string? model, string? source, CancellationToken cancellationToken = default)
    {
        AppPaths.EnsureDataDirectories();
        var data = await GetDatasetAsync(false, cancellationToken);
        var periodStart = PeriodStart(NormalizePeriod(period), DateTimeOffset.Now);
        var start = since is null || periodStart is null ? since ?? periodStart : since > periodStart ? since : periodStart;
        var rows = FilterActivities(data.Activities, start, project, model, source)
            .Where(x => until is null || x.Timestamp < until).ToList();
        var extension = format.Equals("json", StringComparison.OrdinalIgnoreCase) ? "json" : "csv";
        var path = Path.Combine(AppPaths.ExportDirectory, $"codex-usage-{DateTime.Now:yyyyMMdd-HHmmss}.{extension}");
        if (extension == "json")
        {
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(rows, JsonDefaults.Pretty), new UTF8Encoding(false), cancellationToken);
        }
        else
        {
            await using var writer = new StreamWriter(path, false, new UTF8Encoding(true));
            await writer.WriteLineAsync("timestamp,project,project_path,model,source,thread_id,input_tokens,cached_input_tokens,output_tokens,reasoning_tokens,total_tokens");
            foreach (var row in rows)
            {
                var values = new[]
                {
                    row.Timestamp.ToString("O"), row.ProjectName, row.ProjectPath, row.Model, row.Source, row.ThreadId,
                    row.Tokens.Input.ToString(CultureInfo.InvariantCulture), row.Tokens.CachedInput.ToString(CultureInfo.InvariantCulture),
                    row.Tokens.Output.ToString(CultureInfo.InvariantCulture), row.Tokens.Reasoning.ToString(CultureInfo.InvariantCulture),
                    row.Tokens.Total.ToString(CultureInfo.InvariantCulture)
                };
                await writer.WriteLineAsync(string.Join(',', values.Select(Csv)));
            }
        }
        return path;
    }

    public async Task<DiagnosticResult> DiagnoseAsync(CancellationToken cancellationToken = default)
    {
        var data = await GetDatasetAsync(false, cancellationToken);
        var fileCount = 0;
        try
        {
            fileCount = new[] { Path.Combine(data.CodexHome, "sessions"), Path.Combine(data.CodexHome, "archived_sessions") }
                .Where(Directory.Exists).Sum(path => Directory.EnumerateFiles(path, "*.jsonl", SearchOption.AllDirectories).Count());
        }
        catch { }
        var fatal = !Directory.Exists(data.CodexHome) || (fileCount > 0 && data.Threads.Count == 0);
        return new DiagnosticResult(!fatal, data.CodexHome, AppPaths.DataDirectory, fileCount, data.Threads.Count,
            data.Activities.Count, data.Activities.FirstOrDefault()?.Timestamp, data.Quota?.CapturedAt,
            data.Quota?.Freshness(DateTimeOffset.Now) ?? "missing", data.Errors.Take(50).ToArray(), "0.3.0");
    }

    private static RateWindowView? WindowView(RateWindow? window, DateTimeOffset now)
    {
        if (window is null) return null;
        var expired = window.ResetsAtUtc is { } reset && now >= reset;
        return new RateWindowView(
            window.UsedPercent,
            expired ? null : window.RemainingPercent,
            window.WindowMinutes,
            window.ResetsAtUtc,
            expired);
    }

    private static string QuotaWarning(QuotaSnapshot quota, DateTimeOffset now) => quota.Freshness(now) switch
    {
        "fresh" => "最近 5 分钟内的本地快照；仍不包含其他设备在快照后的用量。",
        "expired" => "快照已超过重置时间，当前剩余量未知；等待下一次 Codex 活动刷新。",
        _ => "这是较早的本地快照，可能不包含其他设备或之后产生的用量。"
    };

    private static List<TokenActivity> FilterActivities(IEnumerable<TokenActivity> source, DateTimeOffset? since,
        string? project, string? model, string? origin) => source
        .Where(x => since is null || x.Timestamp >= since)
        .Where(x => MatchesProject(x.ProjectName, x.ProjectPath, project))
        .Where(x => string.IsNullOrWhiteSpace(model) || x.Model.Contains(model, StringComparison.OrdinalIgnoreCase))
        .Where(x => string.IsNullOrWhiteSpace(origin) || x.Source.Contains(origin, StringComparison.OrdinalIgnoreCase))
        .OrderByDescending(x => x.Timestamp).ToList();

    private static IEnumerable<ThreadUsage> FilterThreads(IEnumerable<ThreadUsage> source, string? project) =>
        source.Where(x => MatchesProject(x.ProjectName, x.ProjectPath, project));

    private static bool MatchesProject(string name, string path, string? query) => string.IsNullOrWhiteSpace(query)
        || name.Contains(query, StringComparison.OrdinalIgnoreCase) || path.Contains(query, StringComparison.OrdinalIgnoreCase);

    internal static string NormalizePeriod(string? period) => (period ?? "today").ToLowerInvariant() switch
    {
        "7d" or "7days" or "week" => "7d",
        "30d" or "30days" or "month" => "30d",
        "all" or "alltime" => "all",
        _ => "today"
    };

    private static DateTimeOffset? PeriodStart(string period, DateTimeOffset now)
    {
        var today = new DateTimeOffset(now.Date, now.Offset);
        return period switch { "7d" => today.AddDays(-6), "30d" => today.AddDays(-29), "all" => null, _ => today };
    }

    private static string Csv(string value) => $"\"{value.Replace("\"", "\"\"")}\"";
}

internal static class MonitorConfigStore
{
    public static MonitorConfig Load()
    {
        try
        {
            return File.Exists(AppPaths.ConfigPath)
                ? JsonSerializer.Deserialize<MonitorConfig>(File.ReadAllText(AppPaths.ConfigPath), JsonDefaults.Compact) ?? MonitorConfig.Default
                : MonitorConfig.Default;
        }
        catch { return MonitorConfig.Default; }
    }

    public static void Save(MonitorConfig config)
    {
        AppPaths.EnsureDataDirectories();
        File.WriteAllText(AppPaths.ConfigPath, JsonSerializer.Serialize(config, JsonDefaults.Pretty));
    }
}
