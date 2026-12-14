using System.Reflection;
using XivSyncManager;

namespace CoordinatorTests
{
    // Pins the reflection surface XSM depends on. If an upstream sync renames a member, the self-test names it.
    internal static class IpcContractChecks
    {
        internal static void Run(Action<bool, string> assert)
        {
            var assembly = typeof(IpcContractChecks).Assembly;
            foreach (var provider in new[] { SyncProvider.PlayerSync, SyncProvider.Snowcloak })
            {
                var gaps = IpcContract.Check(provider, assembly);
                assert(gaps.Count == 0, $"Contract: the {provider} fake satisfies every clause ({string.Join("; ", gaps)})");
            }
            var lightless = IpcContract.Check(SyncProvider.Lightless, assembly);
            assert(lightless.Any(g => g.Type == "PlayerData.Pairs.PairManager" && g.Required),
                "Contract: the partial Lightless syncshell fake is flagged for missing pair enumeration");
            var absent = IpcContract.Check(SyncProvider.Lightless, assembly, ["NoSuchSync"]);
            assert(absent.Count == 3 && absent.All(g => g.Member == "(type)")
                && absent.Count(g => g.Required) == 2 && !absent.Single(g => g.Type == "PlayerData.Pairs.Pair").Required,
                "Contract: a sync without the expected types reports each missing type once");

            var broken = IpcContract.Check(SyncProvider.Snowcloak, assembly, ["BrokenSync"]);
            assert(broken.Any(g => g.Type == "WebAPI.ApiController" && g.Member == "UserSetPairPermissions" && g.Required),
                "Contract: a renamed pause method is a required gap");
            assert(broken.Any(g => g.Member == "ReapplyCachedData|ApplyLastReceivedData" && !g.Required),
                "Contract: a missing optional feature is an optional gap");
            assert(broken.Any(g => g.Member == "HoldApplication"), "Contract: provider-only clauses apply to that provider");
            assert(!IpcContract.Check(SyncProvider.PlayerSync, assembly, ["BrokenSync"]).Any(g => g.Member == "HoldApplication"),
                "Contract: provider-only clauses skip other providers");
            assert(!broken.Any(g => g.Member.Contains("GetPairsSnapshot")), "Contract: a field alternative satisfies a clause");

            var checks = SelfTest.Evaluate(
                [new ProviderStatus { Provider = SyncProvider.Snowcloak, Available = true, Connected = true, Description = "ok" }],
                [], 0, 0, _ => false, _ => broken);
            assert(checks.Any(c => c.Name == "Plugin API contract" && c.Result == SelfTestResult.Fail && c.Detail.Contains("UserSetPairPermissions")),
                "Contract: the self-test fails and names the missing member");
            var clean = SelfTest.Evaluate(
                [new ProviderStatus { Provider = SyncProvider.Snowcloak, Available = true, Connected = true, Description = "ok" }],
                [], 0, 0, _ => false, _ => []);
            assert(clean.Any(c => c.Name == "Plugin API contract" && c.Result == SelfTestResult.Pass), "Contract: a full surface passes");
        }
    }
}

namespace BrokenSync.WebAPI
{
    public sealed class ApiController
    {
        public object _serverManager = new();
        public string UID => "local";
        public System.Threading.Tasks.Task UserSetPairPermissionsV2(object request) => System.Threading.Tasks.Task.CompletedTask;
    }
}

namespace BrokenSync.PlayerData.Pairs
{
    public sealed class PairManager { public object _allClientPairs = new(); }
    public sealed class Pair { public object UserData { get; } = new(); }
}
