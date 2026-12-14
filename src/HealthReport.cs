using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace XivSyncManager;

public enum AdapterHealth { NotLoaded, Compatible, Incompatible }

public sealed record SyncHealth(SyncProvider Provider, bool Connected, string? PluginVersion, AdapterHealth Adapter,
    string Status, int Pairs, int PendingRetries, int Errors, string? LastError, DateTime? LastErrorAt)
{
    public bool Healthy => Adapter == AdapterHealth.Compatible && Connected && PendingRetries == 0 && Errors == 0;

    public string AdapterLabel => Adapter switch
    {
        AdapterHealth.Compatible => "Compatible",
        AdapterHealth.Incompatible => "Incompatible",
        _ => "Not loaded",
    };
}

// Read-only per-sync health summary for the Diagnostics dashboard and the "Copy diagnostics" report.
internal static class HealthReport
{
    internal static IReadOnlyList<SyncHealth> Build(IReadOnlyList<ProviderStatus> providers,
        IReadOnlyList<PairSnapshot> pairs, Func<PairSnapshot, bool> retrying, Func<PairSnapshot, string?> errorFor,
        IReadOnlyList<ActionLogEntry> actionLog)
    {
        var health = new List<SyncHealth>(providers.Count);
        foreach (var status in providers)
        {
            var own = pairs.Where(p => p.Provider == status.Provider).ToArray();
            var errors = own.Select(errorFor).Where(e => e != null).ToArray();
            // The action log is newest first.
            var failure = actionLog.FirstOrDefault(e => e.Provider == status.Provider && IsFailure(e.Outcome));
            string? lastError = failure != null ? $"{failure.Action}: {failure.Outcome}" : errors.FirstOrDefault();
            if (status.AdapterFailed) lastError = status.Description;
            health.Add(new(status.Provider, status.Connected, status.PluginVersion,
                status.AdapterFailed ? AdapterHealth.Incompatible : status.Available ? AdapterHealth.Compatible : AdapterHealth.NotLoaded,
                status.Description, own.Length, own.Count(retrying), errors.Length,
                lastError, status.AdapterFailed ? null : failure?.At));
        }
        return health;
    }

    internal static bool IsFailure(string outcome) =>
        outcome.StartsWith("Failed", StringComparison.Ordinal) || outcome.StartsWith("Suspended", StringComparison.Ordinal);

    internal static string? UnstableSummary(int unstableRoutes) => unstableRoutes <= 0 ? null
        : $"{unstableRoutes} character{(unstableRoutes == 1 ? "" : "s")} switched sync 3+ times in 10 minutes";

    internal static string Format(IReadOnlyList<SyncHealth> health, string pluginVersion, DateTime generatedAt,
        IReadOnlyList<SelfTestCheck>? selfTest = null, string? actionLog = null, int unstableRoutes = 0,
        IReadOnlyList<Prediction>? predictions = null)
    {
        var builder = new StringBuilder();
        builder.AppendLine($"XIV Sync Manager {pluginVersion} diagnostics, {generatedAt:yyyy-MM-dd HH:mm:ss}");
        foreach (var sync in health)
        {
            builder.AppendLine($"- {sync.Provider.DisplayName()} {sync.PluginVersion ?? "(not loaded)"}: " +
                $"{(sync.Connected ? "connected" : "not connected")}, adapter {sync.AdapterLabel.ToLowerInvariant()}, " +
                $"{sync.Pairs} pairs, {sync.PendingRetries} pending retries, {sync.Errors} errors");
            if (sync.LastError != null)
                builder.AppendLine($"  last error{(sync.LastErrorAt is { } at ? $" at {at:HH:mm:ss}" : "")}: {sync.LastError}");
        }
        if (UnstableSummary(unstableRoutes) is { } unstable) builder.AppendLine($"Unstable routes: {unstable}");
        if (predictions is { Count: > 0 })
        {
            builder.AppendLine("Predictions:");
            foreach (var prediction in predictions) builder.AppendLine($"  {Predictions.Format(prediction)}");
        }
        if (selfTest is { Count: > 0 })
        {
            builder.AppendLine("Self-test:");
            foreach (var check in selfTest) builder.AppendLine($"  {SelfTest.Format(check)}");
        }
        if (!string.IsNullOrEmpty(actionLog))
        {
            builder.AppendLine("Action log:");
            builder.Append(actionLog);
        }
        return builder.ToString();
    }
}
