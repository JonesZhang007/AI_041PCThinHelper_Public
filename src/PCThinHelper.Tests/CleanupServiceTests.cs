using Microsoft.Data.Sqlite;
using PCThinHelper.Core.Cleanup;
using PCThinHelper.Core.Data;
using PCThinHelper.Core.Scanning;
using Xunit;

namespace PCThinHelper.Tests;

public sealed class CleanupServiceTests
{
    private static FileEntry Entry(string path, long bytes, string category = "file", string flags = "{}") =>
        new(path, bytes, category, "low", null, DateTimeOffset.UtcNow, flags);

    private static async Task<CleanupService> CreateServiceAsync(TempDirFixture fixture) =>
        new(
            await SqliteStore.InitializeAsync(fixture.DatabasePath),
            new PathSafetyService());

    [Theory]
    [InlineData("删除", CleanupDestination.RecycleBin, true)]
    [InlineData("  删除  ", CleanupDestination.RecycleBin, true)]
    [InlineData("永久删除", CleanupDestination.RecycleBin, false)]
    [InlineData("", CleanupDestination.RecycleBin, false)]
    [InlineData("永久删除", CleanupDestination.Permanent, true)]
    [InlineData("删除", CleanupDestination.Permanent, false)]
    [InlineData(null, CleanupDestination.Permanent, false)]
    public void ValidateTypedText_RequiresExactMatch(
        string? text,
        CleanupDestination destination,
        bool expected) =>
        Assert.Equal(expected, CleanupService.ValidateTypedText(text, destination));

    [Fact]
    public async Task ExecuteWithoutConfirmation_ThrowsAndFilesRemain()
    {
        using var fixture = new TempDirFixture();
        var file = Path.Combine(fixture.Root, "keep.txt");
        await File.WriteAllTextAsync(file, "safe");
        var service = await CreateServiceAsync(fixture);
        var manifest = service.BuildManifest(new[] { Entry(file, 4) }, CleanupDestination.RecycleBin);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ExecuteAsync(manifest.Id, null, CancellationToken.None));

        Assert.Equal(CleanupStage.Review, service.GetStage(manifest.Id));
        Assert.True(File.Exists(file));
    }

    [Fact]
    public async Task Confirm1RequiresCheckbox_CancelLeavesFilesUntouched()
    {
        using var fixture = new TempDirFixture();
        var file = Path.Combine(fixture.Root, "cancel.txt");
        await File.WriteAllTextAsync(file, "safe");
        var service = await CreateServiceAsync(fixture);
        var manifest = service.BuildManifest(new[] { Entry(file, 6) }, CleanupDestination.RecycleBin);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.Confirm1Async(manifest.Id, pathsReviewed: false, CancellationToken.None));
        Assert.Equal(CleanupStage.Review, service.GetStage(manifest.Id));

        await service.Confirm1Async(manifest.Id, pathsReviewed: true, CancellationToken.None);
        Assert.Equal(CleanupStage.Confirm1, service.GetStage(manifest.Id));
        service.Cancel(manifest.Id);
        Assert.Equal(CleanupStage.Cancelled, service.GetStage(manifest.Id));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ExecuteAsync(manifest.Id, null, CancellationToken.None));
        Assert.True(File.Exists(file));
    }

    [Fact]
    public async Task RecycleBinFlow_TwoIndependentConfirmationsRequired()
    {
        using var fixture = new TempDirFixture();
        var file = Path.Combine(fixture.Root, "recycle.txt");
        await File.WriteAllTextAsync(file, "safe");
        var service = await CreateServiceAsync(fixture);
        var manifest = service.BuildManifest(new[] { Entry(file, 6) }, CleanupDestination.RecycleBin);

        await service.Confirm1Async(manifest.Id, true, CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.Confirm2Async(manifest.Id, "", CancellationToken.None));
        Assert.Equal(CleanupStage.Confirm1, service.GetStage(manifest.Id));

        await service.Confirm2Async(manifest.Id, "  删除  ", CancellationToken.None);
        Assert.Equal(CleanupStage.Confirm2, service.GetStage(manifest.Id));

        var result = await service.ExecuteAsync(manifest.Id, null, CancellationToken.None);
        Assert.Equal(CleanupStage.Completed, service.GetStage(manifest.Id));
        Assert.Equal(1, result.Skipped);
        Assert.True(File.Exists(file)); // P4 默认 Noop 执行器：只走状态机，不删除
    }

    [Fact]
    public async Task PermanentFlow_RejectsShortTextAndMissingWarning()
    {
        using var fixture = new TempDirFixture();
        var file = Path.Combine(fixture.Root, "permanent.txt");
        await File.WriteAllTextAsync(file, "safe");
        var service = await CreateServiceAsync(fixture);
        var manifest = service.BuildManifest(new[] { Entry(file, 6) }, CleanupDestination.Permanent);
        await service.Confirm1Async(manifest.Id, true, CancellationToken.None);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.Confirm2Async(manifest.Id, "删除", CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.Confirm2Async(manifest.Id, "永久删除", CancellationToken.None, permanentWarning: false));
        Assert.Equal(CleanupStage.Confirm1, service.GetStage(manifest.Id));

        await service.Confirm2Async(manifest.Id, "永久删除", CancellationToken.None, permanentWarning: true);
        Assert.Equal(CleanupStage.Confirm2, service.GetStage(manifest.Id));
    }

    [Fact]
    public async Task ProtectedPathAndJunkOutsideWhitelist_AreRejected()
    {
        using var fixture = new TempDirFixture();
        var service = await CreateServiceAsync(fixture);
        var windows = Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows";
        var systemFile = Path.Combine(windows, "System32", "drivers", "etc", "hosts");
        var fakeJunk = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "not-a-real-cache", "x.tmp");

        var manifest = service.BuildManifest(
            new[]
            {
                Entry(systemFile, 100),
                Entry(fakeJunk, 50, "browser_cache", "{\"Junk\":\"browser_cache\"}")
            },
            CleanupDestination.RecycleBin);

        Assert.Empty(manifest.DeleteItems);
        Assert.Equal(2, manifest.RejectedPaths.Count);
        Assert.Contains(systemFile, manifest.RejectedPaths);
        Assert.Contains(fakeJunk, manifest.RejectedPaths);
    }

    [Fact]
    public async Task DuplicateGroup_KeepsReferenceRowAndFullPaths()
    {
        using var fixture = new TempDirFixture();
        var keepPath = Path.Combine(fixture.Root, "original.txt");
        var dropPath = Path.Combine(fixture.Root, "copy.txt");
        await File.WriteAllTextAsync(keepPath, "same");
        await File.WriteAllTextAsync(dropPath, "same");
        var service = await CreateServiceAsync(fixture);
        var group = new DuplicateGroup(
            "hash1",
            new[] { Entry(keepPath, 4), Entry(dropPath, 4) },
            keepPath);
        var selected = new[] { Entry(dropPath, 4, flags: "{\"Duplicate\":true,\"DuplicateKey\":\"hash1\"}") };

        var manifest = service.BuildManifest(selected, CleanupDestination.RecycleBin, new[] { group });

        Assert.Equal(1, manifest.DeleteCount);
        Assert.Equal(4, manifest.EstimatedBytes);
        Assert.Equal(dropPath, Assert.Single(manifest.DeleteItems).FullPath);
        Assert.Equal(keepPath, Assert.Single(manifest.KeepItems).FullPath);
        Assert.Equal(new[] { dropPath }, manifest.TopPaths(5));
    }

    [Fact]
    public async Task Confirmations_ArePersistedInSnapshot()
    {
        using var fixture = new TempDirFixture();
        var file = Path.Combine(fixture.Root, "snapshot.txt");
        await File.WriteAllTextAsync(file, "safe");
        var store = await SqliteStore.InitializeAsync(fixture.DatabasePath);
        var service = new CleanupService(store, new PathSafetyService());
        var manifest = service.BuildManifest(new[] { Entry(file, 6) }, CleanupDestination.Permanent);
        await service.Confirm1Async(manifest.Id, true, CancellationToken.None);
        await service.Confirm2Async(manifest.Id, "永久删除", CancellationToken.None, permanentWarning: true);

        using var connection = store.CreateConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT status, confirm1_count, confirm2_count, typed_check_ok, permanent_warning
            FROM cleanup_tasks WHERE id = $id;
            """;
        command.Parameters.AddWithValue("$id", manifest.Id);
        using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal("confirm2", reader.GetString(0));
        Assert.Equal(1, reader.GetInt32(1));
        Assert.Equal(1, reader.GetInt32(2));
        Assert.Equal(1, reader.GetInt32(3));
        Assert.Equal(1, reader.GetInt32(4));

        using var itemCommand = connection.CreateCommand();
        itemCommand.CommandText = "SELECT source_path FROM cleanup_items WHERE task_id = $id;";
        itemCommand.Parameters.AddWithValue("$id", manifest.Id);
        Assert.Equal(file, (await itemCommand.ExecuteScalarAsync())?.ToString());
    }

    [Fact]
    public async Task Restart_MarksUnfinishedTasksInterrupted()
    {
        using var fixture = new TempDirFixture();
        var store = await SqliteStore.InitializeAsync(fixture.DatabasePath);
        var service = new CleanupService(store, new PathSafetyService());
        var file = Path.Combine(fixture.Root, "restart.txt");
        await File.WriteAllTextAsync(file, "safe");
        service.BuildManifest(new[] { Entry(file, 8) }, CleanupDestination.RecycleBin);

        await service.MarkInterruptedOnStartupAsync();

        using var connection = store.CreateConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT status FROM cleanup_tasks;";
        Assert.Equal("interrupted", (await command.ExecuteScalarAsync())?.ToString());
        Assert.True(File.Exists(file));
    }
}
