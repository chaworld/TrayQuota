# Provider 移植派工單(共用部分)

【背景】
- 專案:OpenUsage for Windows,把 macOS Swift 版 robinebers/openusage 移植成 C# .NET 8。
- 設計文件:`C:\Users\USER\openusage-windows\docs\designs\2026-11-29-openusage-windows.md`(先讀)。與設計文件衝突時停下回報,不自行偏離。
- 上游原始碼(唯讀參考,只在主目錄有,worktree 裡沒有):`C:\Users\USER\openusage-windows\_upstream\`
  - provider:`_upstream\Sources\OpenUsage\Providers\<Name>\`、`Providers\AccountProviderRuntime*.swift`(各 provider 的 refreshX 與 descriptors 在 `AccountProviderRuntime+Descriptors.swift`)
  - 登入:`_upstream\Sources\OpenUsage\Services\BrowserProviderLogins.swift`、`DeviceProviderLogins.swift`、`OAuthLoginSupport.swift`、`Providers\Devin\DevinLogin.swift`
  - 行為文件:`_upstream\docs\providers.md`、`cli.md`(resource keys)、`refreshing.md`
  - 測試 fixture:`_upstream\Tests\OpenUsageTests\<Name>*Tests.swift`
- 已存在的 Core 合約(讀原文,不要改名或改簽名;只能在你自己的 provider 資料夾加檔):
  - `src\OpenUsage.Core\Models\*.cs`(Account、OAuthTokens、AccountCredential、MetricLine/ProgressLine/ValuesLine/BadgeLine、ProgressFormat、MetricValue、ProviderSnapshot、MetricDescriptor、ResourceSpec)
  - `src\OpenUsage.Core\Net\Http.cs`(IHttp、HttpRequestSpec、HttpResult、FakeHttp)、`ProviderException.cs`(含 RequireSuccess、IsRateLimit、RetryAfterOf、LoginException)、`OAuthHelper.cs`(FreshTokensAsync、AuthorizedReadAsync、RenewAsync、RefreshGrant 委派)、`LoginSupport.cs`(PkcePair、BrowserLauncher、LoopbackServer、DeviceCodePoller、OAuthResponses.ParseGrant/JwtPayload/CodeFromPasted)
  - `src\OpenUsage.Core\Providers\Contracts.cs`(IUsageProvider、ProviderContext、ProviderState、HourlyRead<T>、ILoginUi、IProviderLogin、LoginResult)、`ProviderCatalog.cs`(ApiKeyLogins.ValidateAsync/AskKeyAsync、MemoryCredentials)
  - 測試工具:`tests\OpenUsage.Core.Tests\TestCtx.cs`(TestCtx.For、AccountOf、OAuth、Line<T>、FakeLoginUi)
- 每個 provider 目前是 stub:`src\OpenUsage.Core\Providers\<Name>\<Name>Provider.cs` 與 `<Name>Login.cs`(類別名、namespace `OpenUsage.Core.Providers.<Name>`、建構子 `<Name>Login(IHttp http)` 不可改)。

【規則】
1. 逐一移植上游的端點 URL、HTTP header、OAuth client id/scope/redirect、JSON 欄位對映、metric label/順序、plan 解析、notice 文字、錯誤分類。不憑記憶,以上游程式碼為準。
2. `Descriptors(account)`:依上游 `widgetDescriptors` 宣告順序回傳;每列的 CLI resource(`exportingLimit`)轉成 `ResourceSpec`(key/kind/unit/source 照上游)。Today/Yesterday/Last 30 Days 等時間範圍列 `IsTimeRange=true`;Limit Resets 列 `IsResetCount=true`。
3. `ReadAsync`:用 `ctx.CredentialAsync(ct)` 取憑證;OAuth 續期一律走 `ctx.OAuth`(上游用 authorizedRead 的就用 `AuthorizedReadAsync`,其他照上游);HTTP 非 2xx 用 `ProviderException.RequireSuccess` 或照上游專屬錯誤;回傳 `ctx.Snapshot(plan, lines, notice)`。
4. 上游的 SecondaryRead/hourly 讀取 → `ctx.State.GetOrAdd("<provider>.<名稱>", () => new HourlyRead<T>())`,`ctx.Forced` 時重讀。usage history(Today/Yesterday/Last 30 Days)照上游算出總額,輸出成 `ValuesLine`(label 同上游 metric label);明細浮窗不做(只要總額)。
5. Rate-limit resets:只做「顯示」(`ValuesLine`,Values 為數量、Expiries 為各 reset 到期時間),不做花用/claim(非目標)。
6. 登入:實作 `<Name>Login.LoginAsync(ui, ct)`;瀏覽器登入先 `ui.ShowBrowserAsync(url, acceptsPastedCode)` 再 `BrowserLauncher.Open(url)`;需貼 code 的用 `ui.NextPastedCodeAsync` 與 loopback 誰先到用誰;device code 用 `ui.ShowDeviceCodeAsync` + `DeviceCodePoller.PollAsync`;API key 用 `ApiKeyLogins.AskKeyAsync` + `ApiKeyLogins.ValidateAsync`;Label 取上游同樣來源(email 等);`Extras["account_identity"]` 照上游設定以便去重;GHE domain / organization 用 `ui.AskTextAsync`。
7. 不寫 log 含 token 或 response body。單檔 ≤500 行,大的拆成 `<Name>UsageClient.cs`、`<Name>UsageMapper.cs` 等(放同資料夾)。
8. 測試:`tests\OpenUsage.Core.Tests\Providers\<Name>ProviderTests.cs`,每 provider ≥3 個測試:正常 mapping(fixture 從上游測試搬 JSON)、一個邊界(缺欄位/0 值/過期 reset)、一個錯誤(401 → SignInExpired 或 key rejected,或 429 → RateLimited)。用 FakeHttp + TestCtx,不打真網路。
9. 只改你負責的 provider 資料夾與對應測試檔;Core 合約有缺(例如需要新 helper)→ 放在你的 provider 資料夾內;若真的必須改共用檔,停下回報不要改。
10. 完成判準:`dotnet build C:\<你的worktree>\OpenUsage.sln` 0 error;`dotnet test <worktree>\tests\OpenUsage.Core.Tests --filter "FullyQualifiedName~<Name>"` 全綠;git commit 到你的分支(訊息結尾加 `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`)。

【回報格式】結論先行;每個 provider:移植了哪些上游檔、測試數與結果、與上游的已知差異/未移植項;分支名;≤40 行。
