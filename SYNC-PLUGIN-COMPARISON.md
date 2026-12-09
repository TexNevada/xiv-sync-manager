# Sync plugin comparison

Last reviewed: **2026-12-09**, against PlayerSync 1.15.6.6, Lightless Sync 3.3.3.0, and Snowcloak 6.0.1.1 source.

## TL;DR

- The default order is **PlayerSync → Lightless Sync → Snowcloak**.
- It's a sensible starting point, not a speed or reliability ranking. Nobody has measured crash rates or frame times.
- You can change the order any time, or set a preferred sync per player.

| Pick first if you… | Sync |
| --- | --- |
| Want working profiles and good crash guards | PlayerSync |
| Want the most loading and optimisation controls, or Pulsar / LivePose / Intoner | Lightless Sync |
| Spend a lot of time in packed venues | Snowcloak |

## Your choice is kept

- Priority arrows in `/xsm` change the global order.
- **Preferred sync** on a player overrides it for that player.
- Both survive logouts, reloads, cache clears, and updates.
- An XSM update never resets your saved order. New syncs are added at the end.

Priority only matters when **Sync management** is on (it starts off). It only picks between routes for players on more than one sync. It doesn't touch players who use only one sync.

## Why this order

### 1. PlayerSync

- **Profiles:** PlayerSync hides a profile if either side pauses the pair. XSM pauses unused routes, so keeping PlayerSync active keeps its profiles visible.
- **Crash guards:** checks for known broken animation, VFX, and missing-expansion files (on by default). Animation bind guard and skeleton mapping fix.
- **Textures:** server-compressed textures by default. You can ask for originals globally or per player.
- **Tip:** auto-pausing heavy players is **off** by default. Turn it on if your PC struggles.

### 2. Lightless Sync

- Most controls for loading: download priority for direct pairs, a pair limiter (on by default), separate processing workers.
- Optional local texture optimisation and model simplification. Most are **off** by default and cost some CPU.
- Only sync with **Pulsar**, **LivePose**, and **Intoner** support.
- Skeleton guards and optional animation validation.

### 3. Snowcloak

- **Crowd budgets:** limits total visible members, VRAM, and triangles in big crowds. On by default.
- Per-player limits are **on** by default (500 MiB VRAM, 400k triangles).
- Local texture shrinking, allow/block lists, and panic mode.
- New in 6.x: a queue that applies at most 2 appearances per frame, to smooth out loading spikes.
- XSM pauses Snowcloak with a **local hold**. That only affects your side, not the other player.

Third place reflects the profile and feature trade-offs. It's not evidence that Snowcloak is slower.

## Side by side

All three use Penumbra and Glamourer. "Not found" means it wasn't found in source, not that it can't exist.

| Area | PlayerSync | Lightless Sync | Snowcloak |
| --- | --- | --- | --- |
| Animation crash guards | Bind guard, skeleton fix | Skeleton guards, optional repair | Not found |
| Broken-file filter | Yes, on by default | Optional, off by default | Integrity checks only |
| Texture memory | Server-compressed (default) | Optional local + server-optimised | Optional local shrink |
| Heavy players | Optional auto-pause (off) | Optional auto-pause (off) | Auto-block (on) |
| Crowd budget | Not found | Not found | Yes (on) |
| Parallel downloads | 1-30, default 15 | 1-64 | 1-10, default 10 |
| Apply limit | 1-20, default **10** | Limiter on by default | 2 per frame, plus 0-4 decompression workers |
| Profiles when route paused | Hidden | Shown (normal rules) | Shown (local hold) |
| Nearby discovery | ZoneSync | Lightfinder | Frostbrand |

More parallel downloads isn't always smoother. It can push CPU, disk, and frame time harder.

## Optional plugins each sync supports

**Yes** means the sync has code for it. You still need the plugin installed. Links: [INTEGRATION-PLUGINS.md](INTEGRATION-PLUGINS.md).

| Plugin | What it adds | PlayerSync | Lightless | Snowcloak |
| --- | --- | --- | --- | --- |
| Customize+ | Body scaling | Yes | Yes | Yes |
| Simple Heels | Height offsets | Yes | Yes | Yes |
| Honorific | Custom titles | Yes | Yes | Yes |
| Pet Nicknames | Pet names | Yes | Yes | Yes |
| Brio | GPose actors and poses | Yes | Yes | Yes |
| Moodles | Status effects | Yes (or Loci) | Yes | Yes |
| Loci | Status effects | Yes (or Moodles) | — | — |
| Lifestream | Travel shortcuts | Yes | Yes | — |
| Stagehand | Shared scene objects | Yes | — | — |
| Pulsar | Shared music playback | — | Yes | — |
| LivePose | Live poses (part of Simple Heels) | — | Yes | — |
| Intoner | Shared object layouts | — | Yes | — |
| Ktisis | Posing state | — | — | Yes (new in 6.x) |

XSM's plugin-check badge doesn't list Ktisis yet. Snowcloak doesn't expose it the same way as the others.

Snowcloak also has a public API that other plugins can use. That's separate from this list.

### Moodles or Loci on PlayerSync

PlayerSync supports both but wants **only one** enabled. Its own settings row says **Moodles**, **Loci**, or **Moodles / Loci** depending on what it finds. XSM always shows **Moodles / Loci** and tells you which one is ready. Data is not converted between them, so use the same one as your friends.

## Things to know

- **Guards still run on paused routes.** PlayerSync and Lightless guards are active as long as the plugin is loaded.
- **Fallback can get around a safety block.** If Snowcloak blocks a heavy player, XSM may load them through another sync with different limits. Use similar limits in every sync.
- **Two-way pauses need agreement.** Lightless and PlayerSync pauses stop sync both ways. If you and a friend prefer different syncs, you may end up with no shared route.

## Sources

- PlayerSync: [client source](https://github.com/universalconquistador/MareSynchronosClient), [performance config](https://github.com/universalconquistador/MareSynchronosClient/blob/main/PlayerSync/MareConfiguration/Configurations/PlayerPerformanceConfig.cs), [main config](https://github.com/universalconquistador/MareSynchronosClient/blob/main/PlayerSync/MareConfiguration/Configurations/MareConfig.cs), [integrations](https://github.com/universalconquistador/MareSynchronosClient/blob/main/PlayerSync/Interop/Ipc/IpcManager.cs), [bind guard](https://github.com/universalconquistador/MareSynchronosClient/blob/main/PlayerSync/Interop/AnimationBindGuard.cs), [file validation](https://github.com/universalconquistador/MareSynchronosClient/blob/main/PlayerSync.Validation/FileValidation.cs), [docs](https://docs.playersync.io/docs/features?open=performance-auto-pausing).
- Lightless Sync: [client source](https://git.lightless-sync.org/Lightless-Sync/LightlessClient), [design doc](https://git.lightless-sync.org/Lightless-Sync/LightlessClient/src/branch/master/DESIGN.md), [integrations](https://git.lightless-sync.org/Lightless-Sync/LightlessClient/src/branch/master/LightlessSync/Interop/Ipc/IpcManager.cs), [performance config](https://git.lightless-sync.org/Lightless-Sync/LightlessClient/src/branch/master/LightlessSync/LightlessConfiguration/Configurations/PlayerPerformanceConfig.cs), [skeleton guards](https://git.lightless-sync.org/Lightless-Sync/LightlessClient/src/branch/master/LightlessSync/Services/Animation/SkeletonMappingGuardService.cs).
- Snowcloak: [client source](https://github.com/Eauldane/SnowcloakClient), [performance config](https://github.com/Eauldane/SnowcloakClient/blob/main/Snowcloak/Configuration/Configurations/PlayerPerformanceConfig.cs), [crowd controller](https://github.com/Eauldane/SnowcloakClient/blob/main/Snowcloak/Services/Performance/CrowdPriorityController.cs), [admission queue](https://github.com/Eauldane/SnowcloakClient/blob/main/Snowcloak/Services/Performance/ApplicationAdmissionController.cs), [integrations](https://github.com/Eauldane/SnowcloakClient/blob/main/Snowcloak/Interop/Ipc/IpcManager.cs), [docs](https://docs.snowcloak-sync.com/snowcloak-user-guide/settings-and-safety/).
- This repo: [Configuration.cs](src/Configuration.cs), [SyncModels.cs](src/SyncModels.cs), [ReflectionSyncAdapter.cs](src/Integrations/ReflectionSyncAdapter.cs).
