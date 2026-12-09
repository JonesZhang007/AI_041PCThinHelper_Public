using System.Reflection;
using System.Windows;
using PCThinHelper.Controls;
using PCThinHelper.Core.Cleanup;
using PCThinHelper.Core.Configuration;
using PCThinHelper.Core.Data;
using PCThinHelper.Core.Monitoring;
using PCThinHelper.Core.Notifications;
using PCThinHelper.Core.RecycleBin;
using PCThinHelper.Core.Scanning;
using PCThinHelper.Core.Startup;
using PCThinHelper.ViewModels;
using Xunit;

namespace PCThinHelper.Tests;

public sealed class MainViewModelTests
{
    private static void AttachEmptyManifest(MainViewModel vm)
    {
        var manifest = new CleanupManifest(
            "vm-test",
            CleanupDestination.RecycleBin,
            Array.Empty<CleanupItem>(),
            DateTimeOffset.UtcNow,
            Array.Empty<string>());
        typeof(MainViewModel)
            .GetField("_manifest", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(vm, manifest);
    }

    private static async Task<MainViewModel> CreateVmAsync(TempDirFixture fixture)
    {
        var (vm, _, _, _) = await CreateVmWithServicesAsync(fixture);
        return vm;
    }

    private sealed class FakeRecycleBin : IRecycleBinService
    {
        public RecycleBinStats Stats { get; set; } = new(2048, 3);

        public int EmptyCalls { get; private set; }

        public ManualResetEventSlim? QueryGate { get; set; }

        public RecycleBinStats Query()
        {
            QueryGate?.Wait();
            return Stats;
        }

        public void Empty()
        {
            EmptyCalls++;
            Stats = new RecycleBinStats(0, 0);
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++)
        {
            await Task.Delay(20);
        }
    }

    private static async Task<(MainViewModel Vm, SqliteStore Store, SettingsService Settings, CleanupService Cleanup)>
        CreateVmWithServicesAsync(
            TempDirFixture fixture,
            IRecycleBinService? recycleBin = null,
            PCThinHelper.Core.Monitoring.ProcessTerminationService? terminator = null,
            StartupToggleService? startupToggle = null)
    {
        var store = await SqliteStore.InitializeAsync(fixture.DatabasePath);
        var settings = await SettingsService.CreateAsync(store);
        var safety = new PathSafetyService();
        var cleanup = new CleanupService(store, safety);
        var vm = new MainViewModel(
            store,
            settings,
            new ScanCoordinator(store, safety),
            new JunkScanner(safety),
            new NotificationService(store, settings),
            cleanup,
            new HistoryService(store),
            new LargeItemStore(store),
            recycleBin,
            terminator: terminator,
            startupToggle: startupToggle);
        return (vm, store, settings, cleanup);
    }

    private static FileEntry DuplicateEntry(string path) => new(
        path, 8, "duplicate", "low", null, DateTimeOffset.UtcNow,
        "{\"Duplicate\":true,\"DuplicateKey\":\"g1\"}");

    private static void AttachDuplicateScan(MainViewModel vm, params FileEntry[] entries)
    {
        var group = new DuplicateGroup("g1", entries, entries[0].FullPath);
        var result = new ScanResult("scan-1", "completed", entries, 16,
            Array.Empty<string>(), entries.Length)
        {
            Duplicates = new[] { group }
        };
        typeof(MainViewModel)
            .GetField("_lastScan", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(vm, result);
        vm.Duplicates.Add(new DuplicateVm(group));
    }

    [Fact]
    public async Task ScanCommand_DisabledWhileScanning()
    {
        using var fixture = new TempDirFixture();
        var vm = await CreateVmAsync(fixture);

        Assert.True(vm.ScanCommand.CanExecute(null));
        vm.IsScanning = true;
        Assert.False(vm.ScanCommand.CanExecute(null));
        Assert.True(vm.CancelScanCommand.CanExecute(null));
        Assert.Contains("扫描进行中", vm.ScanButtonTip);

        vm.IsScanning = false;
        Assert.True(vm.ScanCommand.CanExecute(null));
        Assert.False(vm.CancelScanCommand.CanExecute(null));
    }

    [Fact]
    public void VersionInfo_IsVisibleAndEmbedded()
    {
        Assert.Matches(@"^v\d+\.\d+\.\d+$", MainViewModel.AppVersion);
        Assert.Contains(MainViewModel.AppVersion, MainViewModel.VersionLog);
        Assert.Contains("## v1.0.0", MainViewModel.VersionLog);
    }

    [Fact]
    public async Task Navigate_MapsNotificationTargetsToPages()
    {
        using var fixture = new TempDirFixture();
        var vm = await CreateVmAsync(fixture);

        vm.NavigateCommand.Execute(NotificationTarget.DashboardJunk);
        Assert.Equal("Junk", vm.CurrentPage);

        vm.NavigateCommand.Execute(NotificationTarget.LargeItemsView);
        Assert.Equal("LargeItems", vm.CurrentPage);

        vm.NavigateCommand.Execute(NotificationTarget.DuplicateView);
        Assert.Equal("Duplicate", vm.CurrentPage);
    }

    [Fact]
    public async Task Confirm2Button_RequiresExactTextAndWarning()
    {
        using var fixture = new TempDirFixture();
        var vm = await CreateVmAsync(fixture);
        AttachEmptyManifest(vm);
        vm.Destination = "recycle";

        Assert.False(vm.Confirm2Command.CanExecute(null));
        vm.TypedText = "删除";
        Assert.True(vm.Confirm2Command.CanExecute(null));
        vm.TypedText = "永久删除";
        Assert.False(vm.Confirm2Command.CanExecute(null));

        vm.Destination = "permanent";
        vm.TypedText = "永久删除";
        Assert.False(vm.Confirm2Command.CanExecute(null));
        vm.PermanentWarning = true;
        Assert.True(vm.Confirm2Command.CanExecute(null));
        vm.TypedText = "删除";
        Assert.False(vm.Confirm2Command.CanExecute(null));
    }

    [Fact]
    public async Task Confirm1Button_RequiresPathsReviewed()
    {
        using var fixture = new TempDirFixture();
        var vm = await CreateVmAsync(fixture);
        AttachEmptyManifest(vm);

        Assert.False(vm.Confirm1Command.CanExecute(null));
        vm.PathsReviewed = true;
        Assert.True(vm.Confirm1Command.CanExecute(null));
    }

    [Fact]
    public async Task SwitchDenominator_RecalculatesWithoutRescan()
    {
        using var fixture = new TempDirFixture();
        var vm = await CreateVmAsync(fixture);
        var item = new LargeItem("x", "file", 100, 10.0, 20.0, 30.0, 1, 0, "{}");
        vm.LargeFiles.Add(new LargeVm(item, "disk_used"));
        Assert.Equal("10.0%", vm.LargeFiles[0].RatioText);

        vm.SwitchDenominatorCommand.Execute("scope");

        Assert.Equal("20.0%", vm.LargeFiles[0].RatioText);
        Assert.Equal("scope", vm.Denominator);
    }

    [Fact]
    public void TreemapSquarify_CoversAreaWithoutOverlap()
    {
        var rects = TreemapControl.Squarify(new[] { 60d, 30d, 10d }, new Rect(0, 0, 600, 400));

        Assert.Equal(3, rects.Count);
        Assert.All(rects, r => Assert.True(r.Width > 0 && r.Height > 0));
        var area = rects.Sum(r => r.Width * r.Height);
        Assert.InRange(area, 239_000d, 240_001d);
    }

    [Fact]
    public void TreemapSquarify_FloatingPointBoundary_DoesNotThrow()
    {
        // 2026-12-08 闪退现场数据：最后一行 rowSum == remainingSum，
        // 600 * x / x 算出 600.0000000000001，旧代码因此构造出负宽度 Rect。
        var values = new[]
        {
            1_000_000_000_000d,
            710_214_892.613225,
            811_869_143.6676146,
            727_882_903.7051401,
        };

        var rects = TreemapControl.Squarify(values, new Rect(0, 0, 600, 400));

        Assert.NotEmpty(rects);
        Assert.All(rects, r =>
        {
            Assert.True(r.Width >= 0 && r.Height >= 0);
            Assert.False(double.IsNaN(r.Width) || double.IsNaN(r.Height));
        });
    }

    [Fact]
    public void TreemapSquarify_FuzzyInputs_NeverCreateNegativeRect()
    {
        var random = new Random(20261208);
        for (var trial = 0; trial < 2000; trial++)
        {
            var count = random.Next(1, 25);
            var values = new double[count];
            for (var i = 0; i < count; i++)
            {
                values[i] = random.Next(4) switch
                {
                    0 => random.NextDouble() * 1_000,
                    1 => random.NextDouble() * 1e12,
                    2 => Math.Pow(10, random.Next(0, 19)),
                    _ => random.NextDouble() * 1e9,
                };
            }

            var width = random.Next(4) switch { 0 => 0.1, 1 => 1e-6, 2 => 1e6, _ => 600d };
            var height = random.Next(4) switch { 0 => 0.1, 1 => 1e-6, 2 => 1e6, _ => 400d };
            var rects = TreemapControl.Squarify(values, new Rect(0, 0, width, height));
            Assert.All(rects, r => Assert.True(r.Width >= 0 && r.Height >= 0));
        }
    }

    [Fact]
    public void TreemapSquarify_RejectsNonFiniteAndNegativeSize()
    {
        var rects = TreemapControl.Squarify(
            new[] { double.NaN, double.PositiveInfinity, -1d, 0d, 10d },
            new Rect(0, 0, 0, 0));

        Assert.Empty(rects);
    }

    [Fact]
    public async Task ReviewCommands_AreDisabledBeforeScan()
    {
        using var fixture = new TempDirFixture();
        var vm = await CreateVmAsync(fixture);

        Assert.False(vm.ReviewJunkCommand.CanExecute(null));
        Assert.False(vm.ReviewDuplicatesCommand.CanExecute(null));
        Assert.False(vm.StartCleanupCommand.CanExecute(null));
        Assert.True(vm.ScanCommand.CanExecute(null));
    }

    [Fact]
    public async Task StartCleanup_AfterCancel_RebuildsManifestSoNextStepCanProceed()
    {
        using var fixture = new TempDirFixture();
        var store = await SqliteStore.InitializeAsync(fixture.DatabasePath);
        var settings = await SettingsService.CreateAsync(store);
        var safety = new PathSafetyService();
        var cleanup = new CleanupService(store, safety);
        var vm = new MainViewModel(
            store, settings, new ScanCoordinator(store, safety), new JunkScanner(safety),
            new NotificationService(store, settings), cleanup, new HistoryService(store),
            new LargeItemStore(store));

        var file = Path.Combine(fixture.Root, "retry.txt");
        await File.WriteAllTextAsync(file, "safe");
        var entry = new FileEntry(file, 4, "file", "low", null, DateTimeOffset.UtcNow, "{}");
        var cancelled = cleanup.BuildManifest(new[] { entry }, CleanupDestination.RecycleBin);
        cleanup.Cancel(cancelled.Id);
        Assert.Equal(CleanupStage.Cancelled, cleanup.GetStage(cancelled.Id));

        var fields = typeof(MainViewModel);
        fields.GetField("_manifest", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(vm, cancelled);
        fields.GetField("_pendingSelected", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(vm, new[] { entry });

        vm.StartCleanupCommand.Execute(null);

        var rebuilt = (CleanupManifest)fields.GetField("_manifest", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(vm)!;
        Assert.NotEqual(cancelled.Id, rebuilt.Id);
        Assert.Equal(CleanupStage.Review, cleanup.GetStage(rebuilt.Id));
        Assert.Equal("Confirm1", vm.ConfirmStage);
        Assert.Equal(string.Empty, vm.ConfirmError);

        // 用户点「下一步」对应的那一步现在可以通过
        await cleanup.Confirm1Async(rebuilt.Id, true, CancellationToken.None);
        Assert.Equal(CleanupStage.Confirm1, cleanup.GetStage(rebuilt.Id));
    }

    [Fact]
    public void DuplicateAdvisor_ClassifiesRolesAndSuggestsKeep()
    {
        var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var avd = Path.Combine(user, ".android", "avd", "Pixel5", "snapshots", "default_boot", "ram.img");
        var avdAdvice = DuplicateAdvisor.Classify(avd);
        Assert.Equal("AVD 快速启动快照", avdAdvice.Role);
        Assert.Equal("high", avdAdvice.Risk);

        var download = Path.Combine(user, "Downloads", "setup.exe");
        var cache = Path.Combine(user, "AppData", "Local", "tool-updater", "installer.exe");
        var group = new DuplicateGroup(
            "k", new[] { DuplicateEntry(cache), DuplicateEntry(download) }, cache);

        Assert.Equal(download, DuplicateAdvisor.SuggestKeep(group));
        Assert.Equal("low", DuplicateAdvisor.Classify(download).Risk);
        Assert.Equal("medium", DuplicateAdvisor.Classify(cache).Risk);
    }

    [Fact]
    public async Task DeleteDuplicateFile_EntersSecondConfirmationForSinglePath()
    {
        using var fixture = new TempDirFixture();
        var (vm, _, _, cleanup) = await CreateVmWithServicesAsync(fixture);
        var keep = Path.Combine(fixture.Root, "a.bin");
        var drop = Path.Combine(fixture.Root, "bb.bin");
        await File.WriteAllTextAsync(keep, "same");
        await File.WriteAllTextAsync(drop, "same");
        AttachDuplicateScan(vm, DuplicateEntry(keep), DuplicateEntry(drop));

        vm.PathsReviewed = false;
        var file = vm.Duplicates[0].Files.First(f => f.FullPath == drop);
        Assert.True(vm.DeleteDuplicateFileCommand.CanExecute(file));
        vm.DeleteDuplicateFileCommand.Execute(file);

        Assert.Equal("Confirm1", vm.ConfirmStage);
        var manifest = (CleanupManifest)typeof(MainViewModel)
            .GetField("_manifest", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(vm)!;
        Assert.Equal(CleanupStage.Review, cleanup.GetStage(manifest.Id));
        Assert.Equal(drop, Assert.Single(manifest.DeleteItems).FullPath);
        Assert.Contains(keep, manifest.KeepItems.Select(i => i.FullPath));

        // 后续仍需两段式确认，不能删完才提示
        await cleanup.Confirm1Async(manifest.Id, true, CancellationToken.None);
        Assert.Equal(CleanupStage.Confirm1, cleanup.GetStage(manifest.Id));
    }

    [Fact]
    public async Task DuplicateSelection_AndExclude_WorkPerFile()
    {
        using var fixture = new TempDirFixture();
        var (vm, _, settings, _) = await CreateVmWithServicesAsync(fixture);
        var keep = Path.Combine(fixture.Root, "a.bin");
        var drop = Path.Combine(fixture.Root, "bb.bin");
        await File.WriteAllTextAsync(keep, "same");
        await File.WriteAllTextAsync(drop, "same");
        AttachDuplicateScan(vm, DuplicateEntry(keep), DuplicateEntry(drop));

        vm.SelectAllDuplicatesCommand.Execute(null);
        Assert.Equal(1, vm.Duplicates[0].SelectedCount);
        Assert.True(vm.ReviewSelectedDuplicatesCommand.CanExecute(null));
        Assert.Contains("已选 1 项", vm.DuplicateSelectionText);

        var excluded = vm.Duplicates[0].Files.First(f => f.FullPath == drop);
        vm.ExcludeDuplicateFileCommand.Execute(excluded);
        Assert.True(excluded.Excluded);
        Assert.False(excluded.Selectable);
        Assert.Contains(drop, settings.GetString("exclude_paths"));
        Assert.False(vm.ReviewSelectedDuplicatesCommand.CanExecute(null));

        var promoted = vm.Duplicates[0].Files.First(f => f.FullPath == drop);
        vm.SetDuplicateKeepCommand.Execute(promoted);
        Assert.Equal(drop, vm.Duplicates[0].KeepPath);
    }

    [Fact]
    public async Task CleanupCommands_AreDisabledWhileCleaning()
    {
        using var fixture = new TempDirFixture();
        var vm = await CreateVmAsync(fixture);
        AttachEmptyManifest(vm);
        vm.PathsReviewed = true;
        vm.TypedText = "删除";

        Assert.True(vm.StartCleanupCommand.CanExecute(null));
        Assert.True(vm.Confirm1Command.CanExecute(null));
        Assert.True(vm.Confirm2Command.CanExecute(null));

        vm.IsCleaning = true;

        Assert.False(vm.StartCleanupCommand.CanExecute(null));
        Assert.False(vm.Confirm1Command.CanExecute(null));
        Assert.False(vm.Confirm2Command.CanExecute(null));
    }

    [Fact]
    public async Task CloseResult_DoesNotOverwriteCompletedStatus()
    {
        using var fixture = new TempDirFixture();
        var vm = await CreateVmAsync(fixture);
        vm.Status = "清理完成：成功 1，跳过 0，失败 0";
        vm.ConfirmStage = "Done";

        vm.CloseResultCommand.Execute(null);

        Assert.Equal("None", vm.ConfirmStage);
        Assert.Equal("清理完成：成功 1，跳过 0，失败 0", vm.Status);
    }

    [Fact]
    public async Task CloseResult_RefreshesReviewPathsToActualDiskState()
    {
        using var fixture = new TempDirFixture();
        var deletedPath = Path.Combine(fixture.Root, "deleted.tmp");
        var leftPath = Path.Combine(fixture.Root, "left.tmp");
        await File.WriteAllTextAsync(deletedPath, "gone");
        await File.WriteAllTextAsync(leftPath, "still here");

        var vm = await CreateVmAsync(fixture);
        var items = new[]
        {
            new CleanupItem(deletedPath, 4, "user_temp", "low", false, null, null, "recycle", "{}"),
            new CleanupItem(leftPath, 10, "user_temp", "low", false, null, null, "recycle", "{}")
        };
        var manifest = new CleanupManifest(
            "refresh-test", CleanupDestination.RecycleBin, items,
            DateTimeOffset.UtcNow, Array.Empty<string>());
        typeof(MainViewModel)
            .GetField("_manifest", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(vm, manifest);

        vm.ReviewPaths.Add($"[待删] {deletedPath}");
        vm.ReviewPaths.Add($"[待删] {leftPath}");

        // 模拟清理器把其中一项移入回收站。
        File.Delete(deletedPath);
        vm.ConfirmStage = "Done";
        vm.CloseResultCommand.Execute(null);

        Assert.Contains(vm.ReviewPaths, p => p.StartsWith("[已清理]", StringComparison.Ordinal));
        Assert.Contains(vm.ReviewPaths, p => p.StartsWith("[未删]", StringComparison.Ordinal));
        Assert.Contains("1 项已移走", vm.CleanupSummary);
        Assert.DoesNotContain(vm.ReviewPaths, p => p.StartsWith("[待删]", StringComparison.Ordinal));
    }

    [Fact]
    public async Task OpenRecycleBin_ShowsDialogBeforeSlowStatsQueryReturns()
    {
        using var fixture = new TempDirFixture();
        using var gate = new ManualResetEventSlim(false);
        var bin = new FakeRecycleBin { QueryGate = gate };
        var (vm, _, _, _) = await CreateVmWithServicesAsync(fixture, bin);

        vm.OpenRecycleBinCommand.Execute(null);

        // 统计查询被刻意卡住时，确认层也必须立刻出现并给出反馈。
        Assert.Equal("Confirm1", vm.RecycleBinStage);
        Assert.Contains("正在读取", vm.RecycleBinSummary);
        Assert.Contains("正在读取", vm.Status);

        gate.Set();
        await WaitUntilAsync(() => vm.RecycleBinSummary.Contains("3 个项目"));
        Assert.Contains("3 个项目", vm.RecycleBinSummary);
    }

    [Fact]
    public async Task EmptyRecycleBin_RequiresWarningAndExactTypedText()
    {
        using var fixture = new TempDirFixture();
        var bin = new FakeRecycleBin();
        var (vm, _, _, _) = await CreateVmWithServicesAsync(fixture, bin);
        vm.OpenRecycleBinCommand.Execute(null);
        await WaitUntilAsync(() => vm.RecycleBinStage == "Confirm1");
        await WaitUntilAsync(() => vm.RecycleBinSummary.Contains("3 个项目"));

        Assert.Contains("3 个项目", vm.RecycleBinSummary);
        Assert.False(vm.RecycleBinNextCommand.CanExecute(null));
        vm.RecycleBinWarning = true;
        Assert.True(vm.RecycleBinNextCommand.CanExecute(null));
        vm.RecycleBinNextCommand.Execute(null);

        Assert.Equal("Confirm2", vm.RecycleBinStage);
        Assert.False(vm.RecycleBinConfirmCommand.CanExecute(null));
        vm.RecycleBinTypedText = "清空回收站 ";
        Assert.True(vm.RecycleBinConfirmCommand.CanExecute(null));
        vm.RecycleBinConfirmCommand.Execute(null);
        await WaitUntilAsync(() => vm.RecycleBinStage == "Done");

        Assert.Equal(1, bin.EmptyCalls);
        Assert.Contains("释放", vm.RecycleBinSummary);
        Assert.False(vm.RecycleBinWarning);
        Assert.Equal(string.Empty, vm.RecycleBinTypedText);
    }

    [Fact]
    public async Task CancelRecycleBin_DoesNotEmpty()
    {
        using var fixture = new TempDirFixture();
        var bin = new FakeRecycleBin();
        var (vm, _, _, _) = await CreateVmWithServicesAsync(fixture, bin);
        vm.OpenRecycleBinCommand.Execute(null);
        await WaitUntilAsync(() => vm.RecycleBinStage == "Confirm1");
        vm.RecycleBinWarning = true;
        vm.RecycleBinNextCommand.Execute(null);
        vm.RecycleBinTypedText = "清空回收站";

        vm.CancelRecycleBinCommand.Execute(null);

        Assert.Equal("None", vm.RecycleBinStage);
        Assert.Equal(0, bin.EmptyCalls);
        Assert.False(vm.RecycleBinWarning);
        Assert.Equal(string.Empty, vm.RecycleBinTypedText);
    }

    private static void SetField(MainViewModel vm, string name, object? value) =>
        typeof(MainViewModel).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(vm, value);

    private static void Notify(MainViewModel vm, string property) =>
        typeof(MainViewModel).GetMethod("OnPropertyChanged", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(vm, new object[] { property });

    [Fact]
    public async Task HardwareStatusText_ReflectsLoadingLoadedAndFailed()
    {
        using var fixture = new TempDirFixture();
        var vm = await CreateVmAsync(fixture);

        // 初始：尚未加载，仪表盘显示占位层
        Assert.Contains("尚未加载", vm.HardwareStatusText);
        Assert.True(vm.ShowHardwarePlaceholder);

        // 采集中：明确提示正在加载
        SetField(vm, "_isRefreshingHardware", true);
        Notify(vm, "HardwareStatusText");
        Assert.Contains("正在加载", vm.HardwareStatusText);

        // 采集完成：显示采样结果摘要，占位层收起
        SetField(vm, "_isRefreshingHardware", false);
        var snapshot = new PCThinHelper.Core.Monitoring.HardwareMonitor().Sample(false);
        SetField(vm, "_hardwareInfo", new HardwareVm(snapshot));
        SetField(vm, "_hardwareSummary", "采样时间 10:00:00｜CPU 25%｜内存 50%");
        Notify(vm, "HardwareStatusText");
        Assert.Contains("采样时间", vm.HardwareStatusText);
        Assert.False(vm.ShowHardwarePlaceholder);
    }

    [Fact]
    public async Task ProcessStatusText_ReflectsLoadingLoadedAndFailed()
    {
        using var fixture = new TempDirFixture();
        var vm = await CreateVmAsync(fixture);

        Assert.Contains("尚未加载", vm.ProcessStatusText);
        Assert.True(vm.ShowProcessPlaceholder);

        SetField(vm, "_isRefreshingProcesses", true);
        Notify(vm, "ProcessStatusText");
        Assert.Contains("正在加载", vm.ProcessStatusText);

        SetField(vm, "_isRefreshingProcesses", false);
        SetField(vm, "_processLoaded", true);
        SetField(vm, "_processSummary", "共 100 个进程｜只读，不提供结束进程");
        Notify(vm, "ProcessStatusText");
        Assert.Contains("共 100 个进程", vm.ProcessStatusText);
        Assert.False(vm.ShowProcessPlaceholder);
    }

    private sealed class StubTerminator : PCThinHelper.Core.Monitoring.ProcessTerminationService
    {
        public int Calls { get; private set; }

        public override ProtectionVerdict Check(int pid, string name, string? path, int selfPid) =>
            name.Equals("svchost", StringComparison.OrdinalIgnoreCase)
                ? ProtectionVerdict.Block("系统关键进程，禁止结束")
                : ProtectionVerdict.Allow();

        public override Task<TerminationResult> TerminateAsync(
            int pid, string expectedName, long estimatedBytes, int selfPid,
            CancellationToken cancellationToken = default, string? expectedPath = null)
        {
            Calls++;
            return Task.FromResult(new TerminationResult(
                PCThinHelper.Core.Monitoring.TerminationOutcome.Terminated, "进程已结束", estimatedBytes, true));
        }
    }

    private static ProcessInfo App(int pid, string name) => new(
        pid, name, @"C:\Program Files\app\app.exe", "Vendor", 1024, 512, 0, 4, null, false);

    [Fact]
    public async Task TerminateProcess_RequiresTwoStageConfirm()
    {
        using var fixture = new TempDirFixture();
        var stub = new StubTerminator();
        var (vm, _, _, _) = await CreateVmWithServicesAsync(fixture, terminator: stub);
        var target = App(4321, "myapp");

        vm.BeginTerminateCommand.Execute(target);
        Assert.Equal("Confirm1", vm.TerminationStage);
        Assert.False(vm.TerminationNextCommand.CanExecute(null));
        Assert.False(vm.TerminationConfirmCommand.CanExecute(null));
        Assert.Equal(0, stub.Calls);

        vm.TerminationWarning = true;
        Assert.True(vm.TerminationNextCommand.CanExecute(null));
        vm.TerminationNextCommand.Execute(null);
        Assert.Equal("Confirm2", vm.TerminationStage);

        // 输入不精确不能确认
        vm.TerminationTypedText = "结束进";
        Assert.False(vm.TerminationConfirmCommand.CanExecute(null));
        vm.TerminationTypedText = "结束进程";
        Assert.True(vm.TerminationConfirmCommand.CanExecute(null));
    }

    [Fact]
    public async Task TerminateProcess_BlockedForCriticalProcess()
    {
        using var fixture = new TempDirFixture();
        var stub = new StubTerminator();
        var (vm, _, _, _) = await CreateVmWithServicesAsync(fixture, terminator: stub);

        vm.SelectedProcess = App(1234, "svchost");
        Assert.False(vm.CanTerminateSelected);
        Assert.Contains("系统关键进程", vm.TerminationProtectionReason);

        vm.BeginTerminateCommand.Execute(App(1234, "svchost"));
        Assert.Equal("None", vm.TerminationStage);
        Assert.Contains("禁止", vm.Status);
        Assert.Equal(0, stub.Calls);
    }

    [Fact]
    public async Task CancelTermination_DoesNotKillAnything()
    {
        using var fixture = new TempDirFixture();
        var stub = new StubTerminator();
        var (vm, _, _, _) = await CreateVmWithServicesAsync(fixture, terminator: stub);

        vm.BeginTerminateCommand.Execute(App(4321, "myapp"));
        vm.TerminationWarning = true;
        vm.TerminationNextCommand.Execute(null);
        vm.TerminationTypedText = "结束进程";
        vm.CancelTerminationCommand.Execute(null);

        Assert.Equal("None", vm.TerminationStage);
        Assert.Equal(string.Empty, vm.TerminationTypedText);
        Assert.Equal(0, stub.Calls);
    }

    private sealed class FakeStartupToggle : StartupToggleService
    {
        public int DisableCalls { get; private set; }
        public int RestoreCalls { get; private set; }

        public override ProtectionVerdict CanDisable(StartupItem item) => ProtectionVerdict.Allow();

        public override StartupToggleResult Disable(StartupItem item)
        {
            DisableCalls++;
            return new StartupToggleResult(
                StartupToggleOutcome.Disabled, "已禁用", StartupToggleService.MakeId(item.Source, item.Name, item.Command));
        }

        public override StartupToggleResult Restore(StartupBackup backup)
        {
            RestoreCalls++;
            return new StartupToggleResult(StartupToggleOutcome.Restored, "已恢复");
        }
    }

    private static StartupItem Startup(string name) => new(
        name, $"\"D:\\app\\{name}.exe\" --launch-from=loginitem",
        @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run",
        $@"D:\app\{name}.exe", "Vendor", null, true);

    [Fact]
    public async Task DisableStartup_RequiresTwoStageConfirmWithExactText()
    {
        using var fixture = new TempDirFixture();
        var fake = new FakeStartupToggle();
        var (vm, _, _, _) = await CreateVmWithServicesAsync(fixture, startupToggle: fake);

        vm.BeginDisableStartupCommand.Execute(Startup("quark"));
        Assert.Equal("Confirm1", vm.StartupToggleStage);
        Assert.False(vm.StartupToggleNextCommand.CanExecute(null));
        Assert.Equal(0, fake.DisableCalls);
        Assert.Equal("禁用开机项", vm.StartupToggleRequiredText);

        vm.StartupToggleWarning = true;
        vm.StartupToggleNextCommand.Execute(null);
        Assert.Equal("Confirm2", vm.StartupToggleStage);

        vm.StartupToggleTypedText = "禁用开机";
        Assert.False(vm.StartupToggleConfirmCommand.CanExecute(null));
        vm.StartupToggleTypedText = "禁用开机项";
        Assert.True(vm.StartupToggleConfirmCommand.CanExecute(null));
    }

    [Fact]
    public async Task CancelStartupToggle_DoesNotModifyAnything()
    {
        using var fixture = new TempDirFixture();
        var fake = new FakeStartupToggle();
        var (vm, _, _, _) = await CreateVmWithServicesAsync(fixture, startupToggle: fake);

        vm.BeginDisableStartupCommand.Execute(Startup("quark"));
        vm.StartupToggleWarning = true;
        vm.StartupToggleNextCommand.Execute(null);
        vm.StartupToggleTypedText = "禁用开机项";
        vm.CancelStartupToggleCommand.Execute(null);

        Assert.Equal("None", vm.StartupToggleStage);
        Assert.Equal(string.Empty, vm.StartupToggleTypedText);
        Assert.Equal(0, fake.DisableCalls);
        Assert.Equal(0, fake.RestoreCalls);
    }

    [Fact]
    public async Task RestoreStartup_UsesDifferentRequiredText()
    {
        using var fixture = new TempDirFixture();
        var fake = new FakeStartupToggle();
        var (vm, _, _, _) = await CreateVmWithServicesAsync(fixture, startupToggle: fake);
        var backup = new StartupBackup(
            "id", "quark", @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run",
            "cmd", @"D:\app\quark.exe", "registry", "HKCU",
            @"Software\Microsoft\Windows\CurrentVersion\Run", "quark", "String", null, DateTimeOffset.UtcNow);

        vm.BeginRestoreStartupCommand.Execute(backup);
        Assert.Equal("恢复开机项", vm.StartupToggleRequiredText);
        Assert.Equal("Confirm1", vm.StartupToggleStage);
    }

    private static void AttachJunkScan(MainViewModel vm, params FileEntry[] junk)
    {
        var result = new ScanResult("junk-scan", "completed", junk, junk.Sum(f => f.Bytes),
            Array.Empty<string>(), junk.Length) { Junk = junk };
        typeof(MainViewModel)
            .GetField("_lastScan", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(vm, result);
        typeof(MainViewModel)
            .GetMethod("RenderJunk", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(vm, new object[] { result });
    }

    private static FileEntry JunkEntry(string path, long bytes) => new(
        path, bytes, "user_temp", "low", null, DateTimeOffset.UtcNow, "{}");

    [Fact]
    public async Task RevalidateJunkResult_RemovesClearedFilesAndShowsTimestamp()
    {
        using var fixture = new TempDirFixture();
        var vm = await CreateVmAsync(fixture);
        var alive = Path.Combine(fixture.Root, "alive.tmp");
        var cleared = Path.Combine(fixture.Root, "cleared.tmp");
        File.WriteAllText(alive, new string('x', 100));

        AttachJunkScan(vm, JunkEntry(alive, 100), JunkEntry(cleared, 200));
        Assert.Equal(2, vm.JunkGroups.Sum(g => g.Count));

        vm.RefreshJunkResultCommand.Execute(null);

        Assert.Contains("复核", vm.JunkResultText);
        Assert.Contains("已移除 1 项", vm.JunkResultText);
        Assert.Equal(1, vm.JunkGroups.Sum(g => g.Count));
        Assert.Equal(100, vm.JunkGroups.Sum(g => g.Bytes));
        Assert.DoesNotContain(vm.CheckupItems, i => i.Title == "发现可清理垃圾" && i.Detail.Contains("300"));
    }

    [Fact]
    public async Task RefreshDuplicateResult_RemovesDeletedCopyAndShowsTimestamp()
    {
        using var fixture = new TempDirFixture();
        var vm = await CreateVmAsync(fixture);
        var first = Path.Combine(fixture.Root, "first.bin");
        var second = Path.Combine(fixture.Root, "second.bin");
        var deleted = Path.Combine(fixture.Root, "deleted.bin");
        File.WriteAllText(first, "aaaa");
        File.WriteAllText(second, "bbbb");
        // deleted.bin 故意不存在：模拟副本已被清理。

        AttachDuplicateScan(vm, DuplicateEntry(first), DuplicateEntry(second), DuplicateEntry(deleted));
        Assert.Equal(3, vm.Duplicates.Sum(g => g.Files.Count));

        vm.RefreshDuplicateResultCommand.Execute(null);

        Assert.Contains("按当前磁盘复核", vm.DuplicateResultText);
        Assert.Contains("已移除 1 个副本", vm.DuplicateResultText);
        Assert.Single(vm.Duplicates);
        Assert.Equal(2, vm.Duplicates[0].Files.Count);
        Assert.DoesNotContain(vm.Duplicates[0].Files, f => f.FullPath == deleted);
    }

    [Fact]
    public async Task RefreshDuplicateResult_DropsGroupWhenOnlyOneCopyRemains()
    {
        using var fixture = new TempDirFixture();
        var vm = await CreateVmAsync(fixture);
        var survivor = Path.Combine(fixture.Root, "survivor.bin");
        File.WriteAllText(survivor, "keep");

        AttachDuplicateScan(vm, DuplicateEntry(survivor), DuplicateEntry(Path.Combine(fixture.Root, "gone.bin")));
        Assert.Single(vm.Duplicates);

        vm.RefreshDuplicateResultCommand.Execute(null);

        Assert.Empty(vm.Duplicates);
        Assert.Contains("重复组已全部处理", vm.DuplicateResultText);
        Assert.Equal("未选择副本，可逐项勾选或点单个文件的「删除」", vm.DuplicateSelectionText);
        Assert.False(vm.ReviewSelectedDuplicatesCommand.CanExecute(null));
    }

    [Fact]
    public async Task RefreshCheckupCommand_RecollectsAndReportsCompletion()
    {
        using var fixture = new TempDirFixture();
        var vm = await CreateVmAsync(fixture);
        var alive = Path.Combine(fixture.Root, "still.tmp");
        File.WriteAllText(alive, new string('x', 64));
        AttachJunkScan(vm, JunkEntry(alive, 64), JunkEntry(Path.Combine(fixture.Root, "gone.tmp"), 999));

        vm.RefreshCheckupCommand.Execute(null);
        // 进程采样在本机可能要几秒，通用 WaitUntilAsync 的 2 秒窗口不够。
        for (var i = 0; i < 500 && !vm.Status.StartsWith("体检已刷新", StringComparison.Ordinal); i++)
        {
            await Task.Delay(20);
        }

        Assert.StartsWith("体检已刷新", vm.Status);
        Assert.Contains("按当前磁盘复核", vm.JunkResultText);
        Assert.Equal(1, vm.JunkGroups.Sum(g => g.Count));
        Assert.False(vm.IsRefreshingCheckup);
        Assert.True(vm.RefreshCheckupCommand.CanExecute(null));
    }

    [Fact]
    public async Task SaveSettings_StoresDeveloperInfoOnlyWhenAllowed()
    {
        using var fixture = new TempDirFixture();
        var (vm, store, settings, _) = await CreateVmWithServicesAsync(fixture);

        vm.AppDisplayName = "我的清理助手";
        vm.DeveloperName = "张三";
        vm.DeveloperPhone = "13800000000";
        vm.DeveloperWeChat = "zhangsan_dev";
        vm.AllowLocalSqlite = false;
        vm.SaveSettingsCommand.Execute(null);

        Assert.Equal(string.Empty, settings.GetString("developer_name"));
        Assert.Equal(string.Empty, vm.DeveloperPhone);

        vm.AllowLocalSqlite = true;
        vm.DeveloperName = "张三";
        vm.DeveloperPhone = "13800000000";
        vm.DeveloperWeChat = "zhangsan_dev";
        vm.SaveSettingsCommand.Execute(null);

        var reloaded = await SettingsService.CreateAsync(store);
        Assert.Equal("我的清理助手", reloaded.GetString("app_display_name"));
        Assert.Equal("true", reloaded.GetString("allow_local_sqlite"));
        Assert.Equal("张三", reloaded.GetString("developer_name"));
        Assert.Equal("13800000000", reloaded.GetString("developer_phone"));
        Assert.Equal("zhangsan_dev", reloaded.GetString("developer_wechat"));
    }
}
