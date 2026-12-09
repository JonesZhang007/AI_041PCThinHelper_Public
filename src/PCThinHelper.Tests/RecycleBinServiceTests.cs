using PCThinHelper.Core.RecycleBin;
using System.Threading;
using Xunit;

namespace PCThinHelper.Tests;

public sealed class RecycleBinServiceTests
{
    [Fact]
    public void QueryAndEmpty_UseCurrentUserBinDirectory()
    {
        using var fixture = new TempDirFixture();
        var binRoot = Path.Combine(fixture.Root, "$Recycle.Bin", "S-1-5-21-test-1001");
        Directory.CreateDirectory(binRoot);

        // $I 元数据：偏移 0 为版本 2，偏移 8 为原始逻辑大小 300 字节。
        var metadata = new byte[24];
        BitConverter.GetBytes(2L).CopyTo(metadata, 0);
        BitConverter.GetBytes(300L).CopyTo(metadata, 8);
        File.WriteAllBytes(Path.Combine(binRoot, "$I0001.txt"), metadata);
        File.WriteAllBytes(Path.Combine(binRoot, "$R0001.txt"), new byte[100]);

        var folder = Path.Combine(binRoot, "$R0002");
        Directory.CreateDirectory(Path.Combine(folder, "nested"));
        File.WriteAllBytes(Path.Combine(folder, "nested", "payload.bin"), new byte[200]);
        File.WriteAllText(Path.Combine(binRoot, "unrelated.txt"), "keep");

        var stats = WindowsRecycleBinService.QueryUserBin(binRoot);

        Assert.Equal(1, stats.ItemCount);
        Assert.Equal(300, stats.Bytes);

        WindowsRecycleBinService.EmptyUserBin(binRoot);

        var remaining = Directory.GetFileSystemEntries(binRoot);
        Assert.Single(remaining);
        Assert.Equal("unrelated.txt", Path.GetFileName(remaining[0]));
    }

    [Fact]
    public void EmptyBatch_RespectsLimitAndReportsProgress()
    {
        using var fixture = new TempDirFixture();
        var binRoot = Path.Combine(fixture.Root, "$Recycle.Bin", "S-1-5-21-test-1001");
        Directory.CreateDirectory(binRoot);

        for (var i = 1; i <= 3; i++)
        {
            var metadata = new byte[16];
            BitConverter.GetBytes(2L).CopyTo(metadata, 0);
            BitConverter.GetBytes(50L).CopyTo(metadata, 8);
            File.WriteAllBytes(Path.Combine(binRoot, $"$I000{i}.txt"), metadata);
            File.WriteAllBytes(Path.Combine(binRoot, $"$R000{i}.txt"), new byte[10]);
        }

        var progress = new SyncProgress<RecycleBinEmptyProgress>();
        var result = WindowsRecycleBinService.EmptyUserBinBatch(
            binRoot, 2, progress, CancellationToken.None);

        Assert.Equal(2, result.DeletedItems);
        Assert.Equal(100, result.FreedBytes);
        Assert.NotEmpty(progress.Values);
        Assert.Single(Directory.GetFiles(binRoot, "$R*"));
        Assert.Single(Directory.GetFiles(binRoot, "$I*"));
    }

    [Fact]
    public void EmptyBatch_HonorsCancellationBeforeFirstDelete()
    {
        using var fixture = new TempDirFixture();
        var binRoot = Path.Combine(fixture.Root, "$Recycle.Bin", "S-1-5-21-test-1001");
        Directory.CreateDirectory(binRoot);
        File.WriteAllText(Path.Combine(binRoot, "$I0001.txt"), "meta");
        File.WriteAllText(Path.Combine(binRoot, "$R0001.txt"), "payload");

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() =>
            WindowsRecycleBinService.EmptyUserBinBatch(binRoot, 10, null, cts.Token));
        Assert.Single(Directory.GetFiles(binRoot, "$R*"));
    }

    private sealed class SyncProgress<T> : IProgress<T>
    {
        public List<T> Values { get; } = new();

        public void Report(T value) => Values.Add(value);
    }
}
