using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace XivSyncManager.Windows;

public sealed partial class MainWindow
{
    private sealed record Confirmation(string Heading, string Subheading, string Body, string ConfirmLabel, Action Confirm);

    private Confirmation? pendingConfirmation;
    private bool openConfirmation;

    private UiPalette Palette => UiPalette.For(plugin.Configuration.Theme);

    private void RequestConfirmation(string heading, string subheading, string body, string confirmLabel, Action confirm)
    {
        pendingConfirmation = new(heading, subheading, body, confirmLabel, confirm);
        openConfirmation = true;
    }

    private void DrawConfirmation()
    {
        const string popup = "Please confirm###xsmConfirmation";
        if (openConfirmation) { ImGui.OpenPopup(popup); openConfirmation = false; }
        var open = true;
        if (!ImGui.BeginPopupModal(popup, ref open, ImGuiWindowFlags.AlwaysAutoResize))
        {
            if (!open) pendingConfirmation = null;
            return;
        }
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + 420 * ImGuiHelpers.GlobalScale);
        if (pendingConfirmation is { } confirmation)
        {
            ImGui.TextUnformatted(confirmation.Heading);
            if (confirmation.Subheading.Length > 0) ImGui.TextDisabled(confirmation.Subheading);
            ImGui.Spacing();
            ImGui.TextWrapped(confirmation.Body);
            ImGui.Spacing();
            if (FilledButton(confirmation.ConfirmLabel, Palette.BadFill))
            {
                confirmation.Confirm();
                pendingConfirmation = null;
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
        }
        if (ImGui.Button("Cancel")) { pendingConfirmation = null; ImGui.CloseCurrentPopup(); }
        ImGui.PopTextWrapPos();
        ImGui.EndPopup();
    }

    private bool FilledButton(string label, Vector4 fill, Vector2 size = default)
    {
        using var colours = ImRaii.PushColor(ImGuiCol.Button, fill)
            .Push(ImGuiCol.ButtonHovered, UiPalette.Hovered(fill))
            .Push(ImGuiCol.ButtonActive, UiPalette.Active(fill))
            .Push(ImGuiCol.Text, Palette.FillText);
        return ImGui.Button(label, size);
    }

    private bool FilledIconButton(string id, FontAwesomeIcon icon, Vector4 fill, Vector2? size = null)
    {
        using var text = ImRaii.PushColor(ImGuiCol.Text, Palette.FillText);
        return ImGuiComponents.IconButton(id, icon, fill, UiPalette.Active(fill), UiPalette.Hovered(fill), size);
    }

    private bool FilledIconTextButton(FontAwesomeIcon icon, string label, Vector4 fill, Vector2? size = null)
    {
        using var text = ImRaii.PushColor(ImGuiCol.Text, Palette.FillText);
        return ImGuiComponents.IconButtonWithText(icon, label, fill, UiPalette.Active(fill), UiPalette.Hovered(fill), size);
    }

    /// <summary>Draws a diagonal "off" slash over the last item so state does not rely on colour alone.</summary>
    private void DrawOffSlash(Vector4 background)
    {
        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        var inset = (max.Y - min.Y) * 0.22f;
        var start = new Vector2(min.X + inset, max.Y - inset);
        var end = new Vector2(max.X - inset, min.Y + inset);
        var fill = ImGui.IsItemActive() ? UiPalette.Active(background)
            : ImGui.IsItemHovered() ? UiPalette.Hovered(background) : background;
        var drawList = ImGui.GetWindowDrawList();
        drawList.AddLine(start, end, ImGui.ColorConvertFloat4ToU32(fill), 5 * ImGuiHelpers.GlobalScale);
        drawList.AddLine(start, end, ImGui.ColorConvertFloat4ToU32(Palette.FillText), 2 * ImGuiHelpers.GlobalScale);
    }

    private static FontAwesomeIcon MediaIcon(MediaKind kind) => kind switch
    {
        MediaKind.Sounds => FontAwesomeIcon.VolumeUp,
        MediaKind.Vfx => FontAwesomeIcon.Magic,
        _ => FontAwesomeIcon.Running,
    };

    private static string MediaLabel(MediaKind kind) => kind switch
    {
        MediaKind.Sounds => "Sound",
        MediaKind.Vfx => "VFX",
        _ => "Animations",
    };

    /// <summary>Compact media toggle used in both tables. <paramref name="on"/> is null when the state is unknown.</summary>
    private bool MediaToggle(MediaKind kind, bool? on)
    {
        var fill = on switch { true => Palette.GoodFill, false => Palette.WarnFill, null => Palette.NeutralFill };
        var clicked = FilledIconButton("media" + kind, MediaIcon(kind), fill, new Vector2(ImGui.GetFrameHeight()));
        if (on == false) DrawOffSlash(fill);
        return clicked;
    }

    private static float MediaToggleWidth => 3 * ImGui.GetFrameHeight() + 2 * ImGui.GetStyle().ItemSpacing.X;

    private void WarningIcon(string tooltip)
    {
        ImGui.AlignTextToFramePadding();
        using (ImRaii.PushFont(UiBuilder.IconFont))
            ImGui.TextColored(Palette.BadText, FontAwesomeIcon.ExclamationTriangle.ToIconString());
        Tooltip(tooltip);
    }

    private void DrawLegendButton()
    {
        if (ImGuiComponents.IconButton("legend", FontAwesomeIcon.QuestionCircle)) ImGui.OpenPopup("legend");
        Tooltip("What the statuses, letters and colours mean.");
        if (!ImGui.BeginPopup("legend")) return;
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + 440 * ImGuiHelpers.GlobalScale);
        ImGui.TextUnformatted("Status");
        ImGui.Separator();
        LegendRow("Managed", "Management is on and one sync is active for this character.");
        LegendRow("Managed (fallback)", "The preferred sync was unavailable, so another sync took over.");
        LegendRow("Syncing", "Management is off and at least one sync is active.");
        LegendRow("Paused", "You paused this character or pair here.");
        LegendRow("Pausing… / Resuming… / Updating…", "A change is being sent to the sync plugin.");
        LegendRow("Retrying…", "A change failed and is retried automatically.");
        LegendRow("Waiting for reconnect", "The chosen sync dropped; the manager waits before switching.");
        LegendRow("Paused elsewhere", "Paused in the sync plugin itself or by the other player.");
        LegendRow("Changed in plugin", "You changed this pair in its own plugin. Retry hands it back to the manager.");
        LegendRow("Error", "The sync plugin refused a change. Hover for details.");
        LegendRow("Pause saved / Offline / Not identified", "The character is offline, or no sync has identified them yet.");
        ImGui.Spacing();
        ImGui.TextUnformatted("Syncs");
        ImGui.Separator();
        foreach (var provider in Enum.GetValues<SyncProvider>())
        {
            ImGui.TextColored(UiPalette.ProviderAccent(provider), UiPalette.ProviderLetter(provider));
            ImGui.SameLine();
            ImGui.TextUnformatted(provider.DisplayName());
        }
        ImGui.TextDisabled("Profile badges use these letters, with a coloured stripe per sync.");
        ImGui.Spacing();
        ImGui.TextUnformatted("Colours and icons");
        ImGui.Separator();
        ImGui.TextColored(Palette.GoodText, "Green");
        ImGui.SameLine();
        ImGui.TextUnformatted("on, connected or ready");
        ImGui.TextColored(Palette.WarnText, "Amber");
        ImGui.SameLine();
        ImGui.TextUnformatted("off by choice, paused or optional");
        ImGui.TextColored(Palette.BadText, "Red");
        ImGui.SameLine();
        ImGui.TextUnformatted("error or needs attention");
        ImGui.TextDisabled("Grey means off or unknown. A slash over an icon means that type is off.");
        ImGui.PopTextWrapPos();
        ImGui.EndPopup();
    }

    private static void LegendRow(string term, string meaning)
    {
        ImGui.TextUnformatted(term);
        ImGui.Indent();
        ImGui.TextDisabled(meaning);
        ImGui.Unindent();
    }
}
