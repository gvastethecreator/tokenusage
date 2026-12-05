using System.Globalization;
using Microsoft.UI.Xaml;

namespace TokenUsage.App.Views.Dashboard;

// x:Bind helpers that split the projected texts ("82.8M tokens", "$17.18 USD") so the number
// and its unit can carry different type weights. Texts without that shape pass through whole.
public sealed partial class CompactUsageDashboard
{
    public static string LeadingValue(string? text) =>
        TrySplitUnit(text, out string value, out _) ? value : text ?? string.Empty;

    public static string TrailingUnit(string? text) =>
        TrySplitUnit(text, out _, out string unit) ? " " + unit : string.Empty;

    public static string CostAmount(string? text) =>
        TrySplitCurrency(text, out string amount, out _) ? amount : text ?? string.Empty;

    public static string CostCurrency(string? text) =>
        TrySplitCurrency(text, out _, out string currency) ? " " + currency : string.Empty;

    public static string Caps(string? text) =>
        (text ?? string.Empty).ToUpper(CultureInfo.CurrentUICulture);

    public static double CostOpacity(bool hasCostData) => hasCostData ? 1 : 0.55;

    public static Visibility IsDepleted(double colorRemainingPercent) =>
        colorRemainingPercent <= 0 ? Visibility.Visible : Visibility.Collapsed;

    private static bool TrySplitUnit(string? text, out string value, out string unit)
    {
        value = unit = string.Empty;
        if (string.IsNullOrWhiteSpace(text)) return false;
        int space = text.IndexOf(' ');
        if (space <= 0 || space == text.Length - 1 || !text[..space].Any(char.IsDigit)) return false;
        value = text[..space];
        unit = text[(space + 1)..];
        return true;
    }

    private static bool TrySplitCurrency(string? text, out string amount, out string currency)
    {
        amount = currency = string.Empty;
        if (string.IsNullOrWhiteSpace(text) || text.Length < 5) return false;
        int space = text.LastIndexOf(' ');
        if (space <= 0 || text.Length - space - 1 != 3) return false;
        string code = text[(space + 1)..];
        if (!code.All(char.IsAsciiLetterUpper) || !text[..space].Any(char.IsDigit)) return false;
        amount = text[..space];
        currency = code;
        return true;
    }
}
