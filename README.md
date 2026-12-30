# DC Power Controller 1.5

![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)
![.NET 8](https://img.shields.io/badge/.NET-8.0-512BD4.svg)
![Platform: Windows](https://img.shields.io/badge/platform-Windows%20x64-2563EB.svg)

面向 **RIDEN RD6012P** 的现代企业级控制台。协议内核兼容 `RidenPowerSupply v1.0.0.19`，界面是浅色工作台 + 深色导航栏。1.5 新增 **WiFi 无线控制**：内置 TCP 8080 监听，接收原厂 WiFi 模块主动连接并复用同一套 Modbus 控制、安全护栏、会话与分析。

> 本项目是非官方实现，与 RIDEN / 睿登科技没有隶属、授权或背书关系。目标程序只用于互操作性分析，没有被打包进本仓库或发布包。

源代码与文档以 MIT 许可开源。发布包通过 GitHub Releases 分发；仓库不提交编译产物、原厂二进制或反编译产物。

![运行总览：模拟器在线，12 V / 0.75 A 设定，48 V 输入下进入 CC](docs/screenshots/overview-connected.png)

## 1.5 新增：WiFi 无线控制模块

![WiFi 模块经 TCP 8080 连接后，顶部显示 WiFi 设备在线](docs/screenshots/wifi-connected.png)

RD6012P 的 WiFi 功能只存在于 W 版或加装原厂 WiFi 小板的设备。原厂模块是 **TCP 客户端**，会主动连接已配置的 Server IP 的 **TCP 8080**，连接后传输与 USB 相同的 Modbus RTU 字节帧。

- 我们的客户端新增 `WifiServerTransport`：在 `0.0.0.0:8080` 监听最多 30 秒，接收一个模块连接；之后原有的 `RidenClient`、安全护栏、看门狗、会话、分析、电池体检全部照常复用。
- “运行总览”的连接卡片新增 **连接 WiFi 模块** 按钮和本机 IPv4 / 端口提示；连接后顶部徽章显示 **WiFi 设备在线**，左下角显示 `WiFi · RD6012P`。
- 使用步骤：① 用原厂工具完成一次 WiFi 配网，把 **Server IP** 指向本机；② 设备菜单 `Communication Interface` 选 **WiFi**，退出保存并重启；③ 关闭原厂工具（8080 不能被两个程序占用）；④ 在软件里点击“连接 WiFi 模块”，按提示重启设备即可。
- **Windows 防火墙**必须允许本程序 TCP 8080 入站；当前 Wi-Fi 网络若为“公用”，可能还需要把网络设为“专用”或允许公用网络入站。该设置需要管理员/系统确认，本软件不会绕过防火墙。
- **仍未实现 ESP-Touch 配网**：本版只做已配网模块的控制接入；首次配网仍用原厂工具/设备流程。当前仅通过本地回环模拟模块验证 TCP 链路（40/40 核心测试通过），**尚未完成真实 WiFi 模块真机连接验证**。

完整步骤、排查清单、协议依据与安全边界见 [docs/WIFI.md](docs/WIFI.md)。

## 1.3.1 串口检测修复

- 断开状态下每 2 秒静默刷新一次串口列表；点击“连接设备”时再刷新一次。列表内容没变化时不会重建下拉框。
- 串口枚举除 `SerialPort.GetPortNames()` 外，还会合并 Windows `HKLM\HARDWARE\DEVICEMAP\SERIALCOMM` 的结果作为回退。
- 如果原厂工具仍占用串口，不再显示含糊的“没有发现串口”；现在会提示 **端口正被其他程序占用**，并明确要求先在原厂工具中点击 `Disconnect` 或关闭它，等待 2 秒再连接。
- 已用真实 RD6012P 验证：Windows 的 CH340 串口被识别；实际 `MainWindow` → `MainViewModel.ConnectRealAsync()` 连接成功，读到 **RD6012P / 固件 V1.55 / model 60125**（设备序列号已脱敏），随后正常断开。

> 注意：同一 COM 口不能被两个程序同时打开。使用原厂软件时请先 `Disconnect` 或关闭它，再回到本工具点“连接设备”。之前打开程序时如果没有检测到串口，1.3.1 现在会自动补上，不再需要手动点“刷新”。

## 1.4 新增：电池体检

![电池体检：同档案基线发现快速升压、充入偏少、静置压降](docs/screenshots/battery-health.png)

这版直接采纳你的思路：不先假装测出电芯内阻，而是把 **同一块电池的充电行为** 与 **它自己的早期正常基线** 比较。

- **电池档案**：新建“3S 2.5Ah NMC 测试电池”之类的档案，填写化学体系（NMC / LiFePO4 / 铅酸 / NiMH / 其他）、串并数 S/P、标称容量、充电截止电压和推荐充电电流。充电会话自动关联所选档案。
- **一充电压就上来 → 充电升压速度偏快**：从 CC 段电池电压做线性回归，除以充电电流，得到 `mV/(min·A)`；高于同档案基线中位数 25% 以上 → 需关注（需要 ≥2 条含 CC 数据的基线）。
- **充了半天电压上不来 → 充电无进展**：持续有充电电流 10 分钟（LiFePO4 30 分钟）但电池电压涨幅 <0.05 V，且仍明显低于档案充电上限 → 高级别异常；不依赖基线。
- **充完以后掉电快 → 充电后静置压降偏快 / 充入容量偏少**：充电结束并关闭输出后保持电池连接，前 2 分钟为极化缓冲，再测至少 1 分钟的稳定压降 V/h；与基线比较偏高 50% 左右或更大 → 需关注。相近起始电压下，本次积分充入 Ah 低于基线中位数 20% 以上 → 也提示容量可能下降。
- **基线策略**：同一档案最早的 2–3 次有效充电（≥30 秒）作为固定参考基线；被评估的会话本身排除。基线不足时只显示“建立基线中”并积累次数，不判断快升压/掉电快，但仍会报告充电无进展或充电中电压下降。
- **状态**：`异常`（高优先级） / `需关注`（警告） / `建立基线中` / `未见明显异常`。不输出固定的“健康度 87%”。
- 仍然只是 **行为筛查**，不是内阻仪或容量测试；比较需保证起始电压、温度、充电电流相近。需要受控容量测试时仍要用外部电子负载。

![电池档案对话框](docs/screenshots/battery-profile-dialog.png)

统计口径、阈值、基线规则和使用流程见 [docs/BATTERY_HEALTH.md](docs/BATTERY_HEALTH.md)。新档案对话框中的 `3S / 1P / 2.5 Ah / 12.6 V / 1 A` 只是示例默认值，请按你的真实电池修改。

> 使用提示：要观察“充完掉电快”，充电结束关闭输出后请保持设备与电池连接约 3 分钟（2 分钟缓冲 + ≥1 分钟稳定期）。如果所用固件在输出关闭后不再报告 `BatteryConnected`/`BatteryVoltage`，页面会明确提示“缺少充电后静置数据”，不会当成正常。

## 1.3 新增：分析工作台

![分析工作台：测试判定、基线比较、可解释异常与电池充电观察](docs/screenshots/analytics.png)

1.3 把自动保存的会话变成可比较、可判定、可核对的测试记录。分析工作台只读取会话数据，做确定性的统计与规则判断，**不会控制电源，也不会代替安全层或硬件保护**。

- **稳态统计**：平均电压/电流、电压/电流标准差、峰值功率、系统温度峰值；默认输出开启后跳过前 2 个启动采样再统计。
- **测试判定（Pass / Fail）**：在配置库的配方中设置测试规格（电压上下限、电流上下限、允许保护采样数）。测试规格随配方 JSON 导入导出；对不满足的稳态边界或保护采样给出明确失败项。
- **Cpk（过程能力参考）**：当电压或电流的上下限都填写且标准差大于 0 时，显示 `Cpk = min((USL−mean)/(3σ), (mean−LSL)/(3σ))`。Cpk 仅作参考，不单独决定 Pass / Fail。
- **基线比较**：选择任意另一条已保存会话作基线，对比平均电压、平均电流、峰值功率、累计能量、系统温度峰值、保护采样；相对差异 ≥5% 标记为高于/低于基线，不凭空判断因果。
- **自动异常发现（确定性规则）**：保护触发、CV 稳态偏离设定（连续 ≥3 点）、CC 稳态偏离、CV/CC 输出波动、系统温度偏高（≥80 °C）、明显温升（≥20 °C）、电池探头温度偏高、充电期间电池电压下降、多组设定混合、稳态样本不足等。每条发现都带时间/数值/阈值证据。
- **综合等级**：存在高优先级发现 → `异常`；否则有警告或测试不通过 → `需关注`；否则稳态样本不足 → `数据不足`；否则 `正常`。提示级发现不会升级等级。

![测试规格对话框](docs/screenshots/test-spec-dialog.png)

详细的统计口径、阈值、Cpk 解释和限制见 [docs/ANALYTICS.md](docs/ANALYTICS.md)。1 Hz 数据只适合慢趋势和过程统计；快速瞬态、纹波、冲击电流和电源环路稳定性需要更高速的独立测量手段。

## 电池充电功能与“健康度”

RD6012P 硬件有电池充电功能：电池端子、电池连接检测、外置温度探头；设定电压/电流并开启输出后充电，输出电流低于设定截止电流或外置探头温度超过截止温度时自动关闭输出（具体菜单值以设备手册为准）。原始 PC 软件的 “Battery Charging / Quick Call Out” 页也只显示电池状态、电池电压、温度、Output Ah、Output Wh——**没有 SoH、循环次数、内阻或单体电压**。

1.3 新增并保存电池连接、电池电压、外置探头温度，并在分析工作台给出 **充电观察**：

![电池充电观察：充入 Ah/Wh、电压变化、探头温度与 SoH 边界](docs/screenshots/analytics-battery.png)

- 本次充入电量（按充电电流积分，跨多次开关输出有效）、充入能量、充电观察时长。
- 电池电压起→止及变化量、外置探头最高温度；探头温度 ≥45 °C 或充电期间电池电压下降 >0.05 V 时给出风险提示。
- **明确不给出“电池健康度 %”**：单次、部分充电无法知道起始 SOC、化学体系、容量基准和内阻；RD6012P 自身不能吸收电流，不能完成标准恒流放电容量测试。没有可验证基准时生成健康百分比只是伪精度。
- 真正评估 SoH 需要：已知化学体系/标称容量、受控恒流放电（外部电子负载）、独立电压/温度基准、反复容量测试和趋势；RD6012P 只能负责受控充电。具体方法和安全边界见 [docs/ANALYTICS.md](docs/ANALYTICS.md#6-电池充电观察与健康度的边界)。

1.3 对旧版 `sessions.db` 自动补列迁移；旧采样电池字段为未知，不会伪装成电池数据。CSV 原有列顺序不变，仅在末尾追加电池遥测列。

## 1.2 能力回顾

### 本地配置库

![本地配置库](docs/screenshots/library.png)

- 命名配置、说明、标签、收藏；按名称/说明/标签搜索；仅看收藏。
- 新建、编辑、复制、删除；从当前设备设定创建；JSON 导入/导出（导入重新生成 ID 并避免重名）。
- 配方行新增 **判定** 按钮设置测试规格；新增/编辑配方时保留规格。
- 同屏右侧保留设备自带 Data1–Data9 快捷槽位，不与本地配置库混淆。
- 点击“应用”会把配置写入当前输出设定；不会自动开启输出。

### 安全护栏与看门狗

![安全护栏设置](docs/screenshots/safety-dialog.png)

- 开启输出前检查：最大允许电压、电流、功率、输入电压余量（目标电压 + 1 V）。
- 可选软启动（100–3000 ms）；最大连续输出时长到时自动关闭输出。
- 断开/退出/连接丢失时自动关闭输出（默认开启）。若 USB 已物理断开，无法送达关闭命令，程序明确提示手动检查，不谎称已关闭。
- 步进输出程序开始前执行同样预检，并拒绝预计运行时长超过连续输出上限的程序。
- **软件护栏不替代硬件保护。** 它不会改写设备硬件 OVP/OCP/OTP。

### 自动会话记录与报告

![会话记录：实时记录中](docs/screenshots/sessions-live.png)

- 每次连接自动创建会话；每秒进入采样，每 20 个采样点增量保存到 SQLite，断开/连接丢失时完整保存。
- 会话页显示时长、采样点、峰值功率、能量、保护采样；可编辑操作员/标签/备注、删除、导出 HTML 报告或 CSV。
- 自包含 HTML 报告内嵌 CSS、SVG 趋势图、事件时间线、采样明细，可打印为 PDF。

![导出的 HTML 会话报告](docs/screenshots/session-report.png)

默认数据目录：`%LocalAppData%\DC-PowerController\`：`settings.json`（含安全护栏）、`recipes.json`（含测试规格）、`sessions.db`（SQLite 会话）。可用环境变量 `DC_POWER_CONTROLLER_DATA_DIR` 覆盖。

## 界面与已实现功能

| 工作区 | 负责的任务 |
| --- | --- |
| 运行总览 | 连接引导、实时读数、目标设定、输出开关、量程、快捷槽位、趋势、设备与安全 |
| 输出程序 | 多步骤 V/I/保持时间、循环、开始/暂停/继续/停止、CSV 导入导出 |
| 配置库 | 本地命名配置、测试规格、设备 Data1–Data9、安全设置、背光与时间工具 |
| 会话记录 | 当前与历史会话、统计、采样表、编辑信息、HTML/CSV 导出、删除 |
| 分析工作台（1.3） | 稳态统计、测试判定与 Cpk、基线比较、可解释异常、电池充电观察 |
| 电池体检（1.4） | 电池档案、充电 CC 升压速度、充入偏少、充电后静置压降、快升压/充电无进展/掉电快筛查与历史基线 |
| 通信诊断 | 原始 TX/RX 报文、寄存器地图、逆向与验证范围 |
| 帮助与关于 | 四步上手、范围与限制、非官方声明 |

![连接引导页面](docs/screenshots/overview-onboarding.png)

| 输出程序 | 会话记录（已保存） |
| --- | --- |
| ![输出程序](docs/screenshots/program.png) | ![会话记录已保存](docs/screenshots/session-saved.png) |

| 本地配置编辑 | 通信诊断 |
| --- | --- |
| ![配置编辑](docs/screenshots/recipe-dialog.png) | ![通信诊断](docs/screenshots/diagnostics.png) |

完整设计说明见 [docs/DESIGN.md](docs/DESIGN.md)。

## 直接运行

从 GitHub Releases 下载 Windows x64 自包含单文件或 zip 包（发布附件由 `.github/workflows/release.yml` 构建）。单文件自带 .NET Runtime 与 SQLite 原生库，不需要单独安装 .NET。仓库本身不提交 `artifacts/` 下的编译产物。

本次构建：**版本 1.5.0.0**，**72,940,104** 字节，SHA-256 `ccf19d913db945e714dc46eb716e8c232396d2d370d392a67268c657b205341b`。

### 没有硬件时

1. 打开程序，点击 **启动模拟器**。
2. 模拟器是内置 `RD6012P` 从站（地址 001），输入 48 V，10 Ω 假负载；默认未连接电池充电端子。
3. 输入目标 V/I，点击 **应用设定**，确认后点击 **开启输出**。设定 `12.000 V / 0.750 A` 时进入 CC，读数约 `7.500 V / 0.750 A / 5.625 W`。
4. 断开并到“会话记录”查看刚保存的会话；到“分析工作台”选择它与基线/判定规格进行统计分析（若无数值等效的判定规格，可先在“配置库 → 判定”创建）。

### 连接实际 RD6012P

1. 安装 CH340/CH341 驱动，确认 COM 端口。
2. 选择串口（默认 `115200 bps · 8N1 · 地址 001`），点击 **连接设备**。
3. 先在“设备与安全 → 安全设置”设置适合当前负载的护栏。
4. 写入设定并确认安全后再开启输出。

### 通过 WiFi 控制

1. 确认设备为 W 版或装有原厂 WiFi 模块，并已用原厂工具配网（Server IP 指向本机；模块仅支持 2.4GHz WiFi）。
2. 在设备菜单把 `Communication Interface` 改为 **WiFi**，退出保存后重启；此时 USB 串口不再通信。
3. 关闭原厂工具，在“运行总览”点击 **连接 WiFi 模块**，软件监听本机 TCP 8080 最多 30 秒；必要时再重启设备。
4. Windows 防火墙需允许本程序 TCP 8080 入站。连接成功后功能与 USB 模式相同。

详见 [docs/WIFI.md](docs/WIFI.md)。

**带载安全提示**：写入设定不会自动开输出。软件护栏不能替代硬件保护；退出时若输出仍开启会先确认，再按安全设置尝试关闭输出。

## RD6012P 协议摘要

USB 虚拟串口（CH340），默认 **115200 bps，8N1**。Modbus RTU 风格帧，CRC-16/MODBUS 低字节在前。

- 握手：地址 0 读 4 个寄存器（`01 03 00 00 00 04 44 09`），13 字节响应返回型号 ID（RD6012P = `60125`）、32 位序列号、16 位固件版本。
- 状态：地址 4 读 38 个寄存器（`01 03 00 04 00 26 85 D1`）——保持地址 4–41（十进制）。电池状态位于保持地址 32–41：连接、电压 `/100`、外置探头温度、32 位 Ah/Wh `/1000`。
- 设定：电压写 8，电流写 9（本版本“应用设定”一次 FC16 写两个）；输出 18；快捷索引 19；量程 20；时钟 48–53；背光 72；预设区从 80 开始。
- 缩放：电压 3 位；功率 3 位；电流 12 A 量程 3 位/6 A 量程 4 位；上限 61.0 V / 12.1 A（6 A 量程 6.1 A）。

完整字段、握手与逆向依据见 [docs/REVERSE_ENGINEERING.md](docs/REVERSE_ENGINEERING.md)。

## 工程结构

```text
src/Riden.Core/
  Models/        DeviceStatus、Preset、SampleRecord（含 1.3 电池遥测字段）
  Protocol/      CRC、帧解析/构造、RidenClient、串口传输、WifiServerTransport
  Simulation/    RidenSimulator、SimulatedTransport、SimulatedWifiModule
  Automation/    ProgramRunner、PauseGate
  Safety/        SafetySettings、SafetyGuard
  Profiles/      Recipe、RecipeLibraryService（Recipe.TestSpec）
  Sessions/      SessionRecord、SessionStore(SQLite+迁移)、SessionReportExporter
  Analysis/      SessionAnalyzer、SessionTestSpec、Cpk、规则发现、电池充电观察
  Battery/       BatteryProfile、BatteryProfileService、BatteryHealthAnalyzer（基线行为筛查）
  Storage/       设置、CSV（末列追加电池字段）、数据目录
src/Riden.Desktop/
  Controls/      RealtimeChart
  Dialogs/       PresetDialog、RecipeDialog、TestSpecDialog、SafetySettingsDialog、SessionInfoDialog、BatteryProfileDialog
  ViewModels/    MainViewModel（含 LibraryAndSessions、Analytics、Battery、Wifi partial）、SessionListItem
  Themes/        Theme.xaml
tests/Riden.Core.Tests/   40 项 xUnit 测试
docs/                     DESIGN.md、ANALYTICS.md、BATTERY_HEALTH.md、WIFI.md、REVERSE_ENGINEERING.md、screenshots/
```

## 构建与测试

需要 **.NET 8 SDK** 和 Windows（WPF 只能在 Windows 上构建）。

```powershell
dotnet test .\DC-PowerController.sln -c Release
dotnet build .\src\Riden.Desktop\Riden.Desktop.csproj -c Release

dotnet publish .\src\Riden.Desktop\Riden.Desktop.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true -o .\artifacts\win-x64
```

本次验证环境：.NET SDK 8.0.428，Windows x64。核心测试 **40/40 通过**。1.3 的测试覆盖测试规格、稳态统计/Cpk、异常规则、电池充电积分、基线比较和 SQLite 旧表迁移；1.4 新增 7 项电池体检测试；1.5 新增 3 项 WiFi 传输测试（本地回环模拟模块握手/身份/批量写入/状态读取、8080 端口占用明确报错、无模块时超时排查提示）。

1.4 离屏 WPF 快照 harness（被忽略的 `.tools/UiSnapshot`，不属于发布包）以隔离数据目录运行，验证：

- 真实 `MainWindow` 全部 8 个工作区；本地配置库 4 个配方（含 2 个测试规格）与“判定”入口、配方/预设/安全/会话信息/**测试规格**/**电池档案** 6 个对话框；
- 真实 `TextBox` + `Button.Click` 驱动模拟器：12 V / 0.75 A → CC `7.500 V / 0.750 A`；
- 断开看门狗在输出开启时关闭模拟器输出并写入会话事件；软启动 300 ms；35 V 设定超过 30 V 护栏被拦截；
- 分析工作台加载预置的 5 V 夜间批次会话：`正常`、测试判定 `通过`、3 项检查（含 `Cpk 16.67`）、6 项基线比较（0.019 Wh vs 基线 0.015 Wh，高于基线 27.3%）、1 条可解释的温升提示；
- 预置的 3S 电池充电会话：`充电观察：趋势可供参考`，充入 `0.0108 Ah / 0.1321 Wh`，电池电压 `11.90 → 12.48 V`，探头最高 `36.0 °C`，测试判定 `通过`，并显示“不能判定 SoH”的边界文案；
- 预置 1 个 `3S 2.5Ah NMC 测试电池` 档案、2 条同档案基线和 1 条“快升压/掉电快观察”会话：页面状态 `需关注`，CC 升压 `100.0 mV/(min·A)`（基线中位数 54.6，约高 83%），充入 `0.1333 Ah`（基线中位数 0.2444 Ah，−45%），静置压降 `+1.20 V/h`（基线中位数 `0.18 V/h`），3 条数值证据发现，参考基线为 2 次同档案充电；
- 1.5 WiFi 回环验证：真实 `MainViewModel.ConnectWifiAsync()` 监听 8080，`SimulatedWifiModule` 作为 TCP 客户端连入并完成握手/轮询；顶部显示 `WiFi 设备在线`、`WiFi · RD6012P`，生成 WiFi 截图；
- 1360 × 860 与 1240 × 720 两种窗口尺寸。
- **真机连接验证（2026-12-21）**：内置串口枚举找到了 CH340 串口；真实 `MainViewModel.ConnectRealAsync()` 握手与身份读取成功（`RD6012P / V1.55 / 60125`，序列号已脱敏），状态读取成功（当时输出关闭、设定 7.350 V / 0.400 A、输入 68.02 V、CV、保护正常），正常断开成功。

发布单文件另验证窗口启动/关闭与数据目录创建。已在实体 RD6012P 上验证连接、身份读取、状态读取与断开；尚未完成所有功能（保护触发、充电截止、长时间带载、固件差异等）的完整硬件验证。

## 范围与限制

- 未实现：固件刷写、开机 Logo 烧录、**ESP-Touch WiFi 配网**（首次配网仍用原厂工具/设备流程）、RS485 多机扫描、厂家校准、在线升级。
- WiFi 控制只支持已完成配网的原厂模块，一次一个连接；本版本仅在本地回环模拟模块上验证，**尚未在真实 WiFi 模块/电源 WiFi 模式上验证**。需要用户切换设备通讯接口为 WiFi、重启并允许 Windows 防火墙 8080 入站后再测试。协议为局域网明文，无认证/加密，禁止暴露到公网。
- 电池部分的 1.3 “充电观察”和 1.4 “电池体检”都是行为筛查，不是内阻仪、容量测试或 SoH 诊断，也不输出健康度百分比；无法替代受控容量测试、电子负载和硬件保护。快升压与掉电快需要 ≥2 次同档案历史基线，且需起始电压/温度/充电电流相近。真实电池上的“输出关闭后电池遥测是否持续刷新”尚未验证；无法取得静置数据时会明确提示，不当作正常。
- 软件护栏是尽力而为：USB 已物理断开时无法送达关闭命令，只能明确提示用户手动检查。
- 1 Hz 遥测不支持毫秒级瞬态、纹波、冲击电流分析；自动规则阈值是透明、保守的工程启发式，不是标准认证结论。
- 分析不会自动执行任何动作；当前不包含云同步、多用户协同、AI 服务调用。
- 非 RD6012P 型号保留产品规格与协议分支，但主要验证集中在 RD6012P；实体硬件的全功能验证仍有限。
- 单一浅色主题。
- 虽然项目是独立重写，但没有采用隔离净室流程；商业再分发前请确认原软件许可和当地法律。

## 参与贡献

欢迎提交 Issue 和 Pull Request。开始前请阅读：

- [CONTRIBUTING.md](CONTRIBUTING.md)：开发环境、构建/测试命令、架构约定与 PR 检查清单；
- [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md)：社区行为准则；
- [SECURITY.md](SECURITY.md)：如何私下报告安全或安全护栏相关问题；
- [docs/OPEN_SOURCE_CHECKLIST.md](docs/OPEN_SOURCE_CHECKLIST.md)：维护者首次上架、仓库设置与 tag 发布清单。

提交内容不要包含真实的设备序列号、API Key、`.env`、本地路径，也不要提交目标软件二进制或反编译资源。核心逻辑的变更请附带测试；界面变更请附上截图（可选）并更新受影响文档。

## 变更记录与第三方组件

- [CHANGELOG.md](CHANGELOG.md)：1.0 → 1.4 的功能与修复记录；
- [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)：.NET、SQLite、xUnit 等依赖的许可说明。

## 许可

本项目源码采用 [MIT License](LICENSE)。发布包内 .NET Runtime、Microsoft.Data.Sqlite / SQLite 与第三方组件遵循其各自许可。
