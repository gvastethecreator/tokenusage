namespace TokenUsage.App.ViewModels.Dashboard;

/// <summary>Quota provenance and freshness, shared by rows, icons and the tray.</summary>
public sealed record QuotaReading(string Source, string Status, string Observed, bool NeedsAttention,
    string SourceLabel, string StatusLabel, string ObservedLabel, string QuotaLabel, string Detail, string DetailLabel)
{
    public static QuotaReading Create(string source, string status, string observed, bool attention,
        Func<string, string> text, string detail = "") => new(source, Clean(status), observed, attention,
            text("ProviderSourceLabel"), text("QuotaReadingStatusLabel"), text("QuotaIconReadingLabel"), text("QuotaReadingQuotaLabel"),
            string.Equals(Clean(status), Clean(detail), StringComparison.OrdinalIgnoreCase) ? "" : Clean(detail),
            text("QuotaReadingDetailLabel"));

    private static string Clean(string value) => value.Trim().TrimEnd('.');

    public IReadOnlyList<TooltipRow> Rows => new[] { new TooltipRow(StatusLabel, Status, NeedsAttention),
        new TooltipRow(SourceLabel, Source), new TooltipRow(ObservedLabel, Observed), new TooltipRow(DetailLabel, Detail) }
        .Where(row => !string.IsNullOrWhiteSpace(row.Value)).ToArray();

    public string AutomationDescription => TextParts.Sentences(Rows.Select(row => $"{row.Label}: {row.Value}"));
}
