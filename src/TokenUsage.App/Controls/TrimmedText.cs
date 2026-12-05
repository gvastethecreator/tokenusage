using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace TokenUsage.App.Controls;

/// <summary>
/// Shows a TextBlock's full text as its tooltip only while the text is cut off. A label that fits
/// needs no tooltip that repeats it.
/// </summary>
public static class TrimmedText
{
    public static readonly DependencyProperty ShowToolTipProperty = DependencyProperty.RegisterAttached(
        "ShowToolTip", typeof(bool), typeof(TrimmedText), new PropertyMetadata(false, OnShowToolTipChanged));

    public static bool GetShowToolTip(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (bool)element.GetValue(ShowToolTipProperty);
    }

    public static void SetShowToolTip(DependencyObject element, bool value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(ShowToolTipProperty, value);
    }

    private static void OnShowToolTipChanged(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        if (element is not TextBlock text || args.NewValue is not true) return;
        text.IsTextTrimmedChanged += (sender, _) => Update(sender);
        text.RegisterPropertyChangedCallback(TextBlock.TextProperty, (sender, _) => Update((TextBlock)sender));
        Update(text);
    }

    private static void Update(TextBlock text) =>
        ToolTipService.SetToolTip(text, text.IsTextTrimmed && text.Text.Length > 0 ? text.Text : null);
}
