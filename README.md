# ValheimFlood (`v1.2.0`) — Viking Flood: Build-a-Raft, Drakkar Ship Wars & Ragnarok Armada

**ValheimFlood** brings three high-energy Viking naval party modes — **Flood** (*build a makeshift raft from timber, corewood, darkwood, stone, and black marble across 6 Sky Basins, survive the rising tide, and shatter rival rafts into serpent-infested waters*), **Drakkar Ship Wars** (*crewed wooden warships trading broadside siege catapults, harpoon winches, powder keg sabotage, and boarding skirmishes on the open ocean*), and **Ragnarok Armada** (*5-wave co-op flagship horde survival against Serpents, Draugr rafters, Bonemaw, Gjall, and Fallen Valkyries*) — into **Valheim 1.0**.

Built for Steam PC friend groups (`1–16` players, listen-server and headless dedicated-server compatible) with **full suite coexistence** alongside `ValheimPropHunt`, `ValheimTTT`, and `ValheimPartyHub` inside the same r2modman / Gale profile.

---

## Highlights & Game Modes

| Mode | Players | Core Gameplay Loop |
| --- | --- | --- |
| **Classic Flood** (`ClassicFlood`) | `2–16` (FFA) | `90s` Build on dry-dock cradles -> `15s` Flood Rise -> `180s` Naval Fight. **0 direct player weapon damage** — weapons damage enemy raft pieces only. Last Viking afloat wins. |
| **Team Flood** (`TeamFlood`) | `2–16` (`2–4` Teams) | Shared dry-dock build bay & pooled **Team Gold Treasury** (`70%` team chest / `30%` personal allowance). Coordinate pontoons, walls, Dvergr Ward Bubbles, and Auto-Ballista Turrets. |
| **Drakkar Ship Wars** (`DrakkarWars`) | `2–16` (Red Ravens vs. Blue Wolves) | Live deep-ocean battle on Ashlands **Drakkars** (`VikingShip_Ashlands`) or agile **Karves** (`Karve`) with deck-mounted kinematic **Catapults** (`BombSiege`), **4-zone ship damage** (Hull, 2 Mast Stages, Rudder, below-deck **Powder Keg** `-40%` Hull sabotage), `SpearChitin` harpoon winches, and **`[P]` Deck Plank Repair**. |
| **Practice Dockyard** (`PracticeDockyard`) | `1+` (Solo / Co-op) | Test raft buoyancy, starter blueprints, and combat solo or with friends against **1–3 AI 2.0 Rival Rafts** or **3-Role AI Drakkar Crews** with full `VisEquipment` Viking avatars. |
| **Ragnarok Armada** (`RagnarokArmada`) | `1–16` (Co-op Naval Horde) | Crew a shared Ashlands **Drakkar** or **Karve** flagship (`3` auto-reloading broadside catapults, `[N]` Haldor naval shop, `[P]` Deck Plank Repair, friendly AI Bosun/Gunner) through **5 escalating mythic waves** culminating in a `BonemawSerpent` + `FallenValkyrie` + `Leviathan` finale! |

---

## Seamless Coastal Ocean, Open-World Coast & Survival-Safe Integration

- **Real Coastal Ocean Harbors (Default)**: Built harbors (`MeadhallBasin`, `DvergrAtoll`, `AshlandsCaldera`, `DeepNorthIceFjord`, `SunkenSwampCrypts`, and `PlainsFulingLagoon`) scout scenic Valheim coastal coves with `Y=32.2m` dry-dock slipways set over real `Y=30m` Valheim `WaterVolume` Gerstner waves, smooth slipway launches, Viking pier banners, and a dry-land **Shoreline Campfire Spectator Overlook** (legacy `SkyBasinFallback` remains available via `BasinPlacementMode`).
- **Open-World Coast & Scenic Naval Fjords**: Launch immediately with 1-click **`Play Right Here (Nearby Coast)`** (`/flood here` / `OpenWorldCoast`) inside **`[F7]`** backed by a live `2.0s`-cached biome & nearest-coast readiness badge, plus scenic fjord and archipelago arenas for `DrakkarWars` and 5-wave co-op `RagnarokArmada`.
- **100% Survival-Safe World Sandbox**: Automatic vanilla `RandEventSystem` raid suppression, zero death pins, skill drain, or tombstones, crash-safe inventory, food, and status-effect restoration, and full protection for tamed survival pets alongside vanilla shoreline ships and carts.
- **Grounded & Naval Bot AI 3.0**: `ObjectDB`-validated `VisEquipment` AI Jarls and 3-role Drakkar/Armada crew featuring dual-layer deck/raft snapping, 3-ray whisker obstacle steering, and ocean swim/re-board recovery.

---

## What's New in `v1.2.0`

- **6 Built-In Sky Basins (`+3` New Biome Arenas)**: Added **`DeepNorthIceFjord`**, **`SunkenSwampCrypts`**, and **`PlainsFulingLagoon`** alongside `MeadhallBasin`, `DvergrAtoll`, and `AshlandsCaldera`, with Valheim 1.0 case-sensitive `Piece_grausten_*` & `woodwall` prefab alias hardening.
- **`RagnarokArmada` 5-Wave Co-op Naval Survival**: New co-op flagship mode with wave progression, active hazard HUD pills (`SQUALL` / `MAELSTROM` / `LEVIATHAN`), friendly AI crew, zero-leak `vf_armada_enemy` ZDO cleanup, and PartyHub `"Kraken Slayer"` / `"Master Shipwright"` accolades.
- **Procedural `4x-SSAA` `FloodIconAtlas` & Signature Naval Animations**: Crisp single-atlas IMGUI icons across `[N]` Haldor Shop, `[F7]` Host Menu, and HUD panels (`GUIManager.IsHeadless()`-gated, zero-GC `GUI.DrawTextureWithTexCoords`), broadside `Catapult.RPC_Shoot` carriage recoil + hull heel roll, kneeling `[P]` Plank Repair hammer swings, raft-sink shudder + dunked `"stagger"` flails, and fixed Valheim 1.0 `VikingVisualCloneFactory` Animator parameters.
- **140+ Automated Unit, Fuzz & `Mono.Cecil 0.11.6` Tests**: Seeded `RaftStructuralGraph` / `RaftTargetSelector` property fuzzing, `FloodEconomyEngine` invariants, 6-basin validation, `RagnarokArmadaDirector` wave progression, malformed `ZPackage` decode fuzzing, and static Valheim 1.0 CIL audits.

## What's New in `v1.1.2`

- **Headless Dedicated Server ZDO Pinning & Reference Position**: Keeps Sky Basin, Drakkar, raft, catapult, powder keg, and Leviathan ephemeral ZDOs protected from `ZNetScene.RemoveObjects` culling on headless dedicated servers and resets server reference position cleanly on stop/shutdown.
- **Sky-Basin Leviathan Stabilization**: Pins surfacing Leviathans to the Sky Basin waterline while surfaced and restores dive speeds only when diving begins.
- **Tactical Radar Shader & UV Lock**: Clears Valheim's `_FogTex` minimap material and locks full-frame `uvRect` during active matches (including `Minimap.CenterMap` postfix) with full restoration on match end.
- **Drakkar Multiplayer Hardening**: Eliminates double-ticked/Lobby Maelstrom & Winch updates, adds `VF_HarpoonWinchReq` for remote client Abyssal Harpoon ship-to-ship winching, syncs winch tether visuals + deterministic Drakkar wind (`90°`, `0.65`) + owner-side Maelstrom/Winch physics forces across peers, and restores pre-PartyHub balance snapshots on `/flood stop` or `[F7] Stop`.

## What's New in `v1.1.1`

- **1440p/4K Resolution-Aware UI Scaling**: New `[UI] UiScale` BepInEx setting (`0.75–2.0`, default `1.0`) scales the HUD overlay, `[N]` Haldor Shop, and `[F7]` Host Control Panel crisply across 1080p, 1440p, and 4K displays.
- **Hotbar-Safe HUD Layout & Shop Clarity**: Shifted top-left Raft Buoyancy and Drakkar Fleet panels below Valheim's `1–8` hotbar (`y = 108`), renamed Starter Raft replace to **`REPLACE (100% Refund)`**, added functional descriptions for `piece_shieldgenerator` and `piece_turret`, and guarded Capture Nearby Harbor on remote clients (`Host / Server only`).
- **PartyHub Polish & Non-Leaking Twists**: Added friendly PartyHub arena aliases (`MeadowsBay`, `BlackForestFjord`, `Ashlands`/`Caldera`/`OceanArena`), `Karve`/`Drakkar` leg selection, mapped `HighTide` / `StormSurge` / `ChaosWaves` twist presets with automatic pre-leg balance snapshot/restore, Emergency Life-Raft deployment alerts, and round-winner announcements on `PlaylistRotate`.

---

## Highlights from `v1.1.0`

### 1. Multiplayer Hardening & Sky Arena Polish
- **Sky Arena Recast NavMesh Unlock (`SkyArenaPathfindingPatches`)**: Unlocks `Pathfinding` tile baking at `Y = 5600m` exclusively within `±128m` of the active Flood basin without disturbing survival quadrants.
- **Remote Phase Banners, Ready Vote Counter & Near-Zero-GC HUD**: Crisp `3.5s` centered phase announcement banners, live Build Phase Ready counter (`Ready: X/Y — /flood ready to skip Build`), and cached static IMGUI layouts/strings for butter-smooth framerates.
- **Build-Bay Corner Lanterns & Safety Floor**: Team-colored zero-ZDO corner beacons outline each dry-dock bay while an automatic safety floor warps slipping builders back onto their bay.

### 2. AI 2.0 — `VisEquipment` Avatars, Cut-Vertex Targeter & 3-Role Drakkar Crew
- **Full `VisEquipment` Viking Crews**: AI sailors wear authentic armor, capes, helmets, weapons, and shields synchronized to remote clients over `VF_BotSync`.
- **Cut-Vertex Vulnerability Scorer (`RaftTargetSelector`)**: AI gunners analyze enemy `RaftStructuralGraph` articulation points to shatter load-bearing bridges (`PredictedCascadeSinks > 0`), hull foundations, `piece_turret`/`piece_shieldgenerator`, and wounded blocks first.
- **3-Role Drakkar Warship Crew (`DrakkarCrewTactics`)**: Coordinated **Helmsman** (`65–85m` broadside orbit + `85%` drift boundary guard), **Broadside Gunner** (`±35°` bearing arc + velocity-lead catapult fire), and **Bosun** (below-deck hull/mast repair with `12m` anti-boarder defense).

### 3. Spatial 3D Audio, Dynamic Music, Tactical Radar, Starter Rafts, Custom Harbors & Podium
- **Zero-ZDO Spatial Audio & VFX (`FloodSpatialAudioVfx`) + Dynamic Music (`FloodAtmosphereController`)**: Flood-rise horn & looping water audio, `1.2s` tilting raft-sink animations, circling Sea Serpent dunk cues, mast-snap timber crashes, rhythmic plank-repair hammer ticks, UI shop SFX, fireworks, and `AudioMan.SetIndoor` / `MusicMan` atmosphere switching.
- **Tactical Minimap Radar (`FloodTacticalRadar`)**: Live tactical radar displaying rafts, warships, powder kegs, Leviathans, flotsam crates, and Maelstrom hazards while guarding `Minimap.UpdateExplore` so party arenas never spoil survival world maps.
- **1-Click Starter Raft Blueprints (`StarterRaftCatalog`) & Emergency Life-Raft**: Spawn or Replace `Pine Skiff (250g)`, `Corewood Bulwark Barge (440g)`, or `Marble Citadel (760g, Round 2+)` right inside **`[N]` Haldor Shop** during Build Phase — plus an automatic **`80g` Emergency Life-Raft** safety net if a bay is empty when the tide rises.
- **Capture Nearby Harbor (`BasinCaptureSerializer` & `FloodBasinCaptureService`)**: Turn any survival harbor build into a validated custom Sky Basin straight from the **`[F7]` Host Menu** (with `20–46m` radius stepper and `Auto-Clear Bays` toggle) and sync it automatically to connected peers.
- **MatchOver Podium Superlatives**: Celebrates the Champion alongside 5 end-of-match superlatives (**Jarl of the Tide**, **Keelbreaker**, **Haldor's Magnate**, **Powder-Monkey**, **Serpent Bait**) and celebratory fireworks.

### 4. Six Toggleable Valheim 1.0 Naval Twists (`FloodBalance.json` Schema v2)
Toggle any twist with 1 click in **`[F7]` Host Menu -> Valheim 1.0 Twists & Polish**:
1. **Leviathan Island Breach**: Abyssal Leviathan rises mid-round with high-value Barnacle Gold bonuses before diving on a countdown.
2. **Yardarm Grapple & Harpoon Winch**: Swing across ships/rafts or reel rival hulls inward for boarding action.
3. **Maelstrom Whirlpool**: Swirling vortex dragging ships and rafts toward a crushing eye during overtime/ocean clashes.
4. **Ashlands Boiling Scald Tide (`BoilingTideRules`)**: Scalds waterline wooden/darkwood hulls in `AshlandsCaldera` and Sudden Tide Overtime while black marble and stone stay 100% immune.
5. **Flotsam Crates & Gjall Overtime**: Drifting salvage crates mid-fight and Gjall bombardments during Sudden Tide Overtime.
6. **Odin's Wind Squalls**: Dynamic gale shifts across Drakkar fleets synced via `VF_WindSquallSync`.

### 5. `ValheimPartyHub` Integration (`PartyHubBridge`)
- Zero-dependency AppDomain provider adapter automatically registers `"Flood"` under `"ValheimPartyMods.Providers"` and publishes normalized `"Steam_<id64>"` match/round telemetry to `"ValheimPartyMods.OnRoundCompleted"` whenever `ValheimPartyHub` is installed.

---

## Core Mechanics

### Server-Authoritative Structural Buoyancy Graph
- Every player-placed raft piece carries `CostGold`, `MaxHp`, `BuoyancyScore`, `WeightScore`, and `IsHullFoundation`.
- When Flood Rise finishes (`WaterY: 5598.0m -> 5606.5m`), temporary dry-dock scaffolding drops cleanly away and `RaftStructuralGraph` runs BFS connected-component analysis:
  - Any raft cluster missing a Hull Foundation (`wood_floor`, `wood_logwall`, `blackmarble_floor`) or with **Net Buoyancy `< 0`** (`TotalBuoyancy - TotalWeight < 0`) catastrophically sinks with `1.2s` tilting sink animation & splash VFX!
  - Cutting a bridge or shattering supporting pontoons mid-fight splits enemy rafts — overloaded stone superstructures sink immediately while buoyant fragments stay afloat.
- Submerged Vikings take **`25 HP/s`** freezing/serpent water hazard DPS surrounded by zero-ZDO circling **Sea Serpents**. Press **`[P]`** to throw an emergency **`BombLava` Basalt Bomb** creating an **`8s` `FloatingTerrain`** stepping stone to scramble onto a raft!

### Persistent Match Haldor Gold Economy (`[N]` Shop)
- **`StartingGold = 500`** Gold at match start across multi-round matches.
- **`+1 Gold` per `3` structural damage** dealt (integer-exact remainder carry across partial hits).
- **`+15 Gold` every `10s`** survived afloat, **`+200 Gold`** round win bonus, **`+75 Gold`** anti-snowball participation floor, and **`100%` build-phase dismantle refund**.
- Unlock bows (`BowHuntsman`, `BowDraugrFang`), keel-breaking `CrossbowArbalest`, `StaffFireball`, `AxeBronze`, `SpearChitin` harpoon, `BombLava` refills, `BombOoze`, and 1-click **Starter Raft Blueprints** in the **`[N]` Haldor Shop**.

### Built-In & Custom Sky Basins (6 Built-In)
1. **`MeadhallBasin`** (`72m × 72m`) — Classic Meadows timber dry-dock with 4 symmetric cradles and raised spectator sea-walls.
2. **`DvergrAtoll`** (`84m × 84m`) — Mistlands black marble & copper lagoon around a central broken lighthouse spire.
3. **`AshlandsCaldera`** (`88m × 88m`) — Volcanic Grausten bastion crater with lava-lit braziers, twin basalt siege arches, and Boiling Scald Tide.
4. **`DeepNorthIceFjord`** (`84m × 84m`) — Glacial fjord rim with corner ice monoliths and a central blue-torch Ice Lighthouse landmark.
5. **`SunkenSwampCrypts`** (`84m × 84m`) — Mossy crypt colonnade with iron-grate portcullis windows and central overhead catacomb arches.
6. **`PlainsFulingLagoon`** (`84m × 84m`) — Darkwood-gated lagoon encircling a ceremonial Plains monolith totem atoll and signal braziers.
7. **Custom Captured Harbors** — Capture any player-built harbor into `BepInEx/config/ValheimFlood/Basins/*.blueprint` via **`[F7]`** and select it directly in the Basin Picker.

### Balance Profiles & Live JSON Tuning
- Auto-generates `BepInEx/config/ValheimFlood/FloodBalance.json` (`SchemaVersion = 2`, seamless migration from `v1.0.0`).
- Includes 3 built-in presets (`classic_default`, `turbo_chaos`, `ironclad_siege`) plus custom host profiles via `/flood profile save|load|list` or the **`[F7]`** Host Menu.

---

## Suite Coexistence Contract (Zero Collisions)

`ValheimFlood v1.2.0` installs cleanly alongside `ValheimPropHunt`, `ValheimTTT`, `ValheimDeathrun`, and `ValheimPartyHub`:
- **BepInEx GUID**: `com.nharder.valheimflood` (depends on `BepInExPack_Valheim 5.4.2360` & `Jötunn 2.30.3`).
- **4 Conflict-Free Default Hotkeys** (rebindable via BepInEx config):
  - **`F7`** — Host Control Menu (Mode, Basin/Ship, Capture Harbor, Bots, Profiles, Twists, Start/Stop)
  - **`N`** — Haldor Gold Shop & Starter Raft Blueprints
  - **`O`** — Live Match Scoreboard
  - **`P`** — Mode Utility (`BombLava` Basalt Bomb in Flood / `2.5s` Deck Plank Repair in Drakkar Wars)
- **Disjoint World Sector**: NW Quadrant **`(-4096, 5600, 4096)`** sky basin & `X ∈ [-5200, -3000], Z ∈ [3000, 5200]` deep-ocean scan (`>= 8,192m` from sibling suite arenas).
- **Cross-Mod Mutex & PartyHub Bus**: Guards `AppDomain.CurrentDomain` key `"ValheimPartyMods.ActiveGamemode" = "Flood"`, registers `"Flood"` in `"ValheimPartyMods.Providers"`, and stays 100% dormant until started.
- **Character & World Safety**: Pre-match character snapshots, `Game.SavePlayerProfile` / `Skills.OnDeath` / `Player.CreateTombStone` locks during matches, strict `vf_*` ZDO tagging, and deterministic `ZDOMan.DestroyZDO` + `EnvMan.ResetDebugWind` teardown.

---

## Commands

- `/flood menu` (or **`F7`**) — Open the Host Control Panel.
- `/flood start` / `/flood stop` / `/flood ready` — Start match, abort match, or vote to skip remaining Build time.
- `/flood here` — Launch an instant `OpenWorldCoast` match right on the nearest scenic coastline (`Play Right Here (Nearby Coast)`).
- `/flood mode <classic|team|drakkar|practice|armada>` — Select game mode.
- `/flood arena <BasinName>` — Select built-in or captured Flood sky basin.
- `/flood ship <drakkar|karve>` — Select Drakkar Ship Wars vessel class.
- `/flood bots <0-3>` — Configure Practice Dockyard AI rival rafts.
- `/flood profile <list|load <name>|save <name>>` — Manage JSON balance profiles.
- Console equivalents are also available via `flood_*` commands.

---

## Installation

1. Install **`denikson-BepInExPack_Valheim` (`5.4.2360`)** and **`ValheimModding-Jotunn` (`2.30.3`)** in r2modman, Gale, or your Valheim dedicated server.
2. Import `ValheimFlood-1.2.0.zip` or copy `plugins/ValheimFlood/ValheimFlood.dll` into `BepInEx/plugins/ValheimFlood/`.
3. For dedicated servers, launch via `./start_server_bepinex.sh` with `-crossplay` disabled.

---

## Building, Testing & Packaging from Source

Requires .NET 8 SDK and fresh Valheim 1.0 Managed DLLs (Steam AppID `896660` / Depot `896662`):

```bash
export MANAGED_DIR="/path/to/.valheim-server/valheim_server_Data/Managed"
dotnet build ValheimFlood.sln -c Release -p:ManagedDir="$MANAGED_DIR"
MANAGED_DIR="$MANAGED_DIR" dotnet test tests/ValheimFlood.Tests/ValheimFlood.Tests.csproj -c Release --no-build
bash scripts/package.sh
```
