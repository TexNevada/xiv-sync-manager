using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace XivSyncManager;

public sealed record EngineState(Dictionary<string, SyncProvider> Selected, Dictionary<string, SyncProvider> FallbackFrom,
    List<string> Pinned, List<string> Departed, List<string> PreviousPauses, Dictionary<SyncProvider, double> DisconnectedSinceMs,
    Dictionary<string, List<double>> RouteChangesMs)
{
    public Dictionary<string, double> OtherPausedSinceMs { get; init; } = new(StringComparer.Ordinal);
}

// Pure route-selection engine: no reflection, no game state, injectable clock.
internal sealed class DuplicatePolicy
{
    private readonly Dictionary<string, SyncProvider> fallbackFrom = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SelectionDecision> decisions = new(StringComparer.Ordinal);
    internal IReadOnlyDictionary<string, SelectionDecision> Decisions => decisions;
    internal SelectionDecision? DecisionFor(string identity) =>
        decisions.TryGetValue(identity, out var decision) ? decision : null;

    private static readonly TimeSpan DisconnectGrace = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan FlapWindow = TimeSpan.FromMinutes(10);
    private const int FlapThreshold = 3;
    private readonly Func<long> clock;
    private readonly Dictionary<string, Queue<long>> routeChanges = new(StringComparer.Ordinal);

    internal DuplicatePolicy() : this(Stopwatch.GetTimestamp) { }
    internal DuplicatePolicy(Func<long> clock) => this.clock = clock;

    private readonly Dictionary<SyncProvider, Queue<long>> providerDrops = [];
    private readonly HashSet<SyncProvider> seenConnected = [];
    // Connected-to-disconnected transitions in the last 10 minutes. A sync that never connected has not dropped.
    internal int ProviderDrops(SyncProvider provider) => providerDrops.TryGetValue(provider, out var d) ? d.Count : 0;
    internal IEnumerable<string> RoutedIdentities => selectedProviders.Keys;
    internal const int FlapLimit = FlapThreshold;

    internal int RouteChanges(string identity) => routeChanges.TryGetValue(identity, out var changes) ? changes.Count : 0;
    internal bool IsFlapping(string identity) => RouteChanges(identity) >= FlapThreshold;
    internal int FlappingCount
    {
        get
        {
            var count = 0;
            foreach (var changes in routeChanges.Values) if (changes.Count >= FlapThreshold) count++;
            return count;
        }
    }

    private void RecordRouteChange(string identity, long now)
    {
        if (!routeChanges.TryGetValue(identity, out var changes)) routeChanges[identity] = changes = new();
        changes.Enqueue(now);
    }

    private void AgeRouteChanges(long now)
    {
        List<string>? empty = null;
        foreach (var (identity, changes) in routeChanges)
        {
            while (changes.Count > 0 && Stopwatch.GetElapsedTime(changes.Peek(), now) > FlapWindow) changes.Dequeue();
            if (changes.Count == 0) (empty ??= []).Add(identity);
        }
        if (empty != null) foreach (var identity in empty) routeChanges.Remove(identity);
    }
    private readonly Dictionary<SyncProvider, long> disconnectedSince = [];
    private Dictionary<string, long> otherPausedSince = new(StringComparer.Ordinal);
    private Dictionary<string, long> nextOtherPausedSince = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SyncProvider> selectedProviders = new(StringComparer.Ordinal);
    private readonly HashSet<string> waitingForReconnect = new(StringComparer.Ordinal);
    private readonly HashSet<string> pinnedFallbacks = new(StringComparer.Ordinal);
    private readonly HashSet<string> departedFallbacks = new(StringComparer.Ordinal);
    private HashSet<string> previousPauses = new(StringComparer.Ordinal);
    private readonly HashSet<string> foreignPausesToResume = new(StringComparer.Ordinal);

    internal IReadOnlyCollection<string> ForeignPausesToResume => foreignPausesToResume;
    private readonly HashSet<string> stabilized = new(StringComparer.Ordinal);
    private readonly List<string> newlyStabilized = [];
    // Characters whose route was frozen by self-healing during the latest pass, for a one-time notice.
    internal IReadOnlyList<string> NewlyStabilized => newlyStabilized;
    internal bool IsStabilized(string identity) => stabilized.Contains(identity);
    internal bool IsWaitingForReconnect(string identity) => waitingForReconnect.Contains(identity);
    internal bool IsKeepingFallback(string identity) => pinnedFallbacks.Contains(identity);
    internal SyncProvider? SelectedProvider(string identity) =>
        selectedProviders.TryGetValue(identity, out var provider) ? provider : null;

    // Times are milliseconds relative to `origin`, so a replay can rebase them onto its own clock.
    internal EngineState ExportState(long origin)
    {
        double Ms(long t) => (t - origin) * 1000.0 / Stopwatch.Frequency;
        return new(new(selectedProviders, StringComparer.Ordinal), new(fallbackFrom, StringComparer.Ordinal),
            [.. pinnedFallbacks.Order(StringComparer.Ordinal)], [.. departedFallbacks.Order(StringComparer.Ordinal)],
            [.. previousPauses.Order(StringComparer.Ordinal)], disconnectedSince.ToDictionary(e => e.Key, e => Ms(e.Value)),
            routeChanges.ToDictionary(e => e.Key, e => e.Value.Select(Ms).ToList(), StringComparer.Ordinal))
        {
            OtherPausedSinceMs = otherPausedSince.ToDictionary(e => e.Key, e => Ms(e.Value), StringComparer.Ordinal),
        };
    }

    internal void ImportState(EngineState state)
    {
        long Ticks(double ms) => (long)(ms * Stopwatch.Frequency / 1000.0);
        ResetSelections();
        foreach (var (k, v) in state.Selected) selectedProviders[k] = v;
        foreach (var (k, v) in state.FallbackFrom) fallbackFrom[k] = v;
        pinnedFallbacks.UnionWith(state.Pinned);
        departedFallbacks.UnionWith(state.Departed);
        previousPauses = new(state.PreviousPauses, StringComparer.Ordinal);
        disconnectedSince.Clear();
        foreach (var (k, v) in state.DisconnectedSinceMs) disconnectedSince[k] = Ticks(v);
        foreach (var (k, v) in state.RouteChangesMs) routeChanges[k] = new(v.Select(Ticks));
        otherPausedSince.Clear();
        foreach (var (k, v) in state.OtherPausedSinceMs) otherPausedSince[k] = Ticks(v);
    }

    internal void ForgetSelection(string identity)
    {
        selectedProviders.Remove(identity);
        fallbackFrom.Remove(identity);
        decisions.Remove(identity);
        routeChanges.Remove(identity);
        stabilized.Remove(identity);
        waitingForReconnect.Remove(identity);
        pinnedFallbacks.Remove(identity);
        departedFallbacks.Remove(identity);
    }

    internal void ResetSelections()
    {
        selectedProviders.Clear();
        fallbackFrom.Clear();
        decisions.Clear();
        routeChanges.Clear();
        stabilized.Clear();
        waitingForReconnect.Clear();
        pinnedFallbacks.Clear();
        departedFallbacks.Clear();
    }

    internal HashSet<string> GetAutomaticPauses(
        IReadOnlyList<PairSnapshot> pairs, Configuration configuration,
        IReadOnlyList<ProviderStatus> providers, IReadOnlySet<string> visibleCharacters)
    {
        var desired = new HashSet<string>(previousPauses.Count, StringComparer.Ordinal);
        var now = clock();
        if (routeChanges.Count > 0) AgeRouteChanges(now);
        foreach (var drops in providerDrops.Values)
            while (drops.Count > 0 && Stopwatch.GetElapsedTime(drops.Peek(), now) > FlapWindow) drops.Dequeue();
        connected.Clear();
        foreach (var provider in providers)
        {
            if (provider.Connected) connected.Add(provider.Provider);
            if (provider.Connected) disconnectedSince.Remove(provider.Provider);
            else if (disconnectedSince.TryAdd(provider.Provider, now) && seenConnected.Contains(provider.Provider))
            {
                if (!providerDrops.TryGetValue(provider.Provider, out var drops)) providerDrops[provider.Provider] = drops = new();
                drops.Enqueue(now);
            }
            if (provider.Connected) seenConnected.Add(provider.Provider);
        }
        waitingForReconnect.Clear();
        foreignPausesToResume.Clear();
        newlyStabilized.Clear();
        decisions.Clear();
        if (!configuration.AutomaticManagement)
        {
            ResetSelections();
            previousPauses.Clear();
            return desired;
        }

        if (!configuration.KeepFallbackUntilReentry)
        {
            pinnedFallbacks.Clear();
            departedFallbacks.Clear();
        }
        else
        {
            // Game-object presence is independent of a sync handler being paused or disconnected.
            // Require an observed departure followed by a return before using preferences again.
            foreach (var identity in pinnedFallbacks.ToArray())
            {
                if (!visibleCharacters.Contains(identity)) departedFallbacks.Add(identity);
                else if (departedFallbacks.Contains(identity)) ForgetSelection(identity);
            }
        }

        // Index settled backup pauses once. A character must not scan every other
        // character's pauses, or allocate a provider prefix for every global key.
        // Buffers are reused across passes so steady-state selection does not allocate per character.
        RecycleBuckets(previousByCharacter);
        foreach (var key in previousPauses)
        {
            if (!configuration.OwnedPauses.TryGetValue(key, out var owned) || owned.RestoreRequested
                || configuration.ManualPauses.Contains(key) || configuration.AutomaticExceptions.Contains(key)) continue;
            Bucket(previousByCharacter, owned.CharacterIdentity).Add(key);
        }
        RecycleBuckets(groups);
        for (var index = 0; index < pairs.Count; index++)
        {
            var pair = pairs[index];
            if (pair.CharacterIdentity != null) Bucket(groups, pair.CharacterIdentity).Add(pair);
        }
        identities.Clear();
        identitySet.Clear();
        foreach (var identity in groups.Keys) if (identitySet.Add(identity)) identities.Add(identity);
        foreach (var identity in selectedProviders.Keys) if (identitySet.Add(identity)) identities.Add(identity);

        foreach (var identity in identities)
        {
            IReadOnlyList<PairSnapshot> group = groups.TryGetValue(identity, out var grouped) ? grouped : EmptyGroup;
            if (configuration.CharacterPauses.Contains(identity))
            {
                ForgetSelection(identity);
                continue;
            }

            // A user-requested cycle is temporary, not a reason to activate a backup.
            var cycling = false;
            foreach (var pair in group)
                if (pair.IsConnected && configuration.OwnedPauses.GetValueOrDefault(pair.Key)?.NativeCycle == true)
                {
                    cycling = true;
                    break;
                }
            if (cycling)
            {
                decisions[identity] = new(SelectionReason.Cycling, null, null, 0);
                foreach (var pair in group)
                    if (configuration.OwnedPauses.GetValueOrDefault(pair.Key) is { NativeCycle: false, RestoreRequested: false })
                        desired.Add(pair.Key);
                continue;
            }

            // Keep existing backup pauses during a brief outage; repeated refreshes do not restart the timer.
            var hasSelection = selectedProviders.TryGetValue(identity, out var selected);
            var selectedDisconnected = hasSelection && !connected.Contains(selected);
            if (selectedDisconnected
                && disconnectedSince.TryGetValue(selected, out var since)
                && Stopwatch.GetElapsedTime(since, now) <= DisconnectGrace)
            {
                waitingForReconnect.Add(identity);
                decisions[identity] = new(SelectionReason.WaitingForReconnect, selected, null, 0);
                PreservePauses(identity, selected);
                continue;
            }

            var orchestrate = configuration.ControlMode == SyncControlMode.Orchestrator && group.Count > 1;
            var hasPreference = configuration.PreferredProviders.TryGetValue(identity, out var preferred);
            var pinned = configuration.KeepFallbackUntilReentry && pinnedFallbacks.Contains(identity) && hasSelection;
            // Self-healing: a flapping route holds its current sync until the switches age out of the window.
            var stabilizing = !pinned && hasSelection && configuration.StabilizeUnstableRoutes && IsFlapping(identity);
            var keepCurrent = pinned || stabilizing;
            PairSnapshot? winner = null;
            var winnerRank = 0;
            var candidates = 0;
            foreach (var p in group)
            {
                if (!(p.IsConnected && (!p.OtherPaused || HoldsAsLeader(p)) && !p.ExternalHold
                    && !configuration.IsManuallyPaused(p)
                    && !configuration.AutomaticExceptions.Contains(p.Key)
                    && (p.Online || p.Visible || (visibleCharacters.Contains(identity) && IsRestorable(p)))
                    && (!p.OwnPaused || !p.UsesLocalHolds && (orchestrate || IsRestorable(p))))) continue;
                candidates++;
                var rank = keepCurrent && p.Provider == selected ? -2
                    : hasPreference && p.Provider == preferred ? -1 : Rank(p.Provider, configuration.Priority);
                if (winner == null || rank < winnerRank
                    || rank == winnerRank && (p.Provider < winner.Provider
                        || p.Provider == winner.Provider && string.CompareOrdinal(p.Key, winner.Key) < 0))
                {
                    winner = p;
                    winnerRank = rank;
                }
            }
            if (winner == null)
            {
                // Retain an outage decision until a fallback becomes available, and retain a pin
                // while a character is absent so their next observed return can reset it.
                if (!selectedDisconnected && !pinnedFallbacks.Contains(identity)) ForgetSelection(identity);
                decisions[identity] = new(SelectionReason.NoUsableRoute, null, hasSelection ? selected : null, 0);
                continue;
            }

            if (configuration.KeepFallbackUntilReentry && selectedDisconnected && winner.Provider != selected)
            {
                pinnedFallbacks.Add(identity);
                if (!visibleCharacters.Contains(identity)) departedFallbacks.Add(identity);
            }
            decisions[identity] = new(
                winner.OtherPaused ? SelectionReason.Leading
                : selectedDisconnected && winner.Provider != selected ? SelectionReason.FailedOver
                    : winnerRank == -2 && stabilizing ? SelectionReason.Stabilized
                    : winnerRank == -2 ? SelectionReason.KeptFallback
                    : winnerRank == -1 ? SelectionReason.Preferred
                    : candidates == 1 ? SelectionReason.OnlyRoute : SelectionReason.Priority,
                winner.Provider, winnerRank == -2 ? fallbackFrom.GetValueOrDefault(identity) : hasSelection ? selected : null, candidates);
            if (selectedDisconnected && winner.Provider != selected) fallbackFrom[identity] = selected;
            if (hasSelection && winner.Provider != selected) RecordRouteChange(identity, now);
            if (stabilizing && winnerRank == -2 && stabilized.Add(identity)) newlyStabilized.Add(identity);
            else if (!stabilizing) stabilized.Remove(identity);
            selectedProviders[identity] = winner.Provider;

            // Release the winner's pause while keeping existing backups held until restoration completes.
            PreservePauses(identity, winner.Provider);
            if (orchestrate && winner.OwnPaused && !configuration.OwnedPauses.ContainsKey(winner.Key))
                foreignPausesToResume.Add(winner.Key);
            if (winner.OwnPaused || winner.ManagerHeld
                || (configuration.OwnedPauses.TryGetValue(winner.Key, out var restoring) && restoring.RestoreRequested)) continue;

            foreach (var pair in group)
            {
                if (pair.Provider != winner.Provider && !configuration.IsManuallyPaused(pair)
                    && !configuration.AutomaticExceptions.Contains(pair.Key)
                    && (pair.Online || configuration.OwnedPauses.ContainsKey(pair.Key)))
                    desired.Add(pair.Key);
            }
        }
        previousPauses = desired;
        (otherPausedSince, nextOtherPausedSince) = (nextOtherPausedSince, otherPausedSince);
        nextOtherPausedSince.Clear();
        return desired;

        // Two XSM users with opposite priorities would otherwise pause each other's choice forever.
        // The leader keeps its route for the grace window; the follower yields at once, so they converge.
        bool HoldsAsLeader(PairSnapshot p)
        {
            var since = otherPausedSince.TryGetValue(p.Key, out var seen) ? seen : now;
            nextOtherPausedSince[p.Key] = since;
            return p.LeadsPeer && selectedProviders.TryGetValue(p.CharacterIdentity ?? "", out var current) && current == p.Provider
                && Stopwatch.GetElapsedTime(since, now) <= DisconnectGrace;
        }

        bool IsRestorable(PairSnapshot pair) => configuration.OwnedPauses.TryGetValue(pair.Key, out var owned)
            && owned.LocalHold == pair.UsesLocalHolds && (!owned.LocalHold || pair.ManagerHeld);

        void PreservePauses(string identity, SyncProvider winner)
        {
            if (!previousByCharacter.TryGetValue(identity, out var keys)) return;
            var winnerPrefix = ProviderPrefixes[winner];
            foreach (var key in keys)
                if (!key.StartsWith(winnerPrefix, StringComparison.Ordinal)) desired.Add(key);
        }
    }

    private static readonly IReadOnlyList<PairSnapshot> EmptyGroup = [];
    private static readonly Dictionary<SyncProvider, string> ProviderPrefixes =
        Enum.GetValues<SyncProvider>().ToDictionary(p => p, p => $"{p}|");
    private readonly Dictionary<string, List<string>> previousByCharacter = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<PairSnapshot>> groups = new(StringComparer.Ordinal);
    private readonly List<string> identities = [];
    private readonly HashSet<string> identitySet = new(StringComparer.Ordinal);
    private readonly HashSet<SyncProvider> connected = [];
    private readonly Stack<List<string>> spareKeyLists = new();
    private readonly Stack<List<PairSnapshot>> spareGroups = new();

    private void RecycleBuckets(Dictionary<string, List<string>> buckets)
    {
        foreach (var list in buckets.Values) { list.Clear(); spareKeyLists.Push(list); }
        buckets.Clear();
    }

    private void RecycleBuckets(Dictionary<string, List<PairSnapshot>> buckets)
    {
        foreach (var list in buckets.Values) { list.Clear(); spareGroups.Push(list); }
        buckets.Clear();
    }

    private List<string> Bucket(Dictionary<string, List<string>> buckets, string key)
    {
        if (!buckets.TryGetValue(key, out var list))
            buckets[key] = list = spareKeyLists.Count > 0 ? spareKeyLists.Pop() : [];
        return list;
    }

    private List<PairSnapshot> Bucket(Dictionary<string, List<PairSnapshot>> buckets, string key)
    {
        if (!buckets.TryGetValue(key, out var list))
            buckets[key] = list = spareGroups.Count > 0 ? spareGroups.Pop() : [];
        return list;
    }

    private static int Rank(SyncProvider provider, List<SyncProvider> priority)
    {
        var index = priority.IndexOf(provider);
        return index < 0 ? int.MaxValue : index;
    }
}
