using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Microsoft.Windows.ApplicationModel.Resources;
using TokenUsage.App.ViewModels;
using TokenUsage.App.ViewModels.Reports;
using Windows.Foundation;
using Windows.System;
using Windows.UI;

namespace TokenUsage.App.Controls;

/// <summary>Shared drawing for the report charts: redraw on data, size, and theme changes.</summary>
public abstract class ReportChart : Canvas
{
    private readonly TextBlock _labelMeasure = new() { FontSize = 12 };
    public static readonly DependencyProperty DataProperty = DependencyProperty.Register(
        nameof(Data), typeof(object), typeof(ReportChart),
        new PropertyMetadata(null, (chart, _) => ((ReportChart)chart).Redraw()));

    protected ReportChart()
    {
        SizeChanged += (_, _) => Redraw();
        ActualThemeChanged += (_, _) => Redraw();
    }

    public object? Data
    {
        get => GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    protected bool Dark => ActualTheme == ElementTheme.Dark;
    protected Color Text => Dark ? Color.FromArgb(255, 242, 242, 242) : Color.FromArgb(255, 17, 17, 17);
    protected Color Muted => Dark ? Color.FromArgb(255, 156, 156, 156) : Color.FromArgb(255, 107, 107, 107);
    protected Color Faint => Dark ? Color.FromArgb(255, 115, 115, 115) : Color.FromArgb(255, 137, 137, 137);
    protected Color GridLine => Dark ? Color.FromArgb(26, 255, 255, 255) : Color.FromArgb(18, 0, 0, 0);
    protected Color Warning => Dark ? Color.FromArgb(255, 227, 169, 58) : Color.FromArgb(255, 138, 90, 0);
    protected Color Critical => Dark ? Color.FromArgb(255, 240, 128, 143) : Color.FromArgb(255, 176, 42, 66);

    protected Color ToneColor(ReportTone tone) => tone switch
    {
        ReportTone.Critical => Critical,
        ReportTone.Warning or ReportTone.Up => Warning,
        _ => Muted,
    };

    private void Redraw()
    {
        Children.Clear();
        if (Data is not null && ActualWidth > 20 && ActualHeight > 20)
            Draw(ActualWidth, ActualHeight);
    }

    protected abstract void Draw(double width, double height);

    protected void Line(double x1, double y1, double x2, double y2, Color color, double thickness = 1, bool dashed = false) =>
        Children.Add(new Line
        {
            X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, Stroke = new SolidColorBrush(color), StrokeThickness = thickness,
            StrokeDashArray = dashed ? [4, 3] : null, IsHitTestVisible = false,
        });

    protected void Polyline(IReadOnlyList<Point> points, Color color, double thickness, bool dashed = false)
    {
        if (points.Count == 0) return;
        if (points.Count == 1)
        {
            Dot(points[0].X, points[0].Y, color);
            return;
        }
        var line = new Polyline
        {
            Stroke = new SolidColorBrush(color), StrokeThickness = thickness, StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            StrokeDashArray = dashed ? [4, 3] : null, IsHitTestVisible = false,
        };
        foreach (Point point in points) line.Points.Add(point);
        Children.Add(line);
    }

    protected void Box(double x, double y, double width, double height, Color color, double radius = 2)
    {
        var box = new Rectangle
        {
            Width = Math.Max(0, width), Height = Math.Max(0, height), Fill = new SolidColorBrush(color),
            RadiusX = radius, RadiusY = radius, IsHitTestVisible = false,
        };
        SetLeft(box, x);
        SetTop(box, y);
        Children.Add(box);
    }

    protected void Dot(double x, double y, Color color)
    {
        var dot = new Ellipse { Width = 6, Height = 6, Fill = new SolidColorBrush(color), IsHitTestVisible = false };
        SetLeft(dot, x - 3);
        SetTop(dot, y - 3);
        Children.Add(dot);
    }

    protected (double Width, double Height) LabelSize(string text)
    {
        _labelMeasure.Text = text;
        _labelMeasure.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return (Math.Ceiling(_labelMeasure.DesiredSize.Width) + 2, Math.Ceiling(_labelMeasure.DesiredSize.Height));
    }

    protected void Label(string text, double x, double y, TextAlignment align, double width)
    {
        var block = new TextBlock
        {
            Text = text, FontSize = 12, Foreground = new SolidColorBrush(Muted), Width = width,
            TextAlignment = align, TextTrimming = TextTrimming.CharacterEllipsis, IsHitTestVisible = false,
        };
        SetLeft(block, align switch { TextAlignment.Center => x - width / 2, TextAlignment.Right => x - width, _ => x });
        SetTop(block, y);
        Children.Add(block);
    }

    protected static Color Hex(string hex) => Color.FromArgb(255,
        Convert.ToByte(hex.Substring(1, 2), 16), Convert.ToByte(hex.Substring(3, 2), 16), Convert.ToByte(hex.Substring(5, 2), 16));
}

/// <summary>Used quota across the cycle: earlier cycles, the current one, and its projection to the reset.</summary>
public sealed class PaceChart : ReportChart
{
    protected override void Draw(double width, double height)
    {
        if (Data is not ReportPace pace || pace.Current.Points.Count == 0) return;
        string[] marks = [Percent(0), Percent(0.5), Percent(1)];
        string[] times = marks;
        if (pace.Start is DateTimeOffset from && pace.End is DateTimeOffset to && to > from)
        {
            TimeSpan duration = to - from;
            DateTimeOffset localFrom = from.ToLocalTime(), localTo = to.ToLocalTime();
            string format = duration.TotalDays >= 2 ? "d MMM"
                : localFrom.Date == localTo.Date ? "t" : "d MMM HH:mm";
            times = [localFrom.ToString(format, CultureInfo.CurrentCulture),
                (from + duration / 2).ToLocalTime().ToString(format, CultureInfo.CurrentCulture),
                localTo.ToString(format, CultureInfo.CurrentCulture)];
        }

        (double markWidth, double labelHeight) = LabelSize(marks[2]);
        double[] timeWidths = times.Select(label => LabelSize(label).Width).ToArray();
        double left = Math.Max(markWidth + 8, timeWidths[0] / 2);
        double right = width - timeWidths[2] / 2 - 2;
        double top = labelHeight / 2 + 3, bottom = height - labelHeight - 11;
        if (right - left < 40 || bottom <= top) return;
        double X(double fraction) => left + fraction * (right - left);
        double Y(double used) => bottom - Math.Clamp(used, 0, 100) / 100 * (bottom - top);
        for (int index = 0; index < marks.Length; index++)
        {
            double fraction = index / 2d;
            double x = X(fraction), y = Y(fraction * 100);
            Line(left, y, right, y, index == 2 ? Faint : GridLine);
            Label(marks[index], left - 6, y - labelHeight / 2, TextAlignment.Right, markWidth);
            Line(x, bottom, x, bottom + 4, Faint);
            if (index != 1 || (right - left) / 2 > (timeWidths[1] + Math.Max(timeWidths[0], timeWidths[2])) / 2 + 8)
                Label(times[index], x, bottom + 6, TextAlignment.Center, timeWidths[index]);
        }

        foreach (ReportCurve curve in pace.Previous)
        foreach (ReportPoint[] run in Runs(curve.Points))
            Polyline(run.Select(point => new Point(X(point.Elapsed), Y(point.Used))).ToArray(), Faint, 1.5);
        ReportPoint latest = pace.Current.Points[^1];
        if (pace.ProjectedAtReset is double projected)
        {
            // Stop where the quota runs out instead of drawing past 100%.
            double end = projected > 100 ? latest.Elapsed * 100 / latest.Used : 1;
            Line(X(latest.Elapsed), Y(latest.Used), X(end), Y(Math.Min(projected, 100)), ToneColor(pace.Tone), 2, dashed: true);
            if (projected > 100) Dot(X(end), Y(100), ToneColor(pace.Tone));
        }
        foreach (ReportPoint[] run in Runs(pace.Current.Points))
            Polyline(run.Select(point => new Point(X(point.Elapsed), Y(point.Used))).ToArray(), Text, 2.5);
        Dot(X(latest.Elapsed), Y(latest.Used), Text);
    }

    private static string Percent(double value) => value.ToString("P0", CultureInfo.CurrentCulture);

    // A drop in used quota is a reset or an account switch inside the window: start a new line
    // there rather than drawing usage going backwards.
    private static IEnumerable<ReportPoint[]> Runs(IReadOnlyList<ReportPoint> points)
    {
        var run = new List<ReportPoint>();
        foreach (ReportPoint point in points)
        {
            if (run.Count > 0 && point.Used < run[^1].Used - 5)
            {
                yield return run.ToArray();
                run.Clear();
            }
            run.Add(point);
        }
        if (run.Count > 0) yield return run.ToArray();
    }
}

public sealed class DailyTokensChart : TokenHistoryChart
{
}

public sealed class CumulativeTokensChart : TokenHistoryChart
{
    protected override bool Cumulative => true;
}

public sealed class ModelTokensChart : TokenHistoryChart
{
    protected override bool ByModel => true;
}

public sealed class DailyCostChart : TokenHistoryChart
{
    protected override bool Cost => true;
}

/// <summary>Date buckets for recorded tokens and spend, with a cumulative token overview.</summary>
public abstract class TokenHistoryChart : ReportChart
{
    private readonly ResourceLoader _resources = new();
    private Border? _inspection;

    internal void DismissInspection()
    {
        if (_inspection is not null) _inspection.Visibility = Visibility.Collapsed;
    }
    protected virtual bool Cumulative => false;
    protected virtual bool ByModel => false;
    protected virtual bool Cost => false;

    protected override void Draw(double width, double height)
    {
        ReportModelSelection? selection = Data as ReportModelSelection;
        if ((selection?.Daily ?? Data as ReportDaily) is not { Days.Count: > 0 } daily) return;

        IReadOnlyList<int> columns = selection?.Models ?? Enumerable.Range(0, daily.Series.Count).ToArray();
        IReadOnlyList<ReportSeries> series = selection is null ? daily.Series : daily.Models;
        decimal? Value(ReportDay day, int column) => Cost ? day.Costs[column]
            : selection is null ? day.Tokens[column] : day.ModelTokens[column];
        var current = new double[daily.Days.Count];
        var previous = new double[daily.Days.Count];
        double currentTotal = 0, previousTotal = 0;
        for (int index = 0; index < daily.Days.Count; index++)
        {
            ReportDay day = daily.Days[index];
            currentTotal += day.Total;
            previousTotal += day.PreviousTotal;
            current[index] = Cumulative ? currentTotal
                : (double)columns.Sum(column => Value(day, column) ?? 0);
            previous[index] = Cumulative ? previousTotal : day.PreviousTotal;
        }

        bool compare = !ByModel && !Cost && daily.HasComparison;
        bool labelBars = !Cumulative && current.Count(value => value > 0) <= 7;
        double peak = Math.Max(current.Max(), compare ? previous.Max() : 0);
        double roughStep = Math.Max(Cost ? 0.01 : 1, peak / 4);
        double magnitude = Math.Pow(10, Math.Floor(Math.Log10(roughStep)));
        double step = Math.Ceiling(roughStep / magnitude) * magnitude;
        int gridSteps = (int)Math.Ceiling(peak / step);
        string[] values = Enumerable.Range(0, gridSteps + 1).Select(index => Cost
            ? "$" + (index * step).ToString("0.##", CultureInfo.CurrentCulture)
            : UsageValueFormatter.CompactTokens(index * step)).ToArray();
        string dateFormat = daily.Days[0].Date.Year == (daily.Days[^1].EndDate ?? daily.Days[^1].Date).Year
            ? "d MMM" : "d MMM yy";
        string[] dates = daily.Days.Select(day => (Cumulative ? day.EndDate ?? day.Date : day.Date)
            .ToString(dateFormat, CultureInfo.CurrentCulture)).ToArray();

        var valueSizes = values.Select(LabelSize).ToArray();
        var dateSizes = dates.Select(LabelSize).ToArray();
        double dateWidth = dateSizes.Max(size => size.Width);
        double valueWidth = valueSizes.Max(size => size.Width), valueHeight = valueSizes.Max(size => size.Height);
        double left = Math.Max(valueWidth + 8, dateWidth / 2), right = width - dateWidth / 2 - 2;
        double top = (labelBars ? valueHeight : valueHeight / 2) + 4;
        double bottom = height - dateSizes.Max(size => size.Height) - 12;
        if (right - left < 40 || bottom <= top) return;

        double slot = (right - left) / daily.Days.Count;
        double X(int index) => left + (index + 0.5) * slot;
        double Y(double value) => bottom - value / (step * Math.Max(1, gridSteps)) * (bottom - top);
        for (int index = 0; index <= gridSteps; index++)
        {
            double y = Y(index * step);
            Line(left, y, right, y, index == 0 ? Faint : GridLine);
            Label(values[index], left - 6, y - valueHeight / 2, TextAlignment.Right, valueWidth);
        }

        int last = daily.Days.Count - 1;
        int slotsPerLabel = (int)Math.Ceiling((dateWidth + 16) / slot);
        int intervals = Math.Min(7, last / slotsPerLabel);
        for (int tick = 0; tick <= intervals; tick++)
        {
            int index = intervals == 0 ? 0 : (int)Math.Round(tick * last / (double)intervals);
            double x = X(index);
            Line(x, bottom, x, bottom + 4, Faint);
            Label(dates[index], x, bottom + 6, TextAlignment.Center, dateSizes[index].Width);
        }

        if (Cumulative)
            DrawLine(current, _ => true, Text, 2.5);
        else
        {
            Color[] colors = series.Select(item => Hex(item.ColorHex)).ToArray();
            double bar = Math.Min(64, slot * 0.75);
            for (int index = 0; index < daily.Days.Count; index++)
            {
                ReportDay day = daily.Days[index];
                double baseline = 0;
                foreach (int column in columns)
                {
                    double value = (double)(Value(day, column) ?? 0);
                    if (value <= 0) continue;
                    double next = baseline + value;
                    Box(X(index) - bar / 2, Y(next), bar, Y(baseline) - Y(next), colors[column], radius: 1);
                    baseline = next;
                }
                if (baseline == 0 && columns.Any(column => Value(day, column) == 0))
                    Box(X(index) - bar / 2, bottom - 2, bar, 2, Muted, radius: 1);
                if (compare && day.HasPreviousUsage)
                {
                    double tickY = Math.Min(bottom - 1, Y(previous[index]));
                    Line(X(index) - bar / 2, tickY, X(index) + bar / 2, tickY, Text, 2);
                }
                if (labelBars && baseline > 0)
                {
                    string total = Cost ? UsageValueFormatter.CompactUsd(current[index])
                        : UsageValueFormatter.CompactTokens(current[index]);
                    var size = LabelSize(total);
                    double x = X(index) - size.Width / 2;
                    double y = Y(current[index]) - size.Height - 4;
                    if (x < left || x + size.Width > width || y < 0) continue;
                    // Only borrow space from empty buckets. Adjacent bars may also have labels.
                    int reach = (int)Math.Floor((size.Width + 8) / slot);
                    int start = Math.Max(0, index - reach), end = Math.Min(last, index + reach);
                    if (Enumerable.Range(start, end - start + 1).Any(i => i != index &&
                        (current[i] > 0 || (compare && daily.Days[i].HasPreviousUsage)))) continue;
                    double marker = Y(previous[index]);
                    if (compare && day.HasPreviousUsage && marker > y - 2 && marker < y + size.Height + 2)
                    {
                        y = marker - size.Height - 4;
                        if (y < 0) continue;
                    }
                    Label(total, x, y, TextAlignment.Left, size.Width);
                }
            }
        }
        if (compare && Cumulative)
            DrawLine(previous, _ => true, Muted, 1.7, dashed: true);

        if (!Cumulative)
            AddInspector(left, top, slot, bottom - top, daily.Days.Count, InspectBucket);

        string InspectBucket(int index)
        {
            ReportDay day = daily.Days[index];
            CultureInfo culture = CultureInfo.CurrentCulture;
            string date = day.EndDate is { } end && end != day.Date ? $"{UsageValueFormatter.ShortDate(day.Date)} – {UsageValueFormatter.ShortDate(end)}" : day.Date.ToString("D", culture);
            List<string> lines = [date];
            string FormatValue(decimal value) => Cost ? "$" + value.ToString("#,0.00######", culture) + " USD" : value.ToString("N0", culture);
            decimal?[] values = columns.Select(column => Value(day, column)).ToArray();
            if (values.Any(value => value.HasValue))
            {
                lines.Add($"{_resources.GetString("ReportBucketTotal")}: {FormatValue(values.Sum() ?? 0)}");
                foreach ((int column, decimal? value) in columns.Zip(values))
                    if (value is decimal recorded) lines.Add($"{series[column].Name}: {FormatValue(recorded)}");
            }
            else
                lines.Add(_resources.GetString(Cost && day.HasUsage ? "CompactCostUnavailable" : "CodexUsageMissing"));
            if (compare && day.HasPreviousUsage)
                lines.Add($"{_resources.GetString("ReportPreviousPeriod")}: {FormatValue(day.PreviousTotal)}");
            return string.Join(Environment.NewLine, lines);
        }

        void DrawLine(double[] totals, Func<int, bool> available, Color color, double thickness, bool dashed = false)
        {
            var points = new List<Point>();
            for (int index = 0; index < totals.Length; index++)
            {
                if (available(index))
                    points.Add(new Point(X(index), Y(totals[index])));
                else
                {
                    Polyline(points, color, thickness, dashed);
                    points.Clear();
                }
            }
            Polyline(points, color, thickness, dashed);
        }
    }

    private void AddInspector(double left, double top, double slot, double height, int count, Func<int, string> content)
    {
        var target = new ContentControl
        {
            IsTabStop = true,
            UseSystemFocusVisuals = true,
        };
        var hitArea = new Border
        {
            Width = slot * count,
            Height = height,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Child = target,
        };
        SetLeft(hitArea, left);
        SetTop(hitArea, top);
        Children.Add(hitArea);
        var detail = new TextBlock
        {
            FontSize = 12,
            Foreground = new SolidColorBrush(Text),
            TextWrapping = TextWrapping.Wrap,
        };
        var tip = new Border
        {
            Background = new SolidColorBrush(Dark ? Color.FromArgb(255, 30, 30, 32) : Microsoft.UI.Colors.White),
            BorderBrush = new SolidColorBrush(Faint),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(10, 7, 10, 7),
            MaxWidth = Math.Min(380, ActualWidth - 8),
            Child = detail,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
        };
        AutomationProperties.SetAccessibilityView(tip, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        Children.Add(tip);
        _inspection = tip;
        int selected = -1;
        bool keyboard = false;
        AutomationProperties.SetName(target, _resources.GetString("ReportInspectChart"));
        AutomationProperties.SetHelpText(target, _resources.GetString("ReportInspectChartHelp"));
        void Inspect(int index)
        {
            if (selected == index && tip.Visibility == Visibility.Visible) return;
            selected = index;
            detail.Text = content(index);
            AutomationProperties.SetName(target, detail.Text);
            tip.Visibility = Visibility.Visible;
            tip.Measure(new Size(tip.MaxWidth, double.PositiveInfinity));
            double x = left + (index + 0.5) * slot;
            double tipWidth = tip.DesiredSize.Width;
            double preferred = x < ActualWidth / 2 ? x + slot / 2 + 6 : x - slot / 2 - tipWidth - 6;
            SetLeft(tip, Math.Clamp(preferred, 4, Math.Max(4, ActualWidth - tipWidth - 4)));
            SetTop(tip, top + 4);
        }
        void OnPointer(object sender, PointerRoutedEventArgs args)
        {
            keyboard = false;
            int index = (int)(args.GetCurrentPoint(hitArea).Position.X / slot);
            Inspect(Math.Clamp(index, 0, count - 1));
        }
        hitArea.AddHandler(PointerMovedEvent, new PointerEventHandler(OnPointer), handledEventsToo: true);
        hitArea.AddHandler(PointerPressedEvent, new PointerEventHandler(OnPointer), handledEventsToo: true);
        hitArea.PointerExited += (_, _) =>
        {
            if (!keyboard) tip.Visibility = Visibility.Collapsed;
        };
        target.GotFocus += (_, _) =>
        {
            if (target.FocusState == FocusState.Pointer) return;
            keyboard = true;
            Inspect(selected < 0 ? count - 1 : selected);
        };
        target.LostFocus += (_, _) =>
        {
            keyboard = false;
            tip.Visibility = Visibility.Collapsed;
        };
        target.KeyDown += (_, args) =>
        {
            if (args.Key is VirtualKey.Left or VirtualKey.Right)
            {
                keyboard = true;
                Inspect(Math.Clamp(selected + (args.Key == VirtualKey.Left ? -1 : 1), 0, count - 1));
                args.Handled = true;
            }
            else if (args.Key == VirtualKey.Escape && tip.Visibility == Visibility.Visible)
            {
                tip.Visibility = Visibility.Collapsed;
                args.Handled = true;
            }
        };
    }
}
