using PCThinHelper.Core;
using PCThinHelper.Core.Configuration;
using PCThinHelper.Core.Startup;
using Xunit;

namespace PCThinHelper.Tests;

public sealed class CoreBasicsTests
{
    [Theory]
    [InlineData(ErrorCodes.ScanAccess, "没有权限")]
    [InlineData(ErrorCodes.ScanReparse, "链接")]
    [InlineData(ErrorCodes.CleanRecycle, "回收站")]
    [InlineData(ErrorCodes.CleanConfirm, "确认流程已失效")]
    public void ErrorCodes_DescribeKnownCodes(string code, string expectedFragment)
    {
        Assert.Contains(expectedFragment, ErrorCodes.Describe(code));
    }

    [Fact]
    public void ErrorCodes_DescribeUnknownCode_FallsBack()
    {
        Assert.Contains("未知错误", ErrorCodes.Describe("E-UNKNOWN"));
        Assert.Contains("未知错误", ErrorCodes.Describe(null));
    }

    [Fact]
    public void AppPaths_UsesLocalAppDataUnderAppFolder()
    {
        Assert.EndsWith("PCThinHelper", AppPaths.Root);
        Assert.Equal(Path.Combine(AppPaths.Root, "pcthinhelper.db"), AppPaths.DatabasePath);
        Assert.Equal(Path.Combine(AppPaths.Root, "logs"), AppPaths.LogsDirectory);
    }

    [Theory]
    [InlineData(@"""C:\Program Files\Tool\app.exe"" --minimized", @"C:\Program Files\Tool\app.exe")]
    [InlineData(@"C:\Tools\app.exe -a -b", @"C:\Tools\app.exe")]
    [InlineData(@"C:\Tools\app.exe", @"C:\Tools\app.exe")]
    [InlineData("", null)]
    public void StartupScanner_ExtractsExecutablePath(string command, string? expected)
    {
        Assert.Equal(expected, StartupScanner.ExtractExecutablePath(command));
    }

    [Fact]
    public void ErrorCodes_UserMessage_ReplacesRawCodes()
    {
        var message = ErrorCodes.UserMessage(
            new InvalidOperationException($"{ErrorCodes.CleanConfirm}：当前状态 Cancelled 不能做第一次确认。"));

        Assert.DoesNotContain("E-CLEAN", message);
        Assert.DoesNotContain("Cancelled", message);
        Assert.Contains("确认流程已失效", message);
    }
}
