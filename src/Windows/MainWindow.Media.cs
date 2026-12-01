using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace XivSyncManager.Windows;

public sealed partial class MainWindow
{
    private void DrawMediaPopup(string popup, string title, IReadOnlyList<PairSnapshot> pairs, IEnumerable<SyncProvider> providers)
    {
        ImGui.SetNextWindowSizeConstraints(Vector2.Zero, new Vector2(620, 650) * ImGuiHelpers.GlobalScale);
        if (!ImGui.BeginPopup(popup)) return;
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + 540 * ImGuiHelpers.GlobalScale);
        ImGui.TextUnformatted(title);
        ImGui.Separator();
        var listed = plugin.Configuration.Priority.Where(providers.Contains).ToArray();
        if (listed.Length > 1) { DrawMediaControls("All syncs", pairs); ImGui.Separator(); }
        foreach (var provider in listed)
        {
            using var id = ImRaii.PushId(provider.ToString());
            var routes = pairs.Where(p => p.Provider == provider).ToArray();
            DrawMediaControls(provider.DisplayName(), routes);
        }
        if (pairs.Count == 0)
            ImGui.TextWrapped("No identified pairs are available. Reconnect the sync and wait for this character to be identified.");
        var errors = pairs.Select(plugin.Coordinator.MediaErrorFor).Where(e => e != null).Distinct().ToArray();
        foreach (var error in errors) ImGui.TextWrapped("Could not update: " + error);
        if (popup == "globalMedia")
            foreach (var error in plugin.Coordinator.MediaErrors.Except(pairs.Where(p => plugin.Coordinator.MediaErrorFor(p) != null)
                         .Select(p => $"{p.Provider.DisplayName()}: {plugin.Coordinator.MediaErrorFor(p)}")))
                ImGui.TextWrapped("Could not update: " + error);
        ImGui.Separator();
        ImGui.TextDisabled("Green = on, amber = off, grey = mixed or N/A. Saved by the sync plugins.");
        Tooltip("Restrictions work in both directions; you can't lift the other player's. Only listed pairs on connected syncs change. Individual choices override syncshell defaults where the sync supports it.");
        ImGui.PopTextWrapPos();
        ImGui.EndPopup();
    }

    private void DrawMediaControls(string title, IReadOnlyList<PairSnapshot> pairs)
    {
        var coordinator = plugin.Coordinator;
        using var id = ImRaii.PushId(title);
        var editable = pairs.Where(p => p.Media.CanEdit).ToArray();
        var busy = editable.Any(p => !coordinator.CanChangeMedia(p));
        foreach (var kind in new[] { MediaKind.Sounds, MediaKind.Vfx, MediaKind.Animations })
        {
            if (kind != MediaKind.Sounds) ImGui.SameLine();
            var label = MediaLabel(kind);
            var allPaused = editable.Length > 0 && editable.All(p => p.Media.Disabled.HasFlag(kind));
            var mixed = editable.Any(p => p.Media.Disabled.HasFlag(kind)) && !allPaused;
            var otherPaused = editable.Count(p => p.Media.OtherDisabled.HasFlag(kind));
            bool? on = editable.Length == 0 || mixed ? null : !allPaused;
            using (ImRaii.Disabled(editable.Length == 0 || busy))
                if (MediaToggle(kind, on))
                    coordinator.SetMedia(editable, kind, !allPaused);
            Tooltip(editable.Length == 0 ? $"{label}: N/A. No editable pairs are available on this sync."
                : busy ? "Wait for pending sync or media changes to finish."
                : $"{label}: {(allPaused ? "off" : mixed ? "mixed" : "on")}. Click to {(allPaused ? "enable" : "disable")} for {editable.Length} pair(s)."
                    + (otherPaused > 0 ? $"\n{otherPaused} pair(s) also have this disabled on the other player's side. You cannot remove their restriction." : ""));
        }
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(title);
        if (busy) { ImGui.SameLine(); ImGui.TextDisabled("Updating…"); }
        var theirRestrictions = new[] { MediaKind.Sounds, MediaKind.Vfx, MediaKind.Animations }
            .Where(kind => editable.Any(p => p.Media.OtherDisabled.HasFlag(kind)))
            .Select(MediaLabel);
        if (theirRestrictions.Any())
            ImGui.TextDisabled("Off on their side: " + string.Join(", ", theirRestrictions));
        foreach (var unavailable in pairs.Where(p => !p.Media.CanEdit).Select(p => p.Media.Description).Distinct())
            ImGui.TextDisabled("N/A: " + unavailable);
        if (pairs.Count == 0) ImGui.TextDisabled("Disconnected or no identified pair.");
    }

    private void DrawRecentAudio()
    {
        ImGui.TextUnformatted("Recent audio · last 60 seconds");
        var pairs = plugin.Coordinator.Pairs.Where(p => p.Audio.Recent)
            .OrderByDescending(p => p.Audio.Playing).ThenByDescending(p => p.Audio.LastPlayedAt ?? p.Audio.LastLoadedAt).ToArray();
        if (pairs.Length == 0) ImGui.TextDisabled("No recent audio activity reported.");
        foreach (var pair in pairs)
        {
            using var id = ImRaii.PushId(pair.Key);
            ImGui.Separator();
            ImGui.TextUnformatted(pair.CharacterName ?? (pair.PlayerName.Length > 0 ? pair.PlayerName : pair.Label + " (account)"));
            ImGui.TextColored(pair.Audio.Playing ? Palette.GoodText : ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled], AudioLabel(pair));
            Tooltip(pair.Audio.Description);
            ImGui.SameLine();
            if (ImGui.SmallButton("Media…")) ImGui.OpenPopup("audioMedia");
            DrawMediaPopup("audioMedia", pair.CharacterName ?? pair.Label, [pair], [pair.Provider]);
        }
        var unavailable = plugin.Coordinator.Pairs.Where(p => !p.Audio.Supported).Select(p => p.Audio.Description).Distinct();
        foreach (var reason in unavailable) ImGui.TextDisabled(reason);
    }

    private static string AudioLabel(PairSnapshot pair)
    {
        var state = pair.Audio.Playing ? "Playing audio"
            : pair.Audio.LastPlayedAt != null ? "Audio recently playing" : "Sound loaded";
        var at = pair.Audio.LastPlayedAt ?? pair.Audio.LastLoadedAt;
        var elapsed = at == null || pair.Audio.Playing ? "" : $" · {Math.Max(0, (int)(DateTime.UtcNow - at.Value).TotalSeconds)}s ago";
        return $"{pair.Provider.DisplayName()} · {state}{elapsed}";
    }
}
