using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace TokenUsage.App.Controls;

/// <summary>
/// One settings row: the first child is the label, the second the control. They sit side by
/// side while the label keeps <see cref="MinLabelWidth"/>; with a narrow panel or a large Windows
/// text size the control drops below the label instead of squeezing it. Later children stack
/// full width under the row (status lines, secondary buttons).
/// </summary>
public sealed partial class OptionRowPanel : Panel
{
    public static readonly DependencyProperty SpacingProperty = DependencyProperty.Register(
        nameof(Spacing), typeof(double), typeof(OptionRowPanel),
        new PropertyMetadata(16d, (element, _) => ((OptionRowPanel)element).InvalidateMeasure()));

    public static readonly DependencyProperty MinLabelWidthProperty = DependencyProperty.Register(
        nameof(MinLabelWidth), typeof(double), typeof(OptionRowPanel),
        new PropertyMetadata(150d, (element, _) => ((OptionRowPanel)element).InvalidateMeasure()));

    private bool _isStacked;

    public double Spacing
    {
        get => (double)GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    public double MinLabelWidth
    {
        get => (double)GetValue(MinLabelWidthProperty);
        set => SetValue(MinLabelWidthProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = availableSize.Width;
        UIElement? label = Children.Count > 0 ? Children[0] : null;
        UIElement? action = Children.Count > 1 ? Children[1] : null;
        double height = 0;
        double desiredWidth = 0;

        if (label is not null && action is not null)
        {
            action.Measure(new Size(width, double.PositiveInfinity));
            Size actionSize = action.DesiredSize;
            _isStacked = double.IsFinite(width) && width - actionSize.Width - Spacing < MinLabelWidth;
            if (_isStacked)
            {
                label.Measure(new Size(width, double.PositiveInfinity));
                height = label.DesiredSize.Height + Spacing / 2 + actionSize.Height;
                desiredWidth = Math.Max(label.DesiredSize.Width, actionSize.Width);
            }
            else
            {
                double labelWidth = double.IsFinite(width) ? width - actionSize.Width - Spacing : double.PositiveInfinity;
                label.Measure(new Size(labelWidth, double.PositiveInfinity));
                height = Math.Max(label.DesiredSize.Height, actionSize.Height);
                desiredWidth = label.DesiredSize.Width + Spacing + actionSize.Width;
            }
        }
        else if (label is not null)
        {
            label.Measure(new Size(width, double.PositiveInfinity));
            height = label.DesiredSize.Height;
            desiredWidth = label.DesiredSize.Width;
        }

        for (int index = 2; index < Children.Count; index++)
        {
            UIElement extra = Children[index];
            extra.Measure(new Size(width, double.PositiveInfinity));
            if (IsHidden(extra)) continue;
            height += Spacing / 2 + extra.DesiredSize.Height;
            desiredWidth = Math.Max(desiredWidth, extra.DesiredSize.Width);
        }

        return new Size(double.IsFinite(width) ? width : desiredWidth, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double width = finalSize.Width;
        UIElement? label = Children.Count > 0 ? Children[0] : null;
        UIElement? action = Children.Count > 1 ? Children[1] : null;
        double top = 0;

        if (label is not null && action is not null)
        {
            Size labelSize = label.DesiredSize;
            Size actionSize = action.DesiredSize;
            if (_isStacked)
            {
                label.Arrange(new Rect(0, 0, width, labelSize.Height));
                top = labelSize.Height + Spacing / 2;
                bool stretch = action is FrameworkElement { HorizontalAlignment: HorizontalAlignment.Stretch };
                action.Arrange(new Rect(0, top, stretch ? width : Math.Min(actionSize.Width, width), actionSize.Height));
                top += actionSize.Height;
            }
            else
            {
                double rowHeight = Math.Max(labelSize.Height, actionSize.Height);
                double labelWidth = Math.Max(0, width - actionSize.Width - Spacing);
                label.Arrange(new Rect(0, (rowHeight - labelSize.Height) / 2, labelWidth, labelSize.Height));
                action.Arrange(new Rect(width - actionSize.Width, (rowHeight - actionSize.Height) / 2, actionSize.Width, actionSize.Height));
                top = rowHeight;
            }
        }
        else if (label is not null)
        {
            label.Arrange(new Rect(0, 0, width, label.DesiredSize.Height));
            top = label.DesiredSize.Height;
        }

        for (int index = 2; index < Children.Count; index++)
        {
            UIElement extra = Children[index];
            if (IsHidden(extra))
            {
                extra.Arrange(new Rect(0, top, 0, 0));
                continue;
            }

            top += Spacing / 2;
            extra.Arrange(new Rect(0, top, width, extra.DesiredSize.Height));
            top += extra.DesiredSize.Height;
        }

        return new Size(width, top);
    }

    // A status line with nothing to say, or a button row with no button shown, takes no room.
    private static bool IsHidden(UIElement element) =>
        element.Visibility == Visibility.Collapsed
        || element is TextBlock { Text.Length: 0 }
        || (element is Panel panel && panel.Children.All(child => child.Visibility == Visibility.Collapsed));
}
