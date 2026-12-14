using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin.Services;

namespace XivSyncManager;

public sealed partial class SyncCoordinator
{
    private readonly Configuration configuration;
    private readonly ReflectionSyncAdapter[] adapters = Enum.GetValues<SyncProvider>().Select(p => new ReflectionSyncAdapter(p)).ToArray();
    private readonly Dictionary<string, PendingOperation> operations = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTime> retryAfter = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> retryFailures = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> retryDirections = new(StringComparer.Ordinal);
    private readonly HashSet<string> stalledOperations = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PendingReapply> pendingReapplications = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PairSnapshot> localHolds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> errors = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> profileErrors = new(StringComparer.Ordinal);
    private readonly Dictionary<SyncProvider, PendingConnection> connectionOperations = [];
    private readonly Dictionary<SyncProvider, string> connectionErrors = [];
    private readonly DuplicatePolicy duplicatePolicy = new();
    private readonly DecisionRecorder replayRecorder = new();
    private PairSnapshot[] lastRouted = [];
    private HashSet<string> lastVisible = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> previewCache = new(StringComparer.Ordinal);
    private HashSet<string> automaticPauses = new(StringComparer.Ordinal);
    private DateTime nextRefresh;
    private IEnumerator<string>? refresh;
    private readonly PerformanceDiagnostics updateDiagnostics = new();
    private readonly Dictionary<SyncProvider, (bool Available, bool Connected, string Description)> loggedProviderStates = [];
    private bool rebuildDuplicateCache = true;
    private DateTime nextIndexActivitySave;
    private DateTime nextIndexSave;
    private DateTime nextIndexExpiryCheck;
    private bool indexActivityDirty;
    private bool indexSaveDue;
    private HashSet<string>? indexedIdentities;
    private HashSet<string> onlineIndexedCharacters = new(StringComparer.Ordinal);
    private HashSet<string> visibleCharacters = new(StringComparer.Ordinal);
    private bool stopping;
    private const int MaxConcurrentOperations = 8;
    private const int MaxAutomaticRetries = 3;
    private static readonly TimeSpan RefreshFrameBudget = TimeSpan.FromMilliseconds(2);
    private IReadOnlyList<PairSnapshot> pairs = [];
    private HashSet<string> pairKeys = new(StringComparer.Ordinal);
    private IReadOnlyList<DuplicateCharacter> characters = [];
    private bool charactersDirty = true;

    public object SyncRoot { get; } = new();
    public IReadOnlyList<PairSnapshot> Pairs
    {
        get => pairs;
        private set
        {
            pairs = value;
            pairKeys = value.Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
            charactersDirty = true;
        }
    }
    public IReadOnlyList<ProviderStatus> Providers => adapters.Select(a => a.Status).ToArray();
    public Configuration Configuration => configuration;
    public int UnresolvedPauses => configuration.OwnedPauses.Keys.Count(k => !pairKeys.Contains(k));
    public IReadOnlyList<DuplicateCharacter> Characters
    {
        get
        {
            if (charactersDirty) RebuildCharacterView();
            return characters;
        }
    }

    private void RebuildCharacterView()
    {
        // Keep captured LINQ variables in the rebuild method so the cached getter does
        // not allocate a closure on every draw, even when it returns early.
        var byCharacter = Pairs.ToLookup(p => p.CharacterIdentity ?? AccountIdentity(p), StringComparer.Ordinal);
        var now = DateTime.UtcNow;
        characters = configuration.DuplicateCharacters.Keys.Concat(byCharacter.Select(g => g.Key))
            .Distinct(StringComparer.Ordinal).Select(identity =>
        {
            var identified = byCharacter[identity].ToArray();
            var cached = configuration.DuplicateCharacters.GetValueOrDefault(identity);
            var display = identified.Select(p => p.CharacterName).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n))
                ?? cached?.DisplayName ?? identified[0].Label;
            // Sections are debounced so a brief visibility or connection flap does not move rows.
            // A character no sync reports any more has nothing to flap, so it moves at once.
            var (online, nearby) = sections.Stabilize(identity,
                visibleCharacters.Contains(identity) || identified.Any(p => p.Online || p.Visible),
                visibleCharacters.Contains(identity) || identified.Any(p => p.Visible), now, identified.Length == 0);
            return new DuplicateCharacter(identity, display, online,
                (cached?.Routes.Values.AsEnumerable() ?? []).Concat(identified.Select(p => p.Provider)).Distinct()
                    .OrderBy(p => configuration.Priority.IndexOf(p)).ToArray(), identified)
            {
                Nearby = nearby,
            };
        }).OrderBy(c => c.DisplayName, StringComparer.OrdinalIgnoreCase).ToArray();
        sections.EndPass();
        charactersDirty = false;
    }

    internal static readonly TimeSpan SectionHold = TimeSpan.FromSeconds(3);
    private readonly SectionStabilizer sections = new(SectionHold);

    public SyncCoordinator(Configuration configuration)
    {
        this.configuration = configuration;
        // Keep owned pauses across reloads. Explicit restorations and temporary cycles still finish.
        // Only write synchronously when a restoration record actually changed.
        var changed = false;
        foreach (var (key, owned) in configuration.OwnedPauses)
        {
            changed |= !owned.LocalHold && owned.PauseChange != null;
            RememberUnconfirmedPause(key, owned);
            if (owned.NativeCycle && !owned.RestoreRequested) { owned.RestoreRequested = true; changed = true; }
        }
        if (changed) configuration.Save();
        StartupSaved = changed;
    }

    public bool StartupSaved { get; }

    public void RefreshSoon()
    {
        charactersDirty = true;
        refresh?.Dispose();
        refresh = null;
        nextRefresh = DateTime.MinValue;
    }

    internal void Update(IFramework framework)
    {
        // Cleanup may hold the gate from another thread. Wait for the next frame instead of
        // blocking the game's framework thread behind a configuration save or shutdown work.
        if (!Monitor.TryEnter(SyncRoot)) return;
        try
        {
            if (stopping || refresh == null && DateTime.UtcNow < nextRefresh) return;
            var started = Stopwatch.GetTimestamp();
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            var gen0 = GC.CollectionCount(0);
            var gen1 = GC.CollectionCount(1);
            var gen2 = GC.CollectionCount(2);
            var longestStep = TimeSpan.Zero;
            var longestStepName = "Start refresh";
            var steps = 0;
            try
            {
                if (refresh == null)
                {
                    nextRefresh = DateTime.UtcNow.AddSeconds(1);
                    refresh = Refresh().GetEnumerator();
                }
                do
                {
                    var stepStarted = Stopwatch.GetTimestamp();
                    var more = refresh.MoveNext();
                    var stepElapsed = Stopwatch.GetElapsedTime(stepStarted);
                    if (StepTimingEnabled) RecordStepTiming(more ? refresh.Current : "Finish refresh", stepElapsed);
                    if (stepElapsed > longestStep)
                    {
                        longestStep = stepElapsed;
                        longestStepName = more ? refresh.Current : "Finish refresh";
                    }
                    if (!more)
                    {
                        refresh.Dispose();
                        refresh = null;
                        break;
                    }
                    steps++;
                }
                while (steps < 32 && Stopwatch.GetElapsedTime(started) < RefreshFrameBudget);
            }
            catch (Exception exception)
            {
                refresh?.Dispose();
                refresh = null;
                nextRefresh = DateTime.UtcNow.AddSeconds(1);
                Plugin.Log.Error(exception, "[Refresh] Could not refresh sync management.");
            }
            finally
            {
                var elapsed = Stopwatch.GetElapsedTime(started);
                if (updateDiagnostics.ShouldReport(elapsed))
                    PerformanceDiagnostics.Report("Framework update", elapsed, GC.GetAllocatedBytesForCurrentThread() - allocated,
                        GC.CollectionCount(0) - gen0, GC.CollectionCount(1) - gen1, GC.CollectionCount(2) - gen2,
                        $"Longest step: {longestStepName} ({longestStep.TotalMilliseconds:F2} ms); steps: {steps}; " +
                        $"pairs: {Pairs.Count}; indexed duplicates: {configuration.DuplicateCharacters.Count}. The 2 ms budget cannot pre-empt a running step.");
            }
        }
        finally { Monitor.Exit(SyncRoot); }
    }

    private IEnumerable<string> Refresh()
    {
        var plugins = Plugin.PluginInterface.InstalledPlugins.ToArray();
        var pairs = new List<PairSnapshot>();
        foreach (var adapter in adapters)
        {
            var providerPairs = new List<PairSnapshot>();
            foreach (var step in adapter.RefreshIncrementally(plugins, providerPairs)) yield return step;
            LogProviderState(adapter.Status);
            pairs.AddRange(providerPairs);
            yield return "Combine provider pairs";
        }
        var staged = pairs.ToArray();

        FinishConnections();
        yield return "Finish connection changes";
        // The UI draws between frames. Identify characters and restore recent audio on the
        // staged snapshot first, so a half-built snapshot never regroups or resizes rows.
        foreach (var step in AssociateCharacters(staged)) yield return step;
        UpdateAudioHistory(staged);
        Pairs = staged;
        yield return "Publish completed snapshot";
        FinishOperations();
        yield return "Confirm pause and resume changes";
        FinishMediaOperations();
        yield return "Confirm media changes";
        foreach (var step in ObserveExternalChangesIncrementally()) yield return step;
        FinishCycles(DateTime.UtcNow);
        yield return "Advance confirmed native cycles";
        var routed = Pairs.Where(p => !p.ZoneSyncOnly).ToArray();
        var providers = Providers;
        replayRecorder.BeginPass(Stopwatch.GetTimestamp(), duplicatePolicy);
        automaticPauses = duplicatePolicy.GetAutomaticPauses(routed, configuration, providers, visibleCharacters);
        foreach (var identity in duplicatePolicy.NewlyStabilized)
        {
            var name = Characters.FirstOrDefault(c => c.Identity == identity)?.DisplayName ?? identity;
            LogAction((SyncProvider?)null, "Stabilized route", $"held on {duplicatePolicy.SelectedProvider(identity)?.DisplayName()} after repeated switching", name);
            Plugin.NotifyInfo($"{name} kept switching sync, so XSM is holding the current one until the connection settles.");
        }
        lastRouted = routed;
        lastVisible = new(visibleCharacters, StringComparer.Ordinal);
        previewCache.Clear();
        predictionCache = null;
        replayRecorder.Record(Stopwatch.GetTimestamp(), routed, configuration, providers, visibleCharacters, duplicatePolicy, automaticPauses);
        yield return "Select automatic pauses";

        if (configuration.AutomaticManagement && configuration.ControlMode == SyncControlMode.Orchestrator)
            foreach (var key in duplicatePolicy.ForeignPausesToResume)
                if (Pairs.FirstOrDefault(p => p.Key == key) is { } foreign && !operations.ContainsKey(key)
                    && !connectionOperations.ContainsKey(foreign.Provider))
                {
                    try { AdoptForeignPause(foreign); }
                    catch (Exception exception) { RecordError(key, exception); }
                }

        // Restore the selected fallback before requesting new pauses on its alternatives.
        foreach (var pair in Pairs)
        {
            if (connectionOperations.ContainsKey(pair.Provider)) continue;
            var wantsPause = configuration.IsManuallyPaused(pair) || automaticPauses.Contains(pair.Key);
            if (configuration.OwnedPauses.TryGetValue(pair.Key, out var owned)
                && (owned.RestoreRequested || configuration.AutomaticManagement && !wantsPause))
            {
                if (cycles.ContainsKey(pair.Key) && !owned.RestoreRequested) continue;
                try { StartRestore(pair, owned); }
                catch (Exception exception) { RecordError(pair.Key, exception); }
                yield return "Request pause restoration";
            }
        }
        foreach (var pair in Pairs)
        {
            if (connectionOperations.ContainsKey(pair.Provider)) continue;
            if (cycles.ContainsKey(pair.Key)) continue;
            if (!configuration.IsManuallyPaused(pair) && !automaticPauses.Contains(pair.Key)) continue;
            try { StartPause(pair); }
            catch (Exception exception) { RecordError(pair.Key, exception); }
            yield return "Request character pause";
        }
        // Restore/fail over before spending the remaining request budget on a large media batch.
        StartQueuedMedia();
        yield return "Start queued media changes";
        ProcessReapplications(DateTime.UtcNow);
        yield return "Reapply settled appearances";
    }

    private void LogProviderState(ProviderStatus status)
    {
        var state = (status.Available, status.Connected, status.Description);
        if (loggedProviderStates.TryGetValue(status.Provider, out var previous) && previous == state) return;
        loggedProviderStates[status.Provider] = state;
        if (status.Description.StartsWith("Integration unavailable", StringComparison.Ordinal))
            Plugin.Log.Warning("[Connections] {Provider}: {Description}", status.Provider.DisplayName(), status.Description);
        else Plugin.Log.Info("[Connections] {Provider}: {Description}", status.Provider.DisplayName(), status.Description);
    }

    private const int PairsPerStep = 256;

    private IEnumerable<string> AssociateCharacters(IReadOnlyList<PairSnapshot> staged)
    {
        // Copy object-table values now: game objects can despawn before a later chunk runs.
        var players = Plugin.ObjectTable.OfType<IPlayerCharacter>()
            .Where(p => p.Address != nint.Zero && p.HomeWorld.RowId != 0).GroupBy(p => p.Address)
            .ToDictionary(g => g.Key, g =>
            {
                var player = g.First();
                return (Name: player.Name.TextValue, World: player.HomeWorld.RowId, WorldName: player.HomeWorld.Value.Name.ToString());
            });
        var visible = players.Values.Select(p => $"{p.Name}@{p.World}").ToHashSet(StringComparer.Ordinal);
        var changed = false;
        for (var index = 0; index < staged.Count; index++)
        {
            if (index > 0 && index % PairsPerStep == 0) yield return "Associate characters";
            var pair = staged[index];
            if (pair.Visible && pair.Address != nint.Zero && players.TryGetValue(pair.Address, out var player)
                && pair.PlayerName == player.Name)
            {
                var identity = $"{player.Name}@{player.World}";
                var display = $"{player.Name}@{player.WorldName}";
                pair.CharacterIdentity = identity;
                pair.CharacterName = display;
                var hasObservation = configuration.ObservedCharacters.TryGetValue(pair.Key, out var known);
                // With expiry enabled, require Online to add a new association: Nearby alone must
                // not immediately rebuild an expired entry and restart its tracking baseline.
                if ((!hasObservation || known!.Identity != identity || known.Ident != pair.Ident || known.DisplayName != display)
                    && (pair.Online || configuration.StaleIndexRetention == IndexRetention.None
                        || hasObservation && known!.Identity == identity))
                {
                    // Even a route without an identifier can be remembered for display. Reuse for actions
                    // below still requires a matching nonempty identifier or our own restoration record.
                    configuration.ObservedCharacters[pair.Key] = new() { Identity = identity, DisplayName = display, Ident = pair.Ident };
                    changed = true;
                }
            }
            else if (configuration.ObservedCharacters.TryGetValue(pair.Key, out var known)
                     && !string.IsNullOrEmpty(pair.Ident) && pair.Ident == known.Ident)
            {
                pair.CharacterIdentity = known.Identity;
                pair.CharacterName = known.DisplayName;
            }
            else if (string.IsNullOrEmpty(pair.Ident) && configuration.OwnedPauses.TryGetValue(pair.Key, out var owned)
                     && !string.IsNullOrEmpty(owned.CharacterIdentity))
            {
                // Pausing can destroy the provider's handler. Retain the decision's identity until restoration.
                pair.CharacterIdentity = owned.CharacterIdentity;
                pair.CharacterName = configuration.ObservedCharacters.GetValueOrDefault(pair.Key)?.DisplayName;
            }
        }
        // Build history from verified observations, including those made before the duplicate cache existed.
        // A route that identifies a different character is moved rather than blindly reused for that character.
        if (changed || rebuildDuplicateCache)
        {
            changed |= UpdateDuplicateCache();
            rebuildDuplicateCache = false;
        }
        if (changed) indexedIdentities = null;
        var now = DateTime.UtcNow;
        changed |= UpdateIndexActivity(staged, now);
        if (now >= nextIndexExpiryCheck)
        {
            changed |= ExpireStaleIndexIn(now, staged);
            nextIndexExpiryCheck = now.AddMinutes(1);
        }
        visibleCharacters = visible;
        ScheduleIndexSave(changed, now);
        yield return "Update character index";
    }

    // Index structure changes save within a few seconds; last-seen timestamps and online/offline
    // transitions are batched. Retention is counted in days, so losing a few minutes on a crash is harmless.
    internal static readonly TimeSpan IndexSaveCoalesce = TimeSpan.FromSeconds(5);
    internal static readonly TimeSpan ActivitySaveInterval = TimeSpan.FromMinutes(10);

    private void ScheduleIndexSave(bool indexChanged, DateTime now)
    {
        indexSaveDue |= indexChanged;
        if (!(indexSaveDue && now >= nextIndexSave || indexActivityDirty && now >= nextIndexActivitySave)) return;
        configuration.SaveBackground();
        indexSaveDue = false;
        indexActivityDirty = false;
        nextIndexSave = now + IndexSaveCoalesce;
        nextIndexActivitySave = now + ActivitySaveInterval;
    }

    private bool HasUnsavedIndexChanges => indexSaveDue || indexActivityDirty;

    private HashSet<string> IndexedIdentities => indexedIdentities ??= configuration.ObservedCharacters.Values
        .Select(c => c.Identity).Concat(configuration.DuplicateCharacters.Keys)
        .Where(i => !string.IsNullOrEmpty(i)).ToHashSet(StringComparer.Ordinal);

    private bool UpdateIndexActivity(IReadOnlyList<PairSnapshot> staged, DateTime now)
    {
        var update = CharacterIndexRetention.UpdateActivity(configuration.CharacterIndexActivity, IndexedIdentities,
            staged.Where(p => p.CharacterIdentity != null).Select(p => (p.CharacterIdentity!, p.Online)), now);
        indexActivityDirty |= update.ActivityChanged || !update.Online.SetEquals(onlineIndexedCharacters);
        onlineIndexedCharacters = update.Online;
        return update.IndexChanged;
    }

    private bool ExpireStaleIndex(DateTime now) => ExpireStaleIndexIn(now, Pairs);

    private bool ExpireStaleIndexIn(DateTime now, IReadOnlyList<PairSnapshot> current)
    {
        var expired = CharacterIndexRetention.RemoveExpired(configuration.CharacterIndexActivity,
            configuration.ObservedCharacters, configuration.DuplicateCharacters, configuration.StaleIndexRetention, now);
        if (expired.Count == 0) return false;
        foreach (var identity in expired) duplicatePolicy.ForgetSelection(identity);
        // Expiring index data must not resume retained pauses while management is off.
        // Ownership survives expiry so explicit cleanup or re-enabling can still restore them.
        if (configuration.AutomaticManagement)
            foreach (var owned in configuration.OwnedPauses.Values.Where(o => expired.Contains(o.CharacterIdentity)))
                owned.RestoreRequested = true;
        foreach (var pair in current.Where(p => p.CharacterIdentity != null && expired.Contains(p.CharacterIdentity)))
        {
            pair.CharacterIdentity = null;
            pair.CharacterName = null;
        }
        indexedIdentities = null;
        charactersDirty = true;
        return true;
    }

    private bool UpdateDuplicateCache()
    {
        var changed = false;
        var observations = configuration.ObservedCharacters
            .Select(entry => (entry.Key, Character: entry.Value, Provider: ParseProvider(entry.Key)))
            .Where(entry => entry.Provider != null && !string.IsNullOrEmpty(entry.Character.Identity))
            .GroupBy(entry => entry.Character.Identity, StringComparer.Ordinal);
        foreach (var group in observations)
        {
            var routes = group.ToDictionary(entry => entry.Key, entry => entry.Provider!.Value, StringComparer.Ordinal);
            if (routes.Values.Distinct().Count() < 2) continue;
            var display = group.First().Character.DisplayName;
            if (!configuration.DuplicateCharacters.TryGetValue(group.Key, out var cached)
                || cached.DisplayName != display || cached.Routes.Count != routes.Count
                || routes.Any(route => !cached.Routes.TryGetValue(route.Key, out var provider) || provider != route.Value))
            {
                configuration.DuplicateCharacters[group.Key] = new() { DisplayName = display, Routes = routes };
                changed = true;
            }
        }
        foreach (var (identity, cached) in configuration.DuplicateCharacters.ToArray())
        {
            foreach (var key in cached.Routes.Keys.ToArray())
                if (configuration.ObservedCharacters.TryGetValue(key, out var observed) && observed.Identity != identity)
                {
                    cached.Routes.Remove(key);
                    changed = true;
                }
            if (cached.Routes.Values.Distinct().Count() < 2)
            {
                configuration.DuplicateCharacters.Remove(identity);
                changed = true;
            }
        }
        return changed;
    }

    private static SyncProvider? ParseProvider(string pairKey)
    {
        var separator = pairKey.IndexOf('|');
        return separator > 0 && Enum.TryParse<SyncProvider>(pairKey[..separator], out var provider)
            && Enum.IsDefined(provider) ? provider : null;
    }

    private void ObserveExternalChanges()
    {
        foreach (var _ in ObserveExternalChangesIncrementally()) { }
    }

    private IEnumerable<string> ObserveExternalChangesIncrementally()
    {
        var pairs = Pairs;
        for (var index = 0; index < pairs.Count; index++)
        {
            if (index > 0 && index % PairsPerStep == 0) yield return "Observe external permission changes";
            var pair = pairs[index];
            ReconcileShellPauseReason(pair);
            ReconcileLateMediaChanges(pair);
            ReconcileLatePauses(pair);
            if (operations.ContainsKey(pair.Key) || mediaOperations.ContainsKey(pair.Key)
                || !configuration.OwnedPauses.TryGetValue(pair.Key, out var owned)) continue;
            ReconcileMediaChange(pair, owned);
            if (owned.MediaChange != null) continue;
            if (owned.LocalHold)
            {
                if (!owned.RestoreRequested && pair.ManagerFullyHeld
                    && (!owned.Confirmed || retryFailures.ContainsKey(pair.Key)))
                {
                    owned.Confirmed = true;
                    configuration.Save();
                    ClearRetryState(pair.Key);
                }
                continue;
            }
            if (owned.RestoreRequested && pair.Permissions == owned.OriginalPermissions && pair.PauseReason == owned.OriginalPauseReason)
            {
                // Send and confirm restoration even if a previous request's pause callback has not arrived yet.
                continue;
            }
            if (pair.Permissions == owned.PausedPermissions && pair.PauseReason == owned.OriginalPauseReason)
            {
                if (!owned.Confirmed) { owned.Confirmed = true; configuration.Save(); }
                if (!owned.RestoreRequested) ClearRetryState(pair.Key);
                continue;
            }
            if (!owned.Confirmed && pair.Permissions == owned.OriginalPermissions && pair.PauseReason == owned.OriginalPauseReason) continue;
            if (owned.Confirmed && owned.PendingShellPauseReason == null && pair.Permissions.Length > 0)
            {
                // The fingerprint covers every permission bit. Sound/VFX/animation or reason edits
                // made in the plugin while the pause bit is unchanged are not a pause conflict:
                // adopt them so restoration flips only the pause bit.
                if (pair.OwnPaused && !owned.RestoreRequested)
                {
                    AdoptPermissionBaseline(pair, owned);
                    continue;
                }
                if (!pair.OwnPaused && owned.RestoreRequested)
                {
                    // Someone else already resumed it; the restoration is satisfied.
                    configuration.OwnedPauses.Remove(pair.Key);
                    ClearRetryState(pair.Key);
                    LogAction(pair.Key, "Resume", "Resumed in the sync plugin", pair.PlayerName);
                    configuration.Save();
                    continue;
                }
            }
            if (configuration.ControlMode == SyncControlMode.Orchestrator && !pair.OwnPaused)
            {
                // XSM's decision wins: forget the stale record so the next pass pauses again.
                configuration.OwnedPauses.Remove(pair.Key);
                ClearRetryState(pair.Key);
                LogAction(pair.Key, "External change", "Resumed in plugin; reasserting pause", pair.PlayerName);
                configuration.Save();
                continue;
            }

            // Never overwrite permission or pause-reason changes made in the other plugin.
            configuration.OwnedPauses.Remove(pair.Key);
            configuration.ManualPauses.Remove(pair.Key);
            configuration.AutomaticExceptions.Add(pair.Key);
            errors[pair.Key] = "Changed in the sync plugin; automatic changes are suspended for this pair.";
            LogAction(pair.Key, "External change", "Suspended automatic changes", pair.PlayerName);
            configuration.Save();
            Plugin.NotifyAttention();
        }
        yield return "Observe external permission changes";
    }

    private void AdoptPermissionBaseline(PairSnapshot pair, OwnedPause owned)
    {
        if (pair.Permissions == owned.PausedPermissions && pair.PauseReason == owned.OriginalPauseReason) return;
        try
        {
            owned.OriginalPermissions = pair.Adapter.UnpausedPermissionsFrom(pair, pair.Permissions);
            owned.PausedPermissions = pair.Permissions;
            owned.OriginalPauseReason = pair.PauseReason;
            ClearRetryState(pair.Key);
            LogAction(pair.Key, "External change", "Adopted non-pause permission change", pair.PlayerName);
            configuration.Save();
        }
        catch (Exception exception) { RecordError(pair.Key, exception); }
    }

    // Orchestrator: a selected route paused in its own plugin is claimed and resumed by XSM.
    private void AdoptForeignPause(PairSnapshot pair)
    {
        if (configuration.OwnedPauses.ContainsKey(pair.Key) || !pair.OwnPaused || pair.Adapter.LocalHolds
            || pair.Permissions.Length == 0 || pair.CharacterIdentity == null) return;
        configuration.OwnedPauses[pair.Key] = new()
        {
            CharacterIdentity = pair.CharacterIdentity,
            OriginalPermissions = pair.Adapter.UnpausedPermissionsFrom(pair, pair.Permissions),
            PausedPermissions = pair.Permissions, OriginalPauseReason = pair.PauseReason,
            Confirmed = true, RestoreRequested = true,
        };
        LogAction(pair.Key, "External change", "Paused in plugin; orchestrator resuming", pair.PlayerName);
        configuration.Save();
    }

    private bool CanStart(PairSnapshot pair, bool paused)
    {
        if (operations.ContainsKey(pair.Key) || mediaOperations.ContainsKey(pair.Key)
            || configuration.OwnedPauses.GetValueOrDefault(pair.Key)?.MediaChange != null
            || !stopping && operations.Count + mediaOperations.Count >= MaxConcurrentOperations) return false;
        // A failed pause must never prevent an independently requested restoration, or vice versa.
        if (retryDirections.TryGetValue(pair.Key, out var previous) && previous != paused) ClearRetryState(pair.Key);
        retryDirections[pair.Key] = paused;
        return stopping || !retryAfter.TryGetValue(pair.Key, out var until) || DateTime.UtcNow >= until;
    }

    private void StartPause(PairSnapshot pair)
    {
        // Restoration always wins over a saved pause choice. In particular, do not
        // reset the restore's retry budget while an interrupted restore is pending.
        if (configuration.OwnedPauses.GetValueOrDefault(pair.Key)?.RestoreRequested == true) return;
        if (!CanStart(pair, true)) return;
        var created = false;
        if (configuration.OwnedPauses.TryGetValue(pair.Key, out var owned))
        {
            if (!owned.LocalHold && (pair.PauseReason != owned.OriginalPauseReason
                || pair.Permissions != owned.OriginalPermissions && pair.Permissions != owned.PausedPermissions)) return;
            if (owned.RestoreRequested || (owned.LocalHold ? pair.ManagerFullyHeld : pair.Permissions == owned.PausedPermissions)) return;
        }
        else
        {
            if (pair.OwnPaused || pair.ExternalHold) return;
            owned = pair.Adapter.PreparePause(pair);
            configuration.OwnedPauses[pair.Key] = owned;
            created = true;
        }
        var previousChange = owned.PauseChange;
        if (!owned.LocalHold) owned.PauseChange = new()
        {
            CharacterIdentity = owned.CharacterIdentity, OriginalPermissions = owned.OriginalPermissions,
            PausedPermissions = owned.PausedPermissions, PauseReason = owned.OriginalPauseReason, NativeCycle = owned.NativeCycle,
        };
        // An earlier save may have failed after inserting the in-memory record. Every
        // native pause attempt must persist its restoration record successfully first.
        try { configuration.Save(); }
        catch
        {
            // No native request was sent. Do not let a later external pause matching
            // our prepared fingerprint be mistaken for a pause we actually requested.
            if (created) configuration.OwnedPauses.Remove(pair.Key);
            else owned.PauseChange = previousChange;
            throw;
        }
        StartOperation(pair, true);
    }

    private void StartRestore(PairSnapshot pair, OwnedPause owned)
    {
        if (!CanStart(pair, false)) return;
        if (!owned.NativeCycle && owned.LocalHold != pair.Adapter.LocalHolds)
        {
            RecordError(pair.Key, new NotSupportedException("The pause integration changed since this record was saved. Restore the pause in its original sync plugin; the saved record has been retained."));
            return;
        }
        if (!owned.LocalHold && (pair.PauseReason != owned.OriginalPauseReason
            || (pair.Permissions != owned.PausedPermissions && pair.Permissions != owned.OriginalPermissions))) return;
        owned.RestoreRequested = true;
        configuration.Save();
        StartOperation(pair, false);
    }

    private void StartOperation(PairSnapshot pair, bool paused)
    {
        try
        {
            var nativeCycle = configuration.OwnedPauses.GetValueOrDefault(pair.Key)?.NativeCycle == true;
            if (pair.Adapter.LocalHolds && !nativeCycle) localHolds[pair.Key] = pair;
            var task = pair.Adapter.SetPaused(pair, paused, nativeCycle);
            operations[pair.Key] = new(task, paused, DateTime.UtcNow.AddSeconds(20));
            LogAction(pair.Key, paused ? (nativeCycle ? "Cycle pause" : "Pause") : "Resume", "Requested", pair.PlayerName);
        }
        catch (Exception exception)
        {
            if (paused && configuration.OwnedPauses.TryGetValue(pair.Key, out var uncertain) && !uncertain.LocalHold)
            {
                if (exception is System.Reflection.TargetInvocationException) RememberUnconfirmedPause(pair.Key, uncertain);
                else
                {
                    uncertain.PauseChange = null;
                    if (!uncertain.Confirmed) configuration.OwnedPauses.Remove(pair.Key);
                }
                configuration.Save();
            }
            RecordError(pair.Key, exception);
        }
    }

    private void FinishOperations()
    {
        foreach (var (key, operation) in operations.ToArray())
        {
            if (!operation.Task.IsCompleted)
            {
                if (DateTime.UtcNow >= operation.Deadline && stalledOperations.Add(key))
                {
                    errors[key] = "The sync request is still running. Further changes wait for it to finish.";
                    Plugin.Log.Warning("[Management] A {Provider} request is still running; further requests are blocked.",
                        ParseProvider(key)?.DisplayName() ?? "unknown sync");
                    if (!stopping) Plugin.NotifyAttention();
                }
                continue;
            }
            stalledOperations.Remove(key);
            if (operation.Task.IsFaulted || operation.Task.IsCanceled)
            {
                RetainUnconfirmedOperation(key, operation, operation.Task.Exception?.GetBaseException()
                    ?? new OperationCanceledException("Pause operation was canceled."));
                continue;
            }

            var pair = Pairs.FirstOrDefault(p => p.Key == key);
            if (pair != null && configuration.OwnedPauses.TryGetValue(key, out var owned))
            {
                var confirmed = owned.LocalHold ? (operation.Paused ? pair.ManagerFullyHeld : !pair.ManagerHeld)
                    : pair.Permissions == (operation.Paused ? owned.PausedPermissions : owned.OriginalPermissions);
                if (confirmed)
                {
                    operations.Remove(key);
                    ClearRetryState(key);
                    LogAction(key, operation.Paused ? "Pause" : "Resume", "Confirmed", pair.PlayerName);
                    if (operation.Paused)
                    {
                        owned.Confirmed = true;
                        owned.PauseChange = null;
                        ReapplyRemainingRoute(pair);
                    }
                    else
                    {
                        configuration.OwnedPauses.Remove(key);
                        localHolds.Remove(key);
                        if (!stopping && pair.Online && pair.Visible && !pair.OwnPaused && !pair.OtherPaused
                            && !pair.ManagerHeld && !pair.ExternalHold && !configuration.IsManuallyPaused(pair))
                            TryReapply(pair);
                    }
                    configuration.Save();
                    continue;
                }
            }
            if (DateTime.UtcNow < operation.Deadline) continue;
            RetainUnconfirmedOperation(key, operation,
                new TimeoutException("The sync plugin did not confirm the pause change. The saved restoration record was retained."));
        }
    }

    private void RetainUnconfirmedOperation(string key, PendingOperation operation, Exception exception)
    {
        operations.Remove(key);
        try
        {
            if (operation.Paused && configuration.OwnedPauses.TryGetValue(key, out var owned))
            {
                RememberUnconfirmedPause(key, owned);
                configuration.Save();
            }
        }
        // Observe native task failures and retain their retry delay even if this save fails.
        finally { RecordError(key, exception); }
    }

    private void ReapplyRemainingRoute(PairSnapshot suppressed)
    {
        if (suppressed.CharacterIdentity == null) return;
        var hasPreference = configuration.PreferredProviders.TryGetValue(suppressed.CharacterIdentity, out var preferred);
        var remaining = Pairs.Where(p => p.CharacterIdentity == suppressed.CharacterIdentity && p.Provider != suppressed.Provider
                && p.Online && p.Visible && !p.OwnPaused && !p.OtherPaused && !p.ManagerHeld && !p.ExternalHold
                && !configuration.IsManuallyPaused(p) && !configuration.AutomaticExceptions.Contains(p.Key)
                && !automaticPauses.Contains(p.Key))
            .OrderBy(p => hasPreference && p.Provider == preferred ? -1 : configuration.Priority.IndexOf(p.Provider)).FirstOrDefault();
        if (remaining == null) return;
        TryReapply(remaining);
    }

    private void TryReapply(PairSnapshot pair)
    {
        if (stopping || configuration.AutomaticExceptions.Contains(pair.Key) || automaticPauses.Contains(pair.Key)) return;
        try
        {
            if (pair.Adapter.Reapply(pair) && pair.CharacterIdentity != null)
                // The suppressed plugin can finish clearing its appearance after the first
                // application. Reapply once more after the handoff has had time to settle.
                pendingReapplications[pair.Key] = new(pair.Pair, pair.CharacterIdentity, DateTime.UtcNow.AddSeconds(2));
        }
        catch (Exception exception) { Plugin.Log.Warning(ReflectionAccess.Unwrap(exception), "[Management] Could not reapply the remaining sync's appearance."); }
    }

    private void ProcessReapplications(DateTime now)
    {
        foreach (var (key, pending) in pendingReapplications.ToArray())
        {
            if (now < pending.Due) continue;
            pendingReapplications.Remove(key);
            var pair = Pairs.FirstOrDefault(p => p.Key == key);
            // Never reuse a stale pair, a different character, or a route that is no
            // longer selected. Do not compete with pending pause or media changes.
            if (pair == null || !ReferenceEquals(pair.Pair, pending.Pair) || pair.CharacterIdentity != pending.Identity
                || !pair.Online || !pair.Visible || pair.OwnPaused || pair.OtherPaused || pair.ManagerHeld || pair.ExternalHold
                || configuration.IsManuallyPaused(pair) || configuration.AutomaticExceptions.Contains(key)
                || automaticPauses.Contains(key) || connectionOperations.ContainsKey(pair.Provider)
                || Pairs.Any(p => p.CharacterIdentity == pending.Identity && IsPending(p))) continue;
            try { pair.Adapter.Reapply(pair); }
            catch (Exception exception) { Plugin.Log.Warning(ReflectionAccess.Unwrap(exception), "[Management] Could not reapply the settled sync appearance."); }
        }
    }

    private void RecordError(string key, Exception exception)
    {
        var cause = ReflectionAccess.Unwrap(exception);
        errors[key] = cause.Message;
        LogAction(key, "Pause/resume", $"Failed: {cause.Message}");
        if (stopping)
        {
            Plugin.Log.Warning(cause, "[Management] Could not change {Provider} pair state during cleanup.",
                ParseProvider(key)?.DisplayName() ?? "unknown sync");
            return;
        }
        var failures = Math.Min(retryFailures.GetValueOrDefault(key) + 1, MaxAutomaticRetries + 1);
        retryFailures[key] = failures;
        if (failures <= MaxAutomaticRetries)
        {
            retryAfter[key] = DateTime.UtcNow.AddSeconds(30);
            Plugin.Log.Warning(cause, "[Management] Could not change {Provider} pair state. Automatic retry {Retry} of {Maximum} in 30 seconds.",
                ParseProvider(key)?.DisplayName() ?? "unknown sync", failures, MaxAutomaticRetries);
        }
        else
        {
            retryAfter[key] = DateTime.UtcNow.AddMinutes(5);
            Plugin.Log.Warning(cause, "[Management] {Provider} recovery will retry in five minutes.",
                ParseProvider(key)?.DisplayName() ?? "unknown sync");
        }
    }

    private void ClearRetryState(string key)
    {
        retryFailures.Remove(key);
        retryDirections.Remove(key);
        stalledOperations.Remove(key);
        retryAfter.Remove(key);
        errors.Remove(key);
    }

    public bool IsRetrying(PairSnapshot pair) => retryFailures.TryGetValue(pair.Key, out var failures)
        && failures > 0 && !configuration.AutomaticExceptions.Contains(pair.Key)
        && !stalledOperations.Contains(pair.Key);
    public string? ErrorFor(PairSnapshot pair) => IsRetrying(pair) ? null : errors.GetValueOrDefault(pair.Key);

    public string? ProfileErrorFor(PairSnapshot pair) => profileErrors.GetValueOrDefault(pair.Key);

    public string? OpenProfile(PairSnapshot pair)
    {
        lock (SyncRoot)
        {
            try
            {
                if (stopping || !Pairs.Contains(pair))
                    throw new InvalidOperationException("This pair changed. Wait for the next update before opening its profile.");
                if (connectionOperations.ContainsKey(pair.Provider))
                    throw new InvalidOperationException("Wait for this sync's connection change to finish before opening a profile.");
                pair.Adapter.OpenProfile(pair);
                profileErrors.Remove(pair.Key);
                RefreshSoon();
                return null;
            }
            catch (Exception exception)
            {
                var cause = ReflectionAccess.Unwrap(exception);
                profileErrors[pair.Key] = cause.Message;
                Plugin.Log.Warning(cause, "[Profiles] Could not open {Provider}'s profile viewer.", pair.Provider.DisplayName());
                RefreshSoon();
                return cause.Message;
            }
        }
    }

    public bool IsPending(PairSnapshot pair) => cycles.ContainsKey(pair.Key) || operations.ContainsKey(pair.Key)
        || mediaOperations.ContainsKey(pair.Key) || queuedMedia.ContainsKey(pair.Key)
        || configuration.OwnedPauses.GetValueOrDefault(pair.Key)?.MediaChange != null;
    public bool IsOwned(PairSnapshot pair) => configuration.OwnedPauses.ContainsKey(pair.Key);
    public bool IsManual(PairSnapshot pair) => configuration.IsManuallyPaused(pair);
    public bool IsAutomatic(PairSnapshot pair) => automaticPauses.Contains(pair.Key);
    public bool IsWaitingForReconnect(string identity) => duplicatePolicy.IsWaitingForReconnect(identity);
    public bool IsKeepingFallback(string identity) => duplicatePolicy.IsKeepingFallback(identity);
    public string? WhyFor(string identity)
    {
        if (!configuration.AutomaticManagement) return null;
        lock (SyncRoot) return duplicatePolicy.DecisionFor(identity)?.Explain(duplicatePolicy.IsFlapping(identity));
    }
    public string? ConnectionProgressFor(SyncProvider provider)
    {
        if (!connectionOperations.TryGetValue(provider, out var operation)) return null;
        return operation.Connect ? "Reconnecting…" : "Disconnecting…";
    }
    public string? ConnectionErrorFor(SyncProvider provider) => connectionErrors.GetValueOrDefault(provider);

    public void SetProviderConnected(SyncProvider provider, bool connected)
    {
        lock (SyncRoot)
        {
            if (stopping || connectionOperations.ContainsKey(provider)) return;
            try
            {
                var adapter = adapters.First(a => a.Provider == provider);
                if (connected ? !adapter.Status.CanReconnect : !adapter.Status.CanDisconnect)
                    throw new InvalidOperationException("Connection controls are unavailable for this sync's current state.");
                connectionOperations[provider] = new(adapter, adapter.SetConnected(connected), connected,
                    DateTime.UtcNow.AddSeconds(connected ? 30 : 20));
                connectionErrors.Remove(provider);
                Plugin.Log.Info("[Connections] {Action} requested for {Provider}.", connected ? "Reconnect" : "Disconnect", provider.DisplayName());
                LogAction(provider, connected ? "Reconnect" : "Disconnect", "Requested");
            }
            catch (Exception exception) { RecordConnectionError(provider, exception); }
            RefreshSoon();
        }
    }

    private void FinishConnections()
    {
        foreach (var (provider, operation) in connectionOperations.ToArray())
        {
            if (operation.Task.IsFaulted || operation.Task.IsCanceled)
            {
                connectionOperations.Remove(provider);
                RecordConnectionError(provider, operation.Task.Exception?.GetBaseException()
                    ?? new OperationCanceledException("The sync plugin canceled the connection request."));
                continue;
            }
            try
            {
                if (operation.Task.IsCompleted && operation.Adapter.IsConnectionOpen == operation.Connect)
                {
                    connectionOperations.Remove(provider);
                    connectionErrors.Remove(provider);
                    Plugin.Log.Info("[Connections] {Provider} confirmed {State}.", provider.DisplayName(), operation.Connect ? "reconnection" : "disconnection");
                    continue;
                }
                if (DateTime.UtcNow < operation.Deadline) continue;
                if (operation.Task.IsCompleted)
                {
                    connectionOperations.Remove(provider);
                    RecordConnectionError(provider, new TimeoutException(operation.Connect
                        ? "The sync plugin did not confirm reconnection. Check its server status and account setup."
                        : "The sync plugin did not confirm disconnection. Check its connection status."));
                }
                else if (!connectionErrors.ContainsKey(provider))
                    RecordConnectionError(provider, new TimeoutException("The connection request is still running. Further connection requests wait for it to finish."));
            }
            catch (Exception exception)
            {
                // A running native request must finish before another connection request can be submitted.
                if (operation.Task.IsCompleted) connectionOperations.Remove(provider);
                if (!connectionErrors.ContainsKey(provider)) RecordConnectionError(provider, exception);
            }
        }
    }

    private void RecordConnectionError(SyncProvider provider, Exception exception)
    {
        var cause = ReflectionAccess.Unwrap(exception);
        connectionErrors[provider] = cause.Message;
        Plugin.Log.Warning(cause, "[Connections] Could not change the connection for {Provider}.", provider.DisplayName());
    }

    public void SetKeepFallbackUntilReentry(bool enabled)
    {
        pendingReapplications.Clear();
        configuration.KeepFallbackUntilReentry = enabled;
        duplicatePolicy.ResetSelections();
        configuration.Save();
        RefreshSoon();
    }

    public void SetStaleIndexRetention(IndexRetention retention)
    {
        if (!Enum.IsDefined(retention)) return;
        configuration.StaleIndexRetention = retention;
        Plugin.Log.Info("[Configuration] Stale index retention changed to {Retention}.", retention);
        nextIndexExpiryCheck = DateTime.MinValue;
        configuration.Save();
        RefreshSoon();
    }

    public void SetAutomaticManagement(bool enabled)
    {
        pendingReapplications.Clear();
        Plugin.Log.Info("[Management] Automatic management {State}.", enabled ? "enabled" : "disabled");
        configuration.AutomaticManagement = enabled;
        duplicatePolicy.ResetSelections();
        configuration.Save();
        RefreshSoon();
    }

    public void SetControlMode(SyncControlMode mode)
    {
        if (configuration.ControlMode == mode) return;
        pendingReapplications.Clear();
        configuration.ControlMode = mode;
        Plugin.Log.Info("[Management] Control mode set to {Mode}.", mode);
        if (mode == SyncControlMode.Orchestrator)
        {
            // Orchestrator does not step back for plugin-side edits; hand suspended pairs back.
            foreach (var key in configuration.AutomaticExceptions) { errors.Remove(key); ClearRetryState(key); }
            configuration.AutomaticExceptions.Clear();
        }
        duplicatePolicy.ResetSelections();
        configuration.Save();
        RefreshSoon();
    }

    public void SetManualPause(PairSnapshot pair, bool paused)
    {
        pendingReapplications.Clear();
        if (pair.CharacterIdentity != null) duplicatePolicy.ForgetSelection(pair.CharacterIdentity);
        if (paused) configuration.ManualPauses.Add(pair.Key);
        else
        {
            configuration.ManualPauses.Remove(pair.Key);
            if (configuration.OwnedPauses.TryGetValue(pair.Key, out var owned)) owned.RestoreRequested = true;
            if (pair.CharacterIdentity != null) configuration.PreferredProviders[pair.CharacterIdentity] = pair.Provider;
        }
        ClearRetryState(pair.Key);
        configuration.Save();
        RefreshSoon();
    }

    internal static string AccountIdentity(PairSnapshot pair) => "account:" + pair.Key;

    private IEnumerable<string> CharacterRouteKeys(DuplicateCharacter character) =>
        (configuration.DuplicateCharacters.GetValueOrDefault(character.Identity)?.Routes.Keys.AsEnumerable() ?? [])
            .Concat(character.Pairs.Select(p => p.Key)).Distinct(StringComparer.Ordinal);

    public bool IsCharacterPaused(DuplicateCharacter character) => configuration.CharacterPauses.Contains(character.Identity)
        || character.Pairs.Any(p => configuration.ManualPauses.Contains(p.Key))
        || CharacterRouteKeys(character).Any(configuration.ManualPauses.Contains);

    public bool CanResumeCharacter(DuplicateCharacter character)
    {
        if (IsCharacterPaused(character)) return true;
        if (configuration.AutomaticManagement) return false;
        foreach (var pair in character.Pairs)
            if (IsRetained(pair.Key)) return true;
        foreach (var key in CharacterRouteKeys(character))
            if (IsRetained(key)) return true;
        return false;

        bool IsRetained(string key) => configuration.OwnedPauses.TryGetValue(key, out var owned)
            && !owned.RestoreRequested;
    }

    public void SetCharacterPaused(DuplicateCharacter character, bool paused)
    {
        pendingReapplications.Clear();
        Plugin.Log.Info("[Management] Character {Action} requested across {ProviderCount} identified sync plugins.",
            paused ? "pause" : "resume", character.Providers.Count);
        duplicatePolicy.ForgetSelection(character.Identity);
        var accountOnly = character.Pairs.Count > 0 && character.Pairs.All(p => p.CharacterIdentity == null);
        if (paused && !accountOnly) configuration.CharacterPauses.Add(character.Identity);
        else configuration.CharacterPauses.Remove(character.Identity);
        var keys = CharacterRouteKeys(character)
            .Concat(configuration.OwnedPauses.Where(entry => entry.Value.CharacterIdentity == character.Identity).Select(entry => entry.Key))
            .Distinct().ToArray();
        foreach (var key in keys)
        {
            // Migrate old individual choices to the character choice and retry explicitly requested changes.
            if (accountOnly && paused) configuration.ManualPauses.Add(key);
            else configuration.ManualPauses.Remove(key);
            if (paused) configuration.AutomaticExceptions.Remove(key);
            else if (configuration.OwnedPauses.TryGetValue(key, out var owned)) owned.RestoreRequested = true;
            ClearRetryState(key);
        }
        configuration.Save();
        RefreshSoon();
    }

    public void SetPreferred(string identity, SyncProvider? provider)
    {
        pendingReapplications.Clear();
        duplicatePolicy.ForgetSelection(identity);
        if (provider == null) configuration.PreferredProviders.Remove(identity);
        else configuration.PreferredProviders[identity] = provider.Value;
        configuration.Save();
        RefreshSoon();
    }

    public void UseAutomaticRules(PairSnapshot pair)
    {
        configuration.AutomaticExceptions.Remove(pair.Key);
        ClearRetryState(pair.Key);
        configuration.Save();
        RefreshSoon();
    }

    public void ClearCache()
    {
        lock (SyncRoot)
        {
            // Keep restoration records and running requests until the sync confirms release.
            // Service priority and preferred sync choices are preferences, not cached observations.
            foreach (var owned in configuration.OwnedPauses.Values) owned.RestoreRequested = true;
            configuration.ObservedCharacters.Clear();
            configuration.DuplicateCharacters.Clear();
            configuration.CharacterIndexActivity.Clear();
            onlineIndexedCharacters.Clear();
            indexedIdentities = null;
            sections.Clear();
            indexActivityDirty = false;
            indexSaveDue = false;
            configuration.ManualPauses.Clear();
            configuration.CharacterPauses.Clear();
            configuration.AutomaticExceptions.Clear();
            errors.Clear();
            retryFailures.Clear();
            retryDirections.Clear();
            stalledOperations.Clear();
            pendingReapplications.Clear();
            profileErrors.Clear();
            queuedMedia.Clear();
            mediaErrors.Clear();
            audioHistory.Clear();
            connectionErrors.Clear();
            retryAfter.Clear();
            automaticPauses.Clear();
            duplicatePolicy.ResetSelections();
            configuration.Save();
            RefreshSoon();
        }
    }

    // Hover text for the priority arrows and preference menu. Cached until the next engine pass.
    public string PreviewPriorityMove(int index, int offset)
    {
        lock (SyncRoot)
        {
            var target = index + offset;
            if (!configuration.AutomaticManagement || target < 0 || target >= configuration.Priority.Count) return "";
            return Preview($"priority:{index}:{offset}", c =>
                (c.Priority[index], c.Priority[target]) = (c.Priority[target], c.Priority[index]), p => p.ResetSelections());
        }
    }

    public string PreviewPreferred(string identity, SyncProvider? provider)
    {
        lock (SyncRoot)
        {
            if (!configuration.AutomaticManagement) return "";
            return Preview($"preferred:{identity}:{provider}", c =>
            {
                if (provider == null) c.PreferredProviders.Remove(identity);
                else c.PreferredProviders[identity] = provider.Value;
            }, p => p.ForgetSelection(identity));
        }
    }

    private string Preview(string cacheKey, Action<Configuration> change, Action<DuplicatePolicy> reset)
    {
        if (previewCache.TryGetValue(cacheKey, out var cached)) return cached;
        var changes = DecisionPreview.Preview(duplicatePolicy, Stopwatch.GetTimestamp(), lastRouted, configuration,
            Providers, lastVisible, change, reset);
        var names = Characters.ToDictionary(c => c.Identity, c => c.DisplayName, StringComparer.Ordinal);
        return previewCache[cacheKey] = DecisionPreview.Summarize(changes, id => names.GetValueOrDefault(id, id));
    }

    public void MovePriority(int index, int offset)
    {
        var target = index + offset;
        if (target < 0 || target >= configuration.Priority.Count) return;
        pendingReapplications.Clear();
        (configuration.Priority[index], configuration.Priority[target]) = (configuration.Priority[target], configuration.Priority[index]);
        duplicatePolicy.ResetSelections();
        configuration.Save();
        RefreshSoon();
    }

    internal async Task StopAsync()
    {
        Task[] pending;
        bool restorePauses;
        lock (SyncRoot)
        {
            stopping = true;
            pendingReapplications.Clear();
            refresh?.Dispose();
            refresh = null;
            queuedMedia.Clear();
            restorePauses = configuration.RestorePausesOnUnload;
            if (restorePauses)
            {
                foreach (var owned in configuration.OwnedPauses.Values) owned.RestoreRequested = true;
                ShutdownStep(configuration.Save, "save restoration intent");
            }
            else if (HasUnsavedIndexChanges)
            {
                // Persist batched last-seen data; DisposeAsync flushes the queue.
                ShutdownStep(configuration.SaveBackground, "save character activity");
            }
            indexSaveDue = indexActivityDirty = false;
            pending = operations.Values.Select(o => o.Task).Concat(connectionOperations.Values.Select(o => o.Task))
                .Concat(mediaOperations.Values.Select(o => o.Task)).ToArray();
        }
        try { await Task.WhenAll(pending).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
        catch (Exception exception) { Plugin.Log.Warning(exception, "[Lifecycle] Some sync requests are unfinished; pause restoration records have been retained."); }
        if (!restorePauses) return;

        await Plugin.Framework.RunOnFrameworkThread(() =>
        {
            lock (SyncRoot)
            {
                ShutdownStep(() => Pairs = adapters.SelectMany(a => a.Refresh(Plugin.PluginInterface.InstalledPlugins)).ToArray(), "refresh syncs");
                ShutdownStep(FinishConnections, "confirm connections");
                ShutdownStep(FinishOperations, "confirm pause changes");
                ShutdownStep(FinishMediaOperations, "confirm media changes");
                ShutdownStep(ObserveExternalChanges, "reconcile permissions");
                // Releasing our source-scoped holds is safe even if storage is unavailable.
                // Include reloaded records and tracked old pair instances, then isolate failures.
                var held = localHolds.Values.Concat(Pairs.Where(p => p.Adapter.LocalHolds
                    && configuration.OwnedPauses.GetValueOrDefault(p.Key)?.LocalHold == true))
                    .DistinctBy(p => p.Pair, ReferenceEqualityComparer.Instance).ToArray();
                foreach (var pair in held)
                {
                    try
                    {
                        pair.Adapter.ReleaseLocalHold(pair);
                        operations.Remove(pair.Key);
                    }
                    catch (Exception exception) { RecordError(pair.Key, exception); }
                }
                foreach (var pair in Pairs)
                    if (configuration.OwnedPauses.TryGetValue(pair.Key, out var owned) && !owned.LocalHold)
                        ShutdownStep(() => StartRestore(pair, owned), "restore a server pause");
                ShutdownStep(configuration.Save, "save cleanup results");
                pending = operations.Values.Select(o => o.Task).Concat(connectionOperations.Values.Select(o => o.Task))
                    .Concat(mediaOperations.Values.Select(o => o.Task)).ToArray();
            }
        }).ConfigureAwait(false);
        try { await Task.WhenAll(pending).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
        catch (Exception exception) { Plugin.Log.Warning(exception, "[Lifecycle] Restoration will be retried when the manager is loaded again."); }
        // Records remain until the next load verifies the server state or released local holds.
    }

    private static void ShutdownStep(Action action, string step)
    {
        try { action(); }
        catch (Exception exception)
        {
            Plugin.Log.Warning(exception, "[Lifecycle] Could not {Step}; continuing cleanup and retaining restoration records.", step);
        }
    }

    private sealed record PendingOperation(Task Task, bool Paused, DateTime Deadline);
    private sealed record PendingConnection(ReflectionSyncAdapter Adapter, Task Task, bool Connect, DateTime Deadline);
    private sealed record PendingReapply(object Pair, string Identity, DateTime Due);
}
