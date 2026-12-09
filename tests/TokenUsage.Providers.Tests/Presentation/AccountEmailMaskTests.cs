using TokenUsage.App.ViewModels.Dashboard;
using TokenUsage.Core.Providers;

namespace TokenUsage.Providers.Tests.Presentation;

public sealed class AccountEmailMaskTests
{
    [Theory]
    [InlineData("ada@example.com", "a****@example.com")]
    [InlineData("a@b.co", "a****@b.co")]
    [InlineData("octocat", "o****")]
    public void MaskKeepsTheFirstCharacterAndTheDomain(string email, string masked) =>
        Assert.Equal(masked, AccountEmailMask.Hide(email));

    [Fact]
    public void ClickingTheAddressRevealsItAndABarCanBeHiddenOnItsOwn()
    {
        var account = new ProviderAccountInfo(
            new ProviderInstanceKey(new ProviderId("codex"), new string('c', 64)),
            2,
            "Work",
            IsActive: false,
            IsSelected: true,
            ProviderAccountStatus.LoginRequired)
        { Email = "ada@example.com", HiddenWindowIds = ["weekly"] };
        var choice = new ProviderAccountChoice(account, text => text == "CodexAccountProfileFormat" ? "Profile {0}" : text);

        Assert.Equal("a****@example.com", choice.Identity!.Text);
        choice.Identity!.ToggleCommand.Execute(null);
        Assert.Equal("ada@example.com", choice.Identity!.Text);
        Assert.Equal(["weekly"], choice.HiddenWindowIds);

        choice.SetWindows(
        [
            new AccountWindowOption("session", "Session", true),
            new AccountWindowOption("weekly", "Weekly", false),
        ]);
        Assert.Equal(["weekly"], choice.HiddenWindowIds);
        choice.Windows.Single(window => window.Id == "weekly").IsShown = true;
        Assert.Empty(choice.HiddenWindowIds);
    }

    [Fact]
    public void ARefreshKeepsABarTheUserHid()
    {
        var account = new ProviderAccountInfo(
            new ProviderInstanceKey(new ProviderId("codex"), new string('c', 64)),
            2, "Work", false, true, ProviderAccountStatus.Available);
        var choice = new ProviderAccountChoice(account, text => text);
        choice.SetWindows(
        [
            new AccountWindowOption("session", "Session", true),
            new AccountWindowOption("weekly", "Weekly", true),
        ]);
        choice.Windows.Single(window => window.Id == "weekly").CommitShown(false);

        choice.SetWindows(
        [
            new AccountWindowOption("session", "Session", true),
            new AccountWindowOption("weekly", "Weekly", true),
        ]);
        choice.SetWindows([]);

        Assert.Equal(["weekly"], choice.HiddenWindowIds);
        Assert.Equal(2, choice.Windows.Count);
    }
}
