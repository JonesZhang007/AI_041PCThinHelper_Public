namespace PCThinHelper.Core.RecycleBin;

/// <summary>当前用户回收站的只读统计。SizeEstimated 表示体积只抽样统计了部分 $I 元数据。</summary>
public sealed record RecycleBinStats(long Bytes, long ItemCount, bool SizeEstimated = false);

/// <summary>回收站清空进度。TotalItems 为 0 表示总数未知。</summary>
public sealed record RecycleBinEmptyProgress(int DeletedItems, int TotalItems);

/// <summary>回收站清空结果。FreedBytes 来自已删除项的 $I 元数据，无需再次全量统计。</summary>
public sealed record RecycleBinEmptyResult(int DeletedItems, long FreedBytes, int FailureCount);

/// <summary>回收站查询与清空入口。测试可注入假实现，避免真的清空回收站。</summary>
public interface IRecycleBinService
{
    RecycleBinStats Query();

    void Empty();

    /// <summary>
    /// 低冲击清空：每处理一小批就让出线程，可随时取消，并回报进度。
    /// 默认实现兼容简单测试桩；真实实现会做节流与取消检查。
    /// </summary>
    RecycleBinEmptyResult EmptyBatch(
        int maxItems,
        IProgress<RecycleBinEmptyProgress>? progress,
        CancellationToken cancellationToken)
    {
        Empty();
        return new RecycleBinEmptyResult(0, 0, 0);
    }
}
