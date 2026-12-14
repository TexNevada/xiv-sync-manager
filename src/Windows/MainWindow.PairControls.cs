using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility.Raii;

namespace XivSyncManager.Windows;

public sealed partial class MainWindow
{
    private string PairState(PairSnapshot pair) => plugin.Coordinator.IsPending(pair) ? "Updating…"
        : plugin.Coordinator.IsRetrying(pair) ? "Retrying automatically…"
        : pair.ManagerHeld || pair.OwnPaused || pair.OtherPaused || pair.ExternalHold ? "Paused"
        : pair.Visible ? "Nearby" : pair.Online ? "Online" : "Offline";

    private void DrawPairPause(PairSnapshot pair)
    {
        var coordinator = plugin.Coordinator;
        var resume = coordinator.IsManual(pair) || coordinator.IsOwned(pair);
        var external = pair.ExternalHold || pair.OtherPaused || pair.OwnPaused && !coordinator.IsOwned(pair);
        var characterPaused = pair.CharacterIdentity != null && plugin.Configuration.CharacterPauses.Contains(pair.CharacterIdentity);
        DrawHoldLock(pair);
        using (ImRaii.Disabled(coordinator.IsPending(pair) || external && !resume || characterPaused))
            if (ImGuiComponents.IconButton("pairPause", resume ? FontAwesomeIcon.Play : FontAwesomeIcon.Pause))
                coordinator.SetManualPause(pair, !resume);
        Tooltip(characterPaused ? "This character is paused across all routes. Resume the character first."
            : external && !resume ? "Paused by native permissions or another player. Resume in the original plugin; the manager will not silently override it."
            : resume ? "Release this route's manager-owned pause. Automatic priority and native restrictions still apply."
            : "Pause this provider route. The manager saves its restoration record before dispatch.");
    }

    private void DrawHoldLock(PairSnapshot pair)
    {
        var hold = plugin.Coordinator.HoldStateFor(pair);
        if (hold == HoldState.NotHeld) return;
        var (colour, tip) = hold switch
        {
            HoldState.Confirmed => (Palette.GoodText, "Held by XSM, and the sync plugin confirms it."),
            HoldState.Holding => (Palette.WarnText, "XSM is putting this player on hold…"),
            _ => (Palette.BadText, "This hold slipped: the sync plugin is running this player again. XSM is retrying."),
        };
        ImGui.AlignTextToFramePadding();
        using (ImRaii.PushFont(UiBuilder.IconFont))
            ImGui.TextColored(colour, (hold == HoldState.Slipped ? FontAwesomeIcon.LockOpen : FontAwesomeIcon.Lock).ToIconString());
        Tooltip(tip);
        ImGui.SameLine(0, ImGui.GetStyle().ItemInnerSpacing.X);
    }

    private void DrawPairProfile(PairSnapshot pair, float width = 0)
    {
        using (ImRaii.Disabled(!pair.Profile.CanOpen))
            if (ImGui.Button("Open##pairProfile", new Vector2(width, 0))) plugin.Coordinator.OpenProfile(pair);
        Tooltip(plugin.Coordinator.ProfileErrorFor(pair) ?? pair.Profile.Description);
    }

    private void DrawPairMedia(PairSnapshot pair)
    {
        var coordinator = plugin.Coordinator;
        foreach (var kind in new[] { MediaKind.Sounds, MediaKind.Vfx, MediaKind.Animations })
        {
            if (kind != MediaKind.Sounds) ImGui.SameLine();
            using var id = ImRaii.PushId(kind.ToString());
            var on = !pair.Media.Disabled.HasFlag(kind);
            var label = kind == MediaKind.Sounds ? "Sound" : kind == MediaKind.Vfx ? "VFX" : "Animations";
            using (ImRaii.Disabled(!coordinator.CanChangeMedia(pair)))
                if (MediaToggle(kind, pair.Media.CanEdit ? on : null))
                    coordinator.SetMedia([pair], kind, on);
            Tooltip(coordinator.MediaErrorFor(pair) ?? (!pair.Media.CanEdit ? $"{label}: N/A. {pair.Media.Description}"
                : coordinator.IsPending(pair) ? "Wait for pending changes."
                : $"{(on ? "Disable" : "Enable")} {label} for this provider account. Individual settings can override shell defaults."
                    + (pair.Media.OtherDisabled.HasFlag(kind) ? " The other player also disables this type; you cannot remove their restriction." : "")));
        }
    }

    private void DrawPairRecovery(PairSnapshot? pair)
    {
        var coordinator = plugin.Coordinator;
        const string noRoute = "No active sync route for this character.";
        using var id = ImRaii.PushId("recovery:" + pair?.Key);
        var provider = pair == null ? string.Empty : $"{pair.Provider.DisplayName()}: ";
        var reloadReason = pair == null ? noRoute : coordinator.ReloadUnavailableReason(pair);
        using (ImRaii.Disabled(reloadReason != null))
            if (ImGuiComponents.IconButton("reload", FontAwesomeIcon.Sync) && pair != null) coordinator.ReloadLastData(pair);
        Tooltip(provider + (reloadReason ?? "Reload last data using this plugin's native action. This reapplies its last received appearance; it does not fetch new data."));
        ImGui.SameLine();
        var cycleReason = pair == null ? noRoute : coordinator.CycleUnavailableReason(pair);
        using (ImRaii.Disabled(cycleReason != null))
            if (ImGuiComponents.IconButton("cycle", FontAwesomeIcon.ExchangeAlt) && pair != null) coordinator.CyclePauseState(pair);
        Tooltip(provider + (cycleReason ?? "Cycle pause state using the native action: temporarily pause, then resume this route. Existing pauses are protected."));
        if (pair != null && coordinator.ActionErrorFor(pair) is { } error)
        {
            ImGui.SameLine();
            WarningIcon(error);
        }
    }
}
