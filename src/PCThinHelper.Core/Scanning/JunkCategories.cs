using System.Text.RegularExpressions;
using PCThinHelper.Core.Cleanup;

namespace PCThinHelper.Core.Scanning;

/// <summary>
/// 垃圾文件分类注册表（8 类，对应 TechDesign §5.3）。
/// 每项只登记明确的叶子目录或文件模式，避免把用户数据目录整体标成垃圾。
/// </summary>
public sealed record JunkCategory(
    string Id,
    string DisplayName,
    string Risk,
    bool DefaultSelected,
    Func<string, bool> Matches);

public static class JunkCategories
{
    public static IReadOnlyList<JunkCategory> Default { get; } = Build();

    private static IReadOnlyList<JunkCategory> Build()
    {
        var windows = Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows";
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var userTemp = Path.GetTempPath();
        var systemTemp = Path.Combine(windows, "Temp");
        var updateResidue = Path.Combine(windows, "SoftwareDistribution", "Download");
        var wer = Path.Combine(localAppData, "Microsoft", "Windows", "WER");
        var logs = Path.Combine(localAppData, "Microsoft", "Windows", "Logs");

        var browserCache = new Regex(
            @"(?:^|\\)(?:Microsoft\\Edge|Google\\Chrome)\\User Data\\(?:Default|Profile \d+)\\(?:Cache|Code Cache|GPUCache)(?:\\|$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var thumbnails = new Regex(
            @"(?:^|\\)Microsoft\\Windows\\Explorer\\thumbcache_[^\\]*\.db$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var recycleBin = new Regex(
            @"(?:^|\\)[A-Za-z]:\\\$Recycle\.Bin(?:\\|$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        return new[]
        {
            new JunkCategory("recycle_bin", "回收站", "high", false, p => recycleBin.IsMatch(p)),
            new JunkCategory("browser_cache", "浏览器缓存（Edge/Chrome）", "medium", false, p => browserCache.IsMatch(p)),
            new JunkCategory("thumbnail_cache", "缩略图缓存", "low", true, p => thumbnails.IsMatch(p)),
            new JunkCategory("error_reports", "错误报告", "medium", false, p => IsUnder(p, wer)),
            new JunkCategory("logs", "日志", "medium", false, p => IsUnder(p, logs)),
            new JunkCategory("system_temp", "系统临时文件", "medium", false, p => IsUnder(p, systemTemp)),
            new JunkCategory("update_residue", "更新残留", "medium", false, p => IsUnder(p, updateResidue)),
            new JunkCategory("user_temp", "用户临时文件", "low", true, p => IsUnder(p, userTemp))
        };
    }

    private static bool IsUnder(string path, string root)
    {
        if (string.IsNullOrWhiteSpace(root))
        {
            return false;
        }

        var full = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(path, full, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var prefix = full.EndsWith(Path.DirectorySeparatorChar)
            ? full
            : full + Path.DirectorySeparatorChar;

        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }
}
