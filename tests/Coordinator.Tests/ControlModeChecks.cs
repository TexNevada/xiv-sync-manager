using System.Reflection;
using XivSyncManager;

namespace CoordinatorTests;

internal static class ControlModeChecks
{
    private static object? Invoke(object target, string name, params object[] args)
    {
        try { return target.GetType().GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(target, args); }
        catch (TargetInvocationException exception) { throw exception.InnerException!; }
    }

    private static void SetPairs(SyncCoordinator manager, params PairSnapshot[] pairs) =>
        typeof(SyncCoordinator).GetProperty(nameof(SyncCoordinator.Pairs))!.SetValue(manager, pairs);

    private static void Observe(SyncCoordinator manager) => Invoke(manager, "ObserveExternalChanges");

    private static (Environment Native, Configuration State, SyncCoordinator Manager, string Key) Paused(SyncControlMode mode)
    {
        Environment.Reset();
        var native = new Environment(SyncProvider.PlayerSync);
        var state = new Configuration { ControlMode = mode };
        var manager = new SyncCoordinator(state);
        var pair = native.Snapshot();
        SetPairs(manager, pair);
        Invoke(manager, "StartPause", pair);
        SetPairs(manager, native.Snapshot());
        Invoke(manager, "FinishOperations");
        return (native, state, manager, pair.Key);
    }

    internal static void Run(Action<bool, string> assert)
    {
        foreach (var mode in new[] { SyncControlMode.Interface, SyncControlMode.Orchestrator })
        {
            // A media edit in the plugin while paused is not a pause conflict.
            var (native, state, manager, key) = Paused(mode);
            assert(state.OwnedPauses[key].Confirmed, $"{mode}: pause confirmed");
            native.Pair.UserPair.OwnPermissions |= Permissions.Sounds;
            SetPairs(manager, native.Snapshot());
            Observe(manager);
            var adopted = state.OwnedPauses.GetValueOrDefault(key);
            assert(!state.AutomaticExceptions.Contains(key) && adopted != null
                && adopted.PausedPermissions == ((ulong)(Permissions.Paused | Permissions.Sounds)).ToString()
                && adopted.OriginalPermissions == ((ulong)Permissions.Sounds).ToString(),
                $"{mode}: non-pause permission edits are adopted, not treated as external pause changes");
            adopted!.RestoreRequested = true;
            var current = native.Snapshot();
            SetPairs(manager, current);
            Invoke(manager, "StartRestore", current, adopted);
            SetPairs(manager, native.Snapshot());
            Invoke(manager, "FinishOperations");
            assert(!state.OwnedPauses.ContainsKey(key) && native.Pair.UserPair.OwnPermissions == Permissions.Sounds,
                $"{mode}: restoration flips only the pause bit and keeps the plugin-side media edit");

            // Resumed in the plugin while XSM still wants it paused.
            (native, state, manager, key) = Paused(mode);
            native.Pair.UserPair.OwnPermissions &= ~Permissions.Paused;
            SetPairs(manager, native.Snapshot());
            Observe(manager);
            if (mode == SyncControlMode.Interface)
                assert(state.AutomaticExceptions.Contains(key) && !state.OwnedPauses.ContainsKey(key),
                    "Interface: a plugin-side resume suspends automatic changes for that pair");
            else
            {
                assert(!state.AutomaticExceptions.Contains(key) && !state.OwnedPauses.ContainsKey(key),
                    "Orchestrator: a plugin-side resume drops the stale record without suspending");
                var again = native.Snapshot();
                SetPairs(manager, again);
                Invoke(manager, "StartPause", again);
                assert(native.Pair.UserPair.OwnPermissions.IsPaused(), "Orchestrator: the pause is reasserted");
            }

            // A pending restoration satisfied by someone else is just completed.
            (native, state, manager, key) = Paused(mode);
            state.OwnedPauses[key].RestoreRequested = true;
            native.Pair.UserPair.OwnPermissions = Permissions.Vfx;
            SetPairs(manager, native.Snapshot());
            Observe(manager);
            assert(!state.OwnedPauses.ContainsKey(key) && !state.AutomaticExceptions.Contains(key),
                $"{mode}: an external resume during restoration completes it without suspension");
        }

        // Orchestrator claims a plugin-side pause on the selected route of a duplicate character.
        foreach (var mode in new[] { SyncControlMode.Interface, SyncControlMode.Orchestrator })
        {
            Environment.Reset();
            var preferred = new Environment(SyncProvider.PlayerSync);
            var fallback = new Environment(SyncProvider.Snowcloak);
            var config = new Configuration
            {
                AutomaticManagement = true, ControlMode = mode,
                Priority = [SyncProvider.PlayerSync, SyncProvider.Snowcloak, SyncProvider.Lightless],
            };
            preferred.Pair.UserPair.OwnPermissions = Permissions.Paused;
            var preferredPair = preferred.Snapshot();
            var fallbackPair = fallback.Snapshot();
            var policy = new DuplicatePolicy();
            var pauses = policy.GetAutomaticPauses([preferredPair, fallbackPair], config,
                [preferred.Adapter.Status, fallback.Adapter.Status], new HashSet<string> { "Example@1" });
            if (mode == SyncControlMode.Interface)
                assert(policy.ForeignPausesToResume.Count == 0 && !pauses.Contains(fallbackPair.Key),
                    "Interface: a plugin-side pause is respected and the fallback stays active");
            else
                assert(policy.ForeignPausesToResume.Contains(preferredPair.Key) && !pauses.Contains(fallbackPair.Key),
                    "Orchestrator: the paused preferred route is claimed while the fallback stays active until it resumes");

            var single = new DuplicatePolicy();
            single.GetAutomaticPauses([preferredPair], config, [preferred.Adapter.Status], new HashSet<string> { "Example@1" });
            assert(single.ForeignPausesToResume.Count == 0, $"{mode}: single-sync characters are never claimed");
        }
    }
}
