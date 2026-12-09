# PC 瘦身助手 · 开发过程记录（DevProcessLog）

| 时间 | 阶段 | 动作与结果 | 证据 |
|---|---|---|---|
| 2026-11-26 上午 | M0 | 依据两张参考图与 6001–6021 文档体系建立 `Requirement.md` v1.0；连续三轮按用户增补升级到 v1.3（大文件分析、完整路径与两段确认、回收站也强制输入文字） | `A_Doc/Requirement.md` 版本记录 |
| 2026-11-26 中午 | M0 | 用户拍板 TBD-1~11；需求升级 v1.4；产出 `TechDesign.md` v1.0（18 章）与 `DevPlan.md` v1.0（70 项任务） | `A_Doc/TechDesign.md`、`A_Doc/DevPlan.md` |
| 2026-11-26 12:04 | P0+P1 | 建 `src/PCThinHelper.sln` 三项目；SQLite 幂等迁移、SettingsService、Serilog、ErrorCodes；路径安全与单次遍历扫描内核 | build 0/0；test 21/21 |
| 2026-11-26 12:20 | P2 | 三类扫描器：8 类垃圾注册表、SHA-256 分桶去重、目录聚合与占比分析；一次扫描产出三类结果 | build 0/0；test 39/39 |
| 2026-11-26 13:08 | P3 | 提醒服务：三类独立抑制、当日一次、disk→large_item→duplicate 队列，最多 2 张弹窗、首页保留全部命中 | build 0/0；test 46/46 |
| 2026-11-26 13:20 | P4 | 两段式确认状态机：完整路径清单、拒绝不可删项、精确输入校验、取消零删除 | build 0/0；test 61/61 |
| 2026-11-26 13:30 | P5 | 回收站执行器与二次校验；假网关验证失败不降级；HistoryService 只读查询 | build 0/0；test 67/67 |
| 2026-11-26 13:45 | P6 | WPF 七页 + 深色卡片 + 最小 MVVM；VM 安全行为单测 | build 0/0；test 72/72 |
| 2026-11-26 13:28 | P7 | `dotnet publish` 产出单文件 `PCThinHelper.exe`（70 MB）；10 秒启动冒烟正常，db/log 落盘；版本 1.0.0.0；零 HTTP 源码审计 | `publish/win-x64/PCThinHelper.exe`、日志 `log-20261126.txt` |

| 2026-11-26 14:50 | P5 运行时修复 | 用户实机截图显示：11325 项清理时 Windows 弹出「文件正在使用（WeChatAppEx.exe）」原生模态框，批处理被卡住。根因是 `Microsoft.VisualBasic.FileIO` 的 `UIOption.OnlyErrorDialogs` 会显示错误框且需用户手动点「重试/取消」。改为 `SHFileOperationW` + `FOF_NOERRORUI/FOF_SILENT/FOF_NOCONFIRMATION/FOF_ALLOWUNDO`；被占用文件抛出 `IOException`，执行器按 `E-CLEAN-RECYCLE` 跳过并继续；顺带把扫描阶段文案 `done` 改为「完成」，版本升至 1.0.1.0，发布到 `publish/win-x64-v1.0.1`（70 MB） | build 0/0；test **74/74**（新增：普通文件回收成功、被独占文件抛错且文件保留） |

| 2026-11-26 15:12 | P6 交互增强 | 按用户要求：扫描期间「一键扫描」按钮禁用并给出去提示，鼠标显示等待光标、完成/取消/失败/窗口关闭后恢复；标题栏与侧边栏增加醒目版本号；新增 `A_Doc/CHANGELOG.md` 并嵌入程序，设置页可展开「版本日志」；版本升至 1.0.2.0，发布 `publish/win-x64-v1.0.2`（70 MB） | build 0/0；test **76/76**（新增：扫描中 ScanCommand.CanExecute=false、版本号与内嵌日志可读） |

| 2026-11-26 15:27 | P6 运行时修复 | 用户实机截图反馈「点下一步无反应」，底部状态栏实为 `E-CLEAN-CONFIRM: 当前状态 Cancelled 不能做第一次确认。`。根因：`StartCleanup` 只在目的地变化时重建清单，取消后重进确认复用了 `Cancelled` 会话。修复为会话状态非 `Review` 时自动重建；同时在确认弹层内新增红色错误提示 `ConfirmError`，状态机拒绝不再“静默”。版本升至 1.0.3.0，发布 `publish/win-x64-v1.0.3` | build 0/0；test **77/77**（新增：取消后重进确认重建清单且第一次确认可通过） |

| 2026-11-26 16:32 | P6 重复文件交互增强 | 按用户确认的方向实现「每个重复文件独立删除入口 + 删除前二次确认」：`DuplicateFileVm` 提供逐项勾选、删除、设为主文件、排除、打开目录；`DuplicateVm` 汇总选择并支持全选/反选/清空；单文件与批量删除都经 `CreateManifest → Confirm1 → Confirm2` 状态机。新增 `DuplicateAdvisor` 做路径用途识别/风险标注/建议保留打分（AVD 快照、node_modules、updater、upgrade、Downloads、新旧版本）。顺带修复 `Scan()` 未读取 `exclude_paths` 导致排除失效。版本 1.0.4.0 | build 0/0；test **80/80**（新增用途识别、单文件删除进确认、逐项选择/排除/主文件切换） |

| 2026-11-27 16:58 | M2-1/M2-2 + 性能 | 按用户确认顺序完成三件事：①扫描优化——进度 200ms 节流 + `Dispatcher.BeginInvoke`、显示已用时间/当前文件、SHA-256 缓存落库（schema v2）跨扫描复用、`scan_items` 分批 INSERT、修正枚举百分比整数除法；②treemap——零依赖 `TreemapControl` squarify 自绘，列表/树图切换，点击钻取；③开机项——`StartupScanner` 只读枚举 Run/RunOnce + 启动文件夹，展示命令/路径/发布者/来源/是否存在，仅提供打开目录、复制命令、加入排除。版本 1.1.0.0 | build 0/0；test **86/86**（新增：哈希缓存跨实例复用、squarify 面积覆盖、启动命令路径解析） |

**累计验证**：`dotnet build -c Release` 始终 0 warning / 0 error；`dotnet test -c Release --no-build` 最终 **92/92 通过**。

## v1.1.1（2026-11-27）· 清理反馈与取消链路修复

用户反馈「点确认没变化、有时无反应」。只读检查本机 SQLite 发现任务确已进入 `executing` 并最终 `completed`（1914 项成功，实际释放 9.3 GB），
但执行时给 `ExecuteAsync` 传了 `null` 进度回调，且大批 `SHFileOperationW` 调用耗时较长，界面全程零反馈。
修复：接入 200ms 节流的清理进度并显示当前路径；执行中禁用确认类按钮；取消令牌真正传入执行器；
结果弹层「关闭」独立命令，不再把状态栏改写成「已取消」；新增 `E-CLEAN-MISSING` 区分扫描后已消失的文件；
结果按原因汇总跳过项，复核页提前提示陈旧项。新增 3 个回归测试，build 0/0，test 89/89。

**人工验收与遗留**：见 `A_TBD.md`。本环境为沙箱，无法完成真机断网/回收站还原/双系统闭环验收。

## v1.2.0（2026-11-28）· 错误提示、预估口径与清空回收站

用户反馈三点：①错误提示要优化；②截图任务预估 9.3 GB 实际只释放 576 MB；③要能清空回收站。
只读核对数据库：任务 `ed80c1...` 中 1914 项 / 9.3 GB 被旧码 `E-CLEAN-LOCKED` 跳过（实际是扫描后被其他程序清掉的 VS/VSIX 临时文件），
78 项 / 60 MB 回收站失败，仅 1092 项 / 576 MB 成功。据此：
- `ErrorCodes.UserMessage(ex)` 把 `E-CLEAN-*` 原始码与英文状态替换为中文可执行提示；`Describe` 文案重写。
- `CleanupResult` 新增 `ReasonBytes` / `MissedBytes`；结果按「原因（项数 / 字节）」展示差额。
- 复核页用当前仍存在的文件重算预计释放量，提前列出陈旧项。
- 新增 `Core/RecycleBin`：`SHQueryRecycleBinW` 只读统计、`SHEmptyRecycleBinW` 无 UI 清空；设置页入口 + 两段式确认（警示勾选 + 精确输入「清空回收站」），完成后反馈释放空间。
新增 3 个回归测试（错误码替换、原因字节统计、回收站两段确认与取消），build 0/0，test 92/92。

## v1.3.0（2026-11-30）· 仪表盘风格、硬件监控、内存与进程分析

用户提供鲁大师「硬件加速球」截图，要求界面参考其环形仪表盘风格并与现有深色卡片统一，同时增加硬件监控、内存占用分析、任务进程占用分析。
按此实现：
- Core 新增 `Monitoring/HardwareMonitor.cs`：`GetSystemTimes` 算 CPU 使用率、`GlobalMemoryStatusEx` 读物理内存、`.NET NetworkInterface` 统计上下行速率；GPU 名称读注册表 `DriverDesc`；GPU 负载/温度走 WMI COM，取不到时返回 null 并显示「未获取到」。
- Core 新增 `Monitoring/ProcessAnalyzer.cs`：只读枚举进程，工作集/私有内存/线程数/发布者（`FileVersionInfo` 带缓存）/CPU 增量，支持搜索、四种排序、按发布者或目录聚合。
- WPF 新增 `Controls/GaugeControl.cs`：零依赖自绘圆环仪表盘（`StreamGeometry.ArcTo`），四个指标配色区分；新增「硬件监控」「进程分析」两个页面，深色卡片风格统一。
- 明确不做「一键释放内存」：Windows 上其实是换出工作集页面，收益有限且可能拖慢程序；本版本只分析、不释放。进程页同样只读，无结束进程入口。
- 冒烟测试：Release 构建启动正常，窗口标题 `PC瘦身助手 v1.2.0`（发布前版本），日志无异常。

新增 11 个单元测试（比例/温度/速率/仪表盘角度/进程搜索排序分组/真实采样），build 0/0，test **103/103**。

## v1.3.1（2026-12-01）

用户反馈：硬件监控页首次进入时按钮禁用、仪表盘空圆环、传感器详情空白，看起来像卡死，建议加「数据正在加载中」提示。
按此实现：
- `MainViewModel` 新增 `HardwareStatusText` / `ProcessStatusText` 计算属性，按「尚未加载 / 正在加载 / 加载失败 / 已加载」四种状态返回不同文案；采样失败时附带可读原因与重试指引。
- 新增 `ShowHardwarePlaceholder` / `ShowProcessPlaceholder`，仅在尚无数据时显示占位层；数据到位后自动收起。
- `MainWindow.xaml`：仪表盘区域加半透明遮罩显示加载状态；传感器详情在数据到位前隐藏空行；进程聚合卡片加空态提示；按钮旁静态文案改为绑定动态状态。
- 采样成功/失败均重置或设置失败标志并显式触发属性通知，保证状态切换即时反映。
- 进程页加载状态以 `_processLoaded` 标志判断，避免搜索无结果时被误判为「尚未加载」。

新增 2 个单元测试（硬件/进程状态文案三态），build 0/0，test **105/105**。

## v1.4.0（2026-12-01）

用户反馈：进程分析页能否右键禁用/杀死程序以节省资源；截图中多个进程 CPU 同时显示 100%。
- 先定位并修复 CPU 算法 bug：`ProcessAnalyzer` 用 `TotalProcessorTime.Ticks`（100ns）做分子，分母却是 `elapsed.TotalMilliseconds`，放大 10000 倍，导致任何非零增量都被 clamp 到 100%。新增 `ProcessAnalyzer.CpuPercent(deltaTicks, elapsedTicks, cores)` 统一刻度并按核心数归一化，补回归测试。
- Core 新增 `Monitoring/ProcessTerminationService.cs`：`CriticalProcessNames` 硬保护名单（System/Idle/smss/csrss/wininit/services/lsass/winlogon/svchost/dwm/ fontdrvhost/MsMpEng/explorer 等）；Windows 系统目录进程、本程序自身 PID 一并禁止；`TerminateAsync` 校验 PID 复用（进程名与界面不一致即拒绝，防误杀），有窗口先 `CloseMainWindow()` 友好关闭，等 3 秒仍未退出才 `Kill(entireProcessTree:false)`。
- `MainViewModel` 新增 `BeginTerminateCommand` / `TerminationNextCommand` / `TerminationConfirmCommand` / `CancelTerminationCommand`，两段确认（勾选数据丢失警示 + 精确输入「结束进程」），保护进程禁用并给出原因；结束后自动刷新进程列表。
- `MainWindow.xaml`：进程表加右键菜单（结束/打开目录/复制路径）与每行「结束」按钮；`ContextMenuOpening` 在 code-behind 里把实际点中的行设为当前进程，避免右键菜单作用于旧选中项；点空白/表头不弹菜单。
- 明确说明：结束进程只释放当前工作集，很多程序会自动重启，不能根治内存占用；根治需禁用开机自启（「开机项」页仍为只读分析）。

新增 13 个单元测试（CPU 刻度、保护名单、PID 复用、两段确认与取消），build 0/0，test **118/118**。

---

---

## v1.5.0（2026-12-07）

背景：用户实测 quark 右键结束后很快复活，并给出磁盘 4% 告急的健康提醒截图，问软件能做什么。判定根因有三层：多进程架构（1 主 + 14 子）、HKCU Run 自启项、QuarkUpdater 计划任务。确认做两件事：进程树结束 + 开机项禁用/恢复。

- Core `ProcessTerminationService`：`GetTreeInfo` 用 Toolhelp32 P/Invoke 枚举进程及父子关系（零 NuGet 依赖，Core 保持跨平台目标），BFS 收集全部后代并带 PID 环保护；每个成员都过 `Check` 保护判定，**任一成员受保护则整棵树禁止结束**。
- `TerminateAsync`：PID 复用校验提前到取树之前（测试 `RejectsPidReuse` 暴露了顺序错误——旧顺序会被树里 conhost 抢先挡住，掩盖真正的复用告警）；友好关闭主窗口 → 3 秒超时 → `Kill(entireProcessTree:true)`；主进程先退出时补杀残留子进程；结果带回 `TerminatedCount` / `TreeDetail`。
- Core 新增 `Startup/StartupToggleService.cs`：`CanDisable` 只放行 HKCU Run/RunOnce 与用户启动文件夹，拒绝 HKLM/公共启动文件夹/系统目录/关键进程/RunOnce；`Disable` 先备份原值（注册表值含 `RegistryValueKind`）再删值或重命名启动文件夹快捷方式；`Restore` 校验同名项不存在后原样写回。备份 JSON 存设置库，跨会话保留。
- `MainViewModel`：注入可选的 `StartupToggleService`（保持测试构造兼容）；进程确认摘要显示进程树；开机项页从备份重建「已禁用」列表，新增禁用/恢复命令与各自的两段确认弹层；`StartupToggleRequiredText` 随动作切换。
- `MainWindow.xaml`：开机项支持禁用/恢复按钮与已禁用列表，新增开机项确认弹层；进程右键菜单与确认文案改为「结束进程树」。
- 实测：C 盘 226 GB 已用、剩 11.8 GB（5%），与截图的告急状态吻合；quark 主进程 PID 92368 + 14 个子进程 + media_container，确认多进程架构是"杀了又回来"的第一层原因。
- 测试：新增 17 项（进程树摘要/整树保护/结果计数、开机项安全判定 8 项、备份 JSON 往返与稳定性、VM 两段确认与取消），全量 **135/135** 通过，build 0 warning / 0 error。

## v1.6.0：扫描卡顿治理（2026-12-07）

- 用户反馈：扫描时整台电脑卡住、无法后续操作。实测用户目录 70.8 万文件（其中 8992 个 ≥1MB），Temp 目录 1.1 万文件中就有 10.7 GB 大文件。
- 定位过程：搭建独立 benchmark（临时目录，引用 Core）分阶段计时。第一轮：枚举 9s / 哈希 14.6s / 落库 3.4s；对照代码发现三处系统性问题。
- **根因 1（UI 冻结）**：`Microsoft.Data.Sqlite` 的 `ExecuteNonQueryAsync` 等只是同步调用的 `Task.FromResult` 包装，`ScanAsync` 直接被 VM await，等于枚举/哈希/落库全程在 UI 线程执行。项目里其他耗时操作都包了 `Task.Run`，唯独扫描漏了。修复：VM 显式 `Task.Run(() => scanner.ScanAsync(...), token)`，线程池执行 + `ConfigureAwait(true)` 回 UI 更新。
- **根因 2（缓存失效）**：`ScanCoordinator.LoadHashCacheAsync()` 从未被任何调用点使用，哈希缓存永远为空。修复：首次 `ScanAsync` 自动加载一次，跨会话复用。
- **根因 3（哈希过重）**：原实现对所有「同长度 ≥2」文件做全量 SHA-256，10 GB 级候选会长时间独占磁盘。修复为三段式：同长度分桶 → 头尾各 256 KiB 快速指纹预筛 → 仅对指纹相同的候选做全量确认；`ComputeAsync` 改为异步分块读 + 每块 `Task.Yield`。结果仍是精确 SHA-256，不会误判。
- 其他优化：`EnumerateFiles` 替代 `EnumerateFileSystemEntries`+`File.Exists`+`IsReparsePoint`（每文件省两次 stat）；排除判断去掉逐文件 `Path.GetFullPath`；目录树祖先链按目录缓存（原来按文件重复走）；VM 复用扫描内核已构建的树；哈希进度统一 200ms 节流；落库批量 100 → 500。
- 验证：build 0 warning / 0 error；**135/135** 测试通过。benchmark 连续两轮：首轮 33.6s（哈希 17.6s），次轮 15.5s（哈希 2.1s，含缓存命中；Temp 目录本身文件在变化，仅作趋势参考）。
- 产物：`publish/win-x64-v1.6.0/PCThinHelper.exe`，默认 `publish/win-x64/` 同步。

## v1.7.0：扫描预设 + 结果留存（2026-12-07）

- 用户提出两点：①做扫描范围预设；②扫完没做后续处理时，下次应复用上次结果。
- **预设**：新增 `Core/Scanning/ScanPresets.cs`。快速档覆盖 Temp / Windows Temp / SoftwareDistribution\Download / WER / Logs / 浏览器缓存 / 下载 / 桌面，并整枝跳过 `.git`、`node_modules`、`.nuget`、构建产物等 27 个开发目录；完整档维持整个用户目录。`ScanOptions` 加 `SkipDirectoryNames`，`ScanCoordinator` 用显式栈遍历在进入子目录前判断目录名。选择写入设置 `scan_preset`。
- **复用**：迁移 003 新增 `scan_snapshots`；新增 `ScanSnapshotService`，只序列化垃圾/重复/大文件/扁平目录树（不存几十万条原始文件）。`DirectoryTree` 加 `ToSnapshot` / `Rebuild`；快照往返重建树供钻取页用。`App.OnStartup` 调用 `RestoreLastScanAsync()`，启动即展示上次结果并标注时间；清理成功后删除快照，取消/失败不留存。
- 兼容处理：复用结果时 `Files` 为空，`FindEntry` 与 `ReviewDuplicates` 改为从重复组成员中取 `FileEntry`，删除入口不受影响。
- 测试暴露并修复：`EnumerateFileSystemInfos` 沿用 `RecurseSubdirectories=true`，手动栈遍历时每层都返回整棵子树，同一文件被枚举多次；改为每层用非递归 `EnumerationOptions`。`HashCache.LoadAsync` 改为幂等，避免启动与扫描内核重复加载。
- 验证：build 0 warning / 0 error；**141/141** 测试通过（新增 6 项）。
- 真实目录实测：快速预设覆盖 8 个根目录、13103 文件，首次扫描 109.8s（枚举 27s / 哈希 62s / 落库 0.2s）；对照完整用户目录 70.8 万文件，范围缩小两个数量级。首次仍偏慢，主因是下载/桌面大文件的哈希；后续扫描有缓存会明显加快。
- 产物：`publish/win-x64-v1.7.0/PCThinHelper.exe`，默认 `publish/win-x64/` 同步。

## v1.8.0：仅垃圾清理档 + 按预设缓存（2026-12-07）

- 用户反馈 v1.7.0 快速档首次仍要 110s（哈希 62s 是大头），要求加一档「仅垃圾清理」，并让缓存下次直接跑。
- **新预设**：`ScanPresets.GarbageOnly`（id `garbage`），根目录复用 `JunkRoots()` 的 8 个垃圾目录，去掉下载/桌面；`All` 按 garbage / quick / full 排列，默认仍是 quick。`ScanOptions` 加 `JunkOnly` 开关；`ScanCoordinator` 在该模式下跳过哈希缓存加载、`DuplicateScanner.FindAsync`、`LargeItemAnalyzer` 与缓存落盘，只保留枚举 + `JunkScanner.Apply` + 目录树 + 落库。状态栏明确标注未做重复/大文件分析。
- **按预设缓存**：`ScanSnapshotService` 新增 `LoadLatestForPresetAsync`，SQL 按 `preset_id` 过滤；原 `LoadLatestAsync` 行为不变。`RestoreLastScanAsync` 改为按当前选中预设加载并标注预设名；`SelectedPresetId` setter 在切换时自动复用对应档缓存（扫描中不触发）。清理仍按 taskId 删除快照，不影响其他档。
- 验证：build 0 warning / 0 error；**144/144** 测试通过（新增 3 项：垃圾档不含下载/桌面、JunkOnly 跳过哈希与重复分析且有常规扫描对照、按预设快照隔离）。
- 真实目录实测：新档 6 个根目录 / 5971 文件 / 68.3s，阶段计时中已无 hash 阶段（枚举 67s、分析 0.1s、落库 1s），对照 v1.7.0 快速档 13103 文件 109.8s（哈希 62s）。首次仍受浏览器缓存目录海量小文件枚举拖累；但切换预设/重启走快照复用是秒级读取，不再重扫。
- 产物：`publish/win-x64-v1.8.0/PCThinHelper.exe`，默认 `publish/win-x64/` 同步。

## v1.9.0：清理后刷新 + 电脑体检（2026-12-08）

- 用户反馈三点：①点「关闭」后复核列表还是 `[待删]`；②找不到清空回收站入口；③给出两款性能软件截图问能做什么。
- **修复列表不刷新**：根因是清理执行完只删快照 + 改状态栏，复核页 `ReviewPaths` 来自清理前创建的 manifest，两处都没重绘。新增 `RefreshReviewPathsAfterCleanup()`，按 `File.Exists/Directory.Exists` 逐项标 `[已清理]` / `[未删]`，在 `CloseResult()` 调用，汇总写明各多少项；不重建 manifest，避免破坏状态机。测试造"一个已删一个仍在"验证。
- **入口上移**：垃圾清理页顶部加「清空回收站…」，复用原两段确认流程；设置页保留原入口。
- **电脑体检**：新增 `Core/Monitoring/BootTimeService.cs`（`GetTickCount64` P/Invoke，注入 tickMs 便于测试，超 40 秒标偏慢）；`Dashboard` 顶部加体检卡汇总磁盘告警 / 垃圾 / 异常进程 / 开机项 / 开机耗时，每项一键跳转。`ProcessInfo.IsAbnormal`（CPU ≥5% 或工作集 ≥300MB）统一判定，VM 计数与进程页筛选共用；进程页加「只看占用偏高」与橙色左边框高亮；顺手修正过时文案「只读，不提供结束进程」。侧边栏开机项显示启用数量。
- **明确不做**：一键释放内存（Windows 自管理，强清 standby list 是伪优化）、服务管理/游戏优化（风险高）。
- 验证：build 0 warning / 0 error；**147/147** 测试通过（新增 3 项）。产物 `publish/win-x64-v1.9.0/PCThinHelper.exe`，默认 `publish/win-x64/` 同步。

## v1.9.1：清空回收站无响应修复（2026-12-08）

- 用户反馈：垃圾清理页点「清空回收站…」没反应，截图状态栏还停在清理完成。
- **根因实测**：写独立 C# P/Invoke 小程序直接调 `SHQueryRecycleBinW(null)`，STA/MTA 都超过 30 秒不返回；指定 `C:\` / `D:\` 同样挂起。旧 `OpenRecycleBin()` 必须等 `Query()` 返回才设置 `RecycleBinStage=Confirm1`，所以表现为按钮完全无反馈。回收站共约 16.9 万项，D 盘单个 SID 目录就有 16.4 万个 `$I`。
- **修复反馈链路**：`OpenRecycleBin()` 先把 `RecycleBinStage` 置为 `Confirm1` 并显示「正在读取回收站统计…」，再后台查询；查询完成后只更新摘要，异常写入弹层内的 `RecycleBinError`，不再只写底部状态栏或静默 return。
- **统计改造**：放弃 `SHQueryRecycleBinW` 与递归枚举 `$R`，改为读 `$I` 元数据（偏移 8 的 int64 即原始逻辑大小）。逐项读 16 万个 `$I` 仍需 6 分钟以上，因此设全局 3000 项读取上限：项目数准确，体积超限标 `SizeEstimated=true`，界面写明「已抽样统计至少…（部分统计）」。本机实测 168888 项 / 3.25 秒返回。
- **清空改造**：不再调用可能挂起的 `SHEmptyRecycleBinW`；按当前用户 SID 遍历各盘 `$Recycle.Bin`，先删 `$R` 内容再删配对 `$I`；`$R` 失败则保留 `$I`，避免孤儿数据；符号链接只删链接本身；最后 `SHChangeNotify` 刷新资源管理器。
- 验证：build 0 warning / 0 error；**149/149** 测试通过（新增慢查询立即弹窗测试、目录级统计/清空测试）。产物 `publish/win-x64-v1.9.1/PCThinHelper.exe`，默认 `publish/win-x64/` 同步。

## v1.9.2：电脑无响应硬重启诊断 + 低冲击清空回收站（2026-12-08）

- 用户反馈：电脑容易卡死、完全无响应，只能强制重启。
- **先排除助手自身**：`cleanup_tasks` / `scan_tasks` / `app_logs` 最后一次活动在 12:04，两次卡死在 00:43 与 12:43；回收站项目数从 168888 变为 168967（只增不减），说明不是清理动作跑飞。
- **找到根因**：System 日志 00:42:48 `Resource-Exhaustion-Detector`（ID 2004）明确记录虚拟内存不足，`explorer.exe` 占 30,238,916,608 字节（约 30GB）；12:45:19 Search 筛选器主机被强制终止。当前回收站 168,967 项 / 约 9.1GB，D 盘单用户目录 164,551 个 `$I`。在资源管理器打开这种规模的回收站足以把整机拖死。
- **改造**：`WindowsRecycleBinService` 新增 `EmptyBatch(maxItems, progress, cancellationToken)`，按 `$R`/`$I` token 配对，每 25 项 `Thread.Sleep(20ms)` 并回报进度，每项间检查取消；`$R` 删除失败保留 `$I` 避免孤儿；释放空间取 `$I` 原始大小，去掉删除前后各一次 30 秒以上的全量 `Query()`。原有 `Empty()` 与 `EmptyUserBin()` 保持兼容语义。
- **界面**：清空执行中显示「已删除 X / Y 项」与「停止清空」按钮；确认层提示先关闭资源管理器窗口；取消后进入 Done 并写明已删除项不可恢复。
- 验证：build 0 warning / 0 error；**151/151** 测试通过（新增分批上限+进度、取消两项）。产物 `publish/win-x64-v1.9.2/PCThinHelper.exe`，默认 `publish/win-x64/` 同步。

## v1.9.3：版本日志入口 / 图标 / 开发者配置与分发方案（2026-12-08）

- 用户反馈六点：①版本日志要有明确入口；②软件图标；③配置项增加软件名、开发者姓名/电话/微信、允许保存在本机 SQLite；④防反编译；⑤Linux/macOS 兼容性；⑥无 .NET 环境的安装包。
- **版本日志入口**：侧边栏新增 `VersionLog` 页，绑定嵌入的 CHANGELOG；设置页 Expander 保留。新增 `Pages` 项，导航无需改 `MapPage`。
- **图标**：纯 Python 生成 256×256 ICO（`src/PCThinHelper/Resources/AppIcon.ico`，蓝青渐变 + PC 字 + 星芒），`ApplicationIcon` 设 exe 图标，窗口 `Icon` 用 pack URI，安装器脚本复用同一图标。注意环境禁止 Add-Type/Reflection.Assembly 动态加载，故未用 GDI+。
- **开发者配置**：`SettingsService.DeleteAsync()` 删除覆盖值并恢复默认（修复 `_values` 同时存默认与覆盖导致删除后变空的问题）；VM 新增五个属性并持久化。默认 `allow_local_sqlite=false`，未授权时删除已存联系人并清空界面；明确提示核心扫描/历史仍必须落地本地 SQLite。标题栏与侧边栏名称改为绑定 `AppDisplayName`。
- **方案文档**：`A_Doc/DeploymentAndProtection.md` 如实写明 .NET IL 无法绝对防反编译，给出强签名/Authenticode、混淆排除项、完整性校验、离线授权的分层方案；当前 WPF 不支持 NativeAOT。Linux/macOS 当前不可用，给出 Avalonia + 平台服务抽象的中期路线。安装包首选 Inno Setup，附 `Installer/PCThinHelper.iss`，客户机无需 .NET（exe 已自包含）。
- 验证：build 0 warning / 0 error；**153/153** 测试通过（新增 DeleteAsync 恢复默认、SaveSettings 按授权保存开发者信息）。产物 `publish/win-x64-v1.9.3/PCThinHelper.exe`（1.9.3.0）。

## v1.9.4：体检刷新与垃圾页结果可见性（2026-12-08）

- 用户反馈两点：①「刷新体检」点了没反应；②垃圾页已经清理过临时文件，但看不出页面有没有刷新。
- **根因**：`RefreshCheckup()` 注释明确写着「只读取已有的扫描/硬件/进程数据，不触发新的采集」，实际只重算开机时长；垃圾页在清理成功后只删快照不重绘，仍显示扫描时的 8.8 GB。
- **体检刷新**：新增 `RefreshCheckupFull()`，串行做磁盘重读 → 垃圾按磁盘现状复核 → 线程池采样进程 → 读取开机项 → 汇总，按钮显示「正在刷新…」并禁用，完成后状态栏报告耗时。为复用抽出 `LoadStartupCore()`、`RefreshProcessesCoreAsync()`，避免 `LoadStartup()` 内部再调 `RefreshCheckup()` 造成递归。定时器的低频 `RefreshCheckup()` 保留为轻量汇总，但每次都重读磁盘。
- **垃圾页**：新增 `JunkResultText`（扫描/复用/复核时间 + 现存项数与大小）与「复核当前状态」按钮（`RevalidateJunkResultCommand`）；`RevalidateJunkResultCore()` 用 `File.Exists || Directory.Exists` 过滤已清理项，`ScanResult with { Junk = alive }` 保留 TaskId 不破坏快照。清理成功后自动调用复核与汇总；关闭结果弹层仍走 `RefreshReviewPathsAfterCleanup()`。
- 验证：build 0 warning / 0 error；**155/155** 测试通过（新增垃圾复核与体检重新采集两项回归测试）。产物 `publish/win-x64-v1.9.4/PCThinHelper.exe`（1.9.4.0）。

---

## v1.9.5（2026-12-08）· 点击后闪退

- 用户反馈：点了一下软件就闪退。
- **取证**：Windows 事件 1000/1001/1026 记录 17:40:11 `PCThinHelper.exe 1.9.4.0` 因 `0xe0434352` 崩溃，.NET 异常栈为 `System.ArgumentException: 宽度和高度必须为非负值` → `TreemapControl.Squarify(...)` 第 103 行 → `ArrangeOverride` → Dispatcher 渲染回调。应用日志无异常记录，说明未走到业务层。
- **精确复现**：用 Python 复刻 squarify 算法随机搜索，命中 `values=[1e12, 710214892.613225, 811869143.6676146, 727882903.7051401]`、`rect=600×400`；最后一行 `rowSum == remainingSum`，但 `(600 × rowSum) / remainingSum = 600.0000000000001`，`600 - 600.0000000000001 = -1.42e-14`，`new Rect` 抛异常。
- **修复**：`Squarify` 内所有 `Rect` 经 `SafeRect` 构造，宽高经 `NonNegative` 钳制；条宽/条高钳制到当前剩余尺寸；累加坐标用剩余空间兜底；`remainingSum`/`rowSum` 非正或非有限时提前退出。`ArrangeOverride` 对 `finalSize` 同样钳制。
- **兜底**：`App.OnStartup` 注册 `DispatcherUnhandledException`（记录后 `Handled=true` 并弹提示）、`AppDomain.CurrentDomain.UnhandledException`、`TaskScheduler.UnobservedTaskException`；`LogCrash` 写 Serilog 与 `%LOCALAPPDATA%\PCThinHelper\crash.log` 双份。
- 验证：build 0 warning / 0 error；**158/158** 测试通过（现场数据、2000 组模糊输入、非有限值/零尺寸）。产物 `publish/win-x64-v1.9.5/PCThinHelper.exe`（1.9.5.0）。

---

## v1.9.6（2026-12-08）· 重复文件页清理后不刷新

- 用户反馈：重复文件组里某个副本已删除，状态栏显示「清理完成：成功 1，实际释放 76.7 MB」，但列表仍挂着已删的 `(1).exe`。
- **根因**：v1.9.4 只给垃圾页加了 `RevalidateJunkResultCore()`；清理完成后的刷新路径里没有触碰 `_lastScan.Duplicates` 与 `Duplicates` 集合，重复文件页仍是扫描时的旧数据。单文件「删除」按钮同样走 `CreateManifest → StartCleanup`，所以也受影响。
- **修复**：新增 `RevalidateDuplicateResultCore()`：每组按 `File.Exists` 过滤已删副本；存活不足 2 项则整组撤下（不再是重复）；重建 `DuplicateGroup`/`DuplicateVm` 时沿用用户手动指定的主文件（`DuplicateVm` 构造器加可选 `keepPath`），主文件已删则回退建议值；更新 `_lastScan.Duplicates` 并重绘。
- **可见性**：新增 `DuplicateResultText`（复核时间 + 现存组数 / 可释放量 / 已移除副本数）与「复核当前状态」按钮；清理完成和「刷新体检」都会自动复核。
- 坑：测试断言里全组撤下时文案是「重复组已全部处理」，不是「不再重复」；另外 `Assert.Equal(1, collection.Count)` 会触发 xUnit2013 警告，改用 `Assert.Single`。
- 验证：build 0 warning / 0 error；**160/160** 测试通过。产物 `publish/win-x64-v1.9.6/PCThinHelper.exe`（1.9.6.0）。

---

文档结束 ｜ v1.9.6 ｜ 2026-12-08
