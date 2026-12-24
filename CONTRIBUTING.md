# 参与贡献

感谢你愿意改进 DC Power Controller。本项目主要面向 Windows 上的 RD6012P 独立控制客户端；代码和文档以中文为主，英文 Issue / PR 也欢迎。

## 开发环境

- Windows 10/11 x64
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
- 无需实际电源即可开发：内置 RD6012P 模拟器覆盖大多数协议与 UI 流程

```powershell
dotnet restore .\DC-PowerController.sln
dotnet build .\DC-PowerController.sln -c Release
dotnet test .\tests\Riden.Core.Tests\Riden.Core.Tests.csproj -c Release
dotnet run --project .\src\Riden.Desktop\Riden.Desktop.csproj
```

发布自包含单文件：

```powershell
dotnet publish .\src\Riden.Desktop\Riden.Desktop.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false `
  -o .\artifacts\win-x64
```

## 架构约定

- `src/Riden.Core` 不依赖 WPF：协议、模拟器、程序运行器、安全、配置库、会话、分析、电池体检都在 Core，可单独测试。
- `src/Riden.Desktop` 只通过 `MainViewModel` 的部分类（`LibraryAndSessions` / `Analytics` / `Battery`）调用 Core。
- 安全策略（`SafetyGuard`、看门狗、输出预检）必须是确定性的，并且与分析层隔离；不要让统计规则或未来 AI 功能直接控制电源。
- 所有写设备的操作只能在明确的用户动作下进行；分析/体检只读。
- 新功能尽量保持只读/向后兼容：SQLite 新列使用迁移补列，旧字段和旧 CSV 列顺序不要随意破坏。
- 用户可见文字以中文为主；代码标识符和公共 API 使用英文。

## 修改前

- 对较大的功能或安全行为改动，先开一个 Issue 描述使用场景、数据口径和失败边界。
- UI 改动请尽量附上截图；项目的历史截图由被忽略的本地离屏 WPF harness 生成，该 harness 不随仓库分发。评审时可以直接运行应用或提供说明。
- 改动数据格式时，请同步更新 `README.md`、`docs/`、SQLite 迁移逻辑与迁移测试。

## PR 检查清单

- [ ] `dotnet test` 全部通过；核心行为变更有相应的单元测试
- [ ] `dotnet build -c Release` 通过 WPF 编译
- [ ] 未改变安全护栏的确定性；新增自动动作有明确确认/失败路径
- [ ] 不提交构建产物、`analysis/`、`.tools/`、`.env`、真实设备序列号、本地绝对路径
- [ ] 不提交原厂软件二进制、反编译源码、提取的图片/字体或其它第三方专有资源
- [ ] 数值/阈值/公式改动同步到 `docs/`
- [ ] PR 描述说明用户可见变化、测试方式和硬件验证边界

## 真机测试

只在明确授权、低能量和有人看管的条件下做硬件测试：

- 不要用真实锂电池做无人值守、反复过充过放或破坏性测试；优先使用电子负载或带保护的测试电源。
- 不要依赖软件护栏作为唯一保护；确认硬件 OVP/OCP/OTP 与外部保护有效。
- Issue/PR 里不要贴真实设备序列号、个人路径或完整串口日志中的敏感信息。

## 行为准则与安全

参与本项目即表示你同意遵守 [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md)。涉及软件安全、凭据或安全护栏绕过的问题，请按 [SECURITY.md](SECURITY.md) 私密报告，不要先开公开 Issue。

## 许可

提交贡献即表示你同意以 [MIT License](LICENSE) 授权你的贡献，并确认你有权提交相关代码与素材。
