using PCThinHelper.Core.Cleanup;
using PCThinHelper.Core.Scanning;
using Xunit;

namespace PCThinHelper.Tests;

public sealed class JunkScannerTests
{
    [Fact]
    public void BrowserCache_IsMediumRiskAndNotSelectedByDefault()
    {
        var path = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft", "Edge", "User Data", "Default", "Cache", "data_1");
        var scanner = new JunkScanner(new PathSafetyService(), browserCacheEnabled: true);

        var match = scanner.Match(path);

        Assert.NotNull(match);
        Assert.Equal("browser_cache", match!.Category);
        Assert.Equal("medium", match.Risk);
        Assert.False(match.DefaultSelected);
    }

    [Fact]
    public void BrowserCache_Disabled_ProducesNoMatch()
    {
        var path = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Google", "Chrome", "User Data", "Profile 1", "Code Cache", "abc");
        var scanner = new JunkScanner(new PathSafetyService(), browserCacheEnabled: false);

        Assert.Null(scanner.Match(path));
    }

    [Fact]
    public void UserTemp_IsLowRiskAndSelectedByDefault()
    {
        var path = Path.Combine(Path.GetTempPath(), "sample.tmp");
        var scanner = new JunkScanner(new PathSafetyService());

        var match = scanner.Match(path);

        Assert.NotNull(match);
        Assert.Equal("user_temp", match!.Category);
        Assert.Equal("low", match.Risk);
        Assert.True(match.DefaultSelected);
    }

    [Fact]
    public void PersonalDocument_IsNotJunk()
    {
        var path = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "important-report.docx");
        var scanner = new JunkScanner(new PathSafetyService());

        Assert.Null(scanner.Match(path));
    }

    [Fact]
    public void Apply_SetsCategoryRiskAndFlags()
    {
        var path = Path.Combine(Path.GetTempPath(), "sample.tmp");
        var scanner = new JunkScanner(new PathSafetyService());
        var entry = new FileEntry(path, 16, "file", "low", null, DateTimeOffset.UtcNow, "{}");

        var applied = scanner.Apply(entry);

        Assert.Equal("user_temp", applied.Category);
        Assert.Equal("low", applied.Risk);
        Assert.Contains("user_temp", applied.FlagsJson, StringComparison.OrdinalIgnoreCase);
    }
}
