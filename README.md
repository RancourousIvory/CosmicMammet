# Cosmic Mammet

> [!NOTE]
> **AI disclosure:** This plugin was created with the use of AI (Anthropic's Claude).

A Dalamud plugin (API 15) that takes a character from their first Cosmic Exploration visit to every cosmic tool finished and every Cosmic achievement earned. It tracks your tools, research, class scores and gold stars on all four planets, and works out the best next step for each class.

It's read-only. It never starts, plays or turns in a mission, and never sends anything to the server.

## Commands

- `/cosmic`: open the window.
- `/cosmic widget`: show or hide the widget.

## What's different about it

These plugins already cover parts of Cosmic Exploration:

| Plugin | What it does |
| --- | --- |
| Ice's Cosmic Exploration (ICE) and its forks, such as Perigee | automate missions and the tool grind |
| CosmicCraft | crafting macros, one craft at a time |
| Reliquary | tracks relics of every kind, and can hand the Cosmic ones to ICE |
| Provenance | has an automated Cosmic Exploration module |

Cosmic Mammet plays nothing for you. It covers the whole path, achievements included: what's left, what to do next and why, with data generated from the game's own tables and checks that compare it with the game.

## Window tabs

- **Next:** what to do, best first: unlock quests, things open right now, tools ready to upgrade, the tool to work on, gold stars, class score, tool mastery, then credits that are nearly full and the first thing worth buying.
- **Classes:** all 11 classes with tool stage, estimated missions to the end of the tier, mission class, score and best next step. Hover the tool for its research, the estimate for the missions behind it, or the next step for alternatives.
- **Missions:** all 1,699 missions, filtered by class, planet, name or missing gold star, with what each needs and when it's offered.
- **Windows:** upcoming time and weather missions you have no gold star for.
- **Achievements:** all 104, with progress and rewards.
- **Credits:** your Cosmocredits and planet credits, and what to spend them on (see below).
- **Settings** and **Checks** (see below).

The widget shows the top recommendations while you're on a planet.

## How it plans

- **Finish one class at a time.** The first class to finish a tier speeds up that tier's research by 50% for the others, the third by 100% and the fifth by 150%. So it works on the lowest unfinished tier and picks the class furthest through it.
- **Between equals.** All crafters use the same missions for the same research, so on a fresh character they tie. Then it takes crafters before gatherers (gatherer tools are slower to upgrade), the class you're on, your highest level class, and finally the game's class order, and says which of these decided. To choose yourself, set **Work on this class first** in Settings.
- **Research per minute.** For each stage it takes the mission that gives the most research the tool can still use. Research over the cap counts for nothing, and a missing gold star is a small bonus.
- **Estimates** assume gold ratings and only use missions that are always on offer. Minutes start as a rough figure and are replaced by your own times once you've run a mission.
- **Class score** isn't in the game's tables, so it's measured from your own runs.
- **Right now:** Red Alerts and mech ops are read live on the planet you're on. Time and weather windows are worked out for every planet.

## What it suggests buying

The Credits tab lists what to spend on, in this order:

1. **Outfits** from the Cosmocredit vendor that you don't have yet, a set at a time.
2. **Collectables** from the same vendor that you haven't unlocked: mounts first, then emotes, facewear, orchestrion rolls, framer's kits and Triple Triad cards.
3. **Cosmic Fortunes** with each planet's credits, while a fortune achievement is left. Each draw costs 1,000.
4. **Crafting and gathering materia** with the Cosmocredits that are left over.

Things a quest still locks come after the open ones, with the quest named. Furnishings, dyes and crafting materials aren't suggested. A credit that reaches 90% of its cap gets a warning on the Next tab.

## What it reads

| What | Where it comes from | When it's available |
| --- | --- | --- |
| Quests, class levels | QuestManager, Dalamud `IPlayerState` | always |
| Tool stages, research, class scores, finished and gold missions | `WKSManager` and its research module | on a planet; remembered per character |
| Red Alerts, mech ops | `WKSManager`, `AgentWKSAnnounce`, `WKSMechaEventModule` | on a planet |
| Achievements | Dalamud `IUnlockState` | after you open the Achievements window once; remembered per character |
| Credits, and vendor items you have | the Currency tab, bags, armoury chest, saddlebags, glamour dresser, Dalamud `IUnlockState` | always; saddlebags and dresser once opened, and remembered per character |
| Fortune and tool mastery counts | the Achievements window | when you click the achievement there; remembered per character |

It reads once a second on a planet, and otherwise when your class, level, zone or quests change, every 30 seconds with the window open, and every 10 minutes as a fallback.

## Checks

The Checks tab compares Cosmic Mammet with the game and says match, mismatch or not checked for each:

- the data file against the running game's missions and achievements
- research needed and caps for every unfinished tool, against the game's own numbers
- class scores, against the Cosmic Class Tracker
- gold stars and mission types, against the Stellar Missions window
- earned achievements and their counters, against the Achievements window
- open planets, against the game

If something doesn't match, click **Copy diagnostics** and paste it into an [issue](https://github.com/RancourousIvory/CosmicMammet/issues/new). It doesn't include your character's name or world.

## Language support

English game clients only, for now. Want another language? [Open an issue](https://github.com/RancourousIvory/CosmicMammet/issues/new) and say which one you play in.

## Install

Cosmic Mammet isn't in the official Dalamud plugin list. Add the Mammet Plugins custom repository instead, which lists all of my plugins:

1. In game, type `/xlsettings` and open the **Experimental** tab.
2. Under **Custom Plugin Repositories**, paste this URL into an empty row, click **+**, tick **Enabled**, and **Save**:
   ```
   https://raw.githubusercontent.com/RancourousIvory/MammetPlugins/main/repo.json
   ```
3. Type `/xlplugins`, search for **Cosmic Mammet** and install it. Updates arrive through the plugin installer like any other plugin.

Custom repositories aren't reviewed by the Dalamud team. Only add repositories you trust.

## Building from source

1. Build: `dotnet build CosmicMammet/CosmicMammet.csproj -c Release` from the root of your clone (needs the .NET 10 SDK and XIVLauncher installed).
2. In game: `/xlsettings` → **Experimental** → **Dev Plugin Locations** → add
   the full path to `CosmicMammet\bin\Release\CosmicMammet.dll` in your clone → Save.
3. `/xlplugins` → **Dev Tools** → **Installed Dev Plugins** → enable **Cosmic Mammet**.

## Updating the data after a patch

Everything about missions, tools, quests and achievements is in `CosmicMammet/Data/cosmic-data.json`, generated from the installed game. After a patch, from `tools/DataGen`:

1. `dotnet run -- generate` rewrites the file. It has one entry per line, so `git diff` shows what the patch changed.
2. `dotnet run -- check` compares the file with the raw tables, independently of the code that wrote it: every mission, score, reward total, tool item, research total, quest and achievement.
3. Run the tests.

Add the path to the game's `sqpack` folder at the end of the first two if the game isn't in the default place.

## Tests

`dotnet test` in `tests/CosmicMammet.Tests`. It covers the planner, the achievement progress, the time and weather windows and the window comparison on made-up characters, and needs neither the game nor Dalamud. The release workflow runs it before building.

## Releasing

First add a `## <version>` section to [CHANGELOG.md](CHANGELOG.md) saying what changed for players. They see it in Dalamud's plugin installer, and a release without one fails.

Push a version tag such as `v0.1.0.0`. The Release workflow tests and builds the plugin with that version, attaches `latest.zip` to a GitHub release, and updates `repo.json` on `main`. [MammetPlugins](https://github.com/RancourousIvory/MammetPlugins) picks it up from there.

## Sources

- The game's own tables: missions, time and weather limits, research, tool stages, tiers, quests, achievements, credit caps and the credit vendors.
- [Console Games Wiki](https://ffxiv.consolegameswiki.com/wiki/Cosmic_Exploration): what the tables don't say, namely the levels each mission class opens at, the silver and gold multipliers, the size of the tier bonus, and the 1,000-credit price of a Cosmic Fortunes draw.
- [FFXIVClientStructs](https://github.com/aers/FFXIVClientStructs): where the live progress is.

## License

Cosmic Mammet is licensed under the [GNU Affero General Public License v3.0](LICENSE).
