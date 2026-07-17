# Codex Usage Monitor

[![CI](https://github.com/dongdong0703/codex-usage-monitor/actions/workflows/ci.yml/badge.svg)](https://github.com/dongdong0703/codex-usage-monitor/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/dongdong0703/codex-usage-monitor?display_name=tag)](https://github.com/dongdong0703/codex-usage-monitor/releases/latest)
[![License](https://img.shields.io/github/license/dongdong0703/codex-usage-monitor)](LICENSE)

面向 Windows 10/11 x64 的原生 Codex 用量监控应用与个人插件。双击 EXE 会直接打开 WPF 桌面窗口，同时保留 Windows 托盘、Codex MCP 查询、提醒和导出功能；不会打开浏览器或监听 HTTP 端口。

![Codex 用量监控原生桌面版](docs/images/native-dashboard-v030.png)

## 下载与运行

1. 从[最新 Release](https://github.com/dongdong0703/codex-usage-monitor/releases/latest) 下载 `CodexUsageMonitor.exe` 和 `CodexUsageMonitor.exe.sha256`。
2. 在 PowerShell 中校验文件：

   ```powershell
   Get-FileHash .\CodexUsageMonitor.exe -Algorithm SHA256
   ```

3. 双击 EXE。它是自包含的 Windows x64 单文件程序，不要求预装 .NET。

Windows 可能会因为当前版本未做商业代码签名而显示 SmartScreen 提示。请只从本仓库 Release 下载，并核对 SHA-256。

## 文档

- [中文使用手册](docs/使用手册.md)：运行、安装、窗口操作、Codex 查询、托盘、导出、诊断与卸载。
- [原生界面说明](docs/界面说明.md)：配额环、统计卡、热力图、趋势、项目、Token 活动和设置页。
- [架构与数据边界](docs/架构.md)：扫描、索引、桌面宿主、MCP 和隐私设计。
- [更新记录](CHANGELOG.md)：版本功能与兼容性变化。

## 主要功能

- 最近本地配额快照：主/次窗口、剩余百分比、重置时间和新鲜度。
- 今日、7 天、30 天和全部时间的 Token、调用、线程、项目及缓存命中率。
- 项目排行、半年活动热力图、每日趋势和分页 Token 活动。
- 项目、时间、模型、来源筛选，以及 CSV/JSON 导出。
- 可调强度的原生半透明玻璃主题、深色切换、紧凑自适应布局、窗口位置记忆、托盘提醒和开机启动。
- 热力图和趋势点支持悬停、键盘选择与点击钻取；统计卡、配额环、缓存卡和项目行也可交互。
- Codex MCP 工具仍可直接查询数据或打开原生窗口。

## 隐私边界

程序只读取本地 Codex 会话中的 Token 元数据和只读状态数据库，不读取 `auth.json`、提示词、回复正文或命令输出，不访问账户接口，也不上传数据。原生版不包含 WebView、网页服务器或 TCP 监听。

“剩余用量”是最近一次本地配额快照，不等于实时账户余额。超过快照记录的重置时间后会显示“未知”，不会推测为 100%。

## Codex 插件开发安装

仓库本身符合 Codex 插件目录结构：

- `.codex-plugin/plugin.json`：插件清单。
- `.mcp.json`：本地 MCP Server 启动配置。
- `skills/usage-monitor/SKILL.md`：Codex 中的查询路由和统计口径。
- `bin/win-x64/codex-usage-monitor.exe`：本地构建后由 MCP 调用的可执行文件；该二进制不提交到 Git。

开发者先运行 `scripts/build.ps1`，再将仓库目录加入自己的个人插件 marketplace。普通用户只需要下载 Release 中的 EXE；不启用 Codex 插件也可独立使用桌面应用。

## 开发与验证

```powershell
dotnet restore .\src\CodexUsageMonitor\CodexUsageMonitor.csproj --configfile .\NuGet.Config
.\scripts\test.ps1
.\scripts\build.ps1
.\scripts\validate-plugin.ps1 -ExecutablePath .\bin\win-x64\codex-usage-monitor.exe
.\scripts\package.ps1
```

开发环境需要 .NET 8 SDK。`package.ps1` 会运行自测并生成 `release/CodexUsageMonitor.exe` 与 SHA-256 文件。GitHub Actions 会在每次提交和拉取请求中复现相同的 Windows 构建，`v*` Tag 会自动创建 GitHub Release。

本地数据源默认为 `%USERPROFILE%\.codex`，程序数据位于 `%LOCALAPPDATA%\CodexUsageMonitor`。

## 支持范围

- 支持：Windows 10/11 x64，Codex Desktop、CLI、IDE 和本机子代理会话。
- 不支持：ARM64、macOS、Linux、API 组织费用、云端多设备实时余额。
- 本地 Codex 存储格式并非稳定公共接口；解析器会容错并显示诊断，但未来格式变化仍可能需要适配。

## 参与项目

问题反馈与改进建议请使用 GitHub Issues。提交代码前请阅读 [CONTRIBUTING.md](CONTRIBUTING.md) 和 [SECURITY.md](SECURITY.md)。项目采用 [MIT License](LICENSE)。
