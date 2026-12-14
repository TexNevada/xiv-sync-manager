using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.GameFonts;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace XivSyncManager.Windows;

public sealed partial class MainWindow
{
    private static readonly IndexRetention[] RetentionOptions =
        [IndexRetention.None, IndexRetention.Days7, IndexRetention.Days30, IndexRetention.Days60,
            IndexRetention.Days90, IndexRetention.Days180, IndexRetention.OneYear];

    private IFontHandle? boldFont;

    private IFontHandle BoldFont => boldFont ??= Plugin.PluginInterface.UiBuilder.FontAtlas.NewDelegateFontHandle(build =>
        build.OnPreBuild(toolkit => toolkit.AddGameGlyphs(
            new GameFontStyle(GameFontFamily.Axis, Plugin.PluginInterface.UiBuilder.FontDefaultSizePx) { Weight = 1 },
            [0x20, 0x7e, 0], default)));

    public void Dispose() => boldFont?.Dispose();

    private void DrawSettings()
    {
        using var child = ImRaii.Child("settingsContent", Vector2.Zero, false);
        if (!child.Success) return;

        var level = plugin.Configuration.ViewLevel;
        var advanced = level != ViewLevel.Simple;
        if (BoldCheckbox("Advanced view", ref advanced))
            plugin.Coordinator.SetViewLevel(advanced ? ViewLevel.Advanced : ViewLevel.Simple);
        Tooltip("Lets you choose which sync wins, per player or overall, and shows the finer behaviour options. Simple view picks for you.");
        if (level == ViewLevel.Developer)
        {
            ImGui.SameLine();
            ImGui.TextColored(Palette.WarnText, "Developer view on (/xsm dev to toggle)");
        }
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        if (!SimpleStatusReport.ShowsSyncChoice(level))
        {
            SettingsHeading("Your syncs");
            ImGui.TextWrapped("XSM picks the best sync for each player on its own. A red or yellow box means a sync is missing a plugin it needs; click it to see what to install.");
            DrawSyncOverview();
            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();
        }
        else
        {
            SettingsHeading("Sync priority");
            ImGui.TextWrapped("Highest first. Used when a character has no preferred sync. The Wi-Fi button connects or disconnects a sync for all paired players.");
            DrawPriority();
            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();
        }

        SettingsHeading("Appearance");
        ImGui.SetNextItemWidth(220 * ImGuiHelpers.GlobalScale);
        if (ImGui.BeginCombo("Theme", plugin.Configuration.Theme.ToString()))
        {
            foreach (var theme in Enum.GetValues<SyncTheme>())
            {
                var selected = plugin.Configuration.Theme == theme;
                if (ImGui.Selectable(theme.ToString(), selected))
                {
                    plugin.Configuration.Theme = theme;
                    plugin.Configuration.Save();
                }
                if (selected) ImGui.SetItemDefaultFocus();
            }
            ImGui.EndCombo();
        }
        if (SimpleStatusReport.ShowsExpertBehaviour(level))
        {
        var showInfo = plugin.Configuration.ShowIntegrationInfo;
        if (BoldCheckbox("Show integration info boxes", ref showInfo))
        {
            plugin.Configuration.ShowIntegrationInfo = showInfo;
            plugin.Configuration.Save();
        }
        ImGui.TextWrapped("Show clickable plugin requirement badges beside the sync names in Sync priority.");
        var hideReady = plugin.Configuration.HideReadyIntegrationInfo;
        using (ImRaii.Disabled(!showInfo))
            if (BoldCheckbox("Hide green integration info boxes", ref hideReady))
            {
                plugin.Configuration.HideReadyIntegrationInfo = hideReady;
                plugin.Configuration.Save();
            }
        ImGui.TextWrapped($"Hide the badge when all checked integrations are ready. Default: {(XivSyncManager.Configuration.DefaultHideReadyIntegrationInfo ? "on" : "off")}.");
        }
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        SettingsHeading("Behaviour");
        var expert = SimpleStatusReport.ShowsExpertBehaviour(level);
        if (expert)
        {
        ImGui.TextUnformatted("Control level");
        var mode = (int)plugin.Configuration.ControlMode;
        ImGui.SetNextItemWidth(220 * ImGuiHelpers.GlobalScale);
        if (ImGui.Combo("##ControlMode", ref mode, "Interface (step back on plugin changes)\0Orchestrator (XSM decides)\0"))
            plugin.Coordinator.SetControlMode((SyncControlMode)mode);
        ImGui.TextWrapped(plugin.Configuration.ControlMode == SyncControlMode.Orchestrator
            ? "XSM owns pause state for characters on more than one sync. If a sync plugin resumes a route XSM paused, or pauses the route XSM picked, XSM changes it back. Sound/VFX/animation edits are kept. Characters on a single sync are never touched."
            : "XSM sends pause and resume requests. If you resume or pause a route in its own sync plugin, XSM leaves that pair alone until you hand it back. Sound/VFX/animation edits are kept.");
        ImGui.Spacing();
        var keepFallback = plugin.Configuration.KeepFallbackUntilReentry;
        if (BoldCheckbox("Keep fallback sync until player returns", ref keepFallback))
            plugin.Coordinator.SetKeepFallbackUntilReentry(keepFallback);
        ImGui.TextWrapped("When a sync reconnects, keep the working fallback until the character leaves Nearby and returns. Off switches back to the preferred sync as soon as it is available.");
        ImGui.Spacing();
        }
        var stabilize = plugin.Configuration.StabilizeUnstableRoutes;
        if (BoldCheckbox("Hold unstable routes", ref stabilize))
        {
            plugin.Configuration.StabilizeUnstableRoutes = stabilize;
            plugin.Configuration.Save();
            plugin.Coordinator.RefreshSoon();
        }
        ImGui.TextWrapped("If a character switches sync 3+ times in 10 minutes, keep the current sync until things settle, and show a notice. Off follows every reconnect.");
        ImGui.Spacing();
        var restorePauses = plugin.Configuration.RestorePausesOnUnload;
        if (BoldCheckbox("Resume all paused syncs when XSM is disabled or updated", ref restorePauses))
        {
            plugin.Configuration.RestorePausesOnUnload = restorePauses;
            plugin.Configuration.Save();
        }
        ImGui.TextWrapped("Off by default. When enabled, XSM releases only the pauses it applied. Each sync plugin can still change its own state.");
        ImGui.Spacing();
        if (expert)
        {
        ImGui.TextUnformatted("Delete stale indexed characters after");
        var retention = Array.IndexOf(RetentionOptions, plugin.Configuration.StaleIndexRetention);
        if (retention < 0) retention = Array.IndexOf(RetentionOptions, IndexRetention.Days30);
        ImGui.SetNextItemWidth(220 * ImGuiHelpers.GlobalScale);
        if (ImGui.Combo("##StaleIndexRetention", ref retention, "None (Does not delete index data)\0" +
                "7 days\0" + "30 days\0" + "60 days\0" + "90 days\0" + "180 days\0" + "1 year\0"))
            plugin.Coordinator.SetStaleIndexRetention(RetentionOptions[retention]);
        ImGui.TextWrapped("Counted from the last time any sync reported the character online. Being nearby alone does not reset it.");
        ImGui.Spacing();
        }
        ImGui.Separator();
        ImGui.Spacing();

        if (SimpleStatusReport.ShowsDiagnostics(level))
        {
            DrawDiagnostics();
            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();
        }

        SettingsHeading("Reset");
        ImGui.TextWrapped("Clear cache removes indexed characters and saved pause choices, and releases the manager's pauses. Disconnected syncs are released when they reconnect. Sync priority and preferred syncs are kept.");
        if (FilledButton("Clear cache…", Palette.BadFill))
            RequestConfirmation("Clear the cache?", string.Empty,
                "This removes indexed characters and saved pause choices, and releases every pause the manager made. Disconnected syncs are released when they reconnect. Nearby duplicates are indexed again on the next refresh.\n\nYour sync priority and preferred syncs are kept.",
                "Clear cache", plugin.Coordinator.ClearCache);
    }

    private void SettingsHeading(string text)
    {
        using (BoldFont.Push()) ImGui.TextUnformatted(text);
        ImGui.Spacing();
    }

    private bool BoldCheckbox(string label, ref bool value)
    {
        using var font = BoldFont.Push();
        return ImGui.Checkbox(label, ref value);
    }
}
