using System.Globalization;
using System.Text.Json;
using PCThinHelper.Core.Cleanup;

namespace PCThinHelper.Core.Scanning;

/// <summary>
/// 大文件 / 超大文件夹分析：基于同一次扫描的 FileEntry 与目录聚合树，
/// 同时算好三种占比（disk_used / scope / parent），分母为 0 返回 null 显示「—」。
/// </summary>
public sealed class LargeItemAnalyzer
{
    private readonly PathSafetyService _safety;

    public LargeItemAnalyzer(PathSafetyService safety) => _safety = safety;

    public static double? Percent(long bytes, long denominator)
    {
        if (denominator <= 0)
        {
            return null;
        }

        return Math.Round(bytes * 100.0 / denominator, 1, MidpointRounding.AwayFromZero);
    }

    public Task<(IReadOnlyList<LargeItem> Files, IReadOnlyList<LargeItem> Folders)> AnalyzeAsync(
        IEnumerable<FileEntry> files,
        ScanOptions options,
        long diskUsedBytes,
        long scopeBytes,
        CancellationToken cancellationToken,
        DirectoryTree? tree = null,
        int topN = 20)
    {
        var entries = files as IReadOnlyList<FileEntry> ?? files.ToArray();
        tree ??= DirectoryTree.Build(entries, topN);

        var largeFiles = new List<LargeItem>();
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.Bytes < options.LargeFileBytes)
            {
                continue;
            }

            var parent = tree.Find(Path.GetDirectoryName(entry.FullPath) ?? string.Empty);
            var flags = EntryFlags.Parse(entry.FlagsJson);
            largeFiles.Add(new LargeItem(
                entry.FullPath,
                "file",
                entry.Bytes,
                Percent(entry.Bytes, diskUsedBytes),
                Percent(entry.Bytes, scopeBytes),
                Percent(entry.Bytes, parent?.Bytes ?? 0),
                1,
                0,
                BuildOverlap(
                    flags.Junk is null ? Array.Empty<string>() : new[] { flags.Junk },
                    flags.Duplicate,
                    flags.Protected || _safety.IsSystemProtected(entry.FullPath))));
        }

        var largeFolders = new List<LargeItem>();
        foreach (var node in tree.AllNodes)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // 盘符根不等于「某一个文件夹」，不纳入命中结果。
            if (string.Equals(Path.GetPathRoot(node.FullPath), node.FullPath, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var diskPercent = Percent(node.Bytes, diskUsedBytes);
            var hitBySize = node.Bytes >= options.LargeFolderBytes;
            var hitByRatio = diskPercent is not null && diskPercent.Value >= options.LargeFolderDiskPercent;
            if (!hitBySize && !hitByRatio)
            {
                continue;
            }

            largeFolders.Add(new LargeItem(
                node.FullPath,
                "folder",
                node.Bytes,
                diskPercent,
                Percent(node.Bytes, scopeBytes),
                Percent(node.Bytes, node.Parent?.Bytes ?? 0),
                node.FileCount,
                node.DirCount,
                BuildOverlap(node.JunkCategories, node.HasDuplicate, node.HasProtected)));
        }

        return Task.FromResult<(
            IReadOnlyList<LargeItem> Files,
            IReadOnlyList<LargeItem> Folders)>((
                largeFiles.OrderByDescending(f => f.Bytes).ToArray(),
                largeFolders.OrderByDescending(f => f.Bytes).ToArray()));
    }

    private static string BuildOverlap(IEnumerable<string> junkCategories, bool duplicate, bool isProtected)
    {
        var result = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        var junk = junkCategories.Where(c => !string.IsNullOrWhiteSpace(c)).Distinct().ToArray();
        if (junk.Length > 0)
        {
            result["junk"] = string.Join(",", junk);
        }

        if (duplicate)
        {
            result["duplicate"] = true;
        }

        if (isProtected)
        {
            result["protected"] = true;
        }

        return JsonSerializer.Serialize(result);
    }
}
