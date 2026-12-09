using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace PCThinHelper.Core.Monitoring;

/// <summary>
/// 完全本地、只读的硬件采样。不联网、不写注册表、不调用任何第三方可执行程序。
/// 温度与 GPU 负载依赖系统/驱动提供的性能计数器，取不到时返回 null，由 UI 明确提示"未获取到"。
/// </summary>
public sealed class HardwareMonitor
{
    private long _previousIdle;
    private long _previousTotal;
    private long _previousSent;
    private long _previousReceived;
    private DateTimeOffset _previousAt;
    private string? _gpuName;

    public HardwareSnapshot Sample(bool includeSlowSensors = false)
    {
        var now = DateTimeOffset.UtcNow;
        var elapsed = _previousAt == default ? TimeSpan.Zero : now - _previousAt;
        var notes = new List<string>();

        var memory = ReadMemory(out var total, out var available, out var used);
        var cpu = ReadCpu(elapsed, out var cpuAvailable);
        var (sent, received) = ReadNetworkBytes();
        var sentRate = elapsed == TimeSpan.Zero ? 0 : HardwareMath.Rate(sent - _previousSent, elapsed);
        var receivedRate = elapsed == TimeSpan.Zero ? 0 : HardwareMath.Rate(received - _previousReceived, elapsed);

        _previousSent = sent;
        _previousReceived = received;
        _previousAt = now;
        if (!cpuAvailable)
        {
            notes.Add("CPU 使用率需要两次采样，稍后自动刷新");
        }

        if (memory is null)
        {
            notes.Add("无法读取物理内存信息");
        }

        var gpuName = _gpuName ??= ReadGpuName();
        double? gpuLoad = null;
        double? cpuTemp = null;
        double? gpuTemp = null;
        if (includeSlowSensors)
        {
            gpuLoad = ReadGpuLoad();
            cpuTemp = ReadCpuTemperature();
            gpuTemp = ReadGpuTemperature();
            if (gpuLoad is null)
            {
                notes.Add("GPU 负载未获取到：显卡驱动未提供性能计数器");
            }

            if (cpuTemp is null)
            {
                notes.Add("CPU 温度未获取到：主板未提供 ACPI 温度接口");
            }

            if (gpuTemp is null)
            {
                notes.Add("显卡温度未获取到：显卡驱动未提供温度计数器");
            }
        }

        return new HardwareSnapshot(
            now,
            cpu,
            total,
            available,
            used,
            memory,
            gpuName,
            gpuLoad,
            Math.Max(0, sentRate),
            Math.Max(0, receivedRate),
            cpuTemp,
            gpuTemp,
            notes);
    }

    private static double? ReadMemory(out long total, out long available, out long used)
    {
        total = available = used = 0;
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        var status = new Native.MemoryStatusEx { Length = (uint)Marshal.SizeOf<Native.MemoryStatusEx>() };
        if (!Native.GlobalMemoryStatusEx(ref status))
        {
            return null;
        }

        total = (long)status.TotalPhys;
        available = (long)status.AvailPhys;
        used = Math.Max(0, total - available);
        return HardwareMath.Percent(used, total);
    }

    private double? ReadCpu(TimeSpan elapsed, out bool available)
    {
        available = false;
        if (!OperatingSystem.IsWindows() || !Native.GetSystemTimes(out var idle, out var kernel, out var user))
        {
            return null;
        }

        var currentIdle = idle.Value;
        var currentTotal = kernel.Value + user.Value;
        if (_previousAt == default || currentTotal <= _previousTotal)
        {
            _previousIdle = currentIdle;
            _previousTotal = currentTotal;
            return null;
        }

        var totalDelta = currentTotal - _previousTotal;
        var busyDelta = totalDelta - (currentIdle - _previousIdle);
        _previousIdle = currentIdle;
        _previousTotal = currentTotal;
        if (elapsed.TotalSeconds < 0.05)
        {
            return null;
        }

        available = true;
        return HardwareMath.PercentFromDelta(busyDelta, totalDelta);
    }

    private static (long Sent, long Received) ReadNetworkBytes()
    {
        long sent = 0;
        long received = 0;
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up ||
                nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
            {
                continue;
            }

            try
            {
                var stats = nic.GetIPv4Statistics();
                sent += stats.BytesSent;
                received += stats.BytesReceived;
            }
            catch
            {
                // 单个网卡读取失败不影响其他网卡。
            }
        }

        return (sent, received);
    }

    private static string ReadGpuName()
    {
        if (!OperatingSystem.IsWindows())
        {
            return "非 Windows 平台";
        }

        try
        {
            const string baseKey = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
            using var root = Registry.LocalMachine.OpenSubKey(baseKey);
            if (root is null)
            {
                return "未识别";
            }

            foreach (var name in root.GetSubKeyNames()
                         .Where(n => n.All(char.IsDigit))
                         .OrderBy(n => n, StringComparer.Ordinal))
            {
                using var key = root.OpenSubKey(name);
                var description = key?.GetValue("DriverDesc") as string;
                if (!string.IsNullOrWhiteSpace(description))
                {
                    return description.Trim();
                }
            }
        }
        catch
        {
            return "未识别";
        }

        return "未识别";
    }

    private static double? ReadGpuLoad()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            var locatorType = Type.GetTypeFromProgID("WbemScripting.SWbemLocator");
            if (locatorType is null)
            {
                return null;
            }

            dynamic locator = Activator.CreateInstance(locatorType)!;
            dynamic service = locator.ConnectServer(".", @"root\CIMV2");
            dynamic counters = service.ExecQuery(
                "SELECT Name, UtilizationPercentage FROM Win32_PerfFormattedData_GPUPerformanceCounters_GPUEngine");
            var all = new List<double>();
            var threeD = new List<double>();
            foreach (dynamic counter in counters)
            {
                try
                {
                    var value = Convert.ToDouble(counter.UtilizationPercentage);
                    var name = counter.Name?.ToString() ?? string.Empty;
                    all.Add(value);
                    if (name.Contains("engtype_3D", StringComparison.OrdinalIgnoreCase))
                    {
                        threeD.Add(value);
                    }
                }
                catch
                {
                    // 忽略单个引擎。
                }
            }

            var source = threeD.Count > 0 ? threeD : all;
            return source.Count == 0 ? null : Math.Clamp(source.Average(), 0d, 100d);
        }
        catch
        {
            return null;
        }
    }

    private static double? ReadCpuTemperature()
    {
        var raw = WmiFirst(@"root\wmi", "SELECT CurrentTemperature FROM MsAcpi_ThermalZoneTemperature", "CurrentTemperature");
        return raw is null ? null : HardwareMath.KelvinTenthsToCelsius(Convert.ToDouble(raw));
    }

    private static double? ReadGpuTemperature()
    {
        var raw = WmiFirst(
            @"root\CIMV2",
            "SELECT Temperature FROM Win32_PerfFormattedData_GPUPerformanceCounters_GPUTemperature",
            "Temperature");
        return raw is null ? null : HardwareMath.Celsius(Convert.ToDouble(raw));
    }

    private static object? WmiFirst(string ns, string query, string property)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            var locatorType = Type.GetTypeFromProgID("WbemScripting.SWbemLocator");
            if (locatorType is null)
            {
                return null;
            }

            dynamic locator = Activator.CreateInstance(locatorType)!;
            dynamic service = locator.ConnectServer(".", ns);
            dynamic items = service.ExecQuery(query);
            foreach (dynamic item in items)
            {
                try
                {
                    return item.Properties_.Item(property).Value;
                }
                catch
                {
                    return null;
                }
            }
        }
        catch
        {
            return null;
        }

        return null;
    }

    private static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        internal struct FileTime
        {
            public uint Low;
            public uint High;

            public long Value => ((long)High << 32) | Low;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct MemoryStatusEx
        {
            public uint Length;
            public uint MemoryLoad;
            public ulong TotalPhys;
            public ulong AvailPhys;
            public ulong TotalPageFile;
            public ulong AvailPageFile;
            public ulong TotalVirtual;
            public ulong AvailVirtual;
            public ulong AvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx status);

        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern bool GetSystemTimes(out FileTime idle, out FileTime kernel, out FileTime user);
    }
}
