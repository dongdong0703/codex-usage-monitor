using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using WinForms = System.Windows.Forms;

namespace CodexUsageMonitor;

internal sealed class DesktopHost : IDisposable
{
    private readonly System.Windows.Application _application;
    private readonly Mutex _mutex;
    private readonly bool _ownsMutex;
    private readonly UsageService _service = new();
    private readonly MainWindow? _window;
    private readonly TrayIpcServer? _ipc;
    private readonly WinForms.NotifyIcon? _notify;
    private readonly WinForms.ToolStripMenuItem? _quotaItem;
    private readonly WinForms.ToolStripMenuItem? _todayItem;
    private readonly WinForms.ToolStripMenuItem? _autostartItem;
    private readonly DispatcherTimer? _timer;
    private readonly List<FileSystemWatcher> _watchers = [];
    private Icon? _dynamicIcon;
    private int _scanning;
    private volatile bool _scanRequested = true;
    private bool _shuttingDown;
    private DateTimeOffset? _lastAlertSnapshot;

    public DesktopHost(System.Windows.Application application, bool showWindow)
    {
        _application = application;
        _mutex = new Mutex(true, "Local\\CodexUsageMonitor.Tray", out _ownsMutex);
        if (!_ownsMutex) return;

        _window = new MainWindow(_service);
        _ipc = new TrayIpcServer(ShowWindowAsync, () => ScanAndUpdateAsync(true), Shutdown, () => _window.IsDashboardVisible);

        _quotaItem = new WinForms.ToolStripMenuItem("配额快照：正在读取…") { Enabled = false };
        _todayItem = new WinForms.ToolStripMenuItem("今日 Token：正在读取…") { Enabled = false };
        _autostartItem = new WinForms.ToolStripMenuItem("随 Windows 启动") { Checked = Installer.IsAutostartEnabled(), CheckOnClick = true };
        _autostartItem.CheckedChanged += (_, _) =>
        {
            try { Installer.SetAutostart(_autostartItem.Checked); }
            catch (Exception ex) { ShowMessage(ex.Message, "开机启动设置失败", WinForms.MessageBoxIcon.Error); }
        };

        var menu = new WinForms.ContextMenuStrip();
        menu.Items.AddRange([
            _quotaItem, _todayItem, new WinForms.ToolStripSeparator(),
            Item("打开原生仪表盘", async (_, _) => await ShowWindowAsync()),
            Item("立即扫描", async (_, _) => await ScanAndUpdateAsync(true)),
            Item("导出今日 CSV", async (_, _) => await ExportTodayAsync()),
            Item("诊断", async (_, _) => await ShowDiagnosticsAsync()),
            new WinForms.ToolStripSeparator(), _autostartItem,
            Item("退出", (_, _) => Shutdown())
        ]);

        _notify = new WinForms.NotifyIcon
        {
            Text = "Codex 用量监控",
            Icon = SystemIcons.Application,
            ContextMenuStrip = menu,
            Visible = true
        };
        _notify.DoubleClick += async (_, _) => await ShowWindowAsync();

        CreateWatchers();
        _timer = new DispatcherTimer(DispatcherPriority.Background, _application.Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(10),
            IsEnabled = true
        };
        _timer.Tick += async (_, _) => await ScanAndUpdateAsync(_scanRequested);
        if (showWindow) _window.ShowAndActivate();
        _ = ScanAndUpdateAsync(true);
    }

    public bool IsPrimary => _ownsMutex;

    private static WinForms.ToolStripMenuItem Item(string text, EventHandler handler)
    {
        var item = new WinForms.ToolStripMenuItem(text);
        item.Click += handler;
        return item;
    }

    private void CreateWatchers()
    {
        foreach (var path in new[] { Path.Combine(AppPaths.CodexHome, "sessions"), Path.Combine(AppPaths.CodexHome, "archived_sessions") })
        {
            if (!Directory.Exists(path)) continue;
            try
            {
                var watcher = new FileSystemWatcher(path, "*.jsonl")
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                    EnableRaisingEvents = true
                };
                FileSystemEventHandler changed = (_, _) => _scanRequested = true;
                RenamedEventHandler renamed = (_, _) => _scanRequested = true;
                watcher.Changed += changed;
                watcher.Created += changed;
                watcher.Deleted += changed;
                watcher.Renamed += renamed;
                _watchers.Add(watcher);
            }
            catch { }
        }
    }

    private async Task ScanAndUpdateAsync(bool force = false)
    {
        if (!_ownsMutex || Interlocked.Exchange(ref _scanning, 1) != 0) return;
        try
        {
            _scanRequested = false;
            var data = await _service.GetDatasetAsync(force);
            var overview = await _service.GetOverviewAsync("today");
            _todayItem!.Text = $"今日 Token：{overview.Totals.Tokens.Total:N0}";
            UpdateQuota(data.Quota);
            if (_window?.IsDashboardVisible == true) await _window.RefreshAsync(false);
        }
        catch (Exception ex)
        {
            if (_quotaItem is not null) _quotaItem.Text = "扫描失败：" + ex.Message;
            SetIcon(Color.Gray);
        }
        finally { Interlocked.Exchange(ref _scanning, 0); }
    }

    private void UpdateQuota(QuotaSnapshot? quota)
    {
        if (quota is null)
        {
            _quotaItem!.Text = "配额快照：无数据";
            SetIcon(Color.Gray);
        }
        else
        {
            var freshness = quota.Freshness(DateTimeOffset.Now);
            var remaining = freshness == "expired" ? null : quota.Primary?.RemainingPercent;
            _quotaItem!.Text = remaining is null
                ? $"配额快照：未知（{FreshnessLabel(freshness)}）"
                : $"配额剩余：{remaining:0.#}%（{FreshnessLabel(freshness)}）";
            SetIcon(freshness == "expired" ? Color.Gray : remaining <= 5 ? Color.Crimson : remaining <= 20 ? Color.Goldenrod : Color.MediumSeaGreen);
            MaybeAlert(quota, remaining);
        }
        if (_notify is not null)
        {
            var text = _quotaItem.Text + "\n" + _todayItem!.Text;
            _notify.Text = text[..Math.Min(127, text.Length)];
        }
    }

    private void MaybeAlert(QuotaSnapshot quota, double? remaining)
    {
        if (remaining is null || _lastAlertSnapshot == quota.CapturedAt) return;
        _lastAlertSnapshot = quota.CapturedAt;
        var threshold = MonitorConfigStore.Load().AlertThresholds.Where(x => remaining <= x).OrderBy(x => x).FirstOrDefault();
        if (threshold <= 0) return;
        _notify?.ShowBalloonTip(5000, "Codex 配额提醒", $"最近本地快照显示主窗口剩余 {remaining:0.#}%（阈值 {threshold:0.#}%）。", WinForms.ToolTipIcon.Warning);
    }

    private Task ShowWindowAsync()
    {
        if (_window is null) return Task.CompletedTask;
        return _application.Dispatcher.InvokeAsync(_window.ShowAndActivate).Task;
    }

    private async Task ExportTodayAsync()
    {
        try
        {
            var path = await _service.ExportAsync("csv", "today", null);
            ShowMessage($"已导出：\n{path}", "Codex 用量监控", WinForms.MessageBoxIcon.Information);
        }
        catch (Exception ex) { ShowMessage(ex.Message, "导出失败", WinForms.MessageBoxIcon.Error); }
    }

    private async Task ShowDiagnosticsAsync()
    {
        var d = await _service.DiagnoseAsync();
        var message = $"Codex 目录：{d.CodexHome}\n会话文件：{d.SessionFiles}\n线程：{d.ParsedThreads}\nToken 活动：{d.Activities}\n配额状态：{d.QuotaFreshness}\n错误：{d.Errors.Count}";
        ShowMessage(message, "Codex 用量诊断", d.IsHealthy ? WinForms.MessageBoxIcon.Information : WinForms.MessageBoxIcon.Warning);
    }

    private static void ShowMessage(string message, string title, WinForms.MessageBoxIcon icon) =>
        WinForms.MessageBox.Show(message, title, WinForms.MessageBoxButtons.OK, icon);

    private void SetIcon(Color color)
    {
        var next = IconFactory.Create(color);
        var previous = _dynamicIcon;
        _dynamicIcon = next;
        if (_notify is not null) _notify.Icon = next;
        previous?.Dispose();
    }

    private static string FreshnessLabel(string value) => value switch { "fresh" => "新鲜", "expired" => "已过重置点", _ => "较早快照" };

    public void Shutdown()
    {
        if (_shuttingDown) return;
        if (!_application.Dispatcher.CheckAccess())
        {
            _application.Dispatcher.BeginInvoke(Shutdown);
            return;
        }
        _shuttingDown = true;
        _timer?.Stop();
        if (_notify is not null) _notify.Visible = false;
        _window?.AllowCloseAndExit();
        _application.Shutdown();
    }

    public void Dispose()
    {
        _timer?.Stop();
        foreach (var watcher in _watchers) watcher.Dispose();
        _ipc?.Dispose();
        if (_notify is not null) _notify.Visible = false;
        _notify?.Dispose();
        _dynamicIcon?.Dispose();
        if (_ownsMutex) _mutex.ReleaseMutex();
        _mutex.Dispose();
    }
}

internal static class IconFactory
{
    [DllImport("user32.dll", CharSet = CharSet.Auto)] private static extern bool DestroyIcon(IntPtr handle);

    public static Icon Create(Color color)
    {
        using var bitmap = new Bitmap(32, 32);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.Clear(Color.Transparent);
            graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var shadow = new SolidBrush(Color.FromArgb(70, Color.Black));
            using var fill = new SolidBrush(color);
            using var pen = new Pen(Color.White, 2);
            graphics.FillRoundedRectangle(shadow, new Rectangle(4, 5, 25, 25), 7);
            graphics.FillRoundedRectangle(fill, new Rectangle(3, 3, 25, 25), 7);
            graphics.DrawRoundedRectangle(pen, new Rectangle(3, 3, 25, 25), 7);
            using var font = new System.Drawing.Font("Segoe UI", 12, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Pixel);
            graphics.DrawString("C", font, Brushes.White, 8, 8);
        }
        var handle = bitmap.GetHicon();
        try { return (Icon)Icon.FromHandle(handle).Clone(); }
        finally { DestroyIcon(handle); }
    }
}

internal static class GraphicsExtensions
{
    public static void FillRoundedRectangle(this Graphics graphics, Brush brush, Rectangle bounds, int radius)
    {
        using var path = Rounded(bounds, radius);
        graphics.FillPath(brush, path);
    }

    public static void DrawRoundedRectangle(this Graphics graphics, Pen pen, Rectangle bounds, int radius)
    {
        using var path = Rounded(bounds, radius);
        graphics.DrawPath(pen, path);
    }

    private static System.Drawing.Drawing2D.GraphicsPath Rounded(Rectangle bounds, int radius)
    {
        var diameter = radius * 2;
        var path = new System.Drawing.Drawing2D.GraphicsPath();
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }
}
