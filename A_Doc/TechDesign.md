# PC 瘦身助手 · 技术设计（TechDesign）

| 项 | 内容 |
|---|---|
| 项目代号 | AI_041PCThinHelper |
| 文档版本 | v1.0（首版技术设计，对应 `Requirement.md` v1.4，TBD-1~11 已全部拍板） |
| 编写日期 | 2026-11-26 |
| 参考文档 | `Requirement.md` v1.4；6001–6021 站点群 `A_Doc/TechDesign.md` 体系 |
| 已定主栈 | **.NET 8 LTS + WPF（MVVM）+ CommunityToolkit.Mvvm + Microsoft.Data.Sqlite + Serilog** |
| 交付形态 | Windows x64 **自包含单文件 `.exe`**（`dotnet publish -r win-x64 --self-contained true -p:PublishSingleFile=true`） |
| 平台范围 | Windows 10 1809+ / 11 x64；M1 不做 ARM64 / Linux / macOS |
| 数据范围 | 全部本地；**零网络请求、零遥测、零账号** |

---

## 1. 架构总览

```text
┌──────────────────────────────────────────────────────────────────────┐
│ PCThinHelper.exe（WPF，Windows x64，自包含单文件）                    │
│                                                                      │
│  ┌──────────────────────── Views / ViewModels ──────────────────────┐ │
│  │ Dashboard  垃圾清理  重复文件  大文件/大目录  历史  设置          │ │
│  │ 复核页 + 第一次确认 + 第二次确认（强制输入确认文字）              │ │
│  └───────────────────────────┬──────────────────────────────────────┘ │
│                              │ IProgress<T> / Command / 事件聚合      │
│  ┌───────────────────────────▼──────────────────────────────────────┐ │
│  │ Core 服务层（PCThinHelper.Core）                                 │ │
│  │ ScanCoordinator ─┬─ JunkScanner（分类注册表）                    │ │
│  │                  ├─ DuplicateScanner（size bucket + SHA-256）    │ │
│  │                  ├─ LargeItemAnalyzer（单次遍历 + 占比）          │ │
│  │                  └─ PathSafetyService（保护路径/链接/白名单）     │ │
│  │ CleanupService（状态机 + 两段确认） / RecycleBinGateway           │ │
│  │ NotificationService / SettingsService / HistoryService / Logger   │ │
│  └───────────────────────────┬──────────────────────────────────────┘ │
│                              │                                        │
│  ┌───────────────────────────▼──────────────────────────────────────┐ │
│  │ Data 层：SQLite（%LOCALAPPDATA%\PCThinHelper\pcthinhelper.db）    │ │
│  │ 8 张业务表 + meta 版本表；WAL；无明文配置密钥                     │ │
│  └──────────────────────────────────────────────────────────────────┘ │
└───────────────────────────────┬──────────────────────────────────────┘
                                │ 本机 Windows API（无网络）
              DriveInfo / FileSystem / Shell(回收站) / Registry(仅 M2 只读)
```

### 1.1 分层职责

| 层 | 职责 | 禁止事项 |
|---|---|---|
| Views | XAML 呈现、动画、深色卡片样式、占比条 | 不写业务逻辑、不直接访问 SQLite |
| ViewModels | 命令、状态、分页/排序、`ObservableCollection`、弹窗导航 | 不直接枚举磁盘、不直接调删除 API |
| Core.Services | 扫描/哈希/统计/清理状态机/提醒判定/配置读写 | 不引用 WPF 类型；可独立单测 |
| Data | SQLite 迁移、仓储、事务 | 不存确认输入文字本身，只存校验结果 |
| Windows 网关 | `DriveInfo`、文件系统、回收站 API、注册表（M2） | 不发起 HTTP；不静默提权 |

### 1.2 关键设计决策（D-01 ~ D-12）

| 编号 | 决策 | 理由 / 后果 |
|---|---|---|
| D-01 | WPF + MVVM，不用 WinForms | 列表虚拟化、进度模板、深色卡片与占比条更易做（TBD-1） |
| D-02 | .NET 8 LTS，自包含单文件 | 目标机无需预装运行时；产物 80–150 MB（TBD-2） |
| D-03 | 一次目录遍历同时产出垃圾/重复/大文件三类结果 | 避免重复 I/O；注意重叠项只算一次"唯一占用" |
| D-04 | 重复判定 = 大小分桶 + SHA-256 流式哈希 + 缓存 | 避免同名误判；缓存键 `(fullPath, length, lastWriteUtc)` |
| D-05 | 占比默认分母 = 所在盘已用空间；另两种可切换 | 已用 = `TotalSize - AvailableFreeSpace`；分母为 0 显示「—」 |
| D-06 | 删除统一走两段式状态机，第二次必须输入精确文字 | 回收站「删除」、永久「永久删除」；服务层强制，UI 无法绕过 |
| D-07 | 默认删除走回收站；永久删除为显式选项 | 可恢复是防误删最后一道防线 |
| D-08 | 保护路径与垃圾白名单冲突时，**显式白名单叶子优先** | `C:\Windows` 受保护，但 `C:\Windows\Temp` 是登记的临时目录（中风险） |
| D-09 | 符号链接/联接点/重解析点一律不跟随、不删除 | 防止跨卷误统计与误删 |
| D-10 | 配置默认值来自只读 `appsettings.json`，用户覆盖写 SQLite | 便于升级时改默认值而不冲掉用户设置 |
| D-11 | M1 不做开机项管理；M2 做，先只读列出 | TBD-6；写操作如需开放另行拍板并复用两段确认 |
| D-12 | 不引入任何 HTTP 客户端依赖 | 从依赖层面保证「零联网」，而非只靠代码走查 |

---

## 2. 目录结构

```text
AI_041PCThinHelper/
├─ A_Doc/
│  ├─ Requirement.md        # v1.4，全部决策已拍板
│  ├─ TechDesign.md         # 本文档
│  ├─ DevPlan.md            # 待建
│  └─ A_TBD.md              # 待建（记录已关闭决策）
├─ src/
│  ├─ PCThinHelper.sln
│  ├─ PCThinHelper/                       # WPF 主程序（最终 exe）
│  │  ├─ App.xaml / App.xaml.cs
│  │  ├─ Views/
│  │  │  ├─ MainWindow.xaml
│  │  │  ├─ DashboardView.xaml           # 磁盘状态 + 提醒入口
│  │  │  ├─ JunkCleanView.xaml
│  │  │  ├─ DuplicateView.xaml
│  │  │  ├─ LargeItemsView.xaml          # 占比条 + 钻取
│  │  │  ├─ ReviewListPage.xaml          # 待删清单复核（完整路径）
│  │  │  ├─ ConfirmDialog.xaml           # 第一次 / 第二次确认
│  │  │  ├─ HistoryView.xaml
│  │  │  └─ SettingsView.xaml
│  │  ├─ ViewModels/
│  │  ├─ Controls/RatioBar.xaml          # 占比条
│  │  ├─ Resources/Strings.resx          # 文案外置（M2 中英切换）
│  │  ├─ Themes/DarkCard.xaml            # 弹窗配色资源
│  │  └─ appsettings.json                # 只读默认阈值模板
│  ├─ PCThinHelper.Core/                  # 无 WPF 依赖，可单测
│  │  ├─ Abstractions/                   # 接口与 DTO
│  │  ├─ Scanning/
│  │  │  ├─ ScanCoordinator.cs
│  │  │  ├─ JunkScanner.cs / JunkCategories.cs
│  │  │  ├─ DuplicateScanner.cs / HashCache.cs
│  │  │  └─ LargeItemAnalyzer.cs / DirectoryTree.cs
│  │  ├─ Cleanup/
│  │  │  ├─ CleanupService.cs            # 状态机
│  │  │  ├─ CleanupManifest.cs
│  │  │  ├─ RecycleBinGateway.cs
│  │  │  └─ PathSafetyService.cs
│  │  ├─ Notifications/NotificationService.cs
│  │  ├─ Data/SqliteStore.cs / Migrations/*.sql
│  │  ├─ Configuration/SettingsService.cs
│  │  └─ Logging/AppLogger.cs / ErrorCodes.cs
│  └─ PCThinHelper.Tests/                 # xUnit，不进发布物
│     ├─ Scanning/ / Cleanup/ / Data/
│     └─ TempDirFixture.cs
└─ publish/win-x64/PCThinHelper.exe
```

---

## 3. 技术栈与依赖

| 依赖 | 用途 | 许可/备注 |
|---|---|---|
| .NET 8 SDK | 编译与 `dotnet publish` | LTS |
| WPF (`net8.0-windows`, `UseWPF=true`) | 桌面 UI | Windows Desktop 共享框架一部分 |
| CommunityToolkit.Mvvm | `ObservableObject` / `ICommand` / Messenger | MIT |
| Microsoft.Data.Sqlite | SQLite 读写 | MIT；随自包含发布打入 |
| Serilog（含 rolling file sink） | 结构化日志 | Apache-2.0 / MIT |
| xUnit + FluentAssertions | Core 单测 | 仅测试项目 |
| `Microsoft.VisualBasic.FileIO.FileSystem` | 回收站删除（`SendToRecycleBin`） | net8.0-windows 可用；若编译期缺失，显式引用 `Microsoft.VisualBasic` 或改用 `SHFileOperationW`（注意双 null 结尾） |
| ❌ 任何 HTTP 客户端 | 不使用 | 从依赖层禁止联网 |

---

## 4. 关键对象与接口（Core）

```csharp
public sealed record ScanOptions(
    IReadOnlyCollection<string> Roots,        // 扫描根（可含自定义目录）
    IReadOnlyCollection<string> Excludes,
    long DuplicateMinBytes,                   // 默认 1 MB
    long LargeFileBytes,                      // 默认 2 GB
    long LargeFolderBytes,                    // 默认 5 GB
    double LargeFolderDiskPercent);           // 默认 10

public sealed record ScanProgress(string Stage, int Percent, string? CurrentPath);

public sealed record FileEntry(
    string FullPath, long Bytes, string Category, string Risk,
    string? Sha256, DateTimeOffset ModifiedUtc, string FlagsJson);

public sealed record DuplicateGroup(string Key, IReadOnlyList<FileEntry> Files, string KeepPath);

public sealed record LargeItem(
    string FullPath, string Kind, long Bytes,
    double? RatioDisk, double? RatioScope, double? RatioParent,
    int FileCount, int DirCount, string OverlapJson);

public sealed record ScanResult(
    string TaskId, IReadOnlyList<FileEntry> Junk, IReadOnlyList<DuplicateGroup> Duplicates,
    IReadOnlyList<LargeItem> LargeFiles, IReadOnlyList<LargeItem> LargeFolders,
    long UniqueBytes, IReadOnlyList<string> SkippedPaths);

public interface IScanCoordinator
{
    Task<ScanResult> ScanAsync(ScanOptions options, IProgress<ScanProgress> progress, CancellationToken ct);
}

public interface IDuplicateScanner
{
    Task<IReadOnlyList<DuplicateGroup>> FindAsync(
        IEnumerable<FileEntry> files, long minBytes, IProgress<ScanProgress> p, CancellationToken ct);
}

public interface ILargeItemAnalyzer
{
    Task<(IReadOnlyList<LargeItem> Files, IReadOnlyList<LargeItem> Folders)> AnalyzeAsync(
        IEnumerable<FileEntry> files, ScanOptions options, long diskUsedBytes, long scopeBytes, CancellationToken ct);
}

public interface IPathSafetyService
{
    bool IsProtected(string fullPath);           // 保护路径判定（规范化后精确匹配 + 白名单叶子例外）
    bool IsReparsePoint(string fullPath);
    string Normalize(string path);               // Path.GetFullPath + 统一分隔符 + 去尾斜杠
    bool IsAllowedJunkTarget(string fullPath);   // 必须在登记的白名单目录内
}

public sealed record CleanupManifest(
    string Id, string Destination, IReadOnlyList<FileEntry> Items, long EstimatedBytes);
public sealed record CleanupResult(int Success, int Skipped, int Failed, long ActualBytes);

public enum CleanupStage { Review, Confirm1, Confirm2, Executing, Completed, Cancelled, Failed, Interrupted }

public interface ICleanupService
{
    CleanupManifest BuildManifest(IEnumerable<FileEntry> selected, string destination);
    bool ValidateTypedText(string typedText, string destination);  // 回收站「删除」/ 永久「永久删除」，精确匹配
    Task Confirm1Async(string manifestId, bool pathsReviewed, CancellationToken ct);
    Task Confirm2Async(string manifestId, string typedText, CancellationToken ct);  // 内部复用 ValidateTypedText，错则拒绝
    Task<CleanupResult> ExecuteAsync(string manifestId, IProgress<ScanProgress> p, CancellationToken ct);
}
```

**状态机约束**：`Confirm2Async` 未通过时 `ExecuteAsync` 抛 `InvalidOperationException`；状态只能单向前进；取消/异常只能进入 `Cancelled` / `Failed`，不能直接回 `Executing` 续跑。

---

## 5. 扫描引擎设计

### 5.1 单次遍历数据流

```text
枚举根目录（EnumerationOptions: RecurseSubdirectories=true,
  AttributesToSkip=ReparsePoint, IgnoreInaccessible=true,
  ReturnSpecialDirectories=false）
        │
        ├─ FileInfo.Length < 阈值 → 仍计入目录聚合，但不进重复哈希
        ├─ PathSafetyService.IsReparsePoint → 跳过并记入 SkippedPaths
        └─ 生成 FileEntry（完整路径、大小、分类、风险、修改时间、重叠标记）
                │
                ├─ JunkCategories.Match(path) → Junk 列表
                ├─ HashCache → size bucket → SHA-256 → DuplicateGroup
                └─ DirectoryTree.Aggregate(path, bytes) → LargeItems + 三种占比
```

- 遍历在 `Task.Run` 中执行，UI 通过 `IProgress<ScanProgress>` 更新（每 200 ms 或每 500 个文件节流一次）。
- `UniqueBytes` 用 `HashSet<string>(StringComparer.OrdinalIgnoreCase)` 去重完整路径，避免同一文件在垃圾/重复中大文件三处重复计数。
- `CancellationToken` 在每次目录切换、每 256 个文件、每次哈希块读取前检查。

### 5.2 重复文件判定

1. `DuplicateMinBytes` 默认 1 MB（`FileEntry.Length < min` 直接排除哈希，但仍保留在目录统计中）。
2. 按 `Length` 分桶，桶内 ≥ 2 个文件才计算哈希。
3. 哈希流式计算：`SHA256.HashData(File.OpenRead(path))`，缓冲区 1 MiB；缓存键 `(normalizedFullPath, length, lastWriteTimeUtc)`；缓存失效则重算。
4. 哈希相同才成组；组内含 2 个及以上路径，**全部展示**，默认保留项 = 最早 `CreationTimeUtc`，相同则路径字符串最短，用户可改。
5. 保护路径、链接、正在写入（打开失败/共享冲突）文件跳过，写 `SkippedPaths` 与日志。

### 5.3 垃圾文件分类注册表

| 分类 ID | 探测方式 | 风险 | 默认勾选 |
|---|---|---|---|
| `user_temp` | `%TEMP%` 目录内文件 | 低 | ✅ |
| `system_temp` | `C:\Windows\Temp`（**D-08 白名单叶子**） | 中 | ❌ |
| `browser_cache` | Edge/Chrome `User Data\Default\Cache`、`Code Cache`、`GPUCache` | 中 | ❌（TBD-5） |
| `thumbnail_cache` | `%LOCALAPPDATA%\Microsoft\Windows\Explorer\thumbcache_*.db` | 低（常被占用则跳过） | ✅ |
| `error_reports` | `%LOCALAPPDATA%\Microsoft\Windows\WER` | 中 | ❌ |
| `logs` | 本应用自身 `logs/` 之外的已登记日志目录 | 中 | ❌ |
| `update_residue` | `C:\Windows\SoftwareDistribution\Download`（白名单叶子，中风险） | 中 | ❌ |
| `recycle_bin` | Shell 枚举回收站 | 高 | ❌（独立确认） |

- 注册表项含 `Paths/Globs/Risk/DefaultSelected/Enabled`，用户自定义目录优先级低于排除列表。
- 被占用文件捕获 `IOException` / `UnauthorizedAccessException`，记入「跳过清单」，不中断任务。

### 5.4 大文件/大目录统计与占比算法

```text
diskUsed   = max(0, drive.TotalSize - drive.AvailableFreeSpace)
scopeBytes = UniqueBytes（本次扫描所有唯一文件字节数之和）
parentSize = DirectoryTree 中父节点的聚合字节数

ratio_disk   = bytes / diskUsed     （diskUsed == 0 → null，显示「—」）
ratio_scope  = bytes / scopeBytes   （scopeBytes == 0 → null）
ratio_parent = bytes / parentSize   （parentSize == 0 → null）

百分比 = Math.Round(ratio * 100, 1, MidpointRounding.AwayFromZero)
```

- 命中规则：单文件 `Bytes >= LargeFileBytes`（默认 2 GB）；目录 `Bytes >= LargeFolderBytes`（默认 5 GB）**或** `ratio_disk * 100 >= LargeFolderDiskPercent`（默认 10）。
- 目录聚合在遍历时自底向上累加；子项为 Top N（默认 20），用于「钻取」与「构成」展示。
- 占比分母默认 `disk_used`（TBD-9）；切换 `scope` / `parent` 时用已持久化的 `large_items` 三个字段重算显示，不重新扫盘。
- 保护路径内的大文件仍可显示占比，但标签为「系统/程序文件，谨慎处理」，且不在页面上提供删除入口（FR-4.2 / SEC-9）。

### 5.5 进度、取消与异常

| 阶段 | 进度权重 | 异常处理 |
|---|---|---|
| 枚举目录 | 40% | 无权限目录记跳过，继续 |
| 计算大小/聚合 | 20% | 单文件异常跳过，继续 |
| 计算哈希 | 30% | 共享冲突/读取失败跳过，继续 |
| 汇总与入库 | 10% | 事务失败整体标记 Failed，保留日志 |

取消后已写入的 `scan_items` 标记为任务状态 `Cancelled`，不产出提醒。

---

## 6. 安全路径与误删防护

### 6.1 保护路径优先级

1. 先 `Path.GetFullPath` 规范化并统一大小写比较（`OrdinalIgnoreCase`）。
2. 精确匹配保护根：`C:\Windows`、`C:\Program Files`、`C:\Program Files (x86)`、`C:\ProgramData`、`%APPDATA%`、`%LOCALAPPDATA%`、桌面/文档根目录。
3. **白名单叶子例外（D-08）**：仅当路径位于 `C:\Windows\Temp`、`C:\Windows\SoftwareDistribution\Download` 等已登记目录内，且来自对应垃圾分类，才允许进入候选集；仍按中风险默认不勾选。
4. 防止前缀欺骗：`C:\WindowsEvil` 不得因 `C:\Windows` 前缀被误判为受保护（用路径分隔符边界判断）。
5. 任何自定义扫描目录都不能覆盖保护根。

### 6.2 链接与重解析点

- `EnumerationOptions.AttributesToSkip = FileAttributes.ReparsePoint`；额外用 `File.GetAttributes` 二次校验。
- 删除前再次检查目标不是链接；若是则跳过并记录错误码 `E-CLEAN-REPARSE`。

### 6.3 清单快照与完整路径

- `BuildManifest` 生成 `cleanup_manifest`（内存）+ 写入 `cleanup_items`（SQLite 快照），每条含**完整绝对路径**，禁止截断。
- 复核页与两次确认弹窗都从同一 manifest 读取，避免「看到的和删的不是同一份」。
- manifest 在确认完成后锁定；取消后丢弃，不跨会话保留。

### 6.4 两段式确认状态机

```text
Review ──(勾选 pathsReviewed=true)──► Confirm1
Confirm1 ──(输入「删除」/「永久删除」精确匹配)──► Confirm2
Confirm2 ──(点击最终按钮)──► Executing ──► Completed
任意状态 ──(取消/X/Esc/返回/异常)──► Cancelled / Failed
进程崩溃后重启：未结束任务 → Interrupted，不自动续跑
```

| 确认 | 输入要求 | 服务层校验 |
|---|---|---|
| 第一次 | 勾选「我已核对上述路径」 | `pathsReviewed == true`，否则拒绝 |
| 第二次（回收站） | 手动输入「删除」 | `typedText.Trim() == "删除"`，否则拒绝 |
| 第二次（永久删除） | 手动输入「永久删除」+ 勾选警示 | 精确匹配 + `permanentWarning == true`，输入「删除」不通过 |
| 通用 | 不自动填充、不记住上次输入、不允许「不再提醒」抑制 | 状态机强制，UI 无 bypass 入口 |

---

## 7. 清理执行与回收站

### 7.1 删除实现

- 回收站：优先 `Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile/DeleteDirectory(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.DoNothing)`，避免操作系统自带确认框与我们的确认框重复。
- 编译期若该 API 不可用：显式引用 `Microsoft.VisualBasic` 程序集，或改用 `SHFileOperationW`（`FO_DELETE + FOF_ALLOWUNDO`，**必须正确构造双 null 结尾路径串**）。
- 永久删除：`File.Delete` / `Directory.Delete(path, recursive: true)`，仅在 `manifest.Destination == "permanent"` 且第二次确认通过后执行。
- 其他卷/网络路径回收站失败时捕获异常 → 记 `E-CLEAN-RECYCLE` 并跳过，不降级为永久删除。

### 7.2 逐项执行与部分失败

- 逐条删除，每条前后写日志与 `cleanup_items.result`；单条失败不中断后续。
- 删除完成后重新校验路径不存在（`File.Exists/Directory.Exists`），校验失败也记为失败。
- 统计成功/跳过/失败数与实际释放字节数，写入 `cleanup_tasks.actual_bytes`。

### 7.3 错误码

| 错误码 | 含义 | 用户提示 |
|---|---|---|
| `E-SCAN-ACCESS` | 目录/文件无权限 | 已跳过，可在设置中排除 |
| `E-SCAN-REPARSE` | 链接/联接点 | 已跳过，避免跨卷误统计 |
| `E-SCAN-HASH` | 哈希读取失败 | 该条目不参与重复判定 |
| `E-CLEAN-LOCKED` | 文件被占用 | 已跳过，关闭相关程序后重试 |
| `E-CLEAN-RECYCLE` | 回收站不可用 | 已跳过，未删除，未降级为永久删除 |
| `E-CLEAN-CONFIRM` | 确认未通过 | 需重新完成两次确认 |
| `E-CLEAN-CANCELLED` | 用户取消 | 已停止，不续跑 |

---

## 8. 提醒服务（NotificationService）

| 规则 | 实现 |
|---|---|
| 三类独立抑制 | `notifications.category ∈ {disk, duplicate, large_item}`，`suppressed=1` 只影响该类 |
| 当日一次 | `UNIQUE(category, shown_date)`，插入冲突则跳过 |
| 排序与数量 | 一轮扫描结束后按 `disk → large_item → duplicate` 入队，最多连续弹 2 张；其余写首页提示条 |
| 点击行为 | 全部只导航：`disk → Dashboard/Junk`、`duplicate → DuplicateView`、`large_item → LargeItemsView`；绝不直接删除 |
| 关闭行为 | X / Esc 只关当前弹窗；「不再提醒」写抑制标记；设置页可重置 |
| 阈值回落后再次跨越 | 新的一天新记录即可再次提醒（不做阈值回落状态持久化） |

---

## 9. 数据模型（SQLite）

### 9.1 表总览

| 表 | 用途 |
|---|---|
| `meta` | schema 版本、创建时间 |
| `settings` | 用户覆盖配置（键值对） |
| `scan_tasks` / `scan_items` | 扫描任务与结果条目 |
| `large_items` | 大文件/大目录分析结果与三种占比 |
| `cleanup_tasks` / `cleanup_items` | 清理任务、确认记录、待删快照与结果 |
| `notifications` | 提醒日期/类别/抑制状态 |
| `app_logs` | 结构化日志（90 天） |

### 9.2 关键 DDL（迁移 001_init.sql）

```sql
CREATE TABLE IF NOT EXISTS meta (
  key TEXT PRIMARY KEY, value TEXT NOT NULL
);
INSERT OR IGNORE INTO meta(key,value) VALUES ('schema_version','1');

CREATE TABLE IF NOT EXISTS settings (
  key TEXT PRIMARY KEY,
  value TEXT NOT NULL,
  updated_at TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS scan_tasks (
  id TEXT PRIMARY KEY,
  started_at TEXT NOT NULL,
  finished_at TEXT,
  status TEXT NOT NULL,              -- running/completed/cancelled/failed
  scope_json TEXT NOT NULL,
  file_count INTEGER NOT NULL DEFAULT 0,
  total_bytes INTEGER NOT NULL DEFAULT 0,
  unique_bytes INTEGER NOT NULL DEFAULT 0
);

CREATE TABLE IF NOT EXISTS scan_items (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  task_id TEXT NOT NULL REFERENCES scan_tasks(id),
  full_path TEXT NOT NULL,
  category TEXT NOT NULL,
  bytes INTEGER NOT NULL,
  risk TEXT NOT NULL,
  sha256 TEXT,
  flags_json TEXT,
  skipped_reason TEXT
);
CREATE INDEX IF NOT EXISTS ix_scan_items_task ON scan_items(task_id);
CREATE INDEX IF NOT EXISTS ix_scan_items_cat  ON scan_items(category);

CREATE TABLE IF NOT EXISTS large_items (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  task_id TEXT NOT NULL REFERENCES scan_tasks(id),
  kind TEXT NOT NULL,                -- file / folder
  full_path TEXT NOT NULL,
  bytes INTEGER NOT NULL,
  ratio_disk REAL,                   -- 0~100；NULL 表示分母为 0
  ratio_scope REAL,
  ratio_parent REAL,
  file_count INTEGER NOT NULL DEFAULT 0,
  dir_count INTEGER NOT NULL DEFAULT 0,
  modified_utc TEXT,
  overlap_json TEXT,
  excluded INTEGER NOT NULL DEFAULT 0,
  acknowledged INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX IF NOT EXISTS ix_large_task_kind ON large_items(task_id, kind);

CREATE TABLE IF NOT EXISTS cleanup_tasks (
  id TEXT PRIMARY KEY,
  created_at TEXT NOT NULL,
  finished_at TEXT,
  status TEXT NOT NULL,              -- Review/Confirm1/Confirm2/Executing/Completed/Cancelled/Failed/Interrupted
  destination TEXT NOT NULL,         -- recycle / permanent
  estimated_bytes INTEGER NOT NULL,
  actual_bytes INTEGER,
  item_count INTEGER NOT NULL,
  confirm1_at TEXT,
  confirm1_count INTEGER,
  confirm2_at TEXT,
  confirm2_count INTEGER,
  typed_check_ok INTEGER NOT NULL DEFAULT 0,
  permanent_warning INTEGER NOT NULL DEFAULT 0
);

CREATE TABLE IF NOT EXISTS cleanup_items (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  task_id TEXT NOT NULL REFERENCES cleanup_tasks(id),
  source_path TEXT NOT NULL,         -- 完整绝对路径，禁止截断
  bytes INTEGER NOT NULL,
  category TEXT,
  risk TEXT,
  keep_mark INTEGER NOT NULL DEFAULT 0,
  destination TEXT NOT NULL,
  result TEXT,                       -- success/skipped/failed
  error_code TEXT,
  result_at TEXT
);
CREATE INDEX IF NOT EXISTS ix_cleanup_items_task ON cleanup_items(task_id);

CREATE TABLE IF NOT EXISTS notifications (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  category TEXT NOT NULL,            -- disk / duplicate / large_item
  shown_date TEXT NOT NULL,          -- YYYY-MM-DD
  suppressed INTEGER NOT NULL DEFAULT 0,
  UNIQUE(category, shown_date)
);

CREATE TABLE IF NOT EXISTS app_logs (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  ts TEXT NOT NULL,
  level TEXT NOT NULL,
  stage TEXT,
  message TEXT NOT NULL,
  path TEXT,
  error_code TEXT
);
CREATE INDEX IF NOT EXISTS ix_logs_ts ON app_logs(ts);
```

### 9.3 数据库约定

- 连接串：`Data Source=%LOCALAPPDATA%\PCThinHelper\pcthinhelper.db;Pooling=True;Default Timeout=30`。
- 启动时执行幂等迁移，按 `meta.schema_version` 升级；WAL 模式；每次写用短事务。
- 百分比存 `REAL`（0–100），`NULL` 表示分母为 0；展示层统一 `F1` 格式。
- **不存确认输入文字本身**，只存 `typed_check_ok` 与时间戳。
- 日志保留 90 天，启动时清理过期记录。

---

## 10. 界面实现映射

### 10.1 MVVM 与导航

| 视图 | ViewModel | 主要命令 |
|---|---|---|
| DashboardView | `DashboardVm` | `ScanCommand`、`OpenJunkCommand`、`OpenLargeItemsCommand` |
| JunkCleanView | `JunkCleanVm` | `ToggleCategoryCommand`、`ReviewCommand` |
| DuplicateView | `DuplicateVm` | `ChangeKeepCommand`、`ReviewCommand`、`CopyPathCommand` |
| LargeItemsView | `LargeItemsVm` | `SwitchDenominatorCommand`、`DrillIntoCommand`、`LocateCommand`、`ExcludeCommand` |
| ReviewListPage | `ReviewListVm` | `CopyPathCommand`、`OpenFolderCommand`、`StartCleanupCommand` |
| ConfirmDialog | `ConfirmDialogVm` | `AcceptCommand`（带 `CanExecute` 校验） |
| HistoryView / SettingsView | 对应 VM | 历史筛选、阈值编辑、抑制重置 |

- 用 `CommunityToolkit.Mvvm.Messenger` 传递「打开确认弹窗」「扫描完成」等消息。
- 列表使用 `VirtualizingStackPanel`；大量路径更新分批 Dispatcher 合并，避免 UI 卡顿。

### 10.2 深色卡片样式资源

```xml
<!-- Themes/DarkCard.xaml 关键色 -->
<SolidColorBrush x:Key="CardBg"   Color="#161C2A"/>
<SolidColorBrush x:Key="CardText" Color="#F2F5FA"/>
<SolidColorBrush x:Key="RiskRed"  Color="#FF4D4F"/>
<SolidColorBrush x:Key="WarnOrange" Color="#FF9F43"/>
<SolidColorBrush x:Key="ActionBlue" Color="#2F80ED"/>
```

- 重复文件数字用 `RiskRed`；磁盘占用与超大文件用 `WarnOrange`；「立即清理」为灰色宽按钮，「释放C盘空间 →」/「查看占用详情 →」为蓝色按钮。
- 弹窗非模态，`Esc` 关闭；同屏最多 2 张提醒卡。

### 10.3 复核页与确认弹窗

- `ReviewListPage` 数据绑定 `CleanupManifest.Items`，`PathText` 用 `TextWrapping="Wrap"` + ToolTip 全文 + 复制按钮，严禁 `TextTrimming="CharacterEllipsis"` 作用于路径列。
- 第一次确认：`CheckBox IsChecked="{Binding PathsReviewed}"`，`AcceptCommand.CanExecute` 依赖它；提供「展开全部完整路径」Expander。
- 第二次确认：`TextBox Text="{Binding TypedText, UpdateSourceTrigger=PropertyChanged}"` + `AcceptCommand.CanExecute` 调用 `ICleanupService.ValidateTypedText(typedText, destination)`；不设置 `Text` 默认值，不持久化输入。

### 10.4 占比条与钻取

- `RatioBar` 控件绑定 `RatioDisk/RatioScope/RatioParent` 之一，`Width = clamp(ratio, 0, 100) * containerWidth`，`null` 显示「—」灰色条。
- 大目录行点击 → `DrillIntoCommand(path)`，从已构建的 `DirectoryTree` 取子项（不重扫），面包屑用 `ObservableStack<string>`；返回上级直接刷新绑定。

---

## 11. 配置与默认值（TBD 落地）

| settings key | 默认值 | 来源 |
|---|---|---|
| `disk_used_alert_percent` | `90` | TBD-4 |
| `duplicate_alert_bytes` | `1073741824`（1 GB） | FR-3.1 |
| `duplicate_min_bytes` | `1048576`（1 MB） | TBD-3 |
| `large_file_bytes` | `2147483648`（2 GB） | TBD-7 |
| `large_folder_bytes` | `5368709120`（5 GB） | TBD-8 |
| `large_folder_disk_percent` | `10` | TBD-8 |
| `ratio_denominator` | `disk_used` | TBD-9 |
| `browser_cache_enabled` | `true` | TBD-5 |
| `notify_disk_suppressed` / `notify_duplicate_suppressed` / `notify_large_item_suppressed` | `false` | TBD-10 |
| `top_n` | `20` | FR-4.1 |
| `log_retention_days` | `90` | FR-9 / NFR |

- 应用启动顺序：读 `appsettings.json` → 读 SQLite `settings` 覆盖 → 注入 `SettingsService`。
- 用户在设置页修改后即时写回 SQLite；下次扫描/提醒生效。

---

## 12. 日志与可观测

- Serilog rolling file：`%LOCALAPPDATA%\PCThinHelper\logs\log-.txt`，按天滚动，保留 90 天。
- 结构化字段：`ts / level / stage / message / path / error_code`；路径只写本机路径，不写任何用户凭证（本产品无 Key）。
- 每个 `scan_task` / `cleanup_task` 有唯一 ID（GUID），日志中贯穿该 ID。
- M2：提供「导出诊断包」= 任务明细 CSV + 日志文本（本地保存，不上传）。

---

## 13. 打包与发布

```bash
dotnet publish src/PCThinHelper/PCThinHelper.csproj \
  -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=true \
  -p:EnableCompressionInSingleFile=true \
  -o publish/win-x64
```

- csproj 关键属性：`TargetFramework=net8.0-windows`、`UseWPF=true`、`ApplicationHighDpiMode=PerMonitorV2`、`RuntimeIdentifier=win-x64`、`SelfContained=true`。
- `app.manifest` 使用 `asInvoker`，不默认提权；权限不足时给出「以管理员身份重启」指引。
- 应用图标自绘，不使用参考图品牌元素；单文件体积 80–150 MB。
- 发布冒烟检查：双击启动 → 扫描示例目录 → 三类提醒 → 大文件占比 → 复核页 → 两次确认（含输入文字）→ 回收站可还原 → 历史可查 → 断网环境无报错。

---

## 14. 测试策略

| 层级 | 工具 | 覆盖点 |
|---|---|---|
| 单元测试 | xUnit + FluentAssertions | 哈希分组、占比分母为 0、保护路径前缀欺骗、确认状态机、输入文字精确匹配 |
| 集成测试 | 临时目录夹具 | 单次遍历产出三类结果、跳过占用文件、取消后无续跑、SQLite 迁移幂等 |
| Windows 专项 | 真实临时目录 | 回收站删除与还原、永久删除需输入「永久删除」、链接不跟随 |
| 手动验收 | 发布 exe | NFR-3 启动 ≤3s、UI 不冻结、弹窗顺序、路径全文显示 |

- 测试目录统一置于 `%TEMP%\pcthinhelper_tests_<GUID>`，**绝不扫描个人目录**（桌面/下载/文档）。
- 关键反例测试：
  1. 直接调用 `ExecuteAsync` 而未确认 → 必须抛异常；
  2. 永久删除输入「删除」→ 必须拒绝；
  3. `C:\WindowsEvil` 不得被误判为受保护（也不得被当作临时目录放行）；
  4. 占比分母为 0 → 返回 `null`，UI 显示「—」。

---

## 15. 性能预算

| 指标 | 设计约束 |
|---|---|
| 启动 ≤ 3 s | 不在启动时扫描；SQLite 迁移与日志清理异步 |
| 10 万文件枚举+哈希 ≤ 5 min | 单次遍历、哈希缓存、1 MiB 流式缓冲、并行度上限 `Environment.ProcessorCount/2` |
| UI 不冻结 | `Task.Run` + `IProgress<T>`，进度节流 200 ms |
| 内存 ≤ 500 MB 峰值 | 不一次性载入文件内容；目录树只存聚合值；列表虚拟化 |
| 取消 ≤ 2 s | 每 256 文件/每哈希块检查 token |

---

## 16. 实现顺序（M1）

| 步骤 | 内容 | 依赖 |
|---|---|---|
| S1 | 解决方案骨架 + SQLite 迁移 + SettingsService | — |
| S2 | PathSafetyService + 单次遍历扫描引擎（FileEntry） | S1 |
| S3 | JunkScanner + DuplicateScanner + LargeItemAnalyzer | S2 |
| S4 | 提醒服务（三类抑制/日期去重/队列） | S1、S3 |
| S5 | 复核页 + 两段确认状态机 + 清单快照 | S1、S3 |
| S6 | 回收站/永久删除执行器 + 部分失败统计 | S5 |
| S7 | WPF 页面与 ViewModel 全量接线 + 深色卡片样式 | S2~S6 |
| S8 | 单文件发布 + 冒烟测试 + 修复 | S7 |

M2（后续）：treemap、开机项管理（先只读）、定时提醒策略、i18n、诊断包导出。

---

## 17. 设计风险与待细化

| 编号 | 风险 | 应对 / 待细化 |
|---|---|---|
| DR-1 | 回收站 API 在可移动盘/网络盘失效 | 捕获错误并跳过，**绝不降级为永久删除**；`E-CLEAN-RECYCLE` |
| DR-2 | `Microsoft.VisualBasic.FileIO` 在目标 TFM 可用性 | ✅ 已改为 `SHFileOperationW`（双 null 结尾）+ `FOF_ALLOWUNDO｜FOF_NOCONFIRMATION｜FOF_SILENT｜FOF_NOERRORUI｜FOF_NOCONFIRMMKDIR`；被占用文件返回错误码并由执行器跳过，不弹任何 Shell 模态框。2026-11-26 运行时实测发现 `UIOption.OnlyErrorDialogs` 会弹「文件正在使用」并卡死批处理，故切换 |
| DR-3 | 浏览器缓存文件被占用导致跳过率高 | 提示关闭浏览器后重试；不强制结束进程 |
| DR-4 | 超大目录树内存占用 | 只保留聚合值与 Top N 子项；必要时限制最大深度 |
| DR-5 | 长路径（>260 字符） | .NET 8 默认支持长路径；仍需处理非法字符与设备名 |
| DR-6 | M2 开机项写操作范围未定 | 按 TBD-6 先只读列出；写操作另拍板并复用两段确认 |

---

## 18. 版本记录

| 版本 | 日期 | 变更 |
|---|---|---|
| v1.0 | 2026-11-26 | 首版技术设计：架构、决策 D-01~12、目录、接口、扫描/确认/清理状态机、SQLite DDL、界面映射、默认配置、打包、测试、性能与实现顺序 |

---

文档结束 ｜ v1.0 ｜ 2026-11-26
