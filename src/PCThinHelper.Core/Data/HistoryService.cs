using System.Globalization;
using Microsoft.Data.Sqlite;

namespace PCThinHelper.Core.Data;

public sealed record CleanupHistoryRow(
    string Id,
    string CreatedAt,
    string Status,
    string Destination,
    long EstimatedBytes,
    long? ActualBytes,
    int ItemCount,
    int Success,
    int Skipped,
    int Failed);

public sealed record CleanupHistoryItem(
    string SourcePath,
    long Bytes,
    string? Category,
    string? Risk,
    bool KeepMark,
    string? Result,
    string? ErrorCode);

public sealed record ScanHistoryRow(
    string Id,
    string StartedAt,
    string Status,
    int FileCount,
    long TotalBytes,
    long UniqueBytes);

/// <summary>
/// 历史页只读查询：完整路径与失败原因都可定位，不做任何删除。
/// </summary>
public sealed class HistoryService
{
    private readonly SqliteStore _store;

    public HistoryService(SqliteStore store) => _store = store;

    public async Task<IReadOnlyList<CleanupHistoryRow>> QueryCleanupsAsync(int limit = 50)
    {
        using var connection = _store.CreateConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, created_at, status, destination, estimated_bytes, actual_bytes, item_count,
                   SUM(CASE WHEN result = 'success' THEN 1 ELSE 0 END),
                   SUM(CASE WHEN result = 'skipped' THEN 1 ELSE 0 END),
                   SUM(CASE WHEN result = 'failed' THEN 1 ELSE 0 END)
            FROM cleanup_tasks t
            LEFT JOIN cleanup_items i ON i.task_id = t.id
            GROUP BY t.id
            ORDER BY created_at DESC
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$limit", Math.Max(1, limit));

        var rows = new List<CleanupHistoryRow>();
        using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            rows.Add(new CleanupHistoryRow(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetInt64(4),
                reader.IsDBNull(5) ? null : reader.GetInt64(5),
                reader.GetInt32(6),
                reader.GetInt32(7),
                reader.GetInt32(8),
                reader.GetInt32(9)));
        }

        return rows;
    }

    public async Task<IReadOnlyList<CleanupHistoryItem>> QueryCleanupItemsAsync(string taskId)
    {
        using var connection = _store.CreateConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT source_path, bytes, category, risk, keep_mark, result, error_code
            FROM cleanup_items WHERE task_id = $task ORDER BY bytes DESC;
            """;
        command.Parameters.AddWithValue("$task", taskId);

        var rows = new List<CleanupHistoryItem>();
        using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            rows.Add(new CleanupHistoryItem(
                reader.GetString(0),
                reader.GetInt64(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.GetInt32(4) == 1,
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetString(6)));
        }

        return rows;
    }

    public async Task<IReadOnlyList<ScanHistoryRow>> QueryScansAsync(int limit = 50)
    {
        using var connection = _store.CreateConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, started_at, status, file_count, total_bytes, unique_bytes
            FROM scan_tasks ORDER BY started_at DESC LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$limit", Math.Max(1, limit));

        var rows = new List<ScanHistoryRow>();
        using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            rows.Add(new ScanHistoryRow(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetInt32(3),
                reader.GetInt64(4),
                reader.GetInt64(5)));
        }

        return rows;
    }

    public static string FormatBytes(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double value = bytes;
        var index = 0;
        while (value >= 1024 && index < units.Length - 1)
        {
            value /= 1024;
            index++;
        }

        return index == 0 ? $"{bytes} B" : $"{value:0.0} {units[index]}";
    }

    public static string FormatDate(string iso)
    {
        if (DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var value))
        {
            return value.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        }

        return iso;
    }
}
