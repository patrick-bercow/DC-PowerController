## 变更内容

-

## 为什么

解决了什么问题或 Issue：

## 验证方式

- [ ] `dotnet test .\tests\Riden.Core.Tests\Riden.Core.Tests.csproj -c Release` 通过
- [ ] `dotnet build .\DC-PowerController.sln -c Release` 通过
- [ ] 涉及 UI 时附上截图或说明手动验证步骤
- [ ] 涉及协议/硬件控制时说明测试硬件、设定值、安全措施与验证边界

## 检查清单

- [ ] 保持安全护栏的确定性；没有让分析/统计/未来 AI 直接控制输出
- [ ] 数据格式变化包含 SQLite 迁移与测试，并更新文档
- [ ] 没有提交构建产物、`.env`、API Key、真实序列号、个人路径、原厂二进制或反编译资料
- [ ] 已更新受影响的 README / docs / CHANGELOG

## 风险与边界

（可选：未覆盖的硬件、已知限制、需要后续处理的事项）
