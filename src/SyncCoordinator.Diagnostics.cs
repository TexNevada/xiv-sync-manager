using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace XivSyncManager;

public sealed record ActionLogEntry(DateTime At, SyncProvider? Provider, string Action, string Outcome, string? Target);

public sealed record StepTiming(string Step, double LastMs, double MaxMs, double TotalMs, int Samples)
{
    public double AverageMs => Samples == 0 ? 0 : TotalMs / Samples;
}

// In-memory diagnostics only. Nothing here is persisted or changes sync behaviour.
public sealed partial class SyncCoordinator
{
    internal const int MaxActionLogEntries = 200;
    private readonly Queue<ActionLogEntry> actionLog = new();
    private ActionLogEntry[]? actionLogView;
    private readonly Dictionary<string, StepTiming> stepTimings = new(StringComparer.Ordinal);
    private StepTiming[]? stepTimingView;

    // Off by default: timing every step costs a dictionary write per step.
    public bool StepTimingEnabled { get; set; }

    public IReadOnlyList<ActionLogEntry> ActionLog
    {
        get { lock (SyncRoot) return actionLogView ??= [.. actionLog.Reverse()]; }
    }

    public IReadOnlyList<StepTiming> StepTimings
    {
        get { lock (SyncRoot) return stepTimingView ??= [.. stepTimings.Values.OrderByDescending(t => t.MaxMs)]; }
    }

    private void LogAction(string pairKey, string action, string outcome, string? target = null)
        => LogAction(ParseProvider(pairKey), action, outcome, target);

    private void LogAction(SyncProvider? provider, string action, string outcome, string? target = null)
    {
        actionLog.Enqueue(new(DateTime.Now, provider, action, outcome, target));
        while (actionLog.Count > MaxActionLogEntries) actionLog.Dequeue();
        actionLogView = null;
    }

    public void ClearActionLog()
    {
        lock (SyncRoot)
        {
            actionLog.Clear();
            actionLogView = null;
        }
    }

    public string ActionLogText()
    {
        var builder = new StringBuilder();
        foreach (var entry in ActionLog.Reverse())
            builder.AppendLine(FormatAction(entry));
        return builder.ToString();
    }

    public static string FormatAction(ActionLogEntry entry)
    {
        var target = string.IsNullOrEmpty(entry.Target) ? "" : $" {entry.Target}";
        return $"{entry.At:HH:mm:ss} [{entry.Provider?.DisplayName() ?? "XSM"}] {entry.Action}{target}: {entry.Outcome}";
    }

    private void RecordStepTiming(string step, TimeSpan elapsed)
    {
        var ms = elapsed.TotalMilliseconds;
        stepTimings[step] = stepTimings.TryGetValue(step, out var previous)
            ? previous with { LastMs = ms, MaxMs = Math.Max(previous.MaxMs, ms), TotalMs = previous.TotalMs + ms, Samples = previous.Samples + 1 }
            : new(step, ms, ms, ms, 1);
        stepTimingView = null;
    }

    public void ResetStepTimings()
    {
        lock (SyncRoot)
        {
            stepTimings.Clear();
            stepTimingView = null;
        }
    }

    public IReadOnlyList<SelfTestCheck> RunSelfTest()
    {
        lock (SyncRoot)
        {
            var checks = SelfTest.Evaluate(Providers, Pairs, UnresolvedPauses, configuration.DuplicateCharacters.Count, IsRetrying,
                provider => adapters.First(a => a.Provider == provider).ContractGaps);
            LogAction((SyncProvider?)null, "Self-test",
                $"{checks.Count(c => c.Result == SelfTestResult.Pass)} pass, {checks.Count(c => c.Result == SelfTestResult.Warn)} warn, " +
                $"{checks.Count(c => c.Result == SelfTestResult.Fail)} fail");
            return checks;
        }
    }

    public IReadOnlyList<SyncHealth> Health()
    {
        lock (SyncRoot) return HealthReport.Build(Providers, Pairs, IsRetrying, ErrorFor, ActionLog);
    }

    public string DiagnosticsText(string pluginVersion, IReadOnlyList<SelfTestCheck>? selfTest)
    {
        lock (SyncRoot) return HealthReport.Format(Health(), pluginVersion, DateTime.Now, selfTest, ActionLogText(), UnstableRoutes, Predict());
    }

    public int UnstableRoutes
    {
        get { lock (SyncRoot) return configuration.AutomaticManagement ? duplicatePolicy.FlappingCount : 0; }
    }

    private IReadOnlyList<Prediction>? predictionCache;

    public IReadOnlyList<Prediction> Predict()
    {
        lock (SyncRoot)
        {
            if (!configuration.AutomaticManagement) return [];
            if (predictionCache != null) return predictionCache;
            var names = Characters.ToDictionary(c => c.Identity, c => c.DisplayName, StringComparer.Ordinal);
            return predictionCache = Predictions.Evaluate(duplicatePolicy, Providers, Pairs,
                p => retryFailures.GetValueOrDefault(p.Key), MaxAutomaticRetries, id => names.GetValueOrDefault(id, id));
        }
    }

    public bool ReplayRecording
    {
        get { lock (SyncRoot) return replayRecorder.Enabled; }
        set { lock (SyncRoot) { replayRecorder.Enabled = value; if (!value) replayRecorder.Clear(); } }
    }

    public int ReplayFrames
    {
        get { lock (SyncRoot) return replayRecorder.Count; }
    }

    // Anonymized, so it can be shared in a bug report.
    public string ReplayLogText()
    {
        lock (SyncRoot) return DecisionReplay.Serialize(DecisionReplay.Anonymize(replayRecorder.Frames));
    }

    // Countdown for the UI. Null when the pair has no scheduled retry.
    public string? RetryStatusFor(PairSnapshot pair) => RetryStatus(pair.Key, DateTime.UtcNow);

    internal string? RetryStatus(string key, DateTime now)
    {
        if (!retryFailures.TryGetValue(key, out var failures) || failures <= 0
            || !retryAfter.TryGetValue(key, out var until)) return null;
        var remaining = until - now;
        if (remaining <= TimeSpan.Zero) return "Retrying now…";
        return failures <= MaxAutomaticRetries
            ? $"Retry {failures}/{MaxAutomaticRetries} in {Math.Ceiling(remaining.TotalSeconds):0}s"
            : $"Next attempt in {(int)remaining.TotalMinutes}m {remaining.Seconds:00}s";
    }
}
