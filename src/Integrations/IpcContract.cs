using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace XivSyncManager;

public sealed record ContractGap(SyncProvider Provider, string Type, string Member, bool Required, string Feature)
{
    public override string ToString() =>
        $"{Type}.{Member} is missing ({(Required ? "required" : "optional")}; affects {Feature})";
}

// The exact surface of each sync plugin XSM reflects into. Tests pin it against fakes of every sync,
// and the self-test checks it against the installed builds, so an upstream rename is named precisely.
internal static class IpcContract
{
    private sealed record Clause(string Type, string[] Alternatives, bool Required, string Feature, int Parameters = -1,
        SyncProvider[]? Only = null);

    private const string PairType = "PlayerData.Pairs.Pair";

    private static readonly Clause[] Clauses =
    [
        new("PlayerData.Pairs.PairManager", ["GetPairsSnapshot", "EnumeratePairs", "_allClientPairs"], true, "reading pairs", 0),
        new("WebAPI.ApiController", ["UserSetPairPermissions"], true, "pausing and media changes", 1),
        new("WebAPI.ApiController", ["_serverManager"], true, "telling accounts apart"),
        new("WebAPI.ApiController", ["UID"], true, "telling accounts apart"),
        new("WebAPI.ApiController", ["CreateConnectionsAsync", "CreateConnections"], false, "connect and disconnect buttons", 0),
        new("WebAPI.ApiController", ["CyclePauseAsync"], false, "cycling a pair", 1),
        new("PlayerData.Pairs.Pair", ["UserData"], true, "reading pairs"),
        new("PlayerData.Pairs.Pair", ["GetPauseReason"], false, "pause reasons", 0),
        new("PlayerData.Pairs.Pair", ["ReapplyCachedData", "ApplyLastReceivedData"], false, "reapplying appearance"),
        new("PlayerData.Pairs.Pair", ["HoldApplication"], false, "local holds", 2, [SyncProvider.Snowcloak]),
        new("PlayerData.Pairs.Pair", ["UnholdApplication"], false, "local holds", 2, [SyncProvider.Snowcloak]),
    ];

    internal static string[] Prefixes(SyncProvider provider) => provider switch
    {
        SyncProvider.Lightless => ["LightlessSync"],
        SyncProvider.Snowcloak => ["Snowcloak"],
        _ => ["MareSynchronos", "PlayerSync"],
    };

    internal static IReadOnlyList<ContractGap> Check(SyncProvider provider, Assembly assembly, string[]? prefixes = null)
    {
        var gaps = new List<ContractGap>();
        var missingTypes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var clause in Clauses)
        {
            if (clause.Only != null && !clause.Only.Contains(provider)) continue;
            var type = (prefixes ?? Prefixes(provider)).Select(p => assembly.GetType($"{p}.{clause.Type}")).FirstOrDefault(t => t != null);
            if (type == null)
            {
                // One missing type is one gap, not one per member.
                // The pair class is found through live instances, not by name, so its absence here is only a warning.
                if (missingTypes.Add(clause.Type))
                    gaps.Add(new(provider, clause.Type, "(type)", clause.Required && clause.Type != PairType, clause.Feature));
                continue;
            }
            if (!clause.Alternatives.Any(name => Has(type, name, clause.Parameters)))
                gaps.Add(new(provider, clause.Type, string.Join("|", clause.Alternatives), clause.Required, clause.Feature));
        }
        return gaps;
    }

    private static bool Has(Type type, string name, int parameters)
    {
        for (var t = type; t != null; t = t.BaseType)
        {
            const BindingFlags flags = ReflectionAccess.Members | BindingFlags.DeclaredOnly;
            if (t.GetProperty(name, flags) != null || t.GetField(name, flags) != null) return true;
            if (t.GetMethods(flags).Any(m => m.Name == name && (parameters < 0 || m.GetParameters().Length == parameters)))
                return true;
        }
        return false;
    }
}
