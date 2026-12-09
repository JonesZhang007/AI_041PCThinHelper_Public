namespace PCThinHelper.Core.Configuration;

/// <summary>
/// 本机数据目录约定。所有路径都在 LocalAppData 下，不写安装目录。
/// </summary>
public static class AppPaths
{
    public const string AppFolderName = "PCThinHelper";

    public static string Root { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        AppFolderName);

    public static string DatabasePath => Path.Combine(Root, "pcthinhelper.db");

    public static string LogsDirectory => Path.Combine(Root, "logs");

    public static string DefaultSettingsFile => Path.Combine(AppContext.BaseDirectory, "appsettings.json");

    public static void EnsureDirectories()
    {
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(LogsDirectory);
    }
}
