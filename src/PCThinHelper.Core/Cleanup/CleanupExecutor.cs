using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Data.Sqlite;
using PCThinHelper.Core.Data;
using PCThinHelper.Core.Scanning;

namespace PCThinHelper.Core.Cleanup;

/// <summary>
/// 文件系统操作网关。测试可注入假实现，避免单元测试真的清空回收站。
/// </summary>
public interface IFileSystemGateway
{
    void SendToRecycleBin(string path, bool isDirectory);

    void DeletePermanently(string path, bool isDirectory);
}

/// <summary>
/// Windows 文件系统网关。
/// 回收站操作使用 SHFileOperationW 并关闭一切 Shell UI：
/// 文件被占用时返回错误码而不是弹「文件正在使用」模态框，
/// 由上层执行器跳过该项并记录 E-CLEAN-RECYCLE。
/// </summary>
public sealed class WindowsFileSystemGateway : IFileSystemGateway
{
    private const uint FoDelete = 3;
    private const ushort FofAllowUndo = 0x0040;      // 移入回收站
    private const ushort FofNoConfirmation = 0x0010; // 不弹确认框
    private const ushort FofSilent = 0x0004;         // 不弹进度框
    private const ushort FofNoErrorUi = 0x0400;      // 不弹错误框（关键）
    private const ushort FofNoConfirmMkDir = 0x0200;

    private const ushort RecycleFlags =
        FofAllowUndo | FofNoConfirmation | FofSilent | FofNoErrorUi | FofNoConfirmMkDir;

    public void SendToRecycleBin(string path, bool isDirectory)
    {
        _ = isDirectory; // SHFileOperation 对文件与目录使用同一入口

        var operation = new ShellFileOperation
        {
            hwnd = IntPtr.Zero,
            wFunc = FoDelete,
            pFrom = Marshal.StringToHGlobalUni(path + "\0"), // 双 null 结尾
            pTo = IntPtr.Zero,
            fFlags = RecycleFlags,
        };

        try
        {
            var code = NativeMethods.SHFileOperationW(ref operation);
            if (code != 0 || operation.fAnyOperationsAborted != 0)
            {
                throw new IOException(
                    $"回收站操作失败（Shell 错误码 0x{code:X4}）：{path}");
            }
        }
        finally
        {
            Marshal.FreeHGlobal(operation.pFrom);
        }
    }

    public void DeletePermanently(string path, bool isDirectory)
    {
        if (isDirectory)
        {
            Directory.Delete(path, recursive: true);
        }
        else
        {
            File.Delete(path);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellFileOperation
    {
        public IntPtr hwnd;
        public uint wFunc;
        public IntPtr pFrom;
        public IntPtr pTo;
        public ushort fFlags;
        public int fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public IntPtr lpszProgressTitle;
    }

    private static class NativeMethods
    {
        [DllImport("shell32.dll", EntryPoint = "SHFileOperationW", ExactSpelling = true)]
        internal static extern int SHFileOperationW(ref ShellFileOperation operation);
    }
}

/// <summary>
/// 真实清理执行器：只能由已通过两次确认的 CleanupService 调用。
/// 回收站失败一律跳过并记 E-CLEAN-RECYCLE，绝不降级为永久删除。
/// </summary>
public sealed class RecycleBinCleanupExecutor : ICleanupExecutor
{
    private readonly SqliteStore _store;
    private readonly PathSafetyService _safety;
    private readonly IFileSystemGateway _gateway;

    public RecycleBinCleanupExecutor(
        SqliteStore store,
        PathSafetyService safety,
        IFileSystemGateway? gateway = null)
    {
        _store = store;
        _safety = safety;
        _gateway = gateway ?? new WindowsFileSystemGateway();
    }

    public async Task<CleanupResult> ExecuteAsync(
        CleanupManifest manifest,
        IProgress<ScanProgress>? progress,
        CancellationToken cancellationToken)
    {
        var success = 0;
        var skipped = 0;
        var failed = 0;
        long actualBytes = 0;
        var total = Math.Max(1, manifest.DeleteCount);
        var reasons = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var reasonBytes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

        void Bump(string code, long bytes)
        {
            reasons[code] = reasons.TryGetValue(code, out var count) ? count + 1 : 1;
            reasonBytes[code] = reasonBytes.TryGetValue(code, out var total) ? total + bytes : bytes;
        }

        for (var index = 0; index < manifest.DeleteItems.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var item = manifest.DeleteItems[index];

            var blockCode = ValidateAgain(item, manifest);
            if (blockCode is not null)
            {
                skipped++;
                Bump(blockCode, item.Bytes);
                await RecordAsync(manifest.Id, item, "skipped", blockCode).ConfigureAwait(false);
                Report(progress, index + 1, total, item.FullPath);
                continue;
            }

            var isDirectory = Directory.Exists(item.FullPath);
            try
            {
                if (manifest.Destination == CleanupDestination.RecycleBin)
                {
                    _gateway.SendToRecycleBin(item.FullPath, isDirectory);
                }
                else
                {
                    _gateway.DeletePermanently(item.FullPath, isDirectory);
                }

                if (File.Exists(item.FullPath) || Directory.Exists(item.FullPath))
                {
                    failed++;
                    Bump(ErrorCodes.CleanLocked, item.Bytes);
                    await RecordAsync(manifest.Id, item, "failed", ErrorCodes.CleanLocked).ConfigureAwait(false);
                }
                else
                {
                    success++;
                    actualBytes += item.Bytes;
                    await RecordAsync(manifest.Id, item, "success", null).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (manifest.Destination == CleanupDestination.RecycleBin)
                {
                    // 关键：不降级为永久删除，文件保持原样。
                    skipped++;
                    Bump(ErrorCodes.CleanRecycle, item.Bytes);
                    await RecordAsync(manifest.Id, item, "skipped", ErrorCodes.CleanRecycle).ConfigureAwait(false);
                }
                else
                {
                    failed++;
                    Bump(ErrorCodes.CleanLocked, item.Bytes);
                    await RecordAsync(manifest.Id, item, "failed", ErrorCodes.CleanLocked).ConfigureAwait(false);
                }
            }

            Report(progress, index + 1, total, item.FullPath);
        }

        return new CleanupResult(success, skipped, failed, actualBytes, reasons, reasonBytes);
    }

    private string? ValidateAgain(CleanupItem item, CleanupManifest manifest)
    {
        if (_safety.IsSystemProtected(item.FullPath) || _safety.IsReparsePoint(item.FullPath))
        {
            return ErrorCodes.CleanProtected;
        }

        var flags = EntryFlags.Parse(item.FlagsJson);
        if (!string.IsNullOrWhiteSpace(flags.Junk) && !_safety.IsAllowedJunkTarget(item.FullPath))
        {
            return ErrorCodes.CleanProtected;
        }

        if (manifest.Destination == CleanupDestination.Permanent && _safety.IsProtected(item.FullPath))
        {
            return ErrorCodes.CleanProtected;
        }

        if (!File.Exists(item.FullPath) && !Directory.Exists(item.FullPath))
        {
            return ErrorCodes.CleanMissing;
        }

        return null;
    }

    private async Task RecordAsync(
        string taskId,
        CleanupItem item,
        string result,
        string? errorCode)
    {
        using var connection = _store.CreateConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE cleanup_items
            SET result = $result, error_code = $code, result_at = $now
            WHERE task_id = $task AND source_path = $path;
            """;
        command.Parameters.AddWithValue("$result", result);
        command.Parameters.AddWithValue("$code", errorCode is null ? DBNull.Value : errorCode);
        command.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$task", taskId);
        command.Parameters.AddWithValue("$path", item.FullPath);
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    private static void Report(IProgress<ScanProgress>? progress, int done, int total, string path)
    {
        // 百分比用整数上报，但 13475 项时处理 1 项仅 0.007%，取整长期为 0。
        // 额外上报 Done/Total 绝对进度，UI 可显示"第 N/M 项"和小数百分比，避免误判卡死。
        progress?.Report(new ScanProgress("cleanup", (int)(100L * done / total), path, done, total));
    }
}
