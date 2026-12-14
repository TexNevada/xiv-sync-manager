using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace XivSyncManager;

public static class SyncProviderNames
{
    public static string DisplayName(this SyncProvider provider) => provider switch
    {
        SyncProvider.Lightless => "Lightless Sync",
        SyncProvider.Snowcloak => "Snowcloak",
        _ => "PlayerSync",
    };
}

public sealed class PairSnapshot
{
    public required SyncProvider Provider { get; init; }
    public required string Key { get; init; }
    public required string Uid { get; init; }
    public required string Label { get; init; }
    public required string Ident { get; init; }
    public string PlayerName { get; init; } = string.Empty;
    public string? CharacterIdentity { get; set; }
    public string? CharacterName { get; set; }
    public nint Address { get; init; }
    public bool Online { get; init; }
    public bool Visible { get; init; }
    public bool OwnPaused { get; init; }
    public bool OtherPaused { get; init; }
    public bool ExternalHold { get; init; }
    public bool ManagerHeld { get; init; }
    public bool ManagerFullyHeld { get; init; }
    // PlayerSync proximity pairs without a direct pair or regular shell; never auto-managed.
    public bool ZoneSyncOnly { get; init; }
    // Individually paired (not only via a syncshell).
    public bool DirectPair { get; init; }
    // Native Sticky/preferred permissions set for this user.
    public bool PreferredPermissions { get; init; }
    public required string Permissions { get; init; }
    public required string PauseReason { get; init; }
    public ProfileStatus Profile { get; init; } = new(ProfileAvailability.Unknown, "Profile has not been checked.");
    public MediaStatus Media { get; init; } = new(false, "", MediaKind.None, MediaKind.None, "Media controls are unavailable.");
    public SoundActivity Audio { get; set; } = new(false, null, false, null, "Audio activity is unavailable.");
    internal object Pair { get; init; } = null!;
    internal ReflectionSyncAdapter Adapter { get; init; } = null!;
}

public enum ProfileAvailability { Available, Cached, NoProfile, Unknown, Unavailable, Paused }

public sealed record ProfileStatus(ProfileAvailability Availability, string Description,
    bool CanOpen = false, string OpenUnavailableReason = "")
{
    public string Label => Availability switch
    {
        ProfileAvailability.Available => "Has profile",
        ProfileAvailability.Cached => "Cached profile",
        ProfileAvailability.NoProfile => "No profile reported",
        ProfileAvailability.Unavailable => "Profile unavailable",
        ProfileAvailability.Paused => "Profile hidden while paused",
        _ => "Not checked",
    };
}

[Flags]
public enum MediaKind { None = 0, Animations = 1, Sounds = 2, Vfx = 4 }

public sealed record MediaStatus(bool CanEdit, string Permissions, MediaKind Disabled, MediaKind OtherDisabled, string Description);

public sealed record SoundActivity(bool Supported, DateTime? LastLoadedAt, bool Playing, DateTime? LastPlayedAt, string Description)
{
    public bool Recent => Playing || DateTime.UtcNow - (LastPlayedAt ?? LastLoadedAt ?? DateTime.MinValue) <= TimeSpan.FromSeconds(60);
}

public sealed class ProviderStatus
{
    public required SyncProvider Provider { get; init; }
    public required string Description { get; init; }
    public bool Connected { get; init; }
    public bool Available { get; init; }
    public bool LocalHolds { get; init; }
    public bool CanDisconnect { get; init; }
    public bool CanReconnect { get; init; }
    public string ConnectionUnavailableReason { get; init; } = string.Empty;
    public string? PluginVersion { get; init; }
    // The sync loaded but XSM's reflection adapter could not bind to it (usually a sync update).
    public bool AdapterFailed { get; init; }
    public IntegrationReport Integrations { get; init; } = new([], "Fetching data.", Pending: true);
    public VramUsage Vram { get; init; } = VramUsage.Unavailable("Waiting for the first check.");
}

public sealed record VramUsage(long? Bytes, bool Partial, string Description)
{
    public static VramUsage Unavailable(string description) => new(null, false, description);
}

public enum IntegrationState { Ready, Missing, Disabled, Incompatible, NotReady, Conflict, Unknown }

public sealed record IntegrationResource(string Name, string ProjectUrl, string? RepositoryUrl, string SearchTerm);

public sealed record PluginIntegration(string Name, bool Required, string Feature,
    IntegrationState State, string Explanation, string SearchTerm)
{
    public IReadOnlyList<IntegrationResource> Resources { get; init; } = [];

    public bool NeedsAttention => State is not (IntegrationState.Ready or IntegrationState.Unknown);
    public string StatusLabel => State switch
    {
        IntegrationState.Ready => "Ready",
        IntegrationState.Missing => "Not installed",
        IntegrationState.Disabled => "Not enabled",
        IntegrationState.Incompatible => "Update needed",
        IntegrationState.NotReady => "Not ready",
        IntegrationState.Conflict => "Conflict",
        _ => "Unable to check",
    };
}

public sealed record IntegrationReport(IReadOnlyList<PluginIntegration> Plugins, string? Notice = null, bool Pending = false)
{
    public int RequiredProblems => Plugins.Count(p => p.Required && p.NeedsAttention);
    public int OptionalProblems => Plugins.Count(p => !p.Required && p.NeedsAttention);
    public bool Incomplete => Pending || Notice != null || Plugins.Any(p => p.State == IntegrationState.Unknown);
}

public sealed record DuplicateCharacter(string Identity, string DisplayName, bool Online,
    IReadOnlyList<SyncProvider> Providers, IReadOnlyList<PairSnapshot> Pairs)
{
    public bool Nearby { get; init; }
    public bool Priority => Pairs.Any(p => p.DirectPair || p.PreferredPermissions);
}

public enum SelectionReason { Cycling, WaitingForReconnect, KeptFallback, FailedOver, Preferred, Priority, OnlyRoute, NoUsableRoute }

public readonly record struct SelectionDecision(SelectionReason Reason, SyncProvider? Provider, SyncProvider? Previous, int Candidates)
{
    public string Explain(bool unstable = false) => unstable
        ? $"{Explain()} This route has switched 3+ times in 10 minutes and may drop again."
        : Reason switch
    {
        SelectionReason.Cycling => "A sync is being cycled on request; backups stay paused until it finishes.",
        SelectionReason.WaitingForReconnect =>
            $"{Name(Provider)} disconnected under 5s ago; holding the current pauses while it reconnects.",
        SelectionReason.KeptFallback =>
            $"Active on {Name(Provider)}: {Name(Previous)} dropped earlier, and the fallback is held until this character leaves Nearby and returns.",
        SelectionReason.FailedOver =>
            $"Active on {Name(Provider)} because {Name(Previous)} was offline for more than 5s.",
        SelectionReason.Preferred => $"Active on {Name(Provider)} because it is this character's preferred sync.",
        SelectionReason.Priority =>
            $"Active on {Name(Provider)} because it ranks highest in the sync priority among {Candidates} usable routes.",
        SelectionReason.OnlyRoute => $"Active on {Name(Provider)} because it is the only usable route right now.",
        _ => "No sync can serve this character right now (offline, paused elsewhere, held, or disconnected).",
    };

    private static string Name(SyncProvider? provider) => provider?.DisplayName() ?? "the previous sync";
}

internal sealed class DuplicatePolicy
{
    private readonly Dictionary<string, SyncProvider> fallbackFrom = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SelectionDecision> decisions = new(StringComparer.Ordinal);
    internal SelectionDecision? DecisionFor(string identity) =>
        decisions.TryGetValue(identity, out var decision) ? decision : null;

    private static readonly TimeSpan DisconnectGrace = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan FlapWindow = TimeSpan.FromMinutes(10);
    private const int FlapThreshold = 3;
    private readonly Func<long> clock;
    private readonly Dictionary<string, Queue<long>> routeChanges = new(StringComparer.Ordinal);

    internal DuplicatePolicy() : this(Stopwatch.GetTimestamp) { }
    internal DuplicatePolicy(Func<long> clock) => this.clock = clock;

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
    private readonly Dictionary<string, SyncProvider> selectedProviders = new(StringComparer.Ordinal);
    private readonly HashSet<string> waitingForReconnect = new(StringComparer.Ordinal);
    private readonly HashSet<string> pinnedFallbacks = new(StringComparer.Ordinal);
    private readonly HashSet<string> departedFallbacks = new(StringComparer.Ordinal);
    private HashSet<string> previousPauses = new(StringComparer.Ordinal);
    private readonly HashSet<string> foreignPausesToResume = new(StringComparer.Ordinal);

    internal IReadOnlyCollection<string> ForeignPausesToResume => foreignPausesToResume;
    internal bool IsWaitingForReconnect(string identity) => waitingForReconnect.Contains(identity);
    internal bool IsKeepingFallback(string identity) => pinnedFallbacks.Contains(identity);
    internal SyncProvider? SelectedProvider(string identity) =>
        selectedProviders.TryGetValue(identity, out var provider) ? provider : null;

    internal void ForgetSelection(string identity)
    {
        selectedProviders.Remove(identity);
        fallbackFrom.Remove(identity);
        decisions.Remove(identity);
        routeChanges.Remove(identity);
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
        connected.Clear();
        foreach (var provider in providers)
        {
            if (provider.Connected) connected.Add(provider.Provider);
            if (provider.Connected) disconnectedSince.Remove(provider.Provider);
            else disconnectedSince.TryAdd(provider.Provider, now);
        }
        waitingForReconnect.Clear();
        foreignPausesToResume.Clear();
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
                if (pair.Adapter.Connected && configuration.OwnedPauses.GetValueOrDefault(pair.Key)?.NativeCycle == true)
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
            var keepCurrent = configuration.KeepFallbackUntilReentry && pinnedFallbacks.Contains(identity) && hasSelection;
            PairSnapshot? winner = null;
            var winnerRank = 0;
            var candidates = 0;
            foreach (var p in group)
            {
                if (!(p.Adapter.Connected && !p.OtherPaused && !p.ExternalHold
                    && !configuration.IsManuallyPaused(p)
                    && !configuration.AutomaticExceptions.Contains(p.Key)
                    && (p.Online || p.Visible || (visibleCharacters.Contains(identity) && IsRestorable(p)))
                    && (!p.OwnPaused || !p.Adapter.LocalHolds && (orchestrate || IsRestorable(p))))) continue;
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
                selectedDisconnected && winner.Provider != selected ? SelectionReason.FailedOver
                    : winnerRank == -2 ? SelectionReason.KeptFallback
                    : winnerRank == -1 ? SelectionReason.Preferred
                    : candidates == 1 ? SelectionReason.OnlyRoute : SelectionReason.Priority,
                winner.Provider, winnerRank == -2 ? fallbackFrom.GetValueOrDefault(identity) : hasSelection ? selected : null, candidates);
            if (selectedDisconnected && winner.Provider != selected) fallbackFrom[identity] = selected;
            if (hasSelection && winner.Provider != selected) RecordRouteChange(identity, now);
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
        return desired;

        bool IsRestorable(PairSnapshot pair) => configuration.OwnedPauses.TryGetValue(pair.Key, out var owned)
            && owned.LocalHold == pair.Adapter.LocalHolds && (!owned.LocalHold || pair.ManagerHeld);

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
