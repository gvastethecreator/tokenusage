using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using TokenUsage.App.ViewModels.Dashboard;

namespace TokenUsage.App.Controls;

/// <summary>
/// Renders a <see cref="TooltipContent"/>: a semibold title, a status line, aligned label/value
/// rows and a muted note. Host it in a ToolTip with <c>TokenUsageRichToolTipStyle</c>, or build
/// one in code with <see cref="CreateToolTip"/>.
/// </summary>
public sealed partial class InfoTooltip : UserControl
{
    private static readonly TooltipContent Empty = new(string.Empty);

    public static readonly DependencyProperty ModelProperty = DependencyProperty.Register(
        nameof(Model), typeof(TooltipContent), typeof(InfoTooltip), new PropertyMetadata(Empty));

    public InfoTooltip() => InitializeComponent();

    public TooltipContent Model
    {
        get => (TooltipContent)GetValue(ModelProperty);
        set => SetValue(ModelProperty, value ?? Empty);
    }

    public static ToolTip CreateToolTip(TooltipContent model, PlacementMode? placement = null, double minWidth = 0)
    {
        ArgumentNullException.ThrowIfNull(model);
        var toolTip = new ToolTip
        {
            Style = (Style)Application.Current.Resources["TokenUsageRichToolTipStyle"],
            Content = new InfoTooltip { Model = model, MinWidth = minWidth },
        };
        if (placement is PlacementMode mode) toolTip.Placement = mode;
        return toolTip;
    }
}
