using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.Data.Sqlite;
using PCThinHelper.Core.Data;
using PCThinHelper.Core.Scanning;

namespace PCThinHelper.Core.Cleanup;

/// <summary>
/// 两段式确认状态机。任何删除都必须先 BuildManifest → Confirm1 → Confirm2，
/// ExecuteAsync 未到 Confirm2 一律抛异常；取消后清单立即丢弃，不跨会话保留。
/// </summary>
public sealed class CleanupService
{
    private readonly SqliteStore _store;
    private readonly PathSafetyService _safety;
    private readonly ICleanupExecutor _executor;
    private readonly ConcurrentDictionary<string, Session> _sessions = new(StringComparer.OrdinalIgnoreCase);

    public CleanupService(
        SqliteStore store,
        PathSafetyService safety,
        ICleanupExecutor? executor = null)
    {
        _store = store;
        _safety = safety;
        _executor = executor ?? new NoopCleanupExecutor();
    }

    private sealed class Session(CleanupManifest manifest)
    {
        public CleanupManifest Manifest { get; } = manifest;

        public CleanupStage Stage { get; set; } = CleanupStage.Review;

        public bool PermanentWarning { get; set; }
    }

    public static string RequiredText(CleanupDestination destination) =>
        destination == CleanupDestination.RecycleBin ? "删除" : "永久删除";

    public static bool ValidateTypedText(string? typedText, CleanupDestination destination)
    {
        if (typedText is null)
        {
            return false;
        }

        return string.Equals(typedText.Trim(), RequiredText(destination), StringComparison.Ordinal);
    }

    public CleanupManifest BuildManifest(
        IEnumerable<FileEntry> selected,
        CleanupDestination destination,
        IReadOnlyList<DuplicateGroup>? duplicates = null)
    {
        var groups = duplicates ?? Array.Empty<DuplicateGroup>();
        var items = new List<CleanupItem>();
        var rejected = new List<string>();
        var keepPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in selected)
        {
            if (!CanDelete(entry, destination))
            {
                rejected.Add(entry.FullPath);
                continue;
            }

            var flags = EntryFlags.Parse(entry.FlagsJson);
            DuplicateGroup? group = null;
            if (flags.Duplicate)
            {
                group = groups.FirstOrDefault(g =>
                    g.Files.Any(f => string.Equals(f.FullPath, entry.FullPath, StringComparison.OrdinalIgnoreCase)));
            }

            items.Add(new CleanupItem(
                entry.FullPath,
                entry.Bytes,
                entry.Category,
                entry.Risk,
                false,
                group?.KeepPath,
                group?.Key,
                DestinationCode(destination),
                entry.FlagsJson));

            if (group is not null &&
                !string.Equals(group.KeepPath, entry.FullPath, StringComparison.OrdinalIgnoreCase) &&
                keepPaths.Add(group.KeepPath))
            {
                items.Add(new CleanupItem(
                    group.KeepPath,
                    group.Files.First(f => string.Equals(f.FullPath, group.KeepPath, StringComparison.OrdinalIgnoreCase)).Bytes,
                    "duplicate",
                    "low",
                    true,
                    null,
                    group.Key,
                    DestinationCode(destination),
                    "{}"));
            }
        }

        var manifest = new CleanupManifest(
            Guid.NewGuid().ToString("N"),
            destination,
            items,
            DateTimeOffset.UtcNow,
            rejected);
        var session = new Session(manifest);
        _sessions[manifest.Id] = session;
        PersistManifest(manifest);
        return manifest;
    }

    public async Task Confirm1Async(
        string manifestId,
        bool pathsReviewed,
        CancellationToken cancellationToken)
    {
        var session = GetSession(manifestId);
        if (session.Stage != CleanupStage.Review)
        {
            throw new InvalidOperationException($"{ErrorCodes.CleanConfirm}：当前状态 {session.Stage} 不能做第一次确认。");
        }

        if (!pathsReviewed)
        {
            throw new InvalidOperationException($"{ErrorCodes.CleanConfirm}：必须勾选「我已核对上述路径」。");
        }

        cancellationToken.ThrowIfCancellationRequested();
        session.Stage = CleanupStage.Confirm1;
        await SetConfirm1Async(session.Manifest).ConfigureAwait(false);
    }

    public async Task Confirm2Async(
        string manifestId,
        string? typedText,
        CancellationToken cancellationToken,
        bool permanentWarning = false)
    {
        var session = GetSession(manifestId);
        if (session.Stage != CleanupStage.Confirm1)
        {
            throw new InvalidOperationException($"{ErrorCodes.CleanConfirm}：当前状态 {session.Stage} 不能做第二次确认。");
        }

        var destination = session.Manifest.Destination;
        if (!ValidateTypedText(typedText, destination))
        {
            throw new InvalidOperationException(
                $"{ErrorCodes.CleanConfirm}：请输入「{RequiredText(destination)}」。");
        }

        if (destination == CleanupDestination.Permanent && !permanentWarning)
        {
            throw new InvalidOperationException($"{ErrorCodes.CleanConfirm}：永久删除必须勾选警示项。");
        }

        cancellationToken.ThrowIfCancellationRequested();
        session.PermanentWarning = permanentWarning;
        session.Stage = CleanupStage.Confirm2;
        await SetConfirm2Async(session.Manifest, permanentWarning).ConfigureAwait(false);
    }

    public async Task<CleanupResult> ExecuteAsync(
        string manifestId,
        IProgress<ScanProgress>? progress,
        CancellationToken cancellationToken)
    {
        var session = GetSession(manifestId);
        if (session.Stage != CleanupStage.Confirm2)
        {
            throw new InvalidOperationException(
                $"{ErrorCodes.CleanConfirm}：未完成两次确认，禁止执行删除（当前状态 {session.Stage}）。");
        }

        session.Stage = CleanupStage.Executing;
        await SetStatusAsync(manifestId, "executing").ConfigureAwait(false);

        try
        {
            var result = await _executor
                .ExecuteAsync(session.Manifest, progress, cancellationToken)
                .ConfigureAwait(false);
            session.Stage = CleanupStage.Completed;
            await SetFinishedAsync(manifestId, "completed", result.ActualBytes).ConfigureAwait(false);
            return result;
        }
        catch (OperationCanceledException)
        {
            session.Stage = CleanupStage.Cancelled;
            await SetStatusAsync(manifestId, "cancelled").ConfigureAwait(false);
            throw;
        }
        catch
        {
            session.Stage = CleanupStage.Failed;
            await SetStatusAsync(manifestId, "failed").ConfigureAwait(false);
            throw;
        }
    }

    public void Cancel(string manifestId)
    {
        if (!_sessions.TryGetValue(manifestId, out var session))
        {
            return;
        }

        if (session.Stage is CleanupStage.Completed or CleanupStage.Failed or CleanupStage.Interrupted)
        {
            return;
        }

        session.Stage = CleanupStage.Cancelled;
        SetStatusAsync(manifestId, "cancelled").GetAwaiter().GetResult();
    }

    public CleanupStage GetStage(string manifestId) =>
        _sessions.TryGetValue(manifestId, out var session) ? session.Stage : CleanupStage.Interrupted;

    public CleanupManifest GetManifest(string manifestId) => GetSession(manifestId).Manifest;

    /// <summary>重启后把未结束任务标记 Interrupted，绝不自动续跑。</summary>
    public async Task MarkInterruptedOnStartupAsync(CancellationToken cancellationToken = default)
    {
        using var connection = _store.CreateConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE cleanup_tasks SET status = 'interrupted'
            WHERE status IN ('review', 'confirm1', 'confirm2', 'executing');
            """;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private bool CanDelete(FileEntry entry, CleanupDestination destination)
    {
        if (_safety.IsSystemProtected(entry.FullPath) || _safety.IsReparsePoint(entry.FullPath))
        {
            return false;
        }

        var flags = EntryFlags.Parse(entry.FlagsJson);
        if (!string.IsNullOrWhiteSpace(flags.Junk) && !_safety.IsAllowedJunkTarget(entry.FullPath))
        {
            return false;
        }

        // 永久删除只允许对已明确勾选的用户数据执行；系统关键位置一律拒绝。
        if (destination == CleanupDestination.Permanent && _safety.IsProtected(entry.FullPath))
        {
            return false;
        }

        return true;
    }

    private Session GetSession(string manifestId)
    {
        if (!_sessions.TryGetValue(manifestId, out var session))
        {
            throw new InvalidOperationException($"{ErrorCodes.CleanConfirm}：清单不存在或已丢弃。");
        }

        return session;
    }

    private void PersistManifest(CleanupManifest manifest)
    {
        using var connection = _store.CreateConnection();
        using var transaction = connection.BeginTransaction();

        using (var taskCommand = connection.CreateCommand())
        {
            taskCommand.Transaction = transaction;
            taskCommand.CommandText = """
                INSERT INTO cleanup_tasks(
                    id, created_at, status, destination, estimated_bytes, item_count)
                VALUES ($id, $created, 'review', $destination, $bytes, $count);
                """;
            taskCommand.Parameters.AddWithValue("$id", manifest.Id);
            taskCommand.Parameters.AddWithValue("$created", ToIso(manifest.CreatedAt));
            taskCommand.Parameters.AddWithValue("$destination", DestinationCode(manifest.Destination));
            taskCommand.Parameters.AddWithValue("$bytes", manifest.EstimatedBytes);
            taskCommand.Parameters.AddWithValue("$count", manifest.DeleteCount);
            taskCommand.ExecuteNonQuery();
        }

        using (var insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO cleanup_items(
                    task_id, source_path, bytes, category, risk, keep_mark, destination)
                VALUES ($task, $path, $bytes, $category, $risk, $keep, $destination);
                """;
            var task = insert.Parameters.Add("$task", SqliteType.Text);
            var path = insert.Parameters.Add("$path", SqliteType.Text);
            var bytes = insert.Parameters.Add("$bytes", SqliteType.Integer);
            var category = insert.Parameters.Add("$category", SqliteType.Text);
            var risk = insert.Parameters.Add("$risk", SqliteType.Text);
            var keep = insert.Parameters.Add("$keep", SqliteType.Integer);
            var destination = insert.Parameters.Add("$destination", SqliteType.Text);
            task.Value = manifest.Id;
            destination.Value = DestinationCode(manifest.Destination);

            foreach (var item in manifest.Items)
            {
                path.Value = item.FullPath;
                bytes.Value = item.Bytes;
                category.Value = item.Category;
                risk.Value = item.Risk;
                keep.Value = item.KeepMark ? 1 : 0;
                insert.ExecuteNonQuery();
            }
        }

        transaction.Commit();
    }

    private async Task SetConfirm1Async(CleanupManifest manifest)
    {
        using var connection = _store.CreateConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE cleanup_tasks
            SET status = 'confirm1', confirm1_at = $now, confirm1_count = $count
            WHERE id = $id;
            """;
        command.Parameters.AddWithValue("$now", ToIso(DateTimeOffset.UtcNow));
        command.Parameters.AddWithValue("$count", manifest.DeleteCount);
        command.Parameters.AddWithValue("$id", manifest.Id);
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    private async Task SetConfirm2Async(CleanupManifest manifest, bool permanentWarning)
    {
        using var connection = _store.CreateConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE cleanup_tasks
            SET status = 'confirm2', confirm2_at = $now, confirm2_count = $count,
                typed_check_ok = 1, permanent_warning = $warning
            WHERE id = $id;
            """;
        command.Parameters.AddWithValue("$now", ToIso(DateTimeOffset.UtcNow));
        command.Parameters.AddWithValue("$count", manifest.DeleteCount);
        command.Parameters.AddWithValue("$warning", permanentWarning ? 1 : 0);
        command.Parameters.AddWithValue("$id", manifest.Id);
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    private async Task SetStatusAsync(string manifestId, string status)
    {
        using var connection = _store.CreateConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE cleanup_tasks SET status = $status WHERE id = $id;";
        command.Parameters.AddWithValue("$status", status);
        command.Parameters.AddWithValue("$id", manifestId);
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    private async Task SetFinishedAsync(string manifestId, string status, long actualBytes)
    {
        using var connection = _store.CreateConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE cleanup_tasks
            SET status = $status, finished_at = $now, actual_bytes = $bytes
            WHERE id = $id;
            """;
        command.Parameters.AddWithValue("$status", status);
        command.Parameters.AddWithValue("$now", ToIso(DateTimeOffset.UtcNow));
        command.Parameters.AddWithValue("$bytes", actualBytes);
        command.Parameters.AddWithValue("$id", manifestId);
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    private static string DestinationCode(CleanupDestination destination) =>
        destination == CleanupDestination.RecycleBin ? "recycle" : "permanent";

    private static string ToIso(DateTimeOffset value) =>
        value.ToString("O", CultureInfo.InvariantCulture);
}
