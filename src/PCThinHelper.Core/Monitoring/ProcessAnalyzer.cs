using System.Diagnostics;
using PCThinHelper.Core.Data;

namespace PCThinHelper.Core.Monitoring;

public enum ProcessSort
{
    Memory,
    Cpu,
    Name,
    Pid
}

/// <summary>进程只读快照。所有访问失败的字段用 null/0 表示，不抛异常给 UI。</summary>
public sealed record ProcessInfo(
    int Id,
    string Name,
    string? Path,
    string? Publisher,
    long WorkingSetBytes,
    long PrivateBytes,
    double CpuPercent,
    int ThreadCount,
    string? WindowTitle,
    bool IsSystem)
{
    public string PidText => Id.ToString();
    public string MemoryText => HistoryService.FormatBytes(WorkingSetBytes);
    public string PrivateText => HistoryService.FormatBytes(PrivateBytes);
    public string CpuText => $"{CpuPercent:0.0}%";
    public string ThreadsText => ThreadCount <= 0 ? "—" : ThreadCount.ToString();
    public string PublisherText => string.IsNullOrWhiteSpace(Publisher) ? "未获取到" : Publisher!;
    public string PathText => string.IsNullOrWhiteSpace(Path) ? "（系统进程或权限不足）" : Path!;
    public string TitleText => string.IsNullOrWhiteSpace(WindowTitle) ? "—" : WindowTitle!;

    /// <summary>占用偏高：CPU ≥5% 或工作集 ≥300MB。用于体检首页与进程页高亮。</summary>
    public bool IsAbnormal => CpuPercent >= 5 || WorkingSetBytes >= 300L * 1024 * 1024;
}

/// <summary>按发布者或目录聚合的内存占用分组。</summary>
public sealed record ProcessGroup(string Name, long Bytes, int ProcessCount, double Percent)
{
    public string BytesText => HistoryService.FormatBytes(Bytes);
    public string PercentText => $"{Percent:0.0}%";
    public double RatioWidth => Math.Clamp(Percent, 0d, 100d) * 2.4;
}

/// <summary>
/// 进程只读分析：枚举、上一次采样的 CPU 增量、排序、搜索、聚合。
/// 不提供结束进程、挂起进程等任何写操作。
/// </summary>
public sealed class ProcessAnalyzer
{
    private readonly Dictionary<int, long> _previousCpuTicks = new();
    private readonly Dictionary<string, string?> _publishers = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset _previousAt;

    public IReadOnlyList<ProcessInfo> Sample()
    {
        var now = DateTimeOffset.UtcNow;
        var elapsed = now - _previousAt;
        var current = new Dictionary<int, long>();
        var result = new List<ProcessInfo>();
        var windows = OperatingSystem.IsWindows()
            ? Environment.GetFolderPath(Environment.SpecialFolder.Windows)
            : string.Empty;

        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    long cpuTicks = 0;
                    try
                    {
                        cpuTicks = process.TotalProcessorTime.Ticks;
                    }
                    catch
                    {
                        // 部分受保护进程无法读取 CPU 时间。
                    }

                    current[process.Id] = cpuTicks;
                    var cpu = 0d;
                    if (_previousCpuTicks.TryGetValue(process.Id, out var previous) &&
                        elapsed.TotalSeconds > 0.2 &&
                        cpuTicks >= previous)
                    {
                        // TotalProcessorTime.Ticks 与 elapsed.Ticks 同为 100ns 刻度，单位必须一致。
                        // 旧代码分母用 TotalMilliseconds，少了 10000 倍，导致几乎所有进程都显示 100%。
                        cpu = CpuPercent(cpuTicks - previous, elapsed.Ticks, Environment.ProcessorCount);
                    }

                    string? path = null;
                    try
                    {
                        path = process.MainModule?.FileName;
                    }
                    catch
                    {
                        // 系统进程或权限不足时无法读取主模块路径。
                    }

                    var publisher = string.IsNullOrWhiteSpace(path) ? null : ReadPublisher(path!);
                    var isSystem = !string.IsNullOrEmpty(windows) && !string.IsNullOrWhiteSpace(path) &&
                                   path!.StartsWith(windows, StringComparison.OrdinalIgnoreCase);
                    int threads = 0;
                    try
                    {
                        threads = process.Threads.Count;
                    }
                    catch
                    {
                        // 忽略。
                    }

                    string? title = null;
                    try
                    {
                        title = process.MainWindowTitle;
                    }
                    catch
                    {
                        // 忽略。
                    }

                    long workingSet = 0;
                    long privateBytes = 0;
                    try
                    {
                        workingSet = process.WorkingSet64;
                        privateBytes = process.PrivateMemorySize64;
                    }
                    catch
                    {
                        // 忽略。
                    }

                    result.Add(new ProcessInfo(
                        process.Id,
                        SafeName(() => process.ProcessName),
                        path,
                        publisher,
                        workingSet,
                        privateBytes,
                        cpu,
                        threads,
                        title,
                        isSystem));
                }
                catch
                {
                    // 单个进程失败不影响整体列表。
                }
            }
        }

        if (_publishers.Count > 2000)
        {
            _publishers.Clear();
        }

        _previousCpuTicks.Clear();
        foreach (var pair in current)
        {
            _previousCpuTicks[pair.Key] = pair.Value;
        }

        _previousAt = now;
        return result;
    }

    /// <summary>
    /// 由 CPU 时间增量与经过时间计算单进程占用率（0-100）。
    /// 两个入参都是 100ns 刻度；用处理器数归一化，单核满载=100%，N 核满载合计=100%*N。
    /// </summary>
    public static double CpuPercent(long cpuTicksDelta, long elapsedTicks, int processorCount)
    {
        var cores = Math.Max(1, processorCount);
        var denominator = elapsedTicks * cores;
        return denominator <= 0 ? 0d : Math.Clamp(cpuTicksDelta * 100d / denominator, 0d, 100d);
    }

    public static IReadOnlyList<ProcessInfo> Filter(IEnumerable<ProcessInfo> source, string? query)
    {
        var items = source.ToList();
        if (string.IsNullOrWhiteSpace(query))
        {
            return items;
        }

        var term = query.Trim();
        return items.Where(p =>
                p.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                p.PidText.Contains(term, StringComparison.Ordinal) ||
                (p.Path?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (p.Publisher?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (p.WindowTitle?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false))
            .ToList();
    }

    public static IReadOnlyList<ProcessInfo> Sort(IEnumerable<ProcessInfo> source, ProcessSort sort, bool descending)
    {
        var items = source.ToList();
        var ordered = sort switch
        {
            ProcessSort.Cpu => items.OrderBy(p => p.CpuPercent).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase),
            ProcessSort.Name => items.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Id),
            ProcessSort.Pid => items.OrderBy(p => p.Id).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase),
            _ => items.OrderBy(p => p.WorkingSetBytes).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
        };

        var list = ordered.ToList();
        if (descending)
        {
            list.Reverse();
        }

        return list;
    }

    public static IReadOnlyList<ProcessGroup> GroupByPublisher(IEnumerable<ProcessInfo> source, int top = 8) =>
        Group(source, p => string.IsNullOrWhiteSpace(p.Publisher) ? "未获取到发布者" : p.Publisher!, top);

    public static IReadOnlyList<ProcessGroup> GroupByDirectory(IEnumerable<ProcessInfo> source, int top = 8)
    {
        string Key(ProcessInfo p)
        {
            if (string.IsNullOrWhiteSpace(p.Path))
            {
                return "无法读取路径";
            }

            try
            {
                return Path.GetDirectoryName(p.Path!) ?? p.Path!;
            }
            catch
            {
                return p.Path!;
            }
        }

        return Group(source, Key, top);
    }

    private static IReadOnlyList<ProcessGroup> Group(IEnumerable<ProcessInfo> source, Func<ProcessInfo, string> keySelector, int top)
    {
        var items = source.ToList();
        var total = items.Sum(p => p.WorkingSetBytes);
        return items
            .GroupBy(keySelector, StringComparer.OrdinalIgnoreCase)
            .Select(g => new ProcessGroup(
                g.Key,
                g.Sum(p => p.WorkingSetBytes),
                g.Count(),
                total <= 0 ? 0 : (double)g.Sum(p => p.WorkingSetBytes) * 100d / total))
            .OrderByDescending(g => g.Bytes)
            .Take(Math.Max(1, top))
            .ToList();
    }

    private string? ReadPublisher(string path)
    {
        if (_publishers.TryGetValue(path, out var cached))
        {
            return cached;
        }

        string? value = null;
        try
        {
            value = FileVersionInfo.GetVersionInfo(path).CompanyName;
            if (string.IsNullOrWhiteSpace(value))
            {
                value = null;
            }
        }
        catch
        {
            // 忽略。
        }

        _publishers[path] = value;
        return value;
    }

    private static string SafeName(Func<string> factory)
    {
        try
        {
            return factory();
        }
        catch
        {
            return "未知进程";
        }
    }
}
