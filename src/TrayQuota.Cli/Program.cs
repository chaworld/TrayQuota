using System.Reflection;
using System.Text;
using TrayQuota.Core.Cli;

namespace TrayQuota.Cli;

public static class Program
{
    public const string Help = """
        Usage: trayquota [provider]

        Print the usage TrayQuota last fetched, as openusage.limits.v2 JSON, and exit. The app refreshes
        on its own schedule; this command never refreshes or signs in.

        provider      An account id (codex@1a2b3c4d) or a provider kind (claude, codex) for every
                      account of that kind. Omit it for every account.

        Options:
          -v, --version
          -h, --help

        Exit codes: 0 printed, 2 bad arguments or unknown provider, 4 nothing fetched yet.
        """;

    public static int Main(string[] args) => Run(args, Console.Out, Console.Error, DateTimeOffset.UtcNow);

    public static int Run(string[] args, TextWriter stdout, TextWriter stderr, DateTimeOffset now)
    {
        try { Console.OutputEncoding = new UTF8Encoding(false); } catch (IOException) { }
        string? provider = null;
        bool help = false, version = false, force = false;
        foreach (var a in args)
        {
            switch (a)
            {
                case "-h" or "--help": help = true; break;
                case "-v" or "--version": version = true; break;
                case "--force": force = true; break;
                default:
                    if (a.StartsWith('-')) return Fail(stderr, $"Unknown option: {a}\nRun 'trayquota --help' for usage.", 2);
                    if (provider != null) return Fail(stderr, "Only one provider can be requested at a time.\nRun 'trayquota --help' for usage.", 2);
                    provider = a.ToLowerInvariant();
                    break;
            }
        }
        if (help) { stdout.WriteLine(Help); return 0; }
        if (version)
        {
            var v = typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0];
            stdout.WriteLine(v != null ? $"trayquota {v}" : "trayquota (development build)");
            return 0;
        }
        if (force) stderr.WriteLine("trayquota: --force does nothing; the command prints what the app last fetched");
        try
        {
            var result = UsageReader.ReadStored(provider, now);
            stdout.WriteLine(result.Json);
            if (!result.HasSnapshots) return Fail(stderr, "nothing fetched yet; open TrayQuota and add or refresh an account", 4);
            return 0;
        }
        catch (UnknownProviderException e) { return Fail(stderr, e.Message, 2); }
        catch (Exception e) { return Fail(stderr, e.Message, 4); }
    }

    private static int Fail(TextWriter stderr, string message, int code)
    {
        stderr.WriteLine($"trayquota: {message}");
        return code;
    }
}
