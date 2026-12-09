# Syncshells

How the **Syncshells** tab works with each sync, and what to test in game.

XSM only uses each sync plugin's own shell data and buttons. It never talks to a sync server directly and never keeps its own copy of shell membership.

## What each sync supports

| | Lightless Sync | Snowcloak | PlayerSync |
| --- | --- | --- | --- |
| List joined shells (even empty ones) | Yes | Yes | Yes |
| Pause / Resume with nobody nearby | Yes | Yes | Yes, with extra steps (below) |
| Sound / VFX / Animations | Yes | Yes (shell owner rules can win) | Yes |
| Open shell profile | Yes | **No** (Snowcloak has no shell profile) | Yes |
| Member list | Yes | Yes | Yes |

Every write keeps all other permission bits as they are. XSM waits until the sync plugin reports the new state before it shows the change as done.

### Source checked

| Sync | Versions |
| --- | --- |
| Lightless Sync | [3.3.0.0](https://git.lightless-sync.org/Lightless-Sync/LightlessClient/src/tag/3.3.0.0/LightlessSync), [3.3.3.0](https://git.lightless-sync.org/Lightless-Sync/LightlessClient/src/tag/3.3.3.0/LightlessSync) |
| Snowcloak | [4.2.4.0](https://github.com/Eauldane/SnowcloakClient/tree/4.2.4.0/Snowcloak), [5.2.2.1](https://github.com/Eauldane/SnowcloakClient/tree/c6a9f58177c4a4d2c45a78a2eddba3adccede406/Snowcloak), [6.0.1.1](https://github.com/Eauldane/SnowcloakClient/tree/6.0.1.1/Snowcloak) |
| PlayerSync | [1.15.5.7](https://github.com/universalconquistador/MareSynchronosClient/tree/26c483bd71bb5278a476a87dae97d94f07b04853/PlayerSync), [1.15.6.3](https://github.com/universalconquistador/MareSynchronosClient/tree/69a48d2af5cc36c4eae78dbac370c4c10216d918/PlayerSync), [1.15.6.6](https://github.com/universalconquistador/MareSynchronosClient/tree/d8a6a330707fe3b89bee299460158fb4b9eae767/PlayerSync) |

This is a source check, not an in-game test.

## Per sync details

**Lightless Sync**
- Shells: `PairManager.GetCollectionView().GroupsByGid`.
- Pause and media: `GroupChangeIndividualPermissionState`, the same call as Lightless's own folder menu.
- Profile: `GroupProfileOpenStandaloneMessage`.

**Snowcloak**
- Shells: `PairManager.Groups`.
- Pause and media: flips the flag, then calls `GroupChangeIndividualPermissionState`. Same as Snowcloak's `GroupPanel`.
- No shell profile. The button shows `N/A`.

**PlayerSync**
- Shells: `PairManager.Groups`.
- Pause: PlayerSync's own menu also sets the pause reason `PauseSyncshell` for every non-sticky member. XSM does the same so behaviour matches. It saves its own restoration records first, so its own pauses can still be undone.
- If the member list is missing or anything looks changed, the pause is **blocked**, not sent half-done.
- Profile: `OpenSyncshellProfilePanel`. The window title uses the shell alias. Close an open profile before opening another shell with the same name.

PlayerSync and older Snowcloak builds read the current shell settings from the server (`GroupsGetAll`) when you click. If the connection changes during the click, the action stops.

## Member rows

- Expanding a shell shows its native member list, including offline members.
- Each row acts on the matching pair by UID, never by name.
- Members without a current route are shown but greyed out.
- Pause/Resume uses the same safe restoration as the Sync List.
- Media shows your own settings per member: amber = Off, green = On.
- **Reload last data** reapplies cached data. It doesn't download fresh data.
- **Cycle pause** pauses, waits for confirmation, then resumes. If XSM reloads in between, it restores the pause instead of starting over.

Shell setting changes and button clicks are never retried automatically.

## In-game checklist

**Layout**
- [ ] Rows fit at default window size and with long shell names.
- [ ] Pause shows pause/play icons. Unsupported shows `N/A`.
- [ ] Amber Off and green On in every theme, including PaperAndInk.

**Lists**
- [ ] Shells match each sync's own menu, including empty and same-named shells.
- [ ] Provider filter buttons hide only that sync's rows.
- [ ] Expanded member lists match the native list, with everyone offline too.

**Pause**
- [ ] Clicking **Pause** opens a confirmation. **Cancel** changes nothing.
- [ ] Pause and resume with nobody nearby and everyone offline. Check the sync's own menu.
- [ ] PlayerSync: non-sticky members get the shell pause reason. XSM's own pauses still restore.
- [ ] Repeat with Sync management Off.

**Media and profiles**
- [ ] Change one media setting. The other two and unrelated pair permissions stay the same.
- [ ] Change it back in the sync plugin. XSM updates.
- [ ] Open each supported profile, including two same-named shells. Snowcloak shows `N/A` with a tooltip.

**Recovery**
- [ ] Disconnect or unload one sync. The others keep working. Nothing replays on reconnect.
- [ ] Reload XSM mid-cycle. The pause restores and the cycle doesn't restart.
- [ ] A slow request blocks conflicting actions and isn't sent twice.
