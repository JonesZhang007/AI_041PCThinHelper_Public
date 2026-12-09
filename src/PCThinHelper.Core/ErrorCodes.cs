namespace PCThinHelper.Core;

/// <summary>
/// 统一错误码与用户可见提示（对应 TechDesign §7.3）。
/// </summary>
public static class ErrorCodes
{
    public const string ScanAccess = "E-SCAN-ACCESS";
    public const string ScanReparse = "E-SCAN-REPARSE";
    public const string ScanHash = "E-SCAN-HASH";
    public const string CleanLocked = "E-CLEAN-LOCKED";
    public const string CleanMissing = "E-CLEAN-MISSING";
    public const string CleanRecycle = "E-CLEAN-RECYCLE";
    public const string CleanConfirm = "E-CLEAN-CONFIRM";
    public const string CleanCancelled = "E-CLEAN-CANCELLED";
    public const string CleanProtected = "E-CLEAN-PROTECTED";

    private static readonly IReadOnlyDictionary<string, string> Messages =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [ScanAccess] = "没有权限读取该目录或文件，已跳过。可在设置中把它加入排除列表，或以管理员身份运行。",
            [ScanReparse] = "这是链接或联接点，已跳过，避免统计到其他位置的数据。",
            [ScanHash] = "读取文件计算校验码时失败，该项不参与重复文件判定；文件本身未被修改。",
            [CleanLocked] = "文件仍被其他程序占用，已跳过且未删除。关闭相关程序后可重新扫描再试。",
            [CleanMissing] = "扫描之后文件已被其他程序删除或移动，已跳过，无需处理。建议重新扫描更新清单。",
            [CleanRecycle] = "移入回收站失败（可能被占用或回收站空间不足）。文件保持原样，绝未永久删除；可清空回收站或关闭占用程序后重试。",
            [CleanConfirm] = "确认流程已失效（取消、超时或重复点击）。请点「取消」后重新点击「开始清理」，重新走完两次确认。",
            [CleanCancelled] = "你已取消，后续项目不再处理；已处理的项目不会回滚。",
            [CleanProtected] = "目标位于系统保护路径或是链接，出于安全已跳过，未删除任何文件。"
        };

    public static string Describe(string? code)
    {
        if (!string.IsNullOrWhiteSpace(code) && Messages.TryGetValue(code, out var message))
        {
            return message;
        }

        return "发生未知错误，请查看日志。";
    }

    /// <summary>把带错误码的异常转换成用户可读、可执行的提示；原始错误码只留在日志里。</summary>
    public static string UserMessage(Exception ex)
    {
        var text = ex.Message ?? string.Empty;
        foreach (var code in Messages.Keys)
        {
            if (text.Contains(code, StringComparison.OrdinalIgnoreCase))
            {
                return Messages[code];
            }
        }

        return string.IsNullOrWhiteSpace(text) ? "操作失败，请查看日志。" : text;
    }
}
