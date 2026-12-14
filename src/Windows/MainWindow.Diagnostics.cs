using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace XivSyncManager.Windows;

public sealed partial class MainWindow
{
    private IReadOnlyList<SelfTestCheck>? selfTestResults;

    internal void ShowSelfTest(IReadOnlyList<SelfTestCheck> checks)
    {
        selfTestResults = checks;
        OpenSettings();
    }

    private void DrawHealth(SyncCoordinator coordinator)
    {
        ImGui.TextUnformatted("Sync health");
        ImGui.SameLine();
        if (ImGui.SmallButton("Copy diagnostics"))
            ImGui.SetClipboardText(coordinator.DiagnosticsText(
                typeof(MainWindow).Assembly.GetName().Version?.ToString() ?? "unknown", selfTestResults));
        Tooltip("Copies sync versions, connection and adapter state, retries, last errors, the latest self-test and the action log. Paste it into a bug report.");
        ImGui.SameLine();
        var recording = coordinator.ReplayRecording;
        if (ImGui.Checkbox($"Record decisions ({coordinator.ReplayFrames})", ref recording)) coordinator.ReplayRecording = recording;
        Tooltip("Records what the route engine saw and decided, so a bug can be replayed exactly. Off by default; turning it off clears the recording.");
        if (coordinator.ReplayFrames > 0)
        {
            ImGui.SameLine();
            if (ImGui.SmallButton("Copy replay")) ImGui.SetClipboardText(coordinator.ReplayLogText());
            Tooltip("Copies the recording as JSON. Names and IDs are replaced with placeholders.");
        }
        if (HealthReport.UnstableSummary(coordinator.UnstableRoutes) is { } unstable)
        {
            ImGui.TextColored(Palette.WarnText, $"Unstable routes: {unstable}");
            Tooltip("These characters keep bouncing between syncs, usually because a sync keeps dropping. Hover a character's status for details. Turning on \"Keep fallback sync until player returns\" in Settings stops the bouncing.");
        }
        foreach (var prediction in coordinator.Predict())
        {
            if (prediction.Severity == PredictionSeverity.Likely) ImGui.TextColored(Palette.WarnText, $"Heads up: {prediction.Text}");
            else ImGui.TextDisabled($"Watch: {prediction.Text}");
        }
        using var table = ImRaii.Table("syncHealth", 6, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingStretchProp);
        if (!table.Success) return;
        ImGui.TableSetupColumn("Sync", ImGuiTableColumnFlags.WidthStretch, 2);
        ImGui.TableSetupColumn("Version");
        ImGui.TableSetupColumn("Connection");
        ImGui.TableSetupColumn("Adapter");
        ImGui.TableSetupColumn("Retries");
        ImGui.TableSetupColumn("Last error", ImGuiTableColumnFlags.WidthStretch, 3);
        ImGui.TableHeadersRow();
        foreach (var sync in coordinator.Health())
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            if (sync.Healthy) ImGui.TextColored(Palette.GoodText, sync.Provider.DisplayName());
            else ImGui.TextUnformatted(sync.Provider.DisplayName());
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(sync.PluginVersion ?? "-");
            ImGui.TableNextColumn();
            if (sync.Adapter == AdapterHealth.NotLoaded) ImGui.TextDisabled("Not loaded");
            else if (sync.Connected) ImGui.TextColored(Palette.GoodText, "Connected");
            else ImGui.TextColored(Palette.WarnText, "Disconnected");
            ImGui.TableNextColumn();
            if (sync.Adapter == AdapterHealth.Incompatible) ImGui.TextColored(Palette.BadText, sync.AdapterLabel);
            else if (sync.Adapter == AdapterHealth.Compatible) ImGui.TextColored(Palette.GoodText, sync.AdapterLabel);
            else ImGui.TextDisabled(sync.AdapterLabel);
            Tooltip(sync.Status);
            ImGui.TableNextColumn();
            if (sync.PendingRetries > 0) ImGui.TextColored(Palette.WarnText, sync.PendingRetries.ToString());
            else ImGui.TextUnformatted("0");
            ImGui.TableNextColumn();
            if (sync.LastError == null) ImGui.TextDisabled("None");
            else
            {
                var text = sync.LastErrorAt is { } at ? $"{at:HH:mm:ss} {sync.LastError}" : sync.LastError;
                ImGui.TextColored(Palette.BadText, text.Length > 60 ? text[..57] + "..." : text);
                Tooltip(text);
            }
        }
    }

    private void DrawDiagnostics()
    {
        var coordinator = plugin.Coordinator;
        SettingsHeading("Diagnostics");
        DrawHealth(coordinator);
        ImGui.Spacing();

        if (ImGui.Button("Run self-test")) selfTestResults = coordinator.RunSelfTest();
        Tooltip("Read-only check of what each sync reports: connection, integrations, pairs, media, profiles and retries. Nothing is paused or changed. Also available as /xsm selftest.");
        if (selfTestResults != null)
        {
            ImGui.SameLine();
            if (ImGui.Button("Copy report")) ImGui.SetClipboardText(string.Join("\n", selfTestResults.Select(SelfTest.Format)));
            using var results = ImRaii.Child("selfTestResults", new Vector2(-1, 160 * ImGuiHelpers.GlobalScale), true);
            if (results.Success)
                foreach (var check in selfTestResults)
                {
                    var color = check.Result switch
                    {
                        SelfTestResult.Pass => Palette.GoodText,
                        SelfTestResult.Fail => Palette.BadText,
                        SelfTestResult.Warn => Palette.WarnText,
                        _ => ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled],
                    };
                    ImGui.TextColored(color, SelfTest.Format(check));
                }
        }
        ImGui.Spacing();

        ImGui.TextUnformatted("Action log");
        ImGui.SameLine();
        if (ImGui.SmallButton("Copy##actionLog")) ImGui.SetClipboardText(coordinator.ActionLogText());
        ImGui.SameLine();
        if (ImGui.SmallButton("Clear##actionLog")) coordinator.ClearActionLog();
        ImGui.TextWrapped($"The last {SyncCoordinator.MaxActionLogEntries} pause, resume and connection actions XSM requested, newest first. Kept in memory only.");
        using (var log = ImRaii.Child("actionLog", new Vector2(-1, 140 * ImGuiHelpers.GlobalScale), true))
        {
            if (log.Success)
            {
                var entries = coordinator.ActionLog;
                if (entries.Count == 0) ImGui.TextDisabled("No actions yet.");
                foreach (var entry in entries)
                {
                    var failed = entry.Outcome.StartsWith("Failed") || entry.Outcome.StartsWith("Suspended");
                    if (failed) ImGui.TextColored(Palette.BadText, SyncCoordinator.FormatAction(entry));
                    else ImGui.TextUnformatted(SyncCoordinator.FormatAction(entry));
                }
            }
        }
        ImGui.Spacing();

        var timing = coordinator.StepTimingEnabled;
        if (BoldCheckbox("Show refresh step timings", ref timing)) coordinator.StepTimingEnabled = timing;
        ImGui.TextWrapped("Measures each refresh step on the framework thread. Off after a reload; turn it on only while investigating.");
        if (!timing) return;
        if (ImGui.SmallButton("Reset timings")) coordinator.ResetStepTimings();
        ImGui.SameLine();
        ImGui.TextDisabled($"Last background-save snapshot: {Configuration.LastSnapshotCost.TotalMilliseconds:F2} ms");
        using var table = ImRaii.Table("stepTimings", 5, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingStretchProp);
        if (!table.Success) return;
        ImGui.TableSetupColumn("Step", ImGuiTableColumnFlags.WidthStretch, 3);
        ImGui.TableSetupColumn("Last ms");
        ImGui.TableSetupColumn("Avg ms");
        ImGui.TableSetupColumn("Max ms");
        ImGui.TableSetupColumn("Samples");
        ImGui.TableHeadersRow();
        foreach (var step in coordinator.StepTimings)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(step.Step);
            ImGui.TableNextColumn();
            ImGui.TextUnformatted($"{step.LastMs:F2}");
            ImGui.TableNextColumn();
            ImGui.TextUnformatted($"{step.AverageMs:F2}");
            ImGui.TableNextColumn();
            if (step.MaxMs >= 2) ImGui.TextColored(Palette.WarnText, $"{step.MaxMs:F2}");
            else ImGui.TextUnformatted($"{step.MaxMs:F2}");
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(step.Samples.ToString());
        }
    }
}
