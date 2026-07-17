$ErrorActionPreference = "Stop"
$pluginRoot = Split-Path -Parent $PSScriptRoot
$workspaceRoot = Split-Path -Parent $pluginRoot
$dotnet = Join-Path $workspaceRoot ".dotnet\dotnet.exe"
if (-not (Test-Path -LiteralPath $dotnet)) { $dotnet = "dotnet" }
$env:DOTNET_CLI_HOME = Join-Path $workspaceRoot ".dotnet_home"
$env:NUGET_PACKAGES = Join-Path $workspaceRoot ".nuget\packages"
$env:APPDATA = Join-Path $workspaceRoot ".appdata"
$env:CODEX_USAGE_DATA_DIR = Join-Path $workspaceRoot ".test-data\codex-usage-monitor"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
& $dotnet run --project (Join-Path $pluginRoot "src\CodexUsageMonitor") --no-restore -- --self-test
if ($LASTEXITCODE -ne 0) {
    throw "Self-tests failed with exit code $LASTEXITCODE."
}
