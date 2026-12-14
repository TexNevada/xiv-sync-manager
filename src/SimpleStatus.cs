using System.Collections.Generic;
using System.Linq;

namespace XivSyncManager;

public enum TrafficLight { Green, Yellow, Red }

public sealed record SimpleStatus(TrafficLight Light, string Headline, string? Detail);

public enum HoldState { NotHeld, Holding, Confirmed, Slipped }

// Plain-language, read-only summary for Simple view. Never changes behaviour.
internal static class SimpleStatusReport
{
    internal static HoldState HoldFor(PairSnapshot pair, OwnedPause? owned)
    {
        if (owned == null || owned.RestoreRequested) return HoldState.NotHeld;
        if (!owned.Confirmed) return HoldState.Holding;
        var held = owned.LocalHold ? pair.ManagerFullyHeld : pair.OwnPaused;
        return held ? HoldState.Confirmed : HoldState.Slipped;
    }

    internal static SimpleStatus Build(bool managementOn, IReadOnlyList<SyncHealth> health,
        int slippedHolds, int unstableRoutes, int failedSelfTests, IReadOnlyList<SyncProvider>? missingHelpers = null)
    {
        var loaded = health.Where(h => h.Adapter != AdapterHealth.NotLoaded).ToArray();
        var broken = loaded.Where(h => h.Adapter == AdapterHealth.Incompatible).ToArray();
        if (loaded.Length == 0)
            return new(TrafficLight.Red, "No sync plugin found", "Install or enable a sync plugin and XSM will pick it up.");
        if (broken.Length > 0)
            return new(TrafficLight.Red, $"{Names(broken)} updated and XSM can't talk to it yet",
                "Everything else keeps working. Use \"Something looks wrong\" to send a report.");
        var needsHelpers = loaded.Where(h => h.Connected && missingHelpers?.Contains(h.Provider) == true).ToArray();
        if (needsHelpers.Length > 0)
            return new(TrafficLight.Red, $"{Names(needsHelpers)} is missing a plugin it needs",
                "Players on it won't look right until it's installed. Open Settings, Your syncs, and click the red box to see what's missing.");
        if (slippedHolds > 0)
            return new(TrafficLight.Red, $"{Count(slippedHolds, "player")} slipped out of a hold",
                "XSM is putting them back. If it keeps happening, use \"Something looks wrong\".");
        if (!managementOn)
            return new(TrafficLight.Yellow, "XSM is off", "Your syncs run on their own. Turn XSM on to keep one sync per player.");
        var offline = loaded.Where(h => !h.Connected).ToArray();
        if (offline.Length > 0)
            return new(TrafficLight.Yellow, $"{Names(offline)} is offline", "Players are using another sync until it's back.");
        if (unstableRoutes > 0 || failedSelfTests > 0 || loaded.Any(h => h.PendingRetries > 0 || h.Errors > 0))
            return new(TrafficLight.Yellow, "Working, with hiccups", "XSM is retrying a few things. No action needed.");
        return new(TrafficLight.Green, "All good", null);
    }

    internal static bool ShowsSyncChoice(ViewLevel level) => level != ViewLevel.Simple;
    internal static bool ShowsExpertBehaviour(ViewLevel level) => level != ViewLevel.Simple;
    internal static bool ShowsDiagnostics(ViewLevel level) => level == ViewLevel.Developer;

    private static string Names(IEnumerable<SyncHealth> syncs) => string.Join(" and ", syncs.Select(s => s.Provider.DisplayName()));
    private static string Count(int n, string noun) => $"{n} {noun}{(n == 1 ? "" : "s")}";
}
