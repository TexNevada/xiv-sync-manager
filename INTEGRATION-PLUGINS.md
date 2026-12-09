# Where to get integration plugins

Penumbra and Glamourer are **required** by every sync. The rest are optional extras.

## How to install one

1. Click the plugin-check badge next to a sync in `/xsm`.
2. Click **Copy repo URL** (skip this for plugins from Dalamud's official repository).
3. Paste it into `/xlsettings` → **Experimental** → **Custom Plugin Repositories**, enable it, and save.
4. Click **Find**, or search for the plugin in `/xlplugins`.

Adding a repository doesn't install anything. You still pick what to install.

XSM only lists a plugin when that sync has code for it. Links last checked **2026-10-08**.

| Integration | Project / documentation | Installation repository |
| --- | --- | --- |
| Penumbra (required) | [xivdev/Penumbra](https://github.com/xivdev/Penumbra) | [Sea of Stars][sea] |
| Glamourer (required) | [Ottermandias/Glamourer](https://github.com/Ottermandias/Glamourer) | [Sea of Stars][sea] |
| Simple Heels | [Caraxi/SimpleHeels](https://github.com/Caraxi/SimpleHeels) | [Sea of Stars][sea] |
| Customize+ | [Aether-Tools/CustomizePlus](https://github.com/Aether-Tools/CustomizePlus) | [Sea of Stars][sea] |
| Honorific | [Caraxi/Honorific](https://github.com/Caraxi/Honorific) | Dalamud official repository; no custom URL needed |
| Moodles | [kawaii/Moodles](https://github.com/kawaii/Moodles) | [Sea of Stars][sea] |
| Pet Nicknames | [Glyceri/FFXIVPetRenamer](https://github.com/Glyceri/FFXIVPetRenamer) | Dalamud official repository; no custom URL needed |
| Brio | [Etheirys/Brio](https://github.com/Etheirys/Brio) | [Sea of Stars][sea] |
| Pulsar | [Drovolon/Pulsar](https://github.com/Drovolon/Pulsar), [user guide](https://pulsar.drovolon.org/) | [Pulsar feed](https://raw.githubusercontent.com/Drovolon/Pulsar/repo/repo.json) |
| LivePose (Simple Heels) | [Caraxi/SimpleHeels](https://github.com/Caraxi/SimpleHeels) | [Sea of Stars][sea]; LivePose is a Simple Heels feature, not a separate install |
| Lifestream | [NightmareXIV/Lifestream](https://github.com/NightmareXIV/Lifestream) | [NightmareXIV feed](https://github.com/NightmareXIV/MyDalamudPlugins/raw/main/pluginmaster.json) |
| Stagehand | [universalconquistador/Stagehand](https://github.com/universalconquistador/Stagehand) | [Stagehand feed](https://github.com/universalconquistador/Stagehand/releases/latest/download/repo.json) |
| Intoner | [Abelfreyja/Intoner](https://github.com/Abelfreyja/Intoner) | [Intoner feed](https://raw.githubusercontent.com/Abelfreyja/Intoner/repo/repo.json) |
| Loci | [CordeliaMist/Loci](https://github.com/CordeliaMist/Loci) | [Loci feed](https://raw.githubusercontent.com/CordeliaMist/Loci/main/repo.json) |

[sea]: https://raw.githubusercontent.com/Ottermandias/SeaOfStars/main/repo.json

[Sea of Stars](https://github.com/Ottermandias/SeaOfStars) is one feed that covers Penumbra, Glamourer, Customize+, Simple Heels, Brio, and Moodles. Add it once.

Notes:

- **Moodles / Loci (PlayerSync):** use only one. Their data isn't converted between each other.
- **Pulsar and Intoner (Lightless only):** share music playback and object layouts. Not needed for normal appearance sync.
- **Ktisis (Snowcloak 6.x):** Snowcloak now reads Ktisis posing state. XSM doesn't show it in the plugin check yet.

How the syncs compare: [SYNC-PLUGIN-COMPARISON.md](SYNC-PLUGIN-COMPARISON.md). The links in code live in [IntegrationDiagnostics.cs](src/Integrations/IntegrationDiagnostics.cs). Update both together.
