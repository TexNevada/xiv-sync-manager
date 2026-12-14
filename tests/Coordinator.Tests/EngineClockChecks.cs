using System.Diagnostics;
using XivSyncManager;

namespace CoordinatorTests;

internal static class EngineClockChecks
{
    internal static void Run(Action<bool, string> assert)
    {
        Environment.Reset();
        var primary = new Environment(SyncProvider.PlayerSync);
        var backup = new Environment(SyncProvider.Snowcloak);
        _ = primary.Adapter.Refresh(Plugin.PluginInterface.InstalledPlugins).ToList();
        _ = backup.Snapshot();
        var state = new Configuration { AutomaticManagement = true };
        var visible = new HashSet<string>();
        PairSnapshot Make(Environment source) => new()
        {
            Provider = source.Adapter.Provider, Key = $"{source.Adapter.Provider}|clock|Flap@1", Uid = "Flap@1",
            Label = "Flap@1", Ident = "Flap@1", CharacterIdentity = "Flap@1", Online = true,
            Permissions = "0", PauseReason = "", Adapter = source.Adapter,
        };
        var pairs = new List<PairSnapshot> { Make(primary), Make(backup) };
        var ticks = 0L;
        long Seconds(double s) => (long)(s * Stopwatch.Frequency);
        var policy = new DuplicatePolicy(() => ticks);
        void Pass(bool primaryUp)
        {
            var up = new ProviderStatus { Provider = SyncProvider.PlayerSync, Connected = primaryUp, Description = "" };
            var down = new ProviderStatus { Provider = SyncProvider.Snowcloak, Connected = true, Description = "" };
            // Disconnected adapters are not candidates, mirroring the real adapter state.
            primary.Api.IsConnected = primaryUp;
            _ = primary.Adapter.Refresh(Plugin.PluginInterface.InstalledPlugins).ToList();
            policy.GetAutomaticPauses(pairs, state, [up, down], visible);
        }

        Pass(primaryUp: true);
        assert(policy.SelectedProvider("Flap@1") == SyncProvider.PlayerSync, "Clock: primary wins while connected");
        Pass(primaryUp: false);
        ticks += Seconds(5);
        Pass(primaryUp: false);
        assert(policy.IsWaitingForReconnect("Flap@1"), "Clock: exactly 5s offline is still inside the grace window");
        ticks += Seconds(0.01);
        Pass(primaryUp: false);
        assert(policy.DecisionFor("Flap@1") is { Reason: SelectionReason.FailedOver, Provider: SyncProvider.Snowcloak },
            "Clock: just past 5s the engine fails over deterministically");
        assert(!policy.IsFlapping("Flap@1"), "Flap: one switch is not flapping");

        ticks += Seconds(30);
        Pass(primaryUp: true);
        assert(policy.SelectedProvider("Flap@1") == SyncProvider.Snowcloak && policy.RouteChanges("Flap@1") == 1,
            "Flap: a pinned fallback does not switch back, so it cannot flap");

        state.KeepFallbackUntilReentry = false;
        for (var bounce = 0; bounce < 2; bounce++)
        {
            ticks += Seconds(30);
            Pass(primaryUp: true);
            ticks += Seconds(1);
            Pass(primaryUp: false);
            ticks += Seconds(6);
            Pass(primaryUp: false);
        }
        assert(policy.IsFlapping("Flap@1"), "Flap: repeated switches within 10 minutes mark the route unstable");
        assert(policy.FlappingCount == 1, "Flap: the unstable count covers each flapping character once");
        assert(policy.RouteChanges("Flap@1") >= 3, "Flap: route changes are counted");

        ticks += Seconds(11 * 60);
        Pass(primaryUp: true);
        assert(!policy.IsFlapping("Flap@1"), "Flap: switches older than 10 minutes age out");

        policy.ForgetSelection("Flap@1");
        assert(policy.RouteChanges("Flap@1") == 0, "Flap: forgetting a character clears its history");

        var flapping = new SelectionDecision(SelectionReason.Priority, SyncProvider.PlayerSync, null, 2);
        assert(flapping.Explain(unstable: true).EndsWith("This route has switched 3+ times in 10 minutes and may drop again."),
            "Why warns when the route is unstable");
        assert(!flapping.Explain().Contains("switched"), "Why stays quiet for stable routes");
        primary.Api.IsConnected = true;
        _ = primary.Adapter.Refresh(Plugin.PluginInterface.InstalledPlugins).ToList();
    }
}
