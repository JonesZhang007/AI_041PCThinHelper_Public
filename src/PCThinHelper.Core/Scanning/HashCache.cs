using System.Globalization;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using PCThinHelper.Core.Data;

namespace PCThinHelper.Core.Scanning;

public sealed record HashCacheKey(string FullPath, long Length, long LastWriteUtcTicks);

/// <summary>
/// 进程内 SHA-256 缓存：键 = (规范化完整路径, 长度, 最后写入 UTC)。
/// 读取按 1 MiB 分块并每块检查取消，避免大文件造成 UI 无响应。
/// </summary>
public sealed class HashCache
{
    public const int BufferSize = 1024 * 1024;

    /// <summary>大文件预筛采样：只读头部与尾部各 256 KiB，避免为排除非重复文件而读完整个文件。</summary>
    public const int QuickSampleBytes = 256 * 1024;

    private readonly Dictionary<HashCacheKey, string> _cache = new();
    private readonly HashSet<HashCacheKey> _pending = new();
    private readonly Dictionary<HashCacheKey, string> _quickCache = new();

    public int Count => _cache.Count;

    public int PendingCount => _pending.Count;

    /// <summary>是否已从数据库载入过历史哈希，避免启动路径与扫描内核重复载入。</summary>
    public bool IsLoaded { get; private set; }

    /// <summary>启动时从 SQLite 载入历史哈希，无需重新读取大文件。</summary>
    public async Task LoadAsync(SqliteStore store)
    {
        if (IsLoaded)
        {
            return;
        }

        using var connection = store.CreateConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT full_path, length, last_write_utc_ticks, sha256 FROM file_hashes;
            """;
        using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            var key = new HashCacheKey(reader.GetString(0), reader.GetInt64(1), reader.GetInt64(2));
            _cache[key] = reader.GetString(3);
        }

        IsLoaded = true;
    }

    /// <summary>扫描结束后批量写回新增哈希。</summary>
    public async Task<int> FlushAsync(SqliteStore store)
    {
        if (_pending.Count == 0)
        {
            return 0;
        }

        using var connection = store.CreateConnection();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO file_hashes(full_path, length, last_write_utc_ticks, sha256, computed_at)
            VALUES ($path, $length, $ticks, $hash, $now)
            ON CONFLICT(full_path) DO UPDATE SET
                length = excluded.length,
                last_write_utc_ticks = excluded.last_write_utc_ticks,
                sha256 = excluded.sha256,
                computed_at = excluded.computed_at;
            """;
        var path = command.Parameters.Add("$path", SqliteType.Text);
        var length = command.Parameters.Add("$length", SqliteType.Integer);
        var ticks = command.Parameters.Add("$ticks", SqliteType.Integer);
        var hash = command.Parameters.Add("$hash", SqliteType.Text);
        var now = command.Parameters.Add("$now", SqliteType.Text);
        var computedAt = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);

        var written = 0;
        foreach (var key in _pending.ToArray())
        {
            if (!_cache.TryGetValue(key, out var value))
            {
                continue;
            }

            path.Value = key.FullPath;
            length.Value = key.Length;
            ticks.Value = key.LastWriteUtcTicks;
            hash.Value = value;
            now.Value = computedAt;
            await command.ExecuteNonQueryAsync().ConfigureAwait(false);
            written++;
        }

        transaction.Commit();
        _pending.Clear();
        return written;
    }

    private static HashCacheKey MakeKey(string fullPath, long length, DateTimeOffset lastWriteUtc) =>
        new(Path.GetFullPath(fullPath), length, lastWriteUtc.UtcTicks);

    /// <summary>
    /// 快速指纹：仅读头尾各 256 KiB（不足则读全量），用于把全量哈希的候选大幅缩减。
    /// 指纹相同只是「可能重复」，最终仍由 ComputeAsync 全量确认，不会误判。
    /// </summary>
    public async Task<string> ComputeQuickAsync(
        string fullPath,
        long length,
        DateTimeOffset lastWriteUtc,
        CancellationToken cancellationToken)
    {
        var key = MakeKey(fullPath, length, lastWriteUtc);
        if (_quickCache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        cancellationToken.ThrowIfCancellationRequested();

        using var stream = new FileStream(
            fullPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            QuickSampleBytes,
            FileOptions.SequentialScan | FileOptions.Asynchronous);
        using var algorithm = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[QuickSampleBytes];

        var head = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken)
            .ConfigureAwait(false);
        algorithm.AppendData(buffer, 0, head);

        if (length > QuickSampleBytes)
        {
            stream.Seek(-QuickSampleBytes, SeekOrigin.End);
            var tail = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken)
                .ConfigureAwait(false);
            algorithm.AppendData(buffer, 0, tail);
        }

        var value = Convert.ToHexString(algorithm.GetHashAndReset()).ToLowerInvariant();
        _quickCache[key] = value;
        return value;
    }

    /// <summary>异步全量哈希：每块后让出线程池，扫描期间前台操作与取消按钮不会被独占。</summary>
    public async Task<string> ComputeAsync(
        string fullPath,
        long length,
        DateTimeOffset lastWriteUtc,
        CancellationToken cancellationToken)
    {
        var key = MakeKey(fullPath, length, lastWriteUtc);
        if (_cache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        cancellationToken.ThrowIfCancellationRequested();

        using var stream = new FileStream(
            fullPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            BufferSize,
            FileOptions.SequentialScan | FileOptions.Asynchronous);
        using var algorithm = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        var buffer = new byte[BufferSize];
        long total = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken)
                   .ConfigureAwait(false)) > 0)
        {
            algorithm.AppendData(buffer, 0, read);
            total += read;
            await Task.Yield();
        }

        if (total != length)
        {
            throw new IOException($"文件在哈希期间发生变化：{fullPath}");
        }

        var value = Convert.ToHexString(algorithm.GetHashAndReset()).ToLowerInvariant();
        _cache[key] = value;
        _pending.Add(key);
        return value;
    }

    public string Compute(
        string fullPath,
        long length,
        DateTimeOffset lastWriteUtc,
        CancellationToken cancellationToken)
    {
        var key = new HashCacheKey(
            Path.GetFullPath(fullPath),
            length,
            lastWriteUtc.UtcTicks);

        if (_cache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        cancellationToken.ThrowIfCancellationRequested();

        using var stream = new FileStream(
            fullPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            BufferSize,
            FileOptions.SequentialScan);
        using var algorithm = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        var buffer = new byte[BufferSize];
        long total = 0;
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            algorithm.AppendData(buffer, 0, read);
            total += read;
        }

        if (total != length)
        {
            throw new IOException($"文件在哈希期间发生变化：{fullPath}");
        }

        var value = Convert.ToHexString(algorithm.GetHashAndReset()).ToLowerInvariant();
        _cache[key] = value;
        _pending.Add(key);
        return value;
    }
}
