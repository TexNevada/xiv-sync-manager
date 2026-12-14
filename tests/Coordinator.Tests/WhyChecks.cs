using XivSyncManager;

namespace CoordinatorTests;

internal static class WhyChecks
{
    internal static void Run(Action<bool, string> assert)
    {
        Environment.Reset();
        var primary = new Environment(SyncProvider.PlayerSync);
        var backup = new Environment(SyncProvider.Snowcloak);
        _ = primary.Snapshot();
        _ = backup.Snapshot();
        var statuses = new[] { primary.Adapter.Status, backup.Adapter.Status };
        var state = new Configuration { AutomaticManagement = true };
        var visible = new HashSet<string>();
        PairSnapshot Make(Environment source, string identity, bool otherPaused = false) => new()
        {
            Provider = source.Adapter.Provider, Key = $"{source.Adapter.Provider}|why|{identity}", Uid = identity,
            Label = identity, Ident = identity, CharacterIdentity = identity, Online = true, OtherPaused = otherPaused,
            Permissions = "0", PauseReason = "", Adapter = source.Adapter,
        };
        var pairs = new List<PairSnapshot>
        {
            Make(primary, "Both@1"), Make(backup, "Both@1"),
            Make(primary, "Solo@1", otherPaused: true), Make(backup, "Solo@1"),
            Make(primary, "None@1", otherPaused: true), Make(backup, "None@1", otherPaused: true),
        };
        var policy = new DuplicatePolicy();
        policy.GetAutomaticPauses(pairs, state, statuses, visible);

        var both = policy.DecisionFor("Both@1");
        assert(both is { Reason: SelectionReason.Priority, Provider: SyncProvider.PlayerSync, Candidates: 2 }
            && both.Value.Explain().Contains("PlayerSync") && both.Value.Explain().Contains("priority"),
            "Why explains a priority win and names the active sync");
        var solo = policy.DecisionFor("Solo@1");
        assert(solo is { Reason: SelectionReason.OnlyRoute, Provider: SyncProvider.Snowcloak },
            "Why explains that the only usable route was chosen");
        assert(policy.DecisionFor("None@1") is { Reason: SelectionReason.NoUsableRoute },
            "Why explains when no sync can serve a character");

        state.PreferredProviders["Both@1"] = SyncProvider.Snowcloak;
        policy.GetAutomaticPauses(pairs, state, statuses, visible);
        assert(policy.DecisionFor("Both@1") is { Reason: SelectionReason.Preferred, Provider: SyncProvider.Snowcloak },
            "Why explains a preferred-sync win");

        var failover = new SelectionDecision(SelectionReason.FailedOver, SyncProvider.Lightless, SyncProvider.PlayerSync, 1);
        assert(failover.Explain() == "Active on Lightless Sync because PlayerSync was offline for more than 5s.",
            "Why names both syncs when failing over");
        var kept = new SelectionDecision(SelectionReason.KeptFallback, SyncProvider.Lightless, SyncProvider.PlayerSync, 2);
        assert(kept.Explain().Contains("Lightless Sync") && kept.Explain().Contains("PlayerSync dropped")
            && kept.Explain().Contains("leaves Nearby"), "Why explains a held fallback");

        state.AutomaticManagement = false;
        policy.GetAutomaticPauses(pairs, state, statuses, visible);
        assert(policy.DecisionFor("Both@1") == null, "Turning automatic management off clears every Why decision");
    }
}
