namespace PCThinHelper.Core.Startup;

/// <summary>开机启动项只读快照。不提供禁用 / 删除入口。</summary>
public sealed record StartupItem(
    string Name,
    string Command,
    string Source,
    string? ExecutablePath,
    string? Publisher,
    string? Description,
    bool Exists)
{
    public string CommandPreview => string.IsNullOrWhiteSpace(Command) ? "（空）" : Command;

    public string PathPreview => string.IsNullOrWhiteSpace(ExecutablePath) ? "（无法解析可执行文件路径）" : ExecutablePath;

    public string ExistsText => Exists ? "文件存在" : "文件不存在，可能残留";
}
