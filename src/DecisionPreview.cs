using System;
using System.Collections.Generic;
using System.Linq;

namespace XivSyncManager;

public sealed record RouteChange(string Identity, SyncProvider? From, SyncProvider? To)
{
    public string Describe(string name) =>
        $"{name}: {From?.DisplayName() ?? "none"} -> {To?.DisplayName() ?? "none"}";
}

// Answers "what would happen if" by running one pass of a cloned engine. The live engine is never touched.
internal static class DecisionPreview
{
    internal static IReadOnlyList<RouteChange> Preview(DuplicatePolicy live, long now, IReadOnlyList<PairSnapshot> pairs,
        Configuration current, IReadOnlyList<ProviderStatus> providers, IReadOnlySet<string> visible,
        Action<Configuration> change, Action<DuplicatePolicy>? reset = null)
    {
        var clone = new DuplicatePolicy(() => 0);
        clone.ImportState(live.ExportState(now));
        var settings = ReplaySettings.From(current).ToConfiguration();
        change(settings);
        // Mirror what the real setter does to the engine, such as clearing pinned fallbacks.
        reset?.Invoke(clone);
        clone.GetAutomaticPauses(pairs, settings, providers, visible);
        var changes = new List<RouteChange>();
        foreach (var (identity, decision) in live.Decisions)
        {
            var next = clone.DecisionFor(identity)?.Provider;
            if (next != decision.Provider) changes.Add(new(identity, decision.Provider, next));
        }
        changes.Sort((a, b) => string.CompareOrdinal(a.Identity, b.Identity));
        return changes;
    }

    internal static string Summarize(IReadOnlyList<RouteChange> changes, Func<string, string> name, int limit = 8)
    {
        if (changes.Count == 0) return "No character would change sync.";
        var lines = changes.Take(limit).Select(c => c.Describe(name(c.Identity))).ToList();
        if (changes.Count > limit) lines.Add($"...and {changes.Count - limit} more");
        return $"{changes.Count} character{(changes.Count == 1 ? "" : "s")} would change sync:\n" + string.Join("\n", lines);
    }
}
