using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace TokenUsage.App.Controls;

/// <summary>
/// The title line of a quota row: a label, a thin meter and the reading, in that child order.
/// The inline label column is shared across rows, capped by <see cref="MaximumLabelShare"/> of
/// the line (longer labels trim), the measured reading column sits at the right edge, and the meter takes the space between
/// them, centered on the label's line. When that space would fall under <see cref="MinimumMeterWidth"/>
/// at a large Windows text size, the meter moves to its own full-width line below. With normal
/// text, trim the label to preserve the inline meter. A collapsed meter (ring display) leaves
/// the label and the reading on one line.
/// </summary>
public sealed partial class QuotaTitleRow : Panel
{
    public static readonly DependencyProperty SpacingProperty = DependencyProperty.Register(
        nameof(Spacing), typeof(double), typeof(QuotaTitleRow), new PropertyMetadata(10d, OnLayoutPropertyChanged));

    public static readonly DependencyProperty MinimumMeterWidthProperty = DependencyProperty.Register(
        nameof(MinimumMeterWidth), typeof(double), typeof(QuotaTitleRow), new PropertyMetadata(40d, OnLayoutPropertyChanged));

    public static readonly DependencyProperty StackedMeterSpacingProperty = DependencyProperty.Register(
        nameof(StackedMeterSpacing), typeof(double), typeof(QuotaTitleRow), new PropertyMetadata(8d, OnLayoutPropertyChanged));

    /// <summary>The narrowest label share beside a meter, for a very narrow line.</summary>
    private const double MinimumLabelWidth = 56;
    private const double PreferredLabelWidth = 96;

    /// <summary>The label's largest share of the line beside a meter, so the meter still reads as a bar.</summary>
    public const double MaximumLabelShare = 0.6;

    private bool _stacked;
    private double _labelWidth;
    private double _lineHeight;

    /// <summary>Gap between the label, the meter and the reading.</summary>
    public double Spacing
    {
        get => (double)GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    public double MinimumMeterWidth
    {
        get => (double)GetValue(MinimumMeterWidthProperty);
        set => SetValue(MinimumMeterWidthProperty, value);
    }

    /// <summary>Gap above the meter when it moves to its own line.</summary>
    public double StackedMeterSpacing
    {
        get => (double)GetValue(StackedMeterSpacingProperty);
        set => SetValue(StackedMeterSpacingProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Children.Count != 3) throw new InvalidOperationException("A quota title row holds a label, a meter and a reading.");
        UIElement label = Children[0], meter = Children[1], reading = Children[2];
        double spacing = Spacing;
        reading.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double natural = label.DesiredSize.Width;
        double readingWidth = reading.DesiredSize.Width;
        bool hasMeter = meter.Visibility == Visibility.Visible;
        // Without a width limit (never in the flyout), the row asks for the label, a short meter and the reading.
        double width = double.IsFinite(availableSize.Width)
            ? availableSize.Width
            : natural + readingWidth + (hasMeter ? (2 * spacing) + MinimumMeterWidth : spacing);

        double besideReading = Math.Max(0, width - readingWidth - spacing);
        double besideMeter = Math.Max(0, besideReading - spacing - MinimumMeterWidth);
        // Reserve the same label column for short and long titles; the reading probe grows with text scale.
        // Keep the bar inline even when a normal-size label needs to trim. Large text can move
        // the meter below rather than compressing the label to a few characters.
        double inlineLabel = Math.Min(Math.Max(PreferredLabelWidth, readingWidth * 1.25),
            Math.Max(MinimumLabelWidth, width * MaximumLabelShare));
        bool largeText = Math.Max(label.DesiredSize.Height, reading.DesiredSize.Height) > 24;
        _stacked = hasMeter && largeText && besideMeter < inlineLabel;
        _labelWidth = !hasMeter || _stacked ? Math.Min(natural, besideReading) : Math.Min(inlineLabel, besideMeter);
        label.Measure(new Size(_labelWidth, double.PositiveInfinity));
        _lineHeight = Math.Max(label.DesiredSize.Height, reading.DesiredSize.Height);

        double height = _lineHeight;
        if (hasMeter)
        {
            double meterWidth = _stacked ? width : Math.Max(MinimumMeterWidth, besideReading - spacing - _labelWidth);
            meter.Measure(new Size(meterWidth, double.PositiveInfinity));
            if (_stacked) height += StackedMeterSpacing + meter.DesiredSize.Height;
        }
        else
        {
            meter.Measure(new Size(0, 0));
        }

        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        UIElement label = Children[0], meter = Children[1], reading = Children[2];
        double width = finalSize.Width;
        double readingWidth = reading.DesiredSize.Width;
        label.Arrange(new Rect(0, 0, _labelWidth, label.DesiredSize.Height));
        reading.Arrange(new Rect(Math.Max(0, width - readingWidth), 0, readingWidth, reading.DesiredSize.Height));
        if (meter.Visibility != Visibility.Visible)
        {
            meter.Arrange(new Rect(0, 0, 0, 0));
            return finalSize;
        }

        double meterHeight = meter.DesiredSize.Height;
        if (_stacked)
        {
            meter.Arrange(new Rect(0, _lineHeight + StackedMeterSpacing, width, meterHeight));
        }
        else
        {
            // Centered on the label's line, so the bar reads next to the name and the number.
            double left = _labelWidth + Spacing;
            double meterWidth = Math.Max(0, width - readingWidth - Spacing - left);
            double top = Math.Max(0, (label.DesiredSize.Height - meterHeight) / 2);
            meter.Arrange(new Rect(left, top, meterWidth, meterHeight));
        }

        return finalSize;
    }

    private static void OnLayoutPropertyChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args) =>
        ((QuotaTitleRow)sender).InvalidateMeasure();
}
