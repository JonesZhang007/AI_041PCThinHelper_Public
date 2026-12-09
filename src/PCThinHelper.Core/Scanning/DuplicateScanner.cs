using System.Diagnostics;
using PCThinHelper.Core.Cleanup;

namespace PCThinHelper.Core.Scanning;

/// <summary>
/// 重复文件扫描：先按长度分桶，再用头尾采样做快速预筛，最后只对高度可疑的候选做全量 SHA-256。
/// 默认保留创建时间最早者，时间相同取路径字符串最短者；组内全部路径保留可见。
/// </summary>
public sealed class DuplicateScanner
{
    private readonly PathSafetyService _safety;
    private readonly HashCache _cache;

    public DuplicateScanner(PathSafetyService safety, HashCache? cache = null)
    {
        _safety = safety;
        _cache = cache ?? new HashCache();
    }

    public async Task<IReadOnlyList<DuplicateGroup>> FindAsync(
        IEnumerable<FileEntry> files,
        long minBytes,
        IProgress<ScanProgress>? progress,
        CancellationToken cancellationToken,
        ICollection<string>? skipped = null)
    {
        // 同长度不足两个的文件永远不可能重复，连读盘都不需要。
        var lengthBuckets = files
            .Where(f => f.Bytes >= minBytes)
            .GroupBy(f => f.Bytes)
            .Where(g => g.Count() >= 2)
            .ToArray();
        var candidates = lengthBuckets.Sum(g => g.Count());
        if (candidates == 0)
        {
            return Array.Empty<DuplicateGroup>();
        }

        var totalWork = Math.Max(1, candidates * 2);
        var processed = 0;
        var progressClock = Stopwatch.StartNew();

        // 阶段 1：头尾各 256 KiB 的快速指纹。10 GB 候选的读取量降到几十 MB，
        // 这是扫描不再拖垮整台电脑的关键；指纹相同不代表重复，只代表值得全量确认。
        var quickBuckets = new Dictionary<string, List<FileEntry>>(StringComparer.Ordinal);
        foreach (var bucket in lengthBuckets)
        {
            foreach (var entry in bucket)
            {
                cancellationToken.ThrowIfCancellationRequested();
                processed++;

                if (_safety.IsSystemProtected(entry.FullPath) || _safety.IsReparsePoint(entry.FullPath))
                {
                    skipped?.Add($"{entry.FullPath} (E-SCAN-PROTECTED)");
                    ReportThrottled(processed, totalWork, entry.FullPath, progressClock, progress);
                    continue;
                }

                try
                {
                    var quick = await _cache.ComputeQuickAsync(
                            entry.FullPath, entry.Bytes, entry.ModifiedUtc, cancellationToken)
                        .ConfigureAwait(false);
                    var key = $"{entry.Bytes}:{quick}";
                    if (!quickBuckets.TryGetValue(key, out var list))
                    {
                        list = new List<FileEntry>();
                        quickBuckets[key] = list;
                    }

                    list.Add(entry);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    skipped?.Add($"{entry.FullPath} (E-SCAN-QUICK: {ex.GetType().Name})");
                }

                ReportThrottled(processed, totalWork, entry.FullPath, progressClock, progress);
                if (processed % 32 == 0)
                {
                    await Task.Yield();
                }
            }
        }

        // 阶段 2：只有「同长度 + 同快速指纹」的候选才做全量哈希，结果仍然是精确 SHA-256。
        var confirm = quickBuckets.Values
            .Where(g => g.Count >= 2)
            .SelectMany(g => g)
            .ToArray();
        var byHash = new Dictionary<string, List<FileEntry>>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in confirm)
        {
            cancellationToken.ThrowIfCancellationRequested();
            processed++;

            try
            {
                var hash = await _cache.ComputeAsync(
                        entry.FullPath, entry.Bytes, entry.ModifiedUtc, cancellationToken)
                    .ConfigureAwait(false);
                if (!byHash.TryGetValue(hash, out var group))
                {
                    group = new List<FileEntry>();
                    byHash[hash] = group;
                }

                group.Add(entry with { Sha256 = hash });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                skipped?.Add($"{entry.FullPath} (E-SCAN-HASH: {ex.GetType().Name})");
            }

            ReportThrottled(processed, totalWork, entry.FullPath, progressClock, progress);
        }

        return byHash
            .Where(pair => pair.Value.Count >= 2)
            .Select(pair => new DuplicateGroup(
                pair.Key,
                pair.Value
                    .OrderBy(f => f.FullPath, StringComparer.OrdinalIgnoreCase)
                    .ToArray(),
                PickKeepPath(pair.Value)))
            .OrderByDescending(g => g.Files[0].Bytes)
            .ToArray();
    }

    /// <summary>
    /// 统一 200ms 节流。旧代码在正常分支每个候选文件都 Report，UI 消息泵被上万次回调淹没。
    /// </summary>
    private static void ReportThrottled(
        int processed,
        int total,
        string path,
        Stopwatch clock,
        IProgress<ScanProgress>? progress)
    {
        if (progress is null || total <= 0 || (clock.ElapsedMilliseconds < 200 && processed != total))
        {
            return;
        }

        progress.Report(new ScanProgress(
            "hash",
            60 + (int)(30L * processed / total),
            path));
        clock.Restart();
    }

    private static string PickKeepPath(IEnumerable<FileEntry> files)
    {
        return files
            .Select(f => new
            {
                f.FullPath,
                CreatedUtc = GetCreationUtc(f.FullPath)
            })
            .OrderBy(x => x.CreatedUtc)
            .ThenBy(x => x.FullPath.Length)
            .ThenBy(x => x.FullPath, StringComparer.OrdinalIgnoreCase)
            .First()
            .FullPath;
    }

    private static DateTimeOffset GetCreationUtc(string path)
    {
        try
        {
            return new DateTimeOffset(File.GetCreationTimeUtc(path).ToUniversalTime());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return DateTimeOffset.MaxValue;
        }
    }
}
