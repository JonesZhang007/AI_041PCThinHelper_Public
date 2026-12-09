using Microsoft.Data.Sqlite;
using PCThinHelper.Core.Cleanup;
using PCThinHelper.Core.Data;
using PCThinHelper.Core.Scanning;
using Xunit;

namespace PCThinHelper.Tests;

public sealed class ScanCoordinatorTests
{
    private sealed class SyncProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }

    private static ScanOptions Options(string root, params string[] excludes) => new(
        new[] { root },
        excludes,
        1024,
        2L * 1024 * 1024 * 1024,
        5L * 1024 * 1024 * 1024,
        10);

    [Fact]
    public async Task ScanAsync_ProducesEntriesAndPersists()
    {
        using var fixture = new TempDirFixture();
        var root = Path.Combine(fixture.Root, "scan");
        Directory.CreateDirectory(Path.Combine(root, "sub"));
        await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "aaa");
        await File.WriteAllTextAsync(Path.Combine(root, "sub", "b.txt"), "bbbb");

        var store = await SqliteStore.InitializeAsync(fixture.DatabasePath);
        var coordinator = new ScanCoordinator(store, new PathSafetyService());
        var progresses = new List<ScanProgress>();

        var result = await coordinator.ScanAsync(
            Options(root),
            new SyncProgress<ScanProgress>(progresses.Add),
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Equal(2, result.FileCount);
        Assert.Equal(7, result.UniqueBytes);
        Assert.Contains(result.Files, f => f.FullPath.EndsWith("b.txt"));
        Assert.Contains(progresses, p => p.Stage == "完成" && p.Percent == 100);

        using var connection = store.CreateConnection();
        using var taskCommand = connection.CreateCommand();
        taskCommand.CommandText = "SELECT status, file_count, unique_bytes FROM scan_tasks WHERE id = $id;";
        taskCommand.Parameters.AddWithValue("$id", result.TaskId);
        using var reader = await taskCommand.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal("completed", reader.GetString(0));
        Assert.Equal(2, reader.GetInt32(1));
        Assert.Equal(7, reader.GetInt64(2));

        using var itemCommand = connection.CreateCommand();
        itemCommand.CommandText = "SELECT COUNT(*) FROM scan_items WHERE task_id = $id;";
        itemCommand.Parameters.AddWithValue("$id", result.TaskId);
        Assert.Equal(2, Convert.ToInt32(await itemCommand.ExecuteScalarAsync()));
    }

    [Fact]
    public async Task ScanAsync_HonorsExcludeList()
    {
        using var fixture = new TempDirFixture();
        var root = Path.Combine(fixture.Root, "scan");
        var excluded = Path.Combine(root, "skip");
        Directory.CreateDirectory(excluded);
        await File.WriteAllTextAsync(Path.Combine(root, "keep.txt"), "1");
        await File.WriteAllTextAsync(Path.Combine(excluded, "drop.txt"), "222");

        var store = await SqliteStore.InitializeAsync(fixture.DatabasePath);
        var coordinator = new ScanCoordinator(store, new PathSafetyService());

        var result = await coordinator.ScanAsync(
            Options(root, excluded),
            null,
            CancellationToken.None);

        Assert.Single(result.Files);
        Assert.EndsWith("keep.txt", result.Files[0].FullPath);
    }

    [Fact]
    public async Task ScanAsync_PreCancelledToken_ReturnsCancelledAndPersistsState()
    {
        using var fixture = new TempDirFixture();
        var root = Path.Combine(fixture.Root, "scan");
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "x");

        var store = await SqliteStore.InitializeAsync(fixture.DatabasePath);
        var coordinator = new ScanCoordinator(store, new PathSafetyService());
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var result = await coordinator.ScanAsync(Options(root), null, cts.Token);

        Assert.Equal("cancelled", result.Status);

        using var connection = store.CreateConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT status FROM scan_tasks WHERE id = $id;";
        command.Parameters.AddWithValue("$id", result.TaskId);
        Assert.Equal("cancelled", (await command.ExecuteScalarAsync())?.ToString());
    }

    [Fact]
    public async Task ScanAsync_MissingRoot_RecordsSkip()
    {
        using var fixture = new TempDirFixture();
        var missing = Path.Combine(fixture.Root, "not-exist");
        var store = await SqliteStore.InitializeAsync(fixture.DatabasePath);
        var coordinator = new ScanCoordinator(store, new PathSafetyService());

        var result = await coordinator.ScanAsync(Options(missing), null, CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Empty(result.Files);
        Assert.Contains(result.SkippedPaths, s => s.Contains("目录不存在"));
    }
}
