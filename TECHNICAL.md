# Technical notes

How XIV Sync Manager (XSM) works under the hood. Written for developers and IT ops people who want to know what it changes, what it saves, and how it fails.

## The short version

- XSM finds each loaded sync plugin and calls its existing methods with .NET reflection.
- It never opens its own server connection and never reads login tokens.
- It never edits another plugin's config files. Changes go through that plugin's own save code.
- Before it pauses anything, it saves a **restoration record**. If the game crashes, it can still undo its own pauses later.
- It only undoes pauses it made itself.

## Supported versions

Contracts were checked against these client sources and builds. Newer versions usually work, but a sync update can break a contract. When that happens, XSM shows an integration error for that sync and stops managing it. The other syncs keep working.

| Sync | Checked in-game assembly | Latest source checked (2026-12-09) |
| --- | --- | --- |
| PlayerSync | 1.15.5.7, 1.15.5.9 | 1.15.6.6 |
| Lightless Sync | 3.3.0.0 | 3.3.3.0 |
| Snowcloak | 4.2.4.0 | 6.0.1.1 |

The latest-source column means the names XSM reflects into still exist in that source. It does not mean the version was tested in game.

## How each sync is paused

| Sync | How XSM pauses a route | Direction |
| --- | --- | --- |
| Snowcloak | Local download and application **holds** with the source name `XIV Sync Manager`. | Only your side. |
| Lightless Sync | Sets the pause bit in the normal pair permission request. | Both sides. |
| PlayerSync | Same as Lightless. | Both sides. |

Older Snowcloak builds without holds fall back to a normal pair pause.

Only the pause bit changes. Other permission bits (sound, VFX, animations, sticky) stay as they are. Media buttons change only the bit you clicked, plus **Sticky** where the sync supports it, so shell defaults don't overwrite your choice.

**Snowcloak 6 note:** `HoldApplicationReasons` now also lists download holds. XSM can still find its own holds, but it can no longer tell "application held" apart from "download held". In practice XSM always sets both, so nothing changes for users.

## Identifying a player

1. XSM matches a sync pair to a live player in the game's object table.
2. It records **character name + home world** for that pair.
3. Two pairs from different syncs are merged only when both match the same name and world.

Aliases, UIDs, and display names are never used on their own to merge players. A cached match alone never allows a pause. A pause needs a live match, a matching sync character ID, or an existing restoration record.

The **Media for all pairs** menu is the exception. It acts on sync accounts directly and doesn't need a character match.

## Choosing the active sync

For each merged player, XSM picks one route:

1. Your **Preferred sync** for that player, if it's eligible.
2. Otherwise the highest sync in your **priority order** that is eligible.

A route is not eligible if it's disconnected, paused by you or the other player in the sync plugin, held by another Snowcloak source, or suspended.

### Fallback

- If the active sync disconnects for **more than 5 seconds**, the next eligible sync takes over.
- Short drops under 5 seconds change nothing.
- **Keep fallback sync until player returns** (on by default) keeps the fallback until the player leaves view and comes back. Turn it off to switch back as soon as the preferred sync returns.
- After a switch, XSM asks the new route to reapply its cached appearance. It asks again after 2 seconds, in case the paused sync cleared the look late.

### Control level

**Settings → Behaviour → Control level** sets what XSM does when you change a pause inside a sync plugin:

| Level | What happens |
| --- | --- |
| **Interface** (default) | XSM stops touching that pair. The row shows it as suspended until you press **Retry**. |
| **Orchestrator** | XSM's choice wins for players on more than one sync. It pauses or resumes the route again. Players on a single sync are never touched. |

## Restoration and recovery

- A restoration record is saved **before** each pause request. No save means no request.
- XSM waits for the sync plugin to confirm the new state.
- Records survive reloads, cache clears, and stale-index cleanup.
- Each record stores the exact permission value, pause reason, sync, server, your account, and the other account. A later result only counts as XSM's if all of these match.
- If you change the permission or reason in the sync plugin, XSM gives up ownership of that pause.

### Retries

| Attempt | Wait |
| --- | --- |
| Retries 1-3 | 30 seconds each |
| After that | Every 5 minutes, while still wanted |

A request still in flight is never sent twice. The row shows **Retrying…**. Press **Retry** to try now. Media changes, shell changes, and connection buttons are never retried automatically.

### Limits

- At most **8** pause and media requests wait for confirmation at once.
- Downloads already running before a pause may still finish.
- XSM does not deduplicate files between sync caches.

## Turning things off

| Action | Pauses made by XSM |
| --- | --- |
| Sync management **Off** | Stay in place. No new automatic changes. |
| **Resume** on a player | Released for that player. |
| **Clear cache** | Released (restoration requested). |
| Disable or update XSM | Stay in place by default. |
| Same, with **Resume all paused syncs when XSM is disabled or updated** | Released on unload. |

**Clear cache** removes remembered players, manual pause choices, suspensions, and error state. It keeps your priority, preferred syncs, theme, and settings.

## What gets saved

All data lives in XSM's normal Dalamud config file.

| Saved | Not saved (memory only) |
| --- | --- |
| Priority order, preferred syncs, theme, settings | Error messages and retry counters |
| Remembered players and their sync matches | Recent audio activity (60 seconds) |
| Manual pause choices | Profile status |
| Restoration records and unconfirmed results | Syncshell state (always read live) |
| Last-seen-online time per player | |

**Delete stale indexed characters after** (default **30 days**) removes players no sync has reported online for that long. Options: None, 7, 30, 60, 90, 180 days, or 1 year. Time with the game closed counts. Seeing a player nearby does not count as online.

### When saves happen

- Index changes: in the background, at most every 5 seconds.
- Last-seen-online timestamps: in the background, every 10 minutes.
- Restoration records: right away, on the game thread, before the request.
- On clean shutdown: everything is flushed.

A crash can lose up to 10 minutes of last-seen times. Retention is counted in days, so this doesn't matter.

## Performance

- A refresh starts about once per second.
- Work is split across frames with a **2 ms** budget per frame (max 32 steps).
- Reflection lookups are cached per type.
- The character list is grouped once per refresh and reused while drawing. Rows outside the window are skipped.
- Routine saves run on a background thread.

The budget is a target, not a hard limit. One slow native call or a required save can go over it.

## Logs

XSM logs through Dalamud with the `[XivSyncManager]` prefix.

| Level | Used for |
| --- | --- |
| Information | Load, unload, connection changes, actions you take. |
| Warning | Failed requests, integration problems, slow steps. |
| Error | Unexpected refresh failures. |

`[Performance]` warnings appear when an update or save takes **10 ms or more**, at most once per 30 seconds per source. They name the slowest step, step count, pair count, and GC activity.

If Dalamud reports `[HITCH] Long XivSyncManager.SyncCoordinator::Update`, check the `[Performance]` lines around it. **Settings → Diagnostics → Show refresh step timings** shows live timings.

## Data sources per feature

| Feature | Where the data comes from |
| --- | --- |
| Plugin checks | The sync's own `IpcManager` status. Works while the sync is disconnected. |
| VRAM | Lightless: `LastAppliedApproximateEffectiveVRAMBytes`, then `LastAppliedApproximateVRAMBytes`. Snowcloak: applied, then `LastReportedApproximateVRAMBytes`. PlayerSync: applied. |
| Profiles | PlayerSync presence flags, Lightless profile cache, Snowcloak cached profiles. Never starts a download. |
| Profile viewer | The sync's own `OpenProfile(Pair)`. |
| Recent audio | Lightless `GetDisplayRuntimeState` (playing sounds). PlayerSync `LastLoadedSoundSinceRedraw` (loaded, not proof it played). Snowcloak: not available. |
| Connect/disconnect | The sync's native `FullPause` flag, saved through its own server config service. |

VRAM figures are estimates. Overlapping syncs and shared files can be counted twice.

## Source map

| Area | File |
| --- | --- |
| Sync plugin access | [src/Integrations/ReflectionSyncAdapter.cs](src/Integrations/ReflectionSyncAdapter.cs) |
| Syncshells | [src/Integrations/SyncshellIntegration.cs](src/Integrations/SyncshellIntegration.cs) |
| Plugin checks | [src/Integrations/IntegrationDiagnostics.cs](src/Integrations/IntegrationDiagnostics.cs) |
| Profiles | [src/Integrations/ProfileIntegration.cs](src/Integrations/ProfileIntegration.cs) |
| VRAM / audio | [src/Integrations/VramDiagnostics.cs](src/Integrations/VramDiagnostics.cs), [src/Integrations/AudioDiagnostics.cs](src/Integrations/AudioDiagnostics.cs) |
| Core logic | [src/SyncCoordinator.cs](src/SyncCoordinator.cs) and `SyncCoordinator.*.cs` |
| Selection rules | [src/SyncModels.cs](src/SyncModels.cs) |
| Saved settings | [src/Configuration.cs](src/Configuration.cs), [src/ConfigurationSaveQueue.cs](src/ConfigurationSaveQueue.cs) |
| Self-test | [src/SelfTest.cs](src/SelfTest.cs) |
| UI | [src/Windows/](src/Windows/) |

## In-game test checklist

Automated tests can't load the game. These still need a human:

**Pausing and fallback**
- A player on two or all three syncs. Change priority and preferred sync.
- Disconnect the active sync for under and over 5 seconds.
- Fallback setting on and off, then reconnect.
- Lightless pause while PlayerSync stays active. Appearance should stay applied.
- Change a pause in the sync plugin. Check both control levels.
- Unload and reload XSM mid-pause. Interrupted pauses and cycles should restore.

**Media and profiles**
- Animations, sounds, and VFX per player, per sync, and for all pairs. Include mixed states and the other player's restrictions.
- Orange PlayerSync profile when either side is paused.

**Connections**
- Green and red WiFi buttons for each sync. Pending and error tooltips. Maintenance and login failures.

**UI**
- Row heights with audio and Retry rows, all sections open, search, and the Media popup.
- All twelve themes. Other plugins keep their own styling.
- Sections stay open or closed across reloads.

Syncshell checks are in [SYNCSHELLS.md](SYNCSHELLS.md).
