using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.ApplicationModel.Resources;
using TokenUsage.App.ViewModels.Dashboard;

namespace TokenUsage.App.Controls;

/// <summary>
/// Help text for a setting whose label already says what it does. <see cref="KeyProperty"/>
/// names one resource string; it becomes the control's tooltip, which shows on hover and on
/// keyboard focus, and its automation help text, so screen readers still announce it.
/// </summary>
public static class OptionHelp
{
    private static readonly ResourceLoader Resources = new();

    public static readonly DependencyProperty KeyProperty = DependencyProperty.RegisterAttached(
        "Key",
        typeof(string),
        typeof(OptionHelp),
        new PropertyMetadata(null, OnKeyChanged));

    public static string? GetKey(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (string?)element.GetValue(KeyProperty);
    }

    public static void SetKey(DependencyObject element, string? value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(KeyProperty, value);
    }

    private static void OnKeyChanged(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        string? text = args.NewValue is string { Length: > 0 } key ? Resources.GetString(key) : null;
        if (args.NewValue is string { Length: > 0 } missing && string.IsNullOrWhiteSpace(text))
        {
            throw new InvalidOperationException($"The resource '{missing}' is missing.");
        }

        ToolTipService.SetToolTip(element, text is null ? null : InfoTooltip.CreateToolTip(TooltipContent.Text(text)));
        AutomationProperties.SetHelpText(element, text ?? string.Empty);
    }
}
