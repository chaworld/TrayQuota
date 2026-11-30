using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using OpenUsage.Core.Dashboard;
using OpenUsage.Core.Models;
using OpenUsage.Core.Storage;

namespace OpenUsage.App.UI;

/// The Priority and All Usage tabs.
public static class DashboardViews
{
    public static UIElement Priority(AppHost host, PanelWindow panel)
    {
        var now = DateTimeOffset.UtcNow;
        var board = host.Board;
        var s = new StackPanel();
        if (host.Engine.Accounts.Count == 0) return Empty(panel);
        if (board.Pinned.Count > 0)
        {
            s.Children.Add(Ui.Header("Pinned"));
            s.Children.Add(Ui.Card(Rows(board.Pinned.Select(p => PriorityRow(host, p.Account, p.Row, p.Item, now)))));
        }
        switch (board.Summary)
        {
            case BoardSummary.NoReportedLimits:
                s.Children.Add(Ui.Card(Ui.Stack(Ui.Text("No Reported Limits", weight: FontWeights.Medium),
                    Link("View All Usage", () => panel.ShowTab(DefaultTab.AllUsage)))));
                break;
            case BoardSummary.Unavailable:
                s.Children.Add(Notices(host, panel, board));
                break;
            case BoardSummary.AllClear or BoardSummary.Listed:
                if (board.Attention.Count > 0 || board.ShowsClearRow)
                {
                    s.Children.Add(Ui.Header("Running Out"));
                    s.Children.Add(Ui.Card(board.Attention.Count > 0
                        ? Rows(board.Attention.Select(i => PriorityRow(host, i.Account, i.Row, i, now)))
                        : ClearRow()));
                }
                if (board.UseItOrLoseIt.Count > 0)
                {
                    s.Children.Add(Ui.Header("Use It or Lose It"));
                    s.Children.Add(Ui.Card(Rows(board.UseItOrLoseIt.Select(i => PriorityRow(host, i.Account, i.Row, i, now)))));
                }
                if (board.Notices.Count > 0) s.Children.Add(Notices(host, panel, board));
                break;
        }
        if (board.Waiting.Count > 0)
        {
            var w = new StackPanel();
            foreach (var a in board.Waiting)
                w.Children.Add(Ui.Row(Ui.Text($"{a.Kind.DisplayName()}  ", 13, weight: FontWeights.SemiBold), Ui.Secondary("Waiting for usage…"), new Thickness(0, 4, 0, 4)));
            s.Children.Add(Ui.Card(w));
        }
        if (board.UsedUp.Count > 0)
        {
            s.Children.Add(Ui.Header("Used Up"));
            s.Children.Add(Ui.Card(Rows(board.UsedUp.Select(i => PriorityRow(host, i.Account, i.Row, i, now)))));
        }
        return s;
    }

    private static UIElement Empty(PanelWindow panel) => Ui.Card(Ui.Stack(
        Ui.Text("No Accounts Yet", 14, weight: FontWeights.SemiBold),
        Ui.Text("Add the AI coding accounts you use to see their usage limits here.", 12, Ui.P.Secondary, wrap: TextWrapping.Wrap),
        new Border { Height = 8 },
        Ui.Button("Add Account", () => panel.ShowScreen(Screen.Accounts), primary: true)), new Thickness(16));

    private static StackPanel Rows(IEnumerable<UIElement> rows)
    {
        var s = new StackPanel();
        var first = true;
        foreach (var r in rows)
        {
            if (!first) s.Children.Add(Ui.Separator());
            s.Children.Add(r);
            first = false;
        }
        return s;
    }

    private static UIElement ClearRow()
    {
        var check = new Border
        {
            Width = 30, Height = 30, CornerRadius = new CornerRadius(15), Background = Ui.B(Color.FromArgb(0x30, Palette.Green.R, Palette.Green.G, Palette.Green.B)),
            Child = new TextBlock { Text = "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), Foreground = Ui.B(Palette.Green), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        var text = Ui.Stack(Ui.Text("All Clear", 13, weight: FontWeights.Medium), Ui.Secondary("Nothing is running out."));
        text.Margin = new Thickness(10, 0, 0, 0);
        return Ui.Stack(Orientation.Horizontal, check, text);
    }

    private static UIElement Notices(AppHost host, PanelWindow panel, PriorityBoard board)
    {
        var s = new StackPanel();
        foreach (var n in board.Notices)
        {
            var name = Ui.Stack(Orientation.Horizontal, Ui.Text(n.Account.Kind.DisplayName() + "  ", 13, weight: FontWeights.SemiBold), Ui.Secondary(n.Account.Label));
            var fix = Ui.Button("Fix", () => panel.OpenAccount(n.Account));
            s.Children.Add(Ui.Row(name, fix, new Thickness(0, 2, 0, 0)));
            s.Children.Add(new TextBlock { Text = n.Message, FontSize = 11.5, Foreground = Ui.B(Palette.Amber), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 6) });
        }
        return Ui.Stack(Ui.Header("Needs Attention"), Ui.Card(s));
    }

    /// Gauge · provider + metric · amount + note.
    private static UIElement PriorityRow(AppHost host, Account account, MetricRow row, PriorityItem? item, DateTimeOffset now)
    {
        var color = row.MeterState(now) == MeterState.Spent ? Palette.Red : Palette.Of(row.Severity);
        var gauge = Gauge(row.IsBounded ? row.RemainingFraction : 1, color, row.IsBounded ? $"{Math.Round(row.RemainingFraction * 100)}" : "");
        var title = Ui.Stack(
            Ui.Text(row.Title, 13, weight: FontWeights.Medium),
            Ui.Secondary($"{account.Kind.DisplayName()} · {account.Label}"));
        title.Margin = new Thickness(10, 0, 8, 0);
        var note = item?.Note(now) ?? row.ResetText(now);
        var right = Ui.Stack(Ui.Text(row.AmountText, 12.5), Ui.Secondary(note ?? ""));
        right.HorizontalAlignment = HorizontalAlignment.Right;
        foreach (var c in right.Children.OfType<TextBlock>()) c.HorizontalAlignment = HorizontalAlignment.Right;
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(gauge);
        Grid.SetColumn(title, 1); g.Children.Add(title);
        Grid.SetColumn(right, 2); g.Children.Add(right);
        g.ToolTip = row.PaceTooltip(now) ?? row.ResetTooltip(now);
        g.ContextMenu = MetricMenu(host, account, row);
        g.Background = Brushes.Transparent;
        g.MouseLeftButtonUp += (_, _) => ToggleDisplay(host);
        return g;
    }

    private static Grid Gauge(double fraction, Color color, string label)
    {
        const double side = 32, stroke = 3.5;
        var g = new Grid { Width = side, Height = side };
        g.Children.Add(new Ellipse { Stroke = Ui.B(Ui.P.Track), StrokeThickness = stroke });
        if (fraction > 0.001)
        {
            var r = (side - stroke) / 2;
            var angle = Math.Min(fraction, 0.9999) * 2 * Math.PI;
            var center = new Point(side / 2, side / 2);
            var start = new Point(center.X, center.Y - r);
            var end = new Point(center.X + r * Math.Sin(angle), center.Y - r * Math.Cos(angle));
            var fig = new PathFigure { StartPoint = start, IsClosed = false };
            fig.Segments.Add(new ArcSegment(end, new Size(r, r), 0, angle > Math.PI, SweepDirection.Clockwise, true));
            g.Children.Add(new System.Windows.Shapes.Path { Data = new PathGeometry([fig]), Stroke = Ui.B(color), StrokeThickness = stroke, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
        }
        g.Children.Add(new TextBlock { Text = label, FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = Ui.B(Ui.P.Text), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        return g;
    }

    public static UIElement AllUsage(AppHost host, PanelWindow panel)
    {
        if (host.Engine.Accounts.Count == 0) return Empty(panel);
        var now = DateTimeOffset.UtcNow;
        var s = new StackPanel();
        foreach (var group in host.Dashboard.GroupBy(a => a.Account.Kind))
        {
            var card = new StackPanel();
            var multi = group.Count() > 1;
            var first = true;
            foreach (var a in group)
            {
                if (!first) card.Children.Add(new Border { Height = 1, Background = Ui.B(Ui.P.Separator), Margin = new Thickness(0, 8, 0, 8) });
                first = false;
                card.Children.Add(AccountHeader(host, panel, a, multi || a.Account.Organization != null));
                if (a.Problem != null || a.Snapshot?.Notice != null)
                    card.Children.Add(new TextBlock { Text = a.Problem ?? a.Snapshot!.Notice, FontSize = 11.5, Foreground = Ui.B(Palette.Amber), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 4) });
                if (a.Snapshot == null && a.Problem == null)
                    card.Children.Add(Ui.Secondary(a.Refreshing ? "Loading usage…" : "Waiting for usage…"));
                foreach (var row in a.Rows) card.Children.Add(MetricRowView(host, a.Account, row, now));
            }
            s.Children.Add(Ui.Card(card));
        }
        return s;
    }

    private static UIElement AccountHeader(AppHost host, PanelWindow panel, DashboardAccount a, bool showLabel)
    {
        var name = Ui.Stack(Orientation.Horizontal, Ui.Text(a.Account.Kind.DisplayName(), 14, weight: FontWeights.SemiBold));
        if (showLabel || !string.IsNullOrEmpty(a.Account.Label)) { var l = Ui.Secondary("  " + a.Account.Label, 11.5); name.Children.Add(l); }
        var plan = a.Snapshot?.Plan is { } p ? new Border
        {
            Background = Ui.B(Ui.P.Hover), CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 1, 6, 1),
            Child = Ui.Text(p, 11, Ui.P.Secondary),
        } : null;
        var header = Ui.Row(name, plan, new Thickness(0, 0, 0, 4));
        header.Background = Brushes.Transparent;
        header.ContextMenu = new ContextMenu();
        header.ContextMenu.Items.Add(Item("Refresh", () => _ = host.RefreshAsync(a.Account.CardId, force: true)));
        header.ContextMenu.Items.Add(Item("Account Settings…", () => panel.OpenAccount(a.Account)));
        if (a.Problem != null) header.ContextMenu.Items.Add(new MenuItem { Header = a.Problem, IsEnabled = false });
        return header;
    }

    /// Title · amount, the bar with its pace mark, then reset and pace.
    private static UIElement MetricRowView(AppHost host, Account account, MetricRow row, DateTimeOffset now)
    {
        var s = new StackPanel { Margin = new Thickness(0, 4, 0, 4), Background = Brushes.Transparent };
        var amount = Ui.Text(row.AmountText, 12.5);
        if (row.Descriptor.IsResetCount) amount.Foreground = Ui.B(Palette.Of(row.ExpirySeverity(now)));
        var pinned = host.Layout.IsPinned(row.Id);
        var title = Ui.Stack(Orientation.Horizontal, Ui.Text(row.Title, 12.5, Ui.P.Text));
        if (pinned) title.Children.Add(new TextBlock { Text = " ", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 10, Foreground = Ui.B(Ui.P.Secondary), VerticalAlignment = VerticalAlignment.Center });
        s.Children.Add(Ui.Row(title, amount));
        if (row.IsBounded && row.HasData)
        {
            var spent = row.MeterState(now) == MeterState.Spent;
            var color = spent ? Palette.Red : Palette.Of(row.Severity);
            var mark = host.Settings.Value.PaceMarks ? row.PaceMark(now) : null;
            s.Children.Add(Ui.Meter(row.Fraction, color, mark));
            var reset = row.ResetText(now) is { } r ? (r == Formatters.Imminent ? "Resets soon" : row.ResetDisplay == ResetDisplay.Relative ? $"Resets in {r}" : $"Resets {r}") : "";
            var pace = row.PaceTooltip(now) ?? "";
            var line = Ui.Row(Ui.Secondary(reset), Ui.Secondary(pace));
            line.ToolTip = row.ResetTooltip(now);
            line.Background = Brushes.Transparent;
            line.MouseLeftButtonUp += (_, e) =>
            {
                host.Settings.Update(x => x with { ResetTimes = x.ResetTimes == ResetDisplay.Relative ? ResetDisplay.Absolute : ResetDisplay.Relative });
                e.Handled = true;
            };
            s.Children.Add(line);
            amount.Cursor = Cursors.Hand;
            amount.MouseLeftButtonUp += (_, e) => { ToggleDisplay(host); e.Handled = true; };
        }
        else if (row.Descriptor.IsResetCount && row.Expiries.Count > 0)
        {
            s.Children.Add(Ui.Secondary("Next expires " + Formatters.CompactClock(row.Expiries.Min(), now)));
        }
        s.ContextMenu = MetricMenu(host, account, row);
        return s;
    }

    private static void ToggleDisplay(AppHost host) =>
        host.Settings.Update(x => x with { ShowUsageAs = x.ShowUsageAs == DisplayMode.Used ? DisplayMode.Remaining : DisplayMode.Used });

    private static ContextMenu MetricMenu(AppHost host, Account account, MetricRow row)
    {
        var m = new ContextMenu();
        var pinned = host.Layout.IsPinned(row.Id);
        m.Items.Add(Item(pinned ? "Unpin from Priority" : "Pin to Priority", () => host.Layout.SetPinned(row.Id, !pinned)));
        m.Items.Add(Item("Hide", () => host.Layout.SetHidden(row.Id, true)));
        m.Items.Add(new Separator());
        var descriptors = host.Engine.Runtime(account.CardId)?.Provider.Descriptors(account) ?? [];
        m.Items.Add(Item("Move Up", () => host.Layout.MoveMetric(account.CardId, descriptors, row.Descriptor.Key, -1)));
        m.Items.Add(Item("Move Down", () => host.Layout.MoveMetric(account.CardId, descriptors, row.Descriptor.Key, 1)));
        m.Items.Add(new Separator());
        m.Items.Add(Item("Refresh", () => _ = host.RefreshAsync(account.CardId, force: true)));
        return m;
    }

    public static MenuItem Item(string header, Action onClick)
    {
        var i = new MenuItem { Header = header };
        i.Click += (_, _) => onClick();
        return i;
    }

    public static TextBlock Link(string text, Action onClick)
    {
        var t = Ui.Text(text, 12, Ui.P.Accent);
        t.Cursor = Cursors.Hand;
        t.MouseLeftButtonUp += (_, _) => onClick();
        return t;
    }
}
