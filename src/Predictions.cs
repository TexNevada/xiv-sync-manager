using System;
using System.Collections.Generic;
using System.Linq;

namespace XivSyncManager;

public enum PredictionSeverity { Watch, Likely }

public sealed record Prediction(PredictionSeverity Severity, SyncProvider? Provider, string Text);

// Early warnings from trends the engine already tracks. Read-only; nothing here changes routing.
internal static class Predictions
{
    internal const int DropWarning = 2;

    internal static IReadOnlyList<Prediction> Evaluate(DuplicatePolicy policy, IReadOnlyList<ProviderStatus> providers,
        IReadOnlyList<PairSnapshot> pairs, Func<PairSnapshot, int> retryFailures, int maxRetries, Func<string, string> name)
    {
        var result = new List<Prediction>();
        foreach (var status in providers)
        {
            var drops = policy.ProviderDrops(status.Provider);
            if (drops < DropWarning) continue;
            var riding = policy.RoutedIdentities.Count(id => policy.SelectedProvider(id) == status.Provider
                && pairs.Any(p => p.CharacterIdentity == id && p.Provider != status.Provider));
            result.Add(new(PredictionSeverity.Likely, status.Provider,
                $"{status.Provider.DisplayName()} dropped {drops} times in 10 minutes and will likely drop again." +
                (riding > 0 ? $" {riding} character{(riding == 1 ? "" : "s")} would fail over to a backup." : "")));
        }
        foreach (var group in pairs.Where(p => maxRetries > 0 && retryFailures(p) == maxRetries).GroupBy(p => p.Provider))
            result.Add(new(PredictionSeverity.Likely, group.Key,
                $"{group.Count()} {group.Key.DisplayName()} pair{(group.Count() == 1 ? " is" : "s are")} one failure away from pausing automatic retries."));
        foreach (var identity in policy.RoutedIdentities.Where(id => policy.RouteChanges(id) == DuplicatePolicy.FlapLimit - 1)
            .Order(StringComparer.Ordinal))
            result.Add(new(PredictionSeverity.Watch, policy.SelectedProvider(identity),
                $"{name(identity)} switched sync twice in 10 minutes; one more switch marks the route unstable."));
        return result;
    }

    internal static string Format(Prediction prediction) =>
        $"[{(prediction.Severity == PredictionSeverity.Likely ? "likely" : "watch")}] {prediction.Text}";
}
