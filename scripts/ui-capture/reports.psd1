@{
    Project = 'src/TokenUsage.App/TokenUsage.App.csproj'
    Fixture = 'scripts/ui-capture/TokenUsage.targets'
    Width = 1220
    Height = 0
    Theme = 'dark'
    Scenario = @(
        'report-tokens', 'report-model', 'report-day', 'report-cost', 'report-limits'
    )
    Output = '.scratch/ui-capture/reports'
}
