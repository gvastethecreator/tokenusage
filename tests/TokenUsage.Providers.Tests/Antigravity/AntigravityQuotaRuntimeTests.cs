using TokenUsage.App.ViewModels;
using TokenUsage.App.ViewModels.Dashboard;
using TokenUsage.Core.Providers;
using TokenUsage.Providers.Antigravity;

namespace TokenUsage.Providers.Tests.Antigravity;

public sealed class AntigravityQuotaRuntimeTests
{
    private static readonly TimeProvider Clock = new FixedClock(new DateTimeOffset(2026, 12, 9, 2, 30, 0, TimeSpan.Zero));

    // The shape agy 1.5.27 prints for `agy usage --json`; the exhausted bucket omits its zero fraction.
    private const string UsageReply = """
        {"conversation_id":"","status":"SUCCESS","response":"","command":{"name":"usage","data":{"groups":[
          {"name":"Gemini Models","buckets":[
            {"id":"gemini-weekly","window":"weekly","remaining_fraction":0.836995542049408,"reset_time":"2026-12-15T23:51:31Z"},
            {"id":"gemini-5h","window":"5h","reset_time":"2026-12-09T04:51:31Z"}]},
          {"name":"Claude and GPT models","buckets":[
            {"id":"3p-weekly","window":"weekly","remaining_fraction":1},
            {"id":"3p-5h","window":"5h","remaining_fraction":1}]}]}}}
        """;

    [Fact]
    public async Task UsageCommandMapsEveryModelGroupAndKeepsTheLastGoodReadingWhenItFails()
    {
        using var home = new FakeAgy();
        home.Reply(UsageReply);
        var runtime = new AntigravityQuotaRuntime(home.Executable, "UTC");

        ProviderSnapshot snapshot = Assert.IsType<ProviderOutcome.Success>(
            await runtime.RefreshAsync(new RefreshContext(Clock), CancellationToken.None)).Snapshot;
        Dictionary<string, ProgressMetricSnapshot> quotas = snapshot.Metrics.OfType<ProgressMetricSnapshot>()
            .ToDictionary(metric => metric.Id.Value);
        Assert.Equal(16.3m, quotas["quota.antigravity.gemini.weekly"].Used);
        Assert.Equal(ProgressResetCadence.Weekly, quotas["quota.antigravity.gemini.weekly"].ResetCadence);
        Assert.Equal(100m, quotas["quota.antigravity.gemini.five-hour"].Used);
        Assert.Equal(0m, quotas["quota.antigravity.3p.weekly"].Used);
        Assert.Null(quotas["quota.antigravity.3p.five-hour"].ResetsAtUtc);

        ProviderCard card = CliQuotaDashboardProjector.Create(snapshot, Clock, key => key);
        Assert.Equal(
            ["QuotaWindowFiveHourScopeFormat", "QuotaWindowWeeklyScopeFormat", "QuotaWindowFiveHourScopeFormat", "QuotaWindowWeeklyScopeFormat"],
            card.Windows.Select(window => window.Title));
        Assert.Equal(
            [QuotaIconWindowRole.Session, QuotaIconWindowRole.Weekly, QuotaIconWindowRole.Session, QuotaIconWindowRole.Weekly],
            card.Windows.Select(window => window.IconRole));
        Assert.Equal(0d, card.Windows[0].RemainingPercent);

        home.Reply("""{"status":"ERROR","command":{"name":"usage"}}""");
        ProviderOutcome.TransientFailure failure = Assert.IsType<ProviderOutcome.TransientFailure>(await runtime.RefreshAsync(
            new RefreshContext(Clock, snapshot, forceRefresh: true), CancellationToken.None));
        Assert.Same(snapshot, failure.LastGood);
        Assert.IsType<ProviderOutcome.NotConfigured>(await new AntigravityQuotaRuntime(null, "UTC")
            .RefreshAsync(new RefreshContext(Clock), CancellationToken.None));
    }

    private sealed class FakeAgy : IDisposable
    {
        private readonly string _root = Directory.CreateDirectory(
            Path.Combine(Path.GetTempPath(), "tokenusage-agy-tests", Guid.NewGuid().ToString("N"))).FullName;

        public FakeAgy()
        {
            // The fake host answers `usage --json` with the reply file beside it.
            foreach (string file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "FakeCodex"), "codex.*"))
            {
                string name = Path.GetFileName(file);
                File.Copy(file, Path.Combine(_root, name == "codex.exe" ? "agy.exe" : name));
            }
        }

        public string Executable => Path.Combine(_root, "agy.exe");

        public void Reply(string reply) => File.WriteAllText(Path.Combine(_root, "grok-usage.txt"), reply);

        public void Dispose() => Directory.Delete(_root, recursive: true);
    }

    private sealed class FixedClock(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
