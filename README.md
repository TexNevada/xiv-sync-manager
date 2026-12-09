# XIV Sync Manager

**Using more than one sync plugin? XIV Sync Manager (XSM) stops the same player from syncing through all of them at once.**

If a player shows up in PlayerSync, Lightless Sync, and Snowcloak, XSM keeps one sync active and pauses that player in the others. You pick the order. You can also pick a different sync for one player. If your chosen sync disconnects, XSM can switch to the next one.

It's free and open source. It sends no data or usage information anywhere. Your settings stay on your computer.

**Yes, this project is made with AI.** If that isn't for you, that's fine. Every change gets a human review before it reaches the `master` branch. See the [AI Declaration](AI-DECLARATION.md).

[Get XIV Sync Manager](https://github.com/TexNevada/xiv-sync-manager) · [Join the Discord](https://discord.gg/EM2Eth5rd8) · [Share feedback](https://github.com/TexNevada/xiv-sync-manager/issues)

> **Alpha:** features are still being tested in game. Feedback is welcome.

## Install

1. In game, open `/xlsettings` → **Experimental** → **Custom Plugin Repositories**.
2. Add **one** of these URLs and save:

   | Channel | URL |
   | --- | --- |
   | Regular (`master`) | `https://raw.githubusercontent.com/TexNevada/xiv-sync-manager/master/xivsyncmanager.json` |
   | Development (`dev`) | `https://raw.githubusercontent.com/TexNevada/xiv-sync-manager/dev/xivsyncmanager.json` |

3. Open `/xlplugins` and search for **XIV Sync Manager**. The dev build is labelled **[Dev]**.

Use only one channel. Both install the same plugin and share settings. If you switch to a channel with the same or a lower version, Dalamud may ask you to reinstall.

## Quick start

1. Open `/xsm` (or `/syncmanager`).
2. Use the arrows to set your sync order. The default is **PlayerSync → Lightless Sync → Snowcloak**. [Why this order?](SYNC-PLUGIN-COMPARISON.md)
3. Try **Pause All** and **Resume** on one player to check it works.
4. Turn on **Sync management** (the button turns green). It starts **Off**.

`/xsm config` opens settings. `/xsm selftest` runs a read-only health check and prints the result in chat.

## What you get

| Tab | What it shows |
| --- | --- |
| **Sync List** | Your pairs in **Nearby**, **Online**, and **Offline** sections. Players on more than one sync are merged into one row. |
| **Syncshells** | Every shell you joined, from all loaded syncs. Pause, media, and profile controls where the sync supports them. |
| **Statistics** | Estimated VRAM per sync and recent sound activity. |
| **Settings** | Sync order, theme, behaviour, cleanup, and diagnostics. |

Per player you can:

- **Pause All / Resume** the player on every sync.
- Choose a **Preferred sync** for that player.
- Turn synced **Animations**, **Sounds**, and **VFX** on or off (**Media…**).
- Open their profile in the original sync plugin (**L**, **S**, **P** buttons).
- **Reload last data** or **Cycle pause** if their appearance looks wrong.

The full list is in [FEATURES.md](FEATURES.md).

## How it works in one minute

- XSM uses each sync plugin's **own** code that is already loaded in the game. It never talks to a sync server itself. It never reads your login tokens.
- A player is only merged across syncs when XSM sees the **same character name and home world**. Names or UIDs alone are never enough.
- XSM pauses the extra routes. Snowcloak gets a local hold. Lightless and PlayerSync get a normal pair pause.
- Lightless and PlayerSync pauses work **both ways**. If the other player prefers a different sync, you might end up with no shared route. Agree on one sync with friends who also use XSM.
- XSM never removes a pause you made yourself in a sync plugin.

More detail: [TECHNICAL.md](TECHNICAL.md).

## Documentation

| File | For | Contents |
| --- | --- | --- |
| [FEATURES.md](FEATURES.md) | Everyone | Short feature list. |
| [SYNC-PLUGIN-COMPARISON.md](SYNC-PLUGIN-COMPARISON.md) | Players | How the three syncs differ, and why the default order is what it is. |
| [INTEGRATION-PLUGINS.md](INTEGRATION-PLUGINS.md) | Players | Where to get Penumbra, Glamourer, and the optional plugins. |
| [SYNCSHELLS.md](SYNCSHELLS.md) | Developers, testers | What each sync supports for syncshells, plus a test checklist. |
| [TECHNICAL.md](TECHNICAL.md) | Developers, IT ops | How pausing, recovery, retries, saving, logging, and performance work. In-game test checklist. |
| [RELEASING.md](RELEASING.md) | Maintainers | Build, release channels, and CI workflows. |
| [AGENTS.md](AGENTS.md) | AI agents | Branch rules for this repository. |

## Build from source

You need the .NET 10 SDK and Dalamud API 15 dev files (from XIVLauncher, or set `DALAMUD_HOME`).

```sh
dotnet build XivSyncManager.slnx -c Release
```

The plugin lands in `src/bin/x64/Release/`. See [RELEASING.md](RELEASING.md) for loading a dev build and running the tests.

## License

[GNU AGPL v3](LICENSE.md). Any submission to Dalamud's official repository must follow its [AI usage policy](https://dalamud.dev/plugin-publishing/ai-policy).
