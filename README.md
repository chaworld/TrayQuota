<img src="assets/icon-256.png" alt="" width="72" align="left">

# TrayQuota

**繁體中文** · [English](#english)

在 Windows 系統匣隨時查看各家 AI 編程方案還剩多少額度。

工作階段與每週上限、點數、餘額,全部集中在一個面板;最快用完的那項,直接顯示在系統匣圖示上。

> 這是 [OpenUsage](https://github.com/robinebers/openusage)(macOS)的非官方 Windows 移植版,與原作者無關,也未經其背書。

| | 淺色 | 深色 |
| --- | --- | --- |
| **優先** | <img src="assets/priority-light.png" alt="優先分頁,淺色" width="300"> | <img src="assets/priority-dark.png" alt="優先分頁,深色" width="300"> |
| **全部用量** | <img src="assets/all-usage-light.png" alt="全部用量分頁,淺色" width="300"> | <img src="assets/all-usage-dark.png" alt="全部用量分頁,深色" width="300"> |

## 安裝

1. 到 [Releases](../../releases/latest) 下載 `TrayQuota-win-x64.zip`。
2. 解壓縮到任一資料夾(例如 `%LOCALAPPDATA%\Programs\TrayQuota`)。
3. 執行 `TrayQuota.exe`,圖示會出現在右下角系統匣。看不到的話,點工作列的 **^** 把它拖出來常駐。

執行檔沒有程式碼簽章,第一次開啟時 Windows SmartScreen 可能會擋下:點「其他資訊」→「仍要執行」。
需要 Windows 10 或 11(x64),不必另外安裝 .NET。

想自己從原始碼建置(`git clone` 後用 .NET 8 SDK 編譯),見 [docs/BUILD.md](docs/BUILD.md)。

從舊版(OpenUsage for Windows)升級:先結束舊版,再開啟 TrayQuota,帳號與設定會自動從 `%APPDATA%\OpenUsage` 搬到新位置。

## 支援的服務

- **Claude**:工作階段、每週、各模型上限、額外用量、額度重置
- **ChatGPT / Codex**:工作階段、每週、Spark、額外用量、點數、額度重置
- **Cursor**:總用量、模型用量、額外用量、請求數、點數
- **Amp**:代理用量、點數
- **Antigravity**:Gemini、Claude 等模型配額
- **GitHub Copilot**:進階請求、聊天、程式碼補全,含組織帳單與 GHE.com
- **Devin**:每日與每週配額、額外用量
- **Grok**:每週上限、額外用量
- **Muse**:工作階段、每週
- **Ollama**:工作階段、每週、每月、額外用量
- **OpenCode**:工作階段、每週、每月
- **OpenRouter**:餘額、支出、金鑰上限
- **Z.ai**:工作階段、每週、網頁搜尋、額度重置

在面板的「帳號」頁新增帳號:瀏覽器登入、裝置代碼,或貼上 API 金鑰。同一個服務可以加多個帳號。
TrayQuota 不會讀取其他工具的憑證、檔案或記錄。

## 功能

- **系統匣圖示**:顯示最急的那項剩餘百分比,依門檻變成橘色或紅色;滑鼠停在圖示上可看前幾項摘要。
- **優先**:即將用完、已用完、快重置了記得用、需要處理的帳號,一眼看完。
- **全部用量**:每個帳號、每項上限、重置倒數,以及照目前速度會不會超出上限。
- **自訂版面**:釘選在意的項目、隱藏用不到的、調整帳號順序。
- **通知**:快用完前提醒;每週額度快重置但還剩很多時,也會提醒你用掉。
- **全域快速鍵**:預設 `Ctrl+Alt+U`,在任何地方叫出面板。
- **面板可拖曳**:按住面板頂端拖到想要的位置,之後都從那裡打開。
- **開機自動啟動**、**淺色 / 深色 / 跟隨系統**、**12 / 24 小時制**。
- **隱私模式**:面板不會出現在截圖、錄影與螢幕分享中。
- **Proxy**:透過 SOCKS5、HTTP 或 HTTPS 代理連線。
- **命令列**:`trayquota` 以 JSON 輸出最近一次讀到的用量,方便給腳本或 AI 代理使用(設定 → 進階 → 命令列 →「將 trayquota 加入 PATH」)。
- **輕量**:面板收起時只佔幾 MB 記憶體。

### 鍵盤

| 按鍵 | 動作 |
|---|---|
| `Ctrl+Alt+U` | 開啟 / 關閉面板(可在設定更改) |
| `Ctrl+R` | 重新整理全部 |
| `Ctrl+,` | 設定 |
| `Esc` | 返回 / 收起面板 |
| `Ctrl+Q` | 結束 |

## 資料與隱私

所有資料都在本機 `%APPDATA%\TrayQuota`:

| 檔案 | 內容 |
|---|---|
| `accounts.json` | 帳號清單 |
| `snapshots.json` | 只有用量數字,沒有權杖 |
| `credentials\*.bin` | 權杖與金鑰,以 Windows DPAPI 加密,只有你的 Windows 帳號能解開 |
| `logs\trayquota.log` | 記錄檔,不會寫入權杖或回應內容 |

TrayQuota 只會連到你新增的服務,不會收集使用資料。

## 命令列

```text
trayquota                 所有帳號的用量(JSON)
trayquota claude          只看某個服務或帳號
trayquota -h | -v         說明 / 版本
```

命令列只讀取 App 最近一次抓到的資料,不會自己登入或重新整理。結束代碼:`0` 成功、`2` 參數錯誤、`4` 還沒有資料。

## 授權

[MIT](LICENSE)。原始 macOS 版 © Robin Ebers;「OpenUsage」名稱與標誌屬於原作者。

<details><summary><strong>從原始碼建置</strong></summary>

見 [docs/BUILD.md](docs/BUILD.md)。

</details>

---

<a id="english"></a>

# TrayQuota (English)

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

## License

[MIT](LICENSE). Original macOS app © Robin Ebers. The OpenUsage name and logo belong to its author.

<details><summary><strong>Build from source</strong></summary>

See [docs/BUILD.md](docs/BUILD.md).

</details>
