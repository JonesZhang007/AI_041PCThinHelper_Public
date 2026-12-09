using System.IO;
using System.Windows;
using System.Windows.Threading;
using PCThinHelper.Core.Cleanup;
using PCThinHelper.Core.Configuration;
using PCThinHelper.Core.Data;
using PCThinHelper.Core.Logging;
using PCThinHelper.Core.Notifications;
using PCThinHelper.Core.Scanning;
using PCThinHelper.ViewModels;

namespace PCThinHelper;

public partial class App : Application
{
    public static SqliteStore Store { get; private set; } = null!;

    public static SettingsService Settings { get; private set; } = null!;

    public static MainViewModel ViewModel { get; private set; } = null!;

    public static string StatusText { get; private set; } = string.Empty;

    protected override void OnStartup(StartupEventArgs e)
    {
        AppPaths.EnsureDirectories();
        AppLogger.Configure();

        // 任何一处漏掉的异常都不该让整个程序"点一下就没了"。
        // UI 线程异常记录后标记已处理，程序继续运行；后台异常只记录。
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        Store = SqliteStore.InitializeAsync().GetAwaiter().GetResult();
        Settings = SettingsService.CreateAsync(Store, AppPaths.DefaultSettingsFile).GetAwaiter().GetResult();

        var safety = new PathSafetyService();
        var hashCache = new HashCache();
        hashCache.LoadAsync(Store).GetAwaiter().GetResult();
        var scanner = new ScanCoordinator(
            Store,
            safety,
            Settings.GetBool("browser_cache_enabled", true),
            hashCache);
        var junk = new JunkScanner(safety, Settings.GetBool("browser_cache_enabled", true));
        var notifications = new NotificationService(Store, Settings);
        var executor = new RecycleBinCleanupExecutor(Store, safety);
        var cleanup = new CleanupService(Store, safety, executor);
        cleanup.MarkInterruptedOnStartupAsync().GetAwaiter().GetResult();
        var history = new HistoryService(Store);
        var largeStore = new LargeItemStore(Store);

        ViewModel = new MainViewModel(
            Store, Settings, scanner, junk, notifications, cleanup, history, largeStore,
            snapshotService: new ScanSnapshotService(Store));

        // 复用上次未处理的扫描结果：只恢复展示，不执行任何删除。
        ViewModel.RestoreLastScanAsync().GetAwaiter().GetResult();

        StatusText = $"数据库：{Store.DatabasePath}｜schema v{Store.GetSchemaVersionAsync().GetAwaiter().GetResult()}" +
                     $"｜磁盘告警阈值：{Settings.GetInt("disk_used_alert_percent", 90)}%";
        AppLogger.Logger.Information("应用启动完成：{Status}", StatusText);
        base.OnStartup(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        AppLogger.CloseAndFlush();
        base.OnExit(e);
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        LogCrash("UI 线程未处理异常", e.Exception);
        e.Handled = true;
        try
        {
            MessageBox.Show(
                "界面遇到一个问题，已跳过本次操作，程序继续运行。" + Environment.NewLine +
                "如果反复出现，请把日志发给开发者。" + Environment.NewLine + Environment.NewLine +
                e.Exception.Message,
                "PC瘦身助手",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        catch
        {
            // 连弹窗都失败时，日志是最后一条线索。
        }
    }

    private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        LogCrash($"后台线程未处理异常（IsTerminating={e.IsTerminating}）", e.ExceptionObject as Exception);
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        LogCrash("未观察的后台任务异常", e.Exception);
        e.SetObserved();
    }

    private static void LogCrash(string source, Exception? exception)
    {
        try
        {
            AppLogger.Logger?.Error(exception, "{Source}：{Message}", source, exception?.Message);
        }
        catch
        {
            // 日志器自身不可用时走文件兜底。
        }

        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "PCThinHelper");
            Directory.CreateDirectory(dir);
            File.AppendAllText(
                Path.Combine(dir, "crash.log"),
                $"{DateTimeOffset.Now:O} {source}{Environment.NewLine}{exception}{Environment.NewLine}{Environment.NewLine}");
        }
        catch
        {
            // 写日志失败不能让异常更大。
        }
    }
}
