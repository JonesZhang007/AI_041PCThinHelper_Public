using System.Diagnostics;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace PCThinHelper.Core.Startup;

/// <summary>
/// 开机启动项只读扫描：注册表 Run/RunOnce + 启动文件夹。
/// 不写注册表、不禁用、不删除。
/// </summary>
public sealed class StartupScanner
{
    private static readonly string[] RegistryPaths =
    {
        @"Software\Microsoft\Windows\CurrentVersion\Run",
        @"Software\Microsoft\Windows\CurrentVersion\RunOnce",
        @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run",
        @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\RunOnce"
    };

    [SupportedOSPlatform("windows")]
    public IReadOnlyList<StartupItem> Scan()
    {
        var items = new List<StartupItem>();
        if (!OperatingSystem.IsWindows())
        {
            return items;
        }

        ScanHive(Registry.CurrentUser, "HKCU", items);
        ScanHive(Registry.LocalMachine, "HKLM", items);

        ScanFolder(Environment.SpecialFolder.Startup, "用户启动文件夹", items);
        ScanFolder(Environment.SpecialFolder.CommonStartup, "公共启动文件夹", items);

        return items
            .GroupBy(i => i.Name.ToUpperInvariant() + "|" + i.Command.ToUpperInvariant())
            .Select(g => g.First())
            .OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    [SupportedOSPlatform("windows")]
    private static void ScanHive(RegistryKey hive, string label, ICollection<StartupItem> items)
    {
        foreach (var relative in RegistryPaths)
        {
            try
            {
                using var key = hive.OpenSubKey(relative);
                if (key is null)
                {
                    continue;
                }

                var source = $"{label}\\{relative}";
                foreach (var name in key.GetValueNames())
                {
                    if (key.GetValue(name) is not string command || string.IsNullOrWhiteSpace(command))
                    {
                        continue;
                    }

                    items.Add(ToItem(name, command, source));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                // 无权限的键直接跳过，保持只读且不崩溃。
            }
        }
    }

    private static void ScanFolder(
        Environment.SpecialFolder folder,
        string source,
        ICollection<StartupItem> items)
    {
        try
        {
            var path = Environment.GetFolderPath(folder);
            if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            {
                return;
            }

            foreach (var file in Directory.EnumerateFiles(path))
            {
                items.Add(ToItem(Path.GetFileName(file), file, source));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 启动文件夹不可读时跳过。
        }
    }

    private static StartupItem ToItem(string name, string command, string source)
    {
        var executable = ExtractExecutablePath(command);
        var exists = !string.IsNullOrWhiteSpace(executable) && File.Exists(executable);
        string? publisher = null;
        string? description = null;
        if (exists)
        {
            try
            {
                var info = FileVersionInfo.GetVersionInfo(executable!);
                publisher = info.CompanyName;
                description = info.FileDescription;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 版本信息读不到不影响列表展示。
            }
        }

        return new StartupItem(name, command, source, executable, publisher, description, exists);
    }

    /// <summary>从启动命令中提取可执行文件路径；供单元测试直接调用。</summary>
    public static string? ExtractExecutablePath(string command)
    {
        var text = command?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            return null;
        }

        if (text[0] == '"')
        {
            var end = text.IndexOf('"', 1);
            return end > 1 ? text[1..end] : null;
        }

        var separator = text.IndexOfAny(new[] { ' ', '\t' });
        var token = separator > 0 ? text[..separator] : text;
        return token.Length == 0 ? null : token;
    }
}
