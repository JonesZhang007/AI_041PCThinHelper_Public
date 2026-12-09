using PCThinHelper.Core.Cleanup;
using PCThinHelper.Core.Scanning;
using Xunit;

namespace PCThinHelper.Tests;

public sealed class DuplicateScannerTests
{
    private static FileEntry ToEntry(string path)
    {
        var info = new FileInfo(path);
        return new FileEntry(
            info.FullName,
            info.Length,
            "file",
            "low",
            null,
            new DateTimeOffset(info.LastWriteTimeUtc.ToUniversalTime()),
            "{}");
    }

    [Fact]
    public async Task SameContentDifferentName_FormsGroup()
    {
        using var fixture = new TempDirFixture();
        var root = Path.Combine(fixture.Root, "dup");
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "duplicate-content");
        await File.WriteAllTextAsync(Path.Combine(root, "b.bin"), "duplicate-content");
        var files = Directory.GetFiles(root).Select(ToEntry).ToArray();
        var scanner = new DuplicateScanner(new PathSafetyService());

        var groups = await scanner.FindAsync(files, 4, null, CancellationToken.None);

        Assert.Single(groups);
        Assert.Equal(2, groups[0].Files.Count);
        Assert.All(groups[0].Files, f => Assert.NotNull(f.Sha256));
    }

    [Fact]
    public async Task SameNameDifferentContent_DoesNotFormGroup()
    {
        using var fixture = new TempDirFixture();
        var first = Path.Combine(fixture.Root, "one");
        var second = Path.Combine(fixture.Root, "two");
        Directory.CreateDirectory(first);
        Directory.CreateDirectory(second);
        await File.WriteAllTextAsync(Path.Combine(first, "a.txt"), "content-aaa");
        await File.WriteAllTextAsync(Path.Combine(second, "a.txt"), "content-bbb");
        var files = new[] { first, second }.SelectMany(Directory.GetFiles).Select(ToEntry).ToArray();
        var scanner = new DuplicateScanner(new PathSafetyService());

        var groups = await scanner.FindAsync(files, 4, null, CancellationToken.None);

        Assert.Empty(groups);
    }

    [Fact]
    public async Task KeepPolicy_PicksEarliestCreationThenShortestPath()
    {
        using var fixture = new TempDirFixture();
        var root = Path.Combine(fixture.Root, "keep");
        Directory.CreateDirectory(root);
        var early = Path.Combine(root, "early.txt");
        var lateLong = Path.Combine(root, "late-long-name.txt");
        var earlyShort = Path.Combine(root, "s.txt");
        foreach (var path in new[] { early, lateLong, earlyShort })
        {
            await File.WriteAllTextAsync(path, "same-content");
        }

        File.SetCreationTimeUtc(early, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        File.SetCreationTimeUtc(lateLong, new DateTime(2021, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        File.SetCreationTimeUtc(earlyShort, new DateTime(2021, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        var scanner = new DuplicateScanner(new PathSafetyService());
        var files = Directory.GetFiles(root).Select(ToEntry).ToArray();

        var groups = await scanner.FindAsync(files, 4, null, CancellationToken.None);

        Assert.Single(groups);
        Assert.Equal(early, groups[0].KeepPath);
        Assert.Equal(3, groups[0].Files.Count);
    }

    [Fact]
    public async Task FilesBelowMinimum_AreNotHashedOrGrouped()
    {
        using var fixture = new TempDirFixture();
        var root = Path.Combine(fixture.Root, "small");
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "x");
        await File.WriteAllTextAsync(Path.Combine(root, "b.txt"), "x");
        var files = Directory.GetFiles(root).Select(ToEntry).ToArray();
        var cache = new HashCache();
        var scanner = new DuplicateScanner(new PathSafetyService(), cache);

        var groups = await scanner.FindAsync(files, 2, null, CancellationToken.None);

        Assert.Empty(groups);
        Assert.Equal(0, cache.Count);
    }
}
