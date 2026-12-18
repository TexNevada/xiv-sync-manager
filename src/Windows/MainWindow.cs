using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Dalamud.Utility;

namespace XivSyncManager.Windows;

public sealed partial class MainWindow : Window, IDisposable
{
    private readonly Plugin plugin;
    private string search = string.Empty;
    private IReadOnlyList<DuplicateCharacter>? filteredSource;
    private string filteredSearch = string.Empty;
    private DuplicateCharacter[] nearbyCharacters = [];
    private DuplicateCharacter[] onlineCharacters = [];
    private DuplicateCharacter[] offlineCharacters = [];
    private int filteredCount;
    private bool selectSettingsTab;

    public MainWindow(Plugin plugin) : base("XIV Sync Manager###XivSyncManagerMain")
    {
        this.plugin = plugin;
        syncshells = new(() => Plugin.PluginInterface.InstalledPlugins, plugin.Coordinator.PrepareShellPauseReasons);
        TitleBarButtons =
        [
            new TitleBarButton
            {
                Icon = FontAwesomeIcon.Cog,
                Priority = 0,
                Click = _ => OpenSettings(),
                ShowTooltip = () => ImGui.SetTooltip("Settings"),
            },
        ];
        Size = new Vector2(900, 580);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new() { MinimumSize = new Vector2(700, 400), MaximumSize = new Vector2(float.MaxValue, float.MaxValue) };
    }

    /// <summary>Opens the window on the Settings tab.</summary>
    public void OpenSettings()
    {
        IsOpen = true;
        selectSettingsTab = true;
    }

    public override void Draw()
    {
        lock (plugin.Coordinator.SyncRoot) DrawContents();
    }

    private void DrawContents()
    {
        DrawHeader();
        ImGui.Separator();
        if (ImGui.BeginTabBar("syncTabs"))
        {
            if (ImGui.BeginTabItem("Sync List"))
            {
                DrawSyncList();
                ImGui.EndTabItem();
            }
            if (ImGui.BeginTabItem("Syncshells"))
            {
                DrawSyncshells();
                ImGui.EndTabItem();
            }
            if (ImGui.BeginTabItem("Statistics"))
            {
                DrawStatistics();
                ImGui.EndTabItem();
            }
            var settingsFlags = selectSettingsTab ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
            selectSettingsTab = false;
            if (ImGui.BeginTabItem("Settings", settingsFlags))
            {
                DrawSettings();
                ImGui.EndTabItem();
            }
            ImGui.EndTabBar();
        }
        DrawConfirmation();
    }

    private void DrawHeader()
    {
        DrawManagementButton();
        Tooltip("Keeps one sync active per character. If it drops for more than five seconds, a fallback takes over.\nTurning management off keeps existing pauses; use Resume on a character to release them.");

        DrawTrafficLight();
        ImGui.SameLine();
        if (FilledIconTextButton(FontAwesomeIcon.LifeRing, "Undo everything", Palette.BadFill))
            RequestConfirmation("Turn XSM off and undo everything?", string.Empty,
                "XSM stops managing syncs and hands every pause it made back to your sync plugins. Your settings are kept, and you can turn it back on any time.",
                "Undo everything", plugin.Coordinator.PanicRestoreAll);
        Tooltip("Panic button: turns XSM off and restores every player it paused.");
        if (plugin.Configuration.ViewLevel == ViewLevel.Simple) return;

        var statuses = plugin.Coordinator.Providers.ToDictionary(p => p.Provider);
        foreach (var provider in plugin.Configuration.Priority)
        {
            var status = statuses[provider];
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            var colour = status.Connected ? Palette.GoodText : Palette.BadText;
            using (ImRaii.PushFont(UiBuilder.IconFont))
                ImGui.TextColored(colour, (status.Connected ? FontAwesomeIcon.Wifi : FontAwesomeIcon.Unlink).ToIconString());
            HeaderStatusTooltip(status);
            ImGui.SameLine(0, ImGui.GetStyle().ItemInnerSpacing.X);
            ImGui.TextUnformatted(provider.DisplayName());
            HeaderStatusTooltip(status);
        }

        const string alpha = "ALPHA TEST";
        var style = ImGui.GetStyle();
        var rightBlock = ImGui.GetFontSize() + style.ItemInnerSpacing.X + ImGui.CalcTextSize(alpha).X
            + style.ItemSpacing.X + ImGui.GetFrameHeight();
        ImGui.SameLine();
        var right = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - rightBlock;
        if (right > ImGui.GetCursorPosX()) ImGui.SetCursorPosX(right);
        ImGui.AlignTextToFramePadding();
        using (ImRaii.PushFont(UiBuilder.IconFont))
            ImGui.TextColored(Palette.WarnText, FontAwesomeIcon.Flask.ToIconString());
        Tooltip("This plugin is still being tested. Sync behaviour may be unreliable.");
        ImGui.SameLine(0, style.ItemInnerSpacing.X);
        ImGui.TextColored(Palette.WarnText, alpha);
        Tooltip("This plugin is still being tested. Sync behaviour may be unreliable.");
        ImGui.SameLine();
        DrawLegendButton();

        ImGui.TextDisabled("Lightless and PlayerSync pauses can affect both directions. Agree on a preferred sync with the other player.");
    }

    private void DrawTrafficLight()
    {
        var status = plugin.Coordinator.SimpleStatus();
        var colour = status.Light switch
        {
            TrafficLight.Green => Palette.GoodText,
            TrafficLight.Yellow => Palette.WarnText,
            _ => Palette.BadText,
        };
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        using (ImRaii.PushFont(UiBuilder.IconFont)) ImGui.TextColored(colour, FontAwesomeIcon.Circle.ToIconString());
        ImGui.SameLine(0, ImGui.GetStyle().ItemInnerSpacing.X);
        ImGui.TextColored(colour, status.Headline);
        if (status.Detail != null) Tooltip(status.Detail + (status.Light == TrafficLight.Green ? "" : "\nClick to open Settings."));
        if (status.Light != TrafficLight.Green && ImGui.IsItemClicked()) OpenSettings();
    }

    private void HeaderStatusTooltip(ProviderStatus status)
    {
        Tooltip($"{status.Provider.DisplayName()}: {(status.Connected ? "Online" : $"Offline · {status.Description}")}\nClick to manage connections and priority in Settings.");
        if (ImGui.IsItemClicked()) OpenSettings();
    }

    private void DrawSyncList()
    {
        var coordinator = plugin.Coordinator;
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##search", "Search character or world", ref search, 128);

        var characters = coordinator.Characters;
        var query = search.Trim();
        if (!ReferenceEquals(filteredSource, characters) || filteredSearch != query)
        {
            var filtered = characters.Where(c => query.Length == 0
                || c.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)
                || c.Pairs.Any(p => p.Uid.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || p.Label.Contains(query, StringComparison.OrdinalIgnoreCase))).ToArray();
            nearbyCharacters = filtered.Where(c => c.Nearby).ToArray();
            onlineCharacters = filtered.Where(c => c.Online && !c.Nearby).ToArray();
            offlineCharacters = filtered.Where(c => !c.Online && !c.Nearby).ToArray();
            filteredCount = filtered.Length;
            filteredSource = characters;
            filteredSearch = query;
        }
        ImGui.AlignTextToFramePadding();
        ImGui.TextDisabled($"{characters.Count} character(s) · {coordinator.Pairs.Count} pair(s)");
        Tooltip("A pair is one player on one sync. Expand a character to see each pair.");
        if (coordinator.UnresolvedPauses > 0)
        {
            ImGui.SameLine();
            ImGui.TextDisabled($"· {coordinator.UnresolvedPauses} saved pause(s) waiting for reconnect");
        }
        ImGui.SameLine();
        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.SlidersH, "Media for all pairs")) ImGui.OpenPopup("globalMedia");
        Tooltip("Pause or resume animation, sound and VFX sync for every pair on connected syncs, including offline pairs.");
        DrawMediaPopup("globalMedia", "All pairs on connected syncs", coordinator.Pairs, Enum.GetValues<SyncProvider>());

        using var child = ImRaii.Child("DuplicateCharacters", Vector2.Zero, false);
        if (!child.Success) return;
        DrawGroupedList("Nearby", nearbyCharacters, defaultOpen: true);
        DrawGroupedList("Online", onlineCharacters, defaultOpen: false);
        DrawList("Offline", offlineCharacters, defaultOpen: false);
        if (characters.Count == 0)
            ImGui.TextWrapped("No paired users are currently available. Connect a sync plugin to read its Nearby, Online and Offline users.");
        else if (filteredCount == 0)
            ImGui.TextDisabled("No characters match your search.");
    }

    private void DrawStatistics()
    {
        using var child = ImRaii.Child("statistics", Vector2.Zero, false);
        if (!child.Success) return;
        ImGui.TextUnformatted("Synced players' VRAM");
        ImGui.TextWrapped("Estimates for all visible paired players.");
        ImGui.Spacing();
        var statuses = plugin.Coordinator.Providers.ToDictionary(p => p.Provider);
        var reports = plugin.Configuration.Priority.Select(p => statuses[p]).ToArray();
        if (ImGui.BeginTable("vramUsage", 3, ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingStretchProp))
        {
            ImGui.TableSetupColumn("Sync plugin", ImGuiTableColumnFlags.WidthStretch, 1);
            ImGui.TableSetupColumn("Estimated VRAM", ImGuiTableColumnFlags.WidthFixed, 160 * ImGuiHelpers.GlobalScale);
            ImGui.TableSetupColumn("Details", ImGuiTableColumnFlags.WidthStretch, 2);
            ImGui.TableHeadersRow();
            foreach (var status in reports)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(status.Provider.DisplayName());
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(status.Vram.Bytes is { } bytes
                    ? FormatVram(bytes) + (status.Vram.Partial ? " (partial)" : string.Empty) : "Unavailable");
                ImGui.TableNextColumn();
                ImGui.TextWrapped(status.Vram.Description);
            }

            var available = reports.Where(p => p.Vram.Bytes != null).ToArray();
            var partial = reports.Any(p => p.Vram.Bytes == null || p.Vram.Partial);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextUnformatted("Total (sum)");
            ImGui.TableNextColumn();
            // Decimal avoids overflow when combining counters from independent plugins.
            ImGui.TextUnformatted(available.Length > 0
                ? FormatVram(available.Sum(p => (decimal)p.Vram.Bytes!.Value)) + (partial ? " (partial)" : string.Empty)
                : "Unavailable");
            ImGui.TableNextColumn();
            ImGui.TextWrapped(available.Length == 0 ? "No current plugin estimates are available."
                : partial ? $"Includes available estimates from {available.Length} of {reports.Length} plugins. Some data is unavailable or still being calculated."
                : $"Sum of all {reports.Length} plugin estimates.");
            ImGui.EndTable();
        }
        ImGui.Spacing();
        ImGui.TextDisabled("Updates automatically as each plugin updates its estimates.");
        ImGui.Spacing();
        ImGui.Separator();
        DrawRecentAudio();
    }

    private static string FormatVram(decimal bytes) => bytes >= 1024m * 1024 * 1024
        ? $"{bytes / (1024m * 1024 * 1024):N2} GiB" : $"{bytes / (1024m * 1024):N1} MiB";

    private void DrawManagementButton()
    {
        var automatic = plugin.Configuration.AutomaticManagement;
        if (FilledIconTextButton(FontAwesomeIcon.SyncAlt, automatic ? "Sync management: On" : "Sync management: Off",
                automatic ? Palette.GoodFill : Palette.NeutralFill))
            plugin.Coordinator.SetAutomaticManagement(!automatic);
    }

    private void DrawPriority()
    {
        var coordinator = plugin.Coordinator;
        var statuses = coordinator.Providers.ToDictionary(p => p.Provider);
        // Snapshot the order so moving one row does not change the later rows during this frame.
        var order = plugin.Configuration.Priority.ToArray();
        for (var index = 0; index < order.Length; index++)
        {
            var provider = order[index];
            using var id = ImRaii.PushId(provider.ToString());
            using (ImRaii.Disabled(index == 0))
                if (ImGui.ArrowButton("up", ImGuiDir.Up)) coordinator.MovePriority(plugin.Configuration.Priority.IndexOf(provider), -1);
            Tooltip("Move up.", () => index == 0 ? "" : coordinator.PreviewPriorityMove(plugin.Configuration.Priority.IndexOf(provider), -1));
            ImGui.SameLine();
            using (ImRaii.Disabled(index == order.Length - 1))
                if (ImGui.ArrowButton("down", ImGuiDir.Down)) coordinator.MovePriority(plugin.Configuration.Priority.IndexOf(provider), 1);
            Tooltip("Move down.", () => index == order.Length - 1 ? "" : coordinator.PreviewPriorityMove(plugin.Configuration.Priority.IndexOf(provider), 1));
            ImGui.SameLine();
            var status = statuses[provider];
            DrawConnectionIndicator(status);
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            var colour = status.Connected ? Palette.GoodText : ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled];
            ImGui.TextColored(colour, provider.DisplayName());
            DrawIntegrationBadge(status);
        }
    }

    private void DrawSyncOverview()
    {
        foreach (var status in plugin.Coordinator.Providers.Where(p => p.Available || p.Connected))
        {
            using var id = ImRaii.PushId(status.Provider.ToString());
            ImGui.AlignTextToFramePadding();
            var colour = status.Connected ? Palette.GoodText : Palette.BadText;
            using (ImRaii.PushFont(UiBuilder.IconFont))
                ImGui.TextColored(colour, (status.Connected ? FontAwesomeIcon.Wifi : FontAwesomeIcon.Unlink).ToIconString());
            ImGui.SameLine(0, ImGui.GetStyle().ItemInnerSpacing.X);
            ImGui.TextUnformatted(status.Provider.DisplayName());
            ImGui.SameLine();
            ImGui.TextDisabled(status.Connected ? "Online" : "Offline");
            DrawIntegrationBadge(status);
        }
        if (!plugin.Coordinator.Providers.Any(p => p.Available || p.Connected))
            ImGui.TextDisabled("No sync plugins found yet.");
    }

    private void DrawIntegrationBadge(ProviderStatus status)
    {
        var report = status.Integrations;
        var ready = report.RequiredProblems == 0 && report.OptionalProblems == 0 && !report.Incomplete;
        // Simple view has no other place to surface missing helper plugins, so its boxes are always on.
        var show = plugin.Configuration.ShowIntegrationInfo || !SimpleStatusReport.ShowsSyncChoice(plugin.Configuration.ViewLevel);
        if (!show || (plugin.Configuration.HideReadyIntegrationInfo && ready)) return;
        ImGui.SameLine();
        var requiredUnknown = report.Plugins.Any(p => p.Required && p.State == IntegrationState.Unknown);
        var label = report.Pending ? "Fetching data"
            : report.RequiredProblems > 0 ? $"Required: {report.RequiredProblems} need attention"
            : requiredUnknown ? "Required: unable to check"
            : report.OptionalProblems > 0 ? $"Optional extras: {report.OptionalProblems} need attention"
            : report.Incomplete ? "Plugins: unable to check" : "Integrations";
        var colour = report.RequiredProblems > 0 ? Palette.BadFill
            : report.OptionalProblems > 0 && !requiredUnknown ? Palette.WarnFill
            : report.Incomplete ? Palette.NeutralFill : Palette.GoodFill;
        var icon = report.RequiredProblems > 0 ? FontAwesomeIcon.ExclamationTriangle
            : report.OptionalProblems > 0 && !requiredUnknown ? FontAwesomeIcon.InfoCircle
            : report.Incomplete ? FontAwesomeIcon.QuestionCircle : FontAwesomeIcon.CheckCircle;
        if (FilledIconTextButton(icon, label, colour)) ImGui.OpenPopup("integrations");

        var missing = report.Plugins.Where(p => p.NeedsAttention).OrderByDescending(p => p.Required)
            .Select(p => $"{p.Name}: {p.StatusLabel}");
        var summary = report.RequiredProblems > 0 ? "Required plugins need attention before appearance sync can work properly."
            : requiredUnknown ? "Required plugin checks are incomplete."
            : report.OptionalProblems > 0 ? "These extras are optional. Required plugins are ready."
            : report.Incomplete ? report.Notice ?? "Some plugin checks are incomplete."
            : "All checked integrations are ready.";
        Tooltip($"{summary}\n{string.Join("\n", missing)}\nClick for details and fixes.");

        if (!ImGui.BeginPopup("integrations")) return;
        var width = 440 * ImGuiHelpers.GlobalScale;
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + width);
        ImGui.TextUnformatted($"{status.Provider.DisplayName()} · Integrations");
        ImGui.TextWrapped(summary);
        if (report.Notice != null && report.Notice != summary) ImGui.TextWrapped(report.Notice);
        ImGui.Separator();
        if (report.Plugins.Count > 0)
        {
            // Keep long optional lists inside the screen and retain the user's scroll position.
            using var child = ImRaii.Child("integrationList", new Vector2(width, 320 * ImGuiHelpers.GlobalScale), false);
            if (child.Success)
            {
                ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + width - 25 * ImGuiHelpers.GlobalScale);
                DrawIntegrationGroup("Required · needed for appearance sync", report.Plugins.Where(p => p.Required));
                ImGui.Spacing();
                DrawIntegrationGroup("Optional · extra features", report.Plugins.Where(p => !p.Required));
                ImGui.PopTextWrapPos();
            }
        }
        ImGui.Separator();
        ImGui.TextWrapped("Project opens the plugin's project and documentation. Copy repo URL copies its installation feed: add it in /xlsettings > Experimental > Custom Plugin Repositories and save, then use Find to search All Plugins. Checks update automatically; this sync may take a few seconds to notice changes.");
        if (ImGui.Button("Open plugin installer"))
            Plugin.PluginInterface.OpenPluginInstallerTo(PluginInstallerOpenKind.AllPlugins);
        ImGui.PopTextWrapPos();
        ImGui.EndPopup();
    }

    private void DrawIntegrationGroup(string heading, IEnumerable<PluginIntegration> integrations)
    {
        ImGui.TextUnformatted(heading);
        ImGui.Separator();
        foreach (var integration in integrations.OrderByDescending(p => p.NeedsAttention)
                     .ThenByDescending(p => p.State == IntegrationState.Unknown))
        {
            using var id = ImRaii.PushId(integration.Name);
            var colour = integration.State == IntegrationState.Ready ? Palette.GoodText
                : integration.State == IntegrationState.Unknown ? ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled]
                : integration.Required ? Palette.BadText : Palette.WarnText;
            ImGui.TextUnformatted(integration.Name);
            ImGui.SameLine();
            ImGui.TextColored(colour, integration.StatusLabel);
            ImGui.TextWrapped(integration.Feature);
            if (integration.State != IntegrationState.Ready || integration.Name == "Moodles / Loci")
                ImGui.TextWrapped(integration.Explanation);
            foreach (var resource in integration.Resources)
            {
                using var resourceId = ImRaii.PushId(resource.Name);
                if (integration.Resources.Count > 1)
                {
                    ImGui.TextUnformatted(resource.Name);
                    ImGui.SameLine();
                }
                if (ImGui.SmallButton("Project"))
                    Util.OpenLink(resource.ProjectUrl);
                Tooltip($"Open {resource.Name}'s project page.\n{resource.ProjectUrl}");
                if (resource.RepositoryUrl != null)
                {
                    ImGui.SameLine();
                    if (ImGui.SmallButton("Copy repo URL"))
                        ImGui.SetClipboardText(resource.RepositoryUrl);
                    Tooltip($"Copy the custom repository URL for /xlsettings > Experimental.\n{resource.RepositoryUrl}");
                }
                if (integration.State != IntegrationState.Ready)
                {
                    ImGui.SameLine();
                    if (ImGui.SmallButton("Find"))
                        Plugin.PluginInterface.OpenPluginInstallerTo(PluginInstallerOpenKind.AllPlugins, resource.SearchTerm);
                    Tooltip($"Search All Plugins for {resource.SearchTerm}. Nothing is installed automatically.");
                }
                if (resource.RepositoryUrl == null)
                    ImGui.TextWrapped("Available in Dalamud's official plugin repository.");
            }
            ImGui.Spacing();
        }
    }

    private void DrawConnectionIndicator(ProviderStatus status)
    {
        var coordinator = plugin.Coordinator;
        var progress = coordinator.ConnectionProgressFor(status.Provider);
        var connectionError = coordinator.ConnectionErrorFor(status.Provider);
        var colour = status.Connected ? Palette.GoodFill : Palette.BadFill;
        var clicked = FilledIconButton("connection", FontAwesomeIcon.Wifi, colour, new Vector2(ImGui.GetFrameHeight()));
        if (!status.Connected) DrawOffSlash(colour);

        var description = status.Connected ? "Online" : $"Offline · {status.Description}";
        var action = progress != null ? progress
            : status.Connected && status.CanDisconnect ? "Click to disconnect this sync for all paired players. You will be asked to confirm."
            : !status.Connected && status.CanReconnect ? "Click to reconnect using its existing server and account. Saved pauses and rules still apply."
            : $"Connection controls unavailable: {(string.IsNullOrEmpty(status.ConnectionUnavailableReason) ? status.Description : status.ConnectionUnavailableReason)}\nClick for details.";
        var details = $"{description}\n{action}";
        if (connectionError != null) details += $"\nConnection error: {connectionError}";
        Tooltip($"{status.Provider.DisplayName()}: {details}");
        if (clicked)
        {
            if (progress == null && status.Connected && status.CanDisconnect)
            {
                var provider = status.Provider;
                RequestConfirmation($"Disconnect {provider.DisplayName()}?", string.Empty,
                    $"{provider.DisplayName()} stops syncing with every paired player until you reconnect it. Characters using it switch to a fallback sync where one is available.",
                    "Disconnect", () => coordinator.SetProviderConnected(provider, false));
            }
            else if (progress == null && !status.Connected && status.CanReconnect)
                coordinator.SetProviderConnected(status.Provider, true);
            else ImGui.OpenPopup("connectionDetails");
        }
        if (!ImGui.BeginPopup("connectionDetails")) return;
        ImGui.TextUnformatted(status.Provider.DisplayName());
        ImGui.Separator();
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + 300 * ImGuiHelpers.GlobalScale);
        ImGui.TextWrapped(details);
        ImGui.PopTextWrapPos();
        ImGui.EndPopup();
    }

    private static float CharacterPauseWidth => ImGui.GetFontSize() + ImGui.GetStyle().ItemInnerSpacing.X
        + 2 * ImGui.GetStyle().FramePadding.X + MathF.Max(ImGui.CalcTextSize("Pause all").X, ImGui.CalcTextSize("Resume").X);

    private void DrawGroupedList(string name, IReadOnlyList<DuplicateCharacter> characters, bool defaultOpen)
    {
        if (!DrawSectionHeader(name, $"{name} ({characters.Count})", defaultOpen, nested: false)) return;
        if (characters.Count == 0)
        {
            ImGui.TextDisabled($"No {name.ToLowerInvariant()} users.");
            return;
        }
        using var id = ImRaii.PushId(name);
        using var indent = ImRaii.PushIndent();
        var priority = characters.Where(c => c.Priority).ToArray();
        var others = characters.Where(c => !c.Priority).ToArray();
        if (DrawSectionHeader($"{name}/Priority", $"Direct pairs & preferred permissions ({priority.Length})", true, nested: true))
        {
            if (priority.Length == 0) ImGui.TextDisabled("None.");
            else { using var sub = ImRaii.PushId("priority"); DrawTable(priority); }
        }
        Tooltip("Players you're directly paired with, or have preferred (sticky) permissions set for, on any sync.");
        if (DrawSectionHeader($"{name}/Other", $"Other players ({others.Length})", true, nested: true))
        {
            if (others.Length == 0) ImGui.TextDisabled("None.");
            else { using var sub = ImRaii.PushId("other"); DrawTable(others); }
        }
    }

    private bool DrawSectionHeader(string key, string label, bool defaultOpen, bool nested)
    {
        var expanded = plugin.Configuration.SectionExpanded.GetValueOrDefault(key, defaultOpen);
        ImGui.SetNextItemOpen(expanded, ImGuiCond.Always);
        var open = nested
            ? ImGui.TreeNodeEx($"{label}###{key}", ImGuiTreeNodeFlags.NoTreePushOnOpen | ImGuiTreeNodeFlags.SpanAvailWidth | ImGuiTreeNodeFlags.Framed)
            : ImGui.CollapsingHeader($"{label}###{key}");
        if (open != expanded)
        {
            plugin.Configuration.SectionExpanded[key] = open;
            plugin.Configuration.Save();
        }
        return open;
    }

    private void DrawList(string name, IReadOnlyList<DuplicateCharacter> characters, bool defaultOpen)
    {
        // Configuration is authoritative across reloads; the header can still toggle on this frame.
        if (!DrawSectionHeader(name, $"{name} ({characters.Count})", defaultOpen, nested: false)) return;
        if (characters.Count == 0)
        {
            ImGui.TextDisabled($"No {name.ToLowerInvariant()} users.");
            return;
        }
        using var id = ImRaii.PushId(name);
        DrawTable(characters);
    }

    private void DrawTable(IReadOnlyList<DuplicateCharacter> characters)
    {
        var style = ImGui.GetStyle();
        var frame = ImGui.GetFrameHeight();
        var scale = ImGuiHelpers.GlobalScale;
        var profileWidth = 3 * (frame + ImGui.CalcTextSize("W").X + style.FramePadding.X) + 2 * style.ItemSpacing.X;
        // Character pause, two recovery buttons and room for the error icon.
        var actionsWidth = CharacterPauseWidth + 3 * (frame + style.ItemSpacing.X);
        var choice = SimpleStatusReport.ShowsSyncChoice(plugin.Configuration.ViewLevel);
        var minimumWidth = 150 * scale + profileWidth + (choice ? 120 * scale : 0) + frame + 110 * scale + actionsWidth
            + 12 * style.CellPadding.X;
        var flags = ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingStretchProp;
        // Only scroll sideways when the window is genuinely too narrow.
        var scroll = minimumWidth > ImGui.GetContentRegionAvail().X;
        if (scroll) flags |= ImGuiTableFlags.ScrollX;
        if (!ImGui.BeginTable("Characters", choice ? 6 : 5, flags, Vector2.Zero, scroll ? minimumWidth : 0)) return;
        ImGui.TableSetupColumn("Character", ImGuiTableColumnFlags.WidthStretch, 1.6f);
        ImGui.TableSetupColumn("Profiles", ImGuiTableColumnFlags.WidthFixed, profileWidth);
        if (choice) ImGui.TableSetupColumn("Preferred sync", ImGuiTableColumnFlags.WidthStretch, 1.1f);
        ImGui.TableSetupColumn("Media", ImGuiTableColumnFlags.WidthFixed, frame);
        ImGui.TableSetupColumn("Status", ImGuiTableColumnFlags.WidthStretch, 1.1f);
        ImGui.TableSetupColumn("Actions", ImGuiTableColumnFlags.WidthFixed, actionsWidth);
        ImGui.TableHeadersRow();
        foreach (var character in characters) DrawCharacter(character);
        ImGui.EndTable();
    }

    private void DrawCharacter(DuplicateCharacter character)
    {
        var coordinator = plugin.Coordinator;
        // Every row is exactly one frame tall. Audio and Retry are drawn inline so rows never grow
        // or shrink while audio expires or a retry resolves, which would push rows below them down.
        var contentHeight = ImGui.GetFrameHeight();
        ImGui.TableNextRow(ImGuiTableRowFlags.None, contentHeight + 2 * ImGui.GetStyle().CellPadding.Y);
        ImGui.TableNextColumn();
        using var id = ImRaii.PushId(character.Identity);
        if (!ImGui.IsRectVisible(new Vector2(1, contentHeight))) return;
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(character.DisplayName);
        Tooltip($"Known on: {string.Join(", ", character.Providers.Select(p => p.DisplayName()))}");
        var audio = character.Pairs.Where(p => p.Audio.Recent).ToArray();
        if (audio.Length > 0)
        {
            ImGui.SameLine();
            var playing = audio.Any(p => p.Audio.Playing);
            using (ImRaii.PushFont(UiBuilder.IconFont))
                ImGui.TextColored(playing ? Palette.GoodText : ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled],
                    FontAwesomeIcon.VolumeUp.ToIconString());
            Tooltip(string.Join("\n", audio.Select(p => $"{AudioLabel(p)}\n{p.Audio.Description}")));
        }

        ImGui.TableNextColumn();
        DrawProfiles(character);

        if (SimpleStatusReport.ShowsSyncChoice(plugin.Configuration.ViewLevel))
        {
        ImGui.TableNextColumn();
        var hasPreference = plugin.Configuration.PreferredProviders.TryGetValue(character.Identity, out var preferred);
        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo("##preferred", hasPreference ? preferred.DisplayName() : "Use priority"))
        {
            if (ImGui.Selectable("Use priority", !hasPreference)) coordinator.SetPreferred(character.Identity, null);
            // Preferences can be saved before a character has been identified on every sync.
            // Route availability is checked by the coordinator when applying the choice.
            foreach (var provider in plugin.Configuration.Priority)
            {
                var selected = hasPreference && preferred == provider;
                if (ImGui.Selectable(provider.DisplayName(), selected))
                    coordinator.SetPreferred(character.Identity, provider);
                if (!selected) Tooltip("", () => coordinator.PreviewPreferred(character.Identity, provider));
                if (selected) ImGui.SetItemDefaultFocus();
            }
            ImGui.EndCombo();
        }
        Tooltip("The sync to use for this character when management is on. Falls back to priority if unavailable. Saved across reloads.");
        }

        ImGui.TableNextColumn();
        if (ImGuiComponents.IconButton("characterMediaButton", FontAwesomeIcon.SlidersH)) ImGui.OpenPopup("characterMedia");
        Tooltip("Sound, VFX and Animations for this character, per sync.");
        DrawMediaPopup("characterMedia", character.DisplayName, character.Pairs, character.Providers);

        ImGui.TableNextColumn();
        var paused = coordinator.IsCharacterPaused(character);
        var errors = character.Pairs.Select(p => (Pair: p, Error: coordinator.ErrorFor(p)))
            .Where(entry => entry.Error != null).ToArray();
        var externalChanges = character.Pairs.Any(p => plugin.Configuration.AutomaticExceptions.Contains(p.Key));
        if (errors.Length > 0)
        {
            var errorText = string.Join("\n", errors.Select(entry =>
                $"{entry.Pair.Provider.DisplayName()}: {entry.Error}" +
                (coordinator.RetryStatusFor(entry.Pair) is { } status ? $" ({status})" : "")));
            WarningIcon(errorText);
            ImGui.SameLine();
            ImGui.TextColored(Palette.BadText, "Error");
            Tooltip(errorText);
        }
        else
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(externalChanges ? "Changed in plugin" : StateFor(character, paused));
            var retry = character.Pairs.Select(coordinator.RetryStatusFor).FirstOrDefault(s => s != null);
            if (externalChanges)
                Tooltip("A pair was changed in its own sync plugin, so the manager leaves it alone. Retry hands it back; pauses made in the plugin are kept.");
            else if (retry != null)
                Tooltip(retry);
            else if (!character.Online)
                Tooltip("No sync reports this character online. Pause and Resume choices are saved for later.");
            else if (coordinator.WhyFor(character.Identity) is { } why)
                Tooltip($"Why? {why}");
        }
        if (errors.Length > 0 || externalChanges)
        {
            ImGui.SameLine();
            if (ImGuiComponents.IconButton("retry", FontAwesomeIcon.Redo))
                foreach (var pair in character.Pairs) coordinator.UseAutomaticRules(pair);
            Tooltip("Retry: try the saved choice again and re-enable automatic rules. Pauses made in the plugin are kept.");
        }

        ImGui.TableNextColumn();
        var canResume = coordinator.CanResumeCharacter(character);
        if (FilledIconTextButton(canResume ? FontAwesomeIcon.Play : FontAwesomeIcon.Pause, canResume ? "Resume" : "Pause all",
                canResume ? Palette.WarnFill : Palette.NeutralFill, new Vector2(CharacterPauseWidth, 0)))
            coordinator.SetCharacterPaused(character, !canResume);
        Tooltip(canResume
            ? "Release this character's pauses made by the manager. Pauses made in the sync plugins are kept."
            : "Pause this character on every sync. Saved even while offline.");
        ImGui.SameLine();
        DrawPairRecovery(coordinator.RecoveryPairFor(character));
    }

    private void DrawProfiles(DuplicateCharacter character)
    {
        var coordinator = plugin.Coordinator;
        for (var index = 0; index < character.Providers.Count; index++)
        {
            var provider = character.Providers[index];
            using var id = ImRaii.PushId(provider.ToString());
            if (index > 0) ImGui.SameLine();
            var pair = character.Pairs.Where(p => p.Provider == provider)
                .OrderByDescending(p => p.Profile.CanOpen).FirstOrDefault();
            // An external pause can remove the identifier. Show the last known account's blocked
            // profile state for display only; do not assign its identity or enable character actions.
            var historicalPair = pair == null ? coordinator.Pairs.FirstOrDefault(p => p.Provider == provider
                && p.CharacterIdentity == null && p.Profile.Availability == ProfileAvailability.Paused
                && plugin.Configuration.DuplicateCharacters.GetValueOrDefault(character.Identity)?.Routes.ContainsKey(p.Key) == true) : null;
            var status = pair?.Profile ?? new(ProfileAvailability.Unknown,
                "This sync has no currently identified pair for this character. Reconnect it or wait until the character is identified again.");
            if (historicalPair != null)
                status = historicalPair.Profile with { Description = historicalPair.Profile.Description
                    + " This is the last known pair account; its current character identity cannot be verified while paused." };
            var present = status.Availability is ProfileAvailability.Available or ProfileAvailability.Cached;
            var syncPaused = historicalPair != null || status.Availability == ProfileAvailability.Paused
                || pair is { } p && (p.OwnPaused || p.ExternalHold);
            var syncLive = !syncPaused && pair is { Online: true };
            var colour = syncPaused ? Palette.NeutralFill : syncLive ? Palette.GoodFill : Palette.NeutralFill;
            var icon = syncPaused ? FontAwesomeIcon.Pause
                : present ? FontAwesomeIcon.AddressCard
                : status.Availability == ProfileAvailability.NoProfile ? FontAwesomeIcon.Ban
                : status.Availability == ProfileAvailability.Unavailable ? FontAwesomeIcon.ExclamationCircle
                : FontAwesomeIcon.QuestionCircle;
            bool clicked;
            using (ImRaii.PushStyle(ImGuiStyleVar.Alpha, ImGui.GetStyle().Alpha * 0.55f, syncPaused))
            using (ImRaii.Disabled(!status.CanOpen))
                clicked = FilledIconTextButton(icon, UiPalette.ProviderLetter(provider), colour);
            DrawProviderStripe(provider);
            var error = pair == null ? null : coordinator.ProfileErrorFor(pair);
            var action = status.CanOpen ? "Click to open this sync's profile viewer."
                : string.IsNullOrEmpty(status.OpenUnavailableReason) ? "No current pair is available to open." : status.OpenUnavailableReason;
            var syncState = syncPaused ? "Paused" : syncLive ? "Online (active)" : "Offline";
            Tooltip($"{provider.DisplayName()} · {syncState} · {status.Label}\n{status.Description}\n{action}"
                + (error == null ? string.Empty : $"\nCould not open: {error}"));
            if (clicked && pair != null && coordinator.OpenProfile(pair) != null)
                ImGui.OpenPopup("profileError");
            if (!ImGui.BeginPopup("profileError")) continue;
            ImGui.TextUnformatted($"{provider.DisplayName()} · Profile");
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + 320 * ImGuiHelpers.GlobalScale);
            ImGui.TextWrapped(pair == null ? "This pair is no longer available." : coordinator.ProfileErrorFor(pair) ?? "Try opening the profile again.");
            ImGui.PopTextWrapPos();
            ImGui.EndPopup();
        }
    }

    /// <summary>Marks the last item with the sync's accent colour along its bottom edge.</summary>
    private static void DrawProviderStripe(SyncProvider provider)
    {
        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        var height = 3 * ImGuiHelpers.GlobalScale;
        ImGui.GetWindowDrawList().AddRectFilled(new Vector2(min.X, max.Y - height), max,
            ImGui.ColorConvertFloat4ToU32(UiPalette.ProviderAccent(provider)));
    }

    private string StateFor(DuplicateCharacter character, bool paused)
    {
        var coordinator = plugin.Coordinator;
        if (character.Pairs.Any(coordinator.IsPending)) return "Updating…";
        if (character.Pairs.Any(coordinator.IsRetrying)) return "Retrying…";
        if (!character.Online) return paused ? "Pause saved" : "Offline";
        if (paused)
            return character.Pairs.Count > 0 && character.Pairs.All(p => p.OwnPaused || p.ManagerFullyHeld || p.ExternalHold)
                ? "Paused" : "Pausing…";
        if (coordinator.IsWaitingForReconnect(character.Identity)) return "Waiting for reconnect";
        if (character.Pairs.Any(p => plugin.Configuration.OwnedPauses.TryGetValue(p.Key, out var owned) && owned.RestoreRequested))
            return "Resuming…";
        if (character.Pairs.Count == 0) return "Not identified";
        var active = character.Pairs.Where(p => p.Online && !p.OwnPaused && !p.OtherPaused && !p.ManagerHeld && !p.ExternalHold).ToArray();
        if (active.Length == 0) return "Paused elsewhere";
        if (!plugin.Configuration.AutomaticManagement) return "Syncing";
        return coordinator.IsKeepingFallback(character.Identity) ? "Managed (fallback)" : "Managed";
    }

    // The preview only runs while the item is hovered.
    private static void Tooltip(string text, Func<string> preview)
    {
        if (!ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) return;
        var extra = preview();
        var full = string.IsNullOrEmpty(extra) ? text : string.IsNullOrEmpty(text) ? extra : $"{text}\n\n{extra}";
        if (full.Length > 0) Tooltip(full);
    }

    private static void Tooltip(string text)
    {
        if (!ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) return;
        ImGui.BeginTooltip();
        ImGui.PushTextWrapPos(400 * ImGuiHelpers.GlobalScale);
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
        ImGui.EndTooltip();
    }
}
