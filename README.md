# OpenUsage for Windows

A Windows port of [OpenUsage](https://github.com/robinebers/openusage). It lives in the notification area (system tray) and shows how much of your AI coding plans you have left.

Built with .NET 8, WPF, and a WinForms `NotifyIcon`.

## Providers

Claude, ChatGPT/Codex, Cursor, Amp, Antigravity, GitHub Copilot (personal and organization billing), Devin, Grok, Muse, Ollama, OpenCode, OpenRouter, Z.ai.

## Features

- **Tray icon**: shows the most urgent limit's remaining percentage, colored by your Warning/Critical thresholds. As upstream, the percentage only appears while something is Running Out unless Settings → Display → *Always Show in Tray* is on. The tooltip lists the top N items. Left-click toggles the panel; right-click opens Open / Refresh / Settings / Quit.
- **Panel**:
  - *Priority* (Pinned, Running Out, Use It or Lose It, All Clear, Needs Attention, Used Up).
  - *All Usage*: provider → account → metric rows, with pace marks and used/left plus countdown/absolute toggles.
  - *Accounts*: add, rename, reorder, hide/pin metrics, Sign In Again / Replace Key, remove.
  - *Settings*.
- **Refresh engine**: same semantics as upstream (5-minute cache, exponential back-off on refusals, Retry-After for rate limits, offline retries, 120 s deadline).
- **Notifications**: Warning, Critical, Burning Fast, Use It or Lose It. Shown as Windows tray balloons.
- **Global shortcut**: default `Ctrl+Alt+U`.
- **Launch at login**: HKCU `Run` key.
- **Privacy mode**: hides the panel from screen capture.
- **Proxy support**.
- **CLI** `openusage`: prints the last fetched usage as `openusage.limits.v2` JSON.

## Build

```powershell
dotnet build OpenUsage.sln -c Release
```

```powershell
dotnet test
```

```powershell
.\publish.ps1
```

`publish.ps1` produces a self-contained single-file build in `dist\OpenUsage\`:

| Path | What |
|---|---|
| `OpenUsage.exe` | Tray app |
| `cli\openusage.exe` | CLI (Settings → Advanced → *Install CLI* adds this folder to your user PATH) |

Use `.\publish.ps1 -FrameworkDependent` for a much smaller build that requires the .NET 8 Desktop Runtime.

## Demo

```powershell
.\dist\OpenUsage\OpenUsage.exe --demo
```

Demo mode uses fake accounts in `%TEMP%\openusage-demo` and makes no network calls. Other flags:

| Flag | Effect |
|---|---|
| `--stay` | Keep the panel open when it loses focus |
| `--tab=all` | Open on *All Usage* |
| `--screen=accounts` or `--screen=settings` | Open on that screen |
| `--show` | Open the panel at start |

## CLI

```text
openusage [provider|accountId]   print usage JSON (all accounts, or one provider / account)
openusage -h | -v                help / version
```

The CLI never refreshes or signs in; it reads what the app last fetched.

| Exit code | Meaning |
|---|---|
| 0 | OK |
| 2 | Bad argument or unknown provider |
| 4 | Nothing fetched yet (an empty envelope is still printed) |

## Data and security

Data lives in `%APPDATA%\OpenUsage`; override it with `OPENUSAGE_HOME`:

| Path | Contents |
|---|---|
| `accounts.json` | Account list |
| `snapshots.json` | Usage numbers only, no tokens |
| `layout.json`, `settings.json`, `claude-ratelimits.json` | App state |
| `credentials\*.bin` | Tokens/keys encrypted with DPAPI (CurrentUser) |
| `logs\openusage.log` | Log; never contains tokens or response bodies |

OpenUsage for Windows never reads other tools' credential files. Every account is signed in through OpenUsage itself: OAuth in the browser, device code, or a pasted API key.

## Differences from the macOS app

- Tray icon and Windows balloon notifications replace the menu bar extra and macOS notifications.
- DPAPI replaces the Keychain.
- The HKCU Run key replaces Login Items.
- Global shortcut uses `RegisterHotKey`.
- Enterprise "Spend" line titles (Claude and Cursor enterprise plans) use the generic metric names.
- No auto-update; download a new build to upgrade.
