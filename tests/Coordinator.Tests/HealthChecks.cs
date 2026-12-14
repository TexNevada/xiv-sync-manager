using XivSyncManager;

namespace CoordinatorTests;

internal static class HealthChecks
{
    internal static void Run(Action<bool, string> assert)
    {
        Environment.Reset();
        var live = new Environment(SyncProvider.PlayerSync);
        _ = live.Snapshot();
        assert(live.Adapter.Status.PluginVersion == "1.2.3.4" && !live.Adapter.Status.AdapterFailed,
            "A bound sync reports its installed plugin version and a compatible adapter");

        PairSnapshot Pair(SyncProvider provider, string key) => new()
        {
            Provider = provider, Key = key, Uid = key, Label = key, Ident = key, Permissions = "0", PauseReason = "",
        };
        var providers = new[]
        {
            new ProviderStatus { Provider = SyncProvider.PlayerSync, Description = "Connected", Connected = true, Available = true, PluginVersion = "1.0.0.0" },
            new ProviderStatus { Provider = SyncProvider.Lightless, Description = "Integration unavailable: Missing member PairManager", PluginVersion = "2.0.0.0", AdapterFailed = true },
            new ProviderStatus { Provider = SyncProvider.Snowcloak, Description = "Not loaded" },
        };
        var pairs = new[] { Pair(SyncProvider.PlayerSync, "a"), Pair(SyncProvider.PlayerSync, "b"), Pair(SyncProvider.PlayerSync, "c") };
        var at = new DateTime(2026, 12, 14, 12, 30, 5);
        var log = new[]
        {
            new ActionLogEntry(at, SyncProvider.PlayerSync, "Pause", "Failed: timeout", "Example"),
            new ActionLogEntry(at.AddMinutes(-1), SyncProvider.PlayerSync, "Pause", "Failed: older", "Example"),
            new ActionLogEntry(at, SyncProvider.Snowcloak, "Resume", "Done", "Other"),
        };
        var health = HealthReport.Build(providers, pairs, p => p.Key == "a", p => p.Key == "b" ? "Boom" : null, log);

        var player = health[0];
        assert(player is { Connected: true, Adapter: AdapterHealth.Compatible, Pairs: 3, PendingRetries: 1, Errors: 1 }
            && !player.Healthy, "Health counts pairs, pending retries and errors per sync");
        assert(player.LastError == "Pause: Failed: timeout" && player.LastErrorAt == at,
            "Health reports the newest failed action as the last error");
        assert(health[1] is { Adapter: AdapterHealth.Incompatible, Connected: false }
            && health[1].LastError!.Contains("PairManager"), "An adapter bind failure is reported as incompatible with its cause");
        assert(health[2] is { Adapter: AdapterHealth.NotLoaded, LastError: null, Pairs: 0 },
            "A missing sync is reported as not loaded and is not counted as failing");
        assert(HealthReport.Build(providers[..1], [], _ => false, _ => null, [])[0].Healthy,
            "A connected, compatible sync without retries or errors is healthy");

        var text = HealthReport.Format(health, "0.1.1.7", at,
            [new SelfTestCheck(SyncProvider.PlayerSync, "Connected", SelfTestResult.Pass, "ok")], "12:30:05 [PlayerSync] Pause: Failed\n");
        assert(text.StartsWith("XIV Sync Manager 0.1.1.7 diagnostics, 2026-12-14 12:30:05")
            && text.Contains("PlayerSync 1.0.0.0: connected, adapter compatible, 3 pairs, 1 pending retries, 1 errors")
            && text.Contains("last error at 12:30:05: Pause: Failed: timeout")
            && text.Contains("Lightless Sync 2.0.0.0: not connected, adapter incompatible")
            && text.Contains("Snowcloak (not loaded)")
            && text.Contains("Self-test:") && text.Contains("[PASS] PlayerSync")
            && text.Contains("Action log:"), "Copy diagnostics includes versions, health, self-test and action log");
        assert(!text.Contains("Unstable routes"), "Copy diagnostics omits the unstable-route line when routes are stable");
        var unstable = HealthReport.Format(health, "0.1.1.7", at, unstableRoutes: 2);
        assert(unstable.Contains("Unstable routes: 2 characters switched sync 3+ times in 10 minutes"),
            "Copy diagnostics reports characters whose route keeps switching");
        assert(HealthReport.UnstableSummary(0) == null && HealthReport.UnstableSummary(1) == "1 character switched sync 3+ times in 10 minutes",
            "The unstable-route summary is singular for one character and hidden for none");

        var coordinator = new SyncCoordinator(new Configuration());
        assert(coordinator.DiagnosticsText("x", null).StartsWith("XIV Sync Manager x diagnostics"),
            "The coordinator produces a diagnostics report without a self-test");
    }
}
