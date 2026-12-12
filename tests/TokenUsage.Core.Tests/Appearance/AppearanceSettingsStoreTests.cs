using System.Text;
using System.Text.Json;
using TokenUsage.Core.Appearance;

namespace TokenUsage.Core.Tests.Appearance;

public sealed class AppearanceSettingsStoreTests
{
    [Fact]
    public void ConstructorCanonicalizesPathAndRequiresFileName()
    {
        using var directory = new TempDirectory();
        string relative = Path.Combine(
            directory.Path,
            "..",
            Path.GetFileName(directory.Path),
            AppearanceSettingsStore.DefaultFileName);
        var store = new AppearanceSettingsStore(relative);

        Assert.Equal(Path.GetFullPath(relative), store.DocumentPath);
        Assert.Throws<ArgumentException>(() => new AppearanceSettingsStore(directory.Path));
        Assert.Throws<ArgumentException>(() => new AppearanceSettingsStore("   "));
    }

    [Fact]
    public async Task MissingDocumentReturnsDefaultsWithoutWriting()
    {
        using var directory = new TempDirectory();
        var store = CreateStore(directory);

        AppearanceSettingsLoadResult result = await store.LoadAsync();

        Assert.IsType<AppearanceSettingsLoadResult.Defaults>(result);
        Assert.False(File.Exists(store.DocumentPath));
    }

    [Fact]
    public async Task SchemaSixMigrationKeepsAmountAndUsesDefaultMaterial()
    {
        using var directory = new TempDirectory();
        var store = CreateStore(directory);
        const string legacy = """{"schemaVersion":6,"theme":"light","density":"compact","transparencyAmount":80,"usageDisplay":"used","resetTimeDisplay":"exact","quotaDisplay":"icons","dashboardVisualization":"donut","trayPopover":{"primaryMetric":"spendlast30days","secondaryMetric":"none","providerCount":3,"showProviderName":true,"isEnabled":false}}""";
        await File.WriteAllTextAsync(store.DocumentPath, legacy);
        var loaded = Assert.IsType<AppearanceSettingsLoadResult.Loaded>(await store.LoadAsync());
        Assert.Equal(80, loaded.Settings.TransparencyAmount);
        Assert.Equal(QuotaDisplayStyle.Icons, loaded.Settings.QuotaDisplay);
        Assert.Equal(BackdropType.Acrylic, loaded.Settings.BackdropType);
        Assert.Equal(SurfaceTintSettings.Default, loaded.Settings.SurfaceTint);
        using JsonDocument migrated = JsonDocument.Parse(await File.ReadAllBytesAsync(store.DocumentPath));
        Assert.Equal(7, migrated.RootElement.GetProperty("schemaVersion").GetInt32());
        Assert.Equal("acrylic", migrated.RootElement.GetProperty("backdropType").GetString());
        Assert.Equal("off", migrated.RootElement.GetProperty("surfaceTint").GetProperty("source").GetString());
    }

    [Fact]
    public async Task SaveAndLoadRoundTripUsesVersionSevenContract()
    {
        using var directory = new TempDirectory();
        var store = CreateStore(directory);
        var expected = new AppearanceSettings(
            AppThemeMode.Dark,
            AppDensityMode.Compact,
            transparencyAmount: 35,
            UsageDisplayMode.Used,
            ResetTimeDisplayMode.Exact,
            DashboardVisualizationMode.Heatmap,
            new TrayPopoverSettings(
                TrayPopoverMetric.SpendLast30Days,
                TrayPopoverMetric.TokensLast30Days,
                providerCount: 2,
                showProviderName: true,
                isEnabled: false),
            quotaDisplay: QuotaDisplayStyle.Bars,
            backdropType: BackdropType.MicaAlt,
            surfaceTint: new SurfaceTintSettings(SurfaceTintSource.Custom, 80, 0xAE3555));

        Assert.IsType<AppearanceSettingsSaveResult.Saved>(await store.SaveAsync(expected));
        var loaded = Assert.IsType<AppearanceSettingsLoadResult.Loaded>(await store.LoadAsync());

        Assert.Equal(expected, loaded.Settings);
        using JsonDocument json = JsonDocument.Parse(await File.ReadAllBytesAsync(store.DocumentPath));
        Assert.Equal(7, json.RootElement.GetProperty("schemaVersion").GetInt32());
        Assert.Equal(35, json.RootElement.GetProperty("transparencyAmount").GetInt32());
        Assert.False(json.RootElement.TryGetProperty("increaseTransparency", out _));
        Assert.Equal("bars", json.RootElement.GetProperty("quotaDisplay").GetString());
        // Settings of the removed report layout are no longer written.
        Assert.False(json.RootElement.TryGetProperty("reportChartGrouping", out _));
        Assert.False(json.RootElement.TryGetProperty("reportContent", out _));
        Assert.False(json.RootElement.TryGetProperty("reportChartStyle", out _));
        Assert.Equal("dark", json.RootElement.GetProperty("theme").GetString());
        Assert.Equal(
            "heatmap",
            json.RootElement.GetProperty("dashboardVisualization").GetString());
        JsonElement popover = json.RootElement.GetProperty("trayPopover");
        Assert.Equal("spendlast30days", popover.GetProperty("primaryMetric").GetString());
        Assert.Equal("tokenslast30days", popover.GetProperty("secondaryMetric").GetString());
        Assert.Equal(2, popover.GetProperty("providerCount").GetInt32());
        Assert.True(popover.GetProperty("showProviderName").GetBoolean());
        Assert.False(popover.GetProperty("isEnabled").GetBoolean());
        Assert.Equal(TrayPopoverSettings.DefaultHoverDelayMilliseconds, popover.GetProperty("hoverDelayMilliseconds").GetInt32());
        Assert.Empty(Directory.GetFiles(directory.Path, "*.tmp"));
    }

    [Theory]
    [InlineData(true, AppearanceSettings.DefaultTransparencyAmount)]
    [InlineData(false, 0)]
    public async Task VersionFiveDocumentMigratesItsTransparencySwitchOnce(bool increaseTransparency, int amount)
    {
        using var directory = new TempDirectory();
        var store = CreateStore(directory);
        string legacy = "{\"schemaVersion\":5,\"theme\":\"light\",\"density\":\"compact\",\"increaseTransparency\":"
            + (increaseTransparency ? "true" : "false")
            + ",\"usageDisplay\":\"used\",\"resetTimeDisplay\":\"exact\",\"quotaDisplay\":\"bars\",\"dashboardVisualization\":\"donut\",\"trayPopover\":{\"primaryMetric\":\"spendlast30days\",\"secondaryMetric\":\"none\",\"providerCount\":3,\"showProviderName\":true,\"isEnabled\":false}}";
        await File.WriteAllTextAsync(store.DocumentPath, legacy);

        var loaded = Assert.IsType<AppearanceSettingsLoadResult.Loaded>(await store.LoadAsync());

        Assert.Equal(amount, loaded.Settings.TransparencyAmount);
        Assert.Equal(AppThemeMode.Light, loaded.Settings.Theme);
        Assert.Equal(QuotaDisplayStyle.Bars, loaded.Settings.QuotaDisplay);
        Assert.Equal(3, loaded.Settings.TrayPopover.ProviderCount);
        using (JsonDocument json = JsonDocument.Parse(await File.ReadAllBytesAsync(store.DocumentPath)))
        {
            Assert.Equal(7, json.RootElement.GetProperty("schemaVersion").GetInt32());
            Assert.Equal(amount, json.RootElement.GetProperty("transparencyAmount").GetInt32());
            Assert.False(json.RootElement.TryGetProperty("increaseTransparency", out _));
        }

        byte[] migrated = await File.ReadAllBytesAsync(store.DocumentPath);
        var reloaded = Assert.IsType<AppearanceSettingsLoadResult.Loaded>(await store.LoadAsync());
        Assert.Equal(loaded.Settings, reloaded.Settings);
        Assert.Equal(migrated, await File.ReadAllBytesAsync(store.DocumentPath));
        Assert.Empty(Directory.GetFiles(directory.Path, "*.corrupt-*"));
    }

    [Fact]
    public async Task FutureVersionIsPreservedAndCannotBeOverwritten()
    {
        using var directory = new TempDirectory();
        var store = CreateStore(directory);
        byte[] original = Encoding.UTF8.GetBytes("""{"schemaVersion":99,"future":true}""");
        await File.WriteAllBytesAsync(store.DocumentPath, original);

        var load = Assert.IsType<AppearanceSettingsLoadResult.UnsupportedVersion>(
            await store.LoadAsync());
        var save = Assert.IsType<AppearanceSettingsSaveResult.RefusedUnsupportedVersion>(
            await store.SaveAsync(AppearanceSettings.Default));

        Assert.Equal(99, load.SchemaVersion);
        Assert.Equal(99, save.SchemaVersion);
        Assert.Equal(original, await File.ReadAllBytesAsync(store.DocumentPath));
        Assert.Empty(Directory.GetFiles(directory.Path, "*.corrupt-*"));
    }

    [Theory]
    [InlineData("{not-json")]
    [InlineData("{\"schemaVersion\":2,\"theme\":\"unknown\",\"density\":\"regular\",\"increaseTransparency\":false,\"usageDisplay\":\"remaining\",\"resetTimeDisplay\":\"relative\",\"dashboardVisualization\":\"list\"}")]
    [InlineData("{\"schemaVersion\":1,\"theme\":\"system\"}")]
    // Schema 6 requires a whole transparency amount from 0 to 100.
    [InlineData("{\"schemaVersion\":6,\"theme\":\"light\",\"density\":\"compact\",\"transparencyAmount\":101,\"usageDisplay\":\"used\",\"resetTimeDisplay\":\"exact\",\"dashboardVisualization\":\"donut\",\"trayPopover\":{\"primaryMetric\":\"spendlast30days\",\"secondaryMetric\":\"none\",\"providerCount\":3,\"showProviderName\":true,\"isEnabled\":false}}")]
    [InlineData("{\"schemaVersion\":6,\"theme\":\"light\",\"density\":\"compact\",\"increaseTransparency\":true,\"usageDisplay\":\"used\",\"resetTimeDisplay\":\"exact\",\"dashboardVisualization\":\"donut\",\"trayPopover\":{\"primaryMetric\":\"spendlast30days\",\"secondaryMetric\":\"none\",\"providerCount\":3,\"showProviderName\":true,\"isEnabled\":false}}")]
    // An unreleased older schema is set aside like any unreadable document.
    [InlineData("{\"schemaVersion\":4,\"theme\":\"light\",\"density\":\"compact\",\"increaseTransparency\":true,\"usageDisplay\":\"used\",\"resetTimeDisplay\":\"exact\",\"dashboardVisualization\":\"donut\",\"trayPopover\":{\"primaryMetric\":\"spendlast30days\",\"secondaryMetric\":\"none\",\"providerCount\":3,\"showProviderName\":true,\"isEnabled\":false}}")]
    public async Task InvalidDocumentIsQuarantinedWithoutByteLoss(string json)
    {
        using var directory = new TempDirectory();
        var store = CreateStore(directory);
        byte[] original = Encoding.UTF8.GetBytes(json);
        await File.WriteAllBytesAsync(store.DocumentPath, original);

        var corrupt = Assert.IsType<AppearanceSettingsLoadResult.Corrupt>(await store.LoadAsync());

        Assert.False(File.Exists(store.DocumentPath));
        Assert.DoesNotContain(Path.DirectorySeparatorChar, corrupt.QuarantineFileName);
        Assert.DoesNotContain(Path.AltDirectorySeparatorChar, corrupt.QuarantineFileName);
        Assert.Equal(
            original,
            await File.ReadAllBytesAsync(Path.Combine(directory.Path, corrupt.QuarantineFileName)));
    }

    [Fact]
    public async Task OversizedDocumentIsQuarantinedWithoutByteLoss()
    {
        using var directory = new TempDirectory();
        var store = CreateStore(directory);
        byte[] original = new byte[AppearanceSettingsStore.MaxDocumentBytes + 1];
        Random.Shared.NextBytes(original);
        await File.WriteAllBytesAsync(store.DocumentPath, original);

        var corrupt = Assert.IsType<AppearanceSettingsLoadResult.Corrupt>(await store.LoadAsync());

        Assert.Equal(
            original,
            await File.ReadAllBytesAsync(Path.Combine(directory.Path, corrupt.QuarantineFileName)));
    }

    [Fact]
    public async Task SaveRefusesToReplaceAnInvalidExistingDocument()
    {
        using var directory = new TempDirectory();
        var store = CreateStore(directory);
        byte[] original = Encoding.UTF8.GetBytes("{broken");
        await File.WriteAllBytesAsync(store.DocumentPath, original);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => store.SaveAsync(AppearanceSettings.Default));

        Assert.Equal(original, await File.ReadAllBytesAsync(store.DocumentPath));
    }

    [Fact]
    public async Task PreCancelledOperationsDoNotTouchDisk()
    {
        using var directory = new TempDirectory();
        var store = CreateStore(directory);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => store.LoadAsync(cancellation.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => store.SaveAsync(AppearanceSettings.Default, cancellation.Token));

        Assert.False(File.Exists(store.DocumentPath));
    }

    [Fact]
    public async Task MissingDashboardPeriodAndHoverDelayUseDefaultsWithoutRewritingTheDocument()
    {
        using var directory = new TempDirectory();
        var store = CreateStore(directory);
        const string document = """
            {"schemaVersion":7,"theme":"system","density":"regular","transparencyAmount":0,"backdropType":"acrylic","surfaceTint":{"source":"off","strength":30,"customRgb":4617893},"usageDisplay":"remaining","resetTimeDisplay":"relative","dashboardVisualization":"list","trayPopover":{"primaryMetric":"sessionquota","secondaryMetric":"periodquota","providerCount":4,"showProviderName":false,"isEnabled":true}}
            """;
        await File.WriteAllTextAsync(store.DocumentPath, document);

        var loaded = Assert.IsType<AppearanceSettingsLoadResult.Loaded>(await store.LoadAsync());

        Assert.Equal(TrayPopoverSettings.DefaultHoverDelayMilliseconds, loaded.Settings.TrayPopover.HoverDelayMilliseconds);
        Assert.Equal(7, loaded.Settings.DashboardPeriodDays);
        using JsonDocument saved = JsonDocument.Parse(await File.ReadAllBytesAsync(store.DocumentPath));
        Assert.False(saved.RootElement.TryGetProperty("dashboardPeriodDays", out _));
        Assert.Equal(7, saved.RootElement.GetProperty("schemaVersion").GetInt32());
        Assert.False(saved.RootElement.GetProperty("trayPopover").TryGetProperty("hoverDelayMilliseconds", out _));
    }

    [Fact]
    public async Task HoverDelayRoundTrips()
    {
        using var directory = new TempDirectory();
        var store = CreateStore(directory);
        var settings = new AppearanceSettings(
            AppThemeMode.System,
            AppDensityMode.Regular,
            0,
            UsageDisplayMode.Remaining,
            ResetTimeDisplayMode.Relative,
            trayPopover: new TrayPopoverSettings(
                TrayPopoverMetric.SessionQuota,
                TrayPopoverMetric.PeriodQuota,
                TrayPopoverSettings.MaxProviderCount,
                false,
                hoverDelayMilliseconds: 0));

        Assert.IsType<AppearanceSettingsSaveResult.Saved>(await store.SaveAsync(settings));
        var loaded = Assert.IsType<AppearanceSettingsLoadResult.Loaded>(await store.LoadAsync());

        Assert.Equal(0, loaded.Settings.TrayPopover.HoverDelayMilliseconds);
    }

    private static AppearanceSettingsStore CreateStore(TempDirectory directory) =>
        new(Path.Combine(directory.Path, AppearanceSettingsStore.DefaultFileName));

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "TokenUsage.Appearance.Tests",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
