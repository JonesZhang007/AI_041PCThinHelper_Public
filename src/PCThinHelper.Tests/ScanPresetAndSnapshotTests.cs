using PCThinHelper.Core.Cleanup;
using PCThinHelper.Core.Data;
using PCThinHelper.Core.Scanning;
using Xunit;

namespace PCThinHelper.Tests;

public sealed class ScanPresetAndSnapshotTests
{
    private static ScanOptions Options(string root, params string[] skips) => new(
        new[] { root },
        Array.Empty<string>(),
        4,
        2L * 1024 * 1024 * 1024,
        5L * 1024 * 1024 * 1024,
        10)
    {
        SkipDirectoryNames = skips
    };

    [Fact]
    public async Task ScanAsync_SkipsNamedDirectoriesEntirely()
    {
        using var fixture = new TempDirFixture();
        var root = Path.Combine(fixture.Root, "preset");
        Directory.CreateDirectory(Path.Combine(root, "keep"));
        Directory.CreateDirectory(Path.Combine(root, "node_modules", "deep"));
        Directory.CreateDirectory(Path.Combine(root, ".git", "objects"));
        await File.WriteAllTextAsync(Path.Combine(root, "keep", "a.txt"), "a");
        await File.WriteAllTextAsync(Path.Combine(root, "node_modules", "deep", "b.txt"), "bb");
        await File.WriteAllTextAsync(Path.Combine(root, ".git", "objects", "c.txt"), "ccc");

        var store = await SqliteStore.InitializeAsync(fixture.DatabasePath);
        var coordinator = new ScanCoordinator(store, new PathSafetyService());

        var result = await coordinator.ScanAsync(
            Options(root, "node_modules", ".git"), null, CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Single(result.Files);
        Assert.EndsWith("a.txt", result.Files[0].FullPath);
    }

    [Fact]
    public async Task ScanAsync_WithoutSkips_IncludesAllDirectories()
    {
        using var fixture = new TempDirFixture();
        var root = Path.Combine(fixture.Root, "full");
        Directory.CreateDirectory(Path.Combine(root, "node_modules"));
        await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "a");
        await File.WriteAllTextAsync(Path.Combine(root, "node_modules", "b.txt"), "bb");

        var store = await SqliteStore.InitializeAsync(fixture.DatabasePath);
        var coordinator = new ScanCoordinator(store, new PathSafetyService());
        var result = await coordinator.ScanAsync(Options(root), null, CancellationToken.None);

        Assert.Equal(2, result.FileCount);
    }

    [Fact]
    public async Task Snapshot_RoundTripsResultsAndTree()
    {
        using var fixture = new TempDirFixture();
        var root = Path.Combine(fixture.Root, "snapshot");
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "same-content");
        await File.WriteAllTextAsync(Path.Combine(root, "b.txt"), "same-content");

        var store = await SqliteStore.InitializeAsync(fixture.DatabasePath);
        var coordinator = new ScanCoordinator(store, new PathSafetyService());
        var result = await coordinator.ScanAsync(Options(root), null, CancellationToken.None);
        var service = new ScanSnapshotService(store);

        await service.SaveAsync(result, ScanPresets.QuickId);
        var loaded = await service.LoadLatestAsync();

        Assert.NotNull(loaded);
        Assert.Equal(ScanPresets.QuickId, loaded.PresetId);
        Assert.Equal(result.FileCount, loaded.FileCount);

        var reused = ScanSnapshotService.ToResult(loaded);
        Assert.Empty(reused.Files);
        Assert.Single(reused.Duplicates);
        Assert.Equal(2, reused.Duplicates[0].Files.Count);
        Assert.NotNull(reused.Tree);
        Assert.NotNull(reused.Tree.Find(root));
    }

    [Fact]
    public async Task Snapshot_DoesNotKeepCancelledScan()
    {
        using var fixture = new TempDirFixture();
        var root = Path.Combine(fixture.Root, "cancel");
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "x");

        var store = await SqliteStore.InitializeAsync(fixture.DatabasePath);
        var coordinator = new ScanCoordinator(store, new PathSafetyService());
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var result = await coordinator.ScanAsync(Options(root), null, cts.Token);
        var service = new ScanSnapshotService(store);

        await service.SaveAsync(result, ScanPresets.QuickId);

        Assert.Null(await service.LoadLatestAsync());
    }

    [Fact]
    public async Task Snapshot_DeleteRemovesLatest()
    {
        using var fixture = new TempDirFixture();
        var root = Path.Combine(fixture.Root, "delete");
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "x");

        var store = await SqliteStore.InitializeAsync(fixture.DatabasePath);
        var coordinator = new ScanCoordinator(store, new PathSafetyService());
        var result = await coordinator.ScanAsync(Options(root), null, CancellationToken.None);
        var service = new ScanSnapshotService(store);
        await service.SaveAsync(result, ScanPresets.FullId);
        Assert.NotNull(await service.LoadLatestAsync());

        await service.DeleteAsync(result.TaskId);

        Assert.Null(await service.LoadLatestAsync());
    }

    [Fact]
    public void Presets_QuickSkipsDevDirectories_FullDoesNot()
    {
        Assert.Contains("node_modules", ScanPresets.Quick.SkipDirectoryNames);
        Assert.Contains(".git", ScanPresets.Quick.SkipDirectoryNames);
        Assert.Empty(ScanPresets.Full.SkipDirectoryNames);
        Assert.Equal(ScanPresets.Quick, ScanPresets.Find(ScanPresets.QuickId));
        Assert.Equal(ScanPresets.Full, ScanPresets.Find(ScanPresets.FullId));
    }

    [Fact]
    public void Presets_GarbageOnlyExcludesUserFolders()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.Equal(ScanPresets.GarbageOnly, ScanPresets.Find(ScanPresets.GarbageOnlyId));
        Assert.Contains(ScanPresets.GarbageOnly, ScanPresets.All);
        Assert.DoesNotContain(
            ScanPresets.GarbageOnly.Roots,
            r => r.Equals(Path.Combine(profile, "Downloads"), StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(
            ScanPresets.GarbageOnly.Roots,
            r => r.Equals(Path.Combine(profile, "Desktop"), StringComparison.OrdinalIgnoreCase));
        Assert.NotEmpty(ScanPresets.GarbageOnly.Roots);
    }

    [Fact]
    public async Task ScanAsync_JunkOnlySkipsHashAndDuplicateAnalysis()
    {
        using var fixture = new TempDirFixture();
        var root = Path.Combine(fixture.Root, "junkonly");
        Directory.CreateDirectory(root);
        const string content = "same-content-long-enough-1234567890";
        await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), content);
        await File.WriteAllTextAsync(Path.Combine(root, "b.txt"), content);

        var store = await SqliteStore.InitializeAsync(fixture.DatabasePath);
        var coordinator = new ScanCoordinator(store, new PathSafetyService());

        // 对照组：常规扫描应识别出重复组。
        var normal = await coordinator.ScanAsync(Options(root), null, CancellationToken.None);
        Assert.Single(normal.Duplicates);

        var junkOnly = await coordinator.ScanAsync(
            Options(root) with { JunkOnly = true }, null, CancellationToken.None);

        Assert.Equal("completed", junkOnly.Status);
        Assert.Equal(2, junkOnly.FileCount);
        Assert.Empty(junkOnly.Duplicates);
        Assert.Empty(junkOnly.LargeFiles);
        Assert.All(junkOnly.Files, f => Assert.Null(f.Sha256));
    }

    [Fact]
    public async Task Snapshot_LoadLatestForPreset_IsolatedPerPreset()
    {
        using var fixture = new TempDirFixture();
        var root = Path.Combine(fixture.Root, "isolated");
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "content");

        var store = await SqliteStore.InitializeAsync(fixture.DatabasePath);
        var coordinator = new ScanCoordinator(store, new PathSafetyService());
        var service = new ScanSnapshotService(store);

        var quick = await coordinator.ScanAsync(Options(root), null, CancellationToken.None);
        await service.SaveAsync(quick, ScanPresets.QuickId);
        var junk = await coordinator.ScanAsync(
            Options(root) with { JunkOnly = true }, null, CancellationToken.None);
        await service.SaveAsync(junk, ScanPresets.GarbageOnlyId);

        var quickLoaded = await service.LoadLatestForPresetAsync(ScanPresets.QuickId);
        var junkLoaded = await service.LoadLatestForPresetAsync(ScanPresets.GarbageOnlyId);
        var anyLoaded = await service.LoadLatestAsync();

        Assert.NotNull(quickLoaded);
        Assert.NotNull(junkLoaded);
        Assert.Equal(quick.TaskId, quickLoaded.TaskId);
        Assert.Equal(junk.TaskId, junkLoaded.TaskId);
        Assert.Equal(junk.TaskId, anyLoaded!.TaskId);
    }
}
