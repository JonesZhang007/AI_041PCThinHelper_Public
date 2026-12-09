using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using PCThinHelper.Core.Cleanup;
using PCThinHelper.Core.Data;
using PCThinHelper.Core.Logging;

namespace PCThinHelper.Core.Scanning;

/// <summary>
/// 单次遍历扫描内核：枚举目录生成 FileEntry，再原地叠加垃圾/重复/大文件三类分析，
/// 一次落库 scan_tasks / scan_items / large_items / app_logs。
/// </summary>
public sealed class ScanCoordinator
{
    private readonly SqliteStore _store;
    private readonly PathSafetyService _safety;
    private readonly JunkScanner _junkScanner;
    private readonly DuplicateScanner _duplicateScanner;
    private readonly LargeItemAnalyzer _largeAnalyzer;
    private readonly HashCache _hashCache;
    private bool _hashCacheLoaded;

    public ScanCoordinator(
        SqliteStore store,
        PathSafetyService safety,
        bool browserCacheEnabled = true,
        HashCache? cache = null)
    {
        _store = store;
        _safety = safety;
        _hashCache = cache ?? new HashCache();
        _junkScanner = new JunkScanner(safety, browserCacheEnabled);
        _duplicateScanner = new DuplicateScanner(safety, _hashCache);
        _largeAnalyzer = new LargeItemAnalyzer(safety);
    }

    public Task LoadHashCacheAsync() => _hashCache.LoadAsync(_store);

    public Task<int> FlushHashCacheAsync() => _hashCache.FlushAsync(_store);

    public async Task<ScanResult> ScanAsync(
        ScanOptions options,
        IProgress<ScanProgress>? progress,
        CancellationToken cancellationToken)
    {
        var taskId = Guid.NewGuid().ToString("N");
        var startedAt = DateTimeOffset.UtcNow;
        var files = new List<FileEntry>();
        var skipped = new List<string>();
        var uniquePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long uniqueBytes = 0;
        var junk = new List<FileEntry>();
        IReadOnlyList<DuplicateGroup> duplicates = Array.Empty<DuplicateGroup>();
        IReadOnlyList<LargeItem> largeFiles = Array.Empty<LargeItem>();
        IReadOnlyList<LargeItem> largeFolders = Array.Empty<LargeItem>();
        DirectoryTree? tree = null;
        var processed = 0;
        var status = "completed";
        var progressClock = Stopwatch.StartNew();

        // 旧实现暴露了 LoadHashCacheAsync 却从未调用，缓存永远是空的，
        // 每次扫描都重复哈希全部大文件。首次扫描时自动载入一次。
        if (!_hashCacheLoaded && !options.JunkOnly)
        {
            await LoadHashCacheAsync().ConfigureAwait(false);
            _hashCacheLoaded = true;
        }

        await InsertTaskAsync(taskId, options, startedAt).ConfigureAwait(false);

        var enumeration = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = true,
            ReturnSpecialDirectories = false
        };

        var excludes = options.Excludes
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(_safety.Normalize)
            .ToArray();

        try
        {
            var rootIndex = 0;
            foreach (var root in options.Roots)
            {
                cancellationToken.ThrowIfCancellationRequested();
                rootIndex++;

                string normalizedRoot;
                try
                {
                    normalizedRoot = _safety.Normalize(root);
                }
                catch (ArgumentException)
                {
                    skipped.Add($"{root} (路径非法)");
                    continue;
                }

                if (!Directory.Exists(normalizedRoot))
                {
                    skipped.Add($"{normalizedRoot} (目录不存在)");
                    continue;
                }

                // 直接枚举文件：旧实现用 EnumerateFileSystemEntries + File.Exists 逐项补一刀，
                // 70 万文件会多出 70 万次 stat；FileInfo.Attributes 又与 Length/LastWrite 共用一次 stat。
                foreach (var path in EnumerateFilesWithSkip(
                             normalizedRoot, enumeration, options.SkipDirectoryNames))
                {
                    processed++;
                    if (processed % 512 == 0 || progressClock.ElapsedMilliseconds >= 200)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        progress?.Report(new ScanProgress(
                            "enumerate",
                            Math.Min(39, (rootIndex - 1) * 40 / Math.Max(1, options.Roots.Count)),
                            path));
                        progressClock.Restart();
                        // 让线程池有机会服务 UI 与取消请求，避免整台机器被扫描独占。
                        await Task.Yield();
                    }

                    if (IsExcludedFast(path, excludes))
                    {
                        continue;
                    }

                    try
                    {
                        var info = new FileInfo(path);
                        if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                        {
                            skipped.Add($"{path} (E-SCAN-REPARSE)");
                            continue;
                        }

                        var entry = new FileEntry(
                            info.FullName,
                            info.Length,
                            "file",
                            "low",
                            null,
                            new DateTimeOffset(info.LastWriteTimeUtc.ToUniversalTime()),
                            "{}");

                        files.Add(entry);
                        if (uniquePaths.Add(entry.FullPath))
                        {
                            uniqueBytes += entry.Bytes;
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        skipped.Add($"{path} (E-SCAN-ACCESS: {ex.GetType().Name})");
                    }
                }

                progress?.Report(new ScanProgress(
                    "enumerate",
                    rootIndex * 40 / Math.Max(1, options.Roots.Count),
                    null));
            }

            progress?.Report(new ScanProgress("analyze", 50, null));
            for (var i = 0; i < files.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var match = _junkScanner.Apply(files[i]);
                if (!ReferenceEquals(match, files[i]))
                {
                    junk.Add(match);
                    files[i] = match;
                }
            }

            if (!options.JunkOnly)
            {
                duplicates = await _duplicateScanner
                    .FindAsync(files, options.DuplicateMinBytes, progress, cancellationToken, skipped)
                    .ConfigureAwait(false);
                ApplyDuplicateFlags(files, duplicates);
            }

            progress?.Report(new ScanProgress("aggregate", 90, null));
            tree = DirectoryTree.Build(files, 20);
            if (!options.JunkOnly)
            {
                var diskUsedBytes = GetDiskUsedBytes(options.Roots);
                (largeFiles, largeFolders) = await _largeAnalyzer
                    .AnalyzeAsync(files, options, diskUsedBytes, uniqueBytes, cancellationToken, tree)
                    .ConfigureAwait(false);
                ApplyLargeFlags(files, largeFiles, largeFolders);
            }

            progress?.Report(new ScanProgress("saving", 95, null));
            await PersistAsync(
                    taskId, files, skipped, status, uniqueBytes, startedAt, largeFiles, largeFolders)
                .ConfigureAwait(false);
            if (!options.JunkOnly)
            {
                await FlushHashCacheAsync().ConfigureAwait(false);
            }
            progress?.Report(new ScanProgress("完成", 100, null));
        }
        catch (OperationCanceledException)
        {
            status = "cancelled";
            await PersistAsync(
                    taskId, files, skipped, status, uniqueBytes, startedAt, largeFiles, largeFolders)
                .ConfigureAwait(false);
            await FlushHashCacheAsync().ConfigureAwait(false);
            AppLogger.Logger.Information("扫描已取消：{TaskId}", taskId);
        }
        catch (Exception ex)
        {
            status = "failed";
            AppLogger.Logger.Error(ex, "扫描失败：{TaskId}", taskId);
            await PersistAsync(
                    taskId, files, skipped, status, uniqueBytes, startedAt, largeFiles, largeFolders)
                .ConfigureAwait(false);
            await FlushHashCacheAsync().ConfigureAwait(false);
            throw;
        }

        return new ScanResult(taskId, status, files, uniqueBytes, skipped, files.Count)
        {
            Roots = options.Roots,
            Junk = junk,
            Duplicates = duplicates,
            LargeFiles = largeFiles,
            LargeFolders = largeFolders,
            Tree = tree
        };
    }

    private static void ApplyDuplicateFlags(List<FileEntry> files, IReadOnlyList<DuplicateGroup> groups)
    {
        if (groups.Count == 0)
        {
            return;
        }

        var index = files
            .Select((entry, i) => (entry, i))
            .ToDictionary(x => x.entry.FullPath, x => x.i, StringComparer.OrdinalIgnoreCase);

        foreach (var group in groups)
        {
            foreach (var member in group.Files)
            {
                if (!index.TryGetValue(member.FullPath, out var position))
                {
                    continue;
                }

                var flags = EntryFlags.Parse(files[position].FlagsJson);
                flags.Duplicate = true;
                flags.DuplicateKey = group.Key;
                files[position] = files[position] with
                {
                    Sha256 = member.Sha256,
                    FlagsJson = flags.ToJson()
                };
            }
        }
    }

    private static void ApplyLargeFlags(
        List<FileEntry> files,
        IReadOnlyList<LargeItem> largeFiles,
        IReadOnlyList<LargeItem> largeFolders)
    {
        if (largeFiles.Count == 0 && largeFolders.Count == 0)
        {
            return;
        }

        var filePaths = new HashSet<string>(
            largeFiles.Select(f => f.FullPath), StringComparer.OrdinalIgnoreCase);
        var folderPaths = new HashSet<string>(
            largeFolders.Select(f => f.FullPath), StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < files.Count; i++)
        {
            var flags = EntryFlags.Parse(files[i].FlagsJson);
            var isLargeFile = filePaths.Contains(files[i].FullPath);
            var parent = Path.GetDirectoryName(files[i].FullPath) ?? string.Empty;
            var isInLargeFolder = folderPaths.Contains(parent);
            if (!isLargeFile && !isInLargeFolder && !flags.LargeFile && !flags.LargeFolder)
            {
                continue;
            }

            flags.LargeFile |= isLargeFile;
            flags.LargeFolder |= isInLargeFolder;
            files[i] = files[i] with { FlagsJson = flags.ToJson() };
        }
    }

    private static long GetDiskUsedBytes(IEnumerable<string> roots)
    {
        foreach (var root in roots)
        {
            try
            {
                if (!Directory.Exists(root))
                {
                    continue;
                }

                var driveRoot = Path.GetPathRoot(Path.GetFullPath(root));
                if (string.IsNullOrWhiteSpace(driveRoot))
                {
                    continue;
                }

                var drive = new DriveInfo(driveRoot);
                if (drive.IsReady)
                {
                    return Math.Max(0, drive.TotalSize - drive.AvailableFreeSpace);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // 分母取不到时保持 0，占比显示「—」。
            }
        }

        return 0;
    }

    /// <summary>
    /// 按目录名整枝跳过（.git / node_modules 等）。用显式栈而不是 EnumerateFiles，
    /// 才能在进入子目录之前判断目录名，避免把几十万个依赖文件读进内存再丢弃。
    /// </summary>
    private static IEnumerable<string> EnumerateFilesWithSkip(
        string root,
        EnumerationOptions options,
        IReadOnlyCollection<string> skipNames)
    {
        if (skipNames.Count == 0)
        {
            foreach (var file in Directory.EnumerateFiles(root, "*", options))
            {
                yield return file;
            }

            yield break;
        }

        // 外层用栈自己控制递归；若沿用 RecurseSubdirectories=true，EnumerateFileSystemInfos
        // 每层都会返回整棵子树，同一文件被重复枚举多次。
        var entryOptions = new EnumerationOptions
        {
            AttributesToSkip = options.AttributesToSkip,
            IgnoreInaccessible = options.IgnoreInaccessible,
            MatchCasing = options.MatchCasing,
            MatchType = options.MatchType,
            RecurseSubdirectories = false,
            ReturnSpecialDirectories = options.ReturnSpecialDirectories
        };

        var skip = new HashSet<string>(skipNames, StringComparer.OrdinalIgnoreCase);
        var stack = new Stack<string>();
        stack.Push(root);

        while (stack.Count > 0)
        {
            var directory = stack.Pop();
            IEnumerable<FileSystemInfo> entries;
            try
            {
                entries = new DirectoryInfo(directory).EnumerateFileSystemInfos("*", entryOptions);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var entry in entries)
            {
                if ((entry.Attributes & FileAttributes.Directory) != 0)
                {
                    if (!skip.Contains(entry.Name))
                    {
                        stack.Push(entry.FullName);
                    }
                }
                else
                {
                    yield return entry.FullName;
                }
            }
        }
    }

    /// <summary>
    /// 排除判断：枚举出的路径与 excludes 都已是绝对路径，直接前缀比较即可。
    /// 旧实现逐文件调用 Normalize（Path.GetFullPath + TrimEnd）再 LINQ，70 万文件是纯浪费。
    /// </summary>
    private static bool IsExcludedFast(string path, IReadOnlyCollection<string> excludes)
    {
        if (excludes.Count == 0)
        {
            return false;
        }

        foreach (var root in excludes)
        {
            if (IsUnder(path, root))
            {
                return true;
            }
        }

        return false;
    }

    private async Task InsertTaskAsync(string taskId, ScanOptions options, DateTimeOffset startedAt)
    {
        using var connection = _store.CreateConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO scan_tasks(id, started_at, status, scope_json, file_count, total_bytes, unique_bytes)
            VALUES ($id, $started, 'running', $scope, 0, 0, 0);
            """;
        command.Parameters.AddWithValue("$id", taskId);
        command.Parameters.AddWithValue("$started", ToIso(startedAt));
        command.Parameters.AddWithValue("$scope", JsonSerializer.Serialize(options.Roots));
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    private async Task PersistAsync(
        string taskId,
        IReadOnlyList<FileEntry> files,
        IReadOnlyList<string> skipped,
        string status,
        long uniqueBytes,
        DateTimeOffset startedAt,
        IReadOnlyList<LargeItem> largeFiles,
        IReadOnlyList<LargeItem> largeFolders)
    {
        using var connection = _store.CreateConnection();
        using var transaction = connection.BeginTransaction();

        using (var delete = connection.CreateCommand())
        {
            delete.Transaction = transaction;
            delete.CommandText = "DELETE FROM scan_items WHERE task_id = $task;";
            delete.Parameters.AddWithValue("$task", taskId);
            await delete.ExecuteNonQueryAsync().ConfigureAwait(false);
        }

        // 批量 INSERT：每批 500 条（4000 个参数，远低于 SQLite 的 32766 上限）。
        // 70 万文件的落库命令数从 7000 降到 1400。
        const int chunkSize = 500;
        for (var offset = 0; offset < files.Count; offset += chunkSize)
        {
            var chunk = files.Skip(offset).Take(chunkSize).ToArray();
            var tuples = string.Join(",", Enumerable.Range(0, chunk.Length)
                .Select(i => $"($task,$path{i},$category{i},$bytes{i},$risk{i},$hash{i},$flags{i},NULL)"));
            using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = $"""
                INSERT INTO scan_items(task_id, full_path, category, bytes, risk, sha256, flags_json, skipped_reason)
                VALUES {tuples};
                """;
            insert.Parameters.AddWithValue("$task", taskId);
            for (var i = 0; i < chunk.Length; i++)
            {
                insert.Parameters.AddWithValue($"$path{i}", chunk[i].FullPath);
                insert.Parameters.AddWithValue($"$category{i}", chunk[i].Category);
                insert.Parameters.AddWithValue($"$bytes{i}", chunk[i].Bytes);
                insert.Parameters.AddWithValue($"$risk{i}", chunk[i].Risk);
                insert.Parameters.AddWithValue(
                    $"$hash{i}", chunk[i].Sha256 is null ? DBNull.Value : chunk[i].Sha256);
                insert.Parameters.AddWithValue($"$flags{i}", chunk[i].FlagsJson);
            }

            await insert.ExecuteNonQueryAsync().ConfigureAwait(false);
        }

        await LargeItemStore.AppendAsync(connection, transaction, taskId, largeFiles).ConfigureAwait(false);
        await LargeItemStore.AppendAsync(connection, transaction, taskId, largeFolders).ConfigureAwait(false);

        using (var update = connection.CreateCommand())
        {
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE scan_tasks
                SET finished_at = $finished, status = $status, file_count = $count,
                    total_bytes = $total, unique_bytes = $unique
                WHERE id = $id;
                """;
            update.Parameters.AddWithValue("$finished", ToIso(DateTimeOffset.UtcNow));
            update.Parameters.AddWithValue("$status", status);
            update.Parameters.AddWithValue("$count", files.Count);
            update.Parameters.AddWithValue("$total", files.Sum(f => f.Bytes));
            update.Parameters.AddWithValue("$unique", uniqueBytes);
            update.Parameters.AddWithValue("$id", taskId);
            await update.ExecuteNonQueryAsync().ConfigureAwait(false);
        }

        using (var log = connection.CreateCommand())
        {
            log.Transaction = transaction;
            log.CommandText = """
                INSERT INTO app_logs(ts, level, stage, message, path, error_code)
                VALUES ($ts, $level, $stage, $message, $path, $code);
                """;
            log.Parameters.AddWithValue("$ts", ToIso(startedAt));
            log.Parameters.AddWithValue("$level", "INF");
            log.Parameters.AddWithValue("$stage", "scan");
            log.Parameters.AddWithValue(
                "$message",
                $"扫描开始：{status}，文件 {files.Count}，垃圾 {files.Count(f => f.Category != "file")}，跳过 {skipped.Count}");
            log.Parameters.AddWithValue("$path", DBNull.Value);
            log.Parameters.AddWithValue("$code", DBNull.Value);
            await log.ExecuteNonQueryAsync().ConfigureAwait(false);
        }

        transaction.Commit();
    }

    private static bool IsUnder(string path, string root)
    {
        if (string.Equals(path, root, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var prefix = root.EndsWith(Path.DirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;

        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static string ToIso(DateTimeOffset value) =>
        value.ToString("O", CultureInfo.InvariantCulture);
}
