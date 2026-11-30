# Build from source

Requires the .NET 8 SDK on Windows.

```powershell
dotnet build OpenUsage.sln -c Release
dotnet test
.\publish.ps1
```

`publish.ps1` produces a self-contained single-file build in `dist\OpenUsage\`:

| Path | What |
|---|---|
| `OpenUsage.exe` | Tray app |
| `cli\openusage.exe` | Command-line tool |

`.\publish.ps1 -FrameworkDependent` makes a much smaller build that needs the .NET 8 Desktop Runtime.

## Demo mode

```powershell
.\dist\OpenUsage\OpenUsage.exe --demo
```

Fake accounts in `%TEMP%\openusage-demo`, no network calls. It runs beside a normal instance.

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
| `src/OpenUsage.Core` | Providers, refresh engine, storage, dashboard logic, zh-TW display strings. No UI. |
| `src/OpenUsage.App` | WPF panel, tray icon, hotkey, notifications |
| `src/OpenUsage.Cli` | `openusage` command |
| `tests/OpenUsage.Core.Tests` | xUnit tests for Core |

Core keeps metric names and messages in English because they are data (snapshot keys, CLI JSON). The app
translates them when it shows them (`Localization/Zh*.cs`).

## Memory

The app renders in software and drops the panel's visuals plus trims its working set once the panel has been
hidden for two seconds: about 35 MB private working set with the panel open and a few MB while it sits in the
tray.
