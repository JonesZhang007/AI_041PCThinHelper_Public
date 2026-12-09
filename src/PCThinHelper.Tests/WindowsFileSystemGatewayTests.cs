using PCThinHelper.Core.Cleanup;
using Xunit;

namespace PCThinHelper.Tests;

/// <summary>
/// 验证无 UI 的回收站网关：占用文件必须返回错误而不是弹模态框。
/// </summary>
public sealed class WindowsFileSystemGatewayTests
{
    [Fact]
    public void SendToRecycleBin_普通文件_原路径消失()
    {
        using var fixture = new TempDirFixture();
        var file = Path.Combine(fixture.Root, "recycle-me.txt");
        File.WriteAllText(file, "unit test");

        new WindowsFileSystemGateway().SendToRecycleBin(file, isDirectory: false);

        Assert.False(File.Exists(file));
    }

    [Fact]
    public void SendToRecycleBin_被占用文件_抛出IOException且文件保留()
    {
        using var fixture = new TempDirFixture();
        var file = Path.Combine(fixture.Root, "locked-by-process.tmp");
        File.WriteAllText(file, new string('x', 4096));

        using var handle = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var exception = Assert.Throws<IOException>(() =>
            new WindowsFileSystemGateway().SendToRecycleBin(file, isDirectory: false));

        Assert.Contains("回收站操作失败", exception.Message);
        Assert.True(File.Exists(file));
    }
}
