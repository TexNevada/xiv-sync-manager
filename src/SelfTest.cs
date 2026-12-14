using System;
using System.Collections.Generic;
using System.Linq;

namespace XivSyncManager;

public enum SelfTestResult { Pass, Warn, Fail, Skip }

public sealed record SelfTestCheck(SyncProvider? Provider, string Name, SelfTestResult Result, string Detail);

// Read-only capability report for /xsm selftest. It inspects state each sync already reports and
// never pauses, resumes, connects, or edits anything, so it is safe to run at any time.
internal static class SelfTest
{
    internal static IReadOnlyList<SelfTestCheck> Evaluate(IReadOnlyList<ProviderStatus> providers,
        IReadOnlyList<PairSnapshot> pairs, int unresolvedPauses, int duplicateCharacters, Func<PairSnapshot, bool> retrying,
        Func<SyncProvider, IReadOnlyList<ContractGap>?>? contracts = null)
    {
        var checks = new List<SelfTestCheck>();
        foreach (var status in providers)
        {
            var provider = status.Provider;
            if (!status.Available)
            {
                checks.Add(new(provider, "Installed and loaded", SelfTestResult.Skip, status.Description));
                continue;
            }
            checks.Add(new(provider, "Installed and loaded", SelfTestResult.Pass, status.Description));
            if (contracts?.Invoke(provider) is { } gaps)
                checks.Add(new(provider, "Plugin API contract",
                    gaps.Any(g => g.Required) ? SelfTestResult.Fail : gaps.Count > 0 ? SelfTestResult.Warn : SelfTestResult.Pass,
                    gaps.Count == 0 ? "Every member XSM uses is present." : string.Join("; ", gaps)));
            checks.Add(new(provider, "Connected", status.Connected ? SelfTestResult.Pass : SelfTestResult.Warn,
                status.Connected ? "Connected to its server." : "Not connected; pause and media changes wait for a connection."));

            var integrations = status.Integrations;
            checks.Add(new(provider, "Required integrations",
                integrations.Pending ? SelfTestResult.Warn
                    : integrations.RequiredProblems > 0 ? SelfTestResult.Fail : SelfTestResult.Pass,
                integrations.Pending ? "Still checking."
                    : integrations.RequiredProblems > 0
                        ? string.Join("; ", integrations.Plugins.Where(p => p.Required && p.NeedsAttention).Select(p => $"{p.Name}: {p.StatusLabel}"))
                        : "All required integrations are ready."));

            checks.Add(new(provider, "Connection controls",
                status.CanDisconnect || status.CanReconnect ? SelfTestResult.Pass : SelfTestResult.Warn,
                status.CanDisconnect || status.CanReconnect ? "Disconnect or reconnect is available."
                    : string.IsNullOrEmpty(status.ConnectionUnavailableReason) ? "Unavailable in the current state." : status.ConnectionUnavailableReason));

            var own = pairs.Where(p => p.Provider == provider).ToArray();
            checks.Add(new(provider, "Pairs reported", own.Length > 0 ? SelfTestResult.Pass : SelfTestResult.Warn,
                $"{own.Length} pairs, {own.Count(p => p.Online)} online, {own.Count(p => p.Visible)} nearby."));
            if (own.Length == 0) continue;

            var identified = own.Count(p => p.CharacterIdentity != null);
            checks.Add(new(provider, "Character matching", identified > 0 ? SelfTestResult.Pass : SelfTestResult.Warn,
                $"{identified} of {own.Length} pairs matched to a character. Unmatched pairs are matched once seen nearby."));
            checks.Add(new(provider, "Pause mode", SelfTestResult.Pass,
                status.LocalHolds ? "Local holds (pauses stay on this client)." : "Native server pauses."));

            var media = own.Count(p => p.Media.CanEdit);
            checks.Add(new(provider, "Media controls", media > 0 ? SelfTestResult.Pass : SelfTestResult.Warn,
                $"{media} of {own.Length} pairs allow Sound/VFX/Animation changes."));
            var profiles = own.Count(p => p.Profile.CanOpen);
            checks.Add(new(provider, "Profiles", profiles > 0 ? SelfTestResult.Pass : SelfTestResult.Warn,
                $"{profiles} of {own.Length} pairs can open a profile."));
            var audio = own.Count(p => p.Audio.Supported);
            checks.Add(new(provider, "Audio activity", audio > 0 ? SelfTestResult.Pass : SelfTestResult.Skip,
                audio > 0 ? $"{audio} pairs report audio." : own[0].Audio.Description));

            var stuck = own.Count(retrying);
            checks.Add(new(provider, "Pending retries", stuck == 0 ? SelfTestResult.Pass : SelfTestResult.Warn,
                stuck == 0 ? "No pause or restoration requests are retrying." : $"{stuck} pairs are retrying automatically."));
        }

        checks.Add(new(null, "Duplicate characters", SelfTestResult.Pass, $"{duplicateCharacters} indexed."));
        checks.Add(new(null, "Unresolved pause records", unresolvedPauses == 0 ? SelfTestResult.Pass : SelfTestResult.Warn,
            unresolvedPauses == 0 ? "Every saved pause belongs to a reported pair."
                : $"{unresolvedPauses} saved pauses belong to pairs no sync reports right now; they are kept until verified."));
        return checks;
    }

    internal static string Format(SelfTestCheck check)
    {
        var tag = check.Result switch
        {
            SelfTestResult.Pass => "PASS",
            SelfTestResult.Warn => "WARN",
            SelfTestResult.Fail => "FAIL",
            _ => "SKIP",
        };
        return $"[{tag}] {check.Provider?.DisplayName() ?? "XSM"} · {check.Name}: {check.Detail}";
    }
}
