namespace PCThinHelper.Tests;

/// <summary>
/// 所有测试只在系统临时目录操作，绝不触碰桌面/下载/文档等个人目录。
/// </summary>
public sealed class TempDirFixture : IDisposable
{
    public string Root { get; }

    public string DatabasePath => Path.Combine(Root, "pcthinhelper.db");

    public TempDirFixture()
    {
        Root = Path.Combine(Path.GetTempPath(), $"pcthinhelper_tests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(Root);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
        catch (IOException)
        {
            // 临时目录清理失败不影响测试结论。
        }
        catch (UnauthorizedAccessException)
        {
            // 同上。
        }
    }
}
