using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using TokenUsage.App.ViewModels.Reports;

namespace TokenUsage.App.Controls;

// The narrated layer of the trend chart: bars grow from the baseline day by day, the hovered
// day stays in focus while the others step back, and two reference marks (the average day and
// the peak) give the reader something to compare against without reading every bar.
public sealed partial class UsageTrendChart
{
    private const double DimmedColumnOpacity = 0.4;
    private readonly Dictionary<int, Canvas> _barColumns = [];
    private Canvas? _marksLayer;
    private int? _emphasizedDay;

    private Canvas BarColumn(int slot)
    {
        if (_barColumns.TryGetValue(slot, out Canvas? column)) return column;
        column = new Canvas { IsHitTestVisible = false };
        // Composition owns this column's visual (scale reveal), so the hover fade is an implicit
        // composition animation too; XAML OpacityTransition cannot share the visual.
        if (ContentMotion.CanAnimate(this))
        {
            Visual visual = ElementCompositionPreview.GetElementVisual(column);
            ScalarKeyFrameAnimation fade = visual.Compositor.CreateScalarKeyFrameAnimation();
            fade.Target = "Opacity";
            fade.InsertExpressionKeyFrame(1, "this.FinalValue");
            fade.Duration = TimeSpan.FromMilliseconds(160);
            ImplicitAnimationCollection implicitAnimations = visual.Compositor.CreateImplicitAnimationCollection();
            implicitAnimations["Opacity"] = fade;
            visual.ImplicitAnimations = implicitAnimations;
        }
        _barColumns[slot] = column;
        _seriesCanvas.Children.Add(column);
        return column;
    }

    private void ResetBarColumns(UsageReportTrendDataset data)
    {
        _barColumns.Clear();
        _marksLayer = null;
        _emphasizedDay = null;
    }

    // Columns rise from the baseline with a short left-to-right stagger. The bars already sit
    // at their final size; the scale only explains that new numbers arrived.
    private void StartColumnGrow(double baseline, TimeSpan delay)
    {
        foreach ((int slot, Canvas column) in _barColumns)
        {
            Visual visual = ElementCompositionPreview.GetElementVisual(column);
            Compositor compositor = visual.Compositor;
            visual.CenterPoint = new Vector3(0, (float)baseline, 0);
            ScalarKeyFrameAnimation grow = compositor.CreateScalarKeyFrameAnimation();
            grow.InsertKeyFrame(0, 0);
            grow.InsertKeyFrame(1, 1, ContentMotion.Decelerate(compositor));
            grow.Duration = MotionSettings.ReportChartGrowDuration;
            grow.DelayTime = delay + (MotionSettings.ReportChartGrowStagger * slot);
            grow.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
            visual.StartAnimation("Scale.Y", grow);
        }

        // The average line and peak label describe finished bars, so they arrive after them.
        if (_marksLayer is null || _barColumns.Count == 0) return;
        Visual marks = ElementCompositionPreview.GetElementVisual(_marksLayer);
        ScalarKeyFrameAnimation fade = marks.Compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0, 0);
        fade.InsertKeyFrame(1, 1);
        fade.Duration = TimeSpan.FromMilliseconds(160);
        fade.DelayTime = delay + (MotionSettings.ReportChartGrowStagger * _barColumns.Keys.Max())
            + MotionSettings.ReportChartGrowDuration * 0.5;
        fade.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
        marks.StartAnimation("Opacity", fade);
    }

    private void FinishColumnGrow()
    {
        if (_marksLayer is not null)
        {
            Visual marks = ElementCompositionPreview.GetElementVisual(_marksLayer);
            marks.StopAnimation("Opacity");
            marks.Opacity = 1;
        }

        foreach (Canvas column in _barColumns.Values)
        {
            Visual visual = ElementCompositionPreview.GetElementVisual(column);
            visual.StopAnimation("Scale.Y");
            visual.Scale = Vector3.One;
        }
    }

    // Moving between days only changes the day left and the day entered; entering or leaving
    // the chart changes every column. Skipping the rest keeps two-hour charts (360 columns) cheap.
    private void EmphasizeDay(int? day)
    {
        if (day == _emphasizedDay) return;
        int? previous = _emphasizedDay;
        _emphasizedDay = day;
        foreach ((int slot, Canvas column) in _barColumns)
        {
            int columnDay = slot;
            if (previous is not null && day is not null && columnDay != previous && columnDay != day) continue;
            Visual visual = ElementCompositionPreview.GetElementVisual(column);
            float opacity = day is null || columnDay == day ? 1f : (float)DimmedColumnOpacity;
            if (IsCaptureMode)
            {
                ImplicitAnimationCollection? fade = visual.ImplicitAnimations;
                visual.ImplicitAnimations = null;
                visual.Opacity = opacity;
                visual.ImplicitAnimations = fade;
            }
            else
            {
                visual.Opacity = opacity;
            }
        }
    }

    // Average per active day, drawn only where it is honest: a line of one metric. Shares and
    // comparisons have no single "day total", and independent lines would put the average of a
    // sum next to lines it does not describe.
    private void RenderReferenceMarks(UsageReportTrendDataset data, double width, double height, UsageTrendScale scale)
    {
        if (data.IsComparison || data.Metric == UsageReportMetric.Share
            || data.Days.Count < 3 || scale.Maximum <= 0 || data.Series.Count != 1) return;

        double[] totals = [.. Enumerable.Range(0, data.Days.Count).Select(day => data.Series.Sum(series =>
            day < series.Values.Count && double.IsFinite(series.Values[day]) ? Math.Max(0, series.Values[day]) : 0))];
        double[] active = [.. totals.Where(total => total > 0)];
        if (active.Length < 2) return;

        double baseline = height - BottomPadding;
        double available = baseline - TopPadding;
        double average = active.Average();
        double averageY = baseline - scale.Normalize(average) * available;
        _marksLayer = new Canvas { IsHitTestVisible = false };
        PlotCanvas.Children.Add(_marksLayer);
        _marksLayer.Children.Add(new Line
        {
            X1 = 0, X2 = width, Y1 = averageY, Y2 = averageY,
            Stroke = TextBrushProxy.Background, StrokeThickness = 1, StrokeDashArray = [4, 3],
            Opacity = IsHighContrast ? 1 : 0.75, IsHitTestVisible = false,
        });

        string averageText = string.Format(System.Globalization.CultureInfo.CurrentCulture,
            GetString("UsageReportChartAverageFormat"), FormatValue(average, data.Metric, exact: true));
        AddMarkLabel(averageText, width, averageY);
    }

    // The label ends at x, so the average reads at the right edge of the line it describes.
    private void AddMarkLabel(string text, double x, double y)
    {
        var label = new Border
        {
            Padding = new Thickness(5, 1, 5, 2),
            CornerRadius = new CornerRadius(4),
            Background = MarkLabelBrushProxy.Background,
            IsHitTestVisible = false,
            Child = new TextBlock
            {
                Text = text, FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = TextBrushProxy.Background,
            },
        };
        label.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        double left = x - label.DesiredSize.Width;
        left = Math.Clamp(left, 0, Math.Max(0, PlotCanvas.ActualWidth - label.DesiredSize.Width));
        double top = Math.Max(0, y - label.DesiredSize.Height - 3);
        Canvas.SetLeft(label, left);
        Canvas.SetTop(label, top);
        _marksLayer!.Children.Add(label);
    }

    /// <summary>Replays the entrance (bars rise or the series draws in) after <paramref name="delay"/>, as part of a data reveal.</summary>
    internal void PlayEntrance(TimeSpan delay)
    {
        if (IsCaptureMode || _seriesCanvas.Children.Count == 0 || !ContentMotion.CanAnimate(this)) return;
        FinishEntrance();
        StartEntrance(delay);
    }

    internal void FinishReveal() => FinishEntrance();

    private void StartEntrance(TimeSpan delay)
    {
        if (_barColumns.Count > 0)
        {
            StartColumnGrow(_entranceBaseline, delay);
            return;
        }

        // Lines draw in from the left edge on the Fluent decelerate curve.
        var visual = ElementCompositionPreview.GetElementVisual(_seriesCanvas);
        _entranceClip = visual.Compositor.CreateInsetClip();
        visual.Clip = _entranceClip;
        var animation = visual.Compositor.CreateScalarKeyFrameAnimation();
        animation.Duration = MotionSettings.ReportChartGrowDuration;
        animation.DelayTime = delay;
        animation.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
        animation.InsertKeyFrame(0, (float)_entranceWidth);
        animation.InsertKeyFrame(1, 0, ContentMotion.Decelerate(visual.Compositor));
        _entranceClip.StartAnimation("RightInset", animation);
    }

    private void FinishEntrance()
    {
        FinishColumnGrow();
        if (_entranceClip is null) return;
        _entranceClip.StopAnimation("RightInset");
        _entranceClip.RightInset = 0;
        _entranceClip = null;
    }
}
