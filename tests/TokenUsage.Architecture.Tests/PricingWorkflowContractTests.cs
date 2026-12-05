using System.Text.RegularExpressions;

namespace TokenUsage.Architecture.Tests;

public sealed class PricingWorkflowContractTests
{
    [Fact]
    public void WeeklyPricingWorkflowIsPinnedDraftOnlyAndLeastPrivilege()
    {
        string root = ProjectReferenceGraph.FindRepoRoot();
        string workflow = File.ReadAllText(Path.Combine(
            root,
            ".github",
            "workflows",
            "pricing-refresh.yml"));

        Assert.Matches(@"(?m)^\s*schedule:\s*$", workflow);
        Assert.Matches(@"(?m)^\s*-\s*cron:\s*'[^']+'\s*$", workflow);
        Assert.Contains("workflow_dispatch:", workflow, StringComparison.Ordinal);
        Assert.Contains("contents: write", workflow, StringComparison.Ordinal);
        Assert.Contains("pull-requests: write", workflow, StringComparison.Ordinal);
        Assert.DoesNotContain("issues: write", workflow, StringComparison.Ordinal);
        string[] actionReferences = Regex.Matches(workflow, @"(?m)^\s*(?:-\s*)?uses:\s*(\S+)")
            .Select(match => match.Groups[1].Value)
            .ToArray();
        Assert.NotEmpty(actionReferences);
        Assert.All(actionReferences, reference => Assert.Matches("^[^@]+@[0-9a-f]{40}$", reference));
        Assert.Contains("pricing refresh --update", workflow, StringComparison.Ordinal);
        Assert.Contains("fetch-depth: 0", workflow, StringComparison.Ordinal);
        Assert.Contains("ref: main", workflow, StringComparison.Ordinal);
        Assert.DoesNotContain("git rebase", workflow, StringComparison.Ordinal);
        Assert.Contains(":!docs/pricing-refresh.md", workflow, StringComparison.Ordinal);
        Assert.Contains("--force-with-lease=refs/heads/", workflow, StringComparison.Ordinal);
        Assert.Contains("$env:EXPECTED_HEAD", workflow, StringComparison.Ordinal);
        Assert.Contains("gh pr create --draft", workflow, StringComparison.Ordinal);
        Assert.DoesNotContain("gh pr merge", workflow, StringComparison.Ordinal);
        Assert.DoesNotContain("--auto", workflow, StringComparison.Ordinal);
    }
}
