using System.Diagnostics;
using XivSyncManager;
using static CoordinatorTests.EngineSeamChecks;

namespace CoordinatorTests;

internal static class SelfHealChecks
{
    internal static void Run(Action<bool, string> assert)
    {
        foreach (var heal in new[] { true, false })
        {
            var ticks = 0L;
            var policy = new DuplicatePolicy(() => ticks);
            var config = new Configuration { AutomaticManagement = true, KeepFallbackUntilReentry = false, StabilizeUnstableRoutes = heal };
            long S(double s) => (long)(s * Stopwatch.Frequency);
            var notices = 0;
            void Pass(bool up)
            {
                policy.GetAutomaticPauses([Route(SyncProvider.PlayerSync, "Flap@9", up), Route(SyncProvider.Snowcloak, "Flap@9", true)],
                    config, [Status(SyncProvider.PlayerSync, up), Status(SyncProvider.Snowcloak, true)], new HashSet<string>());
                notices += policy.NewlyStabilized.Count;
            }
            Pass(true);
            for (var bounce = 0; bounce < 4; bounce++)
            {
                ticks += S(1); Pass(false); ticks += S(6); Pass(false);
                ticks += S(20); Pass(true);
            }
            if (heal)
            {
                assert(policy.RouteChanges("Flap@9") == 3, "Self-heal: switching stops at the flap threshold");
                assert(policy.DecisionFor("Flap@9") is { Reason: SelectionReason.Stabilized, Provider: SyncProvider.Snowcloak },
                    "Self-heal: the flapping route is held on its current sync");
                assert(notices == 1, "Self-heal: the user is told once, not on every pass");
                assert(policy.DecisionFor("Flap@9")!.Value.Explain(policy.IsFlapping("Flap@9")).StartsWith("Held on Snowcloak"),
                    "Self-heal: Why explains the hold");
                ticks += S(11 * 60); Pass(true);
                assert(policy.SelectedProvider("Flap@9") == SyncProvider.PlayerSync && !policy.IsStabilized("Flap@9"),
                    "Self-heal: the hold releases once the switches age out");
                ticks += S(1); Pass(false); ticks += S(6); Pass(false); ticks += S(20); Pass(true);
                assert(notices == 1, "Self-heal: a released route does not re-notify until it flaps again");
            }
            else
            {
                assert(policy.RouteChanges("Flap@9") > 3 && notices == 0, "Self-heal: off follows every reconnect");
            }
        }
    }
}
