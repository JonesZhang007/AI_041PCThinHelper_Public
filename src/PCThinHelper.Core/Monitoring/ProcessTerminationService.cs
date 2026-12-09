using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PCThinHelper.Core.Monitoring;

public enum TerminationOutcome
{
    /// <summary>进程树已结束（可能是友好关闭，也可能是强制结束）。</summary>
    Terminated,

    /// <summary>操作前进程已自行退出。</summary>
    AlreadyExited,

    /// <summary>命中保护名单，禁止结束。</summary>
    Blocked,

    /// <summary>结束失败（权限不足、PID 失效等）。</summary>
    Failed
}

/// <summary>
/// 结束进程树的结果。<paramref name="EstimatedBytes"/> 只是结束前整棵树的工作集，不代表实际释放量。
/// <paramref name="TerminatedCount"/> 为实际结束的进程数（含主进程）。
/// </summary>
public sealed record TerminationResult(
    TerminationOutcome Outcome,
    string Message,
    long EstimatedBytes,
    bool Graceful,
    int TerminatedCount = 1,
    string TreeDetail = "");

/// <summary>是否允许结束某个进程的判定结果。</summary>
public sealed record ProtectionVerdict(bool Allowed, string Reason)
{
    public static ProtectionVerdict Allow() => new(true, string.Empty);
    public static ProtectionVerdict Block(string reason) => new(false, reason);
}

/// <summary>进程树中的单个成员。</summary>
public sealed record ProcessTreeNode(
    int Pid,
    int ParentPid,
    string Name,
    string? Path,
    long WorkingSetBytes,
    bool Allowed,
    string BlockReason);

/// <summary>进程树快照：主进程全部后代 + 总工作集 + 首个阻止原因。</summary>
public sealed record ProcessTreeInfo(
    int RootPid,
    IReadOnlyList<ProcessTreeNode> Nodes,
    long TotalBytes,
    string BlockReason)
{
    public int Count => Nodes.Count;

    public int ChildCount => Math.Max(0, Nodes.Count - 1);

    public bool AllAllowed => string.IsNullOrWhiteSpace(BlockReason);

    public string Summary => ChildCount == 0
        ? $"仅主进程（PID {RootPid}），无子进程"
        : $"主进程 + {ChildCount} 个子进程，共 {Count} 个";
}

/// <summary>
/// 受保护的 Windows 关键进程。结束这些进程会导致系统不稳定、蓝屏或登录会话中断。
/// 判定按进程名（不含 .exe），大小写不敏感。
/// </summary>
public static class CriticalProcessNames
{
    public static readonly IReadOnlySet<string> Values = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "system", "system idle process", "idle", "registry",
        "smss", "csrss", "wininit", "services", "lsass", "lsass.exe",
        "winlogon", "logonui", "lsm", "svchost", "fontdrvhost", "dwm",
        "sched", "audiodg", "memory compression", "secure system",
        "msmpeng", "securityhealthservice", "securityhealthsystray",
        "userinit", "winstore.app", "applicationframehost",
        "explorer", "runtimebroker", "searchindexer", "searchapp",
        "spoolsv", "taskhostw", "unistoresvc", "backgroundtaskhost",
        "conhost", "openconsole", "ctfmon", "sihost", "shell experience host",
        "startmenuexperiencehost", "textinputhost", "lockapp", "systemsettings"
    };

    public static bool Contains(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        var trimmed = name!.Trim();
        if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[..^4];
        }

        return Values.Contains(trimmed);
    }
}

/// <summary>
/// 安全的进程树结束服务：保护名单（对整棵树生效）+ 自身保护 + 系统目录保护
/// + PID 复用校验 + 友好关闭优先，超时后才强制结束整棵树。
/// </summary>
public class ProcessTerminationService
{
    private static readonly TimeSpan GracefulWait = TimeSpan.FromSeconds(3);

    /// <summary>结束前的安全判定。UI 应据此禁用受保护进程的右键菜单项并说明原因。</summary>
    public virtual ProtectionVerdict Check(int pid, string name, string? path, int selfPid)
    {
        if (pid <= 4)
        {
            return ProtectionVerdict.Block("系统保留进程（PID ≤ 4），禁止结束。");
        }

        if (pid == selfPid)
        {
            return ProtectionVerdict.Block("这是本程序自身，禁止结束。");
        }

        if (CriticalProcessNames.Contains(name))
        {
            return ProtectionVerdict.Block($"「{name}」是 Windows 关键进程，结束后可能导致系统不稳定或蓝屏，已禁止。");
        }

        if (IsUnderWindowsDirectory(path))
        {
            return ProtectionVerdict.Block($"「{name}」位于 Windows 系统目录，属于系统组件，已禁止结束。");
        }

        return ProtectionVerdict.Allow();
    }

    /// <summary>
    /// 快照主进程及其全部后代。每个成员都过一遍保护判定——只要树里有一个受保护进程，
    /// 整棵树就不可结束，因为结束父进程会连带杀掉它。
    /// 读取失败时降级为「仅主进程」，不阻断用户的结束意图。
    /// </summary>
    public virtual ProcessTreeInfo GetTreeInfo(int rootPid, string rootName, string? rootPath, int selfPid)
    {
        var nodes = new List<ProcessTreeNode>();
        var rootVerdict = Check(rootPid, rootName, rootPath, selfPid);
        nodes.Add(new ProcessTreeNode(rootPid, 0, rootName, rootPath, 0, rootVerdict.Allowed, rootVerdict.Reason));

        if (!OperatingSystem.IsWindows() || rootPid <= 4)
        {
            return new ProcessTreeInfo(rootPid, nodes, 0, rootVerdict.Allowed ? string.Empty : rootVerdict.Reason);
        }

        try
        {
            var all = SnapshotProcesses();
            if (all.Count == 0)
            {
                return new ProcessTreeInfo(rootPid, nodes, 0, rootVerdict.Allowed ? string.Empty : rootVerdict.Reason);
            }

            var childrenByParent = all
                .GroupBy(p => p.Parent)
                .ToDictionary(g => g.Key, g => g.ToArray());

            var queue = new Queue<int>();
            queue.Enqueue(rootPid);
            var seen = new HashSet<int> { rootPid };
            var descendants = new List<(int Pid, int Parent, string Name, string? Path, long Bytes)>();

            while (queue.Count > 0)
            {
                var parent = queue.Dequeue();
                if (!childrenByParent.TryGetValue(parent, out var children))
                {
                    continue;
                }

                foreach (var child in children)
                {
                    if (!seen.Add(child.Pid))
                    {
                        continue; // PID 环，避免死循环
                    }

                    descendants.Add(child);
                    queue.Enqueue(child.Pid);
                }
            }

            var blockReason = rootVerdict.Allowed ? string.Empty : rootVerdict.Reason;
            foreach (var d in descendants)
            {
                var verdict = Check(d.Pid, d.Name, d.Path, selfPid);
                if (!verdict.Allowed && string.IsNullOrWhiteSpace(blockReason))
                {
                    blockReason = $"进程树中的「{d.Name}」（PID {d.Pid}）受保护：{verdict.Reason}";
                }

                nodes.Add(new ProcessTreeNode(
                    d.Pid, d.Parent, d.Name, d.Path, d.Bytes, verdict.Allowed, verdict.Reason));
            }

            var total = nodes.Sum(n => n.WorkingSetBytes);
            return new ProcessTreeInfo(rootPid, nodes, total, blockReason);
        }
        catch (Exception)
        {
            // WMI 不可用（权限/服务异常）时降级为仅主进程，不让查询失败挡住结束操作。
            return new ProcessTreeInfo(rootPid, nodes, 0, rootVerdict.Allowed ? string.Empty : rootVerdict.Reason);
        }
    }

    /// <summary>
    /// 结束指定进程及其整个进程树。传入界面显示的主进程名用于 PID 复用校验：
    /// 若期间 PID 被系统回收并分配给另一个程序，将拒绝结束。
    /// </summary>
    public virtual async Task<TerminationResult> TerminateAsync(
        int pid,
        string expectedName,
        long estimatedBytes,
        int selfPid,
        CancellationToken cancellationToken = default,
        string? expectedPath = null)
    {
        var selfVerdict = Check(pid, expectedName, expectedPath, selfPid);
        if (!selfVerdict.Allowed && (pid <= 4 || pid == selfPid || CriticalProcessNames.Contains(expectedName)))
        {
            return new TerminationResult(TerminationOutcome.Blocked, selfVerdict.Reason, estimatedBytes, false);
        }

        Process? process;
        try
        {
            process = Process.GetProcessById(pid);
        }
        catch (ArgumentException)
        {
            return new TerminationResult(
                TerminationOutcome.AlreadyExited, "进程已不存在，无需结束。", estimatedBytes, false);
        }
        catch (Exception ex)
        {
            return new TerminationResult(
                TerminationOutcome.Failed, $"无法访问进程：{ex.Message}", estimatedBytes, false);
        }

        using (process)
        {
            string actualName;
            try
            {
                actualName = process.ProcessName;
            }
            catch (Exception ex)
            {
                return new TerminationResult(
                    TerminationOutcome.Failed, $"无法读取进程信息：{ex.Message}", estimatedBytes, false);
            }

            // PID 复用校验：界面显示的名称与实际进程不一致时，宁可放弃也不误杀。
            if (!string.Equals(Normalize(actualName), Normalize(expectedName), StringComparison.OrdinalIgnoreCase))
            {
                return new TerminationResult(
                    TerminationOutcome.Blocked,
                    $"PID {pid} 现在对应的是另一个进程（{actualName}），已停止操作以避免误杀。",
                    estimatedBytes,
                    false,
                    0,
                    string.Empty);
            }

            // PID 复用校验通过后才取进程树，避免拿已失效的 PID 去查子进程。
            var tree = GetTreeInfo(pid, expectedName, expectedPath, selfPid);
            if (!tree.AllAllowed)
            {
                return new TerminationResult(
                    TerminationOutcome.Blocked,
                    $"{tree.BlockReason} 为避免误伤，未结束任何进程。",
                    tree.TotalBytes > 0 ? tree.TotalBytes : estimatedBytes,
                    false,
                    0,
                    tree.Summary);
            }

            try
            {
                if (process.HasExited)
                {
                    return new TerminationResult(
                        TerminationOutcome.AlreadyExited, "进程已自行退出。", estimatedBytes, false);
                }
            }
            catch (Exception ex)
            {
                return new TerminationResult(
                    TerminationOutcome.Failed, $"无法检查进程状态：{ex.Message}", estimatedBytes, false);
            }

            // 友好关闭优先：有主窗口的程序先请求正常退出，给程序保存数据的机会。
            var graceful = false;
            try
            {
                graceful = process.MainWindowHandle != IntPtr.Zero && process.CloseMainWindow();
            }
            catch
            {
                graceful = false;
            }

            if (graceful)
            {
                var deadline = DateTime.UtcNow + GracefulWait;
                while (DateTime.UtcNow < deadline && !cancellationToken.IsCancellationRequested)
                {
                    try
                    {
                        if (process.HasExited)
                        {
                            break;
                        }
                    }
                    catch
                    {
                        break;
                    }

                    await Task.Delay(100, cancellationToken).ConfigureAwait(false);
                }
            }

            var totalBytes = tree.TotalBytes > 0 ? tree.TotalBytes : estimatedBytes;

            // 主进程已正常退出：只补刀仍存活的子进程，避免 Kill(entireProcessTree) 对已退出进程报错。
            if (graceful)
            {
                try
                {
                    if (process.HasExited)
                    {
                        var killed = KillRemainingDescendants(tree.Nodes);
                        var count = killed + 1;
                        return new TerminationResult(
                            TerminationOutcome.Terminated,
                            $"程序已正常退出；补充结束 {killed} 个残留子进程。",
                            totalBytes,
                            true,
                            count,
                            tree.Summary);
                    }
                }
                catch
                {
                    // 下面统一按强制结束处理。
                }
            }

            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                var killed = KillRemainingDescendants(tree.Nodes);
                return new TerminationResult(
                    TerminationOutcome.AlreadyExited,
                    killed > 0 ? $"主进程在结束前已退出，已清理 {killed} 个子进程。" : "进程在结束前已退出。",
                    totalBytes,
                    graceful,
                    killed,
                    tree.Summary);
            }
            catch (AggregateException ex)
            {
                // 部分子进程可能已被系统回收或权限不足，主进程通常已结束。
                return new TerminationResult(
                    TerminationOutcome.Terminated,
                    $"主进程已强制结束；部分子进程未能清理（{ex.InnerExceptions.Count} 项）。",
                    totalBytes,
                    false,
                    Math.Max(1, tree.Count - ex.InnerExceptions.Count),
                    tree.Summary);
            }
            catch (Win32Exception ex)
            {
                return new TerminationResult(
                    TerminationOutcome.Failed,
                    $"结束失败（{ex.NativeErrorCode}）：{ex.Message}。系统关键进程或以管理员权限运行的进程需要更高权限。",
                    totalBytes,
                    false,
                    0,
                    tree.Summary);
            }
            catch (Exception ex)
            {
                return new TerminationResult(
                    TerminationOutcome.Failed, $"结束失败：{ex.Message}", totalBytes, false, 0, tree.Summary);
            }

            return new TerminationResult(
                TerminationOutcome.Terminated,
                graceful
                    ? $"程序未响应正常关闭请求，已强制结束整个进程树（{Math.Max(1, tree.Count)} 个进程）。"
                    : $"已强制结束整个进程树（{Math.Max(1, tree.Count)} 个进程）。",
                totalBytes,
                false,
                Math.Max(1, tree.Count),
                tree.Summary);
        }
    }

    /// <summary>用 Toolhelp32 快照所有进程的 pid / 父 pid / 工作集，零 NuGet 依赖。</summary>
    private static List<(int Pid, int Parent, string Name, string? Path, long Bytes)> SnapshotProcesses()
    {
        var result = new List<(int, int, string, string?, long)>();
        var snapshot = Native.CreateToolhelp32Snapshot(Native.Th32csSnapprocess, 0);
        if (snapshot == IntPtr.Zero || snapshot == new IntPtr(-1))
        {
            return result;
        }

        try
        {
            var entry = new Native.ProcessEntry32
            {
                Size = (uint)Marshal.SizeOf(typeof(Native.ProcessEntry32))
            };

            if (!Native.Process32First(snapshot, ref entry))
            {
                return result;
            }

            do
            {
                if (entry.ProcessId <= 0)
                {
                    continue;
                }

                string? path = null;
                long bytes = 0;
                try
                {
                    using var process = Process.GetProcessById((int)entry.ProcessId);
                    bytes = process.WorkingSet64;
                }
                catch
                {
                    // 系统进程或已退出的进程读不到工作集，不影响树结构。
                }

                result.Add(((int)entry.ProcessId, (int)entry.ParentProcessId,
                    entry.ExeFile ?? string.Empty, path, bytes));
            }
            while (Native.Process32Next(snapshot, ref entry));
        }
        finally
        {
            Native.CloseHandle(snapshot);
        }

        return result;
    }

    private static int KillRemainingDescendants(IReadOnlyList<ProcessTreeNode> nodes)
    {
        var killed = 0;
        foreach (var node in nodes.Where(n => n.Pid > 4).OrderByDescending(n => n.Pid))
        {
            try
            {
                using var p = Process.GetProcessById(node.Pid);
                if (!p.HasExited && string.Equals(Normalize(p.ProcessName), Normalize(node.Name), StringComparison.OrdinalIgnoreCase))
                {
                    p.Kill(entireProcessTree: false);
                    killed++;
                }
            }
            catch
            {
                // 已退出或无权访问，跳过。
            }
        }

        return killed;
    }

    private static string Normalize(string name)
    {
        var value = name?.Trim() ?? string.Empty;
        return value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? value[..^4] : value;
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

    private static class Native
    {
        public const uint Th32csSnapprocess = 0x00000002;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct ProcessEntry32
        {
            public uint Size;
            public uint UsageCount;
            public uint ProcessId;
            public IntPtr DefaultHeapId;
            public uint ModuleId;
            public uint Threads;
            public uint ParentProcessId;
            public int PriorityClassBase;
            public uint Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string? ExeFile;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool Process32First(IntPtr snapshot, ref ProcessEntry32 entry);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool Process32Next(IntPtr snapshot, ref ProcessEntry32 entry);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CloseHandle(IntPtr handle);
    }
}
