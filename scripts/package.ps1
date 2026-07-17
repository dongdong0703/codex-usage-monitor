[CmdletBinding()]
param([string]$Configuration = "Release")

$ErrorActionPreference = "Stop"
$pluginRoot = Split-Path -Parent $PSScriptRoot
$source = Join-Path $pluginRoot "bin\win-x64\codex-usage-monitor.exe"
$releaseDirectory = Join-Path $pluginRoot "release"
$releaseExecutable = Join-Path $releaseDirectory "CodexUsageMonitor.exe"
$checksumPath = Join-Path $releaseDirectory "CodexUsageMonitor.exe.sha256"

& (Join-Path $PSScriptRoot "build.ps1") -Configuration $Configuration
& (Join-Path $PSScriptRoot "validate-plugin.ps1") -ExecutablePath $source

New-Item -ItemType Directory -Force -Path $releaseDirectory | Out-Null
Copy-Item -LiteralPath $source -Destination $releaseExecutable -Force
$hash = (Get-FileHash -LiteralPath $releaseExecutable -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -LiteralPath $checksumPath -Value "$hash  CodexUsageMonitor.exe" -Encoding ascii

Write-Output "Package: $releaseExecutable"
Write-Output "SHA-256: $hash"
Write-Output "Checksum: $checksumPath"
