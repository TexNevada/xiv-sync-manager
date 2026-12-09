using System;
using System.Collections.Generic;
using System.Linq;

namespace XivSyncManager;

// Values are persisted in configuration; keep existing choices stable when adding options.
public enum IndexRetention { None = 0, Days30 = 1, Days60 = 2, Days90 = 3, Days180 = 4, OneYear = 5, Days7 = 6 }

// Interface: send requests, step back when a sync plugin changes a pause XSM applied.
// Orchestrator: XSM's decision wins; external pause flips on managed duplicates are reverted.
public enum SyncControlMode { Interface = 0, Orchestrator = 1 }

public sealed class IndexedCharacterActivity
{
    internal IndexedCharacterActivity Copy() => (IndexedCharacterActivity)MemberwiseClone();
    public DateTime TrackingStartedUtc { get; set; }
    public DateTime? LastSeenOnlineUtc { get; set; }
}

public sealed class CachedDuplicateCharacter
{
    internal CachedDuplicateCharacter Copy()
    {
        var copy = (CachedDuplicateCharacter)MemberwiseClone();
        copy.Routes = new(Routes, StringComparer.Ordinal);
        return copy;
    }
    public string DisplayName { get; set; } = string.Empty;
    public Dictionary<string, SyncProvider> Routes { get; set; } = new(StringComparer.Ordinal);
}

public sealed class ObservedCharacter
{
    internal ObservedCharacter Copy() => (ObservedCharacter)MemberwiseClone();
    public string Identity { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Ident { get; set; } = string.Empty;
}

internal static class CharacterIndexRetention
{
    internal static (bool IndexChanged, bool ActivityChanged, HashSet<string> Online) UpdateActivity(
        Dictionary<string, IndexedCharacterActivity> activities, IEnumerable<string> indexedIdentities,
        IEnumerable<(string Identity, bool Online)> presence, DateTime now)
    {
        // Callers that cache a filtered ordinal set skip rebuilding it on every refresh.
        var indexed = indexedIdentities is HashSet<string> set && ReferenceEquals(set.Comparer, StringComparer.Ordinal)
            && !set.Contains(string.Empty)
            ? set : indexedIdentities.Where(i => !string.IsNullOrEmpty(i)).ToHashSet(StringComparer.Ordinal);
        var changed = false;
        foreach (var identity in indexed)
        {
            if (!activities.TryGetValue(identity, out var activity))
            {
                activities[identity] = new() { TrackingStartedUtc = now };
                changed = true;
            }
            else if (activity.TrackingStartedUtc == default)
            {
                activity.TrackingStartedUtc = now;
                changed = true;
            }
        }
        List<string>? stale = null;
        foreach (var identity in activities.Keys)
            if (!indexed.Contains(identity)) (stale ??= []).Add(identity);
        foreach (var identity in stale ?? [])
        {
            activities.Remove(identity);
            changed = true;
        }
        var online = presence.Where(p => p.Online && indexed.Contains(p.Identity))
            .Select(p => p.Identity).ToHashSet(StringComparer.Ordinal);
        var activityChanged = false;
        foreach (var identity in online)
        {
            var activity = activities[identity];
            if (activity.LastSeenOnlineUtc == null || now > activity.LastSeenOnlineUtc)
            {
                activity.LastSeenOnlineUtc = now;
                activityChanged = true;
            }
        }
        return (changed, activityChanged, online);
    }

    internal static HashSet<string> RemoveExpired(Dictionary<string, IndexedCharacterActivity> activities,
        Dictionary<string, ObservedCharacter> observations, Dictionary<string, CachedDuplicateCharacter> duplicates,
        IndexRetention retention, DateTime now)
    {
        var expired = activities.Where(entry => IsExpired(entry.Value, retention, now))
            .Select(entry => entry.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var key in observations.Where(entry => expired.Contains(entry.Value.Identity))
                     .Select(entry => entry.Key).ToArray())
            observations.Remove(key);
        foreach (var identity in expired)
        {
            duplicates.Remove(identity);
            activities.Remove(identity);
        }
        return expired;
    }

    internal static bool IsExpired(IndexedCharacterActivity activity, IndexRetention retention, DateTime now)
    {
        var since = activity.LastSeenOnlineUtc ?? activity.TrackingStartedUtc;
        // Entries from before activity tracking get a baseline before they can expire.
        if (since == default || now <= since) return false;
        return retention switch
        {
            IndexRetention.Days7 => now - since > TimeSpan.FromDays(7),
            IndexRetention.Days30 => now - since > TimeSpan.FromDays(30),
            IndexRetention.Days60 => now - since > TimeSpan.FromDays(60),
            IndexRetention.Days90 => now - since > TimeSpan.FromDays(90),
            IndexRetention.Days180 => now - since > TimeSpan.FromDays(180),
            IndexRetention.OneYear => since.Year < 9999 && now > since.AddYears(1),
            _ => false,
        };
    }
}
