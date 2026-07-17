using System.Text.Json;
using System.Text.Json.Serialization;

namespace CodexUsageMonitor;

internal static class JsonDefaults
{
    public static readonly JsonSerializerOptions Compact = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNameCaseInsensitive = true
    };

    public static readonly JsonSerializerOptions Pretty = new(Compact) { WriteIndented = true };
}

internal sealed record TokenMetrics(long Input, long CachedInput, long Output, long Reasoning, long Total)
{
    public static readonly TokenMetrics Empty = new(0, 0, 0, 0, 0);
    public long UncachedInput => Math.Max(0, Input - CachedInput);
    public double CacheHitPercent => Input <= 0 ? 0 : Math.Round(CachedInput * 100d / Input, 1);

    public static TokenMetrics operator +(TokenMetrics a, TokenMetrics b) =>
        new(a.Input + b.Input, a.CachedInput + b.CachedInput, a.Output + b.Output,
            a.Reasoning + b.Reasoning, a.Total + b.Total);
}

internal sealed record TokenActivity(
    DateTimeOffset Timestamp,
    string ThreadId,
    string? TurnId,
    string Cwd,
    string ProjectPath,
    string ProjectName,
    string Model,
    string Source,
    TokenMetrics Tokens,
    long CumulativeTotal);

internal sealed record ThreadUsage(
    string ThreadId,
    string Cwd,
    string ProjectPath,
    string ProjectName,
    string Model,
    string Source,
    DateTimeOffset LastUpdated,
    TokenMetrics Tokens,
    string DataSource);

internal sealed record RateWindow(double UsedPercent, int WindowMinutes, long? ResetsAt)
{
    public double RemainingPercent => Math.Round(Math.Clamp(100d - UsedPercent, 0, 100), 1);
    public DateTimeOffset? ResetsAtUtc => ResetsAt is > 0 ? DateTimeOffset.FromUnixTimeSeconds(ResetsAt.Value) : null;
}

internal sealed record QuotaSnapshot(
    DateTimeOffset CapturedAt,
    string LimitId,
    string? LimitName,
    RateWindow? Primary,
    RateWindow? Secondary,
    bool? HasCredits,
    bool? Unlimited,
    string? Balance)
{
    public string Freshness(DateTimeOffset now)
    {
        var windows = new[] { Primary, Secondary }.Where(x => x is not null).ToArray();
        if (windows.Length > 0 && windows.All(x => x!.ResetsAtUtc is { } reset && now >= reset)) return "expired";
        return now - CapturedAt <= TimeSpan.FromMinutes(5) ? "fresh" : "stale";
    }
}

internal sealed class UsageDataset
{
    public DateTimeOffset GeneratedAt { get; init; } = DateTimeOffset.Now;
    public string CodexHome { get; init; } = "";
    public List<TokenActivity> Activities { get; init; } = [];
    public List<ThreadUsage> Threads { get; init; } = [];
    public QuotaSnapshot? Quota { get; set; }
    public List<string> Errors { get; init; } = [];
    public int FilesScanned { get; set; }
    public int FilesFromCache { get; set; }
}

internal sealed class FileParseResult
{
    public string Path { get; set; } = "";
    public long Length { get; set; }
    public long LastWriteTicks { get; set; }
    public string ThreadId { get; set; } = "";
    public string Cwd { get; set; } = "";
    public string Model { get; set; } = "unknown";
    public string Source { get; set; } = "unknown";
    public DateTimeOffset LastUpdated { get; set; }
    public TokenMetrics LatestTotal { get; set; } = TokenMetrics.Empty;
    public List<TokenActivity> Activities { get; set; } = [];
    public QuotaSnapshot? Quota { get; set; }
    public List<string> Errors { get; set; } = [];
}

internal sealed record ProjectUsageRow(
    string ProjectName,
    string ProjectPath,
    int Threads,
    int Calls,
    TokenMetrics Tokens,
    DateTimeOffset LastActivity);

internal sealed record DailyUsageRow(DateOnly Date, int Calls, TokenMetrics Tokens);

internal sealed record UsageTotals(
    TokenMetrics Tokens,
    int Calls,
    int Threads,
    int Projects,
    double CacheHitPercent);

internal sealed record RateWindowView(
    double UsedPercent,
    double? RemainingPercent,
    int WindowMinutes,
    DateTimeOffset? ResetsAtUtc,
    bool Expired);

internal sealed record QuotaCreditsView(bool? HasCredits, bool? Unlimited, string? Balance);

internal sealed record QuotaSnapshotView(
    string Source,
    DateTimeOffset CapturedAt,
    string Freshness,
    string Warning,
    string LimitId,
    string? LimitName,
    RateWindowView? Primary,
    RateWindowView? Secondary,
    QuotaCreditsView Credits);

internal sealed record UsageOverview(
    DateTimeOffset GeneratedAt,
    string Period,
    string? Project,
    UsageTotals Totals,
    QuotaSnapshotView? Quota,
    DateTimeOffset? LatestActivity,
    bool LocalOnly,
    string DataSource,
    IReadOnlyList<string> Errors);

internal sealed record ActivityPage(
    int Total,
    int Cursor,
    int? NextCursor,
    IReadOnlyList<TokenActivity> Data);

internal sealed record DiagnosticResult(
    bool IsHealthy,
    string CodexHome,
    string DataDirectory,
    int SessionFiles,
    int ParsedThreads,
    int Activities,
    DateTimeOffset? LatestActivity,
    DateTimeOffset? QuotaSnapshotAt,
    string QuotaFreshness,
    IReadOnlyList<string> Errors,
    string Version);

internal sealed record WindowPlacement(
    double Left,
    double Top,
    double Width,
    double Height,
    bool Maximized);

internal sealed record MonitorConfig(
    bool Autostart,
    double[] AlertThresholds,
    string Theme = "light",
    WindowPlacement? Window = null,
    double LightGlassOpacity = 0.78,
    double DarkGlassOpacity = 0.70,
    int UiRevision = 0)
{
    public static MonitorConfig Default => new(false, [20, 5], "light", null, 0.78, 0.70, 2);
}
