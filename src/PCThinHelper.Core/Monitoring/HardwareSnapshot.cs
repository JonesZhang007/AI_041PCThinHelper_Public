using PCThinHelper.Core.Data;

namespace PCThinHelper.Core.Monitoring;

/// <summary>
/// 硬件只读采样结果。所有可能取不到的指标都用 null 表示，界面必须显示"未获取到"而不是 0。
/// </summary>
public sealed record HardwareSnapshot(
    DateTimeOffset CapturedAt,
    double? CpuPercent,
    long MemoryTotalBytes,
    long MemoryAvailableBytes,
    long MemoryUsedBytes,
    double? MemoryPercent,
    string GpuName,
    double? GpuPercent,
    long NetworkSentBytesPerSec,
    long NetworkReceivedBytesPerSec,
    double? CpuTemperatureCelsius,
    double? GpuTemperatureCelsius,
    IReadOnlyList<string> Notes)
{
    public string MemoryPercentText => MemoryPercent.HasValue ? $"{MemoryPercent.Value:0.0}%" : "未获取到";
    public string CpuPercentText => CpuPercent.HasValue ? $"{CpuPercent.Value:0.0}%" : "未获取到";

    public bool CpuAvailable => CpuPercent.HasValue;
    public bool GpuLoadAvailable => GpuPercent.HasValue;
    public bool CpuTemperatureAvailable => CpuTemperatureCelsius.HasValue;
    public bool GpuTemperatureAvailable => GpuTemperatureCelsius.HasValue;
}

/// <summary>可独立测试的纯计算逻辑，不依赖任何硬件或平台。</summary>
public static class HardwareMath
{
    public static double? Percent(long part, long total) =>
        total <= 0 ? null : Math.Clamp((double)part * 100d / total, 0d, 100d);

    public static double? PercentFromDelta(long busyDelta, long totalDelta) =>
        totalDelta <= 0 ? null : Math.Clamp((double)busyDelta * 100d / totalDelta, 0d, 100d);

    /// <summary>ACPI 温度是开尔文的 10 倍；明显超出物理范围的值视为无效。</summary>
    public static double? KelvinTenthsToCelsius(double raw)
    {
        if (double.IsNaN(raw) || double.IsInfinity(raw) || raw <= 0)
        {
            return null;
        }

        var celsius = raw / 10d - 273.15d;
        return celsius is < -50d or > 150d ? null : Math.Round(celsius, 1);
    }

    public static double? Celsius(double raw) =>
        double.IsNaN(raw) || double.IsInfinity(raw) || raw is < -50d or > 150d
            ? null
            : Math.Round(raw, 1);

    public static long Rate(long deltaBytes, TimeSpan elapsed)
    {
        var seconds = elapsed.TotalSeconds;
        return seconds <= 0 || deltaBytes <= 0 ? 0 : (long)Math.Min(deltaBytes / seconds, long.MaxValue);
    }

    public static string FormatRate(long bytesPerSec) =>
        bytesPerSec <= 0 ? "0 B/s" : HistoryService.FormatBytes(bytesPerSec) + "/s";
}
