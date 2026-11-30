using OpenUsage.Core.Models;

namespace OpenUsage.Core.Dashboard;

/// Port of MenuBarContent.swift: what the tray icon and its tooltip show.
public sealed record TrayItem(string Id, Account Account, string Label, string ShortLabel, string Value, MetricRow Row);

public sealed record TrayContent(IReadOnlyList<TrayItem> Items, int Overflow)
{
    private static readonly HashSet<string> GenericWords = ["models", "bot", "usage"];
    public static readonly TrayContent Empty = new([], 0);

    public bool IsEmpty => Items.Count == 0;

    /// maxItems 0 = icon only.
    public static TrayContent Build(PriorityBoard board, int maxItems, bool alwaysShows)
    {
        if (maxItems <= 0) return Empty;
        var counted = alwaysShows
            ? board.Pinned.Select(p => (p.Account, p.Row)).Concat(board.Attention.Concat(board.UseItOrLoseIt).Select(i => (i.Account, i.Row))).ToList()
            : board.RunningOut.Select(i => (i.Account, i.Row)).ToList();
        var usedUp = alwaysShows ? board.UsedUp.Select(i => (i.Account, i.Row)).ToList() : [];
        var shown = counted.Concat(usedUp).Take(maxItems)
            .Select(x => new TrayItem(x.Row.Id, x.Account, x.Row.Title, ShortLabel(x.Row.Title), x.Row.TrayValue, x.Row)).ToList();
        return new(shown, Math.Max(0, counted.Count - shown.Count));
    }

    public static string ShortLabel(string label)
    {
        var words = label.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (words.Count <= 1 || !GenericWords.Contains(words[^1].ToLowerInvariant())) return label;
        words.RemoveAt(words.Count - 1);
        return string.Join(' ', words);
    }

    /// The tooltip: one line per item, then "+N more". Windows caps NotifyIcon text at 127 chars.
    public string Tooltip(string appName = "OpenUsage")
    {
        if (IsEmpty) return appName;
        var lines = Items.Select(i => $"{i.Account.Kind.DisplayName()} {Formatters.Text(i.ShortLabel)} {i.Value}").ToList();
        if (Overflow > 0) lines.Add(Formatters.L($"+{Overflow} more", $"還有 {Overflow} 項"));
        var text = string.Join("\n", lines);
        return text.Length <= 127 ? text : text[..124] + "...";
    }

    /// The icon's number: the first item's percent left (the most urgent), or null for the plain app icon.
    public int? IconPercent => Items.Count == 0 || Items[0].Row.PercentLeft is not { } p ? null : (int)Math.Round(p);
}
