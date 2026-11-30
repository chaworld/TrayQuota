using System.Net;
using System.Text;
using TrayQuota.Core.Net;

namespace TrayQuota.Core.Tests;

/// NetHttp follows redirects by hand: same scheme, host and port only, never carrying a body to another host.
public sealed class RedirectTests : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly int _port = LoopbackServer.FreePort();
    private readonly List<(string Method, string Host, string Path, string Body)> _seen = new();
    private readonly CancellationTokenSource _stop = new();

    public RedirectTests()
    {
        // One server under two names: 127.0.0.1 and localhost are different hosts to the redirect rule.
        _listener.Prefixes.Add($"http://127.0.0.1:{_port}/");
        _listener.Prefixes.Add($"http://localhost:{_port}/");
        _listener.Start();
        _ = Task.Run(Serve);
    }

    private async Task Serve()
    {
        while (!_stop.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener.GetContextAsync(); } catch { return; }
            var path = ctx.Request.Url!.AbsolutePath;
            using (var reader = new StreamReader(ctx.Request.InputStream))
                lock (_seen) _seen.Add((ctx.Request.HttpMethod, ctx.Request.Url.Host, path, reader.ReadToEnd()));
            var parts = path.Trim('/').Split('/');
            if (parts[0] == "go")
            {
                ctx.Response.StatusCode = int.Parse(parts[1]);
                ctx.Response.RedirectLocation = Uri.UnescapeDataString(parts[2]);
            }
            else if (parts[0] == "loop")
            {
                ctx.Response.StatusCode = 302;
                ctx.Response.RedirectLocation = $"/loop/{int.Parse(parts[1]) + 1}";
            }
            else ctx.Response.OutputStream.Write("done"u8);
            ctx.Response.Close();
        }
    }

    private string Url(string host, string path) => $"http://{host}:{_port}{path}";
    private static string Go(int status, string to) => $"/go/{status}/{Uri.EscapeDataString(to)}";
    private static HttpRequestSpec Post(string url) => new("POST", new Uri(url), new Dictionary<string, string> { ["Content-Type"] = "text/plain" }, Encoding.UTF8.GetBytes("secret"));

    [Fact]
    public async Task A307OnTheSameHost_KeepsThePostAndItsBody()
    {
        var r = await new NetHttp().SendAsync(Post(Url("127.0.0.1", Go(307, "/end"))));

        Assert.Equal((200, "done"), (r.Status, r.Text));
        Assert.Equal(("POST", "secret"), (_seen[1].Method, _seen[1].Body));
    }

    [Fact]
    public async Task A303_ContinuesAsAGetWithoutTheBody()
    {
        var r = await new NetHttp().SendAsync(Post(Url("127.0.0.1", Go(303, "/end"))));

        Assert.Equal(200, r.Status);
        Assert.Equal(("GET", "", "/end"), (_seen[1].Method, _seen[1].Body, _seen[1].Path));
    }

    [Fact]
    public async Task ARedirectToAnotherHost_IsReturnedUnfollowed()
    {
        var r = await new NetHttp().SendAsync(Post(Url("127.0.0.1", Go(307, Url("localhost", "/end")))));

        Assert.Equal(307, r.Status);
        Assert.Single(_seen);
    }

    [Fact]
    public async Task RedirectsStopAfterFiveHops()
    {
        var r = await new NetHttp().SendAsync(HttpRequestSpec.Get(Url("127.0.0.1", "/loop/0")));

        Assert.Equal(302, r.Status);
        Assert.Equal(6, _seen.Count);
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { _listener.Close(); } catch { }
    }
}
