# Features

Short list. How it works: [TECHNICAL.md](TECHNICAL.md).

## Supported syncs

- PlayerSync, Lightless Sync, and Snowcloak, all at once.
- Players are merged only when character name and home world match.

## Sync List

- **Nearby**, **Online**, and **Offline** sections. Nearby and Online split into **Direct pairs & preferred permissions** and **Other players**.
- Shows every pair from connected syncs, not just duplicates.
- Remembers players across logouts, disconnects, and reloads.
- Search by name, world, alias, or UID.
- Section open/closed state is saved.

## Automatic management

- One button: green **On**, red **Off**. Starts Off.
- Keeps one sync active per player and pauses the rest.
- Global priority order with arrows. Default: PlayerSync → Lightless Sync → Snowcloak. [Why?](SYNC-PLUGIN-COMPARISON.md)
- **Preferred sync** per player overrides the global order.
- Switches to a fallback sync after 5 seconds offline.
- **Keep fallback sync until player returns** (on by default).
- **Control level**: **Interface** (respects your changes in sync plugins) or **Orchestrator** (XSM's choice wins).
- Never removes pauses you made in a sync plugin.

## Per-player controls

- **Pause All / Resume** across every sync. Works for offline players too.
- **Media…**: turn synced animations, sounds, and VFX on or off. For all syncs or one.
- **Reload last data** and **Cycle pause** for the active route.
- **Retry** for failed or suspended routes.
- Profile buttons **L**, **S**, **P** open the sync's own profile viewer.

## Whole-account controls

- **Media for all pairs**: media settings for every pair at once.
- WiFi button per sync: click to disconnect or reconnect that sync.
- Plugin-check badge per sync: shows missing or outdated Penumbra, Glamourer, and optional plugins, with links and **Find** buttons. See [INTEGRATION-PLUGINS.md](INTEGRATION-PLUGINS.md).

## Syncshells

- One list of all joined shells from all syncs, with provider filters.
- Pause (with confirmation), media, and profile controls where supported.
- Expand a shell to see members and their controls.
- Details: [SYNCSHELLS.md](SYNCSHELLS.md).

## Statistics

- Estimated VRAM per sync for visible pairs, and a total.
- Recent sound activity (last 60 seconds) with a Media shortcut.

## Safety and recovery

- Saves a restoration record before every pause.
- Retries failed requests: 3 times at 30 seconds, then every 5 minutes.
- Picks up unfinished pauses after a reload or reconnect.
- Pauses stay in place on unload, unless you turn on **Resume all paused syncs when XSM is disabled or updated**.
- Stale players removed after 30 days by default (None, 7 days to 1 year).
- **Clear cache** keeps your priority, preferences, and settings.

## Interface

- `/xsm` or `/syncmanager` opens the window. Add `config` for settings, `selftest` for a health check.
- Twelve themes. RoseQuartz is the default. Styling only affects XSM's window.
- Refresh work is spread across frames to avoid stutter.
- Normal Dalamud logs, with warnings for slow steps.

## Distribution

- Custom Dalamud repository with regular and dev channels.
- Master feed updates go through a reviewed pull request.
