using PCThinHelper.Controls;
using PCThinHelper.Core.Monitoring;
using Xunit;

namespace PCThinHelper.Tests;

public class MonitoringTests
{
    [Fact]
    public void BootTime_SampleMarksSlowAboveReference()
    {
        var service = new BootTimeService();

        var fast = service.Sample((ulong)TimeSpan.FromSeconds(20).TotalMilliseconds);
        var slow = service.Sample((ulong)TimeSpan.FromMinutes(2).TotalMilliseconds);

        Assert.False(fast.IsSlow);
        Assert.True(slow.IsSlow);
        Assert.Contains("开机项", slow.Suggestion);
        Assert.Equal("20 秒", BootTimeService.Format(fast.UpTime));
        Assert.Equal("2 分 00 秒", BootTimeService.Format(slow.UpTime));
    }

    [Fact]
    public void ProcessInfo_IsAbnormal_UsesCpuOrMemoryThreshold()
    {
        var low = new ProcessInfo(1, "low", null, null, 10L * 1024 * 1024, 0, 1d, 1, null, false);
        var cpu = new ProcessInfo(2, "cpu", null, null, 10L * 1024 * 1024, 0, 12d, 1, null, false);
        var mem = new ProcessInfo(3, "mem", null, null, 400L * 1024 * 1024, 0, 0d, 1, null, false);

        Assert.False(low.IsAbnormal);
        Assert.True(cpu.IsAbnormal);
        Assert.True(mem.IsAbnormal);
    }

    [Theory]
    [InlineData(0, 100, 0d)]
    [InlineData(50, 100, 50d)]
    [InlineData(200, 100, 100d)]
    [InlineData(10, 0, null)]
    public void Percent_ClampsAndRejectsZeroTotal(long part, long total, double? expected)
    {
        Assert.Equal(expected, HardwareMath.Percent(part, total));
    }

    [Fact]
    public void PercentFromDelta_UsesBusyOverTotal()
    {
        Assert.Equal(25d, HardwareMath.PercentFromDelta(250, 1000));
        Assert.Null(HardwareMath.PercentFromDelta(1, 0));
    }

    [Fact]
    public void KelvinTenthsToCelsius_ConvertsAndRejectsOutOfRange()
    {
        Assert.Equal(25d, HardwareMath.KelvinTenthsToCelsius(2981.5d));
        Assert.Null(HardwareMath.KelvinTenthsToCelsius(0));
        Assert.Null(HardwareMath.KelvinTenthsToCelsius(100000));
    }

    [Fact]
    public void Rate_AndFormatRate_AreHumanReadable()
    {
        Assert.Equal(0, HardwareMath.Rate(100, TimeSpan.Zero));
        Assert.Equal(200, HardwareMath.Rate(200, TimeSpan.FromSeconds(1)));
        Assert.Equal("2.0 KB/s", HardwareMath.FormatRate(2 * 1024));
        Assert.Equal("0 B/s", HardwareMath.FormatRate(0));
    }

    [Fact]
    public void GaugeMath_ClampAndSweep()
    {
        Assert.Equal(0d, GaugeMath.Clamp(double.NaN));
        Assert.Equal(100d, GaugeMath.Clamp(250));
        Assert.Equal(180d, GaugeMath.SweepAngle(50));
    }

    [Fact]
    public void ProcessCpuPercent_Uses100NsTicksNotMilliseconds()
    {
        // 单核：1 秒经过时间内占用 0.25 秒 CPU => 25%
        Assert.Equal(25d, ProcessAnalyzer.CpuPercent(TimeSpan.FromMilliseconds(250).Ticks,
            TimeSpan.FromSeconds(1).Ticks, 1));

        // 4 核：某进程 1 秒内占用 0.5 秒 CPU => 12.5%
        Assert.Equal(12.5d, ProcessAnalyzer.CpuPercent(TimeSpan.FromMilliseconds(500).Ticks,
            TimeSpan.FromSeconds(1).Ticks, 4));

        // 关键回归：0.25 秒 CPU / 1 秒墙钟，旧算法会放大成 100%
        Assert.Equal(25d, ProcessAnalyzer.CpuPercent(2_500_000, 10_000_000, 1));
        Assert.Equal(0d, ProcessAnalyzer.CpuPercent(100, 0, 4));
        Assert.Equal(100d, ProcessAnalyzer.CpuPercent(10_000_000, 10_000_000, 1));
    }

    [Fact]
    public void HardwareMonitor_FirstSample_HasMemoryAndNoCrash()
    {
        var snapshot = new HardwareMonitor().Sample(false);
        Assert.True(snapshot.MemoryTotalBytes > 0);
        Assert.True(snapshot.MemoryUsedBytes >= 0);
        Assert.False(string.IsNullOrWhiteSpace(snapshot.GpuName));
        Assert.NotNull(snapshot.Notes);
    }

    [Fact]
    public void ProcessAnalyzer_FilterSortAndGroup_AreReadOnly()
    {
        var processes = new[]
        {
            new ProcessInfo(1, "chrome", @"C:\Program Files\Google\Chrome\chrome.exe", "Google LLC",
                900, 500, 5, 10, null, false),
            new ProcessInfo(2, "chrome", @"C:\Program Files\Google\Chrome\chrome.exe", "Google LLC",
                300, 200, 20, 8, null, false),
            new ProcessInfo(3, "svchost", @"C:\Windows\System32\svchost.exe", "Microsoft Corporation",
                100, 80, 1, 4, null, true)
        };

        var filtered = ProcessAnalyzer.Filter(processes, "chrome");
        Assert.Equal(2, filtered.Count);

        var sorted = ProcessAnalyzer.Sort(processes, ProcessSort.Memory, true);
        Assert.Equal(1, sorted[0].Id);

        var cpuSorted = ProcessAnalyzer.Sort(processes, ProcessSort.Cpu, true);
        Assert.Equal(2, cpuSorted[0].Id);

        var groups = ProcessAnalyzer.GroupByPublisher(processes, 8);
        Assert.Equal("Google LLC", groups[0].Name);
        Assert.Equal(1200, groups[0].Bytes);
        Assert.Equal(2, groups[0].ProcessCount);
        Assert.Equal(100d, groups[0].Percent + groups[1].Percent, 6);

        var byDirectory = ProcessAnalyzer.GroupByDirectory(processes, 8);
        Assert.Equal(@"C:\Program Files\Google\Chrome", byDirectory[0].Name);
    }

    [Fact]
    public void ProcessAnalyzer_Sample_ReturnsCurrentProcesses()
    {
        var processes = new ProcessAnalyzer().Sample();
        Assert.NotEmpty(processes);
        Assert.Contains(processes, p => p.Id == Environment.ProcessId);
        Assert.All(processes, p => Assert.True(p.WorkingSetBytes >= 0));
    }

    [Theory]
    [InlineData(4, "System", null)]
    [InlineData(1234, "smss", null)]
    [InlineData(1234, "csrss", @"C:\Windows\System32\csrss.exe")]
    [InlineData(1234, "lsass.exe", @"C:\Windows\System32\lsass.exe")]
    [InlineData(1234, "svchost", null)]
    [InlineData(1234, "MsMpEng", null)]
    [InlineData(1234, "explorer", @"C:\Windows\explorer.exe")]
    public void TerminationService_BlocksCriticalProcesses(int pid, string name, string? path)
    {
        var verdict = new ProcessTerminationService().Check(pid, name, path, selfPid: 9999);
        Assert.False(verdict.Allowed);
        Assert.False(string.IsNullOrWhiteSpace(verdict.Reason));
    }

    [Fact]
    public void TerminationService_BlocksSelfAndAllowsOrdinaryApp()
    {
        var service = new ProcessTerminationService();
        Assert.False(service.Check(555, "PCThinHelper", @"D:\app\PCThinHelper.exe", selfPid: 555).Allowed);
        Assert.True(service.Check(900, "notepad", @"C:\Program Files\app\notepad.exe", selfPid: 555).Allowed);
        Assert.True(service.Check(901, "firefox", @"C:\Program Files\Mozilla Firefox\firefox.exe", selfPid: 555).Allowed);
    }

    [Fact]
    public async Task TerminationService_RejectsPidReuse()
    {
        // 当前进程名与界面显示的名字不一致时，必须拒绝，避免 PID 复用导致误杀。
        var result = await new ProcessTerminationService().TerminateAsync(
            Environment.ProcessId, "another-app-different-name", 1024,
            selfPid: -1);

        Assert.Equal(TerminationOutcome.Blocked, result.Outcome);
        Assert.Contains("另一个进程", result.Message);
    }

    [Fact]
    public void TerminationService_TreeSummaryCountsChildren()
    {
        var nodes = new[]
        {
            new ProcessTreeNode(100, 0, "quark", @"D:\app\quark.exe", 100, true, string.Empty),
            new ProcessTreeNode(101, 100, "quark", @"D:\app\quark.exe", 50, true, string.Empty),
            new ProcessTreeNode(102, 101, "quark", @"D:\app\quark.exe", 50, true, string.Empty)
        };
        var tree = new ProcessTreeInfo(100, nodes, 200, string.Empty);

        Assert.Equal(3, tree.Count);
        Assert.Equal(2, tree.ChildCount);
        Assert.True(tree.AllAllowed);
        Assert.Contains("2 个子进程", tree.Summary);
    }

    [Fact]
    public void TerminationService_BlocksWholeTreeWhenAnyMemberProtected()
    {
        var nodes = new[]
        {
            new ProcessTreeNode(100, 0, "quark", @"D:\app\quark.exe", 100, true, string.Empty),
            new ProcessTreeNode(101, 100, "explorer", @"C:\Windows\explorer.exe", 50, false, "关键进程")
        };
        var tree = new ProcessTreeInfo(100, nodes, 150, "进程树中的「explorer」受保护：关键进程");

        Assert.False(tree.AllAllowed);
        Assert.Contains("explorer", tree.BlockReason);
    }

    [Fact]
    public void TerminationService_TerminateResult_CarriesTreeCount()
    {
        var result = new TerminationResult(
            TerminationOutcome.Terminated, "已结束整个进程树", 1024, false, 15, "主进程 + 14 个子进程");

        Assert.Equal(15, result.TerminatedCount);
        Assert.Contains("14", result.TreeDetail);
    }
}
