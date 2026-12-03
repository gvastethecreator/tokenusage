using System.Globalization;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using TokenUsage.App.ViewModels;
using TokenUsage.App.ViewModels.Reports;
using Windows.Foundation;
using Windows.UI;

namespace TokenUsage.App.Controls;

/// <summary>Shared drawing for the report charts: redraw on data, size, and theme changes.</summary>
public abstract class ReportChart : Canvas
{
    private readonly TextBlock _labelMeasure = new() { FontSize = 12 };
    private readonly Canvas _plot = new() { IsHitTestVisible = false };
    private bool _drawingPlot;
    private bool _animateNextDraw;

    public static readonly DependencyProperty DataProperty = DependencyProperty.Register(
        nameof(Data), typeof(object), typeof(ReportChart), new PropertyMetadata(null, (d, _) =>
        {
            var chart = (ReportChart)d;
            chart._animateNextDraw = chart.Data is not null;
            chart.Redraw();
        }));

    protected ReportChart()
    {
        SizeChanged += (_, _) => Redraw();
        ActualThemeChanged += (_, _) => Redraw();
        Unloaded += (_, _) => FinishReveal();
    }

    public object? Data
    {
        get => GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    private bool Dark => ActualTheme == ElementTheme.Dark;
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
        FinishReveal();
        _plot.Children.Clear();
        _drawingPlot = false;
        Children.Clear();
        if (Data is null || ActualWidth <= 20 || ActualHeight <= 20) return;
        _plot.Width = ActualWidth;
        _plot.Height = ActualHeight;
        Draw(ActualWidth, ActualHeight);
        if (_animateNextDraw && _plot.Children.Count > 0 && MotionSettings.AreAnimationsEnabled() && !MotionSettings.IsCapturing)
        {
            Visual visual = ElementCompositionPreview.GetElementVisual(_plot);
            InsetClip clip = visual.Compositor.CreateInsetClip();
            visual.Clip = clip;
            ScalarKeyFrameAnimation reveal = visual.Compositor.CreateScalarKeyFrameAnimation();
            reveal.Duration = MotionSettings.ReportChartGrowDuration;
            reveal.InsertKeyFrame(0, (float)ActualWidth);
            reveal.InsertKeyFrame(1, 0, visual.Compositor.CreateCubicBezierEasingFunction(new(0.1f, 0.7f), new(0.25f, 1)));
            clip.StartAnimation(nameof(InsetClip.RightInset), reveal);
        }
        _animateNextDraw = false;
    }

    internal void FinishReveal() =>
        ElementCompositionPreview.GetElementVisual(_plot).Clip = null;

    protected abstract void Draw(double width, double height);

    protected void BeginPlot()
    {
        _drawingPlot = true;
        Children.Add(_plot);
    }

    private void AddShape(Shape shape) => (_drawingPlot ? _plot.Children : Children).Add(shape);

    protected void Line(double x1, double y1, double x2, double y2, Color color, double thickness = 1, bool dashed = false) =>
        AddShape(new Line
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
        AddShape(line);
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
        AddShape(box);
    }

    protected void Dot(double x, double y, Color color)
    {
        var dot = new Ellipse { Width = 6, Height = 6, Fill = new SolidColorBrush(color), IsHitTestVisible = false };
        SetLeft(dot, x - 3);
        SetTop(dot, y - 3);
        AddShape(dot);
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

        BeginPlot();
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

/// <summary>Shared token and date axes for usage history and its cumulative overview.</summary>
public abstract class TokenHistoryChart : ReportChart
{
    protected virtual bool Cumulative => false;
    protected virtual bool ByModel => false;

    protected override void Draw(double width, double height)
    {
        ReportModelSelection? selection = Data as ReportModelSelection;
        if ((selection?.Daily ?? Data as ReportDaily) is not { Days.Count: > 0 } daily) return;

        var current = new double[daily.Days.Count];
        var previous = new double[daily.Days.Count];
        double currentTotal = 0, previousTotal = 0;
        for (int index = 0; index < daily.Days.Count; index++)
        {
            ReportDay day = daily.Days[index];
            currentTotal += day.Total;
            previousTotal += day.PreviousTotal;
            current[index] = Cumulative ? currentTotal : day.Total;
            previous[index] = Cumulative ? previousTotal : day.PreviousTotal;
        }

        bool compare = daily.HasComparison && !ByModel;
        double peak = selection is not null
            ? daily.Days.SelectMany(day => selection.Models.Select(index => day.ModelTokens[index])).DefaultIfEmpty().Max()
            : Math.Max(current.Max(), compare ? previous.Max() : 0);
        double roughStep = Math.Max(1, peak / 4);
        double magnitude = Math.Pow(10, Math.Floor(Math.Log10(roughStep)));
        double step = Math.Ceiling(roughStep / magnitude) * magnitude;
        int gridSteps = (int)Math.Ceiling(peak / step);
        string[] values = Enumerable.Range(0, gridSteps + 1).Select(index => UsageValueFormatter.CompactTokens(index * step)).ToArray();
        string dateFormat = daily.Days[0].Date.Year == (daily.Days[^1].EndDate ?? daily.Days[^1].Date).Year
            ? "d MMM" : "d MMM yy";
        string[] dates = daily.Days.Select(day => (Cumulative ? day.EndDate ?? day.Date : day.Date)
            .ToString(dateFormat, CultureInfo.CurrentCulture)).ToArray();

        var valueSizes = values.Select(LabelSize).ToArray();
        var dateSizes = dates.Select(LabelSize).ToArray();
        double dateWidth = dateSizes.Max(size => size.Width);
        double valueWidth = valueSizes.Max(size => size.Width), valueHeight = valueSizes.Max(size => size.Height);
        double left = Math.Max(valueWidth + 8, dateWidth / 2), right = width - dateWidth / 2 - 2;
        double top = valueHeight / 2 + 4, bottom = height - dateSizes.Max(size => size.Height) - 12;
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

        BeginPlot();
        if (selection is not null)
        {
            foreach (int model in selection.Models)
            {
                double[] totals = daily.Days.Select(day => (double)day.ModelTokens[model]).ToArray();
                DrawLine(totals, index => daily.Days[index].HasUsage, Hex(daily.Models[model].ColorHex), 2.2);
            }
        }
        else if (Cumulative)
            DrawLine(current, _ => true, Text, 2.5);
        else
        {
            Color[] colors = daily.Series.Select(series => Hex(series.ColorHex)).ToArray();
            double bar = slot * 0.75;
            for (int index = 0; index < daily.Days.Count; index++)
            {
                ReportDay day = daily.Days[index];
                double baseline = 0;
                for (int series = 0; series < day.Tokens.Count; series++)
                {
                    long value = day.Tokens[series];
                    if (value <= 0) continue;
                    double next = baseline + value;
                    Box(X(index) - bar / 2, Y(next), bar, Y(baseline) - Y(next), colors[series]);
                    baseline = next;
                }
            }
        }
        if (compare)
            DrawLine(previous, index => Cumulative || daily.Days[index].HasPreviousUsage, Muted, 1.7, dashed: true);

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
}
