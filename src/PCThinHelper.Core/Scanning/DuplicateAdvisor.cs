using System.Text.RegularExpressions;

namespace PCThinHelper.Core.Scanning;

/// <summary>
/// 重复文件的用途识别与“建议保留”打分。
/// 只做本地路径规则判断，不联网、不读取文件内容。
/// KeepScore 越高越适合作为保留项。
/// </summary>
public sealed record DuplicateAdvice(string Role, string Risk, string Advice, int KeepScore);

public static class DuplicateAdvisor
{
    private static readonly Regex AppVersion =
        new(@"app-(\d+(?:\.\d+){1,3})", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static DuplicateAdvice Classify(string? path)
    {
        var normalized = (path ?? string.Empty).Replace('/', '\\');
        var lower = normalized.ToLowerInvariant();

        if (lower.Contains("\\.android\\avd\\") && lower.Contains("snapshots"))
        {
            return new DuplicateAdvice(
                "AVD 快速启动快照",
                "high",
                "属于不同虚拟机的快照，删除会使对应 AVD 失去快速启动状态",
                10);
        }

        if (lower.Contains("\\node_modules\\"))
        {
            return new DuplicateAdvice(
                "依赖目录副本",
                "high",
                "项目依赖可能被引用，清理前请确认对应程序不再使用",
                20);
        }

        if (lower.Contains("\\upgrade\\"))
        {
            return new DuplicateAdvice(
                "应用升级目录",
                "medium",
                "升级残留，确认当前版本运行正常后再清理",
                30);
        }

        if (lower.Contains("updater\\"))
        {
            return new DuplicateAdvice(
                "更新器缓存",
                "medium",
                "可用于离线修复安装，可与下载原件二选一",
                40);
        }

        if (lower.Contains("\\downloads\\"))
        {
            return new DuplicateAdvice(
                "用户下载原件",
                "low",
                "用户主动下载的安装包，建议优先保留",
                100);
        }

        if (lower.Contains("\\program files") || lower.Contains("\\appdata\\local\\programs"))
        {
            return new DuplicateAdvice(
                "程序安装目录",
                "low",
                "程序主体文件，建议优先保留",
                90);
        }

        if (AppVersion.IsMatch(normalized))
        {
            return new DuplicateAdvice(
                "应用版本目录",
                "medium",
                "同程序的新旧版本共存，旧版残留建议单独确认",
                60);
        }

        return new DuplicateAdvice(
            "普通重复副本",
            "low",
            "内容完全一致，保留一份即可",
            70);
    }

    /// <summary>考虑路径角色与版本号，给出组内的建议保留项。</summary>
    public static string SuggestKeep(DuplicateGroup group)
    {
        var maxVersion = group.Files
            .Select(f => VersionOf(f.FullPath))
            .Where(v => v is not null)
            .DefaultIfEmpty()
            .Max();

        return group.Files
            .OrderByDescending(f =>
                Classify(f.FullPath).KeepScore +
                (maxVersion is not null && VersionOf(f.FullPath) == maxVersion ? 60 : 0))
            .ThenBy(f => f.FullPath.Length)
            .First()
            .FullPath;
    }

    private static Version? VersionOf(string path)
    {
        var match = AppVersion.Match(path.Replace('/', '\\'));
        return match.Success && Version.TryParse(match.Groups[1].Value, out var version)
            ? version
            : null;
    }
}
