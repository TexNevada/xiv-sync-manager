using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace XivSyncManager;

public sealed record ReplayPair(SyncProvider Provider, string Key, string Identity, bool Online, bool Visible,
    bool OwnPaused, bool OtherPaused, bool ExternalHold, bool ManagerHeld, bool ZoneSyncOnly, bool Connected, bool LocalHolds)
{
    // Recorded as a flag, so anonymized UIDs cannot change who leads.
    public bool Leads { get; init; }
}

public sealed record ReplayOwnedPause(string CharacterIdentity, bool LocalHold, bool NativeCycle, bool RestoreRequested);

public sealed record ReplaySettings(bool AutomaticManagement, SyncControlMode ControlMode, bool KeepFallbackUntilReentry,
    bool StabilizeUnstableRoutes, List<SyncProvider> Priority, Dictionary<string, SyncProvider> PreferredProviders,
    List<string> ManualPauses, List<string> AutomaticExceptions, List<string> CharacterPauses,
    Dictionary<string, ReplayOwnedPause> OwnedPauses)
{
    internal static ReplaySettings From(Configuration c) => new(c.AutomaticManagement, c.ControlMode,
        c.KeepFallbackUntilReentry, c.StabilizeUnstableRoutes, [.. c.Priority], new(c.PreferredProviders, StringComparer.Ordinal),
        [.. c.ManualPauses], [.. c.AutomaticExceptions], [.. c.CharacterPauses],
        c.OwnedPauses.ToDictionary(e => e.Key, e => new ReplayOwnedPause(e.Value.CharacterIdentity, e.Value.LocalHold,
            e.Value.NativeCycle, e.Value.RestoreRequested), StringComparer.Ordinal));

    internal Configuration ToConfiguration()
    {
        var c = new Configuration
        {
            AutomaticManagement = AutomaticManagement, ControlMode = ControlMode,
            KeepFallbackUntilReentry = KeepFallbackUntilReentry, StabilizeUnstableRoutes = StabilizeUnstableRoutes,
            Priority = [.. Priority], PreferredProviders = new(PreferredProviders, StringComparer.Ordinal),
            ManualPauses = new(ManualPauses, StringComparer.Ordinal),
            AutomaticExceptions = new(AutomaticExceptions, StringComparer.Ordinal),
            CharacterPauses = new(CharacterPauses, StringComparer.Ordinal),
        };
        foreach (var (key, owned) in OwnedPauses)
            c.OwnedPauses[key] = new() { CharacterIdentity = owned.CharacterIdentity, LocalHold = owned.LocalHold,
                NativeCycle = owned.NativeCycle, RestoreRequested = owned.RestoreRequested, Confirmed = true };
        return c;
    }
}

public sealed record ReplayDecision(SelectionReason Reason, SyncProvider? Provider, SyncProvider? Previous, int Candidates);

public sealed record ReplayFrame(double ElapsedMs, Dictionary<SyncProvider, bool> Providers, List<ReplayPair> Pairs,
    List<string> Visible, ReplaySettings Settings, SortedDictionary<string, ReplayDecision> Decisions, List<string> Pauses)
{
    // Engine memory before this pass. Only the first exported frame keeps it.
    public EngineState? Before { get; init; }
}

public sealed record ReplayMismatch(int Frame, string What, string Expected, string Actual);

// Records the engine's exact inputs and outputs so a session can be replayed bit-for-bit in tests.
// Off by default: recording copies every pair once per refresh.
internal sealed class DecisionRecorder(int capacity = 600)
{
    private readonly Queue<ReplayFrame> frames = new();
    private long? origin;
    private string? lastInputs;
    private EngineState? before;

    // Call before the engine pass so the recording can start from the engine's real memory.
    internal void BeginPass(long timestamp, DuplicatePolicy policy)
    {
        if (!Enabled) return;
        origin ??= timestamp;
        before = policy.ExportState(origin.Value);
    }

    internal bool Enabled { get; set; }
    internal int Count => frames.Count;
    internal IReadOnlyList<ReplayFrame> Frames =>
        [.. frames.Select((f, i) => i == 0 ? f : f with { Before = null })];

    internal void Clear()
    {
        frames.Clear();
        origin = null;
        lastInputs = null;
        before = null;
    }

    internal void Record(long timestamp, IReadOnlyList<PairSnapshot> pairs, Configuration configuration,
        IReadOnlyList<ProviderStatus> providers, IReadOnlySet<string> visible, DuplicatePolicy policy, IReadOnlySet<string> pauses)
    {
        if (!Enabled) return;
        origin ??= timestamp;
        var frame = new ReplayFrame(Stopwatch.GetElapsedTime(origin.Value, timestamp).TotalMilliseconds,
            providers.ToDictionary(p => p.Provider, p => p.Connected),
            [.. pairs.Select(p => new ReplayPair(p.Provider, p.Key, p.CharacterIdentity ?? "", p.Online, p.Visible, p.OwnPaused,
                p.OtherPaused, p.ExternalHold, p.ManagerHeld, p.ZoneSyncOnly, p.IsConnected, p.UsesLocalHolds) { Leads = p.LeadsPeer })],
            [.. visible.Order(StringComparer.Ordinal)], ReplaySettings.From(configuration),
            Snapshot(policy), [.. pauses.Order(StringComparer.Ordinal)]) { Before = before };
        before = null;
        // Skip idle passes: identical inputs and outputs add nothing, except time, which the next change carries.
        var fingerprint = DecisionReplay.Serialize([frame with { ElapsedMs = 0, Before = null }]);
        if (fingerprint == lastInputs) return;
        lastInputs = fingerprint;
        frames.Enqueue(frame);
        while (frames.Count > capacity) frames.Dequeue();
    }

    internal static SortedDictionary<string, ReplayDecision> Snapshot(DuplicatePolicy policy)
    {
        var result = new SortedDictionary<string, ReplayDecision>(StringComparer.Ordinal);
        foreach (var (identity, d) in policy.Decisions) result[identity] = new(d.Reason, d.Provider, d.Previous, d.Candidates);
        return result;
    }
}

public static class DecisionReplay
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string Serialize(IReadOnlyList<ReplayFrame> frames) => JsonSerializer.Serialize(frames, Options);

    public static IReadOnlyList<ReplayFrame> Deserialize(string json) =>
        JsonSerializer.Deserialize<List<ReplayFrame>>(json, Options) ?? [];

    // Replace names and server IDs with stable placeholders. Provider prefixes stay because the engine reads them.
    public static IReadOnlyList<ReplayFrame> Anonymize(IReadOnlyList<ReplayFrame> frames)
    {
        var ids = new Dictionary<string, string>(StringComparer.Ordinal);
        var keys = new Dictionary<string, string>(StringComparer.Ordinal);
        string Id(string id) => id.Length == 0 ? id : ids.TryGetValue(id, out var v) ? v : ids[id] = $"Character{ids.Count + 1}";
        string Key(string key)
        {
            if (keys.TryGetValue(key, out var v)) return v;
            var bar = key.IndexOf('|');
            return keys[key] = (bar < 0 ? "" : key[..(bar + 1)]) + $"pair{keys.Count + 1}";
        }
        return [.. frames.Select(f => f with
        {
            Pairs = [.. f.Pairs.Select(p => p with { Key = Key(p.Key), Identity = Id(p.Identity) })],
            Visible = [.. f.Visible.Select(Id)],
            Pauses = [.. f.Pauses.Select(Key)],
            Decisions = new(f.Decisions.ToDictionary(e => Id(e.Key), e => e.Value), StringComparer.Ordinal),
            Before = f.Before is not { } b ? null : b with
            {
                Selected = b.Selected.ToDictionary(e => Id(e.Key), e => e.Value, StringComparer.Ordinal),
                FallbackFrom = b.FallbackFrom.ToDictionary(e => Id(e.Key), e => e.Value, StringComparer.Ordinal),
                Pinned = [.. b.Pinned.Select(Id)], Departed = [.. b.Departed.Select(Id)],
                PreviousPauses = [.. b.PreviousPauses.Select(Key)],
                OtherPausedSinceMs = b.OtherPausedSinceMs.ToDictionary(e => Key(e.Key), e => e.Value, StringComparer.Ordinal),
                RouteChangesMs = b.RouteChangesMs.ToDictionary(e => Id(e.Key), e => e.Value, StringComparer.Ordinal),
            },
            Settings = f.Settings with
            {
                PreferredProviders = f.Settings.PreferredProviders.ToDictionary(e => Id(e.Key), e => e.Value, StringComparer.Ordinal),
                ManualPauses = [.. f.Settings.ManualPauses.Select(Key)],
                AutomaticExceptions = [.. f.Settings.AutomaticExceptions.Select(Key)],
                CharacterPauses = [.. f.Settings.CharacterPauses.Select(Id)],
                OwnedPauses = f.Settings.OwnedPauses.ToDictionary(e => Key(e.Key),
                    e => e.Value with { CharacterIdentity = Id(e.Value.CharacterIdentity) }, StringComparer.Ordinal),
            },
        })];
    }

    internal static PairSnapshot ToPair(ReplayPair p) => new()
    {
        Provider = p.Provider, Key = p.Key, Uid = p.Key, Label = p.Identity, Ident = p.Key,
        CharacterIdentity = p.Identity.Length == 0 ? null : p.Identity, Online = p.Online, Visible = p.Visible,
        OwnPaused = p.OwnPaused, OtherPaused = p.OtherPaused, ExternalHold = p.ExternalHold, ManagerHeld = p.ManagerHeld,
        ZoneSyncOnly = p.ZoneSyncOnly, Permissions = "", PauseReason = "", RouteConnected = p.Connected, RouteLocalHolds = p.LocalHolds, RouteLeads = p.Leads,
    };

    // Feeds every frame through a fresh engine. `settings` lets callers ask "what if" with different preferences.
    public static IReadOnlyList<(SortedDictionary<string, ReplayDecision> Decisions, List<string> Pauses)> Run(
        IReadOnlyList<ReplayFrame> frames, Func<ReplaySettings, ReplaySettings>? settings = null)
    {
        var ticks = 0L;
        var policy = new DuplicatePolicy(() => ticks);
        if (frames.Count > 0 && frames[0].Before is { } start) policy.ImportState(start);
        var results = new List<(SortedDictionary<string, ReplayDecision>, List<string>)>(frames.Count);
        foreach (var frame in frames)
        {
            ticks = (long)(frame.ElapsedMs * Stopwatch.Frequency / 1000.0);
            var config = (settings?.Invoke(frame.Settings) ?? frame.Settings).ToConfiguration();
            var providers = frame.Providers.Select(p => new ProviderStatus { Provider = p.Key, Connected = p.Value, Description = "" }).ToArray();
            var pairs = frame.Pairs.Where(p => !p.ZoneSyncOnly).Select(ToPair).ToArray();
            var pauses = policy.GetAutomaticPauses(pairs, config, providers, new HashSet<string>(frame.Visible, StringComparer.Ordinal));
            results.Add((DecisionRecorder.Snapshot(policy), [.. pauses.Order(StringComparer.Ordinal)]));
        }
        return results;
    }

    public static IReadOnlyList<ReplayMismatch> Verify(IReadOnlyList<ReplayFrame> frames)
    {
        var mismatches = new List<ReplayMismatch>();
        var results = Run(frames);
        for (var i = 0; i < frames.Count; i++)
        {
            var (decisions, pauses) = results[i];
            foreach (var identity in frames[i].Decisions.Keys.Union(decisions.Keys))
            {
                var expected = frames[i].Decisions.GetValueOrDefault(identity);
                var actual = decisions.GetValueOrDefault(identity);
                if (expected != actual) mismatches.Add(new(i, $"decision {identity}", $"{expected}", $"{actual}"));
            }
            if (!frames[i].Pauses.SequenceEqual(pauses))
                mismatches.Add(new(i, "pauses", string.Join(",", frames[i].Pauses), string.Join(",", pauses)));
        }
        return mismatches;
    }
}
