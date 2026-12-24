# 第三方组件与许可

DC Power Controller 自身的源代码与文档采用 [MIT License](LICENSE)。下面的组件由各自的版权人提供，并遵循各自许可证；它们不是本项目重新授权的对象。

## 运行时与发布包内依赖

| 组件 | 版本 | 许可 | 项目/说明 |
| --- | --- | --- | --- |
| .NET 8 Runtime（Windows x64） | 8.0.x | MIT | <https://github.com/dotnet/runtime>；自包含发布时随包分发 |
| Microsoft.Data.Sqlite | 8.0.0 | MIT | <https://github.com/dotnet/efcore> |
| SQLite（通过 SQLitePCLRaw bundle） | 随 Microsoft.Data.Sqlite | Public Domain（SQLite）；SQLitePCLRaw 为 Apache-2.0 | <https://www.sqlite.org/copyright.html>、<https://github.com/ericsink/SQLitePCL.raw> |
| System.IO.Ports | 8.0.0 | MIT | <https://github.com/dotnet/runtime> |

发布自包含单文件时，仓库不提交运行时二进制；GitHub Releases 的发布包按上述组件的原始许可分发。具体版权与完整许可文本请以 NuGet 包和 .NET Runtime 内的 `LICENSE`/`THIRD-PARTY-NOTICES` 文件为准。

## 仅测试时使用的依赖

| 组件 | 许可 | 说明 |
| --- | --- | --- |
| Microsoft.NET.Test.Sdk | MIT | 测试宿主 |
| xunit、xunit.runner.visualstudio | Apache-2.0 | <https://github.com/xunit/xunit> |
| coverlet.collector | MIT | 覆盖率收集 |

## 说明

- 本项目的界面控件、图表、图标与截图均来自本仓库自行实现或自绘素材（模拟器截图），未复用原厂软件的图片、字体或代码。
- 本项目为独立重写实现，与 RIDEN / 睿登科技无隶属、授权或背书关系。
- 本文件是便利说明，不是法律意见。若你是版权人并认为某项素材的使用需要调整，请通过仓库 Issue 联系维护者。
