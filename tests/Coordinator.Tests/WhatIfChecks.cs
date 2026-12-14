using XivSyncManager;
using static CoordinatorTests.EngineSeamChecks;

namespace CoordinatorTests;

internal static class WhatIfChecks
{
    internal static void Run(Action<bool, string> assert)
    {
        var policy = new DuplicatePolicy(() => 0);
        var config = new Configuration { AutomaticManagement = true };
        config.PreferredProviders["Bea@2"] = SyncProvider.PlayerSync;
        var pairs = new[]
        {
            Route(SyncProvider.PlayerSync, "Ann@1", true), Route(SyncProvider.Snowcloak, "Ann@1", true),
            Route(SyncProvider.PlayerSync, "Bea@2", true), Route(SyncProvider.Snowcloak, "Bea@2", true),
            Route(SyncProvider.Snowcloak, "Cid@3", true),
        };
        ProviderStatus[] providers = [Status(SyncProvider.PlayerSync, true), Status(SyncProvider.Snowcloak, true)];
        var visible = new HashSet<string>();
        var livePauses = policy.GetAutomaticPauses(pairs, config, providers, visible);
        var before = policy.Decisions.ToDictionary(e => e.Key, e => e.Value);

        var snowFirst = DecisionPreview.Preview(policy, 0, pairs, config, providers, visible,
            c => c.Priority = [SyncProvider.Snowcloak, SyncProvider.PlayerSync, SyncProvider.Lightless], p => p.ResetSelections());
        assert(snowFirst.Count == 1 && snowFirst[0] == new RouteChange("Ann@1", SyncProvider.PlayerSync, SyncProvider.Snowcloak),
            "What-if: a priority swap moves only characters without a preference or a single route");
        assert(config.Priority[0] == SyncProvider.PlayerSync, "What-if: the preview never edits the live settings");
        assert(policy.Decisions.Count == before.Count && policy.Decisions.All(e => before[e.Key] == e.Value),
            "What-if: the preview never edits the live engine");
        assert(policy.GetAutomaticPauses(pairs, config, providers, visible).SetEquals(livePauses),
            "What-if: the live engine keeps the same pauses after a preview");

        var prefer = DecisionPreview.Preview(policy, 0, pairs, config, providers, visible,
            c => c.PreferredProviders["Bea@2"] = SyncProvider.Snowcloak, p => p.ForgetSelection("Bea@2"));
        assert(prefer.Count == 1 && prefer[0].Identity == "Bea@2" && prefer[0].To == SyncProvider.Snowcloak,
            "What-if: a preference change previews just that character");

        var none = DecisionPreview.Preview(policy, 0, pairs, config, providers, visible, _ => { });
        assert(none.Count == 0, "What-if: no change previews no moves");
        assert(DecisionPreview.Summarize(none, id => id) == "No character would change sync.", "What-if: empty summary");
        assert(DecisionPreview.Summarize(snowFirst, _ => "Ann").Contains("Ann: PlayerSync -> Snowcloak"),
            "What-if: summary names the character and both syncs");
    }
}
