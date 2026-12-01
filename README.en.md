<img src="assets/icon-256.png" alt="" width="72" align="left">

# TrayQuota

[繁體中文](README.md) · **English**

Track your AI coding plans from the Windows notification area.

See how much of each AI plan you've used: session and weekly limits, credits, and balances, all in one panel. The limit closest to running out sits right on the tray icon.

> An unofficial Windows port of [OpenUsage](https://github.com/robinebers/openusage) (macOS). Not affiliated with or endorsed by its author. The interface is in Traditional Chinese.

## Installation

1. Download `TrayQuota-win-x64.zip` from [Releases](../../releases/latest).
2. Unzip it anywhere, for example `%LOCALAPPDATA%\Programs\TrayQuota`.
3. Run `TrayQuota.exe`. Its icon appears in the notification area; drag it out of the **^** overflow to keep it visible.

The executable isn't code-signed, so SmartScreen may stop it the first time: click **More info → Run anyway**.
Requires Windows 10 or 11 (x64). No .NET install needed.

To build it yourself (`git clone`, then compile with the .NET 8 SDK), see [docs/BUILD.md](docs/BUILD.md).

Upgrading from the earlier OpenUsage for Windows build: quit it first, then start TrayQuota. Accounts and settings move over from `%APPDATA%\OpenUsage` automatically.

## Supported providers

Claude, ChatGPT / Codex, Cursor, Amp, Antigravity, GitHub Copilot (including organization billing and GHE.com), Devin, Grok, Muse, Ollama, OpenCode, OpenRouter, and Z.ai.

Add accounts from the panel's Accounts screen: browser sign-in, device code, or a pasted API key. You can add several accounts per provider. TrayQuota never reads other tools' credentials, files, or logs.

## Features

- **Tray icon.** The most urgent limit's percent left, orange or red past your thresholds; hover for a summary.
- **Priority.** What's running low, what's used up, what resets soon with plenty left, and which accounts need you.
- **All Usage.** Every account and limit, with reset countdowns and whether your pace will run you out.
- **Your layout.** Pin the metrics you care about, hide the rest, reorder accounts.
- **Notifications.** A heads-up before a limit runs out, or before a weekly limit resets mostly unused.
- **Global shortcut.** `Ctrl+Alt+U` by default.
- **Draggable panel.** Drag it by its top bar; it reopens where you left it.
- **Launch at login**, **light / dark / system theme**, **12 / 24-hour clock**.
- **Privacy mode.** Keeps the panel out of screenshots, recordings, and screen shares.
- **Proxy.** SOCKS5, HTTP, or HTTPS proxy.
- **Command line.** `trayquota` prints your latest usage as JSON for scripts and agents.
- **Lightweight.** A few MB of memory while the panel is closed.

Keyboard: `Ctrl+Alt+U` toggle, `Ctrl+R` refresh, `Ctrl+,` settings, `Esc` back / close, `Ctrl+Q` quit.

## Data and privacy

Everything stays in `%APPDATA%\TrayQuota`. Tokens and keys are encrypted with Windows DPAPI for your user account. Snapshots hold usage numbers only, and the log never contains tokens or response bodies. TrayQuota only talks to the providers you add and collects no analytics.

Antigravity sign-in uses the Google OAuth client ID and secret that the Antigravity app itself ships with (Google does not treat an installed app's secret as confidential). They identify that app only and grant nothing without your own consent on Google's page.

## License

[MIT](LICENSE). Original macOS app © Robin Ebers. The OpenUsage name and logo belong to its author.

<details><summary><strong>Build from source</strong></summary>

See [docs/BUILD.md](docs/BUILD.md).

</details>
