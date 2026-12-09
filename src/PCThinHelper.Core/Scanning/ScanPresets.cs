namespace PCThinHelper.Core.Scanning;

/// <summary>扫描范围预设：决定扫描哪些根目录，以及哪些目录名整枝跳过。</summary>
public sealed record ScanPreset(
    string Id,
    string DisplayName,
    string Description,
    IReadOnlyList<string> Roots,
    IReadOnlyList<string> SkipDirectoryNames);

public static class ScanPresets
{
    public const string GarbageOnlyId = "garbage";
    public const string QuickId = "quick";
    public const string FullId = "full";

    /// <summary>开发依赖 / 版本库 / 构建产物：文件数量巨大且不属于用户要清理的垃圾。</summary>
    private static readonly string[] DevDirectoryNames =
    {
        ".git", ".svn", ".hg", "node_modules", ".nuget", ".gradle", ".m2",
        "__pycache__", ".venv", "venv", "env", ".idea", ".vs", ".vscode",
        "obj", "bin", "dist", "build", "target", ".next", ".yarn", ".pnpm-store",
        "packages", "DerivedDataCache"
    };

    public static ScanPreset GarbageOnly { get; } = BuildGarbageOnly();

    public static ScanPreset Quick { get; } = BuildQuick();

    public static ScanPreset Full { get; } = BuildFull();

    /// <summary>按速度从快到慢排列，UI 下拉框顺序与之一致。</summary>
    public static IReadOnlyList<ScanPreset> All { get; } = new[] { GarbageOnly, Quick, Full };

    public static ScanPreset Find(string? id) =>
        string.Equals(id, FullId, StringComparison.OrdinalIgnoreCase) ? Full
        : string.Equals(id, QuickId, StringComparison.OrdinalIgnoreCase) ? Quick
        : GarbageOnly;

    /// <summary>只含 JunkCategories 明确登记的垃圾根目录，不含下载/桌面。</summary>
    private static string[] JunkRoots()
    {
        var windows = Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows";
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        return new[]
        {
            Path.GetTempPath(),
            Path.Combine(windows, "Temp"),
            Path.Combine(windows, "SoftwareDistribution", "Download"),
            Path.Combine(localAppData, "Microsoft", "Windows", "WER"),
            Path.Combine(localAppData, "Microsoft", "Windows", "Logs"),
            Path.Combine(localAppData, "Microsoft", "Windows", "Explorer"),
            Path.Combine(localAppData, "Microsoft", "Edge", "User Data"),
            Path.Combine(localAppData, "Google", "Chrome", "User Data")
        }
        .Where(d => !string.IsNullOrWhiteSpace(d) && Directory.Exists(d))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();
    }

    private static ScanPreset BuildGarbageOnly() => new(
        GarbageOnlyId,
        "仅垃圾清理",
        "只扫临时文件、更新残留、错误报告与浏览器缓存；不做哈希和重复检测，最快。",
        JunkRoots(),
        DevDirectoryNames);

    private static ScanPreset BuildQuick()
    {
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var roots = JunkRoots().ToList();
        roots.Add(Path.Combine(userProfile, "Downloads"));
        roots.Add(Path.Combine(userProfile, "Desktop"));

        return new ScanPreset(
            QuickId,
            "快速扫描",
            "垃圾目录 + 下载/桌面，并检测重复文件和大文件。首次使用推荐。",
            roots.Where(d => !string.IsNullOrWhiteSpace(d) && Directory.Exists(d)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            DevDirectoryNames);
    }

    private static ScanPreset BuildFull()
    {
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return new ScanPreset(
            FullId,
            "完整扫描",
            "扫描整个用户目录，包含所有子目录。文件多时耗时较长。",
            string.IsNullOrWhiteSpace(userProfile) ? Array.Empty<string>() : new[] { userProfile },
            Array.Empty<string>());
    }
}
