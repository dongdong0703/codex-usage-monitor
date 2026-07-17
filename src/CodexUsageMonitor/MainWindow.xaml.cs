using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MediaColor = System.Windows.Media.Color;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace CodexUsageMonitor;

public partial class MainWindow : Window
{
    private const int CurrentUiRevision = 2;
    private readonly DesktopViewModel _viewModel;
    private readonly DispatcherTimer? _glassSaveTimer;
    private bool _allowClose;
    private bool _loadedOnce;
    private bool _applyingTheme;
    private string _theme = "light";
    private double _glassOpacity = 0.78;
    private DateOnly? _customPeriodStart;
    private DateOnly? _customPeriodEnd;

    internal MainWindow(UsageService service)
    {
        InitializeComponent();
        _viewModel = new DesktopViewModel(service);
        DataContext = _viewModel;
        Loaded += MainWindow_Loaded;

        _glassSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _glassSaveTimer.Tick += (_, _) => { _glassSaveTimer.Stop(); SaveGlassOpacity(); };

        var config = MigrateConfig(MonitorConfigStore.Load());
        ApplyWindowPlacement(config.Window);
        ApplyTheme(config.Theme, opacityOverride: config.Theme.Equals("dark", StringComparison.OrdinalIgnoreCase)
            ? config.DarkGlassOpacity : config.LightGlassOpacity);
        AutostartCheckBox.IsChecked = Installer.IsAutostartEnabled();
        ThresholdHighBox.Text = config.AlertThresholds.ElementAtOrDefault(0).ToString("0.#");
        ThresholdLowBox.Text = config.AlertThresholds.ElementAtOrDefault(1).ToString("0.#");
        using var icon = IconFactory.Create(System.Drawing.Color.FromArgb(105, 82, 232));
        Icon = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(32, 32));
    }

    internal DesktopViewModel ViewModel => _viewModel;
    public bool IsDashboardVisible => IsVisible && WindowState != WindowState.Minimized;

    public void ShowAndActivate()
    {
        if (!IsVisible) Show();
        ShowInTaskbar = true;
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    public void HideToTray()
    {
        SaveWindowPlacement();
        Hide();
        ShowInTaskbar = false;
    }

    public void AllowCloseAndExit()
    {
        SaveWindowPlacement();
        SaveGlassOpacity();
        _allowClose = true;
        Close();
    }

    internal void CloseWithoutSaving()
    {
        _allowClose = true;
        Close();
    }

    public Task RefreshAsync(bool force = false, CancellationToken cancellationToken = default) => _viewModel.RefreshAsync(force, cancellationToken);

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        ApplyResponsiveLayout();
        if (_loadedOnce) return;
        _loadedOnce = true;
        Keyboard.ClearFocus();
        await _viewModel.RefreshAsync();
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e) => await _viewModel.RefreshAsync();

    private async void RebuildButton_Click(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(this, "将清空增量缓存并从 Codex 原始日志重新扫描。是否继续？", "重建本地索引",
            MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer == MessageBoxResult.Yes) await _viewModel.RefreshAsync(true);
    }

    private async void PeriodFilterButton_Click(object sender, RoutedEventArgs e)
    {
        var tag = (PeriodCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "30d";
        if (tag == "custom" && _customPeriodStart is { } start && _customPeriodEnd is { } end)
            await _viewModel.LoadDateRangeAsync(start, end, ProjectFilterBox.Text);
        else
            await _viewModel.LoadPeriodAsync(tag, ProjectFilterBox.Text);
    }

    private async void PeriodCardButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string period }) return;
        CustomPeriodItem.Visibility = Visibility.Collapsed;
        PeriodCombo.SelectedIndex = period switch { "today" => 0, "7d" => 1, "all" => 3, _ => 2 };
        MainTabs.SelectedItem = TrendTab;
        await _viewModel.LoadPeriodAsync(period, ProjectFilterBox.Text);
    }

    private void MetricCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TrendChart is null) return;
        TrendChart.Metric = (MetricCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "total";
    }

    private async void OverviewChart_DateInvoked(object sender, DateInvokedEventArgs e) => await OpenActivityForDateAsync(e.Date);

    private async void OverviewHeatmap_MonthInvoked(object sender, MonthInvokedEventArgs e)
    {
        _customPeriodStart = new DateOnly(e.Year, e.Month, 1);
        _customPeriodEnd = _customPeriodStart.Value.AddMonths(1).AddDays(-1);
        CustomPeriodItem.Content = $"{e.Year}年{e.Month}月";
        CustomPeriodItem.Visibility = Visibility.Visible;
        PeriodCombo.SelectedItem = CustomPeriodItem;
        MainTabs.SelectedItem = TrendTab;
        await _viewModel.LoadDateRangeAsync(_customPeriodStart.Value, _customPeriodEnd.Value, ProjectFilterBox.Text);
    }

    private async Task OpenActivityForDateAsync(DateOnly date, string? project = null)
    {
        _viewModel.SelectedOverviewDate = date;
        if (!string.IsNullOrWhiteSpace(project)) ActivityProjectBox.Text = project;
        ActivitySincePicker.SelectedDate = date.ToDateTime(TimeOnly.MinValue);
        ActivityUntilPicker.SelectedDate = date.ToDateTime(TimeOnly.MinValue);
        MainTabs.SelectedItem = ActivityTab;
        await LoadActivityFiltersAsync(0);
    }

    private async void ActivityFilterButton_Click(object sender, RoutedEventArgs e) => await LoadActivityFiltersAsync(0);

    private async Task LoadActivityFiltersAsync(int cursor)
    {
        DateTimeOffset? since = ActivitySincePicker.SelectedDate is { } start ? LocalDayStart(DateOnly.FromDateTime(start)) : null;
        DateTimeOffset? until = ActivityUntilPicker.SelectedDate is { } end ? LocalDayStart(DateOnly.FromDateTime(end).AddDays(1)) : null;
        await _viewModel.LoadActivitiesAsync(ActivityProjectBox.Text, since, until,
            ActivityModelBox.Text, ActivitySourceBox.Text, cursor);
    }

    private static DateTimeOffset LocalDayStart(DateOnly date)
    {
        var local = DateTime.SpecifyKind(date.ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified);
        return new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));
    }

    private async void ProjectsGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e) => await OpenSelectedProjectAsync();

    private async void ProjectsGrid_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        await OpenSelectedProjectAsync();
    }

    private async Task OpenSelectedProjectAsync()
    {
        if (ProjectsGrid.SelectedItem is not ProjectUsageRow project) return;
        ActivityProjectBox.Text = project.ProjectPath;
        ActivitySincePicker.SelectedDate = null;
        ActivityUntilPicker.SelectedDate = null;
        MainTabs.SelectedItem = ActivityTab;
        await LoadActivityFiltersAsync(0);
    }

    private async void NextActivityButton_Click(object sender, RoutedEventArgs e) => await _viewModel.NextActivityAsync();
    private async void PreviousActivityButton_Click(object sender, RoutedEventArgs e) => await _viewModel.PreviousActivityAsync();
    private async void ExportCsvButton_Click(object sender, RoutedEventArgs e) => await ExportAsync("csv");
    private async void ExportJsonButton_Click(object sender, RoutedEventArgs e) => await ExportAsync("json");

    private async Task ExportAsync(string format)
    {
        try
        {
            await LoadActivityFiltersAsync(_viewModel.ActivityCursor);
            var path = await _viewModel.ExportAsync(format);
            MessageBox.Show(this, $"已导出：\n{path}", "Codex 用量监控", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "导出失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void QuotaCardButton_Click(object sender, RoutedEventArgs e) => QuotaPopup.IsOpen = !QuotaPopup.IsOpen;
    private void CacheCardButton_Click(object sender, RoutedEventArgs e) => CachePopup.IsOpen = !CachePopup.IsOpen;

    private void OpenExportsButton_Click(object sender, RoutedEventArgs e)
    {
        AppPaths.EnsureDataDirectories();
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{AppPaths.ExportDirectory}\"") { UseShellExecute = true });
    }

    private void AutostartCheckBox_Click(object sender, RoutedEventArgs e)
    {
        try { Installer.SetAutostart(AutostartCheckBox.IsChecked == true); }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "开机启动设置失败", MessageBoxButton.OK, MessageBoxImage.Error);
            AutostartCheckBox.IsChecked = Installer.IsAutostartEnabled();
        }
    }

    private void SaveThresholdsButton_Click(object sender, RoutedEventArgs e)
    {
        if (!double.TryParse(ThresholdHighBox.Text, out var high) || !double.TryParse(ThresholdLowBox.Text, out var low)
            || high is <= 0 or >= 100 || low is <= 0 or >= 100)
        {
            MessageBox.Show(this, "阈值必须是 0 到 100 之间的数字。", "提醒阈值", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var thresholds = new[] { high, low }.Distinct().OrderByDescending(x => x).ToArray();
        var config = MonitorConfigStore.Load();
        MonitorConfigStore.Save(config with { AlertThresholds = thresholds });
        ThresholdHighBox.Text = thresholds.ElementAtOrDefault(0).ToString("0.#");
        ThresholdLowBox.Text = thresholds.ElementAtOrDefault(1).ToString("0.#");
        MessageBox.Show(this, "提醒阈值已保存。", "Codex 用量监控", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void ThemeButton_Click(object sender, RoutedEventArgs e)
    {
        SaveGlassOpacity();
        var next = _theme == "dark" ? "light" : "dark";
        var config = MonitorConfigStore.Load();
        var opacity = next == "dark" ? config.DarkGlassOpacity : config.LightGlassOpacity;
        ApplyTheme(next, true, opacity);
    }

    private void GlassOpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (GlassOpacityText is null) return;
        GlassOpacityText.Text = $"{e.NewValue:P0}";
        if (_applyingTheme || _glassSaveTimer is null) return;
        _glassOpacity = Math.Clamp(e.NewValue, 0.55, 0.90);
        ApplyTheme(_theme, opacityOverride: _glassOpacity);
        _glassSaveTimer.Stop();
        _glassSaveTimer.Start();
    }

    private void GlassOpacitySlider_Commit(object sender, MouseButtonEventArgs e) => SaveGlassOpacity();

    private void GlassOpacitySlider_KeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End) SaveGlassOpacity();
    }

    private void SaveGlassOpacity()
    {
        _glassSaveTimer?.Stop();
        var config = MonitorConfigStore.Load();
        var updated = _theme == "dark"
            ? config with { Theme = _theme, DarkGlassOpacity = _glassOpacity, UiRevision = CurrentUiRevision }
            : config with { Theme = _theme, LightGlassOpacity = _glassOpacity, UiRevision = CurrentUiRevision };
        MonitorConfigStore.Save(updated);
    }

    private void ApplyTheme(string? requested, bool saveTheme = false, double? opacityOverride = null)
    {
        _theme = requested?.Equals("dark", StringComparison.OrdinalIgnoreCase) == true ? "dark" : "light";
        var config = MonitorConfigStore.Load();
        _glassOpacity = Math.Clamp(opacityOverride ?? (_theme == "dark" ? config.DarkGlassOpacity : config.LightGlassOpacity), 0.55, 0.90);
        var cardAlpha = Alpha(_glassOpacity);
        var surfaceAlpha = Alpha(Math.Min(0.92, _glassOpacity + 0.07));
        var windowAlpha = Alpha(Math.Min(0.90, _glassOpacity + 0.04));

        if (_theme == "dark")
        {
            Resources["WindowBackground"] = Gradient(MediaColor.FromArgb(windowAlpha, 29, 28, 40), MediaColor.FromArgb(windowAlpha, 17, 20, 30));
            Resources["Surface"] = Brush(MediaColor.FromArgb(surfaceAlpha, 28, 29, 40));
            Resources["Card"] = Brush(MediaColor.FromArgb(cardAlpha, 38, 40, 53));
            Resources["CardAlt"] = Brush(MediaColor.FromArgb(Alpha(_glassOpacity * 0.85), 50, 53, 69));
            Resources["CardHover"] = Brush(MediaColor.FromArgb(38, 113, 91, 240));
            Resources["TextPrimary"] = Brush("#FFF4F4F8");
            Resources["TextSecondary"] = Brush("#FFAAADBD");
            Resources["BorderBrush"] = Brush("#5AFFFFFF");
            Resources["AccentSoft"] = Brush("#527B63FF");
            Resources["Track"] = Brush("#384D5162");
            ThemeButton.Content = "☀";
        }
        else
        {
            Resources["WindowBackground"] = Gradient(MediaColor.FromArgb(windowAlpha, 240, 244, 252), MediaColor.FromArgb(windowAlpha, 222, 232, 249));
            Resources["Surface"] = Brush(MediaColor.FromArgb(surfaceAlpha, 255, 255, 255));
            Resources["Card"] = Brush(MediaColor.FromArgb(cardAlpha, 255, 255, 255));
            Resources["CardAlt"] = Brush(MediaColor.FromArgb(Alpha(_glassOpacity * 0.86), 235, 241, 251));
            Resources["CardHover"] = Brush(MediaColor.FromArgb(45, 255, 255, 255));
            Resources["TextPrimary"] = Brush("#FF20202A");
            Resources["TextSecondary"] = Brush("#FF74778A");
            Resources["BorderBrush"] = Brush("#78FFFFFF");
            Resources["AccentSoft"] = Brush("#386952E8");
            Resources["Track"] = Brush("#1F677087");
            ThemeButton.Content = "☾";
        }

        _applyingTheme = true;
        GlassOpacitySlider.Value = _glassOpacity;
        GlassOpacityText.Text = $"{_glassOpacity:P0}";
        _applyingTheme = false;
        NativeBackdrop.Apply(this, _theme == "dark", _glassOpacity);
        if (saveTheme) MonitorConfigStore.Save(config with { Theme = _theme, UiRevision = CurrentUiRevision });
    }

    private static byte Alpha(double opacity) => (byte)Math.Round(Math.Clamp(opacity, 0, 1) * 255);

    private static SolidColorBrush Brush(string value) => Brush((MediaColor)ColorConverter.ConvertFromString(value));

    private static SolidColorBrush Brush(MediaColor color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static LinearGradientBrush Gradient(MediaColor start, MediaColor end)
    {
        var brush = new LinearGradientBrush(start, end, new Point(0, 0), new Point(1, 1));
        brush.Freeze();
        return brush;
    }

    private static MonitorConfig MigrateConfig(MonitorConfig config)
    {
        var light = config.LightGlassOpacity is >= 0.55 and <= 0.90 ? config.LightGlassOpacity : 0.78;
        var dark = config.DarkGlassOpacity is >= 0.55 and <= 0.90 ? config.DarkGlassOpacity : 0.70;
        var placement = config.Window;
        if (config.UiRevision < CurrentUiRevision && placement is { Width: >= 1140 })
            placement = placement with { Width = 980, Height = 640 };
        var migrated = config with { LightGlassOpacity = light, DarkGlassOpacity = dark, UiRevision = CurrentUiRevision, Window = placement };
        if (config.UiRevision != CurrentUiRevision || config.LightGlassOpacity != light || config.DarkGlassOpacity != dark || config.Window != placement)
            MonitorConfigStore.Save(migrated);
        return migrated;
    }

    private void ApplyWindowPlacement(WindowPlacement? placement)
    {
        var work = SystemParameters.WorkArea;
        Width = Math.Min(Width, Math.Max(MinWidth, work.Width - 24));
        Height = Math.Min(Height, Math.Max(MinHeight, work.Height - 24));
        if (placement is null) return;
        if (placement.Width >= MinWidth && placement.Height >= MinHeight)
        {
            Width = Math.Min(placement.Width, Math.Max(MinWidth, work.Width - 24));
            Height = Math.Min(placement.Height, Math.Max(MinHeight, work.Height - 24));
        }
        var visible = placement.Left + 80 >= SystemParameters.VirtualScreenLeft
            && placement.Left <= SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 80
            && placement.Top + 60 >= SystemParameters.VirtualScreenTop
            && placement.Top <= SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 60;
        if (visible)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = Math.Clamp(placement.Left, SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - Width);
            Top = Math.Clamp(placement.Top, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - Height);
        }
        if (placement.Maximized) WindowState = WindowState.Maximized;
    }

    private void SaveWindowPlacement()
    {
        if (!IsInitialized) return;
        var bounds = RestoreBounds;
        if (bounds.Width < MinWidth || bounds.Height < MinHeight) return;
        var config = MonitorConfigStore.Load();
        var placement = new WindowPlacement(bounds.Left, bounds.Top, bounds.Width, bounds.Height, WindowState == WindowState.Maximized);
        if (config.Window == placement) return;
        MonitorConfigStore.Save(config with { Window = placement, UiRevision = CurrentUiRevision });
    }

    private void Window_SizeChanged(object sender, SizeChangedEventArgs e) => ApplyResponsiveLayout();

    private void ApplyResponsiveLayout()
    {
        if (OverviewChartsGrid is null) return;
        var compact = ActualWidth < 940;
        QuotaColumn.Width = new GridLength(compact ? 190 : 210);
        QuotaRingHost.Width = QuotaRingHost.Height = compact ? 136 : 146;
        if (compact)
        {
            HeatmapColumn.Width = new GridLength(1, GridUnitType.Star);
            SevenDayColumn.Width = new GridLength(0);
            OverviewChartsSecondRow.Height = GridLength.Auto;
            Grid.SetRow(SevenDayChartCard, 1);
            Grid.SetColumn(SevenDayChartCard, 0);
        }
        else
        {
            HeatmapColumn.Width = new GridLength(1, GridUnitType.Star);
            SevenDayColumn.Width = new GridLength(1, GridUnitType.Star);
            OverviewChartsSecondRow.Height = new GridLength(0);
            Grid.SetRow(SevenDayChartCard, 0);
            Grid.SetColumn(SevenDayChartCard, 1);
        }
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if (e.ClickCount == 2) WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        else DragMove();
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        SaveWindowPlacement();
        SaveGlassOpacity();
        if (_allowClose) return;
        e.Cancel = true;
        HideToTray();
    }

    private void Window_SourceInitialized(object? sender, EventArgs e) => NativeBackdrop.Apply(this, _theme == "dark", _glassOpacity);
}

internal static class NativeBackdrop
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaSystemBackdropType = 38;
    private const int WcaAccentPolicy = 19;
    private const int AccentDisabled = 0;
    private const int AccentEnableAcrylicBlurBehind = 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct AccentPolicy { public int AccentState; public int AccentFlags; public uint GradientColor; public int AnimationId; }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowCompositionAttributeData { public int Attribute; public IntPtr Data; public int SizeOfData; }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("user32.dll")]
    private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WindowCompositionAttributeData data);

    public static void Apply(Window window, bool dark, double opacity)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763) || handle == IntPtr.Zero) return;
        try
        {
            var darkValue = dark ? 1 : 0;
            DwmSetWindowAttribute(handle, DwmwaUseImmersiveDarkMode, ref darkValue, sizeof(int));
            var corner = 2;
            DwmSetWindowAttribute(handle, DwmwaWindowCornerPreference, ref corner, sizeof(int));
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            {
                var backdrop = SystemParameters.HighContrast ? 1 : 2;
                DwmSetWindowAttribute(handle, DwmwaSystemBackdropType, ref backdrop, sizeof(int));
            }
            else
            {
                ApplyWindows10Acrylic(handle, dark, opacity, !SystemParameters.HighContrast);
            }
        }
        catch { }
    }

    private static void ApplyWindows10Acrylic(IntPtr handle, bool dark, double opacity, bool enabled)
    {
        var tint = dark ? (R: (byte)24, G: (byte)25, B: (byte)35) : (R: (byte)238, G: (byte)243, B: (byte)251);
        var alpha = (byte)Math.Round(Math.Clamp(opacity - 0.18, 0.28, 0.70) * 255);
        var policy = new AccentPolicy
        {
            AccentState = enabled ? AccentEnableAcrylicBlurBehind : AccentDisabled,
            AccentFlags = enabled ? 2 : 0,
            GradientColor = (uint)(alpha << 24 | tint.B << 16 | tint.G << 8 | tint.R)
        };
        var size = Marshal.SizeOf<AccentPolicy>();
        var pointer = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(policy, pointer, false);
            var data = new WindowCompositionAttributeData { Attribute = WcaAccentPolicy, Data = pointer, SizeOfData = size };
            SetWindowCompositionAttribute(handle, ref data);
        }
        finally { Marshal.FreeHGlobal(pointer); }
    }
}
