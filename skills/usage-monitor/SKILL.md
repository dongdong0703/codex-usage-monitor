---
name: usage-monitor
description: Inspect local Codex quota snapshots, project token totals, model-call activity, diagnostics, exports, and the Windows dashboard using the bundled usage-monitor MCP tools.
---

# Codex Usage Monitor

Use the bundled `usage-monitor` MCP tools for every request about Codex usage. Do not read
`auth.json`, prompts, assistant messages, or command output. The plugin is deliberately local-only.

## Routing

- Current status or remaining quota: call `usage_overview`.
- Project comparison or trends: call `project_usage`.
- Per-call Token activity: call `token_activity`.
- Native Windows dashboard: call `open_dashboard`; it opens the WPF desktop window, not a browser.
- First-time tray/autostart setup: call `configure_monitor` only after the user explicitly asks.
- CSV/JSON output: call `export_usage`.
- Missing or stale data: call `diagnose` and explain the reported freshness state.

## Reporting rules

- Say “最近本地快照” rather than “实时账户余额”.
- Never convert a percentage into an invented absolute Token allowance.
- Cached input is a subset of input; reasoning is a subset of output. Do not add either twice.
- Preserve the data freshness warning returned by the tool.
- Prefer compact Chinese tables and format large numbers with thousands separators.
