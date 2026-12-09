using System.Globalization;
using Microsoft.Data.Sqlite;
using PCThinHelper.Core.Data;

namespace PCThinHelper.Core.Scanning;

/// <summary>
/// large_items 落库与查询。三种占比一次写入，切换分母只查库、不重扫。
/// </summary>
public sealed class LargeItemStore
{
    private readonly SqliteStore _store;

    public LargeItemStore(SqliteStore store) => _store = store;

    public static async Task AppendAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string taskId,
        IEnumerable<LargeItem> items)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO large_items(
                task_id, kind, full_path, bytes, ratio_disk, ratio_scope, ratio_parent,
                file_count, dir_count, modified_utc, overlap_json)
            VALUES (
                $task, $kind, $path, $bytes, $disk, $scope, $parent,
                $files, $dirs, $modified, $overlap);
            """;

        var task = command.Parameters.Add("$task", SqliteType.Text);
        var kind = command.Parameters.Add("$kind", SqliteType.Text);
        var path = command.Parameters.Add("$path", SqliteType.Text);
        var bytes = command.Parameters.Add("$bytes", SqliteType.Integer);
        var disk = command.Parameters.Add("$disk", SqliteType.Real);
        var scope = command.Parameters.Add("$scope", SqliteType.Real);
        var parent = command.Parameters.Add("$parent", SqliteType.Real);
        var files = command.Parameters.Add("$files", SqliteType.Integer);
        var dirs = command.Parameters.Add("$dirs", SqliteType.Integer);
        var modified = command.Parameters.Add("$modified", SqliteType.Text);
        var overlap = command.Parameters.Add("$overlap", SqliteType.Text);
        task.Value = taskId;

        foreach (var item in items)
        {
            kind.Value = item.Kind;
            path.Value = item.FullPath;
            bytes.Value = item.Bytes;
            disk.Value = Box(item.RatioDisk);
            scope.Value = Box(item.RatioScope);
            parent.Value = Box(item.RatioParent);
            files.Value = item.FileCount;
            dirs.Value = item.DirCount;
            modified.Value = TryGetModifiedUtc(item.FullPath);
            overlap.Value = item.OverlapJson;
            await command.ExecuteNonQueryAsync().ConfigureAwait(false);
        }
    }

    public async Task<IReadOnlyList<LargeItem>> QueryAsync(string taskId, string? kind = null)
    {
        using var connection = _store.CreateConnection();
        using var command = connection.CreateCommand();
        command.CommandText = kind is null
            ? """
              SELECT kind, full_path, bytes, ratio_disk, ratio_scope, ratio_parent,
                     file_count, dir_count, overlap_json
              FROM large_items WHERE task_id = $task ORDER BY bytes DESC;
              """
            : """
              SELECT kind, full_path, bytes, ratio_disk, ratio_scope, ratio_parent,
                     file_count, dir_count, overlap_json
              FROM large_items WHERE task_id = $task AND kind = $kind ORDER BY bytes DESC;
              """;
        command.Parameters.AddWithValue("$task", taskId);
        if (kind is not null)
        {
            command.Parameters.AddWithValue("$kind", kind);
        }

        var result = new List<LargeItem>();
        using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            result.Add(new LargeItem(
                reader.GetString(1),
                reader.GetString(0),
                reader.GetInt64(2),
                ReadNullableDouble(reader, 3),
                ReadNullableDouble(reader, 4),
                ReadNullableDouble(reader, 5),
                reader.GetInt32(6),
                reader.GetInt32(7),
                reader.GetString(8)));
        }

        return result;
    }

    private static object Box(double? value) => value is null ? DBNull.Value : value.Value;

    private static double? ReadNullableDouble(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetDouble(ordinal);

    private static string TryGetModifiedUtc(string path)
    {
        try
        {
            return File.GetLastWriteTimeUtc(path).ToString("O", CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return string.Empty;
        }
    }
}
