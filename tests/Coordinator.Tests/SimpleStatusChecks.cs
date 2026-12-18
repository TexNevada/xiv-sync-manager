using System.Reflection;
using XivSyncManager;

namespace CoordinatorTests;

internal static class SimpleStatusChecks
{
    private static object? Invoke(SyncCoordinator manager, string name, params object[] args)
    {
        try { return typeof(SyncCoordinator).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(manager, args); }
        catch (TargetInvocationException exception) { throw exception.InnerException!; }
    }

    private static void SetPairs(SyncCoordinator manager, params PairSnapshot[] pairs) =>
        typeof(SyncCoordinator).GetProperty(nameof(SyncCoordinator.Pairs))!.SetValue(manager, pairs);

    internal static void Run(Action<bool, string> assert)
    {
        SyncHealth Health(SyncProvider provider, bool connected = true, AdapterHealth adapter = AdapterHealth.Compatible, int errors = 0) =>
            new(provider, connected, "1.0", adapter, "", 1, 0, errors, null, null);

        var good = new[] { Health(SyncProvider.PlayerSync), Health(SyncProvider.Snowcloak) };
        assert(SimpleStatusReport.Build(true, good, 0, 0, 0) is { Light: TrafficLight.Green, Headline: "All good" },
            "Simple status is green when every loaded sync is connected and healthy");
        assert(SimpleStatusReport.Build(true, [Health(SyncProvider.PlayerSync, adapter: AdapterHealth.NotLoaded)], 0, 0, 0).Light == TrafficLight.Red,
            "Simple status is red when no sync plugin is loaded");
        var broken = SimpleStatusReport.Build(true, [Health(SyncProvider.PlayerSync), Health(SyncProvider.Lightless, adapter: AdapterHealth.Incompatible)], 0, 0, 0);
        assert(broken.Light == TrafficLight.Red && broken.Headline.Contains("Lightless"), "Simple status names an incompatible sync in red");
        assert(SimpleStatusReport.Build(true, good, 2, 0, 0) is { Light: TrafficLight.Red } slipped && slipped.Headline.StartsWith("2 players"),
            "Slipped holds turn the light red and are counted");
        assert(SimpleStatusReport.Build(false, good, 0, 0, 0) is { Light: TrafficLight.Yellow, Headline: "XSM is off" },
            "Simple status is yellow while management is off");
        assert(SimpleStatusReport.Build(true, [Health(SyncProvider.PlayerSync), Health(SyncProvider.Snowcloak, connected: false)], 0, 0, 0)
            is { Light: TrafficLight.Yellow } offline && offline.Headline.Contains("Snowcloak"), "An offline sync is yellow and named");
        assert(SimpleStatusReport.Build(true, good, 0, 1, 0).Light == TrafficLight.Yellow
            && SimpleStatusReport.Build(true, good, 0, 0, 1).Light == TrafficLight.Yellow
            && SimpleStatusReport.Build(true, [Health(SyncProvider.PlayerSync, errors: 1)], 0, 0, 0).Light == TrafficLight.Yellow,
            "Unstable routes, failed self-tests and errors are yellow hiccups");
        assert(SimpleStatusReport.Build(true, good, 0, 0, 0, [SyncProvider.Snowcloak]) is { Light: TrafficLight.Red } helper
            && helper.Headline.Contains("Snowcloak") && helper.Headline.Contains("missing"),
            "A connected sync missing a required plugin turns the light red and is named");
        assert(SimpleStatusReport.Build(true, [Health(SyncProvider.PlayerSync), Health(SyncProvider.Snowcloak, connected: false)], 0, 0, 0, [SyncProvider.Snowcloak])
            .Light == TrafficLight.Yellow, "Missing plugins on an offline sync don't outrank the offline notice");
        assert(!SimpleStatusReport.ShowsSyncChoice(ViewLevel.Simple) && SimpleStatusReport.ShowsSyncChoice(ViewLevel.Advanced)
            && SimpleStatusReport.ShowsSyncChoice(ViewLevel.Developer), "Simple view hides every sync priority and per-player sync selector");
        assert(!SimpleStatusReport.ShowsExpertBehaviour(ViewLevel.Simple) && SimpleStatusReport.ShowsExpertBehaviour(ViewLevel.Advanced),
            "Simple view hides control level, fallback and retention options");
        assert(!SimpleStatusReport.ShowsDiagnostics(ViewLevel.Advanced) && SimpleStatusReport.ShowsDiagnostics(ViewLevel.Developer),
            "Diagnostics only appear in Developer view");

        PairSnapshot Make(bool held = false, bool own = false) => new() { ManagerFullyHeld = held, OwnPaused = own, Provider = SyncProvider.Snowcloak, Key = "k", Uid = "k", Label = "k", Ident = "k", Permissions = "0", PauseReason = "" };
        var pair = Make();
        assert(SimpleStatusReport.HoldFor(pair, null) == HoldState.NotHeld
            && SimpleStatusReport.HoldFor(pair, new() { RestoreRequested = true, Confirmed = true }) == HoldState.NotHeld,
            "A pair without an active owned pause is not held");
        assert(SimpleStatusReport.HoldFor(pair, new() { LocalHold = true }) == HoldState.Holding, "An unconfirmed hold is still holding");
        assert(SimpleStatusReport.HoldFor(Make(held: true), new() { LocalHold = true, Confirmed = true }) == HoldState.Confirmed
            && SimpleStatusReport.HoldFor(pair, new() { LocalHold = true, Confirmed = true }) == HoldState.Slipped,
            "A confirmed local hold is verified against the sync's actual hold state");
        assert(SimpleStatusReport.HoldFor(Make(own: true), new() { Confirmed = true }) == HoldState.Confirmed
            && SimpleStatusReport.HoldFor(pair, new() { Confirmed = true }) == HoldState.Slipped,
            "A confirmed server pause is verified against the native pause flag");

        // Panic: real coordinator, real pauses, then everything is handed back.
        Environment.Reset();
        var server = new Environment(SyncProvider.PlayerSync);
        var settings = new Configuration { AutomaticManagement = true };
        var manager = new SyncCoordinator(settings);
        var serverPair = server.Snapshot();
        SetPairs(manager, serverPair);
        Invoke(manager, "StartPause", serverPair);
        SetPairs(manager, server.Snapshot());
        Invoke(manager, "FinishOperations");
        settings.ManualPauses.Add(serverPair.Key);
        settings.AutomaticExceptions.Add("other");
        assert(server.Pair.UserPair.OwnPermissions.IsPaused() && manager.HoldStateFor(server.Snapshot()) == HoldState.Confirmed,
            "The hold check confirms a pause XSM made");
        manager.PanicRestoreAll();
        assert(!settings.AutomaticManagement && settings.ManualPauses.Count == 0 && settings.AutomaticExceptions.Count == 0
            && settings.OwnedPauses.Values.All(o => o.RestoreRequested), "Panic turns management off and marks every owned pause for restore");
        foreach (var _ in (IEnumerable<string>)Invoke(manager, "Refresh")!) { }
        assert(!server.Pair.UserPair.OwnPermissions.IsPaused(), "Panic actually releases the pause in the sync plugin");
        assert(manager.SimpleStatus().Headline == "XSM is off", "After panic the simple status says XSM is off");

        manager.SetViewLevel(ViewLevel.Developer);
        manager.SetViewLevel((ViewLevel)99);
        assert(settings.ViewLevel == ViewLevel.Developer && new Configuration().ViewLevel == ViewLevel.Simple,
            "View level defaults to Simple, persists choices and ignores invalid values");
    }
}
