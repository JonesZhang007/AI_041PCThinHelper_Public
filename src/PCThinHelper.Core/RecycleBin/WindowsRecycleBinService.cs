using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Threading;

namespace PCThinHelper.Core.RecycleBin;

/// <summary>
/// Windows 回收站操作：直接读写当前用户 SID 的 $Recycle.Bin 目录。
///
/// 2026-12-08：本机实测 SHQueryRecycleBinW 在回收站约 14.8 GB / 8700 项时
/// 会无限挂起（MTA/STA 均复现），导致点「清空回收站」后确认层永远不出现。
/// 因此统计与清空都改为目录级操作，不再调用这两个会挂起的 Shell API。
/// 删除仍然只在用户完成两段确认后发生，且只处理当前用户 SID。
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsRecycleBinService : IRecycleBinService
{
    private const int ShcneAssocChanged = 0x08000000;
    private const uint ShcnfIdlist = 0x0000;

    // 本机 D 盘回收站有 16 万个 $I 文件，逐个读取要 6 分钟以上。
    // 打开确认框只做限额抽样，Items 仍然准确，Bytes 明确标为部分统计。
    private const int MaxMetadataReads = 3000;

    // 大回收站一次性删 16 万项会让 Explorer 疯狂刷新、搜索索引反复重建，
    // 整台机器会失去响应。每 25 项让出 20ms，保证系统始终有余量响应输入。
    private const int DeletesPerPause = 25;
    private const int PauseMilliseconds = 20;

    public RecycleBinStats Query()
    {
        var roots = GetCurrentUserBinRoots();
        var items = 0L;
        var bytes = 0L;
        var estimated = false;
        var remainingReads = MaxMetadataReads;

        foreach (var root in roots)
        {
            try
            {
                var stats = QueryUserBin(root, ref remainingReads);
                items += stats.ItemCount;
                bytes += stats.Bytes;
                estimated |= stats.SizeEstimated;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 单个盘符读不到不应让整个统计失败；其余盘符继续。
                _ = ex;
            }
        }

        return new RecycleBinStats(bytes, items, estimated);
    }

    public void Empty()
    {
        var result = EmptyBatch(int.MaxValue, null, CancellationToken.None);
        if (result.FailureCount > 0)
        {
            throw new IOException(
                $"已永久删除 {result.DeletedItems} 项，另有 {result.FailureCount} 项因占用或权限不足未删除。");
        }
    }

    /// <summary>
    /// 低冲击清空：按 $R/$I 配对逐项删除，每 25 项暂停一次并回报进度；
    /// 取消令牌在每项之间检查。释放空间直接取 $I 里的原始大小，不再做第二次全量统计。
    /// </summary>
    public RecycleBinEmptyResult EmptyBatch(
        int maxItems,
        IProgress<RecycleBinEmptyProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxItems);

        var roots = GetCurrentUserBinRoots();
        var deleted = 0;
        long freed = 0;
        var failures = 0;

        try
        {
            foreach (var root in roots)
            {
                List<BinPair> pairs;
                try
                {
                    pairs = BuildPairs(root);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _ = ex;
                    failures++;
                    continue;
                }

                for (var i = 0; i < pairs.Count && deleted < maxItems; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    if (DeletePair(pairs[i], out var pairFreed, out var failed))
                    {
                        deleted++;
                        freed += pairFreed;
                    }
                    else
                    {
                        failures++;
                    }

                    if (deleted % DeletesPerPause == 0 || i == pairs.Count - 1)
                    {
                        progress?.Report(new RecycleBinEmptyProgress(deleted, Math.Min(maxItems, pairs.Count)));
                        if (deleted < maxItems)
                        {
                            Thread.Sleep(PauseMilliseconds);
                        }
                    }
                }

                if (deleted >= maxItems)
                {
                    break;
                }
            }
        }
        finally
        {
            // 让资源管理器刷新回收站视图；不涉及删除，不会挂起。
            NativeMethods.SHChangeNotify(ShcneAssocChanged, ShcnfIdlist, IntPtr.Zero, IntPtr.Zero);
        }

        progress?.Report(new RecycleBinEmptyProgress(deleted, Math.Min(maxItems, deleted)));
        return new RecycleBinEmptyResult(deleted, freed, failures);
    }

    private sealed record BinPair(string Token, string? RecycledPath, string? MetadataPath);

    private static List<BinPair> BuildPairs(string root)
    {
        var byToken = new Dictionary<string, BinPair>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in Directory.EnumerateFileSystemEntries(root, "*", TopLevel))
        {
            var name = Path.GetFileName(entry);
            var isR = name.StartsWith("$R", StringComparison.OrdinalIgnoreCase);
            var isI = name.StartsWith("$I", StringComparison.OrdinalIgnoreCase);
            if (!isR && !isI)
            {
                continue;
            }

            var token = name[2..];
            byToken.TryGetValue(token, out var pair);
            pair ??= new BinPair(token, null, null);
            pair = isR ? pair with { RecycledPath = entry } : pair with { MetadataPath = entry };
            byToken[token] = pair;
        }

        return byToken.Values.ToList();
    }

    private static bool DeletePair(BinPair pair, out long freed, out bool failed)
    {
        freed = 0;
        failed = false;

        if (pair.RecycledPath is not null)
        {
            try
            {
                DeleteEntrySafely(pair.RecycledPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _ = ex;
                // $R 没删掉就保留 $I，资源管理器仍能看到这一项，不留孤儿数据。
                failed = true;
                return false;
            }
        }

        if (pair.MetadataPath is not null)
        {
            freed = ReadLogicalSize(pair.MetadataPath);
            try
            {
                DeleteEntrySafely(pair.MetadataPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _ = ex;
                failed = true;
                return false;
            }
        }

        return true;
    }

    internal static RecycleBinStats QueryUserBin(string userBinRoot)
    {
        var budget = int.MaxValue;
        return QueryUserBin(userBinRoot, ref budget);
    }

    private static RecycleBinStats QueryUserBin(string userBinRoot, ref int remainingReads)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userBinRoot);

        // $I 元数据里已记录原始逻辑大小；只读这几百字节，
        // 不去递归枚举 $R 目录，也不把 16 万个 $I 全部读完。
        long items = 0;
        long bytes = 0;
        foreach (var metadata in Directory.EnumerateFiles(userBinRoot, "$I*", TopLevel))
        {
            items++;
            if (remainingReads > 0)
            {
                bytes += ReadLogicalSize(metadata);
                remainingReads--;
            }
        }

        // 极少数环境没有 $I 元数据，退化为按 $R 顶层项计数（大小未知）。
        if (items == 0)
        {
            items = Directory.EnumerateFileSystemEntries(userBinRoot, "$R*", TopLevel).LongCount();
        }

        return new RecycleBinStats(bytes, items, items > 0 && remainingReads <= 0);
    }

    private static long ReadLogicalSize(string metadataPath)
    {
        try
        {
            using var stream = new FileStream(
                metadataPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                bufferSize: 16,
                FileOptions.SequentialScan);

            Span<byte> header = stackalloc byte[16];
            if (stream.ReadAtLeast(header, 16, throwOnEndOfStream: false) < 16)
            {
                return 0;
            }

            var version = BinaryPrimitives.ReadInt64LittleEndian(header[..8]);
            if (version is not (1 or 2))
            {
                return 0;
            }

            var size = BinaryPrimitives.ReadInt64LittleEndian(header[8..16]);
            return size > 0 ? size : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    internal static void EmptyUserBin(string userBinRoot)
    {
        var result = EmptyUserBinBatch(userBinRoot, int.MaxValue, null, CancellationToken.None);
        if (result.FailureCount > 0)
        {
            throw new IOException($"清空回收站失败 {result.FailureCount} 项。");
        }
    }

    internal static RecycleBinEmptyResult EmptyUserBinBatch(
        string userBinRoot,
        int maxItems,
        IProgress<RecycleBinEmptyProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userBinRoot);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxItems);

        var pairs = BuildPairs(userBinRoot);
        var deleted = 0;
        long freed = 0;
        var failures = 0;

        foreach (var pair in pairs)
        {
            if (deleted >= maxItems)
            {
                break;
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (DeletePair(pair, out var pairFreed, out var failed))
            {
                deleted++;
                freed += pairFreed;
            }
            else
            {
                failures++;
            }

            if (deleted % DeletesPerPause == 0)
            {
                progress?.Report(new RecycleBinEmptyProgress(deleted, Math.Min(maxItems, pairs.Count)));
            }
        }

        progress?.Report(new RecycleBinEmptyProgress(deleted, Math.Min(maxItems, deleted)));
        return new RecycleBinEmptyResult(deleted, freed, failures);
    }

    private static EnumerationOptions TopLevel { get; } = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = false,
        AttributesToSkip = 0,
    };

    private static IReadOnlyList<string> GetCurrentUserBinRoots()
    {
        var sid = WindowsIdentity.GetCurrent().User?.Value
            ?? throw new IOException("无法确定当前用户 SID，已取消清空回收站。");

        var roots = new List<string>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            if (!drive.IsReady)
            {
                continue;
            }

            try
            {
                var root = Path.Combine(drive.RootDirectory.FullName, "$Recycle.Bin", sid);
                if (Directory.Exists(root))
                {
                    roots.Add(root);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                _ = ex;
            }
        }

        return roots;
    }

    /// <summary>
    /// 先删 $R 内容、再删配对的 $I 元数据。$R 失败时保留 $I，
    /// 这样资源管理器仍能看到该项，不会留下无法恢复的孤儿数据。
    /// </summary>
    private static void DeleteBinEntries(
        IEnumerable<string> entries,
        List<string> failures,
        ref int deleted)
    {
        var failedTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in entries)
        {
            var name = Path.GetFileName(entry);
            if (!name.StartsWith("$R", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            try
            {
                DeleteEntrySafely(entry);
                deleted++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failures.Add($"{entry}：{ex.Message}");
                failedTokens.Add(name[2..]);
            }
        }

        foreach (var entry in entries)
        {
            var name = Path.GetFileName(entry);
            if (!name.StartsWith("$I", StringComparison.OrdinalIgnoreCase)
                || failedTokens.Contains(name[2..]))
            {
                continue;
            }

            try
            {
                DeleteEntrySafely(entry);
                deleted++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failures.Add($"{entry}：{ex.Message}");
            }
        }
    }

    private static void DeleteEntrySafely(string path)
    {
        var attrs = File.GetAttributes(path);
        var isDirectory = (attrs & FileAttributes.Directory) != 0;
        var isLink = (attrs & FileAttributes.ReparsePoint) != 0;

        if (!isDirectory || isLink)
        {
            // 目录链接用 Directory.Delete(false) 只删链接本身，不跟随到目标。
            if (isDirectory)
            {
                Directory.Delete(path, recursive: false);
            }
            else
            {
                File.Delete(path);
            }

            return;
        }

        foreach (var child in Directory.EnumerateFileSystemEntries(path, "*", TopLevel).ToList())
        {
            DeleteEntrySafely(child);
        }

        Directory.Delete(path, recursive: false);
    }

    private static class NativeMethods
    {
        [DllImport("shell32.dll", ExactSpelling = true)]
        internal static extern void SHChangeNotify(
            int wEventId,
            uint uFlags,
            IntPtr dwItem1,
            IntPtr dwItem2);
    }
}
