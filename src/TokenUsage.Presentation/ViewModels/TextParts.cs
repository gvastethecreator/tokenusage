using System.Globalization;

namespace TokenUsage.App.ViewModels;

/// <summary>
/// Joins text parts for accessible names and tooltips. Blank parts drop out, a part that repeats
/// the one before it is skipped, and a part's own closing punctuation never doubles a separator.
/// </summary>
public static class TextParts
{
    private static readonly char[] ClosingPunctuation = ['.', ',', ';', ':', '·', ' '];

    /// <summary>Reads as sentences: "Claude. Subscription. Weekly: 57% left".</summary>
    public static string Sentences(params IEnumerable<string?> parts) => Join(". ", parts);

    /// <summary>Joins the kept parts with <paramref name="separator"/>, such as " · " or ", ".</summary>
    public static string Join(string separator, params IEnumerable<string?> parts)
    {
        ArgumentNullException.ThrowIfNull(separator);
        var kept = new List<string>();
        foreach (string? part in parts)
        {
            string text = (part ?? string.Empty).Trim().TrimEnd(ClosingPunctuation);
            if (text.Length > 0 && (kept.Count == 0
                || !string.Equals(kept[^1], text, StringComparison.OrdinalIgnoreCase)))
            {
                kept.Add(text);
            }
        }

        return string.Join(separator, kept);
    }

    /// <summary>Puts the non-blank parts on their own lines and keeps their punctuation.</summary>
    public static string Lines(params IEnumerable<string?> parts) => string.Join(
        Environment.NewLine,
        parts.Select(part => part?.Trim() ?? string.Empty).Where(part => part.Length > 0).Distinct());

    /// <summary>
    /// Lowercases a capitalized first word so a phrase can continue a line:
    /// "Resets in 2 h" becomes "resets in 2 h". Acronyms such as "API" stay as they are.
    /// </summary>
    public static string Continue(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        string trimmed = text.Trim();
        return trimmed.Length > 1 && char.IsUpper(trimmed[0]) && char.IsLower(trimmed[1])
            ? char.ToLower(trimmed[0], CultureInfo.CurrentCulture) + trimmed[1..]
            : trimmed;
    }
}
