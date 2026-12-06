using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TokenUsage.App.Controls;

namespace TokenUsage.App.Views.Reports;

public sealed partial class ReportPage
{
    // The first content and content the viewer asked for (a period) reveal in a stagger; a
    // background refresh replaces values in place. Only the first reveal counts numbers up.
    private bool _revealNextContent = true;
    private bool _countNextReveal = true;

    // Tokens, Cost and Limits sit left to right, so the next section's cards arrive from its side.
    private void SlideSectionIn(int direction) => RevealContent(
        ReportCaptureRoot.Children.Where(child => child.Visibility == Visibility.Visible),
        vertical: false,
        direction);

    private void OnContentReplaced()
    {
        if (!_revealNextContent) return;
        _revealNextContent = false;
        RevealContent(ReportCaptureRoot.Children.Where(child => child.Visibility == Visibility.Visible), vertical: true, countNumbers: _countNextReveal);
        _countNextReveal = false;
    }

    /// <summary>
    /// Reveals the KPI tiles and each card on screen in a stagger, one group per card, rising
    /// from below or, for a section switch, arriving from the side of <paramref name="direction"/>.
    /// The new values show at once, faint, so a card is never empty.
    /// </summary>
    private void RevealContent(IEnumerable<UIElement> elements, bool vertical, int direction = 1, bool countNumbers = false)
    {
        if (_capturing || XamlRoot is null) return;
        UpdateLayout();
        var offset = vertical
            ? new System.Numerics.Vector2(0, MotionSettings.StaggerOffset)
            : new System.Numerics.Vector2(MotionSettings.StaggerOffset * direction, 0);
        _ = DataReveal.Play(
            elements.Select(element => element is Border { Child: { } child } ? child : element).ToArray(),
            ReportScrollViewer,
            offset,
            MotionSettings.RevealFromOpacity,
            countNumbers);
    }
}
