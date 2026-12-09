using Microsoft.Data.Sqlite;
using PCThinHelper.Core;
using PCThinHelper.Core.Cleanup;
using PCThinHelper.Core.Data;
using PCThinHelper.Core.Scanning;
using Xunit;

namespace PCThinHelper.Tests;

public sealed class CleanupExecutorTests
{
    private sealed class SyncProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }

    private sealed class FakeGateway : IFileSystemGateway
    {
        public List<(string Path, bool IsDirectory, bool Recycle)> Calls { get; } = new();

        public HashSet<string> FailPaths { get; } = new(StringComparer.OrdinalIgnoreCase);

        public void SendToRecycleBin(string path, bool isDirectory)
        {
            Calls.Add((path, isDirectory, true));
            if (FailPaths.Contains(path))
            {
                throw new IOException("模拟回收站不可用");
            }

            Remove(path, isDirectory);
        }

        public void DeletePermanently(string path, bool isDirectory)
        {
            Calls.Add((path, isDirectory, false));
            Remove(path, isDirectory);
        }

        private static void Remove(string path, bool isDirectory)
        {
            if (isDirectory)
            {
                Directory.Delete(path, recursive: true);
            }
            else
            {
                File.Delete(path);
            }
        }
    }

    private static async Task<(SqliteStore Store, FakeGateway Gateway, CleanupService Service)> CreateAsync(
        TempDirFixture fixture)
    {
        var store = await SqliteStore.InitializeAsync(fixture.DatabasePath);
        var gateway = new FakeGateway();
        var executor = new RecycleBinCleanupExecutor(store, new PathSafetyService(), gateway);
        var service = new CleanupService(store, new PathSafetyService(), executor);
        return (store, gateway, service);
    }

    private static FileEntry Entry(string path, long bytes, string flags = "{}") =>
        new(path, bytes, "file", "low", null, DateTimeOffset.UtcNow, flags);

    private static CleanupManifest ManualManifest(
        string id,
        CleanupDestination destination,
        params CleanupItem[] items) =>
        new(
            id,
            destination,
            items,
            DateTimeOffset.UtcNow,
            Array.Empty<string>());

    private static CleanupItem ManualItem(string path, long bytes, string flags = "{}") =>
        new(path, bytes, "file", "low", false, null, null,
            "recycle", flags);

    [Fact]
    public async Task PermanentDelete_AfterTwoConfirmations_RemovesFile()
    {
        using var fixture = new TempDirFixture();
        var file = Path.Combine(fixture.Root, "delete-me.txt");
        await File.WriteAllTextAsync(file, "data");
        var (_, gateway, service) = await CreateAsync(fixture);
        var manifest = service.BuildManifest(new[] { Entry(file, 4) }, CleanupDestination.Permanent);

        await service.Confirm1Async(manifest.Id, true, CancellationToken.None);
        await service.Confirm2Async(manifest.Id, "永久删除", CancellationToken.None, permanentWarning: true);
        var result = await service.ExecuteAsync(manifest.Id, null, CancellationToken.None);

        Assert.Equal(1, result.Success);
        Assert.Equal(4, result.ActualBytes);
        Assert.False(File.Exists(file));
        Assert.Contains(gateway.Calls, c => c.Path == file && !c.Recycle);
    }

    [Fact]
    public async Task RecycleBinFailure_IsSkippedAndNeverDowngradedToPermanent()
    {
        using var fixture = new TempDirFixture();
        var file = Path.Combine(fixture.Root, "recycle-fail.txt");
        await File.WriteAllTextAsync(file, "data");
        var (store, gateway, service) = await CreateAsync(fixture);
        gateway.FailPaths.Add(file);
        var manifest = service.BuildManifest(new[] { Entry(file, 4) }, CleanupDestination.RecycleBin);

        await service.Confirm1Async(manifest.Id, true, CancellationToken.None);
        await service.Confirm2Async(manifest.Id, "删除", CancellationToken.None);
        var result = await service.ExecuteAsync(manifest.Id, null, CancellationToken.None);

        Assert.Equal(0, result.Success);
        Assert.Equal(1, result.Skipped);
        Assert.Equal(0, result.ActualBytes);
        Assert.True(File.Exists(file));
        Assert.All(gateway.Calls, c => Assert.True(c.Recycle));

        using var connection = store.CreateConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT error_code FROM cleanup_items WHERE task_id = $id;";
        command.Parameters.AddWithValue("$id", manifest.Id);
        Assert.Equal(ErrorCodes.CleanRecycle, (await command.ExecuteScalarAsync())?.ToString());
    }

    [Fact]
    public async Task SecondValidation_BlocksProtectedPathEvenAfterConfirmation()
    {
        using var fixture = new TempDirFixture();
        var (_, gateway, service) = await CreateAsync(fixture);
        var windows = Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows";
        var systemFile = Path.Combine(windows, "System32", "drivers", "etc", "hosts");
        var manifest = ManualManifest(
            "manual-protected",
            CleanupDestination.RecycleBin,
            ManualItem(systemFile, 100));

        var result = await new RecycleBinCleanupExecutor(
            await SqliteStore.InitializeAsync(fixture.DatabasePath),
            new PathSafetyService(),
            gateway).ExecuteAsync(manifest, null, CancellationToken.None);

        Assert.Equal(1, result.Skipped);
        Assert.Empty(gateway.Calls);
    }

    [Fact]
    public async Task SingleFailure_DoesNotStopRemainingItems()
    {
        using var fixture = new TempDirFixture();
        var bad = Path.Combine(fixture.Root, "bad.txt");
        var good = Path.Combine(fixture.Root, "good.txt");
        await File.WriteAllTextAsync(bad, "bad");
        await File.WriteAllTextAsync(good, "good");
        var (_, gateway, service) = await CreateAsync(fixture);
        gateway.FailPaths.Add(bad);
        var manifest = service.BuildManifest(
            new[] { Entry(bad, 3), Entry(good, 4) },
            CleanupDestination.RecycleBin);
        await service.Confirm1Async(manifest.Id, true, CancellationToken.None);
        await service.Confirm2Async(manifest.Id, "删除", CancellationToken.None);

        var result = await service.ExecuteAsync(manifest.Id, null, CancellationToken.None);

        Assert.Equal(1, result.Success);
        Assert.Equal(1, result.Skipped);
        Assert.Equal(4, result.ActualBytes);
        Assert.True(File.Exists(bad));
        Assert.False(File.Exists(good));
    }

    [Fact]
    public async Task PreCancelledToken_DeletesNothing()
    {
        using var fixture = new TempDirFixture();
        var file = Path.Combine(fixture.Root, "cancel.txt");
        await File.WriteAllTextAsync(file, "data");
        var (_, gateway, service) = await CreateAsync(fixture);
        var manifest = service.BuildManifest(new[] { Entry(file, 4) }, CleanupDestination.Permanent);
        await service.Confirm1Async(manifest.Id, true, CancellationToken.None);
        await service.Confirm2Async(manifest.Id, "永久删除", CancellationToken.None, permanentWarning: true);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.ExecuteAsync(manifest.Id, null, cts.Token));

        Assert.True(File.Exists(file));
        Assert.Empty(gateway.Calls);
        Assert.Equal(CleanupStage.Cancelled, service.GetStage(manifest.Id));
    }

    [Fact]
    public async Task MissingAndRecycleFailure_AreReportedWithDistinctReasons()
    {
        using var fixture = new TempDirFixture();
        var gone = Path.Combine(fixture.Root, "already-gone.txt");
        var locked = Path.Combine(fixture.Root, "locked.txt");
        await File.WriteAllTextAsync(locked, "data");
        var (store, gateway, service) = await CreateAsync(fixture);
        gateway.FailPaths.Add(locked);
        var manifest = service.BuildManifest(
            new[] { Entry(gone, 1), Entry(locked, 4) },
            CleanupDestination.RecycleBin);
        await service.Confirm1Async(manifest.Id, true, CancellationToken.None);
        await service.Confirm2Async(manifest.Id, "删除", CancellationToken.None);

        var result = await service.ExecuteAsync(manifest.Id, null, CancellationToken.None);

        Assert.Equal(2, result.Skipped);
        Assert.Equal(1, result.Reasons[ErrorCodes.CleanMissing]);
        Assert.Equal(1, result.Reasons[ErrorCodes.CleanRecycle]);
        Assert.Equal(1, result.ReasonBytes[ErrorCodes.CleanMissing]);
        Assert.Equal(4, result.ReasonBytes[ErrorCodes.CleanRecycle]);
        Assert.Equal(5, result.MissedBytes);
        Assert.True(File.Exists(locked));
        _ = store;
    }

    [Fact]
    public async Task RecycleDirectory_RemovesDirectoryAndReportsProgress()
    {
        using var fixture = new TempDirFixture();
        var dir = Path.Combine(fixture.Root, "folder");
        Directory.CreateDirectory(dir);
        await File.WriteAllTextAsync(Path.Combine(dir, "a.txt"), "aaa");
        var (_, gateway, service) = await CreateAsync(fixture);
        var manifest = service.BuildManifest(
            new[] { new FileEntry(dir, 3, "user_temp", "low", null, DateTimeOffset.UtcNow, "{}") },
            CleanupDestination.RecycleBin);
        await service.Confirm1Async(manifest.Id, true, CancellationToken.None);
        await service.Confirm2Async(manifest.Id, "删除", CancellationToken.None);
        var progresses = new List<ScanProgress>();

        var result = await service.ExecuteAsync(
            manifest.Id,
            new SyncProgress<ScanProgress>(progresses.Add),
            CancellationToken.None);

        Assert.Equal(1, result.Success);
        Assert.False(Directory.Exists(dir));
        Assert.Contains(gateway.Calls, c => c.IsDirectory && c.Recycle);
        Assert.Contains(progresses, p => p.Stage == "cleanup" && p.Percent == 100);
    }

    [Fact]
    public async Task Progress_ReportsAbsoluteDoneAndTotal_ForManyItems()
    {
        // 项数极多时整数百分比长期为 0（如 1/13475 => 0%），
        // 必须上报 Done/Total 绝对进度，UI 才能显示"第 N/M 项"，避免误判卡死。
        using var fixture = new TempDirFixture();
        var files = new List<string>();
        for (var i = 0; i < 3; i++)
        {
            var path = Path.Combine(fixture.Root, $"abs-{i}.tmp");
            await File.WriteAllTextAsync(path, "x");
            files.Add(path);
        }

        var (_, _, service) = await CreateAsync(fixture);
        var manifest = service.BuildManifest(
            files.Select(f => Entry(f, 1)).ToArray(),
            CleanupDestination.RecycleBin);
        await service.Confirm1Async(manifest.Id, true, CancellationToken.None);
        await service.Confirm2Async(manifest.Id, "删除", CancellationToken.None);
        var progresses = new List<ScanProgress>();

        await service.ExecuteAsync(
            manifest.Id,
            new SyncProgress<ScanProgress>(progresses.Add),
            CancellationToken.None);

        var cleanup = progresses.Where(p => p.Stage == "cleanup").ToList();
        Assert.Equal(3, cleanup.Count);
        Assert.All(cleanup, p => Assert.Equal(3, p.Total));
        Assert.Equal(new[] { 1, 2, 3 }, cleanup.Select(p => p.Done).ToArray());
        Assert.Equal(100, cleanup[^1].Percent);
    }
}
