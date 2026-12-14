using XivSyncManager;

namespace CoordinatorTests;

// The engine must decide from route state alone, with no reflection adapter behind the pairs.
internal static class EngineSeamChecks
{
    internal static PairSnapshot Route(SyncProvider provider, string identity, bool connected, bool online = true,
        bool ownPaused = false, bool localHolds = false) => new()
    {
        Provider = provider, Key = $"{provider}|seam|{identity}", Uid = identity, Label = identity, Ident = identity,
        CharacterIdentity = identity, Online = online, OwnPaused = ownPaused, Permissions = "0", PauseReason = "",
        RouteConnected = connected, RouteLocalHolds = localHolds,
    };

    internal static ProviderStatus Status(SyncProvider provider, bool connected) =>
        new() { Provider = provider, Connected = connected, Description = "" };

    internal static void Run(Action<bool, string> assert)
    {
        var ticks = 0L;
        var policy = new DuplicatePolicy(() => ticks);
        var config = new Configuration { AutomaticManagement = true };
        var pairs = new[] { Route(SyncProvider.PlayerSync, "Seam@1", true), Route(SyncProvider.Snowcloak, "Seam@1", true) };
        var paused = policy.GetAutomaticPauses(pairs, config,
            [Status(SyncProvider.PlayerSync, true), Status(SyncProvider.Snowcloak, true)], new HashSet<string>());
        assert(policy.SelectedProvider("Seam@1") == SyncProvider.PlayerSync, "Seam: engine ranks routes without an adapter");
        assert(paused.SetEquals([pairs[1].Key]), "Seam: engine pauses the backup route without an adapter");
        var down = new[] { Route(SyncProvider.PlayerSync, "Seam@1", false), pairs[1] };
        ticks += System.Diagnostics.Stopwatch.Frequency * 6;
        policy.GetAutomaticPauses(down, config,
            [Status(SyncProvider.PlayerSync, false), Status(SyncProvider.Snowcloak, true)], new HashSet<string>());
        ticks += System.Diagnostics.Stopwatch.Frequency * 6;
        policy.GetAutomaticPauses(down, config,
            [Status(SyncProvider.PlayerSync, false), Status(SyncProvider.Snowcloak, true)], new HashSet<string>());
        assert(policy.DecisionFor("Seam@1") is { Reason: SelectionReason.FailedOver, Provider: SyncProvider.Snowcloak },
            "Seam: route state alone drives failover");
    }
}
