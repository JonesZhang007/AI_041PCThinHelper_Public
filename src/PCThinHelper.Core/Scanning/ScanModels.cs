using System.Text.Json;

namespace PCThinHelper.Core.Scanning;

/// <summary>
/// 扫描结果的最小文件条目。分类、哈希、重叠标记由 P2 的扫描器补充。
/// </summary>
public sealed record FileEntry(
    string FullPath,
    long Bytes,
    string Category,
    string Risk,
    string? Sha256,
    DateTimeOffset ModifiedUtc,
    string FlagsJson);

/// <summary>
/// 垃圾分类匹配结果。
/// </summary>
public sealed record JunkMatch(string Category, string Risk, bool DefaultSelected, string Reason);

/// <summary>
/// 重复文件组：组内全部路径可见，KeepPath 为默认保留项。
/// </summary>
public sealed record DuplicateGroup(string Key, IReadOnlyList<FileEntry> Files, string KeepPath);

/// <summary>
/// 大文件 / 大目录条目。三种占比始终同时保存，切换分母不重扫。
/// </summary>
public sealed record LargeItem(
    string FullPath,
    string Kind,
    long Bytes,
    double? RatioDisk,
    double? RatioScope,
    double? RatioParent,
    int FileCount,
    int DirCount,
    string OverlapJson)
{
    /// <param name="denominator">disk_used / scope / parent</param>
    public double? GetRatio(string denominator) => denominator?.ToLowerInvariant() switch
    {
        "scope" => RatioScope,
        "parent" => RatioParent,
        _ => RatioDisk
    };

    public string RatioText(string denominator)
    {
        var ratio = GetRatio(denominator);
        return ratio is null ? "—" : $"{ratio.Value:F1}%";
    }
}

public sealed record ScanOptions(
    IReadOnlyCollection<string> Roots,
    IReadOnlyCollection<string> Excludes,
    long DuplicateMinBytes,
    long LargeFileBytes,
    long LargeFolderBytes,
    double LargeFolderDiskPercent)
{
    /// <summary>整枝跳过的目录名（如 .git / node_modules）。空表示不跳过。</summary>
    public IReadOnlyCollection<string> SkipDirectoryNames { get; init; } = Array.Empty<string>();

    /// <summary>
    /// 仅垃圾清理：跳过重复文件哈希与大文件分析，只保留垃圾分类。
    /// 这是最快的一档——哈希是首次扫描的主要耗时来源。
    /// </summary>
    public bool JunkOnly { get; init; }
}

/// <summary>
/// 进度快照。Done/Total 是可选的绝对进度（已处理项数 / 总项数），供清理等
/// "项数极多、百分比取整后长期为 0" 的场景显示真实进展，避免用户误判为卡死。
/// 可选参数保证既有扫描调用点无需改动。
/// </summary>
public sealed record ScanProgress(
    string Stage,
    int Percent,
    string? CurrentPath,
    int Done = 0,
    int Total = 0);

public sealed record ScanResult(
    string TaskId,
    string Status,
    IReadOnlyList<FileEntry> Files,
    long UniqueBytes,
    IReadOnlyList<string> SkippedPaths,
    int FileCount)
{
    public IReadOnlyCollection<string> Roots { get; init; } = Array.Empty<string>();

    public IReadOnlyList<FileEntry> Junk { get; init; } = Array.Empty<FileEntry>();

    public IReadOnlyList<DuplicateGroup> Duplicates { get; init; } = Array.Empty<DuplicateGroup>();

    public IReadOnlyList<LargeItem> LargeFiles { get; init; } = Array.Empty<LargeItem>();

    public IReadOnlyList<LargeItem> LargeFolders { get; init; } = Array.Empty<LargeItem>();

    /// <summary>扫描过程中已构建的目录树，UI 直接复用，避免重建一次。</summary>
    public DirectoryTree? Tree { get; init; }
}

/// <summary>
/// flags_json 的强类型表示：垃圾 / 重复 / 大文件 / 保护路径等重叠标记。
/// </summary>
public sealed class EntryFlags
{
    public string? Junk { get; set; }

    public bool DefaultSelected { get; set; }

    public bool Duplicate { get; set; }

    public string? DuplicateKey { get; set; }

    public bool LargeFile { get; set; }

    public bool LargeFolder { get; set; }

    public bool Protected { get; set; }

    public static EntryFlags Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || json == "{}")
        {
            return new EntryFlags();
        }

        try
        {
            return JsonSerializer.Deserialize<EntryFlags>(json) ?? new EntryFlags();
        }
        catch (JsonException)
        {
            return new EntryFlags();
        }
    }

    public string ToJson() => JsonSerializer.Serialize(this);
}
