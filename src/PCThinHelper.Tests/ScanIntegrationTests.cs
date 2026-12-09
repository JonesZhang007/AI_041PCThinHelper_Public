using Microsoft.Data.Sqlite;
using PCThinHelper.Core.Cleanup;
using PCThinHelper.Core.Data;
using PCThinHelper.Core.Scanning;
using Xunit;

namespace PCThinHelper.Tests;

public sealed class ScanIntegrationTests
{
    [Fact]
    public async Task ScanAsync_ProducesJunkDuplicateLarge_AndPersistsAll()
    {
        using var fixture = new TempDirFixture();
        var root = Path.Combine(fixture.Root, "scan");
        var sub = Path.Combine(root, "sub");
        Directory.CreateDirectory(sub);
        var duplicateA = Path.Combine(root, "copy-a.txt");
        var duplicateB = Path.Combine(root, "copy-b.bin");
        var bigFile = Path.Combine(sub, "big.dat");
        var smallFile = Path.Combine(root, "small.txt");
        await File.WriteAllTextAsync(duplicateA, "duplicated");
        await File.WriteAllTextAsync(duplicateB, "duplicated");
        await File.WriteAllTextAsync(bigFile, new string('Z', 200));
        await File.WriteAllTextAsync(smallFile, "x");

        var store = await SqliteStore.InitializeAsync(fixture.DatabasePath);
        var coordinator = new ScanCoordinator(store, new PathSafetyService());
        var options = new ScanOptions(
            new[] { root },
            Array.Empty<string>(),
            DuplicateMinBytes: 4,
            LargeFileBytes: 150,
            LargeFolderBytes: 180,
            LargeFolderDiskPercent: 1000);

        var result = await coordinator.ScanAsync(options, null, CancellationToken.None);
        var largeStore = new LargeItemStore(store);
        var dbFiles = await largeStore.QueryAsync(result.TaskId, "file");
        var dbFolders = await largeStore.QueryAsync(result.TaskId, "folder");

        Assert.Equal("completed", result.Status);
        Assert.Equal(10 + 10 + 200 + 1, result.UniqueBytes);
        Assert.NotEmpty(result.Junk);
        Assert.Single(result.Duplicates);
        Assert.Equal(2, result.Duplicates[0].Files.Count);
        Assert.Contains(result.LargeFiles, f => f.FullPath == bigFile);
        Assert.Contains(result.LargeFolders, f => f.FullPath == sub && f.FileCount == 1);
        Assert.Contains(dbFiles, f => f.FullPath == bigFile && f.RatioScope == 90.5);
        Assert.Contains(dbFolders, f => f.FullPath == sub);

        using var connection = store.CreateConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT category, risk, sha256, flags_json FROM scan_items
            WHERE task_id = $task AND full_path = $path;
            """;
        command.Parameters.AddWithValue("$task", result.TaskId);
        command.Parameters.AddWithValue("$path", bigFile);
        using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal("user_temp", reader.GetString(0));
        Assert.Contains("LargeFile", reader.GetString(3), StringComparison.OrdinalIgnoreCase);
        await reader.CloseAsync();

        using var dupCommand = connection.CreateCommand();
        dupCommand.CommandText = """
            SELECT flags_json, sha256 FROM scan_items
            WHERE task_id = $task AND full_path = $path;
            """;
        dupCommand.Parameters.AddWithValue("$task", result.TaskId);
        dupCommand.Parameters.AddWithValue("$path", duplicateA);
        using var dupReader = await dupCommand.ExecuteReaderAsync();
        Assert.True(await dupReader.ReadAsync());
        Assert.Contains("Duplicate", dupReader.GetString(0), StringComparison.OrdinalIgnoreCase);
        Assert.False(dupReader.IsDBNull(1));
    }

    [Fact]
    public async Task LargeItemStore_ZeroDenominator_ShowsDash()
    {
        using var fixture = new TempDirFixture();
        var store = await SqliteStore.InitializeAsync(fixture.DatabasePath);
        using (var connection = store.CreateConnection())
        using (var transaction = connection.BeginTransaction())
        {
            using (var taskCommand = connection.CreateCommand())
            {
                taskCommand.Transaction = transaction;
                taskCommand.CommandText = """
                    INSERT INTO scan_tasks(id, started_at, status, scope_json)
                    VALUES ('task-zero', '2026-11-26T00:00:00Z', 'completed', '[]');
                    """;
                await taskCommand.ExecuteNonQueryAsync();
            }

            await LargeItemStore.AppendAsync(
                connection,
                transaction,
                "task-zero",
                new[] { new LargeItem("x", "file", 10, null, null, null, 1, 0, "{}") });
            transaction.Commit();
        }

        var rows = await new LargeItemStore(store).QueryAsync("task-zero", "file");

        var row = Assert.Single(rows);
        Assert.Equal("—", row.RatioText("disk_used"));
        Assert.Equal("—", row.RatioText("scope"));
        Assert.Equal("—", row.RatioText("parent"));
    }
}
