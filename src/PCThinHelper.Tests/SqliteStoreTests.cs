using Microsoft.Data.Sqlite;
using PCThinHelper.Core.Data;
using PCThinHelper.Core.Scanning;
using Xunit;

namespace PCThinHelper.Tests;

public sealed class SqliteStoreTests
{
    [Fact]
    public async Task InitializeAsync_CreatesDatabaseAndSchema()
    {
        using var fixture = new TempDirFixture();

        var store = await SqliteStore.InitializeAsync(fixture.DatabasePath);

        Assert.True(File.Exists(fixture.DatabasePath));
        Assert.Equal("3", await store.GetSchemaVersionAsync());
    }

    [Fact]
    public async Task InitializeAsync_IsIdempotent()
    {
        using var fixture = new TempDirFixture();

        await SqliteStore.InitializeAsync(fixture.DatabasePath);
        var store = await SqliteStore.InitializeAsync(fixture.DatabasePath);

        using var connection = store.CreateConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table';";
        var count = Convert.ToInt32(await command.ExecuteScalarAsync());

        // meta + 8 张业务表 = 9 张（sqlite_sequence 只在 AUTOINCREMENT 表出现后创建，这里可能多 1~2 张）。
        Assert.True(count >= 9, $"实际表数量：{count}");
        Assert.Equal("3", await store.GetSchemaVersionAsync());

        using var insert = connection.CreateCommand();
        insert.CommandText = "INSERT INTO settings(key, value, updated_at) VALUES ('probe','1','2026-11-26');";
        await insert.ExecuteNonQueryAsync();

        await SqliteStore.InitializeAsync(fixture.DatabasePath);
        using var check = connection.CreateCommand();
        check.CommandText = "SELECT value FROM settings WHERE key = 'probe';";
        Assert.Equal("1", (await check.ExecuteScalarAsync())?.ToString());
    }

    [Fact]
    public async Task HashCache_PersistsAcrossInstances()
    {
        using var fixture = new TempDirFixture();
        var store = await SqliteStore.InitializeAsync(fixture.DatabasePath);
        var file = Path.Combine(fixture.Root, "hash.txt");
        await File.WriteAllTextAsync(file, "same");
        var info = new FileInfo(file);
        var modified = new DateTimeOffset(info.LastWriteTimeUtc.ToUniversalTime());

        var firstCache = new HashCache();
        var first = firstCache.Compute(file, info.Length, modified, CancellationToken.None);
        Assert.Equal(1, await firstCache.FlushAsync(store));
        Assert.Equal(0, firstCache.PendingCount);

        var secondCache = new HashCache();
        await secondCache.LoadAsync(store);
        var second = secondCache.Compute(file, info.Length, modified, CancellationToken.None);
        Assert.Equal(first, second);
        Assert.Equal(0, secondCache.PendingCount);
    }

    [Fact]
    public async Task CreateConnection_EnablesForeignKeys()
    {
        using var fixture = new TempDirFixture();
        var store = await SqliteStore.InitializeAsync(fixture.DatabasePath);

        using var connection = store.CreateConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA foreign_keys;";
        var value = Convert.ToInt32(await command.ExecuteScalarAsync());

        Assert.Equal(1, value);
    }
}
