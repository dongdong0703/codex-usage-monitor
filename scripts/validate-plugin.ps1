[CmdletBinding()]
param(
    [string]$ExecutablePath
)

$ErrorActionPreference = "Stop"
$pluginRoot = Split-Path -Parent $PSScriptRoot
$manifestPath = Join-Path $pluginRoot ".codex-plugin\plugin.json"
$mcpPath = Join-Path $pluginRoot ".mcp.json"
$errors = [System.Collections.Generic.List[string]]::new()

function Assert-Condition {
    param([bool]$Condition, [string]$Message)
    if (-not $Condition) { $errors.Add($Message) }
}

Assert-Condition (Test-Path -LiteralPath $manifestPath -PathType Leaf) "缺少 .codex-plugin/plugin.json"
Assert-Condition (Test-Path -LiteralPath $mcpPath -PathType Leaf) "缺少 .mcp.json"

if ($errors.Count -eq 0) {
    try { $manifest = Get-Content -Raw -LiteralPath $manifestPath | ConvertFrom-Json }
    catch { $errors.Add("plugin.json 不是有效 JSON：$($_.Exception.Message)") }

    try { $mcp = Get-Content -Raw -LiteralPath $mcpPath | ConvertFrom-Json }
    catch { $errors.Add(".mcp.json 不是有效 JSON：$($_.Exception.Message)") }
}

if ($null -ne $manifest) {
    Assert-Condition ($manifest.name -match '^[a-z0-9]+(?:-[a-z0-9]+)*$') "插件 name 必须是 kebab-case"
    Assert-Condition ($manifest.name -eq (Split-Path -Leaf $pluginRoot)) "插件 name 必须与目录名一致"
    Assert-Condition ($manifest.version -match '^\d+\.\d+\.\d+$') "插件 version 必须是 SemVer"
    Assert-Condition (-not [string]::IsNullOrWhiteSpace($manifest.description)) "缺少 description"
    Assert-Condition (-not [string]::IsNullOrWhiteSpace($manifest.interface.displayName)) "缺少 interface.displayName"
    Assert-Condition ($manifest.interface.defaultPrompt.Count -ge 1) "至少需要一个 defaultPrompt"

    $skillDirectory = Join-Path $pluginRoot ([string]$manifest.skills)
    Assert-Condition (Test-Path -LiteralPath $skillDirectory -PathType Container) "skills 目录不存在：$($manifest.skills)"
    if (Test-Path -LiteralPath $skillDirectory -PathType Container) {
        Assert-Condition (@(Get-ChildItem -LiteralPath $skillDirectory -Filter SKILL.md -Recurse -File).Count -ge 1) "skills 目录中没有 SKILL.md"
    }
}

if ($null -ne $mcp) {
    $server = $mcp.mcpServers.'usage-monitor'
    Assert-Condition ($null -ne $server) "缺少 usage-monitor MCP Server"
    if ($null -ne $server) {
        Assert-Condition (-not [string]::IsNullOrWhiteSpace($server.command)) "MCP Server 缺少 command"
        Assert-Condition (@($server.args) -contains '--mcp') "MCP Server 必须使用 --mcp 模式"
    }
}

if (-not [string]::IsNullOrWhiteSpace($ExecutablePath)) {
    $resolvedExecutable = if ([System.IO.Path]::IsPathRooted($ExecutablePath)) {
        $ExecutablePath
    } else {
        Join-Path $pluginRoot $ExecutablePath
    }
    Assert-Condition (Test-Path -LiteralPath $resolvedExecutable -PathType Leaf) "可执行文件不存在：$resolvedExecutable"
    if (Test-Path -LiteralPath $resolvedExecutable -PathType Leaf) {
        Assert-Condition ((Get-Item -LiteralPath $resolvedExecutable).Length -gt 1MB) "可执行文件大小异常"
    }
}

if ($errors.Count -gt 0) {
    $errors | ForEach-Object { Write-Error $_ }
    exit 1
}

Write-Output "Plugin validation passed: $($manifest.name) $($manifest.version)"
