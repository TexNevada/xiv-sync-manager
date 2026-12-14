using System.Diagnostics;
using XivSyncManager;
using static CoordinatorTests.EngineSeamChecks;

namespace CoordinatorTests;

// Two XSM users paired on two syncs, with opposite priorities. Each engine sees the other's pauses
// only as OtherPaused, exactly as the sync plugins report it. There is no side channel.
internal static class AgreementChecks
{
    internal sealed class Side(string self, string peer, SyncProvider first, SyncProvider second, Func<long> clock)
    {
        internal readonly DuplicatePolicy Policy = new(clock);
        internal readonly Configuration Config = new()
        {
            AutomaticManagement = true, Priority = [first, second, SyncProvider.Lightless], KeepFallbackUntilReentry = false,
        };
        internal HashSet<SyncProvider> Paused = [];

        internal void Pass(Side other)
        {
            var pairs = new[] { SyncProvider.PlayerSync, SyncProvider.Snowcloak }.Select(p => new PairSnapshot
            {
                Provider = p, Key = $"{p}|peer|{peer}", Uid = peer, LocalUid = self, Label = peer, Ident = peer, CharacterIdentity = peer,
                Online = !other.Paused.Contains(p) && !Paused.Contains(p), Visible = true,
                OwnPaused = Paused.Contains(p), OtherPaused = other.Paused.Contains(p),
                Permissions = "0", PauseReason = "", RouteConnected = true, RouteLocalHolds = false,
            }).ToArray();
            var desired = Policy.GetAutomaticPauses(pairs, Config,
                [Status(SyncProvider.PlayerSync, true), Status(SyncProvider.Snowcloak, true)], new HashSet<string> { peer });
            // Pauses XSM requested become owned; released ones resume.
            foreach (var pair in pairs)
            {
                var want = desired.Contains(pair.Key);
                if (want && !Config.OwnedPauses.ContainsKey(pair.Key))
                    Config.OwnedPauses[pair.Key] = new() { CharacterIdentity = peer, Confirmed = true };
                if (!want && Config.OwnedPauses.Remove(pair.Key)) { }
            }
            Paused = [.. pairs.Where(p => Config.OwnedPauses.ContainsKey(p.Key)).Select(p => p.Provider)];
        }
    }

    internal static (int Passes, int Working, int Tail, SelectionReason? Reason) Simulate(bool alternate, int passes, Action<string>? trace = null)
    {
        var ticks = 0L;
        var alice = new Side("ALICE", "BOB", SyncProvider.PlayerSync, SyncProvider.Snowcloak, () => ticks);
        var bob = new Side("BOB", "ALICE", SyncProvider.Snowcloak, SyncProvider.PlayerSync, () => ticks);
        var working = 0;
        var tail = 0;
        for (var i = 0; i < passes; i++)
        {
            ticks += Stopwatch.Frequency;
            if (alternate) { alice.Pass(bob); bob.Pass(alice); }
            else { var a = new Side("x", "y", 0, 0, () => 0) { Paused = alice.Paused }; alice.Pass(bob); bob.Pass(a); }
            var live = new[] { SyncProvider.PlayerSync, SyncProvider.Snowcloak }.Count(p => !alice.Paused.Contains(p) && !bob.Paused.Contains(p));
            trace?.Invoke($"{i}: A paused [{string.Join(",", alice.Paused)}] B paused [{string.Join(",", bob.Paused)}] live={live}");
            if (live >= 1) working++;
            tail = live >= 1 ? tail + 1 : 0;
        }
        return (passes, working, tail, alice.Policy.DecisionFor("BOB")?.Reason);
    }

    internal static void Run(Action<bool, string> assert)
    {
        var simultaneous = Simulate(alternate: false, passes: 30);
        assert(simultaneous.Tail >= 20, $"Agreement: two XSM users deciding at once converge on one working route (tail {simultaneous.Tail})");
        var alternating = Simulate(alternate: true, passes: 30);
        assert(alternating.Working == 30, "Agreement: taking turns never leaves both routes paused");
        var trace = new List<string>();
        Simulate(alternate: false, passes: 6, trace.Add);
        assert(trace.Skip(2).All(l => l.EndsWith("live=1")), $"Agreement: convergence takes at most two passes ({string.Join(" | ", trace)})");

        var ticks = 0L;
        var solo = new DuplicatePolicy(() => ticks);
        var config = new Configuration { AutomaticManagement = true };
        PairSnapshot P(SyncProvider p, bool otherPaused) => new()
        {
            Provider = p, Key = $"{p}|m|BOB", Uid = "BOB", LocalUid = "ALICE", Label = "", Ident = "", CharacterIdentity = "BOB",
            Online = true, OtherPaused = otherPaused, Permissions = "", PauseReason = "", RouteConnected = true, RouteLocalHolds = false,
        };
        ProviderStatus[] up = [Status(SyncProvider.PlayerSync, true), Status(SyncProvider.Snowcloak, true)];
        solo.GetAutomaticPauses([P(SyncProvider.PlayerSync, false), P(SyncProvider.Snowcloak, false)], config, up, new HashSet<string>());
        solo.GetAutomaticPauses([P(SyncProvider.PlayerSync, true), P(SyncProvider.Snowcloak, false)], config, up, new HashSet<string>());
        assert(solo.DecisionFor("BOB") is { Reason: SelectionReason.Leading, Provider: SyncProvider.PlayerSync },
            "Agreement: the leader briefly holds a route the peer paused");
        ticks += Stopwatch.Frequency * 6;
        solo.GetAutomaticPauses([P(SyncProvider.PlayerSync, true), P(SyncProvider.Snowcloak, false)], config, up, new HashSet<string>());
        assert(solo.SelectedProvider("BOB") == SyncProvider.Snowcloak,
            "Agreement: a peer who paused by hand wins after 5s, so the leader never waits on a dead route");
        var leader = new PairSnapshot { Provider = SyncProvider.PlayerSync, Key = "k", Uid = "BOB", LocalUid = "ALICE", Label = "", Ident = "",
            Permissions = "", PauseReason = "" };
        assert(leader.LeadsPeer && !(new PairSnapshot { Provider = SyncProvider.PlayerSync, Key = "k", Uid = "ALICE", LocalUid = "BOB",
            Label = "", Ident = "", Permissions = "", PauseReason = "" }).LeadsPeer, "Agreement: exactly one side of a pair leads");
        assert(!new PairSnapshot { Provider = SyncProvider.PlayerSync, Key = "k", Uid = "BOB",
            Label = "", Ident = "", Permissions = "", PauseReason = "" }.LeadsPeer, "Agreement: without a known local UID nobody leads");
    }
}
