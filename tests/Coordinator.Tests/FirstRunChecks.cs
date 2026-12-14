using XivSyncManager;

namespace CoordinatorTests;

internal static class FirstRunChecks
{
    private static ProviderStatus S(SyncProvider p, bool loaded, bool connected) =>
        new() { Provider = p, Available = loaded, Connected = connected, Description = "" };

    internal static void Run(Action<bool, string> assert)
    {
        var fresh = new Configuration();
        assert(FirstRunSetup.IsFresh(fresh), "Setup: a new configuration is eligible");
        assert(!FirstRunSetup.Apply(fresh, [S(SyncProvider.PlayerSync, true, true)], true, out _) && fresh.SetupVersion == 0,
            "Setup: one sync waits for a second instead of finishing");
        assert(!fresh.AutomaticManagement, "Setup: management stays off with a single sync");

        var applied = FirstRunSetup.Apply(fresh, [S(SyncProvider.Lightless, false, false), S(SyncProvider.Snowcloak, true, true),
            S(SyncProvider.PlayerSync, true, false)], true, out var plan);
        assert(applied && plan != null && fresh.AutomaticManagement && fresh.SetupVersion == FirstRunSetup.CurrentVersion,
            "Setup: two loaded syncs turn management on with no clicks");
        assert(fresh.Priority.SequenceEqual([SyncProvider.Snowcloak, SyncProvider.PlayerSync, SyncProvider.Lightless]),
            "Setup: connected syncs rank first, then loaded, keeping default order within each");
        assert(plan!.Message.StartsWith("Found Snowcloak and PlayerSync."), "Setup: the notice names what was found");
        assert(!FirstRunSetup.Apply(fresh, [S(SyncProvider.Lightless, true, true), S(SyncProvider.Snowcloak, true, true)], true, out _),
            "Setup: runs once");

        var existing = new Configuration();
        existing.ObservedCharacters["x"] = new();
        assert(!FirstRunSetup.IsFresh(existing), "Setup: an install with history is not fresh");
        assert(FirstRunSetup.Apply(existing, [S(SyncProvider.Snowcloak, true, true), S(SyncProvider.PlayerSync, true, true)],
            false, out var none) && none == null && !existing.AutomaticManagement && existing.SetupVersion == 1,
            "Setup: an existing install is only marked done, never rewritten");

        var chose = new Configuration();
        chose.PreferredProviders["a"] = SyncProvider.PlayerSync;
        assert(FirstRunSetup.Apply(chose, [S(SyncProvider.Snowcloak, true, true), S(SyncProvider.PlayerSync, true, true)], true, out var skipped)
            && skipped == null && !chose.AutomaticManagement, "Setup: a user's own choice before setup is respected");

        var failed = new Configuration();
        assert(!FirstRunSetup.Apply(failed, [S(SyncProvider.Snowcloak, true, true),
            new() { Provider = SyncProvider.PlayerSync, Available = true, AdapterFailed = true, Description = "" }], true, out _),
            "Setup: an incompatible sync does not count");
    }
}
