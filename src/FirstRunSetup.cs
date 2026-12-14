using System;
using System.Collections.Generic;
using System.Linq;

namespace XivSyncManager;

public sealed record SetupPlan(List<SyncProvider> Priority, bool EnableManagement, string Message);

// First-run setup: once two syncs are loaded, rank them and turn management on, so a new user changes nothing.
// Existing installs are never rewritten: any sign of prior use only marks setup as done.
internal static class FirstRunSetup
{
    internal const int CurrentVersion = 1;

    internal static bool IsFresh(Configuration c) => c.SetupVersion == 0 && !c.AutomaticManagement
        && c.ObservedCharacters.Count == 0 && c.OwnedPauses.Count == 0 && c.PreferredProviders.Count == 0
        && c.DuplicateCharacters.Count == 0 && c.Priority.SequenceEqual(Configuration.DefaultPriority);

    // The user has not made a choice setup would overwrite. Indexing characters does not count.
    internal static bool Untouched(Configuration c) => !c.AutomaticManagement && c.PreferredProviders.Count == 0
        && c.Priority.SequenceEqual(Configuration.DefaultPriority);

    internal static SetupPlan? Plan(Configuration configuration, IReadOnlyList<ProviderStatus> providers)
    {
        if (configuration.SetupVersion >= CurrentVersion || !Untouched(configuration)) return null;
        var loaded = providers.Where(p => p.Available && !p.AdapterFailed).Select(p => p.Provider).ToHashSet();
        if (loaded.Count < 2) return null;
        var connected = providers.Where(p => p.Connected).Select(p => p.Provider).ToHashSet();
        // Keep the default order, but put connected syncs first: a working sync beats a preferred one that is offline.
        var priority = configuration.Priority.OrderBy(p => connected.Contains(p) ? 0 : loaded.Contains(p) ? 1 : 2).ToList();
        var names = string.Join(" and ", priority.Where(loaded.Contains).Select(p => p.DisplayName()));
        return new(priority, true,
            $"Found {names}. Automatic management is on, so each character uses one sync at a time. Change it any time in /xsm config.");
    }

    // `eligible` is decided once from the configuration as loaded, before this session indexes anything.
    internal static bool Apply(Configuration configuration, IReadOnlyList<ProviderStatus> providers, bool eligible, out SetupPlan? plan)
    {
        plan = null;
        if (configuration.SetupVersion >= CurrentVersion) return false;
        if (!eligible || !Untouched(configuration))
        {
            configuration.SetupVersion = CurrentVersion;
            return true;
        }
        plan = Plan(configuration, providers);
        if (plan == null) return false;
        configuration.Priority = plan.Priority;
        configuration.AutomaticManagement = plan.EnableManagement;
        configuration.SetupVersion = CurrentVersion;
        return true;
    }
}
