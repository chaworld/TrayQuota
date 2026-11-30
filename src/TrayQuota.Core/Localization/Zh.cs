using System.Text.RegularExpressions;

namespace TrayQuota.Core.Localization;

/// Traditional Chinese (Taiwan) display text for strings that are also data: metric titles and labels
/// (they key snapshots, layout and CLI resources), badge texts, notices and provider error messages.
/// Those stay English in Core and in the CLI; the app translates them only when it shows them.
/// Unknown strings pass through unchanged.
public static partial class Zh
{
    // Lazy: static fields across partial files initialize in an unspecified order.
    private static Dictionary<string, string>? _map;
    private static (Regex, Func<Match, string>)[]? _patterns;
    private static Dictionary<string, string> Map => _map ??= BuildMap();
    private static (Regex, Func<Match, string>)[] AllPatterns => _patterns ??= [.. Patterns, .. ProviderPatterns];

    private static Dictionary<string, string> BuildMap()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var source in new[] { Shared, ProviderStrings })
            foreach (var kv in source) map[kv.Key] = kv.Value;
        return map;
    }

    public static string T(string? s)
    {
        if (string.IsNullOrEmpty(s)) return s ?? "";
        if (Map.TryGetValue(s, out var hit)) return hit;
        foreach (var (pattern, replace) in AllPatterns)
        {
            var m = pattern.Match(s);
            if (m.Success) return replace(m);
        }
        return s;
    }

    private static Regex R(string pattern) => new("^" + pattern + "$", RegexOptions.CultureInvariant);

    /// Shared metric titles and labels used by more than one provider.
    private static readonly Dictionary<string, string> Shared = new()
    {
        ["Session"] = "工作階段",
        ["Weekly"] = "每週",
        ["Monthly"] = "每月",
        ["Daily"] = "每日",
        ["Today"] = "今天",
        ["Yesterday"] = "昨天",
        ["Last 30 Days"] = "近 30 天",
        ["Credits"] = "點數",
        ["Balance"] = "餘額",
        ["Spend"] = "支出",
        ["Extra Usage"] = "額外用量",
        ["Limit Resets"] = "額度重置",
        ["Requests"] = "請求數",
        ["Tokens"] = "Token 數",
        ["Messages"] = "訊息數",
        ["Key Limit"] = "金鑰上限",
        ["Free Requests"] = "免費請求",
        ["Premium Requests"] = "進階請求",
        ["Chat"] = "聊天",
        ["Completions"] = "程式碼補全",
        ["Web Searches"] = "網頁搜尋",
        ["Plan"] = "方案",
        ["Usage"] = "用量",
        // Net/ProviderException.cs, Net/LoginSupport.cs, Engine
        ["The provider returned an invalid response."] = "服務回傳的資料格式不正確。",
        ["The provider asked TrayQuota to wait before asking again."] = "服務要求 TrayQuota 稍後再查詢。",
        ["GitHub rejected the token."] = "GitHub 拒絕了這個權杖。",
        ["The provider did not answer in time."] = "服務沒有及時回應。",
        ["Sign-in was cancelled."] = "已取消登入。",
        ["The sign-in service returned an invalid response."] = "登入服務回傳的資料格式不正確。",
        ["The sign-in response did not match this request."] = "登入回應與這次請求不符。",
        ["The authorization code was invalid."] = "授權碼無效。",
        ["The sign-in callback request was invalid."] = "登入回呼請求無效。",
        ["Sign-in failed."] = "登入失敗。",
        ["Sign-in failed. Try again."] = "登入失敗,請再試一次。",
        ["Device sign-in expired."] = "裝置登入已逾時。",
        ["Refresh timed out after 120s"] = "重新整理逾時(120 秒)",
        ["Connection failed. Check your internet connection and try again."] = "連線失敗,請檢查網路連線後再試一次。",
    };

    private static readonly (Regex, Func<Match, string>)[] Patterns =
    [
        (R(@"(.+) sign-in expired\. Sign in again to keep reading usage\."), m => $"{m.Groups[1].Value} 的登入已過期,請重新登入以繼續讀取用量。"),
        (R(@"(.+) Replace it on the account's page\."), m => $"{T(m.Groups[1].Value)}請到帳號頁面更換。"),
        (R(@"(.+) asked TrayQuota to wait before asking again\."), m => $"{m.Groups[1].Value} 要求 TrayQuota 稍後再查詢。"),
        (R(@"(.+) rejected the API key\."), m => $"{m.Groups[1].Value} 拒絕了這組 API 金鑰。"),
        (R(@"The provider request failed \(HTTP (\d+)\)\."), m => $"服務請求失敗(HTTP {m.Groups[1].Value})。"),
        (R(@"Sign-in failed with HTTP (\d+)\."), m => $"登入失敗(HTTP {m.Groups[1].Value})。"),
        (R(@"Authorization failed: (.+)"), m => $"授權失敗:{m.Groups[1].Value}"),
        (R(@"Could not start the sign-in callback: (.+)"), m => $"無法啟動登入回呼:{m.Groups[1].Value}"),
    ];
}
