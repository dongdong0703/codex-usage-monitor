# 参与贡献

感谢你帮助改进 Codex Usage Monitor。提交问题或代码时，请勿附带真实会话日志、认证文件、提示词或回复正文。

## 开发环境

- Windows 10/11 x64。
- .NET 8 SDK（`global.json` 允许使用最新的 8.0 feature band）。
- PowerShell 7 或 Windows PowerShell 5.1。

## 本地验证

```powershell
git clone <your-fork-url>
Set-Location .\codex-usage-monitor
dotnet restore .\src\CodexUsageMonitor\CodexUsageMonitor.csproj --configfile .\NuGet.Config
.\scripts\test.ps1
.\scripts\build.ps1
.\scripts\validate-plugin.ps1 -ExecutablePath .\bin\win-x64\codex-usage-monitor.exe
```

自测使用临时脱敏夹具，不需要也不应读取贡献者真实的 Codex 会话。界面改动还应手动验证 100%、125%、150% 和 200% DPI、浅色/深色主题以及关闭到托盘。

## 提交规范

- 每个拉取请求只解决一个明确问题。
- 新增解析逻辑时，同时补充脱敏夹具或 `SelfTests.cs` 覆盖。
- 不引入 WebView、HTTP Server、遥测或认证文件读取。
- 不把 `bin/`、`artifacts/`、`release/*.exe`、真实 JSONL、SQLite 索引或导出文件提交到 Git。
- 用户可见变更应更新 README、使用手册或 CHANGELOG。

## Pull Request 清单

- [ ] `scripts/test.ps1` 通过。
- [ ] Release 自包含发布通过且无编译警告。
- [ ] `scripts/validate-plugin.ps1` 通过。
- [ ] 没有提示词、回复正文、访问令牌、本机路径或个人数据。
- [ ] 没有创建 HTTP/TCP 监听。
