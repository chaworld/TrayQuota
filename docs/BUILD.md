# Build from source

Requires Git and the .NET 8 SDK on Windows.

```powershell
git clone https://github.com/chaworld/TrayQuota.git
cd TrayQuota
dotnet build TrayQuota.sln -c Release
dotnet test
.\publish.ps1
```

`publish.ps1` produces a self-contained single-file build in `dist\TrayQuota\`:

| Path | What |
|---|---|
| `TrayQuota.exe` | Tray app |
| `cli\trayquota.exe` | Command-line tool |

`.\publish.ps1 -FrameworkDependent` makes a much smaller build that needs the .NET 8 Desktop Runtime.

## Demo mode

```powershell
.\dist\TrayQuota\TrayQuota.exe --demo
```

Fake accounts in `%TEMP%\trayquota-demo`, no network calls. It runs beside a normal instance.

| Flag | Effect |
|---|---|
| `--stay` | Keep the panel open when it loses focus |
| `--tab=all` | Open on All Usage |
| `--screen=accounts` / `--screen=settings` | Open on that screen |
| `--theme=light` / `--theme=dark` | Force a theme (demo only) |
| `--show` | Open the panel at start (normal mode) |

## Layout

| Project | What |
|---|---|
| `src/TrayQuota.Core` | Providers, refresh engine, storage, dashboard logic, zh-TW display strings. No UI. |
| `src/TrayQuota.App` | WPF panel, tray icon, hotkey, notifications |
| `src/TrayQuota.Cli` | `trayquota` command |
| `tests/TrayQuota.Core.Tests` | xUnit tests for Core |

Core keeps metric names and messages in English because they are data (snapshot keys, CLI JSON). The app
translates them when it shows them (`Localization/Zh*.cs`).

## Memory

The app renders in software and drops the panel's visuals plus trims its working set once the panel has been
hidden for two seconds: about 35 MB private working set with the panel open and a few MB while it sits in the
tray.
