# For an MP4, override -Scenario spending -DurationSeconds 2 -Output .scratch/ui-capture/spending.mp4
@{
    Project = 'src/TokenUsage.App/TokenUsage.App.csproj'
    Fixture = 'scripts/ui-capture/TokenUsage.targets'
    Width = 440
    Height = 0
    Theme = 'dark'
    Scenario = @(
        'list', 'calendar', 'spending', 'provider-codex', 'provider-claude', 'provider-grok'
        'provider-opencode', 'provider-antigravity', 'general', 'notifications', 'appearance'
        'providers', 'advanced', 'personalization', 'empty', 'loading', 'unavailable', 'tray'
    )
    Output = '.scratch/ui-capture/views'
}
