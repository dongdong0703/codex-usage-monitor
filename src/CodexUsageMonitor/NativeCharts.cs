using System.Collections;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace CodexUsageMonitor;

internal delegate void DateInvokedEventHandler(object sender, DateInvokedEventArgs e);
internal delegate void MonthInvokedEventHandler(object sender, MonthInvokedEventArgs e);

internal sealed class DateInvokedEventArgs(RoutedEvent routedEvent, DateOnly date) : RoutedEventArgs(routedEvent)
{
    public DateOnly Date { get; } = date;
}

internal sealed class MonthInvokedEventArgs(RoutedEvent routedEvent, int year, int month) : RoutedEventArgs(routedEvent)
{
    public int Year { get; } = year;
    public int Month { get; } = month;
}

internal sealed class QuotaRing : FrameworkElement
{
    public static readonly DependencyProperty PrimaryPercentProperty = DependencyProperty.Register(
        nameof(PrimaryPercent), typeof(double), typeof(QuotaRing), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty SecondaryPercentProperty = DependencyProperty.Register(
        nameof(SecondaryPercent), typeof(double), typeof(QuotaRing), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty PrimaryBrushProperty = DependencyProperty.Register(
        nameof(PrimaryBrush), typeof(Brush), typeof(QuotaRing), new FrameworkPropertyMetadata(Brushes.MediumSlateBlue, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty SecondaryBrushProperty = DependencyProperty.Register(
        nameof(SecondaryBrush), typeof(Brush), typeof(QuotaRing), new FrameworkPropertyMetadata(Brushes.CornflowerBlue, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty TrackBrushProperty = DependencyProperty.Register(
        nameof(TrackBrush), typeof(Brush), typeof(QuotaRing), new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromArgb(30, 80, 80, 100)), FrameworkPropertyMetadataOptions.AffectsRender));

    public double PrimaryPercent { get => (double)GetValue(PrimaryPercentProperty); set => SetValue(PrimaryPercentProperty, value); }
    public double SecondaryPercent { get => (double)GetValue(SecondaryPercentProperty); set => SetValue(SecondaryPercentProperty, value); }
    public Brush PrimaryBrush { get => (Brush)GetValue(PrimaryBrushProperty); set => SetValue(PrimaryBrushProperty, value); }
    public Brush SecondaryBrush { get => (Brush)GetValue(SecondaryBrushProperty); set => SetValue(SecondaryBrushProperty, value); }
    public Brush TrackBrush { get => (Brush)GetValue(TrackBrushProperty); set => SetValue(TrackBrushProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var size = Math.Max(0, Math.Min(ActualWidth, ActualHeight) - 16);
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        DrawRing(dc, center, size / 2, 10, PrimaryPercent, PrimaryBrush);
        DrawRing(dc, center, size / 2 - 17, 7, SecondaryPercent, SecondaryBrush);
    }

    private void DrawRing(DrawingContext dc, Point center, double radius, double thickness, double percent, Brush brush)
    {
        if (radius <= 0) return;
        dc.DrawEllipse(null, new Pen(TrackBrush, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, center, radius, radius);
        var value = Math.Clamp(percent, 0, 100);
        if (value <= 0) return;
        if (value >= 99.999)
        {
            dc.DrawEllipse(null, new Pen(brush, thickness), center, radius, radius);
            return;
        }
        var end = -90d + 360d * value / 100d;
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(PointAt(center, radius, -90), false, false);
            context.ArcTo(PointAt(center, radius, end), new Size(radius, radius), 0, value > 50,
                SweepDirection.Clockwise, true, false);
        }
        geometry.Freeze();
        dc.DrawGeometry(null, new Pen(brush, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, geometry);
    }

    private static Point PointAt(Point center, double radius, double degrees)
    {
        var radians = degrees * Math.PI / 180d;
        return new Point(center.X + radius * Math.Cos(radians), center.Y + radius * Math.Sin(radians));
    }
}

internal sealed class TokenLineChart : FrameworkElement
{
    public static readonly DependencyProperty ItemsSourceProperty = DependencyProperty.Register(
        nameof(ItemsSource), typeof(IEnumerable), typeof(TokenLineChart), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty MetricProperty = DependencyProperty.Register(
        nameof(Metric), typeof(string), typeof(TokenLineChart), new FrameworkPropertyMetadata("total", FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty LineBrushProperty = DependencyProperty.Register(
        nameof(LineBrush), typeof(Brush), typeof(TokenLineChart), new FrameworkPropertyMetadata(Brushes.MediumSlateBlue, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty GridBrushProperty = DependencyProperty.Register(
        nameof(GridBrush), typeof(Brush), typeof(TokenLineChart), new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromArgb(28, 70, 70, 90)), FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty LabelBrushProperty = DependencyProperty.Register(
        nameof(LabelBrush), typeof(Brush), typeof(TokenLineChart), new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty SelectedDateProperty = DependencyProperty.Register(
        nameof(SelectedDate), typeof(DateOnly?), typeof(TokenLineChart), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly RoutedEvent DateInvokedEvent = EventManager.RegisterRoutedEvent(
        nameof(DateInvoked), RoutingStrategy.Bubble, typeof(DateInvokedEventHandler), typeof(TokenLineChart));

    private readonly List<(Point Point, DailyUsageRow Row)> _points = [];
    private Rect _plotArea;
    private int _hoveredIndex = -1;

    public IEnumerable? ItemsSource { get => (IEnumerable?)GetValue(ItemsSourceProperty); set => SetValue(ItemsSourceProperty, value); }
    public string Metric { get => (string)GetValue(MetricProperty); set => SetValue(MetricProperty, value); }
    public Brush LineBrush { get => (Brush)GetValue(LineBrushProperty); set => SetValue(LineBrushProperty, value); }
    public Brush GridBrush { get => (Brush)GetValue(GridBrushProperty); set => SetValue(GridBrushProperty, value); }
    public Brush LabelBrush { get => (Brush)GetValue(LabelBrushProperty); set => SetValue(LabelBrushProperty, value); }
    public DateOnly? SelectedDate { get => (DateOnly?)GetValue(SelectedDateProperty); set => SetValue(SelectedDateProperty, value); }

    public event DateInvokedEventHandler DateInvoked
    {
        add => AddHandler(DateInvokedEvent, value);
        remove => RemoveHandler(DateInvokedEvent, value);
    }

    public TokenLineChart()
    {
        Focusable = true;
        AutomationProperties.SetName(this, "Token 趋势图");
        MouseMove += OnMouseMove;
        MouseLeave += (_, _) => { _hoveredIndex = -1; Cursor = Cursors.Arrow; InvalidateVisual(); };
        MouseLeftButtonDown += OnMouseLeftButtonDown;
        KeyDown += OnKeyDown;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        _points.Clear();
        var rows = ItemsSource?.Cast<object>().OfType<DailyUsageRow>().OrderBy(x => x.Date).ToArray() ?? [];
        _plotArea = new Rect(42, 10, Math.Max(1, ActualWidth - 54), Math.Max(1, ActualHeight - 37));
        var gridPen = new Pen(GridBrush, 1);
        for (var i = 0; i <= 4; i++)
        {
            var y = _plotArea.Top + _plotArea.Height * i / 4d;
            dc.DrawLine(gridPen, new Point(_plotArea.Left, y), new Point(_plotArea.Right, y));
        }
        if (rows.Length == 0)
        {
            DrawText(dc, "暂无趋势数据", new Point(_plotArea.Left + 8, _plotArea.Top + 12), 12, LabelBrush);
            return;
        }

        var values = rows.Select(Value).ToArray();
        var max = Math.Max(1, values.Max());
        var lineGeometry = new StreamGeometry();
        using (var context = lineGeometry.Open())
        {
            for (var i = 0; i < rows.Length; i++)
            {
                var x = rows.Length == 1 ? _plotArea.Left + _plotArea.Width / 2 : _plotArea.Left + _plotArea.Width * i / (rows.Length - 1d);
                var y = _plotArea.Bottom - _plotArea.Height * values[i] / max;
                var point = new Point(x, y);
                _points.Add((point, rows[i]));
                if (i == 0) context.BeginFigure(point, false, false); else context.LineTo(point, true, false);
            }
        }
        lineGeometry.Freeze();

        if (_points.Count > 1)
        {
            var fillGeometry = new StreamGeometry();
            using (var context = fillGeometry.Open())
            {
                context.BeginFigure(new Point(_points[0].Point.X, _plotArea.Bottom), true, true);
                context.LineTo(_points[0].Point, true, false);
                foreach (var point in _points.Skip(1)) context.LineTo(point.Point, true, false);
                context.LineTo(new Point(_points[^1].Point.X, _plotArea.Bottom), true, false);
            }
            fillGeometry.Freeze();
            var color = BrushColor(LineBrush, Color.FromRgb(105, 82, 232));
            dc.DrawGeometry(new LinearGradientBrush(Color.FromArgb(48, color.R, color.G, color.B), Color.FromArgb(2, color.R, color.G, color.B), 90), null, fillGeometry);
        }

        dc.DrawGeometry(null, new Pen(LineBrush, 2.2) { LineJoin = PenLineJoin.Round }, lineGeometry);
        foreach (var point in _points) dc.DrawEllipse(LineBrush, null, point.Point, 2.8, 2.8);

        var selectedIndex = SelectedDate is { } selected ? _points.FindIndex(x => x.Row.Date == selected) : -1;
        if (_hoveredIndex >= 0 && _hoveredIndex < _points.Count)
        {
            var hover = _points[_hoveredIndex];
            dc.DrawLine(new Pen(LineBrush, 1) { DashStyle = DashStyles.Dash },
                new Point(hover.Point.X, _plotArea.Top), new Point(hover.Point.X, _plotArea.Bottom));
            dc.DrawEllipse(Brushes.White, new Pen(LineBrush, 2), hover.Point, 5, 5);
        }
        if (selectedIndex >= 0)
        {
            var selectedPoint = _points[selectedIndex];
            dc.DrawEllipse(null, new Pen(LineBrush, 2), selectedPoint.Point, 7, 7);
        }

        var first = rows.First().Date.ToString("MM/dd", CultureInfo.CurrentCulture);
        var last = rows.Last().Date.ToString("MM/dd", CultureInfo.CurrentCulture);
        DrawText(dc, first, new Point(_plotArea.Left, _plotArea.Bottom + 6), 10, LabelBrush);
        var lastWidth = Measure(last, 10).Width;
        DrawText(dc, last, new Point(_plotArea.Right - lastWidth, _plotArea.Bottom + 6), 10, LabelBrush);
        DrawText(dc, NumberFormatter.Compact(max), new Point(2, _plotArea.Top - 4), 10, LabelBrush);
        if (IsKeyboardFocused) dc.DrawRoundedRectangle(null, new Pen(LineBrush, 1), new Rect(1, 1, Math.Max(0, ActualWidth - 2), Math.Max(0, ActualHeight - 2)), 6, 6);
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (_points.Count == 0) return;
        var position = e.GetPosition(this);
        if (!_plotArea.Contains(position))
        {
            if (_hoveredIndex != -1) { _hoveredIndex = -1; InvalidateVisual(); }
            Cursor = Cursors.Arrow;
            return;
        }
        var nearest = Enumerable.Range(0, _points.Count).MinBy(i => Math.Abs(_points[i].Point.X - position.X));
        if (_hoveredIndex != nearest) { _hoveredIndex = nearest; InvalidateVisual(); }
        Cursor = Cursors.Hand;
        ToolTip = Tooltip(_points[nearest].Row);
    }

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        Focus();
        if (_hoveredIndex < 0 || _hoveredIndex >= _points.Count) return;
        Invoke(_points[_hoveredIndex].Row.Date);
        e.Handled = true;
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (_points.Count == 0) return;
        var current = SelectedDate is { } selected ? _points.FindIndex(x => x.Row.Date == selected) : _hoveredIndex;
        if (current < 0) current = 0;
        if (e.Key is Key.Left or Key.Down) current = Math.Max(0, current - 1);
        else if (e.Key is Key.Right or Key.Up) current = Math.Min(_points.Count - 1, current + 1);
        else if (e.Key == Key.Enter) { Invoke(_points[current].Row.Date); e.Handled = true; return; }
        else if (e.Key == Key.Escape) { SelectedDate = null; _hoveredIndex = -1; InvalidateVisual(); e.Handled = true; return; }
        else return;
        SelectedDate = _points[current].Row.Date;
        _hoveredIndex = current;
        ToolTip = Tooltip(_points[current].Row);
        AutomationProperties.SetHelpText(this, Tooltip(_points[current].Row).Replace('\n', ' '));
        InvalidateVisual();
        e.Handled = true;
    }

    private void Invoke(DateOnly date)
    {
        SelectedDate = date;
        var row = _points.FirstOrDefault(x => x.Row.Date == date).Row;
        if (row is not null) AutomationProperties.SetHelpText(this, Tooltip(row).Replace('\n', ' '));
        RaiseEvent(new DateInvokedEventArgs(DateInvokedEvent, date));
    }

    private string Tooltip(DailyUsageRow row) => $"{row.Date:yyyy-MM-dd}\n输入 {row.Tokens.Input:N0} · 缓存 {row.Tokens.CachedInput:N0}\n输出 {row.Tokens.Output:N0} · 推理 {row.Tokens.Reasoning:N0}\n总计 {row.Tokens.Total:N0} Token · {row.Calls:N0} 次调用";

    private long Value(DailyUsageRow row) => Metric.ToLowerInvariant() switch
    {
        "input" => row.Tokens.Input,
        "output" => row.Tokens.Output,
        _ => row.Tokens.Total
    };

    private void DrawText(DrawingContext dc, string text, Point point, double size, Brush brush) => dc.DrawText(CreateText(text, size, brush), point);

    private Size Measure(string text, double size)
    {
        var formatted = CreateText(text, size, LabelBrush);
        return new Size(formatted.Width, formatted.Height);
    }

    private FormattedText CreateText(string text, double size, Brush brush) => new(
        text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
        new Typeface("Segoe UI Variable Text"), size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    private static Color BrushColor(Brush brush, Color fallback) => brush is SolidColorBrush solid ? solid.Color : fallback;
}

internal sealed class UsageHeatmap : FrameworkElement
{
    public static readonly DependencyProperty ItemsSourceProperty = DependencyProperty.Register(
        nameof(ItemsSource), typeof(IEnumerable), typeof(UsageHeatmap), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty AccentBrushProperty = DependencyProperty.Register(
        nameof(AccentBrush), typeof(Brush), typeof(UsageHeatmap), new FrameworkPropertyMetadata(Brushes.MediumSlateBlue, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty EmptyBrushProperty = DependencyProperty.Register(
        nameof(EmptyBrush), typeof(Brush), typeof(UsageHeatmap), new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromArgb(22, 70, 70, 90)), FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty LabelBrushProperty = DependencyProperty.Register(
        nameof(LabelBrush), typeof(Brush), typeof(UsageHeatmap), new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty SelectedDateProperty = DependencyProperty.Register(
        nameof(SelectedDate), typeof(DateOnly?), typeof(UsageHeatmap), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly RoutedEvent DateInvokedEvent = EventManager.RegisterRoutedEvent(
        nameof(DateInvoked), RoutingStrategy.Bubble, typeof(DateInvokedEventHandler), typeof(UsageHeatmap));
    public static readonly RoutedEvent MonthInvokedEvent = EventManager.RegisterRoutedEvent(
        nameof(MonthInvoked), RoutingStrategy.Bubble, typeof(MonthInvokedEventHandler), typeof(UsageHeatmap));

    private readonly List<HeatCell> _cells = [];
    private readonly List<MonthLabel> _months = [];
    private DateOnly? _hoveredDate;
    private DateOnly? _hoveredMonth;

    private sealed record HeatCell(Rect Rect, DateOnly Date, DailyUsageRow? Row);
    private sealed record MonthLabel(Rect Rect, DateOnly Month);

    public IEnumerable? ItemsSource { get => (IEnumerable?)GetValue(ItemsSourceProperty); set => SetValue(ItemsSourceProperty, value); }
    public Brush AccentBrush { get => (Brush)GetValue(AccentBrushProperty); set => SetValue(AccentBrushProperty, value); }
    public Brush EmptyBrush { get => (Brush)GetValue(EmptyBrushProperty); set => SetValue(EmptyBrushProperty, value); }
    public Brush LabelBrush { get => (Brush)GetValue(LabelBrushProperty); set => SetValue(LabelBrushProperty, value); }
    public DateOnly? SelectedDate { get => (DateOnly?)GetValue(SelectedDateProperty); set => SetValue(SelectedDateProperty, value); }

    public event DateInvokedEventHandler DateInvoked
    {
        add => AddHandler(DateInvokedEvent, value);
        remove => RemoveHandler(DateInvokedEvent, value);
    }

    public event MonthInvokedEventHandler MonthInvoked
    {
        add => AddHandler(MonthInvokedEvent, value);
        remove => RemoveHandler(MonthInvokedEvent, value);
    }

    public UsageHeatmap()
    {
        Focusable = true;
        AutomationProperties.SetName(this, "最近半年 Token 热力图");
        AutomationProperties.SetHelpText(this, "使用方向键选择日期，按 Enter 打开 Token 活动。月份标题也可以点击。");
        MouseMove += OnMouseMove;
        MouseLeave += (_, _) => { _hoveredDate = _hoveredMonth = null; Cursor = Cursors.Arrow; InvalidateVisual(); };
        MouseLeftButtonDown += OnMouseLeftButtonDown;
        KeyDown += OnKeyDown;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        _cells.Clear();
        _months.Clear();
        var rows = ItemsSource?.Cast<object>().OfType<DailyUsageRow>().ToDictionary(x => x.Date)
            ?? new Dictionary<DateOnly, DailyUsageRow>();
        var end = DateOnly.FromDateTime(DateTime.Today);
        var start = end.AddDays(-182);
        while (start.DayOfWeek != DayOfWeek.Monday) start = start.AddDays(-1);
        var totalDays = end.DayNumber - start.DayNumber + 1;
        var weeks = Math.Max(1, (int)Math.Ceiling(totalDays / 7d));
        var gap = 3d;
        var labelTop = 22d;
        var cell = Math.Clamp((ActualWidth - 8 - (weeks - 1) * gap) / weeks, 5, 13);
        var max = Math.Max(1, rows.Values.Select(x => x.Tokens.Total).DefaultIfEmpty(0).Max());
        DateOnly? lastMonth = null;

        for (var day = start; day <= end; day = day.AddDays(1))
        {
            var offset = day.DayNumber - start.DayNumber;
            var week = offset / 7;
            var weekday = offset % 7;
            var rect = new Rect(week * (cell + gap), labelTop + weekday * (cell + gap), cell, cell);
            rows.TryGetValue(day, out var row);
            var brush = row is null || row.Tokens.Total <= 0 ? EmptyBrush : HeatBrush(row.Tokens.Total / (double)max);
            var drawRect = rect;
            if (_hoveredDate == day) drawRect.Inflate(1.1, 1.1);
            var radius = Math.Min(3, cell / 3);
            dc.DrawRoundedRectangle(brush, null, drawRect, radius, radius);
            if (SelectedDate == day) dc.DrawRoundedRectangle(null, new Pen(AccentBrush, 2), drawRect, radius, radius);
            else if (_hoveredDate == day) dc.DrawRoundedRectangle(null, new Pen(AccentBrush, 1.2), drawRect, radius, radius);
            _cells.Add(new HeatCell(rect, day, row));
            if (day.Day <= 7 && (lastMonth is null || lastMonth.Value.Month != day.Month || lastMonth.Value.Year != day.Year))
            {
                var text = day.ToString("M月", CultureInfo.CurrentCulture);
                var textWidth = Measure(text, 10).Width;
                var month = new DateOnly(day.Year, day.Month, 1);
                _months.Add(new MonthLabel(new Rect(rect.Left - 3, 0, textWidth + 8, 18), month));
                DrawText(dc, text, new Point(rect.Left, 2), 10, _hoveredMonth == month ? AccentBrush : LabelBrush);
                lastMonth = day;
            }
        }
        if (IsKeyboardFocused) dc.DrawRoundedRectangle(null, new Pen(AccentBrush, 1), new Rect(1, 1, Math.Max(0, ActualWidth - 2), Math.Max(0, ActualHeight - 2)), 6, 6);
    }

    private Brush HeatBrush(double ratio)
    {
        var color = AccentBrush is SolidColorBrush solid ? solid.Color : Color.FromRgb(105, 82, 232);
        return new SolidColorBrush(Color.FromArgb((byte)(62 + 193 * Math.Clamp(ratio, 0, 1)), color.R, color.G, color.B));
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        var position = e.GetPosition(this);
        var month = _months.FirstOrDefault(x => x.Rect.Contains(position));
        var cell = _cells.FirstOrDefault(x => x.Rect.Contains(position));
        var nextMonth = month?.Month;
        var nextDate = cell?.Date;
        if (_hoveredDate != nextDate || _hoveredMonth != nextMonth)
        {
            _hoveredDate = nextDate;
            _hoveredMonth = nextMonth;
            InvalidateVisual();
        }
        Cursor = cell is not null || month is not null ? Cursors.Hand : Cursors.Arrow;
        if (cell is not null) ToolTip = Tooltip(cell);
        else if (month is not null) ToolTip = $"打开 {month.Month:yyyy年M月}趋势";
    }

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        Focus();
        var position = e.GetPosition(this);
        var month = _months.FirstOrDefault(x => x.Rect.Contains(position));
        if (month is not null)
        {
            RaiseEvent(new MonthInvokedEventArgs(MonthInvokedEvent, month.Month.Year, month.Month.Month));
            e.Handled = true;
            return;
        }
        var cell = _cells.FirstOrDefault(x => x.Rect.Contains(position));
        if (cell is null) return;
        Invoke(cell.Date);
        e.Handled = true;
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (_cells.Count == 0) return;
        var current = SelectedDate ?? _hoveredDate ?? _cells[^1].Date;
        DateOnly next;
        if (e.Key == Key.Left) next = current.AddDays(-7);
        else if (e.Key == Key.Right) next = current.AddDays(7);
        else if (e.Key == Key.Up) next = current.AddDays(-1);
        else if (e.Key == Key.Down) next = current.AddDays(1);
        else if (e.Key == Key.Enter) { Invoke(current); e.Handled = true; return; }
        else if (e.Key == Key.Escape) { SelectedDate = null; _hoveredDate = null; InvalidateVisual(); e.Handled = true; return; }
        else return;
        next = next < _cells[0].Date ? _cells[0].Date : next > _cells[^1].Date ? _cells[^1].Date : next;
        SelectedDate = next;
        _hoveredDate = next;
        var cell = _cells.First(x => x.Date == next);
        ToolTip = Tooltip(cell);
        AutomationProperties.SetHelpText(this, Tooltip(cell).Replace('\n', ' '));
        InvalidateVisual();
        e.Handled = true;
    }

    private void Invoke(DateOnly date)
    {
        SelectedDate = date;
        var cell = _cells.FirstOrDefault(x => x.Date == date);
        if (cell is not null) AutomationProperties.SetHelpText(this, Tooltip(cell).Replace('\n', ' '));
        RaiseEvent(new DateInvokedEventArgs(DateInvokedEvent, date));
    }

    private static string Tooltip(HeatCell cell) => cell.Row is null
        ? $"{cell.Date:yyyy-MM-dd}\n0 Token · 0 次调用"
        : $"{cell.Date:yyyy-MM-dd}\n输入 {cell.Row.Tokens.Input:N0} · 缓存 {cell.Row.Tokens.CachedInput:N0}\n输出 {cell.Row.Tokens.Output:N0} · 推理 {cell.Row.Tokens.Reasoning:N0}\n总计 {cell.Row.Tokens.Total:N0} Token · {cell.Row.Calls:N0} 次调用";

    private void DrawText(DrawingContext dc, string text, Point point, double size, Brush brush) => dc.DrawText(CreateText(text, size, brush), point);

    private Size Measure(string text, double size)
    {
        var formatted = CreateText(text, size, LabelBrush);
        return new Size(formatted.Width, formatted.Height);
    }

    private FormattedText CreateText(string text, double size, Brush brush) => new(
        text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Segoe UI Variable Text"), size, brush,
        VisualTreeHelper.GetDpi(this).PixelsPerDip);
}
