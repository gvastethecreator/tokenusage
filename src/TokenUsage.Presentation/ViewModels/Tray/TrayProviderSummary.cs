using TokenUsage.App.ViewModels.Dashboard;
using TokenUsage.Core.Usage;

namespace TokenUsage.App.ViewModels.Tray;

public sealed class TrayProviderSummary
{
    public TrayProviderSummary(
        string providerId,
        string providerName,
        bool isProviderNameVisible,
        string primaryLabel,
        string primaryShortLabel,
        string primaryValue,
        QuotaUsageLevel? primaryLevel,
        string secondaryLabel,
        string secondaryShortLabel,
        string secondaryValue,
        QuotaUsageLevel? secondaryLevel,
        bool hasSecondaryValue,
        string automationName, IReadOnlyList<QuotaReading> readings)
    {
        ProviderId = providerId;
        ProviderName = providerName;
        IsProviderNameVisible = isProviderNameVisible;
        PrimaryLabel = primaryLabel;
        PrimaryShortLabel = primaryShortLabel;
        PrimaryValue = primaryValue;
        PrimaryLevel = primaryLevel;
        SecondaryLabel = secondaryLabel;
        SecondaryShortLabel = secondaryShortLabel;
        SecondaryValue = secondaryValue;
        SecondaryLevel = secondaryLevel;
        HasSecondaryValue = hasSecondaryValue;
        Readings = readings;
        AutomationName = readings.Count == 0 ? automationName
            : TextParts.Sentences(new[] { automationName }.Concat(readings.Select(r => r.AutomationDescription)));
    }

    public string ProviderId { get; }

    public string ProviderName { get; }

    public bool IsProviderNameVisible { get; }

    public string PrimaryLabel { get; }

    public string PrimaryShortLabel { get; }

    public string PrimaryValue { get; }

    public QuotaUsageLevel? PrimaryLevel { get; }

    public string SecondaryLabel { get; }

    public string SecondaryShortLabel { get; }

    public string SecondaryValue { get; }

    public QuotaUsageLevel? SecondaryLevel { get; }

    public bool HasSecondaryValue { get; }

    public string AutomationName { get; }
    private IReadOnlyList<QuotaReading> Readings { get; }
    public bool HasAttention => Readings.Any(r => r.NeedsAttention);

    /// <summary>The provider, then each chosen metric with its full label.</summary>
    public TooltipContent Tooltip => new(ProviderName)
    {
        Rows = Readings.SelectMany(r => r.Rows).Distinct().Concat(HasSecondaryValue
            ? new[] { new TooltipRow(PrimaryLabel, PrimaryValue), new TooltipRow(SecondaryLabel, SecondaryValue) }
            : [new TooltipRow(PrimaryLabel, PrimaryValue)]).ToArray(),
        IsStatusAttention = HasAttention,
    };
}

