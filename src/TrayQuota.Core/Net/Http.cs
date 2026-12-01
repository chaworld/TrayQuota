using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TrayQuota.Core.Net;

public sealed record HttpRequestSpec(
    string Method,
    Uri Url,
    IReadOnlyDictionary<string, string>? Headers = null,
    byte[]? Body = null,
    int TimeoutSec = 15)
{
    public static HttpRequestSpec Get(string url, IReadOnlyDictionary<string, string>? headers = null) =>
        new("GET", new Uri(url), headers);

    public static HttpRequestSpec PostJson(string url, object body, IReadOnlyDictionary<string, string>? headers = null)
    {
        var h = new Dictionary<string, string>(headers ?? new Dictionary<string, string>()) { ["Content-Type"] = "application/json" };
        return new("POST", new Uri(url), h, JsonSerializer.SerializeToUtf8Bytes(body));
    }

    public static HttpRequestSpec PostForm(string url, IEnumerable<KeyValuePair<string, string>> form, IReadOnlyDictionary<string, string>? headers = null)
    {
        var h = new Dictionary<string, string>(headers ?? new Dictionary<string, string>()) { ["Content-Type"] = "application/x-www-form-urlencoded" };
        var body = string.Join("&", form.Select(kv => Uri.EscapeDataString(kv.Key) + "=" + Uri.EscapeDataString(kv.Value)));
        return new("POST", new Uri(url), h, Encoding.UTF8.GetBytes(body));
    }
}

public sealed record HttpResult(int Status, IReadOnlyDictionary<string, string> Headers, byte[] Body)
{
    public bool IsSuccess => Status is >= 200 and < 300;
    public string Text => Encoding.UTF8.GetString(Body);
    public string? Header(string name) => Headers.TryGetValue(name.ToLowerInvariant(), out var v) ? v : null;

    /// The body as JSON, or null when it isn't JSON.
    public JsonNode? Json()
    {
        try { return Body.Length == 0 ? null : JsonNode.Parse(Body); }
        catch (JsonException) { return null; }
    }

    public T? As<T>() => JsonSerializer.Deserialize<T>(Body, Core.Json.Web);
}

public interface IHttp
{
    Task<HttpResult> SendAsync(HttpRequestSpec request, CancellationToken ct = default);
}

/// HttpClient-backed IHttp. Network failures become ProviderException(Offline|Unreachable).
public sealed class NetHttp : IHttp
{
    private readonly HttpClient _client;
    public const int MaxResponseBytes = 8 * 1024 * 1024;

    public NetHttp(IWebProxy? proxy = null)
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            // Redirects are followed by hand (SendAsync): .NET's own following keeps hand-set Cookie headers and,
            // on 307/308, the body (refresh tokens, API keys) when the redirect leads to another host.
            AllowAutoRedirect = false,
            Proxy = proxy,
            UseProxy = proxy != null,
        };
        // Usage answers are a few KB; a cap keeps a broken or hostile endpoint from filling memory.
        _client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = MaxResponseBytes };
        _client.DefaultRequestHeaders.UserAgent.ParseAdd("TrayQuota/0.1");
    }

    /// Follows up to 5 redirects, only to the same scheme and host; a redirect anywhere else is returned as is.
    /// 303, and 301/302 after a POST, continue as a GET without the body, like browsers do.
    public async Task<HttpResult> SendAsync(HttpRequestSpec request, CancellationToken ct = default)
    {
        // Requests carry tokens and keys: plain http only to this machine.
        if (request.Url.Scheme != Uri.UriSchemeHttps && !request.Url.IsLoopback)
            throw new ProviderException(ProviderErrorKind.Unreachable, "Refused to send a request over plain HTTP.");
        for (var hop = 0; ; hop++)
        {
            var result = await SendOnceAsync(request, ct).ConfigureAwait(false);
            if (hop == 5 || result.Status is not (301 or 302 or 303 or 307 or 308) || result.Header("location") is not { } location
                || !Uri.TryCreate(request.Url, location, out var next)
                || next.Scheme != request.Url.Scheme || !SameSite(next.Host, request.Url.Host) || next.Port != request.Url.Port)
                return result;
            var asGet = result.Status == 303 || (result.Status is 301 or 302 && request.Method == "POST");
            request = asGet ? request with { Method = "GET", Url = next, Body = null } : request with { Url = next };
        }
    }

    /// The same host, or its www. twin (cursor.com ↔ www.cursor.com).
    private static bool SameSite(string a, string b)
    {
        static string Bare(string h) => h.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? h[4..] : h;
        return string.Equals(Bare(a), Bare(b), StringComparison.OrdinalIgnoreCase);
    }

    private async Task<HttpResult> SendOnceAsync(HttpRequestSpec request, CancellationToken ct)
    {
        using var msg = new HttpRequestMessage(new HttpMethod(request.Method), request.Url);
        string? contentType = null;
        if (request.Headers != null)
            foreach (var (k, v) in request.Headers)
            {
                if (k.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)) { contentType = v; continue; }
                if (k.Equals("User-Agent", StringComparison.OrdinalIgnoreCase)) msg.Headers.UserAgent.Clear();
                msg.Headers.TryAddWithoutValidation(k, v);
            }
        if (request.Body != null)
        {
            msg.Content = new ByteArrayContent(request.Body);
            if (contentType != null) msg.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(request.TimeoutSec));
        try
        {
            using var resp = await _client.SendAsync(msg, timeout.Token).ConfigureAwait(false);
            var body = await resp.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false);
            var headers = new Dictionary<string, string>();
            foreach (var h in resp.Headers.Concat(resp.Content.Headers))
                headers[h.Key.ToLowerInvariant()] = string.Join(", ", h.Value);
            return new HttpResult((int)resp.StatusCode, headers, body);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new ProviderException(ProviderErrorKind.Unreachable, "The provider did not answer in time.");
        }
        catch (HttpRequestException e)
        {
            var offline = e.InnerException is System.Net.Sockets.SocketException se &&
                          se.SocketErrorCode is System.Net.Sockets.SocketError.HostNotFound or System.Net.Sockets.SocketError.NetworkUnreachable
                              or System.Net.Sockets.SocketError.NetworkDown or System.Net.Sockets.SocketError.TryAgain;
            throw new ProviderException(offline ? ProviderErrorKind.Offline : ProviderErrorKind.Unreachable,
                "Connection failed. Check your internet connection and try again.");
        }
    }
}

/// Test double: responses queued per URL prefix (longest match wins); records every request.
public sealed class FakeHttp : IHttp
{
    private readonly List<(string Prefix, Queue<Func<HttpRequestSpec, HttpResult>> Replies)> _routes = new();
    public List<HttpRequestSpec> Requests { get; } = new();

    public FakeHttp On(string urlPrefix, int status, string body, IReadOnlyDictionary<string, string>? headers = null) =>
        On(urlPrefix, _ => new HttpResult(status, Lower(headers), Encoding.UTF8.GetBytes(body)));

    public FakeHttp On(string urlPrefix, Func<HttpRequestSpec, HttpResult> reply)
    {
        var route = _routes.FirstOrDefault(r => r.Prefix == urlPrefix);
        if (route.Replies == null) { route = (urlPrefix, new Queue<Func<HttpRequestSpec, HttpResult>>()); _routes.Add(route); }
        route.Replies.Enqueue(reply);
        return this;
    }

    public Task<HttpResult> SendAsync(HttpRequestSpec request, CancellationToken ct = default)
    {
        Requests.Add(request);
        var url = request.Url.ToString();
        var route = _routes.Where(r => url.StartsWith(r.Prefix, StringComparison.Ordinal)).OrderByDescending(r => r.Prefix.Length).FirstOrDefault();
        if (route.Replies == null || route.Replies.Count == 0)
            throw new InvalidOperationException($"FakeHttp: no reply for {request.Method} {url}");
        // The last reply repeats, so a route answered once serves every later call.
        var reply = route.Replies.Count > 1 ? route.Replies.Dequeue() : route.Replies.Peek();
        return Task.FromResult(reply(request));
    }

    private static IReadOnlyDictionary<string, string> Lower(IReadOnlyDictionary<string, string>? h) =>
        h == null ? new Dictionary<string, string>() : h.ToDictionary(kv => kv.Key.ToLowerInvariant(), kv => kv.Value);
}

/// The proxy setting holds only scheme, host and port. WebProxy ignores a user:password in the URL, and the
/// setting is stored as plain text, so credentials there would do nothing but sit on disk.
public static class ProxySetting
{
    /// The setting without any user:password; HadCredentials tells the caller to warn.
    public static (string Value, bool HadCredentials) Sanitize(string? raw)
    {
        var trimmed = raw?.Trim() ?? "";
        // Without a scheme ("user:pw@host:8080") the URL parser never sees the user info; drop it by hand.
        if (!trimmed.Contains("://") && trimmed.LastIndexOf('@') is var at and >= 0)
            return (trimmed[(at + 1)..], true);
        if (trimmed.Length == 0 || !Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) || uri.UserInfo.Length == 0)
            return (trimmed, false);
        var clean = new UriBuilder(uri) { UserName = "", Password = "" }.Uri.GetLeftPart(UriPartial.Authority);
        return (clean, true);
    }
}
