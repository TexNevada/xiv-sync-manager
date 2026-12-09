# Building and releasing

For maintainers. Branch rules are in [AGENTS.md](AGENTS.md).

## Build

Needs the .NET 10 SDK and Dalamud API 15 dev files. The Dalamud SDK looks in XIVLauncher's dev folder by default. Set `DALAMUD_HOME` to use another folder.

```sh
dotnet build XivSyncManager.slnx -c Release
```

Output: `src/bin/x64/Release/XivSyncManager.dll`, with the generated `XivSyncManager.json` beside it.

## Load a dev build in game

1. `/xlsettings` → **Experimental** → add the DLL path under **Dev Plugin Locations**.
2. `/xlplugins` → **Dev Tools → Installed Dev Plugins** → enable **XIV Sync Manager (Alpha)**.
3. Open `/xsm` and check each sync shows as connected.
4. Run `/xsm selftest`.
5. Pause and resume one player by hand before turning on sync management.

## Run the tests

None of these need the game.

| Command | Checks |
| --- | --- |
| `dotnet run --project tests/IndexRetention.Tests -c Release` | Stale-index expiry, online renewal, migration. |
| `dotnet run --project tests/ConfigurationSave.Tests -c Release` | Background saves, ordering, failure recovery. |
| `dotnet run --project tests/Coordinator.Tests -c Release` | Pausing, retries, recovery, reflection calls, selection, syncshells, scaling. |
| `python -m unittest discover -s scripts/tests -v` | Release script and feed updates. |

Pull request and release workflows run all of them.

## Release channels

| Channel | Branch | Tag | Feed update |
| --- | --- | --- | --- |
| Regular | `master` | `v0.1.2.0` | Opened as a PR on `release/master-feed-VERSION`. A human merges it. |
| Development | `dev` | `dev-v0.1.2.0` | Committed straight to `dev` by the workflow. |

Workflows: [release-master.yml](.github/workflows/release-master.yml), [release-dev.yml](.github/workflows/release-dev.yml), [pr-build.yml](.github/workflows/pr-build.yml).

## Cut a release

1. Raise `<Version>` in [src/XivSyncManager.csproj](src/XivSyncManager.csproj). Use four numbers. Keep each channel going up.
2. Push to `dev`. The dev workflow builds, publishes, and updates the dev feed.
3. To promote: open a PR from `dev` to `master`. Leave it for human review. Never push or merge into `master` directly.
4. After the master release publishes, the workflow opens a feed PR. A human merges it. Dalamud sees the new version only after that.

Normal commits don't publish anything. Only a version change does. Each version publishes once per channel. Don't edit `xivsyncmanager.json` by hand.

## When a release fails

- Re-run the failed workflow in GitHub Actions. It picks up where it stopped.
- Draft releases resume from their original commit. Drafts pointing at another commit are rejected.
- A broken feed (wrong ID, API level, or flags) is repaired without republishing.
- Re-runs reuse the existing feed branch and PR. Nothing is force-pushed.

### Repository settings

- Workflows use the built-in `GITHUB_TOKEN` with `contents: write` and `pull-requests: write`. No personal token.
- Enable **Settings → Actions → Allow GitHub Actions to create and approve pull requests**. The workflow only creates PRs. It never approves or merges.
- PRs made with `GITHUB_TOKEN` don't trigger other workflows. Feed PRs rely on the release checks that already ran.

## Old version folders

Dalamud keeps each version in `installedPlugins/XivSyncManager/<version>` and deletes old ones at next game start. Several updates in one session can leave extra folders until restart. If they stay after a restart, look for `Could not clean up` in the Dalamud log.
