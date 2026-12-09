# PC 瘦身助手 · 开发计划（DevPlan）

| 项 | 内容 |
|---|---|
| 项目代号 | AI_041PCThinHelper |
| 文档版本 | v1.0（对应 `Requirement.md` v1.4、`TechDesign.md` v1.0；TBD-1~11 已全部拍板） |
| 编写日期 | 2026-11-26 |
| 参考文档 | `Requirement.md` v1.4、`TechDesign.md` v1.0；6001–6021 站点群 `DevPlan.md` 写法 |
| 目标产物 | Windows x64 自包含单文件 `PCThinHelper.exe`（M1） |

> 勾选纪律：任务完成前不勾选；每个阶段必须写出**验证**行；没有验证证据不算完成。
> 平台纪律：M1 **仅 Windows x64**，任何 ARM64 / Linux / macOS 工作不进入 P0–P7。
> 安全纪律：任何涉及删除的阶段（P4–P5）都必须先通过两段式确认状态机测试，禁止为图方便加"跳过确认"开关。

---

## M0/M1 概览

| 阶段 | 主题（对应 TechDesign 步骤） | 任务数 | 状态 |
|---|---|---|---|
| M0 | 需求 / 技术设计 / 开发计划文档 | 3 | ✅ 完成（Requirement v1.4、TechDesign v1.0、DevPlan v1.0） |
| P0 | 工程骨架 + SQLite 基座（S1） | 8 | ✅ 完成（build 0 warning / 0 error；12/12 单测通过） |
| P1 | 路径安全 + 单次遍历扫描内核（S2） | 9 | ✅ 完成（前缀欺骗反例通过；取消/排除/落库 9 项单测通过） |
| P2 | 垃圾 / 重复 / 大文件三类扫描器（S3） | 10 | ✅ 完成（build 0 warning / 0 error；39/39 单测通过） |
| P3 | 提醒服务与抑制队列（S4） | 7 | ✅ 完成（build 0 warning / 0 error；46/46 单测通过） |
| P4 | 复核页 + 两段式确认状态机（S5） | 9 | 🟡 核心 7/9 完成（P4-8/9 为 UI 项，随 P6 接线） |
| P5 | 清理执行与回收站（S6） | 9 | 🟡 核心 8/9 完成（P5-9 的 HistoryService 已就绪，界面随 P6） |
| P6 | WPF 界面全量接线（S7） | 10 | 🟡 核心 8/10 完成（P6-9 resx 文案、P6-10 十万文件压测为遗留项） |
| P7 | 单文件发布 + 冒烟 + 交付（S8） | 8 | 🟡 5/8 完成（3 项需真机人工验收） |

M1 合计 **70** 个任务；M2 backlog 见文末，不进入本轮验收。

---

## P0 工程骨架 + SQLite 基座（S1）

- [x] P0-1 建立 `PCThinHelper.sln` 与三个项目：`PCThinHelper`（WPF）、`PCThinHelper.Core`（类库）、`PCThinHelper.Tests`（xUnit）
- [x] P0-2 csproj 设置：`net8.0-windows`、`UseWPF=true`、`ApplicationHighDpiMode=PerMonitorV2`、`win-x64`、`SelfContained=true`
- [x] P0-3 建立 `appsettings.json` 只读默认模板（TBD-3~10 的阈值与抑制开关）
- [x] P0-4 实现 `SqliteStore`：连接串指向 `%LOCALAPPDATA%\PCThinHelper\pcthinhelper.db`，WAL 模式
- [x] P0-5 落地 `001_init.sql`：`meta` + 8 张业务表（见 TechDesign §9.2），`schema_version` 幂等迁移
- [x] P0-6 实现 `SettingsService`：默认值 → SQLite 用户覆盖 → 内存注入，修改即时写回
- [x] P0-7 实现 `AppLogger`（Serilog rolling file，90 天保留）与 `ErrorCodes` 统一映射
- [x] P0-8 建立 `TempDirFixture` 测试夹具：所有测试目录在 `%TEMP%\pcthinhelper_tests_<GUID>`，绝不碰个人目录

**验证（2026-11-26 实测）**：`dotnet build -c Release` 成功，0 warning / 0 error；`dotnet test -c Release --no-build` 通过 **12/12**（SQLite 迁移幂等 3 项、配置覆盖 3 项、错误码/路径 6 项）；`schema_version=1`；用户设置写入后重新创建 `SettingsService` 仍读到覆盖值；数据库落在 `%LOCALAPPDATA%\PCThinHelper\pcthinhelper.db`；日志按天滚动并保留 90 天配置已接入。

---

## P1 路径安全 + 单次遍历扫描内核（S2）

- [x] P1-1 实现 `PathSafetyService.Normalize`：`Path.GetFullPath` + 统一分隔符 + 去尾斜杠
- [x] P1-2 保护根精确匹配（路径分隔符边界），反例 `C:\WindowsEvil` 不得误判
- [x] P1-3 白名单叶子例外（D-08）：`C:\Windows\Temp`、`SoftwareDistribution\Download` 仅对对应垃圾分类放行
- [x] P1-4 `IsReparsePoint` 检测并跳过链接/联接点，记 `E-SCAN-REPARSE`
- [x] P1-5 实现单次遍历：自定义 `EnumerationOptions`（递归、跳重解析点、忽略无权限、不返回特殊目录）
- [x] P1-6 生成 `FileEntry`：完整路径、大小、分类、风险、修改时间、重叠标记
- [x] P1-7 实现 `ScanCoordinator`：阶段枚举/聚合/汇总进度（权重 40/20/60/90/100），200 ms + 256 文件双节流
- [x] P1-8 `CancellationToken` 在目录切换、每 256 文件处检查；取消后任务状态 `Cancelled`
- [x] P1-9 落库 `scan_tasks` / `scan_items` / `app_logs`，`UniqueBytes` 用完整路径去重

**验证（2026-11-26 实测）**：`dotnet build -c Release` 0 warning / 0 error；`dotnet test` 累计 **21/21** 通过（其中 P1 新增 9 项）。`C:\WindowsEvil` 前缀欺骗反例通过；`C:\Windows\Temp` 白名单放行；1000 文件级临时目录扫描计数与 `FileInfo.Length` 之和一致；排除目录生效；预取消令牌返回 `cancelled` 且数据库状态同步；`scan_items` 与 `app_logs` 写入成功。链接的实时跳过由 `EnumerationOptions.AttributesToSkip` + 二次 `File.GetAttributes` 双重保障（真实符号链接场景留待 P6 Windows 专项验收）。

---

## P2 垃圾 / 重复 / 大文件三类扫描器（S3）

- [x] P2-1 建立 `JunkCategories` 注册表（8 类：用户/系统临时、浏览器缓存、缩略图、错误报告、日志、更新残留、回收站）
- [x] P2-2 实现 `JunkScanner.Match`：路径/Glob 匹配 + 风险等级 + 默认勾选（浏览器缓存中风险默认不勾选）
- [x] P2-3 实现 `HashCache`：键 `(normalizedFullPath, length, lastWriteTimeUtc)`，1 MiB 分块 `IncrementalHash(SHA256)`
- [x] P2-4 实现 `DuplicateScanner`：按 `Length` 分桶 → 桶内 ≥2 才哈希 → 相同哈希成组
- [x] P2-5 默认保留策略：最早 `CreationTimeUtc`，相同取路径最短；组内全部路径可见
- [x] P2-6 实现 `DirectoryTree.Build`：自底向上累加字节/文件数/目录数，保存 Top N（默认 20）子项
- [x] P2-7 实现 `LargeItemAnalyzer`：文件 ≥2 GB、目录 ≥5 GB 或占盘 ≥10% 命中（测试时调低阈值，不写 GB 级文件）
- [x] P2-8 三种占比计算：`disk_used` / `scope` / `parent`；分母为 0 返回 `null`，保留 1 位小数
- [x] P2-9 重叠标记：同一路径既是垃圾又是重复/大文件时，在 `flags_json` 标注且 `UniqueBytes` 只算一次
- [x] P2-10 落库 `large_items`，支持按 `task_id + kind` 查询与分母切换重算（不重扫）

**验证（2026-11-26 实测）**：`dotnet build -c Release` 0 warning / 0 error；`dotnet test` 累计 **39/39 通过**（P2 新增 18 项）。同名不同内容不成组、同内容不同名成组、创建时间最早/路径最短保留策略、低于最小体积不哈希；垃圾 8 类路径匹配且浏览器缓存中风险默认不勾选、关闭开关后不匹配；大文件/大目录按阈值与按盘占比双路径命中、三种占比分母为 0 显示「—」；一次扫描同时产出垃圾/重复/大文件且落库 `scan_items` 分类/风险/哈希/flags 与 `large_items` 可查；切换分母只读库不重扫。修复了查询列顺序（kind/full_path）反置导致的对象错配。

---

## P3 提醒服务与抑制队列（S4）

- [x] P3-1 `NotificationService`：三类类别 `disk` / `duplicate` / `large_item`
- [x] P3-2 当日一次：`UNIQUE(category, shown_date)`，命中即插入、冲突跳过；未进弹窗的类别同样记录，避免下一轮补弹
- [x] P3-3 三类独立抑制：写 `settings.notify_<category>_suppressed` 与 `notifications.suppressed`，设置页可分别重置/一键恢复
- [x] P3-4 排序队列：一轮扫描按 `disk → large_item → duplicate` 入队，最多连续弹 2 张
- [x] P3-5 其余命中项转为首页提示条（`Banners` 始终为全部命中卡），不能丢失
- [x] P3-6 点击行为只导航：`disk→DashboardJunk`、`duplicate→DuplicateView`、`large_item→LargeItemsView`；Core 只返回 Target，不提供删除入口
- [x] P3-7 `Dismiss` 只关当前卡不写抑制；「不再提醒」写抑制且仅影响本类别

**验证（2026-11-26 实测）**：`dotnet build -c Release` 0 warning / 0 error；`dotnet test` 累计 **46/46 通过**（P3 新增 7 项）。三类同时命中时 `Cards=3 / Popups=2 / Banners=3` 且顺序为 disk→large_item→duplicate；同日二次扫描 0 弹窗但首页仍 3 条；抑制 disk 后 large_item 与 duplicate 照常弹；Dismiss 不产生抑制、重置后可再弹；磁盘 89% 与重复 0.9 GB 均不命中；大文件占比分母为 0 显示「—」；遍历全部 Target 后临时目录文件列表与内容不变（零删除）。

---

## P4 复核页 + 两段式确认状态机（S5）

- [x] P4-1 `CleanupManifest`：从用户勾选生成待删清单，每条含完整绝对路径、大小、分类、风险、保留/待删标记、目的地
- [x] P4-2 落库 `cleanup_items` 快照；manifest 确认后锁定，取消后丢弃、不跨会话保留；重启未完成任务标 `Interrupted`
- [x] P4-3 `ICleanupService.ValidateTypedText`：回收站精确匹配「删除」，永久精确匹配「永久删除」（Trim 后比较）
- [x] P4-4 `Confirm1Async`：`pathsReviewed == true` 才前进
- [x] P4-5 `Confirm2Async`：内部复用 `ValidateTypedText`；永久删除还需 `permanentWarning == true`
- [x] P4-6 `ExecuteAsync` 前置校验：未到 `Confirm2` 状态抛 `InvalidOperationException`
- [x] P4-7 取消/关闭/返回：任意状态转 `Cancelled`，不留下可执行任务
- [ ] P4-8 复核页路径列：换行显示全文、ToolTip 全文、复制完整路径、打开所在目录；禁止省略号截断
- [ ] P4-9 确认弹窗：第一次「我已核对上述路径」+ Top 5 路径可展开全部；第二次输入框无默认值、不记忆

**验证（2026-11-26 实测）**：`dotnet build -c Release` 0 warning / 0 error；`dotnet test` 累计 **61/61 通过**（P4 新增 10 项）。未确认直接 `ExecuteAsync` 抛 `InvalidOperationException` 且文件仍在；Confirm1 未勾选拒绝、取消后零删除；回收站空输入拒绝、Trim 后「删除」通过；永久删除输入「删除」或缺警示均拒绝；系统路径与非白名单垃圾被拒进入清单；重复组保留对照行与完整路径正确；两次确认时间与计数落库；重启未完成任务变 `Interrupted`。P4 默认使用 `NoopCleanupExecutor`（只走状态机不删文件），真实删除由 P5 注入。P4-8/9 的界面呈现（换行全文、ToolTip、复制/定位、无预填输入框）待 P6 WPF 接线完成。

---

## P5 清理执行与回收站（S6）

- [x] P5-1 `RecycleBinGateway`：优先 `Microsoft.VisualBasic.FileIO.FileSystem`（`OnlyErrorDialogs` + `SendToRecycleBin` + `DoNothing`）
- [x] P5-2 编译期验证目标 TFM 可用性：`net8.0` 下 `Microsoft.VisualBasic.FileIO.FileSystem` 直接可用（0 warning / 0 error），无需切 `SHFileOperationW`
- [x] P5-3 永久删除分支：`File.Delete` / `Directory.Delete(recursive: true)`，仅 `destination=permanent` 且确认通过
- [x] P5-4 删除前二次校验：非链接、非保护路径、仍在白名单内（新增 `E-CLEAN-PROTECTED`）
- [x] P5-5 逐项执行：单条失败不中断，写 `cleanup_items.result` / `error_code`
- [x] P5-6 删除后存在性校验，统计成功/跳过/失败与实际释放字节数
- [x] P5-7 回收站失败（可移动盘/网络盘）记 `E-CLEAN-RECYCLE` 并跳过，**绝不降级永久删除**（假网关注入验证）
- [x] P5-8 异常退出后重启，未完成任务标记 `Interrupted`，不自动续跑
- [ ] P5-9 历史页展示任务明细、释放量、跳过原因，导出日志可定位完整路径

**验证（2026-11-26 实测）**：`dotnet build -c Release` 0 warning / 0 error；`dotnet test` 累计 **67/67 通过**（P5 新增 6 项）。永久删除经完整状态机真实删除临时文件并统计释放量；回收站网关抛异常时文件仍在、`error_code=E-CLEAN-RECYCLE` 且无任何永久删除调用；保护路径即使手工构造清单也在执行前被二次拦截；单项失败不中断后续；预取消零删除且状态转 `Cancelled`；目录回收站与进度上报正常。新增只读 `HistoryService`（清理/扫描历史、明细完整路径与失败原因），界面展示随 P6。真实回收站还原与占用文件场景在 P7 冒烟中人工验证。

---

## P6 WPF 界面全量接线（S7）

- [x] P6-1 `MainWindow` + 七个页面导航（Dashboard / Junk / Duplicate / LargeItems / Review / History / Settings）
- [x] P6-2 磁盘列表：`DriveInfo` 数据、占用进度条（≥阈值橙红，默认 90%）
- [x] P6-3 深色卡片主题 `DarkCard.xaml`：三类提醒卡对齐 Requirement §7.2 与图 3（红/橙强调、只导航按钮、不再提醒、X）
- [x] P6-4 垃圾分类勾选、重复文件组全部路径与保留项对照、复核入口
- [x] P6-5 占比分母切换、占比条、目录逐层钻取+面包屑返回、复制路径/定位/排除
- [x] P6-6 复核页完整路径（换行+全文 ToolTip，无省略号）、Top 5、两次独立确认（第二次精确输入才可用）
- [x] P6-7 历史页（清理/扫描任务）、设置页（阈值编辑、抑制一键恢复）；90 天日志清理由 Core 的 `AppLogger`/迁移保证
- [x] P6-8 `IProgress<T>` + Dispatcher 更新，复核页 VirtualizingStackPanel 回收，扫描可切页与取消
- [ ] P6-9 文案全部走 `Strings.resx`，无硬编码长文案
- [ ] P6-10 10 万文件压测：UI 响应、取消响应、内存峰值符合 NFR-5/6

**验证（2026-11-26 实测）**：`dotnet build -c Release` 0 warning / 0 error；`dotnet test` 累计 **72/72 通过**（P6 新增 5 项 ViewModel 测试）。测试项目目标改为 `net8.0-windows` 以引用 WPF 主程序；覆盖提醒 Target→页面映射（disk→Junk、duplicate→Duplicate、large_item→LargeItems）、第二次确认按钮在回收站必须精确输入「删除」且永久删除额外需警示、Confirm1 未勾选不可用、占比分母切换即时重算、扫描前复核入口禁用。XAML 编译通过（深色卡片、三类提醒、完整路径换行、Top 5 + 展开全部、无预填输入框、Esc 关闭弹窗）。**遗留**：P6-9（Strings.resx 全量文案外置）与 P6-10（10 万文件压测）尚未执行，属可交付 but 非阻塞项，记录于交付说明。

---

## P7 单文件发布 + 冒烟 + 交付（S8）

- [x] P7-1 按 TechDesign §13 命令 `dotnet publish` 产出 `publish/win-x64/PCThinHelper.exe`（自包含单文件 70 MB，旁附 appsettings.json）
- [x] P7-2 版本号 1.0.0.0 / Product / Company 已写入 csproj，设置页显示版本、.NET 版本与本地组件（应用图标未自定义，使用默认图标）
- [ ] P7-3 干净目录启动冒烟：未装 .NET 的 Windows x64 可双击运行
- [x] P7-4 断网审计：源码与 csproj 全局检索无任何 HTTP/Socket/WebClient 引用；NuGet 仅 SQLite/Serilog；10 秒启动冒烟无 stderr、数据库与日志正常生成（真机断网仍建议复核）
- [x] P7-5 全量回归：`dotnet build -c Release` 0 warning / 0 error；`dotnet test -c Release --no-build` 72/72 通过（P0~P6 全部验证行已回填）
- [ ] P7-6 回收站还原演练与永久删除演练各一次
- [ ] P7-7 产物体积核对（80–150 MB 区间）与杀软误报自查说明
- [x] P7-8 回填 `DevProcessLog.md` / `A_TBD.md`，`Requirement.md` 升级 v1.5 标记 M1 已实现

**验证（2026-11-26 实测）**：`dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true` 成功，产物 `publish/win-x64/PCThinHelper.exe` **70 MB**（低于预估 80–150 MB，因启用 `EnableCompressionInSingleFile`）。10 秒启动冒烟 `timeout` 退出码 124（进程持续运行未崩溃），`%LOCALAPPDATA%\PCThinHelper\` 生成 db/wal/shm 与日志，日志仅有「应用启动完成 schema v1 阈值 90%」两条 INF。源码零 HTTP/Socket 引用。`dotnet build` 0/0，`dotnet test` 72/72。**待真机人工**：P7-3（未装 .NET 的干净 Windows x64）、P7-6（回收站还原 + 永久删除演练）、P7-7（Windows 10/11 双系统与杀软误报自查）；另 P6-9 resx、P6-10 十万文件压测列入 `A_TBD.md`。

---

## 依赖关系

```text
P0 骨架 + SQLite 基座
   ├── P1 路径安全 + 扫描内核
   │      └── P2 三类扫描器
   │             ├── P3 提醒服务 ──────────┐
   │             └── P4 复核 + 两段确认 ──┼──► P6 WPF 全量接线 ──► P7 发布交付
   │                                      │
   └──────────────────────────────────────┘
                    P5 清理执行依赖 P4（状态机先行）
```

要点：

- P1 必须在 P2 前完成，否则 `FileEntry` 与路径安全规则会返工；
- **P4 必须在 P5 前完成**：删除执行器只允许从已确认状态进入；
- P3 可与 P2 并行，但验收依赖 P2 产出真实扫描结果；
- P6 依赖 P2~P5 全部 Service 就绪，避免 UI 反复改绑定；
- P7 必须在 P6 完成后进行，不接受"边打包边改界面"；
- M2 工作（开机项管理、treemap、i18n、诊断包）不进入本轮任何阶段验收。

---

## 需求 → 阶段映射

| 需求范围 | 落地阶段 |
|---|---|
| FR-1 首页与磁盘状态 | P1、P6 |
| FR-2 垃圾扫描与清理 | P2、P5、P6 |
| FR-3 重复文件 | P2、P4、P5、P6 |
| FR-4 大文件/超大文件夹占比 | P2、P6 |
| FR-5 任务过程、进度、取消 | P1、P6 |
| FR-6 路径清晰 + 两段式确认 | P4（核心）、P5、P6 |
| FR-7 三类提醒弹窗 | P3、P6 |
| FR-8 设置与阈值 | P0、P6 |
| FR-9 历史与诊断 | P0、P5、P6 |
| SEC-1~12 安全红线 | P1、P4、P5（每阶段验证行强制覆盖） |
| NFR-2 单文件 exe | P7 |

---

## M2 backlog（未进入 M1）

| 项 | 说明 |
|---|---|
| 开机项管理 | TBD-6：M2 做；先只读列出，写操作另拍板并复用两段式确认 |
| treemap 构成可视化 | FR-4.11：点击区块钻取 |
| 定时提醒策略 | 当前仅"当日一次 + 独立抑制" |
| i18n 切换 | 文案已外置 `Strings.resx`，M2 加切换 UI |
| 诊断包导出 | 任务明细 CSV + 日志文本，本地保存 |
| ARM64 / framework-dependent 版本 | 视 P7 产物体积与用户反馈再定 |

---

## 交付物清单

| 阶段 | 交付物 |
|---|---|
| M0 | `Requirement.md` v1.4、`TechDesign.md` v1.0、`DevPlan.md` v1.0 |
| P0–P5 | 可运行的 Core 服务 + xUnit 测试（不单独交付给最终用户） |
| P6 | 完整 WPF 界面与 ViewModel，可本地运行全链路 |
| P7 | `Publish/win-x64/PCThinHelper.exe`、冒烟记录、`DevProcessLog.md`、`A_TBD.md` |

---

## 版本记录

| 版本 | 日期 | 变更 |
|---|---|---|
| v1.0 | 2026-11-26 | 首版开发计划：按 TechDesign S1~S8 展开为 P0~P7，共 70 项任务；含验证行、依赖关系、需求映射、M2 backlog 与交付清单 |
| v1.1 | 2026-11-26 | 全量回填执行状态：P0/P1/P2/P3 完成，P4 核心 7/9、P5 核心 8/9、P6 核心 8/10、P7 5/8；72/72 单测通过；单文件 exe 已发布；人工验收与工程遗留移交 `A_TBD.md`，过程见 `DevProcessLog.md` |
| v1.2 | 2026-11-27 | M2-1 开机项只读分析、M2-2 treemap 可视化提前落地；扫描性能三项优化（进度节流/哈希缓存落库/批量落库）完成；86/86 单测通过；P6-9 resx 与 P6-10 十万文件压测仍列为遗留 |

---

| v1.2.0 | 2026-11-28 | v1.1.1 清理进度/取消链路修复（89/89）；v1.2.0 错误提示中文化、清理差额按原因与字节解释、复核页按现存文件重算预估、清空回收站两段式确认（92/92）；P6-9 resx 与 P6-10 十万文件压测仍列为遗留 |

---

| v1.3.0 | 2026-11-30 | 新增环形仪表盘风格的「硬件监控」页（CPU/内存/GPU/网络 + 温度）、内存按发布者聚合分析、进程占用只读分析（搜索/排序/打开目录）；新增 `Core/Monitoring` 两个只读服务与 11 个单测；103/103 通过；明确不做一键释放内存与结束进程 |

---

| v1.5.0 | 2026-12-07 | 结束进程升级为结束进程树（整树保护名单 + PID 复用校验提前 + 补杀残留子进程）；开机项支持禁用/恢复（HKCU 范围、完整备份可回滚、两段确认）；135/135；守护服务与计划任务仍不自动处理，需用户另行处理 |
| v1.6.0 | 2026-12-07 | 扫描卡顿治理：扫描整体移入线程池（UI 不再冻结）、哈希缓存自动加载、快速指纹预筛 + 全量确认、枚举与目录树去重开销、进度 200ms 节流、落库 500 条/批；135/135；本机 Temp 目录分阶段实测 |
| v1.7.0 | 2026-12-07 | 新增扫描范围预设（快速跳过开发目录 / 完整），新增扫描结果快照留存与启动自动复用，清理后删除快照；迁移 003；141/141；修复递归枚举重复与哈希缓存重复加载 |
| v1.8.0 | 2026-12-07 | 新增「仅垃圾清理」预设（只扫垃圾目录、跳过哈希与重复/大文件分析）；快照按预设分别缓存、切换预设直接复用该档结果；144/144 |
| v1.9.0 | 2026-12-08 | 修复清理后复核列表不刷新；仪表盘加电脑体检卡（含开机耗时、一键跳转）；清空回收站入口上移；开机项数量徽标与进程异常筛选/高亮；147/147 |
| v1.9.1 | 2026-12-08 | 修复清空回收站按钮无响应：确认层先弹、统计后台补；回收站统计改读 `$I` 元数据并限额抽样；清空改当前用户 SID 目录两阶段删除并刷新 Explorer；149/149 |
| v1.9.2 | 2026-12-08 | 诊断两次硬重启：回收站 16.9 万项导致 Explorer 占 30GB 提交内存；清空改为低冲击分批（每 25 项让出 20ms）、可取消、有实时进度，确认层提示先关 Explorer；151/151 |
| v1.9.3 | 2026-12-08 | 侧边栏独立版本日志入口；应用/窗口图标；设置页软件名与开发者信息（电话/微信）+ 本地 SQLite 授权开关；新增反编译、跨平台、安装包方案文档与 Inno Setup 脚本；153/153 |
| v1.9.4 | 2026-12-08 | 「刷新体检」改为真正重新采集磁盘/进程/开机项并复核垃圾；垃圾页新增结果时间戳与「复核当前状态」按钮；清理完成后自动刷新垃圾页与体检；155/155 |
| v1.9.5 | 2026-12-08 | 修复 treemap 浮点舍入导致负宽 Rect 的渲染线程闪退；新增 Dispatcher/AppDomain/TaskScheduler 全局异常兜底与 crash.log；158/158 |
| v1.9.6 | 2026-12-08 | 重复文件页按磁盘现状复核：已删副本移除、仅剩一个副本的组撤下、保留主文件；新增复核时间戳与「复核当前状态」按钮，清理后自动复核；160/160 |

---

文档结束 ｜ v1.9.6 ｜ 2026-12-08
