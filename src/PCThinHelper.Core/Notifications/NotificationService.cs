using System.Globalization;
using PCThinHelper.Core.Configuration;
using PCThinHelper.Core.Data;

namespace PCThinHelper.Core.Notifications;

/// <summary>
/// 提醒判定与治理：三类独立抑制、当日一次、一轮最多 2 张弹窗，
/// 所有命中项都进入首页提示条；点击只返回导航目标，绝不执行删除。
/// </summary>
public sealed class NotificationService
{
    public const int MaxPopupsPerScan = 2;

    private static readonly string[] Categories = { "disk", "large_item", "duplicate" };

    private readonly SqliteStore _store;
    private readonly SettingsService _settings;
    private readonly IDiskUsageProvider _diskProvider;
    private readonly Func<DateOnly> _today;

    public NotificationService(
        SqliteStore store,
        SettingsService settings,
        IDiskUsageProvider? diskProvider = null,
        Func<DateOnly>? todayProvider = null)
    {
        _store = store;
        _settings = settings;
        _diskProvider = diskProvider ?? new SystemDiskUsageProvider();
        _today = todayProvider ?? (() => DateOnly.FromDateTime(DateTime.Now));
    }

    public static NotificationTarget ResolveTarget(string category) => category switch
    {
        "disk" => NotificationTarget.DashboardJunk,
        "duplicate" => NotificationTarget.DuplicateView,
        "large_item" => NotificationTarget.LargeItemsView,
        _ => throw new ArgumentException($"未知提醒类别：{category}", nameof(category))
    };

    public static string SettingKey(string category)
    {
        EnsureCategory(category);
        return $"notify_{category}_suppressed";
    }

    public async Task<NotificationPlan> EvaluateAsync(
        NotificationContext context,
        CancellationToken cancellationToken)
    {
        var candidates = new List<NotificationCard>();
        var disk = BuildDiskCard(context);
        if (disk is not null)
        {
            candidates.Add(disk);
        }

        var large = BuildLargeItemCard(context);
        if (large is not null)
        {
            candidates.Add(large);
        }

        var duplicate = BuildDuplicateCard(context);
        if (duplicate is not null)
        {
            candidates.Add(duplicate);
        }

        var shownDate = _today().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var popups = new List<NotificationCard>();
        foreach (var card in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();

            card.Suppressed = await IsSuppressedAsync(card.Category).ConfigureAwait(false);
            card.ShownToday = await HasShownTodayAsync(card.Category, shownDate).ConfigureAwait(false);

            if (card.Suppressed || card.ShownToday)
            {
                continue;
            }

            // 命中即记当日，避免「超出弹窗上限的类别」在下一轮扫描补弹；
            // 它仍保留在首页提示条中，信息不丢失。
            await MarkShownAsync(card.Category, shownDate).ConfigureAwait(false);
            if (popups.Count < MaxPopupsPerScan)
            {
                popups.Add(card);
            }
        }

        return new NotificationPlan(candidates, popups);
    }

    public Task<bool> IsSuppressedAsync(string category)
    {
        EnsureCategory(category);
        return Task.FromResult(_settings.GetBool(SettingKey(category), fallback: false));
    }

    public async Task SuppressAsync(string category, CancellationToken cancellationToken = default)
    {
        EnsureCategory(category);
        cancellationToken.ThrowIfCancellationRequested();
        await _settings.SetAsync(SettingKey(category), "true").ConfigureAwait(false);

        using var connection = _store.CreateConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO notifications(category, shown_date, suppressed)
            VALUES ($category, $date, 1)
            ON CONFLICT(category, shown_date) DO UPDATE SET suppressed = 1;
            """;
        command.Parameters.AddWithValue("$category", category);
        command.Parameters.AddWithValue("$date", TodayText());
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task ResetSuppressionAsync(string category, CancellationToken cancellationToken = default)
    {
        EnsureCategory(category);
        cancellationToken.ThrowIfCancellationRequested();
        await _settings.SetAsync(SettingKey(category), "false").ConfigureAwait(false);

        using var connection = _store.CreateConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM notifications WHERE category = $category;";
        command.Parameters.AddWithValue("$category", category);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task ResetAllAsync(CancellationToken cancellationToken = default)
    {
        foreach (var category in Categories)
        {
            await ResetSuppressionAsync(category, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// X / Esc 只关闭当前卡，不写任何抑制标记，也不影响其他类别。
    /// </summary>
    public void Dismiss(NotificationCard card) => card.Dismissed = true;

    private NotificationCard? BuildDiskCard(NotificationContext context)
    {
        var root = context.ScanRoots.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p));
        if (root is null)
        {
            return null;
        }

        var usage = _diskProvider.GetFor(root);
        if (usage is null)
        {
            return null;
        }

        var threshold = _settings.GetDouble("disk_used_alert_percent", 90);
        if (usage.UsedPercent < threshold)
        {
            return null;
        }

        var driveLetter = string.IsNullOrWhiteSpace(usage.DriveRoot)
            ? "磁盘"
            : usage.DriveRoot.Substring(0, 1).ToUpperInvariant();

        return new NotificationCard
        {
            Category = "disk",
            Title = $"{driveLetter} 盘已用 {Math.Round(usage.UsedPercent, 0):0}%",
            Message = "存储空间紧张，建议清理临时文件与浏览器缓存。",
            Accent = "orange",
            Target = NotificationTarget.DashboardJunk,
            PrimaryButtonText = "释放C盘空间 →"
        };
    }

    private NotificationCard? BuildDuplicateCard(NotificationContext context)
    {
        if (context.Duplicates.Count == 0)
        {
            return null;
        }

        var reclaim = context.Duplicates.Sum(group =>
            group.Files
                .Where(file => !string.Equals(file.FullPath, group.KeepPath, StringComparison.OrdinalIgnoreCase))
                .Sum(file => file.Bytes));
        var threshold = _settings.GetLong("duplicate_alert_bytes", 1024L * 1024 * 1024);
        if (reclaim < threshold)
        {
            return null;
        }

        return new NotificationCard
        {
            Category = "duplicate",
            Title = $"检测到 {FormatSize(reclaim)} 重复文件",
            Message = $"共 {context.Duplicates.Count} 组，点击后逐条复核完整路径，不会直接删除。",
            Accent = "red",
            Target = NotificationTarget.DuplicateView,
            PrimaryButtonText = "立即清理"
        };
    }

    private NotificationCard? BuildLargeItemCard(NotificationContext context)
    {
        var items = context.LargeFiles
            .Concat(context.LargeFolders)
            .OrderByDescending(item => item.Bytes)
            .ToArray();
        if (items.Length == 0)
        {
            return null;
        }

        var top = items[0];
        var denominator = _settings.GetString("ratio_denominator", "disk_used");
        var ratio = top.GetRatio(denominator);
        var ratioText = ratio is null
            ? "占比 —"
            : $"占{denominator switch { "scope" => "扫描范围", "parent" => "父目录", _ => "盘" }} {ratio.Value:0.0}%";
        var kindText = top.Kind == "folder" ? "超大文件夹" : "超大文件";

        return new NotificationCard
        {
            Category = "large_item",
            Title = $"发现 {FormatSize(top.Bytes)} {kindText}，{ratioText}",
            Message = $"共命中 {items.Length} 项；仅提示占用，不代表建议删除。",
            Accent = "orange",
            Target = NotificationTarget.LargeItemsView,
            PrimaryButtonText = "查看占用详情 →"
        };
    }

    private async Task<bool> HasShownTodayAsync(string category, string shownDate)
    {
        using var connection = _store.CreateConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COUNT(*) FROM notifications
            WHERE category = $category AND shown_date = $date;
            """;
        command.Parameters.AddWithValue("$category", category);
        command.Parameters.AddWithValue("$date", shownDate);
        return Convert.ToInt32(await command.ExecuteScalarAsync().ConfigureAwait(false)) > 0;
    }

    private async Task MarkShownAsync(string category, string shownDate)
    {
        using var connection = _store.CreateConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT OR IGNORE INTO notifications(category, shown_date, suppressed)
            VALUES ($category, $date, 0);
            """;
        command.Parameters.AddWithValue("$category", category);
        command.Parameters.AddWithValue("$date", shownDate);
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    private string TodayText() => _today().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static void EnsureCategory(string category)
    {
        if (!Categories.Contains(category, StringComparer.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"未知提醒类别：{category}", nameof(category));
        }
    }

    private static string FormatSize(long bytes)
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
}
