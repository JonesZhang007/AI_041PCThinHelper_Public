using System.Text.Json;

namespace PCThinHelper.Core.Configuration;

/// <summary>
/// 只读默认模板：代码内置兜底值，appsettings.json 可覆盖（但用户 SQLite 设置优先）。
/// </summary>
public static class SettingsDefaults
{
    public static readonly IReadOnlyDictionary<string, string> BuiltIn =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["disk_used_alert_percent"] = "90",
            ["duplicate_alert_bytes"] = "1073741824",
            ["duplicate_min_bytes"] = "1048576",
            ["large_file_bytes"] = "2147483648",
            ["large_folder_bytes"] = "5368709120",
            ["large_folder_disk_percent"] = "10",
            ["ratio_denominator"] = "disk_used",
            ["browser_cache_enabled"] = "true",
            ["notify_disk_suppressed"] = "false",
            ["notify_duplicate_suppressed"] = "false",
            ["notify_large_item_suppressed"] = "false",
            ["top_n"] = "20",
            ["log_retention_days"] = "90"
        };

    public static Dictionary<string, string> Load(string? jsonPath = null)
    {
        var result = new Dictionary<string, string>(BuiltIn, StringComparer.OrdinalIgnoreCase);
        var path = string.IsNullOrWhiteSpace(jsonPath) ? AppPaths.DefaultSettingsFile : jsonPath;
        if (!File.Exists(path))
        {
            return result;
        }

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Value.ValueKind == JsonValueKind.String)
                {
                    result[prop.Name] = prop.Value.GetString() ?? string.Empty;
                }
                else
                {
                    result[prop.Name] = prop.Value.GetRawText();
                }
            }
        }
        catch (JsonException)
        {
            // 模板损坏时保持内置默认值，不让应用启动失败。
        }

        return result;
    }
}
