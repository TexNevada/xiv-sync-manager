using System.Diagnostics;
using XivSyncManager;
using static CoordinatorTests.EngineSeamChecks;

namespace CoordinatorTests;

internal static class PredictionChecks
{
    internal static void Run(Action<bool, string> assert)
    {
        var ticks = 0L;
        var policy = new DuplicatePolicy(() => ticks);
        var config = new Configuration { AutomaticManagement = true, KeepFallbackUntilReentry = false };
        long S(double s) => (long)(s * Stopwatch.Frequency);
        PairSnapshot[] pairs = [];
        ProviderStatus[] providers = [];
        void Pass(bool playerUp, bool snowUp = true)
        {
            pairs = [Route(SyncProvider.PlayerSync, "Ann@1", playerUp), Route(SyncProvider.Snowcloak, "Ann@1", snowUp),
                Route(SyncProvider.Snowcloak, "Solo@2", snowUp)];
            providers = [Status(SyncProvider.PlayerSync, playerUp), Status(SyncProvider.Snowcloak, snowUp)];
            policy.GetAutomaticPauses(pairs, config, providers, new HashSet<string>());
        }
        IReadOnlyList<Prediction> Now(Func<PairSnapshot, int>? failures = null) =>
            Predictions.Evaluate(policy, providers, pairs, failures ?? (_ => 0), 3, id => id);

        Pass(false);
        assert(policy.ProviderDrops(SyncProvider.PlayerSync) == 0, "Predict: a sync that never connected has not dropped");
        Pass(true);
        policy.ForgetSelection("Ann@1");
        Pass(true);
        assert(Now().Count == 0, "Predict: a quiet session predicts nothing");
        ticks += S(1); Pass(false); ticks += S(6); Pass(false); ticks += S(20); Pass(true);
        assert(policy.ProviderDrops(SyncProvider.PlayerSync) == 1, "Predict: a drop is counted once per outage");
        assert(Now().Any(p => p.Severity == PredictionSeverity.Watch && p.Text.StartsWith("Ann@1 switched sync twice")),
            "Predict: a route one switch from unstable is flagged before it flaps");
        ticks += S(1); Pass(false);
        var drops = Now().Where(p => p.Provider == SyncProvider.PlayerSync && p.Severity == PredictionSeverity.Likely).ToList();
        assert(drops.Count == 1 && drops[0].Text.Contains("dropped 2 times"), "Predict: repeated drops forecast another drop");
        ticks += S(30); Pass(true);
        assert(Now().Any(p => p.Text.Contains("1 character would fail over")),
            "Predict: the forecast counts characters with a backup route, not single-route ones");
        var edge = Now(p => p.Provider == SyncProvider.Snowcloak ? 3 : 0);
        assert(edge.Any(p => p.Text.StartsWith("2 Snowcloak pairs are one failure away")),
            "Predict: pairs at the retry limit are flagged before retries pause");
        ticks += S(11 * 60); Pass(true);
        assert(Now().Count == 0, "Predict: old drops age out after 10 minutes");
        var text = HealthReport.Format([], "1.0", DateTime.Now, predictions: [new(PredictionSeverity.Likely, null, "x")]);
        assert(text.Contains("Predictions:\n  [likely] x") || text.Contains("Predictions:\r\n  [likely] x"),
            "Predict: Copy diagnostics includes predictions");
    }
}
