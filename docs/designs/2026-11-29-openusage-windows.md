# OpenUsage for Windows(移植 robinebers/openusage)
狀態:已核准 ・ 日期:2026-11-29 ・ 上游基準:`_upstream` @ 53f70b3(Swift/macOS)

## 問題與目標
上游只有 macOS 版。做一個 Windows 原生系統匣程式,行為對齊上游 `_upstream/docs/*.md`。目標(可判定):
1. G1 `dotnet build OpenUsage.sln -c Release` 0 error;`dotnet test` 全綠。
2. G2 13 個 provider(claude, codex, cursor, amp, antigravity, copilot〔含 organization billing〕, devin, grok, muse, ollama, opencode, openrouter, zai)各有 usage 讀取 + 登入流程,端點/OAuth client/欄位對映逐一移植自 `_upstream/Sources/OpenUsage/Providers/<Name>/` 、`Services/BrowserProviderLogins.swift`、`Services/DeviceProviderLogins.swift`、`Providers/Devin/DevinLogin.swift`;每個 provider 至少 1 個 mapper 單元測試(fixture 取自上游 `Tests/OpenUsageTests/<Name>*Tests.swift`)。
3. G3 系統匣:圖示動態顯示最急迫限額的剩餘 %(依 Warning/Critical 著色),tooltip 列前 N 項(N=設定 Max Items);左鍵開關面板,右鍵選單 Settings/Quit。
4. G4 面板:Priority(Pinned/Running Out/Use It or Lose It/All Clear/Needs Attention/Used Up)、All Usage(provider 卡→帳號→指標列:bar、used/left 切換、countdown/絕對時間切換、pace mark)、Accounts(新增/改名/隱藏/釘選/上下排序/Sign In Again/Replace Key/Remove)、Settings。
5. G5 刷新:啟動(快照 ≥5 分才刷)、每 5 分鐘、新增帳號、Ctrl+R(forced)。`RefreshBackoff` 逐行移植 `_upstream/Sources/OpenUsage/Stores/RefreshBackoff.swift`:Refused → failures+1,等 `delay(failures)` = min(300s·2^(failures−1), 3600s);RateLimited → failures+1,等 RetryAfter(截到 3600s)或 delay,`ProviderAsked=true`(forced 也不跳過);Unreachable/Offline → failures 不變,固定 300s;Offline 另在同次刷新內以 2/4/8/16/32 秒重試,全敗才記失敗。`Holds(now, forced) = now < RetryAt && (ProviderAsked || !forced)`。每帳號 120 秒逾時(訊息 "Refresh timed out after 120s")。GitHub 403+`x-ratelimit-remaining: 0` 或 `retry-after` 視為 429。快照存檔,重開即顯示。
6. G6 通知:Warning(預設 30% left,範圍 20–70)/Critical(預設 10%,5–25,恆小於 Warning)/Burning Fast(通知後 pace 降到 90% 才可再通知)/Use It or Lose It(窗口 >1 天、24 小時內重置且剩 >50%,不含 dollar cap),移植 `Stores/QuotaNotificationEvaluator.swift`、`Support/PaceNotificationLogic.swift`,每個 reset window 一次。
7. G7 CLI 移植 `_upstream/Sources/OpenUsageCLI/OpenUsageCLI.swift` + `Services/UsageReader.swift` + `Services/LimitsEnvelope.swift`:`openusage [kind|cardId]`、`-h/--help`、`-v/--version`、`--force`(stderr 提示後忽略);exit 0 印出、2 參數錯或未知 provider/帳號、4 無任何快照(仍印空 envelope)或其他讀取錯誤;`expiresAt`=fetchedAt+10 分,`stale`=now≥expiresAt;無值 resource 不輸出;JSON key 排序。
8. G8 憑證以 DPAPI(CurrentUser)加密存放;不讀其他工具的憑證。snapshots.json 只含用量數字與 email 標籤,不含 token。
9. G9 Windows 對應的上游設定(`_upstream/docs/settings.md`):Launch at Login、Default Tab、全域快捷鍵、Theme、Time Format、Max Items(預設 3)、Show Usage As、Reset Times、Pace Marks、Thresholds、Alerts 開關、Privacy Mode、Proxy(`_upstream/docs/proxy.md`)、Terminal Helper(加入 User PATH)。

## 非目標(第二階段,本次不做)
CLIProxyAPI hubs;rate-limit reset 的「Use/花用」(只顯示數量與到期);Unify Multiple Accounts;Share 截圖 PNG;Usage details 浮窗(只顯示 Today/Yesterday/Last 30 Days 總額);拖曳排序(改用 ↑↓ 按鈕);Ctrl+Z undo;自動更新;telemetry;0.7.x 遷移;debug log level UI。

## 決策與替代方案
| 決策 | 選了 | 拒絕的方案 | 拒絕原因 |
|---|---|---|---|
| 技術棧 | C# .NET 8 + WPF,托盤用 WinForms `NotifyIcon` | Tauri / Electron / WinUI3 | 本機無 Rust;Electron 肥大;WinUI3 需 Windows App SDK 與打包,托盤支援差 |
| 憑證儲存 | `ProtectedData`(DPAPI CurrentUser)每帳號一檔 | Windows Credential Manager | Credential Manager 單筆 2.5KB 上限,Cursor/Claude token 可能超過 |
| 選單列 strip | 匣圖示畫數字 + tooltip 文字 | 多個匣圖示 | Windows 匣圖示 16px 無法排文字;多圖示會擾民 |
| 通知 | `NotifyIcon.ShowBalloonTip`(Win10/11 呈現為 toast) | Toolkit.Uwp.Notifications | 未打包 app 需 AUMID 註冊,複雜度高 |
| 全域快捷鍵 | Win32 `RegisterHotKey`,預設 Ctrl+Alt+U | 低階鍵盤 hook | hook 需常駐且易被防毒誤判 |
| Privacy Mode | `SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)` 讓面板不出現在截圖/分享 | 偵測螢幕分享再模糊 | Windows 無可靠分享偵測 API;排除擷取更直接 |
| Launch at login | HKCU `...\CurrentVersion\Run` | 工作排程器 | 最簡單、免管理員 |
| CLI 上 PATH | 設定頁按鈕把 exe 目錄加入 User PATH | 寫入 System32 | 免管理員 |

## 架構與資料流
- `src/OpenUsage.Core`(net8.0,無 UI):模型、HTTP、provider、登入、儲存、刷新引擎、PriorityBoard、Pace、通知規則、LimitsEnvelope。
- `src/OpenUsage.App`(net8.0-windows,WPF+WinForms):`App` → `AppHost`(組合根)→ `TrayController`、`PanelWindow`(Priority/All Usage/Accounts/Settings 四個 View,MVVM 用 CommunityToolkit.Mvvm)。
- 儲存(`AppPaths.Root` = `%APPDATA%\OpenUsage`,可由環境變數 `OPENUSAGE_HOME` 覆寫,供 demo 與測試):`accounts.json` = `List<Account>`(順序即使用者順序);`snapshots.json` = `Dictionary<cardId, ProviderSnapshot>`;`layout.json` = `{ ProviderOrder: [kindId], Hidden: [cardId.key], Pinned: [cardId.key], MetricOrder: {cardId: [key]} }`;`settings.json` = `AppSettings` record(G9 欄位,含預設值);`claude-ratelimits.json` = `Dictionary<登入 identity, {Until, Strikes}>`(移植 `Providers/Claude/ClaudeSession.swift`:同一 Anthropic 登入的卡共用、跨重開保留,等待 = max(RetryAfter, delay(strikes)));一般 `RefreshBackoff` 只放記憶體、key 為 cardId,重開即清空;`credentials\<guid>.bin` = DPAPI(JSON(AccountCredential))。全部用 `Json.Options`(camelCase、enum 字串、多型 `type`)。
- OAuth 續期規則(`OAuthHelper`,移植 `AccountProviderRuntime.swift` 的 `freshTokens`/`authorizedRead`/`renewedTokens`/`earlyRenewalIsHeld`):到期前 5 分提前續期(Cursor 由其 provider 自行判斷:60 天 token 的最後 7 天);token 尚未過期時,提前續期的任何失敗都沿用舊 token,若失敗是帶 Retry-After 的 429 則在該時間前不再提前續期;token 已過期時續期失敗照原錯誤拋出(被拒 → SignInExpired)。usage 讀取 401 且有 refresh token → 續期一次重試,再 401 → SignInExpired;呼叫 `AuthorizedReadAsync` 的是 Claude、Codex、Grok、Amp、OpenCode(依上游程式碼),Antigravity 用 `RenewAsync` 自行做同樣的一次重試。同帳號同時只有一個續期進行中:後到者 await 同一個 Task;續期前若已儲存的 access token 已不同,直接採用已儲存的。refresh 逾時(120 秒)分類為 Refused。
- Provider 內部的輔助邏輯(history source、ledger、hourly 次要讀取、reset 狀態、Cursor auth)放在該 provider 資料夾下的額外檔案,由實作者依上游檔案自行拆分;跨呼叫的狀態存在 `ProviderContext.State`(key 以 `"<provider>.<名稱>"` 命名);hourly 讀取用 Core 的 `HourlyRead<T>`(`GetAsync(now, forced, Func<Task<T>>)`,1 小時快取,forced 時重讀)。
- `src/OpenUsage.Cli`(net8.0,AssemblyName `openusage`;發佈到 `<app>\cli\openusage.exe`,與 App 的 `OpenUsage.exe` 不同目錄以免 Windows 不分大小寫覆蓋;Terminal Helper 把 `<app>\cli` 加進 User PATH):讀 `%APPDATA%\OpenUsage\accounts.json` + `snapshots.json`,呼叫 Core 的 `LimitsEnvelope`,不刷新、不讀憑證。
- `tests/OpenUsage.Core.Tests`(xunit)。
- 資料流:`AccountStore` 變更 → `RefreshEngine.Sync` 建/刪 runtime →(每 5 分/手動)`IUsageProvider.ReadAsync(ctx)` → `ProviderSnapshot` → `SnapshotCache`(存檔)→ `DashboardModel` 事件 → UI、Tray、`NotificationEvaluator`。
- Core 介面(所有 provider 實作者照此,名稱固定):
  - `ProviderKind` enum + `ProviderKindInfo`(Id 字串如 `opencode`、DisplayName、Links、AuthMethod: OAuth/ApiKey(keyPage)/OrgToken)。
  - `Account(Guid Id, ProviderKind Kind, string Label, string? Organization, string? Domain, DateTimeOffset AddedAt)`;`CardId = "{kindId}@{id 前 8 碼小寫}"`。
  - `AccountCredential`:`OAuthCredential(OAuthTokens)` / `ApiKeyCredential(string Key)`;`OAuthTokens(AccessToken, RefreshToken?, ExpiresAt?, Dictionary<string,string> Extras)`,`Extras["account_identity"]` 供去重;`NeedsRefresh(now)` = 到期前 5 分。
  - `MetricLine`(JSON 多型,`type` 判別):`ProgressLine(Label, Used, Limit, ProgressFormat Format, ResetsAt?, PeriodDurationMs?)`、`ValuesLine(Label, List<MetricValue> Values, List<DateTimeOffset> Expiries)`、`BadgeLine(Label, Text)`;`ProgressFormat(FormatKind Kind{Percent,Dollars,Currency,Count}, CurrencyCode?, Suffix?)`;`MetricValue(double Number, MetricKind Kind{Percent,Dollars,Count}, Label?, CurrencyCode?)`。
  - `ProviderSnapshot(CardId, DisplayName, Plan?, List<MetricLine> Lines, Notice?, RefreshedAt)`。
  - `MetricDescriptor(Key, Label, Title, bool IsTimeRange, ResourceSpec? Resource)`;`ResourceSpec(Key, ResourceKind{Consumption,Balance}, Unit, ResourceSource{Progress,Value,ProgressOrValue}, MetricKind? ValueKind, ValueLabel?)` —— 對應上游 `WidgetDescriptor`+`LimitResourceDescriptor`,`Label` = 對應 MetricLine.Label。
  - `IUsageProvider { ProviderKind Kind; IReadOnlyList<MetricDescriptor> Descriptors(Account); Task<ProviderSnapshot> ReadAsync(ProviderContext ctx, CancellationToken ct); }`
  - `ProviderContext { Account; IHttp Http; ICredentialAccess Credentials (LoadAsync/SaveAsync); ProviderState State(每帳號記憶體字典,放 hourly 快取、上次值); Func<DateTimeOffset> Now; bool Forced; }`;Core 提供 `OAuthHelper.AuthorizedReadAsync`(到期前續期、401 續期重試一次、續期 401/400 invalid_grant → SignInExpired)。
  - `IHttp.SendAsync(HttpRequestSpec{Method,Url,Headers,Body,TimeoutSec=15}) → HttpResult{Status,Headers(小寫鍵),Body byte[]}`;實作 `NetHttp`(HttpClient,依設定走 proxy);測試用 `FakeHttp`(依 URL 前綴排隊回應)。
  - `ProviderException(ProviderErrorKind{SignInExpired,KeyRejected,RateLimited,Unreachable,Offline,InvalidResponse,RequestFailed,Unavailable}, string Message, TimeSpan? RetryAfter)`。
  - `IProviderLogin { Task<LoginResult> LoginAsync(ILoginUi ui, CancellationToken ct); }`;`LoginResult(Label, AccountCredential, Domain?, Organization?)`;`ILoginUi { Task ShowBrowserAsync(Uri url, bool acceptsPastedCode); Task ShowDeviceCodeAsync(string code, Uri url); Task<string> NextPastedCodeAsync(CancellationToken); Task<string?> AskTextAsync(string title, string hint, bool secret); }`;共用工具 `Pkce`、`LoopbackServer`(HttpListener 127.0.0.1:port)、`DeviceCodePoller`、`BrowserLauncher`。
  - `ProviderCatalog.Get(kind) → (IUsageProvider, Func<LoginVariant, IProviderLogin>)`;`LoginVariant{Default, ApiKey, CopilotOrg}`。

## 逐檔變更清單
| 路徑 | 新建/修改/刪除 | 改什麼 |
|---|---|---|
| `OpenUsage.sln`, `Directory.Build.props` | 新建 | 4 專案、nullable、LangVersion latest |
| `src/OpenUsage.Core/Models/*.cs` | 新建 | 上節所有模型與 JSON 序列化設定 `Json.Options` |
| `src/OpenUsage.Core/Net/{IHttp,NetHttp,FakeHttp,ProviderException,OAuthHelper,HourlyRead,Pkce,LoopbackServer,DeviceCodePoller,BrowserLauncher}.cs` | 新建 | HTTP 與登入共用工具 |
| `src/OpenUsage.Core/Providers/ProviderCatalog.cs`, `IUsageProvider.cs`, `IProviderLogin.cs` | 新建 | 介面與註冊表 |
| `src/OpenUsage.Core/Providers/<Name>/<Name>Provider.cs`, `<Name>Login.cs`(Name ∈ Claude,Codex,Cursor,Amp,Antigravity,Copilot,Devin,Grok,Muse,Ollama,OpenCode,OpenRouter,Zai;Copilot 另有 `CopilotOrgLogin.cs`) | 新建 | 移植上游對應資料夾;OpenRouter/Ollama/Zai 的 Login 為 API key 輸入 + 一次驗證讀取 |
| `src/OpenUsage.Core/Storage/{AppPaths,AccountStore,CredentialVault,SnapshotCache,LayoutStore,SettingsStore}.cs` | 新建 | `%APPDATA%\OpenUsage\` 下 JSON;憑證 `credentials\<guid>.bin` |
| `src/OpenUsage.Core/Engine/{RefreshEngine,RefreshBackoff,AccountRuntime}.cs` | 新建 | 刷新迴圈、backoff、逾時、錯誤分類 |
| `src/OpenUsage.Core/Dashboard/{DashboardModel,PriorityBoard,Pace,Formatters,NotificationEvaluator}.cs` | 新建 | 移植 `Models/PriorityBoard.swift`、`Support/Pace.swift`、`Support/Formatters.swift`、`Stores/QuotaNotificationEvaluator.swift`、`Models/BurningFast.swift` |
| `src/OpenUsage.Core/Cli/LimitsEnvelope.cs` | 新建 | 移植 `Services/LimitsEnvelope.swift` |
| `src/OpenUsage.App/**`(含 `Demo/DemoData.cs`、AssemblyName `OpenUsage`) | 新建 | App.xaml、AppHost、TrayController、TrayIconRenderer、PanelWindow、Views/{Priority,AllUsage,Accounts,AccountDetail,AddAccount,Settings}、HotKey、Autostart、Theme |
| `src/OpenUsage.Cli/Program.cs` | 新建 | 參數解析、exit code |
| `tests/OpenUsage.Core.Tests/**` | 新建 | 每 provider mapper 測試、Pace/PriorityBoard/Backoff/LimitsEnvelope/CLI 參數測試 |
| `README.md` | 新建 | 安裝、建置、與上游差異 |

## 驗證計畫
- `dotnet build OpenUsage.sln -c Release` → 0 error。
- `dotnet test tests/OpenUsage.Core.Tests` → 全綠。必含測試類別(`--filter` 可單跑):`<Name>ProviderTests`×13(fixture 依上游 `Tests/OpenUsageTests/<Name>*Tests.swift`,Codex 見 `CodexUsageClientAndMapperTests`,Claude 見 `ClaudePlanTests`/`ClaudeEnterpriseSpendTests`,Z.ai 見 `ZAI*Tests`)、`RefreshBackoffTests`(Refused 序列 300/600/1200/2400/3600/3600;429 RetryAfter 7200→3600;Offline 不累加;forced 跳過 Refused 不跳過 429)、`OAuthHelperTests`(到期前 4 分→續期;401→續期重試;二次 401→SignInExpired;續期 503→沿用舊 token)、`LimitsEnvelopeTests`(對照 `_upstream/docs/cli.md` 範例)、`CliTests`(`foo`→2;無快照→4+空 envelope)、`CredentialVaultTests`(DPAPI 存取來回)、`NotificationEvaluatorTests`(同 window 只通知一次、恢復後可再通知)、`PriorityBoardTests`、`TrayTextTests`(Max Items=3 時 tooltip 3 項 + `+N`)。
- Demo:`src/OpenUsage.App/Demo/DemoData.cs` 產生 6 個帳號快照;`OpenUsage.exe --demo` 以 `OPENUSAGE_HOME=%TEMP%\openusage-demo` 寫入後啟動,不打網路。
- 實跑 UI:`--demo` 啟動 → 截圖面板 Priority/All Usage/Accounts/Settings 四張與匣圖示;判準:Priority 出現 Running Out 與 Used Up 區段、匣圖示數字等於最低剩餘 %。
- 實跑 CLI:`$env:OPENUSAGE_HOME="$env:TEMP\openusage-demo"; openusage.exe | ConvertFrom-Json` → `schema -eq 'openusage.limits.v2'`、providers 數 = 6;`openusage.exe nope; $LASTEXITCODE` → 2。

## 未決問題
| 問題 | 現況 |
|---|---|
| 真實帳號端到端登入 | 無測試帳號,只能單元測試 + 使用者實測;交付時列出未實測清單 |
| 審查 A-2「Core 簽名寫太死」 | 不修:3 個實作者並行寫 provider,共用型別必須先固定;與上游有出入時以上游行為為準、型別可加欄位不可改名 |
| 審查 B-6「App 層只一列」 | 不細列:App 由指揮官本人實作,不派工;View 清單見 G4 |
