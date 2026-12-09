using System.Globalization;
using System.Runtime.InteropServices;

namespace PCThinHelper.Core.Monitoring;

/// <summary>本机开机时长与参考基准。只读，纯 Win32 API，无 WMI 依赖。</summary>
public sealed record BootTimeInfo(
    TimeSpan UpTime,
    DateTimeOffset BootAt,
    bool IsSlow,
    string Suggestion);

public sealed class BootTimeService
{
    /// <summary>参考值：多数家用 Windows 机器开机到可用在 40 秒内。</summary>
    public static readonly TimeSpan ReasonableBoot = TimeSpan.FromSeconds(40);

    [DllImport("kernel32.dll", EntryPoint = "GetTickCount64")]
    private static extern ulong GetTickCount64();

    /// <summary>
    /// GetTickCount64 是系统启动以来的毫秒数，不受本机时钟调整影响。
    /// 注入 tickMs 便于测试。
    /// </summary>
    public BootTimeInfo Sample(ulong? tickMs = null)
    {
        var ticks = tickMs ?? GetTickCount64();
        var up = TimeSpan.FromMilliseconds(ticks);
        var bootAt = DateTimeOffset.UtcNow - up;
        var slow = up > ReasonableBoot;
        return new BootTimeInfo(
            up,
            bootAt,
            slow,
            slow
                ? $"已开机 {Format(up)}，超过 {ReasonableBoot.TotalSeconds:0} 秒参考值；可到「开机项」页检查自启程序"
                : $"已开机 {Format(up)}，处于正常范围");
    }

    public static string Format(TimeSpan value)
    {
        if (value.TotalHours >= 1)
        {
            return $"{(int)value.TotalHours} 小时 {value.Minutes:00} 分";
        }

        return value.TotalMinutes >= 1
            ? $"{(int)value.TotalMinutes} 分 {value.Seconds:00} 秒"
            : $"{value.TotalSeconds:0} 秒";
    }

    /// <summary>供 UI 显示的开机时刻（本地时间）。</summary>
    public static string BootAtText(BootTimeInfo info) =>
        info.BootAt.ToLocalTime().ToString("MM-dd HH:mm", CultureInfo.CurrentCulture);
}
