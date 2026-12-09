using System.Text.RegularExpressions;

namespace PCThinHelper.Core.Cleanup;

/// <summary>
/// 路径安全判定：保护根 + 显式白名单叶子 + 重解析点拦截。
/// 白名单叶子优先于保护根（D-08），且必须用路径分隔符边界比较，避免 C:\WindowsEvil 前缀欺骗。
/// 用户数据目录（桌面/文档/AppData）在 IsProtected 中视为受保护，但系统关键根单独用
/// IsSystemProtected 判定，供重复/大文件分析使用，避免用户文件全部被误跳过。
/// </summary>
public sealed class PathSafetyService
{
    private readonly string[] _protectedRoots;
    private readonly string[] _systemRoots;
    private readonly string[] _allowlistedLeaves;
    private readonly Regex[] _allowedJunkPatterns;

    public PathSafetyService()
    {
        var windows = Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows";
        var programFiles = Environment.GetEnvironmentVariable("ProgramFiles") ?? @"C:\Program Files";
        var programFilesX86 = Environment.GetEnvironmentVariable("ProgramFiles(x86)") ?? @"C:\Program Files (x86)";
        var programData = Environment.GetEnvironmentVariable("ProgramData") ?? @"C:\ProgramData";

        var system = new[]
        {
            windows,
            programFiles,
            programFilesX86,
            programData
        };

        _systemRoots = system
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(Normalize)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var roots = new List<string>(system)
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
        };

        _protectedRoots = roots
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(Normalize)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        _allowlistedLeaves = new[]
        {
            Path.GetTempPath(),
            Path.Combine(windows, "Temp"),
            Path.Combine(windows, "SoftwareDistribution", "Download"),
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft", "Windows", "WER"),
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft", "Windows", "Logs")
        }
        .Where(p => !string.IsNullOrWhiteSpace(p))
        .Select(Normalize)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

        // 精确登记的叶子模式：浏览器缓存 / 缩略图 / 回收站。不使用宽泛的 User Data 根，
        // 避免 Cookie、历史记录、密码库等敏感文件被误判为可清理垃圾。
        _allowedJunkPatterns = new[]
        {
            @"(?:^|\\)(?:Microsoft\\Edge|Google\\Chrome)\\User Data\\(?:Default|Profile \d+)\\(?:Cache|Code Cache|GPUCache)(?:\\|$)",
            @"(?:^|\\)Microsoft\\Windows\\Explorer\\thumbcache_[^\\]*\.db$",
            @"(?:^|\\)[A-Za-z]:\\\$Recycle\.Bin(?:\\|$)"
        }
        .Select(p => new Regex(p, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
        .ToArray();
    }

    public string Normalize(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var full = Path.GetFullPath(path);
        return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    public bool IsAllowedJunkTarget(string fullPath)
    {
        var path = Normalize(fullPath);
        if (_allowlistedLeaves.Any(leaf => IsUnder(path, leaf)))
        {
            return true;
        }

        return _allowedJunkPatterns.Any(pattern => pattern.IsMatch(path));
    }

    public bool IsProtected(string fullPath)
    {
        var path = Normalize(fullPath);
        if (IsAllowedJunkTarget(path))
        {
            return false;
        }

        return _protectedRoots.Any(root => IsUnder(path, root));
    }

    /// <summary>
    /// 仅系统关键根（Windows / Program Files / ProgramData）。用于重复与大文件分析：
    /// 用户文档不应因「保护路径」而被排除在占用分析之外。
    /// </summary>
    public bool IsSystemProtected(string fullPath)
    {
        var path = Normalize(fullPath);
        if (IsAllowedJunkTarget(path))
        {
            return false;
        }

        return _systemRoots.Any(root => IsUnder(path, root));
    }

    public bool IsReparsePoint(string fullPath)
    {
        try
        {
            var attributes = File.GetAttributes(Normalize(fullPath));
            return attributes.HasFlag(FileAttributes.ReparsePoint);
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
    }

    private static bool IsUnder(string path, string root)
    {
        if (string.Equals(path, root, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var prefix = root.EndsWith(Path.DirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;

        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }
}
