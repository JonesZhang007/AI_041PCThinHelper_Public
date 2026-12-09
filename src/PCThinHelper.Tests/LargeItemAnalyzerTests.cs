using PCThinHelper.Core.Cleanup;
using PCThinHelper.Core.Scanning;
using Xunit;

namespace PCThinHelper.Tests;

public sealed class LargeItemAnalyzerTests
{
    private static ScanOptions Options(long fileBytes, long folderBytes, double folderPercent) => new(
        new[] { Path.GetTempPath() },
        Array.Empty<string>(),
        1,
        fileBytes,
        folderBytes,
        folderPercent);

    private static FileEntry Entry(string path, long bytes, string flags = "{}") =>
        new(path, bytes, "file", "low", null, DateTimeOffset.UtcNow, flags);

    [Fact]
    public void Percent_ZeroDenominator_ReturnsNull()
    {
        Assert.Null(LargeItemAnalyzer.Percent(100, 0));
        Assert.Null(LargeItemAnalyzer.Percent(100, -1));
    }

    [Fact]
    public void Percent_RoundsToOneDecimal()
    {
        Assert.Equal(33.3, LargeItemAnalyzer.Percent(1, 3));
        Assert.Equal(90.0, LargeItemAnalyzer.Percent(9, 10));
    }

    [Fact]
    public void RatioText_ZeroDenominator_ShowsDash()
    {
        var item = new LargeItem("x", "file", 100, null, null, null, 1, 0, "{}");

        Assert.Equal("—", item.RatioText("disk_used"));
        Assert.Equal("—", item.RatioText("scope"));
        Assert.Equal("—", item.RatioText("parent"));
    }

    [Fact]
    public async Task AnalyzeAsync_HitsFileAndFolderByConfiguredThresholds()
    {
        using var fixture = new TempDirFixture();
        var root = Path.Combine(fixture.Root, "large");
        var sub = Path.Combine(root, "sub");
        Directory.CreateDirectory(sub);
        var big = Path.Combine(sub, "big.dat");
        await File.WriteAllTextAsync(big, new string('Z', 200));
        var small = Path.Combine(root, "small.txt");
        await File.WriteAllTextAsync(small, "x");

        var files = new[] { Entry(big, 200), Entry(small, 1) };
        var tree = DirectoryTree.Build(files, topN: 20);
        var analyzer = new LargeItemAnalyzer(new PathSafetyService());

        var (largeFiles, largeFolders) = await analyzer.AnalyzeAsync(
            files, Options(150, 180, 1000), diskUsedBytes: 1000, scopeBytes: 201,
            CancellationToken.None, tree);

        var hitFile = Assert.Single(largeFiles);
        Assert.Equal(big, hitFile.FullPath);
        Assert.Equal(20.0, hitFile.RatioDisk);
        Assert.Equal(99.5, hitFile.RatioScope);
        Assert.Contains(largeFolders, f => f.FullPath == sub && f.Bytes == 200 && f.FileCount == 1);
    }

    [Fact]
    public async Task AnalyzeAsync_FolderCanHitByDiskRatio()
    {
        using var fixture = new TempDirFixture();
        var root = Path.Combine(fixture.Root, "ratio");
        Directory.CreateDirectory(root);
        var file = Path.Combine(root, "data.bin");
        await File.WriteAllTextAsync(file, new string('A', 200));
        var files = new[] { Entry(file, 200) };
        var tree = DirectoryTree.Build(files);
        var analyzer = new LargeItemAnalyzer(new PathSafetyService());

        var (_, largeFolders) = await analyzer.AnalyzeAsync(
            files, Options(999999, 999999, 10), diskUsedBytes: 1000, scopeBytes: 200,
            CancellationToken.None, tree);

        Assert.Contains(largeFolders, f => f.FullPath == root && f.RatioDisk == 20.0);
    }

    [Fact]
    public void DirectoryTree_AggregatesBottomUpAndKeepsTopN()
    {
        using var fixture = new TempDirFixture();
        var root = Path.Combine(fixture.Root, "tree");
        var sub1 = Path.Combine(root, "sub1");
        var sub2 = Path.Combine(root, "sub2");
        var files = new[]
        {
            Entry(Path.Combine(sub1, "a.bin"), 100),
            Entry(Path.Combine(sub1, "b.bin"), 50),
            Entry(Path.Combine(sub2, "c.bin"), 10)
        };

        var tree = DirectoryTree.Build(files, topN: 1);

        Assert.Equal(150, tree.Find(sub1)!.Bytes);
        Assert.Equal(2, tree.Find(sub1)!.FileCount);
        Assert.Equal(160, tree.Find(root)!.Bytes);
        Assert.Equal(2, tree.Find(root)!.DirCount);
        var top = Assert.Single(tree.TopChildren(root));
        Assert.Equal(sub1, top.FullPath);
    }

    [Fact]
    public void LargeItem_GetRatio_SelectsDenominatorWithoutRescan()
    {
        var item = new LargeItem("x", "folder", 100, 10.0, 20.0, 30.0, 1, 0, "{}");

        Assert.Equal(10.0, item.GetRatio("disk_used"));
        Assert.Equal(20.0, item.GetRatio("scope"));
        Assert.Equal(30.0, item.GetRatio("parent"));
        Assert.Equal("20.0%", item.RatioText("scope"));
    }
}
