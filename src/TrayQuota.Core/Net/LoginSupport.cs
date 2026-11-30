using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Web;

namespace TrayQuota.Core.Net;

public sealed record PkcePair(string Verifier, string Challenge, string State)
{
    public static PkcePair Create()
    {
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        return new(verifier, challenge, Base64Url(RandomNumberGenerator.GetBytes(16)));
    }

    public static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

public static class BrowserLauncher
{
    /// Opens the URL in the default browser. Tests replace it.
    public static Action<Uri> Open { get; set; } = url =>
        Process.Start(new ProcessStartInfo(url.ToString()) { UseShellExecute = true });
}

/// A one-shot HTTP listener on 127.0.0.1 that waits for an OAuth redirect and returns its query string.
public sealed class LoopbackServer : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly string _path;
    public int Port { get; }

    private LoopbackServer(int port, string path, string host)
    {
        Port = port;
        _path = path;
        _listener.Prefixes.Add($"http://{host}:{port}/");
        _listener.Start();
    }

    /// Starts on `port`, or on a free port when null. `host` is what the redirect URI names (localhost or 127.0.0.1).
    public static LoopbackServer Start(int? port = null, string path = "/callback", string host = "localhost")
    {
        var p = port ?? FreePort();
        try { return new LoopbackServer(p, path, host); }
        catch (HttpListenerException e) { throw new LoginException($"Could not start the sign-in callback: {e.Message}"); }
    }

    public string RedirectUri(string host = "localhost") => $"http://{host}:{Port}{_path}";

    /// Waits for the redirect that carries xpectedState and returns its query parameters, after answering the
    /// browser with a short page. Requests from other machines, other paths or without the right state are refused
    /// and the wait goes on, so a stray or hostile request can't end the sign-in.
    public async Task<IReadOnlyDictionary<string, string>> WaitAsync(string expectedState, CancellationToken ct)
    {
        using var reg = ct.Register(() => { try { _listener.Stop(); } catch { } });
        while (true)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener.GetContextAsync().ConfigureAwait(false); }
            catch when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
            // Path and parameter names only: the values hold the authorization code.
            AppLog.Info($"sign-in callback on port {Port}: {ctx.Request.Url?.AbsolutePath} [{string.Join(",", ctx.Request.QueryString.AllKeys)}]");
            // http://localhost:port/ listens on every interface; only this machine may answer.
            if (ctx.Request.RemoteEndPoint is not { } remote || !IPAddress.IsLoopback(remote.Address))
            {
                ctx.Response.Abort();
                continue;
            }
            if (ctx.Request.Url?.AbsolutePath != _path)
            {
                ctx.Response.StatusCode = 404;
                ctx.Response.Close();
                continue;
            }
            var q = HttpUtility.ParseQueryString(ctx.Request.Url.Query);
            var dict = q.AllKeys.Where(k => k != null).ToDictionary(k => k!, k => q[k] ?? "");
            if (!dict.TryGetValue("state", out var state) || state != expectedState)
            {
                AppLog.Warn($"sign-in callback on port {Port} ignored: wrong or missing state");
                ctx.Response.StatusCode = 400;
                ctx.Response.Close();
                continue;
            }
            var ok = !dict.ContainsKey("error");
            var html = Encoding.UTF8.GetBytes(
                $"<html><body style='font-family:Segoe UI;text-align:center;padding-top:80px'><h2>{(ok ? "Signed in to TrayQuota" : "Sign-in failed")}</h2><p>You can close this tab.</p></body></html>");
            ctx.Response.ContentType = "text/html; charset=utf-8";
            ctx.Response.OutputStream.Write(html);
            ctx.Response.Close();
            return dict;
        }
    }

    public static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    public void Dispose()
    {
        try { _listener.Close(); } catch { }
    }
}

public enum DevicePollState { Pending, SlowDown, Complete, Failed }

public sealed record DevicePoll<T>(DevicePollState State, T? Value = default, string? Message = null)
{
    public static DevicePoll<T> Pending() => new(DevicePollState.Pending);
    public static DevicePoll<T> SlowDown() => new(DevicePollState.SlowDown);
    public static DevicePoll<T> Done(T value) => new(DevicePollState.Complete, value);
    public static DevicePoll<T> Fail(string message) => new(DevicePollState.Failed, Message: message);
}

/// Port of DeviceCodePoller: polls until complete, slowing down by 5s when asked, until expiresIn.
public static class DeviceCodePoller
{
    public static async Task<T> PollAsync<T>(TimeSpan interval, TimeSpan expiresIn, Func<Task<DevicePoll<T>>> request, CancellationToken ct,
        Func<TimeSpan, CancellationToken, Task>? sleep = null)
    {
        sleep ??= Task.Delay;
        var deadline = DateTimeOffset.UtcNow + expiresIn;
        var delay = interval < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : interval;
        ProviderException? networkError = null;
        while (DateTimeOffset.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            DevicePoll<T> result;
            try { result = await request().ConfigureAwait(false); networkError = null; }
            catch (ProviderException e) when (e.Kind is ProviderErrorKind.Offline or ProviderErrorKind.Unreachable)
            {
                networkError = e;
                result = DevicePoll<T>.Pending();
            }
            switch (result.State)
            {
                case DevicePollState.SlowDown: delay += TimeSpan.FromSeconds(5); break;
                case DevicePollState.Complete: return result.Value!;
                case DevicePollState.Failed: throw new LoginException(result.Message ?? "Sign-in failed.");
            }
            var left = deadline - DateTimeOffset.UtcNow;
            await sleep(delay < left ? delay : (left > TimeSpan.Zero ? left : TimeSpan.Zero), ct).ConfigureAwait(false);
        }
        throw (Exception?)networkError ?? new LoginException("Device sign-in expired.");
    }
}

public static class OAuthResponses
{
    /// Parses a standard token response (access_token, refresh_token, expires_in).
    public static OAuthGrant ParseGrant(HttpResult r, DateTimeOffset now)
    {
        var j = r.Json() as JsonObject ?? throw LoginException.Invalid();
        var access = (string?)j["access_token"] ?? throw LoginException.Invalid();
        var refresh = (string?)j["refresh_token"];
        DateTimeOffset? exp = j["expires_in"] is JsonValue v && v.TryGetValue<double>(out var secs) ? now.AddSeconds(secs) : null;
        return new OAuthGrant(access, refresh, exp);
    }

    /// An OAuth `error` value fit to show: a plain code like access_denied, else a generic word, so a forged
    /// callback can't put its own text in the UI or the log.
    public static string SafeError(string? error) =>
        error != null && System.Text.RegularExpressions.Regex.IsMatch(error, "^[a-z0-9_.-]{1,64}$") ? error : "unknown_error";

    /// The OAuth `error` code in a JSON body, like invalid_grant.
    public static string? ErrorCode(HttpResult r) => (r.Json() as JsonObject)?["error"] is JsonValue e && e.TryGetValue<string>(out var s) ? s : null;

    /// Payload of a JWT (no signature check), or null.
    public static JsonObject? JwtPayload(string jwt)
    {
        var parts = jwt.Split('.');
        if (parts.Length < 2) return null;
        var p = parts[1].Replace('-', '+').Replace('_', '/');
        p = p.PadRight(p.Length + (4 - p.Length % 4) % 4, '=');
        try { return JsonNode.Parse(Convert.FromBase64String(p)) as JsonObject; }
        catch { return null; }
    }

    /// The code from a pasted value: a bare code, "code#state", or a full redirect URL with ?code=&state=.
    public static string CodeFromPasted(string pasted, string expectedState)
    {
        var value = pasted.Trim();
        if (Uri.TryCreate(value, UriKind.Absolute, out var url) && !string.IsNullOrEmpty(url.Query))
        {
            var q = HttpUtility.ParseQueryString(url.Query);
            var st = q["state"];
            if (st != expectedState) throw LoginException.InvalidState();
            return q["code"] ?? throw new LoginException("The authorization code was invalid.");
        }
        // code#state (Claude's page) must carry this sign-in's state; a bare code is accepted like upstream does.
        var hash = value.IndexOf('#');
        if (hash >= 0)
        {
            if (value[(hash + 1)..] != expectedState) throw LoginException.InvalidState();
            value = value[..hash];
        }
        if (value.Length == 0) throw new LoginException("The authorization code was invalid.");
        return value;
    }
}
