using PCThinHelper.Core.Cleanup;

namespace PCThinHelper.Core.Scanning;

/// <summary>
/// 给 FileEntry 叠加垃圾类别、风险等级与默认勾选标记。
/// 浏览器缓存按 TBD-5 中风险默认不勾选，且可通过开关整体关闭。
/// </summary>
public sealed class JunkScanner
{
    private readonly PathSafetyService _safety;
    private readonly bool _browserCacheEnabled;

    public JunkScanner(PathSafetyService safety, bool browserCacheEnabled = true)
    {
        _safety = safety;
        _browserCacheEnabled = browserCacheEnabled;
    }

    public JunkMatch? Match(string fullPath)
    {
        var normalized = _safety.Normalize(fullPath);
        if (!_safety.IsAllowedJunkTarget(normalized))
        {
            return null;
        }

        foreach (var category in JunkCategories.Default)
        {
            if (category.Id == "browser_cache" && !_browserCacheEnabled)
            {
                continue;
            }

            if (category.Matches(normalized))
            {
                return new JunkMatch(
                    category.Id,
                    category.Risk,
                    category.DefaultSelected,
                    category.DisplayName);
            }
        }

        return null;
    }

    public FileEntry Apply(FileEntry entry)
    {
        var match = Match(entry.FullPath);
        if (match is null)
        {
            return entry;
        }

        var flags = EntryFlags.Parse(entry.FlagsJson);
        flags.Junk = match.Category;
        flags.DefaultSelected = match.DefaultSelected;
        flags.Protected = _safety.IsProtected(entry.FullPath);

        return entry with
        {
            Category = match.Category,
            Risk = match.Risk,
            FlagsJson = flags.ToJson()
        };
    }
}
