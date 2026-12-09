using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using PCThinHelper.Core.Monitoring;

namespace PCThinHelper.Core.Startup;

public enum StartupToggleOutcome
{
    /// <summary>已禁用（备份已保存，可恢复）。</summary>
    Disabled,

    /// <summary>已恢复原状。</summary>
    Restored,

    /// <summary>命中保护策略，未改动。</summary>
    Blocked,

    /// <summary>操作失败（权限不足、源已消失等）。</summary>
    Failed
}

/// <summary>一次禁用/恢复的结果。<paramref name="BackupId"/> 用于后续恢复。</summary>
public sealed record StartupToggleResult(
    StartupToggleOutcome Outcome,
    string Message,
    string? BackupId = null);

/// <summary>可回滚的开机项备份。</summary>
public sealed record StartupBackup(
    string Id,
    string Name,
    string Source,
    string Command,
    string? ExecutablePath,
    string Kind,
    string? RegistryHive,
    string? RegistrySubKey,
    string? RegistryValueName,
    string? RegistryValueKind,
    string? FolderFilePath,
    DateTimeOffset DisabledAt)
{
    public string CommandPreview => string.IsNullOrWhiteSpace(Command) ? "（空）" : Command;

    public string PathPreview => string.IsNullOrWhiteSpace(ExecutablePath) ? "（无法解析可执行文件路径）" : ExecutablePath!;

    public string DisabledText => DisabledAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
}

/// <summary>
/// 开机项禁用与恢复。只动 HKCU Run / HKCU RunOnce 与用户启动文件夹；
/// HKLM、公共启动文件夹、系统目录程序、关键进程一律拒绝。
/// 每次禁用先写完整备份，恢复时按备份原样写回，可跨会话保留。
/// </summary>
public class StartupToggleService
{
    private const string RegistryPrefix = "HKCU\\";
    private const string UserFolderSource = "用户启动文件夹";
    private const string DisabledSuffix = ".pcth-disabled";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    /// <summary>判定某项是否允许禁用。UI 据此禁用按钮并说明原因。</summary>
    public virtual ProtectionVerdict CanDisable(StartupItem item)
    {
        if (item is null)
        {
            return ProtectionVerdict.Block("开机项不存在。");
        }

        if (!OperatingSystem.IsWindows())
        {
            return ProtectionVerdict.Block("当前不是 Windows 系统，不支持修改开机项。");
        }

        if (!item.Source.StartsWith(RegistryPrefix, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(item.Source, UserFolderSource, StringComparison.Ordinal))
        {
            return ProtectionVerdict.Block("该项位于系统级位置（HKLM 或公共启动文件夹），影响所有用户，本程序不修改；请在系统设置中手动处理。");
        }

        if (CriticalProcessNames.Contains(item.Name) || CriticalProcessNames.Contains(item.ExecutablePath))
        {
            return ProtectionVerdict.Block("该项属于 Windows 关键组件，禁止禁用。");
        }

        if (IsUnderWindowsDirectory(item.ExecutablePath))
        {
            return ProtectionVerdict.Block("该项程序位于 Windows 系统目录，禁止禁用。");
        }

                var subKey = ParseRegistrySource(item.Source);
                if (subKey is not null && string.Equals(subKey, @"Software\Microsoft\Windows\CurrentVersion\RunOnce", StringComparison.OrdinalIgnoreCase))
                {
                    return ProtectionVerdict.Block("RunOnce 是一次性启动项，禁用可能导致程序安装/更新未完成，已跳过。");
                }

        return ProtectionVerdict.Allow();
    }

    /// <summary>禁用开机项：先备份原值，再删除注册表值或重命名启动文件夹快捷方式。</summary>
    [SupportedOSPlatform("windows")]
    public virtual StartupToggleResult Disable(StartupItem item)
    {
        var verdict = CanDisable(item);
        if (!verdict.Allowed)
        {
            return new StartupToggleResult(StartupToggleOutcome.Blocked, verdict.Reason);
        }

        var id = MakeId(item.Source, item.Name, item.Command);
        var subKey = ParseRegistrySource(item.Source);

        try
        {
            if (subKey is not null)
            {
                using var root = Registry.CurrentUser.OpenSubKey(subKey, writable: true);
                if (root is null)
                {
                    return new StartupToggleResult(StartupToggleOutcome.Failed, "无法以写入方式打开注册表项，可能权限不足。");
                }

                var existing = root.GetValue(item.Name);
                if (existing is not string original || string.IsNullOrWhiteSpace(original))
                {
                    return new StartupToggleResult(StartupToggleOutcome.Failed, "启动项已不存在或格式异常，未做改动。");
                }

                var kind = root.GetValueKind(item.Name).ToString();
                root.DeleteValue(item.Name, throwOnMissingValue: false);

                var backup = new StartupBackup(
                    id, item.Name, item.Source, original, item.ExecutablePath,
                    "registry", "HKCU", subKey, item.Name, kind, null,
                    DateTimeOffset.UtcNow);
                return new StartupToggleResult(
                    StartupToggleOutcome.Disabled,
                    $"已禁用「{item.Name}」，原启动命令已备份，可随时恢复。",
                    id);
            }

            if (string.Equals(item.Source, UserFolderSource, StringComparison.Ordinal))
            {
                var file = item.ExecutablePath;
                if (string.IsNullOrWhiteSpace(file) || !File.Exists(file))
                {
                    return new StartupToggleResult(StartupToggleOutcome.Failed, "启动文件夹中的文件已不存在，未做改动。");
                }

                if (file.EndsWith(DisabledSuffix, StringComparison.OrdinalIgnoreCase))
                {
                    return new StartupToggleResult(StartupToggleOutcome.Failed, "该项已被禁用。");
                }

                var renamed = file + DisabledSuffix;
                if (File.Exists(renamed))
                {
                    return new StartupToggleResult(StartupToggleOutcome.Failed, "备份文件已存在，为避免覆盖未做改动。");
                }

                File.Move(file, renamed);
                var backup = new StartupBackup(
                    id, item.Name, item.Source, item.Command, item.ExecutablePath,
                    "folder", null, null, null, null, file, DateTimeOffset.UtcNow);
                return new StartupToggleResult(
                    StartupToggleOutcome.Disabled,
                    $"已把「{item.Name}」移出启动文件夹，可随时恢复。",
                    id);
            }

            return new StartupToggleResult(StartupToggleOutcome.Failed, "不支持的启动项来源，未做改动。");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return new StartupToggleResult(StartupToggleOutcome.Failed, $"禁用失败：{ex.Message}");
        }
    }

    /// <summary>按备份恢复开机项。备份必须与当前 Id 匹配，且目标尚不存在，避免覆盖别人的设置。</summary>
    [SupportedOSPlatform("windows")]
    public virtual StartupToggleResult Restore(StartupBackup backup)
    {
        if (backup is null)
        {
            return new StartupToggleResult(StartupToggleOutcome.Failed, "备份不存在。");
        }

        try
        {
            if (string.Equals(backup.Kind, "registry", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(backup.RegistrySubKey) || string.IsNullOrWhiteSpace(backup.RegistryValueName))
                {
                    return new StartupToggleResult(StartupToggleOutcome.Failed, "备份不完整，无法恢复注册表启动项。");
                }

                using var root = Registry.CurrentUser.OpenSubKey(backup.RegistrySubKey, writable: true);
                if (root is null)
                {
                    return new StartupToggleResult(StartupToggleOutcome.Failed, "无法以写入方式打开注册表项，可能权限不足。");
                }

                if (root.GetValue(backup.RegistryValueName) is not null)
                {
                    return new StartupToggleResult(StartupToggleOutcome.Failed, "同名启动项已存在，为避免覆盖未做恢复。");
                }

                var kind = Enum.TryParse<RegistryValueKind>(backup.RegistryValueKind, out var parsed)
                    ? parsed
                    : RegistryValueKind.String;
                root.SetValue(backup.RegistryValueName, backup.Command, kind);
                return new StartupToggleResult(
                    StartupToggleOutcome.Restored,
                    $"已恢复「{backup.Name}」的开机启动。");
            }

            if (string.Equals(backup.Kind, "folder", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(backup.FolderFilePath))
                {
                    return new StartupToggleResult(StartupToggleOutcome.Failed, "备份不完整，无法恢复启动文件夹项。");
                }

                var disabled = backup.FolderFilePath + DisabledSuffix;
                if (!File.Exists(disabled))
                {
                    return new StartupToggleResult(StartupToggleOutcome.Failed, "已禁用的文件不存在，可能已被手动处理。");
                }

                if (File.Exists(backup.FolderFilePath))
                {
                    return new StartupToggleResult(StartupToggleOutcome.Failed, "原位置已有同名文件，为避免覆盖未做恢复。");
                }

                File.Move(disabled, backup.FolderFilePath);
                return new StartupToggleResult(
                    StartupToggleOutcome.Restored,
                    $"已恢复「{backup.Name}」的开机启动。");
            }

            return new StartupToggleResult(StartupToggleOutcome.Failed, "不支持的备份类型。");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return new StartupToggleResult(StartupToggleOutcome.Failed, $"恢复失败：{ex.Message}");
        }
    }

    /// <summary>把禁用的启动项还原成可展示的只读条目（含「已禁用」标记）。</summary>
    public static StartupItem ToDisabledItem(StartupBackup backup) => new(
        backup.Name,
        backup.Command,
        backup.Source,
        backup.ExecutablePath,
        null,
        "已禁用（可恢复）",
        false);

    public static string Serialize(IEnumerable<StartupBackup> backups) =>
        JsonSerializer.Serialize(backups.ToArray(), JsonOptions);

    public static IReadOnlyList<StartupBackup> Deserialize(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Array.Empty<StartupBackup>();
        }

        try
        {
            return JsonSerializer.Deserialize<StartupBackup[]>(json, JsonOptions) ?? Array.Empty<StartupBackup>();
        }
        catch (JsonException)
        {
            return Array.Empty<StartupBackup>();
        }
    }

    public static string MakeId(string source, string name, string command)
    {
        var raw = $"{source}\n{name}\n{command}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        return Convert.ToHexString(hash)[..16].ToLowerInvariant();
    }

    private static string? ParseRegistrySource(string source)
    {
        if (!source.StartsWith(RegistryPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var subKey = source[RegistryPrefix.Length..];
        return string.IsNullOrWhiteSpace(subKey) ? null : (subKey);
    }

    private static bool IsUnderWindowsDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return !string.IsNullOrEmpty(windows) &&
               path!.StartsWith(windows + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }
}
