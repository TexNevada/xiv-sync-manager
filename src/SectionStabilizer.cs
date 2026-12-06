using System;
using System.Collections.Generic;

namespace XivSyncManager;

// Debounces Sync List section moves (Nearby/Online/Offline). A character must report its new
// section for the whole hold time before its row moves; brief flaps leave the row where it is.
// First sightings are shown immediately. Display only: management decisions use live pair state.
internal sealed class SectionStabilizer(TimeSpan hold)
{
    private readonly Dictionary<string, Entry> entries = new(StringComparer.Ordinal);
    private int generation;

    internal (bool Online, bool Nearby) Stabilize(string identity, bool online, bool nearby, DateTime now, bool immediate = false)
    {
        if (immediate || !entries.TryGetValue(identity, out var entry))
        {
            entries[identity] = new(online, nearby, online, nearby, now, generation);
            return (online, nearby);
        }
        if (entry.Online == online && entry.Nearby == nearby)
        {
            entries[identity] = entry with { PendingOnline = online, PendingNearby = nearby, Seen = generation };
            return (online, nearby);
        }
        if (entry.PendingOnline != online || entry.PendingNearby != nearby)
            entry = entry with { PendingOnline = online, PendingNearby = nearby, Since = now };
        if (now - entry.Since >= hold) entry = entry with { Online = online, Nearby = nearby };
        entries[identity] = entry with { Seen = generation };
        return (entry.Online, entry.Nearby);
    }

    // True while any character is shown in an older section, so the view must be rebuilt later.
    internal bool HasPending
    {
        get
        {
            foreach (var entry in entries.Values)
                if (entry.Online != entry.PendingOnline || entry.Nearby != entry.PendingNearby) return true;
            return false;
        }
    }

    // Call after each full pass; forgets characters that were not reported in that pass.
    internal void EndPass()
    {
        List<string>? stale = null;
        foreach (var (identity, entry) in entries)
            if (entry.Seen != generation) (stale ??= []).Add(identity);
        foreach (var identity in stale ?? []) entries.Remove(identity);
        generation++;
    }

    internal void Clear() => entries.Clear();

    private sealed record Entry(bool Online, bool Nearby, bool PendingOnline, bool PendingNearby, DateTime Since, int Seen);
}
