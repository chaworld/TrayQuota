using OpenUsage.Core.Dashboard;
using OpenUsage.Core.Models;
using OpenUsage.Core.Storage;

namespace OpenUsage.Core.Engine;

/// Turns the engine's snapshots into the dashboard's accounts and rows, in the user's order.
public static class DashboardBuilder
{
    public static IReadOnlyList<DashboardAccount> Accounts(RefreshEngine engine, LayoutStore layout, AppSettings settings, bool includeHidden = false)
    {
        var list = new List<DashboardAccount>();
        foreach (var account in engine.Accounts)
        {
            var runtime = engine.Runtime(account.CardId);
            if (runtime == null) continue;
            var snapshot = engine.Snapshot(account.CardId);
            var rows = new List<MetricRow>();
            foreach (var d in layout.Ordered(account.CardId, runtime.Provider.Descriptors(account)))
            {
                if (MetricRow.From(account.CardId, d, snapshot, settings.ShowUsageAs, settings.ResetTimes, settings.Limits) is not { } row) continue;
                if (!includeHidden && layout.IsHidden(row.Id)) continue;
                rows.Add(row);
            }
            list.Add(new DashboardAccount(account, snapshot, rows, engine.Problem(account.CardId), engine.IsRefreshing(account.CardId)));
        }
        return list;
    }
}
