using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using XivSyncManager;

namespace CoordinatorTests;

internal static class DiagnosticsChecks
{
    public static void Run(Action<bool, string> assert)
    {
        StabilizerChecks(assert);
        ActionLogChecks(assert);
        RetryStatusChecks(assert);
        SelfTestChecks(assert);
    }

    private static void StabilizerChecks(Action<bool, string> assert)
    {
        var start = new DateTime(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
        var hold = TimeSpan.FromSeconds(3);
        var stabilizer = new SectionStabilizer(hold);

        assert(stabilizer.Stabilize("a", true, true, start) == (true, true), "A new character appears in its real section immediately.");
        stabilizer.EndPass();
        assert(stabilizer.Stabilize("a", true, false, start.AddSeconds(1)) == (true, true), "A fresh section change is held.");
        assert(stabilizer.HasPending, "A held change is reported as pending.");
        stabilizer.EndPass();
        assert(stabilizer.Stabilize("a", true, true, start.AddSeconds(2)) == (true, true), "A flap back cancels the move.");
        assert(!stabilizer.HasPending, "A cancelled flap leaves nothing pending.");
        stabilizer.EndPass();

        stabilizer.Stabilize("a", false, false, start.AddSeconds(10));
        stabilizer.EndPass();
        assert(stabilizer.Stabilize("a", false, false, start.AddSeconds(12)) == (true, true), "The row stays put before the hold time.");
        stabilizer.EndPass();
        assert(stabilizer.Stabilize("a", false, false, start.AddSeconds(13)) == (false, false), "A stable change moves after the hold time.");
        stabilizer.EndPass();

        // A different pending target restarts the hold instead of inheriting the old start time.
        stabilizer.Stabilize("a", true, false, start.AddSeconds(20));
        stabilizer.EndPass();
        assert(stabilizer.Stabilize("a", true, true, start.AddSeconds(22)) == (false, false), "A new target restarts the hold.");
        stabilizer.EndPass();
        assert(stabilizer.Stabilize("a", true, true, start.AddSeconds(24)) == (false, false), "The restarted hold is measured from the new target.");
        stabilizer.EndPass();
        assert(stabilizer.Stabilize("a", true, true, start.AddSeconds(25)) == (true, true), "The restarted hold completes.");
        stabilizer.EndPass();

        stabilizer.EndPass();
        assert(stabilizer.Stabilize("a", false, false, start.AddSeconds(26)) == (false, false), "Characters missing from a pass are forgotten.");
        stabilizer.Stabilize("a", true, true, start.AddSeconds(27));
        stabilizer.EndPass();
        assert(stabilizer.Stabilize("a", false, false, start.AddSeconds(28), immediate: true) == (false, false), "Immediate changes skip the hold.");
    }

    private static void ActionLogChecks(Action<bool, string> assert)
    {
        Environment.Reset();
        var coordinator = new SyncCoordinator(new Configuration());
        var log = typeof(SyncCoordinator).GetMethod("LogAction", BindingFlags.NonPublic | BindingFlags.Instance,
            [typeof(SyncProvider?), typeof(string), typeof(string), typeof(string)])!;
        for (var i = 0; i < SyncCoordinator.MaxActionLogEntries + 25; i++)
            log.Invoke(coordinator, [SyncProvider.PlayerSync, "Pause", $"#{i}", null]);
        assert(coordinator.ActionLog.Count == SyncCoordinator.MaxActionLogEntries, "The action log is bounded.");
        assert(coordinator.ActionLog[0].Outcome == $"#{SyncCoordinator.MaxActionLogEntries + 24}", "The newest entry is listed first.");
        assert(ReferenceEquals(coordinator.ActionLog, coordinator.ActionLog), "The log view is cached between draws.");
        var text = coordinator.ActionLogText().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        assert(text[0].Contains("#25") && text[^1].Contains($"#{SyncCoordinator.MaxActionLogEntries + 24}"), "Copied text is chronological.");
        coordinator.ClearActionLog();
        assert(coordinator.ActionLog.Count == 0, "Clearing empties the log.");
    }

    private static void RetryStatusChecks(Action<bool, string> assert)
    {
        Environment.Reset();
        var coordinator = new SyncCoordinator(new Configuration());
        var failures = (Dictionary<string, int>)Field(coordinator, "retryFailures");
        var after = (Dictionary<string, DateTime>)Field(coordinator, "retryAfter");
        var now = new DateTime(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
        assert(coordinator.RetryStatus("k", now) == null, "No retry means no status.");
        failures["k"] = 2;
        after["k"] = now.AddSeconds(14.2);
        assert(coordinator.RetryStatus("k", now) == "Retry 2/3 in 15s", "Early retries show attempt and seconds.");
        failures["k"] = 4;
        after["k"] = now.AddMinutes(4).AddSeconds(5);
        assert(coordinator.RetryStatus("k", now) == "Next attempt in 4m 05s", "Slow retries show minutes.");
        after["k"] = now.AddSeconds(-1);
        assert(coordinator.RetryStatus("k", now) == "Retrying now…", "An overdue retry says so.");
    }

    private static void SelfTestChecks(Action<bool, string> assert)
    {
        Environment.Reset();
        var environment = new Environment(SyncProvider.PlayerSync);
        var coordinator = new SyncCoordinator(new Configuration());
        typeof(SyncCoordinator).GetProperty(nameof(SyncCoordinator.Pairs))!.SetValue(coordinator, new[] { environment.Snapshot() });
        var before = environment.Snapshot();
        var checks = coordinator.RunSelfTest();
        assert(checks.Count > 0, "The self-test reports checks.");
        assert(checks.Any(c => c.Provider == null && c.Name == "Unresolved pause records"), "Global checks are included.");
        assert(checks.All(c => !string.IsNullOrEmpty(SelfTest.Format(c))), "Every check formats.");
        var after = environment.Snapshot();
        assert(before.OwnPaused == after.OwnPaused && before.Permissions == after.Permissions, "The self-test changes nothing.");
        assert(coordinator.ActionLog.Count == 1 && coordinator.ActionLog[0].Action == "Self-test", "The self-test is logged.");
    }

    private static object Field(object target, string name) =>
        target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(target)!;
}
