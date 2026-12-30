# GitHub 首次发布清单（维护者）

本仓库已准备好本地 git 元数据与首个提交，但**不会自动推送到 GitHub**。首次发布按下面步骤确认。

## 1. 发布前核对

```powershell
git status --short
git log --oneline -1
git check-ignore .env analysis .tools artifacts
```

- 确认 `.env`、`analysis/`、`.tools/`、`artifacts/`、`bin/`、`obj/` 没有出现在 `git status` 待提交列表中。
- 本仓库的 `.gitignore` 已排除上述目录；`.env.example` 只是没有值的模板。
- 不要用 `git add -f` 把分析产物、原厂程序、反编译资料或本机编译的 exe 加进来。
- 提交历史中的作者邮箱使用 GitHub noreply 地址；如果重新做首个提交，请先确认本地 `git config user.name/user.email`。

## 2. 创建仓库并推送

在 GitHub 网页或 GitHub CLI 创建空仓库（建议名称 `DC-PowerController`，**不要**勾选自动生成 README / .gitignore / License）：

```powershell
git init -b main                 # 如果本仓库还没有初始化
git remote add origin git@github.com:<your-account>/DC-PowerController.git
git push -u origin main
```

本工作副本已经执行过 `git init`、远端尚未添加；可用 `gh` 已登录的账号创建仓库：

```powershell
gh repo create patrick-bercow/DC-PowerController --public --source . --remote origin --push
```

执行前请确认这个 GitHub 账号、仓库名与可见性。若不希望公开源代码，选 `--private`。

## 3. 仓库设置（推荐）

1. **Actions**：确认 `CI` 在首次 push 后运行；保护 `main` 分支并要求 `Build & test (Windows x64)` / `Self-contained publish` 通过。
2. **Private vulnerability reporting**：Settings → Security → 开启私密漏洞报告（[SECURITY.md](../SECURITY.md) 依赖它）。
3. **Issues / Discussions**：启用 Issues；需要社区问答时开启 Discussions。
4. **Dependabot alerts / security updates**：开启依赖安全更新（`.github/dependabot.yml` 已配置每周检查）。
5. **GitHub Actions 权限**：Settings → Actions → General 选择可读写仓库内容（Release workflow 需要 `contents: write`；工作流本身也已声明）。
6. **About**：填写项目简介、Topics（`rd6012p`、`power-supply`、`wpf`、`dotnet`、`battery-health`、`test-automation`）。
7. 如果以后把仓库地址写进 `README` badges/`RepositoryUrl`：使用实际 URL，不要提前提交不存在的链接。

## 4. 发布第一个版本

版本号位于 `src/Riden.Desktop/Riden.Desktop.csproj` 的 `Version` / `FileVersion`（当前 1.5.0）。`CHANGELOG.md` 已写明 1.5.0。

```powershell
git tag -a v1.5.0 -m "DC Power Controller 1.5.0"
git push origin v1.5.0
```

推送 tag 后，`.github/workflows/release.yml` 会：

- 运行核心测试；
- 发布 Windows x64 自包含单文件；
- 生成 `SHA256SUMS.txt` 与 zip；
- 创建 GitHub Release 并附加 `DC-PowerController.exe`、`SHA256SUMS.txt`、`DC-PowerController-v1.5.0-win-x64.zip`。

发布后从 Release 下载 zip，核对 `SHA256SUMS.txt`，在干净的 Windows 用户目录启动一次，确认版本与窗口正常。

## 5. 已知需要真机确认的边界

- 已用真实 RD6012P（固件 V1.55）验证连接、身份和只读状态；没有在真机上完成受控充电、保护触发、电池静置遥测等全功能验证。
- WiFi 模块的 TCP 8080 控制、一次点击等待、握手自动重试和断线自动重连已用本地回环模块与真实 ViewModel/WPF 离屏 harness 验证；**尚未在真实 WiFi 模块/电源 WiFi 模式下验证**。需要真实设备切到 WiFi 接口、Server IP 指向本机、允许防火墙 8080 入站后再确认。
- 电池体检对“输出关闭后电池遥测是否持续刷新”依赖固件；无数据时会提示不足，不应当作为健康结论。
- 不要将软件护栏、分析或电池体检宣传为经过认证的安全仪表或医疗/实验室计量仪器。
