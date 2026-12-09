using System.Net;
using System.Text;
using TokenUsage.Core.Providers;
using TokenUsage.Providers.Copilot;

namespace TokenUsage.Providers.Tests.Copilot;

public sealed class CopilotQuotaRuntimeTests
{
    private static readonly TimeProvider Clock = new FixedClock(new DateTimeOffset(2026, 12, 9, 2, 30, 0, TimeSpan.Zero));

    // A free plan as GitHub reported it on 2026-12-09: premium requests have no allowance.
    private const string FreePlan = """
        {"copilot_plan":"individual","quota_reset_date":"2027-01-01","quota_reset_date_utc":"2027-01-01T00:00:00.000Z",
         "quota_snapshots":{
           "chat":{"entitlement":200,"remaining":150,"percent_remaining":75.0,"unlimited":false},
           "completions":{"entitlement":2000,"remaining":2000,"percent_remaining":100.0,"unlimited":false},
           "premium_interactions":{"entitlement":0,"remaining":0,"percent_remaining":0.0,"unlimited":false}}}
        """;

    [Fact]
    public async Task UserEndpointMapsMonthlyPoolsAndNeedsTheGitHubCliSignIn()
    {
        var handler = new ReplyHandler(HttpStatusCode.OK, FreePlan);
        var runtime = new CopilotQuotaRuntime(_ => Task.FromResult<string?>("gho_test"), "UTC", new HttpClient(handler));

        ProviderSnapshot snapshot = Assert.IsType<ProviderOutcome.Success>(
            await runtime.RefreshAsync(new RefreshContext(Clock), CancellationToken.None)).Snapshot;
        Assert.Equal("Individual", snapshot.PlanLabel);
        Assert.Equal("token gho_test", handler.Authorization);
        Assert.Collection(snapshot.Metrics.OfType<ProgressMetricSnapshot>(),
            chat =>
            {
                Assert.Equal(CopilotQuotaRuntime.ChatMetricId, chat.Id.Value);
                Assert.Equal(25m, chat.Used);
                Assert.Equal(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero), chat.ResetsAtUtc);
                Assert.Equal(ProgressResetCadence.Monthly, chat.ResetCadence);
            },
            completions => Assert.Equal(0m, completions.Used));
        Assert.Equal(44640m, snapshot.Metrics.OfType<ScalarMetricSnapshot>().First().Value);

        Assert.IsType<ProviderOutcome.NotConfigured>(await new CopilotQuotaRuntime(
            _ => Task.FromResult<string?>(null), "UTC", new HttpClient(handler))
            .RefreshAsync(new RefreshContext(Clock), CancellationToken.None));

        var rejected = new CopilotQuotaRuntime(_ => Task.FromResult<string?>("gho_old"), "UTC",
            new HttpClient(new ReplyHandler(HttpStatusCode.Unauthorized, "{}")));
        ProviderOutcome.TransientFailure failure = Assert.IsType<ProviderOutcome.TransientFailure>(await rejected
            .RefreshAsync(new RefreshContext(Clock, snapshot, forceRefresh: true), CancellationToken.None));
        Assert.Same(snapshot, failure.LastGood);
    }

    private sealed class ReplyHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public string? Authorization { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Authorization = request.Headers.Authorization?.ToString();
            return Task.FromResult(new HttpResponseMessage(status)
            {
                RequestMessage = request,
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
        }
    }

    private sealed class FixedClock(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
