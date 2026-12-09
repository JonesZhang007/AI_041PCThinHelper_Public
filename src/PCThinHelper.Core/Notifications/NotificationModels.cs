using PCThinHelper.Core.Scanning;

namespace PCThinHelper.Core.Notifications;

/// <summary>
/// 提醒卡点击后的唯一动作：导航。Core 层不引用 WPF，也不提供任何删除入口。
/// </summary>
public enum NotificationTarget
{
    DashboardJunk,
    DuplicateView,
    LargeItemsView
}

public sealed record DiskUsageInfo(string DriveRoot, long TotalBytes, long UsedBytes)
{
    public double UsedPercent => TotalBytes <= 0
        ? 0
        : Math.Round(UsedBytes * 100.0 / TotalBytes, 1, MidpointRounding.AwayFromZero);
}

public interface IDiskUsageProvider
{
    DiskUsageInfo? GetFor(string path);
}

public sealed class SystemDiskUsageProvider : IDiskUsageProvider
{
    public DiskUsageInfo? GetFor(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            var root = Path.GetPathRoot(full);
            if (string.IsNullOrWhiteSpace(root))
            {
                return null;
            }

            var drive = new DriveInfo(root);
            if (!drive.IsReady)
            {
                return null;
            }

            return new DiskUsageInfo(
                root,
                drive.TotalSize,
                Math.Max(0, drive.TotalSize - drive.AvailableFreeSpace));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}

public sealed class NotificationCard
{
    public string Category { get; init; } = string.Empty;

    public string Title { get; init; } = string.Empty;

    public string Message { get; init; } = string.Empty;

    /// <summary>red / orange，UI 据此设置强调色；大文件固定 orange 以免误认为可清理项。</summary>
    public string Accent { get; init; } = "orange";

    public NotificationTarget Target { get; init; }

    public string PrimaryButtonText { get; init; } = string.Empty;

    public bool ShownToday { get; set; }

    public bool Suppressed { get; set; }

    public bool Dismissed { get; set; }
}

public sealed record NotificationContext(
    IReadOnlyCollection<string> ScanRoots,
    IReadOnlyList<FileEntry> Junk,
    IReadOnlyList<DuplicateGroup> Duplicates,
    IReadOnlyList<LargeItem> LargeFiles,
    IReadOnlyList<LargeItem> LargeFolders)
{
    public static NotificationContext From(ScanResult result) => new(
        result.Roots,
        result.Junk,
        result.Duplicates,
        result.LargeFiles,
        result.LargeFolders);
}

/// <summary>
/// Cards 为全部命中项（首页提示条展示全部）；Popups 为本次最多 2 张弹窗。
/// </summary>
public sealed class NotificationPlan
{
    public NotificationPlan(
        IReadOnlyList<NotificationCard> cards,
        IReadOnlyList<NotificationCard> popups)
    {
        Cards = cards;
        Popups = popups;
    }

    public IReadOnlyList<NotificationCard> Cards { get; }

    public IReadOnlyList<NotificationCard> Popups { get; }

    public IReadOnlyList<NotificationCard> Banners => Cards;
}
