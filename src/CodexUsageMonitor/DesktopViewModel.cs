using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace CodexUsageMonitor;

internal sealed record PeriodCardView(
    string Label,
    string Total,
    string Input,
    string Cached,
    string Output,
    int Calls)
{
    public static PeriodCardView Empty(string label) => new(label, "—", "—", "—", "—", 0);

    public static PeriodCardView From(string label, UsageOverview overview) => new(
        label,
        NumberFormatter.Compact(overview.Totals.Tokens.Total),
        NumberFormatter.Compact(overview.Totals.Tokens.Input),
        NumberFormatter.Compact(overview.Totals.Tokens.CachedInput),
        NumberFormatter.Compact(overview.Totals.Tokens.Output),
        overview.Totals.Calls);
}

internal static class NumberFormatter
{
    public static string Compact(long value) => Math.Abs(value) switch
    {
        >= 1_000_000_000 => $"{value / 1_000_000_000d:0.#}B",
        >= 1_000_000 => $"{value / 1_000_000d:0.#}M",
        >= 1_000 => $"{value / 1_000d:0.#}K",
        _ => value.ToString("N0")
    };
}

internal sealed class DesktopViewModel : INotifyPropertyChanged
{
    private readonly UsageService _service;
    private PeriodCardView _today = PeriodCardView.Empty("今日");
    private PeriodCardView _sevenDays = PeriodCardView.Empty("近 7 天");
    private PeriodCardView _allTime = PeriodCardView.Empty("累计");
    private IReadOnlyList<DailyUsageRow> _heatmapRows = [];
    private IReadOnlyList<DailyUsageRow> _sevenDayChartRows = [];
    private IReadOnlyList<DailyUsageRow> _trendRows = [];
    private IReadOnlyList<ProjectUsageRow> _projects = [];
    private IReadOnlyList<TokenActivity> _activities = [];
    private IReadOnlyList<string> _errors = [];
    private string _currentPeriod = "30d";
    private string? _projectFilter;
    private string? _activityProject;
    private string? _activityModel;
    private string? _activitySource;
    private DateTimeOffset? _activitySince;
    private DateTimeOffset? _activityUntil;
    private int _activityCursor;
    private int? _nextActivityCursor;
    private int _activityTotal;
    private bool _isBusy;
    private string _statusText = "正在读取本地数据…";
    private string _dataSource = "—";
    private string _diagnosticSummary = "—";
    private string _quotaState = "无快照";
    private string _quotaWarning = "尚未在本地会话中找到配额快照。";
    private string _quotaCaptured = "—";
    private double _primaryPercent;
    private double _secondaryPercent;
    private string _primaryText = "未知";
    private string _secondaryText = "—";
    private string _primaryReset = "等待 Codex 活动刷新";
    private string _secondaryReset = "无次窗口";
    private double _cacheHitPercent;
    private string _cachedInput = "—";
    private string _uncachedInput = "—";
    private string _latestUpdate = "—";
    private DateOnly? _selectedOverviewDate;
    private string _trendRangeLabel = "最近 30 天";

    public DesktopViewModel(UsageService service) => _service = service;

    public event PropertyChangedEventHandler? PropertyChanged;

    public PeriodCardView Today { get => _today; private set => Set(ref _today, value); }
    public PeriodCardView SevenDays { get => _sevenDays; private set => Set(ref _sevenDays, value); }
    public PeriodCardView AllTime { get => _allTime; private set => Set(ref _allTime, value); }
    public IReadOnlyList<DailyUsageRow> HeatmapRows { get => _heatmapRows; private set => Set(ref _heatmapRows, value); }
    public IReadOnlyList<DailyUsageRow> SevenDayChartRows { get => _sevenDayChartRows; private set => Set(ref _sevenDayChartRows, value); }
    public IReadOnlyList<DailyUsageRow> TrendRows { get => _trendRows; private set => Set(ref _trendRows, value); }
    public IReadOnlyList<ProjectUsageRow> Projects { get => _projects; private set => Set(ref _projects, value); }
    public IReadOnlyList<TokenActivity> Activities { get => _activities; private set => Set(ref _activities, value); }
    public IReadOnlyList<string> Errors { get => _errors; private set => Set(ref _errors, value); }
    public bool IsBusy { get => _isBusy; private set => Set(ref _isBusy, value); }
    public string StatusText { get => _statusText; private set => Set(ref _statusText, value); }
    public string DataSource { get => _dataSource; private set => Set(ref _dataSource, value); }
    public string DiagnosticSummary { get => _diagnosticSummary; private set => Set(ref _diagnosticSummary, value); }
    public string QuotaState { get => _quotaState; private set => Set(ref _quotaState, value); }
    public string QuotaWarning { get => _quotaWarning; private set => Set(ref _quotaWarning, value); }
    public string QuotaCaptured { get => _quotaCaptured; private set => Set(ref _quotaCaptured, value); }
    public double PrimaryPercent { get => _primaryPercent; private set => Set(ref _primaryPercent, value); }
    public double SecondaryPercent { get => _secondaryPercent; private set => Set(ref _secondaryPercent, value); }
    public string PrimaryText { get => _primaryText; private set => Set(ref _primaryText, value); }
    public string SecondaryText { get => _secondaryText; private set => Set(ref _secondaryText, value); }
    public string PrimaryReset { get => _primaryReset; private set => Set(ref _primaryReset, value); }
    public string SecondaryReset { get => _secondaryReset; private set => Set(ref _secondaryReset, value); }
    public double CacheHitPercent { get => _cacheHitPercent; private set => Set(ref _cacheHitPercent, value); }
    public string CachedInput { get => _cachedInput; private set => Set(ref _cachedInput, value); }
    public string UncachedInput { get => _uncachedInput; private set => Set(ref _uncachedInput, value); }
    public string LatestUpdate { get => _latestUpdate; private set => Set(ref _latestUpdate, value); }
    public DateOnly? SelectedOverviewDate { get => _selectedOverviewDate; set => Set(ref _selectedOverviewDate, value); }
    public string TrendRangeLabel { get => _trendRangeLabel; private set => Set(ref _trendRangeLabel, value); }
    public int ActivityCursor { get => _activityCursor; private set { if (Set(ref _activityCursor, value)) Raise(nameof(ActivityPageText)); } }
    public int? NextActivityCursor { get => _nextActivityCursor; private set { if (Set(ref _nextActivityCursor, value)) Raise(nameof(CanNextActivity)); } }
    public int ActivityTotal { get => _activityTotal; private set { if (Set(ref _activityTotal, value)) Raise(nameof(ActivityPageText)); } }
    public bool CanNextActivity => NextActivityCursor is not null;
    public bool CanPreviousActivity => ActivityCursor > 0;
    public string ActivityPageText => ActivityTotal == 0 ? "0 条" : $"{ActivityCursor + 1}–{Math.Min(ActivityCursor + Activities.Count, ActivityTotal)} / {ActivityTotal:N0}";

    public async Task RefreshAsync(bool force = false, CancellationToken cancellationToken = default)
    {
        if (IsBusy) return;
        IsBusy = true;
        StatusText = force ? "正在重建本地索引…" : "正在刷新本地用量…";
        try
        {
            await _service.GetDatasetAsync(force, cancellationToken);
            var todayTask = _service.GetOverviewAsync("today", cancellationToken: cancellationToken);
            var sevenTask = _service.GetOverviewAsync("7d", cancellationToken: cancellationToken);
            var allTask = _service.GetOverviewAsync("all", cancellationToken: cancellationToken);
            await Task.WhenAll(todayTask, sevenTask, allTask);
            var today = await todayTask;
            var seven = await sevenTask;
            var all = await allTask;

            Today = PeriodCardView.From("今日", today);
            SevenDays = PeriodCardView.From("近 7 天", seven);
            AllTime = PeriodCardView.From("累计", all);
            CacheHitPercent = today.Totals.CacheHitPercent;
            CachedInput = NumberFormatter.Compact(today.Totals.Tokens.CachedInput);
            UncachedInput = NumberFormatter.Compact(today.Totals.Tokens.UncachedInput);
            DataSource = today.DataSource;
            LatestUpdate = today.GeneratedAt.LocalDateTime.ToString("yyyy/MM/dd HH:mm:ss");
            ApplyQuota(today.Quota);

            HeatmapRows = await _service.GetDailyAsync(183, _projectFilter, cancellationToken);
            SevenDayChartRows = await _service.GetDailyAsync(7, _projectFilter, cancellationToken);
            await LoadPeriodAsync(_currentPeriod, _projectFilter, cancellationToken);
            await LoadActivitiesAsync(_activityProject, _activitySince, _activityUntil, _activityModel, _activitySource, 0, cancellationToken);
            await LoadDiagnosticsAsync(cancellationToken);
            StatusText = "本地数据已同步";
        }
        catch (Exception ex)
        {
            StatusText = "刷新失败：" + ex.Message;
        }
        finally { IsBusy = false; }
    }

    public async Task LoadPeriodAsync(string period, string? project, CancellationToken cancellationToken = default)
    {
        _currentPeriod = UsageService.NormalizePeriod(period);
        _projectFilter = string.IsNullOrWhiteSpace(project) ? null : project.Trim();
        var days = _currentPeriod switch { "today" => 1, "7d" => 7, "30d" => 30, _ => 183 };
        TrendRows = await _service.GetDailyAsync(days, _projectFilter, cancellationToken);
        Projects = await _service.GetProjectsAsync(_currentPeriod, _projectFilter, "tokens", 200, cancellationToken);
        TrendRangeLabel = _currentPeriod switch { "today" => "今天", "7d" => "最近 7 天", "30d" => "最近 30 天", _ => "全部时间（图表显示最近半年）" };
    }

    public async Task LoadDateRangeAsync(DateOnly start, DateOnly end, string? project, CancellationToken cancellationToken = default)
    {
        _currentPeriod = "all";
        _projectFilter = string.IsNullOrWhiteSpace(project) ? null : project.Trim();
        TrendRows = await _service.GetDailyRangeAsync(start, end, _projectFilter, cancellationToken);
        TrendRangeLabel = start.Year == end.Year && start.Month == end.Month
            ? $"{start:yyyy年M月}"
            : $"{start:yyyy/MM/dd} – {end:yyyy/MM/dd}";
    }

    public async Task LoadActivitiesAsync(string? project, DateTimeOffset? since, DateTimeOffset? until,
        string? model, string? source, int cursor, CancellationToken cancellationToken = default)
    {
        _activityProject = Clean(project);
        _activitySince = since;
        _activityUntil = until;
        _activityModel = Clean(model);
        _activitySource = Clean(source);
        var page = await _service.GetActivitiesAsync(_activityProject, since, until, _activityModel, _activitySource, cursor, 100, cancellationToken);
        Activities = page.Data;
        ActivityCursor = page.Cursor;
        NextActivityCursor = page.NextCursor;
        ActivityTotal = page.Total;
        Raise(nameof(CanPreviousActivity));
        Raise(nameof(ActivityPageText));
    }

    public Task NextActivityAsync(CancellationToken cancellationToken = default) =>
        NextActivityCursor is { } next
            ? LoadActivitiesAsync(_activityProject, _activitySince, _activityUntil, _activityModel, _activitySource, next, cancellationToken)
            : Task.CompletedTask;

    public Task PreviousActivityAsync(CancellationToken cancellationToken = default) =>
        LoadActivitiesAsync(_activityProject, _activitySince, _activityUntil, _activityModel, _activitySource,
            Math.Max(0, ActivityCursor - 100), cancellationToken);

    public Task<string> ExportAsync(string format, CancellationToken cancellationToken = default) =>
        _service.ExportAsync(format, _currentPeriod, _activityProject ?? _projectFilter, _activitySince, _activityUntil,
            _activityModel, _activitySource, cancellationToken);

    public async Task LoadDiagnosticsAsync(CancellationToken cancellationToken = default)
    {
        var diagnostic = await _service.DiagnoseAsync(cancellationToken);
        Errors = diagnostic.Errors;
        DiagnosticSummary = $"会话文件 {diagnostic.SessionFiles:N0} · 线程 {diagnostic.ParsedThreads:N0} · Token 活动 {diagnostic.Activities:N0} · 错误 {diagnostic.Errors.Count:N0}";
    }

    private void ApplyQuota(QuotaSnapshotView? quota)
    {
        if (quota is null)
        {
            QuotaState = "无快照";
            QuotaWarning = "尚未在本地会话中找到配额快照。";
            QuotaCaptured = "—";
            PrimaryPercent = SecondaryPercent = 0;
            PrimaryText = "未知";
            SecondaryText = "—";
            PrimaryReset = "等待 Codex 活动刷新";
            SecondaryReset = "无次窗口";
            return;
        }

        QuotaState = quota.Freshness switch { "fresh" => "新鲜快照", "expired" => "已过重置点", _ => "较早快照" };
        QuotaWarning = quota.Warning;
        QuotaCaptured = $"快照 {quota.CapturedAt.LocalDateTime:MM/dd HH:mm:ss}";
        PrimaryPercent = quota.Primary?.RemainingPercent ?? 0;
        SecondaryPercent = quota.Secondary?.RemainingPercent ?? 0;
        PrimaryText = quota.Primary?.RemainingPercent is { } primary ? $"{primary:0.#}%" : "未知";
        SecondaryText = quota.Secondary?.RemainingPercent is { } secondary ? $"{secondary:0.#}%" : "—";
        PrimaryReset = ResetText("主窗口", quota.Primary);
        SecondaryReset = quota.Secondary is null ? "无次窗口" : ResetText("次窗口", quota.Secondary);
    }

    private static string ResetText(string name, RateWindowView? window) => window is null
        ? $"{name}无数据"
        : $"{name} · {window.WindowMinutes:N0} 分钟 · 重置 {window.ResetsAtUtc?.LocalDateTime.ToString("MM/dd HH:mm") ?? "未知"}";

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? property = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(property);
        return true;
    }

    private void Raise([CallerMemberName] string? property = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}
