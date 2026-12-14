using System.Diagnostics;
using XivSyncManager;
using static CoordinatorTests.EngineSeamChecks;

namespace CoordinatorTests;

internal static class ReplayChecks
{
    internal static void Run(Action<bool, string> assert)
    {
        var ticks = 0L;
        var policy = new DuplicatePolicy(() => ticks);
        var recorder = new DecisionRecorder();
        var config = new Configuration { AutomaticManagement = true, KeepFallbackUntilReentry = false };
        config.PreferredProviders["Bea@2"] = SyncProvider.Snowcloak;
        var visible = new HashSet<string> { "Ann@1" };
        void Pass(bool primaryUp)
        {
            var pairs = new[]
            {
                Route(SyncProvider.PlayerSync, "Ann@1", primaryUp), Route(SyncProvider.Snowcloak, "Ann@1", true),
                Route(SyncProvider.PlayerSync, "Bea@2", primaryUp), Route(SyncProvider.Snowcloak, "Bea@2", true),
            };
            ProviderStatus[] providers = [Status(SyncProvider.PlayerSync, primaryUp), Status(SyncProvider.Snowcloak, true)];
            recorder.BeginPass(ticks, policy);
            var pauses = policy.GetAutomaticPauses(pairs, config, providers, visible);
            recorder.Record(ticks, pairs, config, providers, visible, policy, pauses);
        }
        long S(double s) => (long)(s * Stopwatch.Frequency);

        Pass(true);
        assert(recorder.Count == 0, "Replay: a disabled recorder records nothing");
        recorder.Enabled = true;
        Pass(true);
        Pass(true);
        assert(recorder.Count == 1, "Replay: identical passes are not recorded twice");
        Pass(false); ticks += S(5.5); Pass(false); ticks += S(20); Pass(true);
        assert(recorder.Count == 4, "Replay: each changed pass is recorded");

        var json = DecisionReplay.Serialize(DecisionReplay.Anonymize(recorder.Frames));
        assert(!json.Contains("Ann@1") && !json.Contains("Bea@2"), "Replay: export hides character names");
        var frames = DecisionReplay.Deserialize(json);
        assert(frames.Count == 4, "Replay: JSON round-trips every frame");
        assert(DecisionReplay.Verify(frames).Count == 0, "Replay: a fresh engine reproduces every recorded decision and pause");
        assert(frames[2].Decisions.Values.Any(d => d.Reason == SelectionReason.FailedOver),
            "Replay: the recording captures the failover");

        assert(frames[0].Before?.Selected.Count == 2 && frames[1].Before == null,
            "Replay: the first frame carries the engine's prior selections");
        var tampered = frames.ToList();
        tampered[0] = tampered[0] with { Pauses = [] };
        assert(DecisionReplay.Verify(tampered).Any(m => m.Frame == 0 && m.What == "pauses"),
            "Replay: a divergent frame is reported");

        var small = new DecisionRecorder(capacity: 2) { Enabled = true };
        for (var i = 0; i < 5; i++)
            small.Record(i, [Route(SyncProvider.PlayerSync, $"C{i}@1", true)], config, [], new HashSet<string>(), policy, new HashSet<string>());
        assert(small.Count == 2, "Replay: the recording is capped");
    }
}
