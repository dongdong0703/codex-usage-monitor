param([string]$Configuration = "Release")

$ErrorActionPreference = "Stop"
$pluginRoot = Split-Path -Parent $PSScriptRoot
$workspaceRoot = Split-Path -Parent $pluginRoot
$dotnet = Join-Path $workspaceRoot ".dotnet\dotnet.exe"
$project = Join-Path $pluginRoot "src\CodexUsageMonitor\CodexUsageMonitor.csproj"
$publish = Join-Path $pluginRoot "artifacts\publish"
$target = Join-Path $pluginRoot "bin\win-x64"
if (-not (Test-Path -LiteralPath $dotnet)) { $dotnet = "dotnet" }
$env:DOTNET_CLI_HOME = Join-Path $workspaceRoot ".dotnet_home"
$env:NUGET_PACKAGES = Join-Path $workspaceRoot ".nuget\packages"
$env:APPDATA = Join-Path $workspaceRoot ".appdata"
$env:CODEX_USAGE_DATA_DIR = Join-Path $workspaceRoot ".test-data\codex-usage-monitor"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
New-Item -ItemType Directory -Force -Path $env:APPDATA | Out-Null

function Invoke-DotNetCommand {
    param([string[]]$CommandArguments)

    & $dotnet @CommandArguments
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet $($CommandArguments -join ' ') failed with exit code $LASTEXITCODE."
    }
}

Invoke-DotNetCommand @("restore", $project, "--configfile", (Join-Path $pluginRoot "NuGet.Config"))
try {
    Invoke-DotNetCommand @("run", "--project", $project, "-c", $Configuration, "--", "--self-test")
}
finally {
    Remove-Item Env:CODEX_USAGE_DATA_DIR -ErrorAction SilentlyContinue
}
Invoke-DotNetCommand @("publish", $project, "-c", $Configuration, "-r", "win-x64", "--self-contained", "true", "-o", $publish, "-p:UseSharedCompilation=false", "-warnaserror")
New-Item -ItemType Directory -Force -Path $target | Out-Null
Copy-Item -LiteralPath (Join-Path $publish "codex-usage-monitor.exe") -Destination (Join-Path $target "codex-usage-monitor.exe") -Force
Write-Output (Join-Path $target "codex-usage-monitor.exe")
