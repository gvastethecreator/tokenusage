using TokenUsage.Core.Providers;

namespace TokenUsage.Core.Tests.Providers;

public sealed class ProviderAccountSelectionStoreTests
{
    [Fact]
    public async Task HiddenBarsSurviveHidingAndRestoringTheAccount()
    {
        using var directory = new TempDirectory();
        var store = new ProviderAccountSelectionStore(directory.Path, new ProviderId("codex"));
        string key = new('a', 64);

        await store.SaveAsync(
            [new ProviderAccountSelection(key, 1, "Work")],
            new Dictionary<string, IReadOnlyList<string>> { [key] = ["weekly"] });
        await store.SaveHiddenAsync([]);

        ProviderAccountPreferences loaded = await store.LoadAsync();

        Assert.Empty(loaded.HiddenAccounts);
        Assert.Equal(["weekly"], loaded.HiddenWindows[key]);
    }

    [Fact]
    public async Task ADocumentWithoutBarHidesStillLoads()
    {
        using var directory = new TempDirectory();
        var store = new ProviderAccountSelectionStore(directory.Path, new ProviderId("claude"));
        string key = new('b', 64);
        Directory.CreateDirectory(store.Root);
        await File.WriteAllTextAsync(
            Path.Combine(store.Root, "hidden.v1.json"),
            $$"""{"schemaVersion":1,"providerId":"claude","accounts":[{"accountKey":"{{key}}","number":2,"alias":null}]}""");

        ProviderAccountPreferences loaded = await store.LoadAsync();

        Assert.Equal(key, Assert.Single(loaded.HiddenAccounts).AccountKey);
        Assert.Empty(loaded.HiddenWindows);
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "TokenUsage.Accounts.Tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
