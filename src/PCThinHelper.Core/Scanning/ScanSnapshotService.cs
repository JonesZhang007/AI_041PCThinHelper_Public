using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using PCThinHelper.Core.Data;

namespace PCThinHelper.Core.Scanning;

/// <summary>可复用的扫描结果快照。只存用户会处理的三类结果 + 目录树，不存几十万条原始文件。</summary>
public sealed record ScanSnapshot(
    string TaskId,
    DateTimeOffset CreatedAt,
    string? PresetId,
    IReadOnlyList<string> Roots,
    int FileCount,
    long UniqueBytes,
    IReadOnlyList<FileEntry> Junk,
    IReadOnlyList<DuplicateGroup> Duplicates,
    IReadOnlyList<LargeItem> LargeFiles,
    IReadOnlyList<LargeItem> LargeFolders,
    IReadOnlyList<DirectoryTree.TreeSnapshotNode> TreeNodes);

public sealed class ScanSnapshotService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    private readonly SqliteStore _store;

    public ScanSnapshotService(SqliteStore store) => _store = store;

    public async Task SaveAsync(
        ScanResult result,
        string? presetId,
        CancellationToken cancellationToken = default)
    {
        if (!string.Equals(result.Status, "completed", StringComparison.Ordinal))
        {
            return;
        }

        var snapshot = new ScanSnapshot(
            result.TaskId,
            DateTimeOffset.UtcNow,
            presetId,
            result.Roots.ToArray(),
            result.FileCount,
            result.UniqueBytes,
            result.Junk.ToArray(),
            result.Duplicates.ToArray(),
            result.LargeFiles.ToArray(),
            result.LargeFolders.ToArray(),
            result.Tree?.ToSnapshot() ?? Array.Empty<DirectoryTree.TreeSnapshotNode>());
        var json = JsonSerializer.Serialize(snapshot, JsonOptions);

        using var connection = _store.CreateConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO scan_snapshots(task_id, created_at, preset_id, payload_json)
            VALUES ($task, $created, $preset, $json)
            ON CONFLICT(task_id) DO UPDATE SET
                created_at = excluded.created_at,
                preset_id = excluded.preset_id,
                payload_json = excluded.payload_json;
            """;
        command.Parameters.AddWithValue("$task", snapshot.TaskId);
        command.Parameters.AddWithValue(
            "$created", snapshot.CreatedAt.ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$preset", presetId is null ? DBNull.Value : presetId);
        command.Parameters.AddWithValue("$json", json);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>取最近一次完成的扫描（不限预设），兼容原有调用。</summary>
    public Task<ScanSnapshot?> LoadLatestAsync(CancellationToken cancellationToken = default) =>
        LoadLatestCoreAsync(null, cancellationToken);

    /// <summary>
    /// 取指定预设最近一次完成的扫描。每档预设单独缓存，
    /// 切到「仅垃圾清理」时不会被上一次完整扫描的结果覆盖。
    /// </summary>
    public Task<ScanSnapshot?> LoadLatestForPresetAsync(
        string presetId, CancellationToken cancellationToken = default) =>
        LoadLatestCoreAsync(presetId, cancellationToken);

    private async Task<ScanSnapshot?> LoadLatestCoreAsync(
        string? presetId, CancellationToken cancellationToken)
    {
        using var connection = _store.CreateConnection();
        using var command = connection.CreateCommand();
        command.CommandText = presetId is null
            ? """
              SELECT s.payload_json
              FROM scan_snapshots s
              JOIN scan_tasks t ON t.id = s.task_id
              WHERE t.status = 'completed'
              ORDER BY s.created_at DESC
              LIMIT 1;
              """
            : """
              SELECT s.payload_json
              FROM scan_snapshots s
              JOIN scan_tasks t ON t.id = s.task_id
              WHERE t.status = 'completed' AND s.preset_id = $preset
              ORDER BY s.created_at DESC
              LIMIT 1;
              """;
        if (presetId is not null)
        {
            command.Parameters.AddWithValue("$preset", presetId);
        }

        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (value is not string json || string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<ScanSnapshot>(json, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public async Task DeleteAsync(string taskId, CancellationToken cancellationToken = default)
    {
        using var connection = _store.CreateConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM scan_snapshots WHERE task_id = $task;";
        command.Parameters.AddWithValue("$task", taskId);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public static ScanResult ToResult(ScanSnapshot snapshot, int topN = 20) => new(
        snapshot.TaskId,
        "completed",
        Array.Empty<FileEntry>(),
        snapshot.UniqueBytes,
        Array.Empty<string>(),
        snapshot.FileCount)
    {
        Roots = snapshot.Roots,
        Junk = snapshot.Junk,
        Duplicates = snapshot.Duplicates,
        LargeFiles = snapshot.LargeFiles,
        LargeFolders = snapshot.LargeFolders,
        Tree = snapshot.TreeNodes.Count > 0
            ? DirectoryTree.Rebuild(snapshot.TreeNodes, topN)
            : null
    };
}
