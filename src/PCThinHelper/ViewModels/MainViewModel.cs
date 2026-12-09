using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using PCThinHelper.Core;
using PCThinHelper.Core.Cleanup;
using PCThinHelper.Core.Configuration;
using PCThinHelper.Core.Data;
using PCThinHelper.Core.Monitoring;
using PCThinHelper.Core.Notifications;
using PCThinHelper.Core.RecycleBin;
using PCThinHelper.Core.Scanning;
using PCThinHelper.Core.Startup;

namespace PCThinHelper.ViewModels;

public sealed record DiskVm(string Name, double UsedPercent, string Text, bool IsAlert);

public sealed class JunkVm : ObservableObject
{
    public JunkVm(string category, string display, int count, long bytes, string risk, bool selected)
    {
        Category = category;
        Display = display;
        Count = count;
        Bytes = bytes;
        Risk = risk;
        _selected = selected;
    }

    public string Category { get; }

    public string Display { get; }

    public int Count { get; }

    public long Bytes { get; }

    public string Risk { get; }

    private bool _selected;

    public bool Selected
    {
        get => _selected;
        set => SetProperty(ref _selected, value);
    }

    public string SizeText => HistoryService.FormatBytes(Bytes);
}

public sealed class DuplicateFileVm : ObservableObject
{
    private bool _selected;
    private bool _excluded;
    private bool _isKeep;

    public DuplicateFileVm(string fullPath, long bytes, bool isKeep, DuplicateAdvice advice)
    {
        FullPath = fullPath;
        Bytes = bytes;
        _isKeep = isKeep;
        RoleText = advice.Role;
        Risk = advice.Risk;
        Advice = advice.Advice;
    }

    /// <summary>勾选 / 排除 / 保留项变化后通知所属组与页面刷新汇总。</summary>
    public Action? Changed { get; set; }

    public string FullPath { get; }

    public long Bytes { get; }

    public string SizeText => HistoryService.FormatBytes(Bytes);

    public string RoleText { get; }

    public string Risk { get; }

    public string RiskText => Risk switch
    {
        "high" => "高风险",
        "medium" => "需确认",
        _ => "低风险"
    };

    public string Advice { get; }

    public bool IsKeep
    {
        get => _isKeep;
        private set
        {
            if (SetProperty(ref _isKeep, value))
            {
                if (value && _selected)
                {
                    _selected = false;
                    OnPropertyChanged(nameof(Selected));
                }

                OnPropertyChanged(nameof(Selectable));
                Changed?.Invoke();
            }
        }
    }

    public bool Excluded
    {
        get => _excluded;
        set
        {
            if (SetProperty(ref _excluded, value))
            {
                if (value)
                {
                    Selected = false;
                }

                OnPropertyChanged(nameof(Selectable));
                Changed?.Invoke();
            }
        }
    }

    public bool Selectable => !IsKeep && !Excluded;

    public bool Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value) && value && !Selectable)
            {
                _selected = false;
                OnPropertyChanged(nameof(Selected));
                return;
            }

            Changed?.Invoke();
        }
    }

    public void SetKeep(bool value) => IsKeep = value;
}

public sealed class DuplicateVm : ObservableObject
{
    private readonly DuplicateGroup _group;
    private string _keepPath;
    private int _selectedCount;
    private long _selectedBytes;

    public DuplicateVm(DuplicateGroup group, Action? changed = null, string? keepPath = null)
    {
        _group = group;
        var suggested = DuplicateAdvisor.SuggestKeep(group);
        // 复核后重建列表时沿用用户手动指定的主文件；主文件已删除则回退到建议值。
        _keepPath = keepPath is not null
            && group.Files.Any(f => string.Equals(f.FullPath, keepPath, StringComparison.OrdinalIgnoreCase))
            ? keepPath
            : suggested;

        foreach (var file in group.Files)
        {
            var vm = new DuplicateFileVm(
                file.FullPath,
                file.Bytes,
                string.Equals(file.FullPath, suggested, StringComparison.OrdinalIgnoreCase),
                DuplicateAdvisor.Classify(file.FullPath))
            {
                Changed = () =>
                {
                    RefreshSelection();
                    changed?.Invoke();
                }
            };
            Files.Add(vm);
        }

        RefreshSelection();
    }

    public string Key => _group.Key;

    public ObservableCollection<DuplicateFileVm> Files { get; } = new();

    public string KeepPath => _keepPath;

    public int SelectedCount => _selectedCount;

    public long SelectedBytes => _selectedBytes;

    public string SelectionText => SelectedCount == 0
        ? "未选择"
        : $"已选 {SelectedCount} 项｜{HistoryService.FormatBytes(SelectedBytes)}";

    public long ReclaimBytes => Files
        .Where(f => !f.IsKeep && !f.Excluded)
        .Sum(f => f.Bytes);

    public string SizeText => HistoryService.FormatBytes(ReclaimBytes);

    public void SetKeep(string path)
    {
        _keepPath = path;
        foreach (var file in Files)
        {
            file.SetKeep(string.Equals(file.FullPath, path, StringComparison.OrdinalIgnoreCase));
        }

        OnPropertyChanged(nameof(KeepPath));
        OnPropertyChanged(nameof(SizeText));
        RefreshSelection();
    }

    public void SelectAll() => SetSelection(true);

    public void ClearSelection() => SetSelection(false);

    public void InvertSelection()
    {
        foreach (var file in Files.Where(f => f.Selectable))
        {
            file.Selected = !file.Selected;
        }
    }

    public DuplicateGroup ToGroup() => new(_group.Key, _group.Files, KeepPath);

    private void SetSelection(bool value)
    {
        foreach (var file in Files.Where(f => f.Selectable))
        {
            file.Selected = value;
        }
    }

    private void RefreshSelection()
    {
        var selected = Files.Where(f => f.Selected && f.Selectable).ToArray();
        SetProperty(ref _selectedCount, selected.Length);
        SetProperty(ref _selectedBytes, selected.Sum(f => f.Bytes));
        OnPropertyChanged(nameof(SelectionText));
        OnPropertyChanged(nameof(SizeText));
    }
}

public sealed class LargeVm : ObservableObject
{
    private readonly LargeItem _item;
    private string _denominator;

    public LargeVm(LargeItem item, string denominator)
    {
        _item = item;
        _denominator = denominator;
    }

    public string FullPath => _item.FullPath;

    public string Kind => _item.Kind;

    public long Bytes => _item.Bytes;

    public string SizeText => HistoryService.FormatBytes(Bytes);

    public string Overlap => _item.OverlapJson;

    public int FileCount => _item.FileCount;

    public int DirCount => _item.DirCount;

    public string RatioText => _item.RatioText(_denominator);

    public double RatioWidth => Math.Max(0, Math.Min(100, _item.GetRatio(_denominator) ?? 0)) * 2.6;

    public Brush TreemapBrush
    {
        get
        {
            var ratio = _item.GetRatio(_denominator) ?? 0;
            var color = ratio >= 40
                ? Color.FromRgb(0xFF, 0x9F, 0x43)
                : ratio >= 15
                    ? Color.FromRgb(0xE6, 0xC8, 0x6A)
                    : Color.FromRgb(0x4C, 0xAF, 0x9B);
            return new SolidColorBrush(color);
        }
    }

    public void SwitchDenominator(string denominator)
    {
        _denominator = denominator;
        OnPropertyChanged(nameof(RatioText));
        OnPropertyChanged(nameof(RatioWidth));
        OnPropertyChanged(nameof(TreemapBrush));
    }
}

/// <summary>硬件快照的界面投影：百分比给仪表盘，原始大小给文字，取不到就明确显示"未获取到"。</summary>
/// <summary>体检首页的待办项：描述问题 + 一键跳转到对应页面。</summary>
public sealed class CheckupItemVm
{
    public CheckupItemVm(string title, string detail, string severity, string targetPage)
    {
        Title = title;
        Detail = detail;
        Severity = severity;
        TargetPage = targetPage;
    }

    public string Title { get; }
    public string Detail { get; }
    public string Severity { get; }
    public string TargetPage { get; }
    public string SeverityText => Severity switch
    {
        "high" => "需处理",
        "medium" => "建议处理",
        _ => "正常"
    };
}

public sealed class HardwareVm
{
    public HardwareVm(HardwareSnapshot snapshot)
    {
        CapturedText = snapshot.CapturedAt.LocalDateTime.ToString("HH:mm:ss");

        MemoryValue = snapshot.MemoryPercent ?? 0d;
        MemoryCenter = snapshot.MemoryPercent.HasValue
            ? HistoryService.FormatBytes(snapshot.MemoryUsedBytes)
            : "—";
        MemorySub = $"共 {HistoryService.FormatBytes(snapshot.MemoryTotalBytes)}";
        MemoryDetail = $"可用 {HistoryService.FormatBytes(snapshot.MemoryAvailableBytes)}｜占用 {snapshot.MemoryPercentText}";

        CpuValue = snapshot.CpuPercent ?? 0d;
        CpuCenter = snapshot.CpuPercent.HasValue ? $"{snapshot.CpuPercent.Value:0}%" : "—";
        CpuSub = $"{Environment.ProcessorCount} 逻辑处理器";
        CpuDetail = snapshot.CpuPercent.HasValue ? $"当前负载 {snapshot.CpuPercent.Value:0.0}%" : "等待第二次采样";

        GpuValue = snapshot.GpuPercent ?? 0d;
        GpuCenter = snapshot.GpuPercent.HasValue ? $"{snapshot.GpuPercent.Value:0}%" : "—";
        GpuSub = snapshot.GpuName;
        GpuDetail = snapshot.GpuPercent.HasValue ? $"当前负载 {snapshot.GpuPercent.Value:0.0}%" : "未获取到，点「刷新传感器」重试";

        var totalRate = snapshot.NetworkReceivedBytesPerSec + snapshot.NetworkSentBytesPerSec;
        NetworkValue = Math.Clamp(totalRate / (10d * 1024d * 1024d) * 100d, 0d, 100d);
        NetworkCenter = HardwareMath.FormatRate(snapshot.NetworkReceivedBytesPerSec);
        NetworkSub = $"上传 {HardwareMath.FormatRate(snapshot.NetworkSentBytesPerSec)}";
        NetworkDetail = $"下载 {HardwareMath.FormatRate(snapshot.NetworkReceivedBytesPerSec)}｜上传 {HardwareMath.FormatRate(snapshot.NetworkSentBytesPerSec)}";

        CpuTemperatureText = snapshot.CpuTemperatureCelsius.HasValue
            ? $"{snapshot.CpuTemperatureCelsius.Value:0}°C"
            : "未获取到";
        GpuTemperatureText = snapshot.GpuTemperatureCelsius.HasValue
            ? $"{snapshot.GpuTemperatureCelsius.Value:0}°C"
            : "未获取到";
        NotesText = string.Join("；", snapshot.Notes);
    }

    public string CapturedText { get; }
    public double MemoryValue { get; }
    public string MemoryCenter { get; }
    public string MemorySub { get; }
    public string MemoryDetail { get; }
    public double CpuValue { get; }
    public string CpuCenter { get; }
    public string CpuSub { get; }
    public string CpuDetail { get; }
    public double GpuValue { get; }
    public string GpuCenter { get; }
    public string GpuSub { get; }
    public string GpuDetail { get; }
    public double NetworkValue { get; }
    public string NetworkCenter { get; }
    public string NetworkSub { get; }
    public string NetworkDetail { get; }
    public string CpuTemperatureText { get; }
    public string GpuTemperatureText { get; }
    public string NotesText { get; }
}

public sealed class MainViewModel : ObservableObject
{
    private readonly SqliteStore _store;
    private readonly SettingsService _settings;
    private readonly ScanCoordinator _scanner;
    private readonly JunkScanner _junk;
    private readonly NotificationService _notifications;
    private readonly CleanupService _cleanup;
    private readonly HistoryService _history;
    private readonly LargeItemStore _largeStore;
    private readonly ScanSnapshotService _snapshots;
    private string _selectedPresetId = ScanPresets.QuickId;
    private string _lastScanReusedText = string.Empty;
    private readonly StartupScanner _startup = new();
    private readonly StartupToggleService _startupToggle;
    private readonly List<StartupBackup> _startupBackups = new();

    private CancellationTokenSource? _scanCts;
    private ScanResult? _lastScan;
    private DirectoryTree? _tree;
    private CleanupManifest? _manifest;
    private FileEntry[] _pendingSelected = Array.Empty<FileEntry>();
    private readonly Stack<string> _drillStack = new();
    private string _breadcrumb = string.Empty;
    private string _currentPage = "Dashboard";
    private string _status = "就绪";
    private string _scanStage = string.Empty;
    private int _scanPercent;
    private string _scanDetail = string.Empty;
    private bool _isScanning;
    private string _denominator;
    private string _appDisplayName = "PC瘦身助手";
    private string _developerName = string.Empty;
    private string _developerPhone = string.Empty;
    private string _developerWeChat = string.Empty;
    private bool _allowLocalSqlite;
    private string _largeView = "list";
    private string _confirmStage = "None";
    private bool _pathsReviewed;
    private string _typedText = string.Empty;
    private bool _permanentWarning;
    private string _destination = "recycle";
    private string _cleanupSummary = string.Empty;
    private string _confirmError = string.Empty;
    private bool _isCleaning;
    private int _cleanupProgress;
    private string _cleanupDetail = string.Empty;
    private long _lastCleanupReportAt;
    private bool _cleanupIndeterminate;
    private long _cleanupStartedAt;
    private CancellationTokenSource? _cleanupCts;
    private string _startupSummary = "尚未读取开机项";
    private readonly IRecycleBinService _recycleBin;
    private string _recycleBinStage = "None";
    private string _recycleBinSummary = "尚未读取回收站";
    private string _recycleBinTypedText = string.Empty;
    private bool _recycleBinWarning;
    private string _recycleBinError = string.Empty;
    private string _recycleBinProgress = string.Empty;
    private bool _isEmptyingRecycleBin;
    private CancellationTokenSource? _recycleBinCts;
    private readonly HardwareMonitor _hardware = new();
    private readonly ProcessAnalyzer _processAnalyzer = new();
    private HardwareVm? _hardwareInfo;
    private string _hardwareSummary = "尚未采样硬件状态";
    private bool _isRefreshingHardware;
    private bool _hardwareFailed;
    private string _hardwareFailureText = string.Empty;
    private readonly ObservableCollection<ProcessInfo> _allProcesses = new();
    private string _processQuery = string.Empty;
    private string _processSort = "memory";
    private bool _processDescending = true;
    private string _processSummary = "尚未读取进程";
    private bool _isRefreshingProcesses;
    private bool _processFailed;
    private string _processFailureText = string.Empty;
    private bool _processLoaded;
    private ProcessInfo? _selectedProcess;
    private readonly BootTimeService _bootTime = new();
    private BootTimeInfo? _bootInfo;
    private bool _showAbnormalOnly;
    private string _checkupSummary = "正在汇总电脑状态…";
    private bool _isRefreshingCheckup;
    private string _junkResultText = "尚未扫描，点「一键扫描」生成垃圾清单";
    private string _duplicateResultText = "尚未扫描，点「一键扫描」生成重复文件清单";
    private readonly ProcessTerminationService _terminator;
    private ProcessInfo? _terminationTarget;
    private string _terminationStage = "None";
    private string _terminationSummary = string.Empty;
    private string _terminationError = string.Empty;
    private string _terminationTypedText = string.Empty;
    private bool _terminationWarning;
    private bool _isTerminating;
    private ProcessTreeInfo? _terminationTree;
    private string _startupToggleStage = "None";
    private string _startupToggleSummary = string.Empty;
    private string _startupToggleError = string.Empty;
    private string _startupToggleTypedText = string.Empty;
    private bool _startupToggleWarning;
    private bool _isTogglingStartup;
    private string _startupToggleAction = "disable";
    private StartupItem? _startupToggleItem;
    private StartupBackup? _startupToggleBackup;
    private int _monitorTicks;
    private DispatcherTimer? _monitorTimer;

    public MainViewModel(
        SqliteStore store,
        SettingsService settings,
        ScanCoordinator scanner,
        JunkScanner junk,
        NotificationService notifications,
        CleanupService cleanup,
        HistoryService history,
        LargeItemStore largeStore,
        IRecycleBinService? recycleBin = null,
        HardwareMonitor? hardware = null,
        ProcessAnalyzer? processAnalyzer = null,
        ProcessTerminationService? terminator = null,
        StartupToggleService? startupToggle = null,
        ScanSnapshotService? snapshotService = null)
    {
        _store = store;
        _settings = settings;
        _scanner = scanner;
        _junk = junk;
        _notifications = notifications;
        _cleanup = cleanup;
        _history = history;
        _largeStore = largeStore;
        _snapshots = snapshotService ?? new ScanSnapshotService(store);
        _recycleBin = recycleBin ?? new WindowsRecycleBinService();
        _denominator = settings.GetString("ratio_denominator", "disk_used");
        _appDisplayName = settings.GetString("app_display_name", "PC瘦身助手");
        _developerName = settings.GetString("developer_name", string.Empty);
        _developerPhone = settings.GetString("developer_phone", string.Empty);
        _developerWeChat = settings.GetString("developer_wechat", string.Empty);
        _allowLocalSqlite = settings.GetBool("allow_local_sqlite", false);
        _selectedPresetId = settings.GetString("scan_preset", ScanPresets.QuickId);

        NavigateCommand = new RelayCommand(p => CurrentPage = MapPage(p?.ToString() ?? "Dashboard"));
        ScanCommand = new RelayCommand(_ => Scan(), _ => !IsScanning);
        CancelScanCommand = new RelayCommand(_ => _scanCts?.Cancel(), _ => IsScanning);
        ReviewJunkCommand = new RelayCommand(_ => ReviewJunk(), _ => _lastScan is not null);
        ReviewDuplicatesCommand = new RelayCommand(_ => ReviewDuplicates(), _ => _lastScan is not null);
        ReviewSelectedDuplicatesCommand = new RelayCommand(
            _ => ReviewSelectedDuplicates(), _ => Duplicates.Any(g => g.SelectedCount > 0));
        SelectAllDuplicatesCommand = new RelayCommand(_ => SelectAllDuplicates(), _ => Duplicates.Count > 0);
        InvertDuplicatesCommand = new RelayCommand(_ => InvertDuplicates(), _ => Duplicates.Count > 0);
        ClearDuplicateSelectionCommand = new RelayCommand(_ => ClearDuplicateSelection(), _ => Duplicates.Any(g => g.SelectedCount > 0));
        DeleteDuplicateFileCommand = new RelayCommand(p => DeleteDuplicateFile(p as DuplicateFileVm), _ => _lastScan is not null);
        ExcludeDuplicateFileCommand = new RelayCommand(p => ExcludeDuplicateFile(p as DuplicateFileVm));
        SetDuplicateKeepCommand = new RelayCommand(p => SetDuplicateKeep(p as DuplicateFileVm));
        SwitchDenominatorCommand = new RelayCommand(p => SwitchDenominator(p?.ToString() ?? "disk_used"));
        SwitchLargeViewCommand = new RelayCommand(p => LargeView = p?.ToString() ?? "list");
        DrillIntoCommand = new RelayCommand(p => DrillInto(p?.ToString() ?? string.Empty));
        DrillBackCommand = new RelayCommand(_ => DrillBack(), _ => _drillStack.Count > 0);
        CopyPathCommand = new RelayCommand(p => CopyPath(p?.ToString() ?? string.Empty));
        OpenFolderCommand = new RelayCommand(p => OpenFolder(p?.ToString() ?? string.Empty));
        ExcludePathCommand = new RelayCommand(p => ExcludePath(p?.ToString() ?? string.Empty));
        StartCleanupCommand = new RelayCommand(_ => StartCleanup(), _ => _manifest is not null && !_isCleaning);
        Confirm1Command = new RelayCommand(_ => Confirm1(), _ => PathsReviewed && _manifest is not null && !_isCleaning);
        Confirm2Command = new RelayCommand(_ => Confirm2(), _ => CanConfirm2());
        CancelConfirmCommand = new RelayCommand(_ => CancelConfirm());
        CloseResultCommand = new RelayCommand(_ => CloseResult());
        OpenRecycleBinCommand = new RelayCommand(_ => OpenRecycleBin(), _ => !_isEmptyingRecycleBin);
        RecycleBinNextCommand = new RelayCommand(_ => RecycleBinNext(), _ => _recycleBinWarning && !_isEmptyingRecycleBin);
        RecycleBinConfirmCommand = new RelayCommand(_ => RecycleBinConfirm(), _ => CanEmptyRecycleBin());
        CancelRecycleBinEmptyCommand = new RelayCommand(_ => CancelRecycleBinEmpty(), _ => _isEmptyingRecycleBin);
        CancelRecycleBinCommand = new RelayCommand(_ => CancelRecycleBin());
        DismissCommand = new RelayCommand(p => Dismiss(p as NotificationCard));
        SuppressCommand = new RelayCommand(p => Suppress(p as NotificationCard));
        LoadHistoryCommand = new RelayCommand(_ => LoadHistory());
        SaveSettingsCommand = new RelayCommand(_ => SaveSettings());
        ResetSuppressionsCommand = new RelayCommand(_ => ResetSuppressions());
        LoadStartupCommand = new RelayCommand(_ => LoadStartup());
        RefreshHardwareCommand = new RelayCommand(_ => RefreshHardware(false), _ => !_isRefreshingHardware);
        RefreshSensorsCommand = new RelayCommand(_ => RefreshHardware(true), _ => !_isRefreshingHardware);
        RefreshProcessesCommand = new RelayCommand(_ => RefreshProcesses(), _ => !_isRefreshingProcesses);
        SetProcessSortCommand = new RelayCommand(p => SetProcessSort(p?.ToString() ?? "memory"));
        OpenProcessFolderCommand = new RelayCommand(p => OpenFolder((p as ProcessInfo)?.Path ?? string.Empty));
        CopyProcessPathCommand = new RelayCommand(p => CopyPath((p as ProcessInfo)?.Path ?? string.Empty));
        BeginTerminateCommand = new RelayCommand(p => BeginTerminate(p as ProcessInfo));
        TerminationNextCommand = new RelayCommand(_ => TerminationNext(), _ => _terminationWarning && !_isTerminating);
        TerminationConfirmCommand = new RelayCommand(_ => TerminationConfirm(), _ => CanTerminateConfirm());
        CancelTerminationCommand = new RelayCommand(_ => CancelTermination());
        BeginDisableStartupCommand = new RelayCommand(p => BeginDisableStartup(p as StartupItem));
        BeginRestoreStartupCommand = new RelayCommand(p => BeginRestoreStartup(p as StartupBackup));
        StartupToggleNextCommand = new RelayCommand(_ => StartupToggleNext(), _ => _startupToggleWarning && !_isTogglingStartup);
        StartupToggleConfirmCommand = new RelayCommand(_ => StartupToggleConfirm(), _ => CanStartupToggleConfirm());
        CancelStartupToggleCommand = new RelayCommand(_ => CancelStartupToggle());
        RefreshCheckupCommand = new RelayCommand(_ => RefreshCheckupFull(), _ => !_isRefreshingCheckup);
        RefreshJunkResultCommand = new RelayCommand(_ => RevalidateJunkResult(), _ => _lastScan is not null);
        RefreshDuplicateResultCommand = new RelayCommand(_ => RefreshDuplicateResult(), _ => _lastScan is not null);
        ToggleAbnormalOnlyCommand = new RelayCommand(_ => ShowAbnormalOnly = !ShowAbnormalOnly);

        _hardware = hardware ?? new HardwareMonitor();
        _processAnalyzer = processAnalyzer ?? new ProcessAnalyzer();
        _terminator = terminator ?? new ProcessTerminationService();
        _startupToggle = startupToggle ?? new StartupToggleService();
        StartMonitorTimer();
        RefreshCheckup();
    }

    public ObservableCollection<DiskVm> Disks { get; } = new();

    public ObservableCollection<JunkVm> JunkGroups { get; } = new();

    public ObservableCollection<DuplicateVm> Duplicates { get; } = new();

    public ObservableCollection<LargeVm> LargeFiles { get; } = new();

    public ObservableCollection<LargeVm> LargeFolders { get; } = new();

    public ObservableCollection<NotificationCard> Popups { get; } = new();

    public ObservableCollection<NotificationCard> Banners { get; } = new();

    public ObservableCollection<string> ReviewPaths { get; } = new();

    public ObservableCollection<string> TopPaths { get; } = new();

    public ObservableCollection<Core.Data.CleanupHistoryRow> CleanupHistory { get; } = new();

    public ObservableCollection<Core.Data.ScanHistoryRow> ScanHistory { get; } = new();

    public ObservableCollection<StartupItem> StartupItems { get; } = new();

    public string StartupSummary
    {
        get => _startupSummary;
        private set => SetProperty(ref _startupSummary, value);
    }

    public HardwareVm? HardwareInfo
    {
        get => _hardwareInfo;
        private set
        {
            if (SetProperty(ref _hardwareInfo, value))
            {
                OnPropertyChanged(nameof(HardwareStatusText));
                OnPropertyChanged(nameof(ShowHardwarePlaceholder));
            }
        }
    }

    public string HardwareSummary
    {
        get => _hardwareSummary;
        private set => SetProperty(ref _hardwareSummary, value);
    }

    /// <summary>硬件监控页的统一状态提示：未采样 / 采集中 / 失败，避免按钮禁用时界面像卡死。</summary>
    public string HardwareStatusText
    {
        get
        {
            if (_hardwareInfo is not null)
            {
                return _hardwareSummary;
            }

            if (_hardwareFailed)
            {
                return _hardwareFailureText;
            }

            return _isRefreshingHardware
                ? "正在加载硬件状态，请稍候…（首次读取 GPU / 温度可能需要几秒）"
                : "尚未加载硬件状态，点「刷新传感器」开始采集";
        }
    }

    /// <summary>仪表盘是否显示"加载中"占位层：仅在尚无数据时显示。</summary>
    public bool ShowHardwarePlaceholder => _hardwareInfo is null;

    public bool IsRefreshingHardware
    {
        get => _isRefreshingHardware;
        private set
        {
            if (SetProperty(ref _isRefreshingHardware, value))
            {
                RefreshCommands();
                OnPropertyChanged(nameof(HardwareStatusText));
                OnPropertyChanged(nameof(ShowHardwarePlaceholder));
            }
        }
    }

    public ObservableCollection<ProcessInfo> ProcessRows { get; } = new();

    public ObservableCollection<ProcessGroup> MemoryBuckets { get; } = new();

    public string ProcessQuery
    {
        get => _processQuery;
        set
        {
            if (SetProperty(ref _processQuery, value))
            {
                ApplyProcessFilter();
            }
        }
    }

    public string ProcessSortBy
    {
        get => _processSort;
        private set => SetProperty(ref _processSort, value);
    }

    public bool ProcessDescending
    {
        get => _processDescending;
        private set => SetProperty(ref _processDescending, value);
    }

    public string ProcessSummary
    {
        get => _processSummary;
        private set => SetProperty(ref _processSummary, value);
    }

    /// <summary>进程分析页的统一状态提示：未加载 / 加载中 / 失败。</summary>
    public string ProcessStatusText
    {
        get
        {
            if (_processLoaded)
            {
                return _processSummary;
            }

            if (_processFailed)
            {
                return _processFailureText;
            }

            return _isRefreshingProcesses
                ? "正在加载进程列表，请稍候…"
                : "尚未加载进程列表，点「刷新」开始读取";
        }
    }

    /// <summary>进程内存聚合卡片是否显示占位层：仅在尚未成功加载时。</summary>
    public bool ShowProcessPlaceholder => !_processLoaded;

    public ProcessInfo? SelectedProcess
    {
        get => _selectedProcess;
        set
        {
            if (SetProperty(ref _selectedProcess, value))
            {
                OnPropertyChanged(nameof(CanTerminateSelected));
                OnPropertyChanged(nameof(TerminationProtectionReason));
                BeginTerminateCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string TerminationStage
    {
        get => _terminationStage;
        private set => SetProperty(ref _terminationStage, value);
    }

    public string TerminationSummary
    {
        get => _terminationSummary;
        private set => SetProperty(ref _terminationSummary, value);
    }

    public string TerminationError
    {
        get => _terminationError;
        private set => SetProperty(ref _terminationError, value);
    }

    public string TerminationTypedText
    {
        get => _terminationTypedText;
        set
        {
            if (SetProperty(ref _terminationTypedText, value))
            {
                TerminationConfirmCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool TerminationWarning
    {
        get => _terminationWarning;
        set
        {
            if (SetProperty(ref _terminationWarning, value))
            {
                TerminationNextCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>右键菜单是否允许结束选中的进程：受保护进程返回 false 并给出原因。</summary>
    public bool CanTerminateSelected
    {
        get
        {
            var target = _terminationTarget ?? SelectedProcess;
            return target is not null && IsTerminable(target).Allowed;
        }
    }

    public string TerminationProtectionReason
    {
        get
        {
            var target = _terminationTarget ?? SelectedProcess;
            return target is null ? string.Empty : IsTerminable(target).Reason;
        }
    }

    public bool IsRefreshingProcesses
    {
        get => _isRefreshingProcesses;
        private set
        {
            if (SetProperty(ref _isRefreshingProcesses, value))
            {
                RefreshCommands();
                OnPropertyChanged(nameof(ProcessStatusText));
                OnPropertyChanged(nameof(ShowProcessPlaceholder));
            }
        }
    }

    public IReadOnlyList<string> Pages { get; } = new[]
    {
        "Dashboard", "Junk", "Duplicate", "LargeItems", "Startup", "Hardware", "Processes", "Review", "History", "VersionLog", "Settings"
    };

    public string CurrentPage
    {
        get => _currentPage;
        set
        {
            if (SetProperty(ref _currentPage, value))
            {
                RefreshCommands();
                if (value == "Hardware")
                {
                    RefreshHardware(true);
                }
                else if (value == "Processes")
                {
                    RefreshProcesses();
                }
            }
        }
    }

    public string Status
    {
        get => _status;
        set => SetProperty(ref _status, value);
    }

    public string ScanStage
    {
        get => _scanStage;
        set => SetProperty(ref _scanStage, value);
    }

    public int ScanPercent
    {
        get => _scanPercent;
        set => SetProperty(ref _scanPercent, value);
    }

    public string ScanDetail
    {
        get => _scanDetail;
        set => SetProperty(ref _scanDetail, value);
    }

    public bool IsScanning
    {
        get => _isScanning;
        set
        {
            if (SetProperty(ref _isScanning, value))
            {
                OnPropertyChanged(nameof(ScanButtonTip));
                RefreshCommands();
            }
        }
    }

    public string ScanButtonTip => IsScanning
        ? "扫描进行中，请勿重复点击"
        : SelectedPreset.Description;

    public IReadOnlyList<ScanPreset> Presets => ScanPresets.All;

    public ScanPreset SelectedPreset => ScanPresets.Find(_selectedPresetId);

    public string SelectedPresetId
    {
        get => _selectedPresetId;
        set
        {
            if (!SetProperty(ref _selectedPresetId, value))
            {
                return;
            }

            _settings.SetAsync("scan_preset", value).GetAwaiter().GetResult();
            OnPropertyChanged(nameof(SelectedPreset));
            OnPropertyChanged(nameof(ScanButtonTip));

            // 切换预设直接复用该档上次的缓存结果，不必重扫。
            if (!IsScanning)
            {
                _ = RestoreLastScanAsync();
            }
        }
    }

    /// <summary>启动时若复用了上次扫描结果，这里显示时间与文件数。</summary>
    public string LastScanReusedText
    {
        get => _lastScanReusedText;
        set => SetProperty(ref _lastScanReusedText, value);
    }

    // ── 一键体检首页 ──────────────────────────────────────────────
    public ObservableCollection<CheckupItemVm> CheckupItems { get; } = new();

    public string CheckupSummary
    {
        get => _checkupSummary;
        private set => SetProperty(ref _checkupSummary, value);
    }

    /// <summary>体检刷新中：按钮禁用并显示状态，避免"点了没反应"。</summary>
    public bool IsRefreshingCheckup
    {
        get => _isRefreshingCheckup;
        private set => SetProperty(ref _isRefreshingCheckup, value);
    }

    /// <summary>垃圾页结果的时间戳与是否复核过，用户一眼能看出数据新旧。</summary>
    public string JunkResultText
    {
        get => _junkResultText;
        private set => SetProperty(ref _junkResultText, value);
    }

    /// <summary>重复文件页结果的时间戳与清理后的复核状态。</summary>
    public string DuplicateResultText
    {
        get => _duplicateResultText;
        private set => SetProperty(ref _duplicateResultText, value);
    }

    public string BootTimeText => _bootInfo is null
        ? "开机耗时：读取中"
        : $"已开机 {BootTimeService.Format(_bootInfo.UpTime)}｜开机于 {BootTimeService.BootAtText(_bootInfo)}"
          + (_bootInfo.IsSlow ? "（偏慢）" : "（正常）");

    public bool IsBootSlow => _bootInfo?.IsSlow ?? false;

    public string StartupBadgeText => StartupItems.Count == 0
        ? "开机项"
        : $"开机项 ({StartupItems.Count})";

    public bool ShowAbnormalOnly
    {
        get => _showAbnormalOnly;
        set
        {
            if (SetProperty(ref _showAbnormalOnly, value))
            {
                ApplyProcessFilter();
            }
        }
    }

    public int AbnormalProcessCount => _allProcesses.Count(p => p.IsAbnormal);

    public bool HasAbnormalProcesses => AbnormalProcessCount > 0;

    /// <summary>标题栏与侧边栏徽标使用的短版本号，由程序集版本生成。</summary>
    public static string AppVersion { get; } = FormatVersion(typeof(MainViewModel).Assembly.GetName().Version);

    public string AppTitle => $"{AppDisplayName} {AppVersion}";

    /// <summary>设置页展示的版本日志，直接来自随程序嵌入的 A_Doc/CHANGELOG.md。</summary>
    public static string VersionLog { get; } = LoadVersionLog();

    private static string FormatVersion(Version? version) =>
        version is null ? "v1.0.0" : $"v{version.Major}.{version.Minor}.{version.Build}";

    private static string LoadVersionLog()
    {
        using var stream = typeof(MainViewModel).Assembly
            .GetManifestResourceStream("PCThinHelper.CHANGELOG.md");
        if (stream is null)
        {
            return "（版本日志未嵌入）";
        }

        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Trim();
    }

    public string Denominator
    {
        get => _denominator;
        set => SetProperty(ref _denominator, value);
    }

    public string AppDisplayName
    {
        get => _appDisplayName;
        set
        {
            if (SetProperty(ref _appDisplayName, value))
            {
                OnPropertyChanged(nameof(AppTitle));
            }
        }
    }

    public string DeveloperName
    {
        get => _developerName;
        set => SetProperty(ref _developerName, value);
    }

    public string DeveloperPhone
    {
        get => _developerPhone;
        set => SetProperty(ref _developerPhone, value);
    }

    public string DeveloperWeChat
    {
        get => _developerWeChat;
        set => SetProperty(ref _developerWeChat, value);
    }

    /// <summary>只控制开发者联系信息是否写入本机 SQLite；扫描/历史等核心数据仍使用本地库。</summary>
    public bool AllowLocalSqlite
    {
        get => _allowLocalSqlite;
        set => SetProperty(ref _allowLocalSqlite, value);
    }

    public string LargeView
    {
        get => _largeView;
        set
        {
            if (SetProperty(ref _largeView, value))
            {
                OnPropertyChanged(nameof(IsTreemap));
            }
        }
    }

    public bool IsTreemap => LargeView == "treemap";

    public string ConfirmStage
    {
        get => _confirmStage;
        set => SetProperty(ref _confirmStage, value);
    }

    public bool PathsReviewed
    {
        get => _pathsReviewed;
        set { if (SetProperty(ref _pathsReviewed, value)) RefreshCommands(); }
    }

    public string TypedText
    {
        get => _typedText;
        set { if (SetProperty(ref _typedText, value)) RefreshCommands(); }
    }

    public bool PermanentWarning
    {
        get => _permanentWarning;
        set { if (SetProperty(ref _permanentWarning, value)) RefreshCommands(); }
    }

    private bool CanConfirm2()
    {
        if (_manifest is null || _isCleaning)
        {
            return false;
        }

        var destination = Destination == "permanent"
            ? CleanupDestination.Permanent
            : CleanupDestination.RecycleBin;
        if (!CleanupService.ValidateTypedText(TypedText, destination))
        {
            return false;
        }

        return destination != CleanupDestination.Permanent || PermanentWarning;
    }

    private static string MapPage(string target) => target switch
    {
        nameof(NotificationTarget.DashboardJunk) => "Junk",
        nameof(NotificationTarget.DuplicateView) => "Duplicate",
        nameof(NotificationTarget.LargeItemsView) => "LargeItems",
        _ => target
    };

    public string Destination
    {
        get => _destination;
        set => SetProperty(ref _destination, value);
    }

    public string CleanupSummary
    {
        get => _cleanupSummary;
        set => SetProperty(ref _cleanupSummary, value);
    }

    public bool IsCleaning
    {
        get => _isCleaning;
        set
        {
            if (SetProperty(ref _isCleaning, value))
            {
                RefreshCommands();
            }
        }
    }

    public int CleanupProgress
    {
        get => _cleanupProgress;
        set => SetProperty(ref _cleanupProgress, value);
    }

    /// <summary>
    /// 进度条不确定态：清理刚启动、整数百分比长期为 0 时显示滚动动画，
    /// 明确告诉用户"正在干活"，配合 CleanupDetail 的绝对计数避免误判卡死。
    /// </summary>
    public bool CleanupIndeterminate
    {
        get => _cleanupIndeterminate;
        set => SetProperty(ref _cleanupIndeterminate, value);
    }

    public string CleanupDetail
    {
        get => _cleanupDetail;
        set => SetProperty(ref _cleanupDetail, value);
    }

    public string RecycleBinStage
    {
        get => _recycleBinStage;
        set => SetProperty(ref _recycleBinStage, value);
    }

    public string RecycleBinSummary
    {
        get => _recycleBinSummary;
        set => SetProperty(ref _recycleBinSummary, value);
    }

    public string RecycleBinTypedText
    {
        get => _recycleBinTypedText;
        set
        {
            if (SetProperty(ref _recycleBinTypedText, value))
            {
                RefreshCommands();
            }
        }
    }

    public bool RecycleBinWarning
    {
        get => _recycleBinWarning;
        set
        {
            if (SetProperty(ref _recycleBinWarning, value))
            {
                RefreshCommands();
            }
        }
    }

    public string RecycleBinError
    {
        get => _recycleBinError;
        set => SetProperty(ref _recycleBinError, value);
    }

    /// <summary>清空过程中的实时进度，避免大回收站看起来「点了没反应」。</summary>
    public string RecycleBinProgress
    {
        get => _recycleBinProgress;
        set => SetProperty(ref _recycleBinProgress, value);
    }

    public bool IsEmptyingRecycleBin
    {
        get => _isEmptyingRecycleBin;
        set
        {
            if (SetProperty(ref _isEmptyingRecycleBin, value))
            {
                RefreshCommands();
            }
        }
    }

    private bool CanEmptyRecycleBin() =>
        !_isEmptyingRecycleBin
        && _recycleBinWarning
        && string.Equals(_recycleBinTypedText.Trim(), "清空回收站", StringComparison.Ordinal);

    /// <summary>确认弹层内的错误提示。状态机拒绝时必须在这里可见，不能只写底部状态栏。</summary>
    public string ConfirmError
    {
        get => _confirmError;
        set => SetProperty(ref _confirmError, value);
    }

    public string DuplicateSelectionText
    {
        get
        {
            var count = Duplicates.Sum(g => g.SelectedCount);
            var bytes = Duplicates.Sum(g => g.SelectedBytes);
            return count == 0
                ? "未选择副本，可逐项勾选或点单个文件的「删除」"
                : $"已选 {count} 项｜{HistoryService.FormatBytes(bytes)}";
        }
    }

    public string Breadcrumb
    {
        get => _breadcrumb;
        set => SetProperty(ref _breadcrumb, value);
    }

    public string RequiredConfirmText => CleanupService.RequiredText(
        Destination == "permanent" ? CleanupDestination.Permanent : CleanupDestination.RecycleBin);

    public string AboutText
    {
        get
        {
            var dev = string.IsNullOrWhiteSpace(_developerName) ? string.Empty : $"｜开发者：{_developerName}";
            return $"{AppDisplayName} {AppVersion}{dev}｜运行时 .NET {Environment.Version}｜本地组件：Microsoft.Data.Sqlite、Serilog｜零联网、零遥测、零账号";
        }
    }

    public int DiskAlertPercent
    {
        get => _settings.GetInt("disk_used_alert_percent", 90);
        set => _settings.SetAsync("disk_used_alert_percent", value.ToString()).GetAwaiter().GetResult();
    }

    public long DuplicateAlertBytes
    {
        get => _settings.GetLong("duplicate_alert_bytes", 1024L * 1024 * 1024);
        set => _settings.SetAsync("duplicate_alert_bytes", value.ToString()).GetAwaiter().GetResult();
    }

    public long LargeFileBytes
    {
        get => _settings.GetLong("large_file_bytes", 2L * 1024 * 1024 * 1024);
        set => _settings.SetAsync("large_file_bytes", value.ToString()).GetAwaiter().GetResult();
    }

    public RelayCommand NavigateCommand { get; }
    public RelayCommand ScanCommand { get; }
    public RelayCommand CancelScanCommand { get; }
    public RelayCommand ReviewJunkCommand { get; }
    public RelayCommand ReviewDuplicatesCommand { get; }
    public RelayCommand ReviewSelectedDuplicatesCommand { get; }
    public RelayCommand SelectAllDuplicatesCommand { get; }
    public RelayCommand InvertDuplicatesCommand { get; }
    public RelayCommand ClearDuplicateSelectionCommand { get; }
    public RelayCommand DeleteDuplicateFileCommand { get; }
    public RelayCommand ExcludeDuplicateFileCommand { get; }
    public RelayCommand SetDuplicateKeepCommand { get; }
    public RelayCommand SwitchDenominatorCommand { get; }
    public RelayCommand SwitchLargeViewCommand { get; }
    public RelayCommand DrillIntoCommand { get; }

    public RelayCommand DrillBackCommand { get; }
    public RelayCommand CopyPathCommand { get; }
    public RelayCommand OpenFolderCommand { get; }
    public RelayCommand ExcludePathCommand { get; }
    public RelayCommand StartCleanupCommand { get; }
    public RelayCommand Confirm1Command { get; }
    public RelayCommand Confirm2Command { get; }
    public RelayCommand CancelConfirmCommand { get; }
    public RelayCommand CloseResultCommand { get; }
    public RelayCommand OpenRecycleBinCommand { get; }
    public RelayCommand RecycleBinNextCommand { get; }
    public RelayCommand RecycleBinConfirmCommand { get; }
    public RelayCommand CancelRecycleBinEmptyCommand { get; }
    public RelayCommand CancelRecycleBinCommand { get; }
    public RelayCommand DismissCommand { get; }
    public RelayCommand SuppressCommand { get; }
    public RelayCommand LoadHistoryCommand { get; }
    public RelayCommand SaveSettingsCommand { get; }
    public RelayCommand ResetSuppressionsCommand { get; }
    public RelayCommand LoadStartupCommand { get; }
    public RelayCommand RefreshHardwareCommand { get; }
    public RelayCommand RefreshSensorsCommand { get; }
    public RelayCommand RefreshProcessesCommand { get; }
    public RelayCommand SetProcessSortCommand { get; }
    public RelayCommand OpenProcessFolderCommand { get; }
    public RelayCommand CopyProcessPathCommand { get; }
    public RelayCommand BeginTerminateCommand { get; }
    public RelayCommand TerminationNextCommand { get; }
    public RelayCommand TerminationConfirmCommand { get; }
    public RelayCommand CancelTerminationCommand { get; }
    public RelayCommand RefreshCheckupCommand { get; }
    public RelayCommand RefreshJunkResultCommand { get; }
    public RelayCommand RefreshDuplicateResultCommand { get; }
    public RelayCommand ToggleAbnormalOnlyCommand { get; }
    public RelayCommand BeginDisableStartupCommand { get; }
    public RelayCommand BeginRestoreStartupCommand { get; }
    public RelayCommand StartupToggleNextCommand { get; }
    public RelayCommand StartupToggleConfirmCommand { get; }
    public RelayCommand CancelStartupToggleCommand { get; }

    public ObservableCollection<StartupBackup> DisabledStartupItems { get; } = new();

    public bool HasDisabledStartupItems => DisabledStartupItems.Count > 0;

    /// <summary>进程结束确认页展示的进程树摘要（主进程 + 子进程）。</summary>
    public string TerminationTreeText => _terminationTree?.Summary ?? string.Empty;

    public string StartupToggleStage
    {
        get => _startupToggleStage;
        private set => SetProperty(ref _startupToggleStage, value);
    }

    public string StartupToggleSummary
    {
        get => _startupToggleSummary;
        private set => SetProperty(ref _startupToggleSummary, value);
    }

    public string StartupToggleError
    {
        get => _startupToggleError;
        private set => SetProperty(ref _startupToggleError, value);
    }

    public string StartupToggleTypedText
    {
        get => _startupToggleTypedText;
        set
        {
            if (SetProperty(ref _startupToggleTypedText, value))
            {
                StartupToggleConfirmCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool StartupToggleWarning
    {
        get => _startupToggleWarning;
        set
        {
            if (SetProperty(ref _startupToggleWarning, value))
            {
                StartupToggleNextCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>当前动作对应的精确输入提示：禁用开机项 / 恢复开机项。</summary>
    public string StartupToggleRequiredText =>
        string.Equals(_startupToggleAction, "restore", StringComparison.Ordinal) ? "恢复开机项" : "禁用开机项";

    private async void Scan()
    {
        var scanClock = Stopwatch.StartNew();
        try
        {
            IsScanning = true;
            Status = "正在扫描…";
            ScanDetail = "准备中…";
            LastScanReusedText = string.Empty;
            _scanCts?.Dispose();
            _scanCts = new CancellationTokenSource();

            var preset = SelectedPreset;
            var roots = preset.Roots.Count > 0
                ? preset.Roots.ToArray()
                : new[] { Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) };
            var excludes = _settings.GetString("exclude_paths")
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var options = new ScanOptions(
                roots,
                excludes,
                _settings.GetLong("duplicate_min_bytes", 1048576),
                LargeFileBytes,
                _settings.GetLong("large_folder_bytes", 5L * 1024 * 1024 * 1024),
                _settings.GetDouble("large_folder_disk_percent", 10))
            {
                SkipDirectoryNames = preset.SkipDirectoryNames,
                JunkOnly = string.Equals(preset.Id, ScanPresets.GarbageOnlyId, StringComparison.Ordinal)
            };

            // Microsoft.Data.Sqlite 的 *Async 只是同步调用的包装，ScanAsync 若不显式放到
            // 线程池，就会一路在 UI 线程跑完枚举/哈希/落库，整个窗口必然冻结。
            var progress = new Progress<ScanProgress>(p => Post(() =>
            {
                ScanStage = p.Stage;
                ScanPercent = p.Percent;
                ScanDetail = $"已用 {scanClock.Elapsed.TotalSeconds:0.0}s"
                    + (string.IsNullOrWhiteSpace(p.CurrentPath) ? string.Empty : $"｜{p.CurrentPath}");
            }));
            var token = _scanCts.Token;
            var result = await Task.Run(
                    () => _scanner.ScanAsync(options, progress, token),
                    token)
                .ConfigureAwait(true);

            _lastScan = result;
            // 扫描内核已经构建过目录树，直接复用；旧实现在这里重建一次，70 万文件等于白跑一遍。
            _tree = result.Tree ?? DirectoryTree.Build(result.Files, _settings.GetInt("top_n", 20));
            // 留存结果：下次启动可直接复用，不必重扫。
            await _snapshots.SaveAsync(result, preset.Id, CancellationToken.None).ConfigureAwait(false);
            Dispatch(() =>
            {
                _drillStack.Clear();
                Breadcrumb = string.Empty;
                RenderJunk(result);
                JunkResultText = $"扫描于 {DateTime.Now:HH:mm:ss}：{result.Junk.Count} 项 / {HistoryService.FormatBytes(result.Junk.Sum(f => f.Bytes))}"
                    + "（点「复核当前状态」可按磁盘现状更新）";
                RenderDuplicates(result);
                RenderLarge(result);
                RenderDisks();
                Status = result.Status == "completed"
                    ? string.Equals(preset.Id, ScanPresets.GarbageOnlyId, StringComparison.Ordinal)
                        ? $"仅垃圾清理完成：{result.Junk.Count} 项垃圾，未做重复/大文件分析"
                        : $"扫描完成：{result.FileCount} 个文件，可去重 {HistoryService.FormatBytes(result.Duplicates.Sum(g => g.Files.Sum(f => f.Bytes) / Math.Max(1, g.Files.Count)))}"
                    : $"扫描状态：{result.Status}";
                ScanDetail = $"耗时 {scanClock.Elapsed.TotalSeconds:0.0}s｜{result.FileCount} 个文件";
                RefreshCheckup();
            });

            var plan = await _notifications.EvaluateAsync(
                NotificationContext.From(result), _scanCts.Token);
            Dispatch(() =>
            {
                foreach (var card in plan.Popups)
                {
                    Popups.Add(card);
                }

                foreach (var card in plan.Banners)
                {
                    Banners.Add(card);
                }
            });
        }
        catch (OperationCanceledException)
        {
            Dispatch(() =>
            {
                Status = "扫描已取消";
                ScanDetail = $"已取消，耗时 {scanClock.Elapsed.TotalSeconds:0.0}s";
            });
        }
        catch (Exception ex)
        {
            Dispatch(() =>
            {
                Status = $"扫描失败：{ErrorCodes.UserMessage(ex)}";
                ScanDetail = $"失败，耗时 {scanClock.Elapsed.TotalSeconds:0.0}s";
            });
        }
        finally
        {
            Dispatch(() => IsScanning = false);
        }
    }

    /// <summary>
    /// 启动时复用上次未处理的扫描结果。只恢复展示，不执行任何删除，
    /// 用户可直接进入复核页，或点「一键扫描」重新扫描。
    /// </summary>
    public async Task RestoreLastScanAsync()
    {
        try
        {
            // 每档预设单独缓存：切到「仅垃圾清理」时直接复用该档上次结果，无需重扫。
            var preset = SelectedPreset;
            var snapshot = await _snapshots
                .LoadLatestForPresetAsync(preset.Id)
                .ConfigureAwait(false);
            if (snapshot is null)
            {
                Dispatch(() =>
                {
                    LastScanReusedText = $"「{preset.DisplayName}」暂无缓存结果，点「一键扫描」开始";
                });
                return;
            }

            var result = ScanSnapshotService.ToResult(snapshot, _settings.GetInt("top_n", 20));
            _lastScan = result;
            _tree = result.Tree;
            var time = HistoryService.FormatDate(snapshot.CreatedAt.ToString("O", CultureInfo.InvariantCulture));
            Dispatch(() =>
            {
                _drillStack.Clear();
                Breadcrumb = string.Empty;
                RenderJunk(result);
                JunkResultText = $"复用 {time} 的缓存结果：{result.Junk.Count} 项 / {HistoryService.FormatBytes(result.Junk.Sum(f => f.Bytes))}"
                    + "（点「复核当前状态」可按磁盘现状更新）";
                RenderDuplicates(result);
                RenderLarge(result);
                RenderDisks();
                LastScanReusedText = $"已复用「{preset.DisplayName}」{time} 的结果｜{result.FileCount} 个文件";
                Status = LastScanReusedText;
                ScanStage = "已复用上次结果";
                ScanPercent = 100;
                ScanDetail = "点击「一键扫描」可重新扫描";
                RefreshCommands();
                RefreshCheckup();
            });
        }
        catch (Exception ex)
        {
            Dispatch(() =>
            {
                Status = $"读取上次扫描结果失败：{ErrorCodes.UserMessage(ex)}";
            });
        }
    }

    private void RenderDisks()
    {
        Disks.Clear();
        var threshold = DiskAlertPercent;
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed))
        {
            var used = Math.Max(0, drive.TotalSize - drive.AvailableFreeSpace);
            var percent = drive.TotalSize <= 0 ? 0 : Math.Round(used * 100.0 / drive.TotalSize, 1);
            Disks.Add(new DiskVm(
                drive.Name,
                percent,
                $"{drive.Name} 已用 {percent:0.0}%｜{HistoryService.FormatBytes(used)} / {HistoryService.FormatBytes(drive.TotalSize)}",
                percent >= threshold));
        }
    }

    private void RenderJunk(ScanResult result)
    {
        JunkGroups.Clear();
        foreach (var group in result.Junk
                     .GroupBy(f => f.Category)
                     .OrderByDescending(g => g.Sum(f => f.Bytes)))
        {
            var category = group.Key;
            var match = JunkCategories.Default.FirstOrDefault(c => c.Id == category);
            JunkGroups.Add(new JunkVm(
                category,
                match?.DisplayName ?? category,
                group.Count(),
                group.Sum(f => f.Bytes),
                match?.Risk ?? "low",
                match?.DefaultSelected ?? false));
        }
    }

    private void RenderDuplicates(ScanResult result, bool preserveKeep = false)
    {
        Duplicates.Clear();
        foreach (var group in result.Duplicates)
        {
            Duplicates.Add(new DuplicateVm(
                group,
                RefreshDuplicateCommands,
                preserveKeep ? group.KeepPath : null));
        }

        RefreshDuplicateCommands();
    }

    private void RenderLarge(ScanResult result)
    {
        LargeFiles.Clear();
        LargeFolders.Clear();
        foreach (var item in result.LargeFiles)
        {
            LargeFiles.Add(new LargeVm(item, _denominator));
        }

        foreach (var item in result.LargeFolders)
        {
            LargeFolders.Add(new LargeVm(item, _denominator));
        }
    }

    private void ReviewJunk()
    {
        if (_lastScan is null)
        {
            return;
        }

        var selected = new HashSet<string>(
            JunkGroups.Where(g => g.Selected).Select(g => g.Category),
            StringComparer.OrdinalIgnoreCase);
        var files = _lastScan.Junk.Where(f => selected.Contains(f.Category)).ToArray();
        CreateManifest(files, "recycle");
    }

    private void ReviewDuplicates()
    {
        if (_lastScan is null)
        {
            return;
        }

        // 兼容原入口：有勾选时按勾选生成，否则沿用“全部非保留副本”。
        var selected = Duplicates.SelectMany(g => g.Files)
            .Where(f => f.Selected && f.Selectable)
            .Select(f => FindEntry(f.FullPath))
            .Where(f => f is not null)
            .Cast<FileEntry>()
            .ToArray();
        if (selected.Length == 0)
        {
            var keepPaths = new HashSet<string>(
                Duplicates.Select(g => g.KeepPath), StringComparer.OrdinalIgnoreCase);
            // 复用上次结果时 Files 为空（快照只存三类结果），重复组自身已带完整 FileEntry。
            selected = _lastScan.Duplicates
                .SelectMany(g => g.Files)
                .Where(f => !keepPaths.Contains(f.FullPath))
                .ToArray();
        }

        CreateManifest(selected, "recycle", GetDuplicatesWithCurrentKeep());
    }

    private void ReviewSelectedDuplicates()
    {
        var selected = Duplicates.SelectMany(g => g.Files)
            .Where(f => f.Selected && f.Selectable)
            .Select(f => FindEntry(f.FullPath))
            .Where(f => f is not null)
            .Cast<FileEntry>()
            .ToArray();
        if (selected.Length == 0)
        {
            Status = "请先勾选要清理的副本";
            return;
        }

        CreateManifest(selected, "recycle", GetDuplicatesWithCurrentKeep());
        StartCleanup();
        Status = $"已进入二次确认：{selected.Length} 个副本，请核对完整路径";
    }

    private void SelectAllDuplicates()
    {
        foreach (var group in Duplicates)
        {
            group.SelectAll();
        }

        RefreshDuplicateCommands();
    }

    private void InvertDuplicates()
    {
        foreach (var group in Duplicates)
        {
            group.InvertSelection();
        }

        RefreshDuplicateCommands();
    }

    private void ClearDuplicateSelection()
    {
        foreach (var group in Duplicates)
        {
            group.ClearSelection();
        }

        RefreshDuplicateCommands();
    }

    private void DeleteDuplicateFile(DuplicateFileVm? file)
    {
        if (file is null)
        {
            return;
        }

        var entry = FindEntry(file.FullPath);
        if (entry is null || _lastScan is null)
        {
            Status = "找不到该文件的扫描记录，请重新扫描";
            return;
        }

        CreateManifest(new[] { entry }, "recycle", GetDuplicatesWithCurrentKeep());
        StartCleanup();
        Status = file.IsKeep
            ? $"已进入二次确认：该文件当前为建议保留项，请特别核对｜{file.FullPath}"
            : $"已进入二次确认，请核对完整路径｜{file.FullPath}";
    }

    private void ExcludeDuplicateFile(DuplicateFileVm? file)
    {
        if (file is null)
        {
            return;
        }

        ExcludePath(file.FullPath);
        file.Excluded = true;
        RefreshDuplicateCommands();
    }

    private void SetDuplicateKeep(DuplicateFileVm? file)
    {
        if (file is null)
        {
            return;
        }

        var group = Duplicates.FirstOrDefault(g => g.Files.Contains(file));
        if (group is null)
        {
            return;
        }

        group.SetKeep(file.FullPath);
        RefreshDuplicateCommands();
        Status = $"已调整建议保留项：{file.FullPath}";
    }

    private FileEntry? FindEntry(string path)
    {
        var direct = _lastScan?.Files
            .FirstOrDefault(f => string.Equals(f.FullPath, path, StringComparison.OrdinalIgnoreCase));
        if (direct is not null)
        {
            return direct;
        }

        // 复用快照时 Files 为空，重复组的成员条目本身就是完整的 FileEntry。
        return _lastScan?.Duplicates
            .SelectMany(g => g.Files)
            .FirstOrDefault(f => string.Equals(f.FullPath, path, StringComparison.OrdinalIgnoreCase));
    }

    private IReadOnlyList<DuplicateGroup> GetDuplicatesWithCurrentKeep() =>
        _lastScan?.Duplicates
            .Select(g => Duplicates.FirstOrDefault(vm => vm.Key == g.Key)?.ToGroup() ?? g)
            .ToArray() ?? Array.Empty<DuplicateGroup>();

    private void RefreshDuplicateCommands()
    {
        OnPropertyChanged(nameof(DuplicateSelectionText));
        RefreshCommands();
    }

    private void CreateManifest(
        IEnumerable<FileEntry> files,
        string destination,
        IReadOnlyList<DuplicateGroup>? duplicates = null)
    {
        _pendingSelected = files.ToArray();
        _manifest = _cleanup.BuildManifest(
            files,
            destination == "permanent" ? CleanupDestination.Permanent : CleanupDestination.RecycleBin,
            duplicates ?? _lastScan?.Duplicates);
        ReviewPaths.Clear();
        foreach (var item in _manifest.Items)
        {
            ReviewPaths.Add(item.KeepMark
                ? $"[保留] {item.FullPath}"
                : $"[待删] {item.FullPath}｜{HistoryService.FormatBytes(item.Bytes)}｜{item.Risk}");
        }

        TopPaths.Clear();
        foreach (var path in _manifest.TopPaths(5))
        {
            TopPaths.Add(path);
        }

        var stale = _manifest.DeleteItems.Count(i => !File.Exists(i.FullPath) && !Directory.Exists(i.FullPath));
        var liveBytes = _manifest.DeleteItems
            .Where(i => File.Exists(i.FullPath) || Directory.Exists(i.FullPath))
            .Sum(i => i.Bytes);
        CleanupSummary = $"共 {_manifest.DeleteCount} 项｜当前实际存在 {_manifest.DeleteCount - stale} 项"
            + $"，预计释放 {HistoryService.FormatBytes(liveBytes)}｜{_manifest.DestinationText}"
            + (stale == 0 ? string.Empty
                : $"{Environment.NewLine}注意：{stale} 项在扫描后已不存在（约 {HistoryService.FormatBytes(_manifest.EstimatedBytes - liveBytes)}），"
                  + "执行时会自动跳过；建议先重新扫描");
        ConfirmError = string.Empty;
        CurrentPage = "Review";
        RefreshCommands();
    }

    private void SwitchDenominator(string denominator)
    {
        _denominator = denominator;
        _settings.SetAsync("ratio_denominator", denominator).GetAwaiter().GetResult();
        foreach (var item in LargeFiles)
        {
            item.SwitchDenominator(denominator);
        }

        foreach (var item in LargeFolders)
        {
            item.SwitchDenominator(denominator);
        }
    }

    private void DrillInto(string path)
    {
        if (_tree?.Find(path) is not { } node)
        {
            Status = "钻取失败：目录不在本次扫描范围内";
            return;
        }

        _drillStack.Push(path);
        ShowFolderChildren(node);
        Breadcrumb = string.Join("  ›  ", _drillStack.Reverse());
        RefreshCommands();
        Status = $"钻取：{path}｜{node.TopChildren.Count} 个子项";
    }

    private void DrillBack()
    {
        if (_drillStack.Count == 0)
        {
            return;
        }

        _drillStack.Pop();
        var parent = _drillStack.Count > 0 ? _drillStack.Peek() : null;
        if (parent is null || _tree?.Find(parent) is not { } node)
        {
            if (_lastScan is not null)
            {
                RenderLarge(_lastScan);
            }

            Breadcrumb = string.Empty;
        }
        else
        {
            ShowFolderChildren(node);
            Breadcrumb = string.Join("  ›  ", _drillStack.Reverse());
        }

        RefreshCommands();
    }

    private void ShowFolderChildren(DirectoryTree.Node node)
    {
        LargeFolders.Clear();
        foreach (var child in node.TopChildren)
        {
            var item = new LargeItem(
                child.FullPath,
                "folder",
                child.Bytes,
                LargeItemAnalyzer.Percent(child.Bytes, GetDiskUsed()),
                LargeItemAnalyzer.Percent(child.Bytes, _lastScan?.UniqueBytes ?? 0),
                LargeItemAnalyzer.Percent(child.Bytes, node.Bytes),
                child.FileCount,
                child.DirCount,
                "{}");
            LargeFolders.Add(new LargeVm(item, _denominator));
        }
    }

    private static long GetDiskUsed()
    {
        var drive = DriveInfo.GetDrives().FirstOrDefault(d => d.IsReady && d.DriveType == DriveType.Fixed);
        return drive is null ? 0 : Math.Max(0, drive.TotalSize - drive.AvailableFreeSpace);
    }

    private void CopyPath(string path)
    {
        if (!string.IsNullOrWhiteSpace(path))
        {
            Clipboard.SetText(path);
            Status = "已复制完整路径";
        }
    }

    private void OpenFolder(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                Process.Start("explorer.exe", $"/select,\"{path}\"");
            }
            else if (Directory.Exists(path))
            {
                Process.Start("explorer.exe", $"\"{path}\"");
            }
        }
        catch (Exception ex)
        {
            Status = $"打开目录失败：{ex.Message}";
        }
    }

    private void ExcludePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        var key = "exclude_paths";
        var current = _settings.GetString(key);
        var next = string.IsNullOrWhiteSpace(current) ? path : current + ";" + path;
        _settings.SetAsync(key, next).GetAwaiter().GetResult();
        Status = $"已加入排除列表：{path}";
    }

    private void StartCleanup()
    {
        if (_manifest is null)
        {
            return;
        }

        var wanted = Destination == "permanent"
            ? CleanupDestination.Permanent
            : CleanupDestination.RecycleBin;

        // 取消 / 失败 / 已完成 / 跨会话遗留的清单都不能再次确认。
        // 之前只判断目的地，导致「取消 → 再点开始清理」复用 Cancelled 清单，
        // 点「下一步」被状态机拒绝且弹层无提示（看起来像按钮没反应）。
        var stage = _cleanup.GetStage(_manifest.Id);
        if (_manifest.Destination != wanted || stage != CleanupStage.Review)
        {
            CreateManifest(_pendingSelected, Destination);
        }

        ConfirmError = string.Empty;
        PathsReviewed = false;
        TypedText = string.Empty;
        PermanentWarning = false;
        ConfirmStage = "Confirm1";
    }

    private async void Confirm1()
    {
        if (_manifest is null || !PathsReviewed)
        {
            return;
        }

        try
        {
            await _cleanup.Confirm1Async(_manifest.Id, true, CancellationToken.None);
            ConfirmError = string.Empty;
            TypedText = string.Empty;
            ConfirmStage = "Confirm2";
        }
        catch (Exception ex)
        {
            ConfirmError = ErrorCodes.UserMessage(ex);
            Status = ConfirmError;
        }
    }

    private async void Confirm2()
    {
        if (_manifest is null || _isCleaning)
        {
            return;
        }

        var clock = Stopwatch.StartNew();
        try
        {
            await _cleanup.Confirm2Async(
                _manifest.Id,
                TypedText,
                CancellationToken.None,
                PermanentWarning);
            // 用户在二次确认落库期间点了取消：不要继续进入执行弹层。
            if (_cleanup.GetStage(_manifest.Id) != CleanupStage.Confirm2)
            {
                return;
            }

            ConfirmError = string.Empty;
            IsCleaning = true;
            CleanupProgress = 0;
            CleanupIndeterminate = true;
            _cleanupStartedAt = Environment.TickCount64;
            _lastCleanupReportAt = 0;
            CleanupDetail = "准备中…";
            Status = "正在清理，请勿关闭程序…";
            ConfirmStage = "Executing";

            var progress = new Progress<ScanProgress>(p =>
            {
                if (p.Stage != "cleanup")
                {
                    return;
                }

                var now = Environment.TickCount64;
                var isFinal = p.Total > 0 && p.Done >= p.Total;
                // 200ms 节流，避免删除极快时刷爆 UI；但最后一项必须放行。
                if (!isFinal && now - _lastCleanupReportAt < 200)
                {
                    return;
                }

                _lastCleanupReportAt = now;

                // 绝对进度：项数多时整数百分比长期为 0，用"第 N/M 项 + 小数百分比"才有意义。
                var detail = BuildCleanupDetail(p, now);
                Post(() =>
                {
                    CleanupProgress = p.Percent;
                    CleanupDetail = detail;
                    // 百分比取整后仍是 0 时用滚动条明确表示在工作，直到整数百分比开始动。
                    CleanupIndeterminate = !isFinal && p.Percent <= 0;
                });
            });

            _cleanupCts?.Dispose();
            _cleanupCts = new CancellationTokenSource();
            var result = await _cleanup.ExecuteAsync(_manifest.Id, progress, _cleanupCts.Token);
            // 已处理过的快照不再复用，避免下次启动又把已删文件摆出来。
            if (_lastScan is not null)
            {
                await _snapshots.DeleteAsync(_lastScan.TaskId).ConfigureAwait(false);
                Dispatch(() => LastScanReusedText = string.Empty);
            }

            clock.Stop();
            IsCleaning = false;
            CleanupProgress = 100;
            CleanupIndeterminate = false;
            CleanupDetail = $"耗时 {clock.Elapsed.TotalSeconds:0.0}s";
            ConfirmStage = "Done";
            var reasons = FormatSkipReasons(result);
            Status = $"清理完成：成功 {result.Success}，跳过 {result.Skipped}，失败 {result.Failed}；"
                + $"实际释放 {HistoryService.FormatBytes(result.ActualBytes)}"
                + (result.MissedBytes > 0
                    ? $"，另有 {HistoryService.FormatBytes(result.MissedBytes)} 未释放（原因见弹层）"
                    : string.Empty);
            CleanupSummary = $"实际释放 {HistoryService.FormatBytes(result.ActualBytes)}｜{Status}"
                + (reasons.Length == 0 ? string.Empty : $"{Environment.NewLine}未释放原因：{reasons}");

            // 清理后立刻按磁盘现状刷新垃圾页、重复文件页和体检汇总：
            // 只删快照不重绘，会让用户回到列表页还看到已删除的文件。
            RevalidateJunkResultCore();
            RevalidateDuplicateResultCore();
            RefreshCheckup();
        }
        catch (OperationCanceledException)
        {
            clock.Stop();
            IsCleaning = false;
            CleanupDetail = "已取消";
            ConfirmError = string.Empty;
            ConfirmStage = "None";
            Status = "清理已取消；已处理的项目不会回滚，可在回收站查看";
        }
        catch (Exception ex)
        {
            clock.Stop();
            IsCleaning = false;
            CleanupDetail = string.Empty;
            ConfirmError = ErrorCodes.UserMessage(ex);
            Status = ConfirmError;
            ConfirmStage = "None";
        }
    }

    private static string FormatSkipReasons(CleanupResult result)
    {
        if (result.Reasons.Count == 0)
        {
            return string.Empty;
        }

        return string.Join("；", result.Reasons
            .OrderByDescending(p => result.ReasonBytes.GetValueOrDefault(p.Key))
            .Select(p =>
            {
                var bytes = result.ReasonBytes.GetValueOrDefault(p.Key);
                return $"{ErrorCodes.Describe(p.Key)}（{p.Value} 项 / {HistoryService.FormatBytes(bytes)}）";
            }));
    }

    private void CancelConfirm()
    {
        var wasExecuting = _isCleaning;
        _cleanupCts?.Cancel();
        if (_manifest is not null)
        {
            _cleanup.Cancel(_manifest.Id);
        }

        IsCleaning = false;
        TypedText = string.Empty;
        ConfirmError = string.Empty;
        ConfirmStage = "None";
        Status = wasExecuting
            ? "已请求取消；已处理的项目不会回滚，可在回收站查看"
            : "已取消，未删除任何文件";
    }

    private void CloseResult()
    {
        TypedText = string.Empty;
        ConfirmError = string.Empty;
        CleanupDetail = string.Empty;
        ConfirmStage = "None";
        // 关闭结果弹层后把复核清单刷新成当前磁盘状态：
        // 已进回收站的标「已清理」，仍存在的标「未删」，否则用户会误以为没清掉。
        RefreshReviewPathsAfterCleanup();
    }

    /// <summary>
    /// 按清理后的实际磁盘状态重绘复核清单。不重建 manifest（会破坏状态机），
    /// 只改展示文本与汇总，让用户当场看到哪些真删了、哪些还留着。
    /// </summary>
    private int RefreshReviewPathsAfterCleanup()
    {
        if (_manifest is null)
        {
            return 0;
        }

        var deleted = 0;
        var left = 0;
        ReviewPaths.Clear();
        foreach (var item in _manifest.Items)
        {
            if (item.KeepMark)
            {
                ReviewPaths.Add($"[保留] {item.FullPath}");
                continue;
            }

            var exists = File.Exists(item.FullPath) || Directory.Exists(item.FullPath);
            if (exists)
            {
                left++;
                ReviewPaths.Add($"[未删] {item.FullPath}｜{HistoryService.FormatBytes(item.Bytes)}｜{item.Risk}"
                    + "｜文件仍存在，可能被占用或已跳过");
            }
            else
            {
                deleted++;
                ReviewPaths.Add($"[已清理] {item.FullPath}｜{HistoryService.FormatBytes(item.Bytes)}");
            }
        }

        CleanupSummary = $"清理后清单已刷新：{deleted} 项已移走，{left} 项仍存在"
            + (left == 0 ? string.Empty : "（未删项保持原样，可关闭占用程序后重试）");
        RefreshCommands();
        return deleted;
    }

    /// <summary>
    /// 「刷新体检」按钮：真正重新采集磁盘、垃圾、进程、开机项与开机耗时。
    /// 旧实现只重算开机时长，其余全是缓存，所以清理完点它看不出变化。
    /// </summary>
    private async void RefreshCheckupFull()
    {
        if (_isRefreshingCheckup)
        {
            return;
        }

        IsRefreshingCheckup = true;
        RefreshCommands();
        CheckupSummary = "正在重新读取磁盘 / 垃圾 / 进程 / 开机项…";
        Status = "正在刷新体检…";
        var clock = Stopwatch.StartNew();
        try
        {
            // 磁盘、垃圾、重复文件都按当前磁盘现状复核；进程放到线程池采样，避免卡 UI。
            RevalidateJunkResultCore();
            RevalidateDuplicateResultCore();
            await RefreshProcessesCoreAsync().ConfigureAwait(true);
            LoadStartupCore();
            RefreshCheckup(); // 内部会重读磁盘、开机耗时并汇总
            clock.Stop();
            Status = $"体检已刷新（{clock.Elapsed.TotalSeconds:0.0}s）：磁盘、进程、开机项已重新读取，垃圾与重复文件清单已按磁盘复核";
            CheckupSummary = $"{CheckupSummary}｜刷新于 {DateTime.Now:HH:mm:ss}";
        }
        catch (Exception ex)
        {
            CheckupSummary = $"刷新体检失败：{ErrorCodes.UserMessage(ex)}";
            Status = CheckupSummary;
        }
        finally
        {
            IsRefreshingCheckup = false;
            RefreshCommands();
        }
    }

    /// <summary>垃圾页「复核当前状态」按钮：按磁盘现状移除已清理项并刷新汇总。</summary>
    private void RevalidateJunkResult()
    {
        try
        {
            RevalidateJunkResultCore();
            RefreshCheckup();
            Status = JunkResultText;
        }
        catch (Exception ex)
        {
            Status = $"复核垃圾结果失败：{ErrorCodes.UserMessage(ex)}";
        }
    }

    /// <summary>
    /// 按当前磁盘状态过滤垃圾清单：已清理的文件移除，仍存在的重新汇总。
    /// 不重建 manifest、不删快照，只更新展示数据。
    /// </summary>
    private void RevalidateJunkResultCore()
    {
        if (_lastScan is null)
        {
            JunkResultText = "尚未扫描，点「一键扫描」生成垃圾清单";
            return;
        }

        var before = _lastScan.Junk;
        var alive = before
            .Where(f => File.Exists(f.FullPath) || Directory.Exists(f.FullPath))
            .ToArray();
        var removed = before.Count - alive.Length;
        _lastScan = _lastScan with { Junk = alive };
        RenderJunk(_lastScan);

        JunkResultText = alive.Length == 0
            ? $"已按当前磁盘复核 {DateTime.Now:HH:mm:ss}：垃圾已全部清空（移除 {removed} 项）"
            : $"已按当前磁盘复核 {DateTime.Now:HH:mm:ss}：现存 {alive.Length} 项 / {HistoryService.FormatBytes(alive.Sum(f => f.Bytes))}"
              + (removed > 0 ? $"，已移除 {removed} 项不再存在的文件" : string.Empty);
    }

    /// <summary>重复文件页「复核当前状态」按钮：按磁盘现状移除已删副本并重新汇总。</summary>
    private void RefreshDuplicateResult()
    {
        try
        {
            RevalidateDuplicateResultCore();
            RefreshCheckup();
            Status = DuplicateResultText;
        }
        catch (Exception ex)
        {
            Status = $"复核重复文件结果失败：{ErrorCodes.UserMessage(ex)}";
        }
    }

    /// <summary>
    /// 按当前磁盘状态过滤重复组：已删副本移除，剩余不足 2 项则整组移除。
    /// 只更新展示数据，不重建 manifest、不动确认状态机；保留用户手动指定的主文件。
    /// </summary>
    private void RevalidateDuplicateResultCore()
    {
        if (_lastScan is null)
        {
            DuplicateResultText = "尚未扫描，点「一键扫描」生成重复文件清单";
            return;
        }

        var removedFiles = 0;
        var removedGroups = 0;
        var survivors = new List<DuplicateGroup>();
        foreach (var group in _lastScan.Duplicates)
        {
            var vm = Duplicates.FirstOrDefault(g => string.Equals(g.Key, group.Key, StringComparison.Ordinal));
            var keepPath = vm?.KeepPath ?? group.KeepPath;
            var alive = group.Files.Where(f => File.Exists(f.FullPath)).ToArray();
            removedFiles += group.Files.Count - alive.Length;
            if (alive.Length < 2)
            {
                removedGroups++;
                continue;
            }

            survivors.Add(new DuplicateGroup(group.Key, alive, keepPath));
        }

        _lastScan = _lastScan with { Duplicates = survivors };
        RenderDuplicates(_lastScan, preserveKeep: true);
        OnPropertyChanged(nameof(DuplicateSelectionText));

        var reclaim = survivors.Sum(g => g.Files
            .Where(f => !string.Equals(f.FullPath, g.KeepPath, StringComparison.OrdinalIgnoreCase))
            .Sum(f => f.Bytes));
        DuplicateResultText = survivors.Count == 0
            ? $"已按当前磁盘复核 {DateTime.Now:HH:mm:ss}：重复组已全部处理（移除 {removedFiles} 个副本 / {removedGroups} 组）"
            : $"已按当前磁盘复核 {DateTime.Now:HH:mm:ss}：现存 {survivors.Count} 组 / 可释放约 {HistoryService.FormatBytes(reclaim)}"
              + (removedFiles > 0 ? $"，已移除 {removedFiles} 个副本（{removedGroups} 组不再重复）" : string.Empty);
    }

    /// <summary>
    /// 汇总体检首页：读磁盘实时数据 + 已有的扫描/进程数据，不触发全量重扫。
    /// 磁盘每次都重读，清理后体检卡不会再显示旧的空间占用。
    /// </summary>
    private void RefreshCheckup()
    {
        _bootInfo = _bootTime.Sample();
        OnPropertyChanged(nameof(BootTimeText));
        OnPropertyChanged(nameof(IsBootSlow));

        try
        {
            RenderDisks();
        }
        catch (Exception)
        {
            // 磁盘枚举偶发失败时保留上一次的列表，不让整个体检页空白。
        }

        CheckupItems.Clear();

        // 1) 磁盘空间告警
        foreach (var disk in Disks.Where(d => d.IsAlert))
        {
            CheckupItems.Add(new CheckupItemVm(
                $"{disk.Name} 空间不足",
                disk.Text,
                "high",
                "Junk"));
        }

        // 2) 扫描出的垃圾（复用上次结果，不重扫）
        var junkBytes = _lastScan?.Junk.Sum(f => f.Bytes) ?? 0;
        if (junkBytes > 0)
        {
            CheckupItems.Add(new CheckupItemVm(
                "发现可清理垃圾",
                $"约 {HistoryService.FormatBytes(junkBytes)}，进入垃圾清理页复核后处理",
                "medium",
                "Junk"));
        }

        // 3) 异常占用进程（CPU ≥5% 或内存 ≥300MB）
        var abnormal = AbnormalProcessCount;
        if (abnormal > 0)
        {
            CheckupItems.Add(new CheckupItemVm(
                $"{abnormal} 个进程占用偏高",
                "进程分析页已高亮，可查看路径或结束进程树（有保护名单）",
                "medium",
                "Processes"));
        }

        // 4) 开机自启项目
        if (StartupItems.Count > 0)
        {
            CheckupItems.Add(new CheckupItemVm(
                $"{StartupItems.Count} 个开机自启项",
                "开机项页可禁用（HKCU 范围，带备份可恢复）",
                StartupItems.Count > 15 ? "medium" : "low",
                "Startup"));
        }

        // 5) 开机耗时
        if (_bootInfo.IsSlow)
        {
            CheckupItems.Add(new CheckupItemVm(
                "开机耗时偏长",
                _bootInfo.Suggestion,
                "low",
                "Startup"));
        }

        CheckupSummary = CheckupItems.Count == 0
            ? "当前未发现明显问题；可点「一键扫描」生成清理清单"
            : $"发现 {CheckupItems.Count} 项待关注，点击右侧项可直接跳转处理";
        OnPropertyChanged(nameof(HasAbnormalProcesses));
        OnPropertyChanged(nameof(StartupBadgeText));
    }

    private async void OpenRecycleBin()
    {
        if (_isEmptyingRecycleBin)
        {
            return;
        }

        if (ConfirmStage != "None")
        {
            RecycleBinError = "请先关闭当前确认窗口，再清空回收站。";
            Status = RecycleBinError;
            return;
        }

        // 关键：先弹层，再读统计。2026-12-08 本机 SHQueryRecycleBinW 会挂起，
        // 旧实现等统计返回才弹层，表现为「点清空回收站没反应」。
        RecycleBinTypedText = string.Empty;
        RecycleBinWarning = false;
        RecycleBinError = string.Empty;
        RecycleBinSummary = "正在读取回收站统计…"
            + $"{Environment.NewLine}项目很多时请先关闭所有资源管理器窗口，再清空；本工具会分批删除并随时可取消。"
            + $"{Environment.NewLine}仅清空当前用户的回收站。所有项目将被永久删除，无法恢复。";
        Status = "正在读取回收站统计…";
        RecycleBinStage = "Confirm1";

        try
        {
            var stats = await Task.Run(() => _recycleBin.Query()).ConfigureAwait(true);
            if (RecycleBinStage is not ("Confirm1" or "Confirm2"))
            {
                return;
            }

            var sizeText = stats.SizeEstimated
                ? $"已抽样统计至少 {HistoryService.FormatBytes(stats.Bytes)}（项目数准确，大回收站为避免卡顿未读完全部体积）"
                : $"占用 {HistoryService.FormatBytes(stats.Bytes)}";
            RecycleBinSummary = $"当前回收站：{stats.ItemCount:N0} 个项目，{sizeText}。"
                + $"{Environment.NewLine}清空后所有项目将永久删除，无法恢复。";
            Status = $"回收站统计：{stats.ItemCount:N0} 项 / {HistoryService.FormatBytes(stats.Bytes)}";
        }
        catch (Exception ex)
        {
            RecycleBinError = ErrorCodes.UserMessage(ex);
            if (RecycleBinStage is "Confirm1" or "Confirm2")
            {
                Status = $"回收站统计读取失败：{RecycleBinError}；仍可继续确认清空。";
            }
        }
    }

    private void RecycleBinNext()
    {
        if (!_recycleBinWarning)
        {
            return;
        }

        RecycleBinTypedText = string.Empty;
        RecycleBinError = string.Empty;
        RecycleBinStage = "Confirm2";
    }

    private async void RecycleBinConfirm()
    {
        if (!CanEmptyRecycleBin())
        {
            return;
        }

        _recycleBinCts?.Dispose();
        _recycleBinCts = new CancellationTokenSource();
        var token = _recycleBinCts.Token;
        var progress = new Progress<RecycleBinEmptyProgress>(p =>
            Post(() => RecycleBinProgress = p.TotalItems > 0
                ? $"已删除 {p.DeletedItems:N0} / {p.TotalItems:N0} 项…每批之间会短暂停顿，系统仍可响应"
                : $"已删除 {p.DeletedItems:N0} 项…"));

        IsEmptyingRecycleBin = true;
        RecycleBinStage = "Executing";
        RecycleBinError = string.Empty;
        RecycleBinProgress = "正在准备回收站清单…";
        Status = "正在清空回收站…项目较多时可能需要十几分钟，可随时点击取消";
        try
        {
            // 低冲击分批删除：不再在删除前后各做一次全量统计（本机要 30 秒以上）。
            var result = await Task.Run(
                () => _recycleBin.EmptyBatch(int.MaxValue, progress, token), token).ConfigureAwait(true);

            if (result.FailureCount > 0)
            {
                RecycleBinError = $"已删除 {result.DeletedItems:N0} 项，另有 {result.FailureCount} 项因占用或权限不足未删除。";
            }

            RecycleBinSummary = $"本次永久删除 {result.DeletedItems:N0} 项，释放约 {HistoryService.FormatBytes(result.FreedBytes)}"
                + (result.FailureCount > 0 ? $"；{result.FailureCount} 项未删除" : string.Empty)
                + "。剩余项目请以回收站实际显示为准。";
            Status = $"回收站处理完成：删除 {result.DeletedItems:N0} 项 / 释放约 {HistoryService.FormatBytes(result.FreedBytes)}";
            RecycleBinStage = "Done";
            RecycleBinTypedText = string.Empty;
            RecycleBinWarning = false;
            RefreshCommands();
        }
        catch (OperationCanceledException)
        {
            RecycleBinSummary = "已取消清空回收站；已经删除的项目无法恢复。";
            Status = "回收站清空已取消";
            RecycleBinStage = "Done";
            RecycleBinTypedText = string.Empty;
            RecycleBinWarning = false;
        }
        catch (Exception ex)
        {
            RecycleBinError = ErrorCodes.UserMessage(ex);
            Status = RecycleBinError;
            RecycleBinStage = "Confirm2";
        }
        finally
        {
            IsEmptyingRecycleBin = false;
            _recycleBinCts?.Dispose();
            _recycleBinCts = null;
        }
    }

    private void CancelRecycleBinEmpty()
    {
        if (!_isEmptyingRecycleBin)
        {
            return;
        }

        _recycleBinCts?.Cancel();
        Status = "正在停止清空回收站…已删除的项目不会恢复";
    }

    private void CancelRecycleBin()
    {
        if (_isEmptyingRecycleBin)
        {
            return;
        }

        RecycleBinTypedText = string.Empty;
        RecycleBinWarning = false;
        RecycleBinError = string.Empty;
        RecycleBinStage = "None";
    }

    private async void Dismiss(NotificationCard? card)
    {
        if (card is null)
        {
            return;
        }

        _notifications.Dismiss(card);
        await DispatchAsync(() => Popups.Remove(card));
    }

    private async void Suppress(NotificationCard? card)
    {
        if (card is null)
        {
            return;
        }

        await _notifications.SuppressAsync(card.Category);
        await DispatchAsync(() => Popups.Remove(card));
        Status = $"已抑制「{card.Category}」类提醒，可在设置页恢复";
    }

    private async void LoadHistory()
    {
        CleanupHistory.Clear();
        ScanHistory.Clear();
        foreach (var row in await _history.QueryCleanupsAsync())
        {
            CleanupHistory.Add(row);
        }

        foreach (var row in await _history.QueryScansAsync())
        {
            ScanHistory.Add(row);
        }
    }

    private void LoadStartup()
    {
        try
        {
            LoadStartupCore();
            RefreshCheckup();
            Status = "开机项已读取";
        }
        catch (Exception ex)
        {
            Status = $"读取开机项失败：{ex.Message}";
        }
    }

    /// <summary>只做开机项采样，不写状态栏、不汇总体检。供体检刷新复用，避免递归。</summary>
    private void LoadStartupCore()
    {
        StartupItems.Clear();
        DisabledStartupItems.Clear();
        _startupBackups.Clear();
        OnPropertyChanged(nameof(HasDisabledStartupItems));

        var backups = StartupToggleService.Deserialize(_settings.GetString("startup_disabled_backups"));
        foreach (var backup in backups)
        {
            _startupBackups.Add(backup);
            DisabledStartupItems.Add(backup);
        }

        var enabled = _startup.Scan()
            .Where(item => !_startupBackups.Any(b =>
                string.Equals(b.Name, item.Name, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(b.Source, item.Source, StringComparison.OrdinalIgnoreCase)))
            .ToArray();

        foreach (var item in enabled)
        {
            StartupItems.Add(item);
        }

        var missing = StartupItems.Count(i => !i.Exists);
        StartupSummary = $"启用 {StartupItems.Count} 项｜已禁用 {DisabledStartupItems.Count} 项" +
                         (missing > 0 ? $"｜{missing} 项指向的文件不存在" : string.Empty) +
                         "｜禁用前会备份，可随时恢复";
        OnPropertyChanged(nameof(StartupBadgeText));
    }

    private void PersistStartupBackups()
    {
        _settings.SetAsync("startup_disabled_backups", StartupToggleService.Serialize(_startupBackups))
            .GetAwaiter().GetResult();
    }

    private bool CanStartupToggleConfirm() =>
        !_isTogglingStartup && _startupToggleStage == "Confirm2" &&
        string.Equals(StartupToggleTypedText.Trim(), StartupToggleRequiredText, StringComparison.Ordinal);

    private void BeginDisableStartup(StartupItem? item)
    {
        if (item is null)
        {
            return;
        }

        var verdict = _startupToggle.CanDisable(item);
        if (!verdict.Allowed)
        {
            Status = verdict.Reason;
            return;
        }

        _startupToggleItem = item;
        _startupToggleBackup = null;
        _startupToggleAction = "disable";
        _startupToggleTypedText = string.Empty;
        _startupToggleWarning = false;
        _startupToggleError = string.Empty;
        OnPropertyChanged(nameof(StartupToggleRequiredText));
        StartupToggleSummary =
            $"开机项：{item.Name}{Environment.NewLine}" +
            $"命令：{item.CommandPreview}{Environment.NewLine}" +
            $"来源：{item.Source}{Environment.NewLine}" +
            $"路径：{item.PathPreview}";
        StartupToggleStage = "Confirm1";
    }

    private void BeginRestoreStartup(StartupBackup? backup)
    {
        if (backup is null)
        {
            return;
        }

        _startupToggleBackup = backup;
        _startupToggleItem = null;
        _startupToggleAction = "restore";
        _startupToggleTypedText = string.Empty;
        _startupToggleWarning = false;
        _startupToggleError = string.Empty;
        OnPropertyChanged(nameof(StartupToggleRequiredText));
        StartupToggleSummary =
            $"开机项：{backup.Name}{Environment.NewLine}" +
            $"原命令：{backup.CommandPreview}{Environment.NewLine}" +
            $"禁用时间：{backup.DisabledText}{Environment.NewLine}" +
            "恢复后将按原命令重新开机启动。";
        StartupToggleStage = "Confirm1";
    }

    private void StartupToggleNext()
    {
        if (!_startupToggleWarning)
        {
            return;
        }

        if (_startupToggleItem is not null)
        {
            var verdict = _startupToggle.CanDisable(_startupToggleItem);
            if (!verdict.Allowed)
            {
                StartupToggleError = verdict.Reason;
                StartupToggleStage = "None";
                return;
            }
        }

        StartupToggleError = string.Empty;
        StartupToggleStage = "Confirm2";
    }

    private async void StartupToggleConfirm()
    {
        if (!CanStartupToggleConfirm())
        {
            return;
        }

        _isTogglingStartup = true;
        StartupToggleError = string.Empty;
        StartupToggleStage = "Executing";
        StartupToggleNextCommand.RaiseCanExecuteChanged();
        StartupToggleConfirmCommand.RaiseCanExecuteChanged();

        try
        {
            StartupToggleResult result;
            if (string.Equals(_startupToggleAction, "restore", StringComparison.Ordinal) && _startupToggleBackup is not null)
            {
                var backup = _startupToggleBackup;
                result = await Task.Run(() => _startupToggle.Restore(backup)).ConfigureAwait(true);
                if (result.Outcome == StartupToggleOutcome.Restored)
                {
                    _startupBackups.RemoveAll(b => string.Equals(b.Id, backup.Id, StringComparison.Ordinal));
                    PersistStartupBackups();
                }
            }
            else if (_startupToggleItem is not null)
            {
                var item = _startupToggleItem;
                result = await Task.Run(() => _startupToggle.Disable(item)).ConfigureAwait(true);
                if (result.Outcome == StartupToggleOutcome.Disabled && result.BackupId is not null)
                {
                    var isRegistry = item.Source.StartsWith(@"HKCU\", StringComparison.OrdinalIgnoreCase);
                    _startupBackups.Add(new StartupBackup(
                        result.BackupId, item.Name, item.Source, item.Command, item.ExecutablePath,
                        isRegistry ? "registry" : "folder",
                        isRegistry ? "HKCU" : null,
                        isRegistry ? item.Source[5..] : null,
                        isRegistry ? item.Name : null,
                        isRegistry ? "String" : null,
                        isRegistry ? null : item.ExecutablePath,
                        DateTimeOffset.UtcNow));
                    PersistStartupBackups();
                }
            }
            else
            {
                result = new StartupToggleResult(StartupToggleOutcome.Failed, "没有可操作的开机项。");
            }

            Dispatch(() =>
            {
                if (result.Outcome is StartupToggleOutcome.Blocked or StartupToggleOutcome.Failed)
                {
                    StartupToggleError = result.Message;
                    StartupToggleStage = "Confirm1";
                    Status = result.Outcome == StartupToggleOutcome.Blocked ? "操作已被安全策略阻止" : "开机项操作失败";
                    return;
                }

                StartupToggleSummary = result.Message;
                StartupToggleStage = "Done";
                Status = result.Message;
                LoadStartup();
            });
        }
        catch (Exception ex)
        {
            Dispatch(() =>
            {
                StartupToggleError = $"操作开机项时出现异常：{ex.Message}";
                StartupToggleStage = "Confirm1";
                Status = "开机项操作失败";
            });
        }
        finally
        {
            _isTogglingStartup = false;
            Dispatch(() =>
            {
                StartupToggleNextCommand.RaiseCanExecuteChanged();
                StartupToggleConfirmCommand.RaiseCanExecuteChanged();
            });
        }
    }

    private void CancelStartupToggle()
    {
        _startupToggleItem = null;
        _startupToggleBackup = null;
        StartupToggleTypedText = string.Empty;
        StartupToggleWarning = false;
        StartupToggleError = string.Empty;
        StartupToggleStage = "None";
        if (!_isTogglingStartup)
        {
            Status = "已取消，未改动开机项";
        }
    }

    private void SaveSettings()
    {
        _settings.SetAsync("ratio_denominator", Denominator).GetAwaiter().GetResult();
        _settings.SetAsync("app_display_name", AppDisplayName.Trim()).GetAwaiter().GetResult();
        _settings.SetAsync("allow_local_sqlite", _allowLocalSqlite ? "true" : "false").GetAwaiter().GetResult();

        if (_allowLocalSqlite)
        {
            _settings.SetAsync("developer_name", DeveloperName.Trim()).GetAwaiter().GetResult();
            _settings.SetAsync("developer_phone", DeveloperPhone.Trim()).GetAwaiter().GetResult();
            _settings.SetAsync("developer_wechat", DeveloperWeChat.Trim()).GetAwaiter().GetResult();
            Status = "设置已保存，下次扫描生效";
        }
        else
        {
            // 用户未授权时，删除已保存的联系人信息；核心扫描/历史数据仍必须落在本地 SQLite。
            foreach (var key in new[] { "developer_name", "developer_phone", "developer_wechat" })
            {
                _settings.DeleteAsync(key).GetAwaiter().GetResult();
            }

            DeveloperName = string.Empty;
            DeveloperPhone = string.Empty;
            DeveloperWeChat = string.Empty;
            Status = "设置已保存；开发者信息未写入本机 SQLite（扫描与历史记录仍需本地数据库）";
        }
    }

    private async void ResetSuppressions()
    {
        await _notifications.ResetAllAsync();
        Status = "已恢复全部提醒";
    }

    private void StartMonitorTimer()
    {
        if (Application.Current is null)
        {
            return;
        }

        _monitorTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _monitorTimer.Tick += (_, _) =>
        {
            _monitorTicks++;
            if (CurrentPage == "Hardware")
            {
                RefreshHardware(_monitorTicks % 5 == 0);
            }
            else if (CurrentPage == "Processes" && _monitorTicks % 3 == 0)
            {
                RefreshProcesses();
            }
            else if (CurrentPage == "Dashboard" && _monitorTicks % 5 == 0)
            {
                RefreshCheckup();
            }
        };
        _monitorTimer.Start();
    }

    private async void RefreshHardware(bool includeSlowSensors)
    {
        if (_isRefreshingHardware)
        {
            return;
        }

        IsRefreshingHardware = true;
        try
        {
            var snapshot = await Task.Run(() => _hardware.Sample(includeSlowSensors)).ConfigureAwait(true);
            Dispatch(() =>
            {
                _hardwareFailed = false;
                _hardwareFailureText = string.Empty;
                HardwareInfo = new HardwareVm(snapshot);
                HardwareSummary = $"采样时间 {snapshot.CapturedAt.LocalDateTime:HH:mm:ss}｜CPU {snapshot.CpuPercentText}｜内存 {snapshot.MemoryPercentText}"
                    + (snapshot.Notes.Count == 0 ? string.Empty : $"｜{string.Join("；", snapshot.Notes)}");
                OnPropertyChanged(nameof(HardwareStatusText));
            });
        }
        catch (Exception ex)
        {
            Dispatch(() =>
            {
                _hardwareFailed = true;
                _hardwareFailureText = $"硬件采样失败：{ex.Message}。可点「刷新传感器」重试";
                HardwareSummary = _hardwareFailureText;
                OnPropertyChanged(nameof(HardwareStatusText));
            });
        }
        finally
        {
            Dispatch(() => IsRefreshingHardware = false);
        }
    }

    private async void RefreshProcesses()
    {
        await RefreshProcessesCoreAsync().ConfigureAwait(true);
    }

    /// <summary>采样进程并刷新投影。供体检刷新 await，避免体检先于进程数据完成。</summary>
    private async Task RefreshProcessesCoreAsync()
    {
        if (_isRefreshingProcesses)
        {
            return;
        }

        IsRefreshingProcesses = true;
        try
        {
            var data = await Task.Run(() => _processAnalyzer.Sample()).ConfigureAwait(true);
            Dispatch(() =>
            {
                _processFailed = false;
                _processFailureText = string.Empty;
                _processLoaded = true;
                _allProcesses.Clear();
                foreach (var process in data)
                {
                    _allProcesses.Add(process);
                }

                MemoryBuckets.Clear();
                foreach (var group in ProcessAnalyzer.GroupByPublisher(data, 8))
                {
                    MemoryBuckets.Add(group);
                }

                ApplyProcessFilter();
                var total = data.Sum(p => p.WorkingSetBytes);
                var top = data.OrderByDescending(p => p.WorkingSetBytes).FirstOrDefault();
                ProcessSummary = $"共 {data.Count} 个进程｜工作集合计 {HistoryService.FormatBytes(total)}"
                    + (top is null ? string.Empty : $"｜占用最高：{top.Name} {top.MemoryText}")
                    + $"｜占用偏高 {AbnormalProcessCount} 个"
                    + "｜右键可结束进程树（系统关键进程受保护）";
                OnPropertyChanged(nameof(ProcessStatusText));
                OnPropertyChanged(nameof(ShowProcessPlaceholder));
                OnPropertyChanged(nameof(AbnormalProcessCount));
                OnPropertyChanged(nameof(HasAbnormalProcesses));
            });
        }
        catch (Exception ex)
        {
            Dispatch(() =>
            {
                _processFailed = true;
                _processFailureText = $"读取进程失败：{ex.Message}。可点「刷新」重试";
                ProcessSummary = _processFailureText;
                OnPropertyChanged(nameof(ProcessStatusText));
                OnPropertyChanged(nameof(ShowProcessPlaceholder));
            });
        }
        finally
        {
            Dispatch(() => IsRefreshingProcesses = false);
        }
    }

    private ProtectionVerdict IsTerminable(ProcessInfo target) =>
        _terminator.Check(target.Id, target.Name, target.Path, Environment.ProcessId);

    private bool CanTerminateConfirm() =>
        !_isTerminating && _terminationStage == "Confirm2" &&
        string.Equals(TerminationTypedText.Trim(), "结束进程", StringComparison.Ordinal);

    private void BeginTerminate(ProcessInfo? target)
    {
        if (target is null)
        {
            return;
        }

        var verdict = IsTerminable(target);
        if (!verdict.Allowed)
        {
            Status = verdict.Reason;
            return;
        }

        _terminationTarget = target;
        _terminationTree = _terminator.GetTreeInfo(target.Id, target.Name, target.Path, Environment.ProcessId);
        TerminationTypedText = string.Empty;
        TerminationWarning = false;
        TerminationError = string.Empty;
        TerminationSummary =
            $"主进程：{target.Name}（PID {target.Id}）{Environment.NewLine}" +
            $"进程树：{_terminationTree.Summary}（含主进程工作集约 {HistoryService.FormatBytes(_terminationTree.TotalBytes)}）{Environment.NewLine}" +
            $"内存占用：{target.MemoryText}　线程：{target.ThreadsText}{Environment.NewLine}" +
            $"路径：{target.PathText}{Environment.NewLine}" +
            "提示：若程序仍在开机自启列表中，下次登录会重新运行；可到「开机项」页禁用。";
        OnPropertyChanged(nameof(TerminationTreeText));
        TerminationStage = "Confirm1";
    }

    private void TerminationNext()
    {
        if (_terminationTarget is null || !TerminationWarning)
        {
            return;
        }

        var verdict = IsTerminable(_terminationTarget);
        if (!verdict.Allowed)
        {
            TerminationError = verdict.Reason;
            TerminationStage = "None";
            return;
        }

        TerminationError = string.Empty;
        TerminationStage = "Confirm2";
    }

    private async void TerminationConfirm()
    {
        if (_terminationTarget is null || !CanTerminateConfirm())
        {
            return;
        }

        var target = _terminationTarget;
        _isTerminating = true;
        TerminationError = string.Empty;
        TerminationStage = "Executing";
        TerminationNextCommand.RaiseCanExecuteChanged();
        TerminationConfirmCommand.RaiseCanExecuteChanged();

        try
        {
            var result = await _terminator.TerminateAsync(
                target.Id, target.Name, target.WorkingSetBytes, Environment.ProcessId,
                CancellationToken.None, target.Path)
                .ConfigureAwait(true);

            Dispatch(() =>
            {
                switch (result.Outcome)
                {
                    case TerminationOutcome.Blocked:
                        TerminationError = result.Message;
                        TerminationStage = "Confirm1";
                        Status = "操作已被安全策略阻止";
                        break;
                    case TerminationOutcome.Failed:
                        TerminationError = result.Message;
                        TerminationStage = "Confirm1";
                        Status = "结束进程失败";
                        break;
                    default:
                        TerminationSummary =
                            $"主进程：{target.Name}（PID {target.Id}）{Environment.NewLine}" +
                            $"{result.Message}{Environment.NewLine}" +
                            $"进程树：{result.TreeDetail}；实际结束 {result.TerminatedCount} 个进程{Environment.NewLine}" +
                            $"结束前工作集：{HistoryService.FormatBytes(result.EstimatedBytes)}（仅供估算，实际释放由系统内存管理决定）";
                        TerminationStage = "Done";
                        Status = result.Outcome == TerminationOutcome.AlreadyExited
                            ? "进程已不存在"
                            : $"已结束进程 {target.Name}";
                        break;
                }
            });

            if (CurrentPage == "Processes")
            {
                await Task.Delay(400).ConfigureAwait(true);
                RefreshProcesses();
            }
        }
        catch (Exception ex)
        {
            Dispatch(() =>
            {
                TerminationError = $"结束进程时出现异常：{ex.Message}";
                TerminationStage = "Confirm1";
                Status = "结束进程失败";
            });
        }
        finally
        {
            _isTerminating = false;
            Dispatch(() =>
            {
                TerminationNextCommand.RaiseCanExecuteChanged();
                TerminationConfirmCommand.RaiseCanExecuteChanged();
            });
        }
    }

    private void CancelTermination()
    {
        _terminationTarget = null;
        _terminationTree = null;
        OnPropertyChanged(nameof(TerminationTreeText));
        TerminationTypedText = string.Empty;
        TerminationWarning = false;
        TerminationError = string.Empty;
        TerminationStage = "None";
        if (!_isTerminating)
        {
            Status = "已取消，未结束任何进程";
        }
    }

    private void SetProcessSort(string value)
    {
        if (string.Equals(ProcessSortBy, value, StringComparison.OrdinalIgnoreCase))
        {
            ProcessDescending = !ProcessDescending;
        }
        else
        {
            ProcessSortBy = value;
            ProcessDescending = true;
        }

        ApplyProcessFilter();
    }

    private void ApplyProcessFilter()
    {
        var sort = ProcessSortBy switch
        {
            "cpu" => Core.Monitoring.ProcessSort.Cpu,
            "name" => Core.Monitoring.ProcessSort.Name,
            "pid" => Core.Monitoring.ProcessSort.Pid,
            _ => Core.Monitoring.ProcessSort.Memory
        };
        var filtered = Core.Monitoring.ProcessAnalyzer.Filter(_allProcesses, ProcessQuery);
        if (_showAbnormalOnly)
        {
            filtered = filtered.Where(p => p.IsAbnormal).ToArray();
        }

        var rows = Core.Monitoring.ProcessAnalyzer.Sort(filtered, sort, ProcessDescending);
        ProcessRows.Clear();
        foreach (var row in rows)
        {
            ProcessRows.Add(row);
        }

        OnPropertyChanged(nameof(AbnormalProcessCount));
        OnPropertyChanged(nameof(HasAbnormalProcesses));
    }

    private static void Dispatch(Action action)
    {
        var app = Application.Current;
        if (app is null || app.Dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            app.Dispatcher.Invoke(action);
        }
    }

    /// <summary>
    /// 构造清理进度详情。项数极多时整数百分比长期为 0，这里改用绝对项数、
    /// 小数百分比和按近期速率估算的剩余时间，让"在干活"一眼可见。
    /// </summary>
    private string BuildCleanupDetail(ScanProgress p, long nowMs)
    {
        var path = string.IsNullOrEmpty(p.CurrentPath) ? string.Empty : "\n" + p.CurrentPath;

        if (p.Total <= 0)
        {
            // 兼容旧调用点（无绝对进度）：仍按百分比显示。
            return $"已处理 {p.Percent}%｜{p.Percent:0.0}%{path}";
        }

        var done = Math.Clamp(p.Done, 0, p.Total);
        var total = p.Total;
        var percent = 100.0 * done / total;

        // 用"本轮已用时 / 已处理项数"估算每项耗时，再推算剩余时间。
        // 刚起步（done 很小）时速率抖动大，做平滑并设下限，避免蹦出离谱数字。
        var elapsedMs = Math.Max(0, nowMs - _cleanupStartedAt);
        var msPerItem = done > 0
            ? Math.Max(1.0, (double)elapsedMs / done)
            : 0;
        var remainItems = total - done;
        var remainMs = msPerItem * remainItems;

        var elapsedText = FormatShortDuration(TimeSpan.FromMilliseconds(elapsedMs));
        var remainText = done == 0
            ? "预计剩余 计算中…"
            : $"预计剩余 {FormatShortDuration(TimeSpan.FromMilliseconds(remainMs))}";

        return $"第 {done:N0} / {total:N0} 项（{percent:0.0}%）｜已用 {elapsedText}，{remainText}{path}";
    }

    private static string FormatShortDuration(TimeSpan ts)
    {
        if (ts.TotalHours >= 1)
        {
            return $"{ts.TotalHours:0.0} 小时";
        }
        if (ts.TotalMinutes >= 1)
        {
            return $"{ts.TotalMinutes:0.0} 分钟";
        }
        return $"{Math.Max(0, ts.TotalSeconds):0} 秒";
    }

    /// <summary>进度回调使用异步派发，避免同步 Invoke 把 UI 消息泵占满。</summary>
    private static void Post(Action action)
    {
        var app = Application.Current;
        if (app is null || app.Dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            app.Dispatcher.BeginInvoke(action);
        }
    }

    private static Task DispatchAsync(Action action)
    {
        Dispatch(action);
        return Task.CompletedTask;
    }
}
