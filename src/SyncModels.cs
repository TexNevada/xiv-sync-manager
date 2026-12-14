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
    // Route state the engine reads. Replays and previews set these instead of a live adapter.
    internal bool? RouteConnected { get; init; }
    internal bool? RouteLocalHolds { get; init; }
    internal bool IsConnected => RouteConnected ?? Adapter.Connected;
    // Our own account UID on this sync. Both XSM users compare the same two UIDs, so they agree on who leads.
    public string? LocalUid { get; init; }
    internal bool? RouteLeads { get; init; }
    internal bool LeadsPeer => RouteLeads ?? (!string.IsNullOrEmpty(LocalUid) && string.CompareOrdinal(LocalUid, Uid) < 0);
    internal bool UsesLocalHolds => RouteLocalHolds ?? Adapter.LocalHolds;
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

public enum SelectionReason { Cycling, WaitingForReconnect, KeptFallback, FailedOver, Preferred, Priority, OnlyRoute, NoUsableRoute, Stabilized, Leading }

public readonly record struct SelectionDecision(SelectionReason Reason, SyncProvider? Provider, SyncProvider? Previous, int Candidates)
{
    public string Explain(bool unstable = false) => unstable && Reason != SelectionReason.Stabilized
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
        SelectionReason.Stabilized =>
            $"Held on {Name(Provider)}: this route switched 3+ times in 10 minutes, so XSM stopped following reconnects until it settles.",
        SelectionReason.Leading =>
            $"Holding {Name(Provider)}: the other player's sync manager paused it. Your account leads this pair, so their side switches to match.",
        SelectionReason.Preferred => $"Active on {Name(Provider)} because it is this character's preferred sync.",
        SelectionReason.Priority =>
            $"Active on {Name(Provider)} because it ranks highest in the sync priority among {Candidates} usable routes.",
        SelectionReason.OnlyRoute => $"Active on {Name(Provider)} because it is the only usable route right now.",
        _ => "No sync can serve this character right now (offline, paused elsewhere, held, or disconnected).",
    };

    private static string Name(SyncProvider? provider) => provider?.DisplayName() ?? "the previous sync";
}
