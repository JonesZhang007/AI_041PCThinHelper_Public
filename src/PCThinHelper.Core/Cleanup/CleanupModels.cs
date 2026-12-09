using PCThinHelper.Core.Scanning;

namespace PCThinHelper.Core.Cleanup;

public enum CleanupStage
{
    Review,
    Confirm1,
    Confirm2,
    Executing,
    Completed,
    Cancelled,
    Failed,
    Interrupted
}

public enum CleanupDestination
{
    RecycleBin,
    Permanent
}

/// <summary>
/// 待删清单中的一行：FullPath 必须是完整绝对路径，禁止截断。
/// KeepMark=true 的行只用于「保留项对照」，永不进入删除执行。
/// </summary>
public sealed record CleanupItem(
    string FullPath,
    long Bytes,
    string Category,
    string Risk,
    bool KeepMark,
    string? KeepPath,
    string? DuplicateGroupKey,
    string Destination,
    string FlagsJson);

public sealed class CleanupManifest
{
    public CleanupManifest(
        string id,
        CleanupDestination destination,
        IReadOnlyList<CleanupItem> items,
        DateTimeOffset createdAt,
        IReadOnlyList<string> rejectedPaths)
    {
        Id = id;
        Destination = destination;
        Items = items;
        CreatedAt = createdAt;
        RejectedPaths = rejectedPaths;
    }

    public string Id { get; }

    public CleanupDestination Destination { get; }

    public IReadOnlyList<CleanupItem> Items { get; }

    /// <summary>保留项对照行（只展示不删除）。</summary>
    public IReadOnlyList<CleanupItem> KeepItems => Items.Where(i => i.KeepMark).ToArray();

    /// <summary>真正会被删除的行。</summary>
    public IReadOnlyList<CleanupItem> DeleteItems => Items.Where(i => !i.KeepMark).ToArray();

    public int DeleteCount => DeleteItems.Count;

    public long EstimatedBytes => DeleteItems.Sum(i => i.Bytes);

    public DateTimeOffset CreatedAt { get; }

    /// <summary>因保护路径/链接被拒绝进入清单的路径，复核页需可见。</summary>
    public IReadOnlyList<string> RejectedPaths { get; }

    public IReadOnlyList<string> TopPaths(int count) => DeleteItems
        .OrderByDescending(i => i.Bytes)
        .Take(Math.Max(0, count))
        .Select(i => i.FullPath)
        .ToArray();

    public string DestinationText => Destination == CleanupDestination.RecycleBin
        ? "移入回收站（可还原）"
        : "永久删除（不可还原）";
}

/// <param name="reasonCounts">跳过/失败原因代码 → 项数，供界面解释「为什么看起来没变化」。</param>
/// <param name="reasonBytes">跳过/失败原因代码 → 原本预计释放的字节数。</param>
public sealed record CleanupResult(
    int Success,
    int Skipped,
    int Failed,
    long ActualBytes,
    IReadOnlyDictionary<string, int>? reasonCounts = null,
    IReadOnlyDictionary<string, long>? reasonBytes = null)
{
    public IReadOnlyDictionary<string, int> Reasons { get; } = reasonCounts ?? new Dictionary<string, int>();

    public IReadOnlyDictionary<string, long> ReasonBytes { get; } = reasonBytes ?? new Dictionary<string, long>();

    /// <summary>预计释放但实际未释放的字节数，用于解释预估与实际的差额。</summary>
    public long MissedBytes => ReasonBytes.Values.Sum();
}

/// <summary>
/// 删除执行器接口：P4 只有状态机与 Noop 实现，P5 注入真正的回收站执行器。
/// </summary>
public interface ICleanupExecutor
{
    Task<CleanupResult> ExecuteAsync(
        CleanupManifest manifest,
        IProgress<ScanProgress>? progress,
        CancellationToken cancellationToken);
}

/// <summary>
/// P4 默认执行器：只统计，不碰文件。真实删除由 P5 的 RecycleBinCleanupExecutor 注入。
/// </summary>
public sealed class NoopCleanupExecutor : ICleanupExecutor
{
    public Task<CleanupResult> ExecuteAsync(
        CleanupManifest manifest,
        IProgress<ScanProgress>? progress,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new CleanupResult(0, manifest.DeleteCount, 0, 0));
    }
}
