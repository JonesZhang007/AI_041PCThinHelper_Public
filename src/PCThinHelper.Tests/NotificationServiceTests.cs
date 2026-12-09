using PCThinHelper.Core.Configuration;
using PCThinHelper.Core.Data;
using PCThinHelper.Core.Notifications;
using PCThinHelper.Core.Scanning;
using Xunit;

namespace PCThinHelper.Tests;

public sealed class NotificationServiceTests
{
    private sealed class FakeDiskProvider(double usedPercent) : IDiskUsageProvider
    {
        public DiskUsageInfo? GetFor(string path) =>
            new(@"C:\", 1000, (long)(1000 * usedPercent / 100));
    }

    private static readonly DateOnly FixedDay = new(2026, 11, 26);

    private static Task<SqliteStore> Store(TempDirFixture fixture) =>
        SqliteStore.InitializeAsync(fixture.DatabasePath);

    private static NotificationContext Context(
        string root,
        IReadOnlyList<DuplicateGroup>? duplicates = null,
        IReadOnlyList<LargeItem>? largeItems = null) =>
        new(
            new[] { root },
            Array.Empty<FileEntry>(),
            duplicates ?? Array.Empty<DuplicateGroup>(),
            largeItems ?? Array.Empty<LargeItem>(),
            Array.Empty<LargeItem>());

    private static DuplicateGroup DuplicateGroupOf(long reclaimBytes)
    {
        var keepPath = Path.Combine(Path.GetTempPath(), "keep.bin");
        var keep = new FileEntry(keepPath, reclaimBytes, "file", "low", null, DateTimeOffset.UtcNow, "{}");
        var drop = keep with { FullPath = Path.Combine(Path.GetTempPath(), "drop.bin") };
        return new DuplicateGroup("abc123", new[] { keep, drop }, keepPath);
    }

    private static LargeItem LargeItemOf(long bytes, double? ratioDisk = 20.0) =>
        new(@"C:\scan\big.dat", "file", bytes, ratioDisk, null, null, 1, 0, "{}");

    [Fact]
    public async Task ThreeCategories_PopupsTwo_BannersKeepAll_AndNavigationOnly()
    {
        using var fixture = new TempDirFixture();
        var store = await Store(fixture);
        var settings = await SettingsService.CreateAsync(store);
        var service = new NotificationService(store, settings, new FakeDiskProvider(95), () => FixedDay);
        var probeFile = Path.Combine(fixture.Root, "probe.txt");
        await File.WriteAllTextAsync(probeFile, "unchanged");
        var context = Context(
            fixture.Root,
            new[] { DuplicateGroupOf(1610612736) },
            new[] { LargeItemOf(2147483648) });

        var plan = await service.EvaluateAsync(context, CancellationToken.None);
        var before = Directory.GetFiles(fixture.Root).Select(Path.GetFileName).OrderBy(x => x).ToArray();
        foreach (var card in plan.Cards)
        {
            _ = NotificationService.ResolveTarget(card.Category);
        }
        var after = Directory.GetFiles(fixture.Root).Select(Path.GetFileName).OrderBy(x => x).ToArray();

        Assert.Equal(3, plan.Cards.Count);
        Assert.Equal(2, plan.Popups.Count);
        Assert.Equal(3, plan.Banners.Count);
        Assert.Equal(new[] { "disk", "large_item" }, plan.Popups.Select(c => c.Category).ToArray());
        Assert.Equal("duplicate", plan.Cards[2].Category);
        Assert.Equal(NotificationTarget.DashboardJunk, plan.Cards[0].Target);
        Assert.Equal(NotificationTarget.LargeItemsView, plan.Cards[1].Target);
        Assert.Equal(NotificationTarget.DuplicateView, plan.Cards[2].Target);
        Assert.Equal("释放C盘空间 →", plan.Cards[0].PrimaryButtonText);
        Assert.Equal("立即清理", plan.Cards[2].PrimaryButtonText);
        Assert.Equal("C 盘已用 95%", plan.Cards[0].Title);
        Assert.Contains("1.5 GB", plan.Cards[2].Title, StringComparison.Ordinal);
        Assert.Equal(before, after);
        Assert.Equal("unchanged", await File.ReadAllTextAsync(probeFile));
    }

    [Fact]
    public async Task SameDayTwice_SecondScanHasNoPopupsButBannersRemain()
    {
        using var fixture = new TempDirFixture();
        var store = await Store(fixture);
        var settings = await SettingsService.CreateAsync(store);
        var service = new NotificationService(store, settings, new FakeDiskProvider(95), () => FixedDay);
        var context = Context(
            fixture.Root,
            new[] { DuplicateGroupOf(1610612736) },
            new[] { LargeItemOf(2147483648) });

        var first = await service.EvaluateAsync(context, CancellationToken.None);
        var second = await service.EvaluateAsync(context, CancellationToken.None);

        Assert.Equal(2, first.Popups.Count);
        Assert.Empty(second.Popups);
        Assert.Equal(3, second.Banners.Count);
        Assert.All(second.Cards, card => Assert.True(card.ShownToday));
    }

    [Fact]
    public async Task SuppressDisk_DuplicateAndLargeStillPopup()
    {
        using var fixture = new TempDirFixture();
        var store = await Store(fixture);
        var settings = await SettingsService.CreateAsync(store);
        var service = new NotificationService(store, settings, new FakeDiskProvider(95), () => FixedDay);
        var context = Context(
            fixture.Root,
            new[] { DuplicateGroupOf(1610612736) },
            new[] { LargeItemOf(2147483648) });
        await service.SuppressAsync("disk");

        var plan = await service.EvaluateAsync(context, CancellationToken.None);

        Assert.DoesNotContain(plan.Popups, card => card.Category == "disk");
        Assert.Equal(new[] { "large_item", "duplicate" }, plan.Popups.Select(c => c.Category).ToArray());
        Assert.True(await service.IsSuppressedAsync("disk"));
        Assert.False(await service.IsSuppressedAsync("duplicate"));
        Assert.Equal(3, plan.Banners.Count);

        using var connection = store.CreateConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT suppressed FROM notifications WHERE category = 'disk' AND shown_date = '2026-11-26';";
        Assert.Equal(1, Convert.ToInt32(await command.ExecuteScalarAsync()));
    }

    [Fact]
    public async Task Dismiss_DoesNotSuppress_AndResetAllowsPopupAgain()
    {
        using var fixture = new TempDirFixture();
        var store = await Store(fixture);
        var settings = await SettingsService.CreateAsync(store);
        var service = new NotificationService(store, settings, new FakeDiskProvider(95), () => FixedDay);
        var context = Context(fixture.Root);

        var first = await service.EvaluateAsync(context, CancellationToken.None);
        var diskCard = Assert.Single(first.Popups);
        service.Dismiss(diskCard);

        Assert.True(diskCard.Dismissed);
        Assert.False(await service.IsSuppressedAsync("disk"));

        await service.SuppressAsync("disk");
        Assert.True(await service.IsSuppressedAsync("disk"));
        Assert.Empty((await service.EvaluateAsync(context, CancellationToken.None)).Popups);

        await service.ResetSuppressionAsync("disk");
        var afterReset = await service.EvaluateAsync(context, CancellationToken.None);

        Assert.False(await service.IsSuppressedAsync("disk"));
        Assert.Equal("disk", Assert.Single(afterReset.Popups).Category);
    }

    [Fact]
    public async Task BelowThresholds_NoCards()
    {
        using var fixture = new TempDirFixture();
        var store = await Store(fixture);
        var settings = await SettingsService.CreateAsync(store);
        var service = new NotificationService(store, settings, new FakeDiskProvider(89), () => FixedDay);
        var context = Context(
            fixture.Root,
            new[] { DuplicateGroupOf(966367641) },
            Array.Empty<LargeItem>());

        var plan = await service.EvaluateAsync(context, CancellationToken.None);

        Assert.Empty(plan.Cards);
        Assert.Empty(plan.Popups);
        Assert.Empty(plan.Banners);
    }

    [Fact]
    public async Task LargeItem_ZeroDenominator_ShowsDashAndOrangeAccent()
    {
        using var fixture = new TempDirFixture();
        var store = await Store(fixture);
        var settings = await SettingsService.CreateAsync(store);
        var service = new NotificationService(store, settings, new FakeDiskProvider(10), () => FixedDay);
        var context = Context(fixture.Root, largeItems: new[] { LargeItemOf(2147483648, ratioDisk: null) });

        var card = Assert.Single((await service.EvaluateAsync(context, CancellationToken.None)).Cards);

        Assert.Contains("占比 —", card.Title, StringComparison.Ordinal);
        Assert.Equal("orange", card.Accent);
        Assert.Equal(NotificationTarget.LargeItemsView, card.Target);
    }

    [Fact]
    public async Task UnknownCategory_IsRejected()
    {
        using var fixture = new TempDirFixture();
        var store = await Store(fixture);
        var settings = await SettingsService.CreateAsync(store);
        var service = new NotificationService(store, settings, new FakeDiskProvider(95), () => FixedDay);

        await Assert.ThrowsAsync<ArgumentException>(() => service.SuppressAsync("bogus"));
        Assert.Throws<ArgumentException>(() => NotificationService.ResolveTarget("bogus"));
    }
}
