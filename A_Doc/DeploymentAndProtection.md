# PC 瘦身助手：防护、跨平台与安装包方案

> 2026-12-08。对应问题：反编译防护、Linux/macOS 兼容性、客户机无 .NET 时如何安装。

## 4. 如何防止软件被反编译

### 先说结论

**做不到绝对防止。** 当前是 .NET 8 WPF，编译产物是 IL；即使发布成单文件 exe，ILSpy / dnSpy 仍可还原出接近源码的 C#。单文件 ≠ 加密，只是把程序集和资源打包进一个可执行文件。

防护目标是「提高逆向成本 + 防止篡改 + 建立法律与技术信任」，不是「让破解不可能」。

### 分层方案（按投入从低到高）

| 层级 | 措施 | 效果 | 代价 |
|---|---|---|---|
| L1 必做 | 强命名（Strong Name）+ Authenticode 代码签名证书 | 用户能验证发布者，篡改后会失去签名；SmartScreen 告警减少 | 需购买代码签名证书（OV/EV） |
| L2 推荐 | 混淆：Obfuscar / ConfuserEx2 / Dotfuscator | 符号名、字符串、控制流被打乱，逆向从「读源码」变成「啃字节码」 | 需回归测试；XAML/反射/序列化处要加排除规则 |
| L3 可选 | 完整性自检：启动时校验主程序集与嵌入资源的哈希，签名清单 | 防止被二次打包后悄悄改逻辑 | 逆向者仍可 patch 校验分支，只能提高成本 |
| L4 可选 | 离线授权：机器指纹 + RSA 签名许可证文件 | 控制分发，便于授权收费 | 用户机器更换硬件需重新授权；不做联网校验符合本软件「零联网」定位 |
| L5 大改 | 把 Core 拆成 NativeAOT 原生库，或整体换 Avalonia + NativeAOT | 主要业务逻辑不再是 IL | **WPF 官方不支持 NativeAOT**；短期不现实 |

### 针对本项目的落地建议

1. 先上 **L1**：给 exe 和安装包都加 Authenticode 签名，这是最划算的一步。
2. 再上 **L2**：用 Obfuscar 做「只重命名内部符号 + 字符串加密」，保留以下排除项，否则软件会崩：
   - 所有 `x:Class`、XAML 绑定的 `ViewModel` public 属性；
   - `Converters.cs` 里的转换器；
   - `SQLite` 表名/列名相关字符串；
   - 反射调用的类型与方法。
   - 每次混淆后必须跑完整测试 + 全页面点一遍。
3. 不要承诺「无法反编译」。对用户如实说：能显著增加逆向难度，但专业破解者仍可绕过。
4. 配套 `LICENSE` / EULA：写明禁止逆向、禁止二次分发、免责声明。

---

## 5. Ubuntu / Linux / macOS 能正常运行吗

### 当前版本：不能

`publish/win-x64/PCThinHelper.exe` 只能跑在 Windows 上。原因不是「客户没装 .NET」——exe 已自包含 .NET 8 运行时——而是它依赖大量 Windows 专有能力：

- WPF UI 框架本身只在 Windows 上支持；
- `shell32.dll`：`SHQueryRecycleBinW` / `SHFileOperationW` / `SHChangeNotify`；
- 注册表：`HKCU\Software\Microsoft\Windows\CurrentVersion\Run`；
- `C:\$Recycle.Bin\<SID>`；
- `kernel32.dll` `GetTickCount64`、WMI / 进程树相关调用。

Wine 下运行 WPF 只能算「碰运气」，不能作为产品承诺。

### 三条可行路线

| 路线 | 做法 | 适用 |
|---|---|---|
| A 保持现状 | 明确只支持 Windows 10/11 x64，Linux/mac 用户用虚拟机或远程桌面 | 短期，成本最低 |
| B 跨平台重写（推荐中期） | UI 换 Avalonia；把平台能力抽象成 `IRecycleBinService` / `IStartupService` / `IProcessService` / `ISystemMetrics`，Core 的扫描、哈希、SQLite 大部分可复用 | 真要覆盖 Linux/mac 时 |
| C Web 控制台 + 本地 Agent | 浏览器做界面，本地跑一个轻量 agent 执行清理 | 多平台统一管理，但架构改动最大 |

### 跨平台时要替换的能力

- 回收站：Linux 走 XDG Trash（`~/.local/share/Trash`），macOS 走 `~/.Trash`；
- 开机项：Linux 走 `~/.config/autostart` / systemd user，macOS 走 `~/Library/LaunchAgents`；
- 进程与内存：Linux 读 `/proc`，macOS 用 `sysctl` / `host_statistics`；
- 路径与权限：Windows 的 `C:\Users\...` 假设要全部改成由平台服务提供。

结论：**现有 exe 不要在 Linux/mac 上承诺可用。**

---

## 6. 如何制作安装包（客户机没有 .NET）

### 好消息：当前发布方式已经不依赖客户装 .NET

项目发布参数：

```bash
dotnet publish src/PCThinHelper/PCThinHelper.csproj \
  -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true \
  -p:EnableCompressionInSingleFile=true \
  -o publish/win-x64-v1.9.3
```

产物 `PCThinHelper.exe` 已内含 .NET 8 运行时，客户机只要 Windows 10/11 x64 就能直接双击运行。

### 推荐方案：Inno Setup 做安装向导

仓库已提供 `Installer/PCThinHelper.iss`。安装 Inno Setup 6 后：

```bat
iscc Installer\PCThinHelper.iss
```

生成 `Installer\Output\PCThinHelperSetup-v1.9.3.exe`，客户双击安装，包含：

- 装到 `C:\Users\<用户>\AppData\Local\PCThinHelper`（无需管理员，避免 UAC）；
- 开始菜单与桌面快捷方式；
- 卸载程序与「添加/删除程序」条目；
- 安装完成可选立即启动；
- 静默安装：`PCThinHelperSetup-v1.9.3.exe /VERYSILENT /NORESTART`。

注意：安装包本身也要用 Authenticode 签名，否则首次运行仍可能触发 SmartScreen。

### 其他方案对比

| 方案 | 优点 | 缺点 | 建议 |
|---|---|---|---|
| Inno Setup | 简单、免费、中文界面好做、单文件输出 | 只做 Windows | **本项目首选** |
| WiX / MSI | 企业 GPO 批量部署、升级/修复规范 | 学习成本高、XML 繁琐 | 企业客户再上 |
| NSIS | 极轻量 | 脚本能力弱于 Inno | 可选 |
| winget / Chocolatey | 一行命令安装、便于升级 | 需要先有稳定公开包 | 后期分发渠道 |
| ClickOnce | 自动更新 | 依赖 .NET 引导、WPF 体验一般 | 不推荐 |

### 验收清单

1. 找一台**没装 .NET** 的干净 Windows 10 x64 虚拟机；
2. 运行 `PCThinHelperSetup-v1.9.3.exe`，确认无需联网、无需管理员即可装完；
3. 启动后确认标题栏显示 `v1.9.3`，侧边栏「版本日志」能打开；
4. 跑一次「仅垃圾清理」扫描，确认 SQLite 数据库正常创建在 `%LOCALAPPDATA%\PCThinHelper`；
5. 卸载后确认快捷方式、安装目录、开始菜单项都被清掉（用户数据默认保留，避免误删扫描历史）。
