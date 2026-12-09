using PCThinHelper.Core.Configuration;
using Serilog;
using Serilog.Core;

namespace PCThinHelper.Core.Logging;

/// <summary>
/// 结构化日志：按天滚动，保留 90 天，仅写本机文件。
/// </summary>
public static class AppLogger
{
    private static bool _configured;

    public static ILogger Logger { get; private set; } = Log.Logger;

    public static void Configure(string? logDirectory = null)
    {
        if (_configured)
        {
            return;
        }

        var directory = string.IsNullOrWhiteSpace(logDirectory) ? AppPaths.LogsDirectory : logDirectory;
        Directory.CreateDirectory(directory);

        Logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .Enrich.FromLogContext()
            .WriteTo.File(
                Path.Combine(directory, "log-.txt"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 90,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {Message:lj}{NewLine}{Exception}")
            .CreateLogger();

        Log.Logger = Logger;
        _configured = true;
        Logger.Information("PCThinHelper 日志已初始化：{LogDirectory}", directory);
    }

    public static void CloseAndFlush()
    {
        if (_configured)
        {
            Log.CloseAndFlush();
            _configured = false;
        }
    }
}
