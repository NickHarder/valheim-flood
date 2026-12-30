# Changelog

All notable changes to **ValheimFlood** are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [1.2.0]

### Added
- **3 New Built-In Sky Basins (6 Total)**: Added embedded PlanBuild `.blueprint` arenas **`DeepNorthIceFjord`** (glacial lighthouse & ice monoliths), **`SunkenSwampCrypts`** (iron-grate catacomb arches & mossy watch-crypts), and **`PlainsFulingLagoon`** (totem atoll & darkwood war-gates), doubling Sky Basin variety and guaranteeing `>= 3` distinct vote choices for `ValheimPartyHub`.
- **`RagnarokArmada` — 5-Wave Co-op Naval Horde Survival**: New playable `FloodGameMode.RagnarokArmada` aboard a shared Team-1 Ashlands Drakkar or Karve flagship (`3` auto-reloading broadside catapults, `[N]` Haldor naval arsenal, kneeling `[P]` Deck Plank Repair, friendly AI Bosun & Gunner crew, `VF_ArmadaWaveSync` HUD wave banner & active hazard badges, `vf_armada_enemy` zero-leak ephemeral ZDO teardown, and escalating waves from `Serpent` packs and `Draugr` boarding skiffs through `BonemawSerpent`, `Charred` boarders, `Gjall` air raids, and the `FallenValkyrie` + `Leviathan` finale).
- **Procedural `4x-SSAA` `FloodIconAtlas` & UI Visual Upgrade**: Single zero-GC `512x512` `RGBA32` SDF icon atlas (`GUIManager.IsHeadless()`-gated, `HideFlags.HideAndDontSave`, `GUI.DrawTextureWithTexCoords`) covering all Shop Tabs, 9 Haldor Weapons, 9 Raft Build Pieces, 4 Starter Blueprints, 5 Game Modes, 10 Naval Twists, and HUD Gold / Buoyancy / 4-Zone Drakkar / Armada Wave badges across `FloodShopModal`, `FloodHudOverlay`, and `FloodHostMenuModal`.
- **Signature Naval Animations & Broadside Recoil**: Added `Catapult.RPC_Shoot` postfix (`0.55m` carriage recoil kickback + owner-side broadside hull heel impulse), kneeling `[P]` Plank Repair with `"swing_hammer"`, raft-sink structural shudder & dunked `"stagger"` flails, Yardarm `"grappling"` posture, and fixed Valheim 1.0 `VikingVisualCloneFactory` Animator parameters (`"onGround"`, `"swing_longsword0"`, `"knife_stab0"`, `"throw_bomb"`, `"swing_hammer"`, `"statei"`/`"statef"`).
- **Deep Verification & Fuzz Test Parity (`140+` Tests)**: Expanded `ValheimFlood.Tests` with seeded `RaftStructuralGraph` / `RaftTargetSelector` property fuzzing, `FloodEconomyEngine` overflow/atomicity invariants, 6-basin blueprint & `Piece_grausten_*`/`woodwall` alias checks, `RagnarokArmadaDirector` wave progression tests, malformed `ZPackage` RPC decode fuzzing, and `Mono.Cecil 0.11.6` static audits.

### Fixed
- **Valheim 1.0 Case-Sensitive Prefab Aliases**: Hardened `FloodBasinManager.ResolveStaticPrefab` and `BasinBlueprintParser.AllowedStaticPrefabs` to resolve `grausten_*` -> `Piece_grausten_*` (capital `P`) and `wood_wall` -> `woodwall` cleanly on Valheim 1.0.

## [1.1.2]

### Fixed
- **Headless Dedicated Server Arena/Ship Wipe (`[P0-1]`)**: Refreshed `ZNet.instance.SetReferencePosition(activeCenter)` on match/round start and during `FloodStateMachine.TickServer` on headless servers (resetting to `Vector3.zero` in `StopMatchServer` and `OnShutdown`), and added a `ZNetScene.RemoveObjects` Harmony prefix in `FloodBasinManager` earmarking all ZDOs within `220m` 2D of the active arena center or tagged with Flood ZDO keys so ephemeral (`Persistent = false`) Sky Basin, Drakkar, raft, catapult, powder keg, and Leviathan ZDOs are never prematurely culled.
- **Sky-Basin Leviathan Plunge on Spawn (`[P0-3]`)**: Zeroed `Leviathan.m_movementSpeed` and `m_maxSpeed` and pinned the Leviathan's position/rigidbody to `DynamicWaterController.CurrentWaterY` while surfaced in Sky Basin modes (plus a `Leviathan.FixedUpdate` postfix guard), restoring `12f` / `8f` movement speed only once the dive sequence begins.
- **Tactical Minimap Radar `_FogTex` Material & `uvRect` Lock (`[P0]`)**: Saved and cleared `Minimap.m_mapImageSmall.material = null` and locked `uvRect = (0, 0, 1, 1)` during swap, every update, and via a `Minimap.CenterMap` postfix so Valheim's fog shader and map pan never obscure or crop the tactical radar; restored original texture, material, and `uvRect` in `RestoreOriginalMap()`.
- **Drakkar Maelstrom/Winch Single-Tick Fight Guard, Remote Harpoon Winch & Owner Force Sync (`[P1-1]`, `[P1-3]`)**:
  - Removed the duplicate unconditional `TickMaelstromAndWinchServer` call from `DrakkarShipEngine.TickServer` so Maelstrom and Harpoon Winch tick once per frame exclusively during `FloodPhase.Fight` (never during `FloodPhase.Lobby`).
  - Added `VF_HarpoonWinchReq` RPC (`FloodRpcNames.HarpoonWinchReq`) so remote clients hitting an enemy warship with `SpearChitin` during `DrakkarWars` Fight trigger server-validated, cooldown-gated ship-to-ship winching.
  - Synced active Maelstrom and Winch tether state over backward-safe `VF_ShipZoneSync` fields so remote clients render the winch `LineRenderer`, apply deterministic `(90°, 0.65)` Drakkar baseline wind (and restore it after Odin Wind Squalls end mid-match, resetting to vanilla on round/match cleanup), and apply Maelstrom/Winch forces on whichever peer owns `ship.m_nview.IsOwner()`.
- **PartyHub Balance Snapshot Restore on Manual Stop**: `FloodStateMachine.StopMatchServer` now calls `RestorePrePartyHubBalanceServer()` so stopping an active PartyHub leg via `/flood stop` or `[F7] Stop` restores standalone `FloodBalanceConfig`.

## [1.1.1]

### Added
- **1440p/4K UI Scaling (`[UI] UiScale`)**: Added `UiScale` config option (`0.75–2.0`, default `1.0`) and resolution-aware `GUI.matrix` scaling (`FloodHudOverlay.BeginGuiScale` / `EndGuiScale`) across the HUD overlay, `[N]` Haldor Shop modal, and `[F7]` Host Control Panel.
- **PartyHub Twist Preset Mapping & Non-Leaking Balance Snapshots**: `StartLegFromPartyHub` now maps `"HighTide"`, `"StormSurge"`, and `"ChaosWaves"`/`"ChaosMode"` (in addition to named profiles) and snapshots/restores pre-leg `FloodBalanceData` cleanly in `StopLegFromPartyHub` so twists never leak across playlist legs.
- **PartyHub Arena & Warship Alias Support**: `FloodBasinManager.ResolveBasinName` maps friendly PartyHub arena aliases (`MeadowsBay` -> `MeadhallBasin`, `BlackForestFjord` -> `DvergrAtoll`, `Ashlands`/`Caldera`/`OceanArena` -> `AshlandsCaldera`) and `DrakkarWars` legs accept `"Karve"`, `"Drakkar"`, and `"OceanArena"`.
- **Emergency Life-Raft & PlaylistRotate Winner Feedback**: Automatic `80g` Emergency Life-Raft deployment now broadcasts a crisp banner & toast (`"Auto Life-Raft deployed (-80g) — jump aboard!"`), and `StopLegFromPartyHub("PlaylistRotate")` displays the round winner via Valheim 1.0 5-arg center message before PartyHub intermission.

### Changed
- **Top-Left Hotbar Clearance**: Shifted the Raft Buoyancy Monitor and Drakkar Fleet Integrity HUD panels from `y = 16` to `y = 108` so they never overlap Valheim's top-left `1–8` item hotbar.
- **Haldor Shop UX Clarity**: Renamed the Starter Raft replace action to `REPLACE (100% Refund)` and added concise 1-line functional descriptions for `piece_shieldgenerator` (`"Blocks enemy projectiles (pre-fueled)"`) and `piece_turret` (`"Auto-fires bolts at rival rafts"`).
- **Host-Only Harbor Capture Guard**: Disabled the `[F7]` Capture Nearby Harbor button on non-server remote clients with a clear `(Host / Server only)` indicator.

## [1.1.0]

### Added
- **Multiplayer Hardening & Sky Arena Polish (Track 1)**:
  - **Sky Arena Recast NavMesh Unlock (`SkyArenaPathfindingPatches`)**: Expands `Pathfinding.GetTilePos` / `Pathfinding.IsUnderTerrain` safely within `±128m` of the active `Y = 5600m` Sky Basin so AI crews and pets navigate cleanly without affecting survival quadrants.
  - **Remote Client Sync & Ready Voting**: Added `VF_BotSync` (`10 Hz` kinematic AI avatar synchronization), `VF_PhaseBanner` (`3.5s` centered phase announcement banners with fade-out), `VF_MatchAwardsSync`, `VF_CustomBasinSync`, and `VF_WindSquallSync` RPCs alongside a live Build Phase Ready Vote counter (`Ready: X/Y — /flood ready to skip Build`).
  - **FL-5 Near-Zero-GC IMGUI**: Cached static `GUILayoutOption` arrays and dirty-checked string caches across `FloodHudOverlay`, `FloodShopModal`, and `FloodHostMenuModal`.
  - **Build-Bay Corner Lanterns & Safety Floor**: Team-colored zero-ZDO corner beacons around active dry-dock bays plus automatic safety warp if a Viking slips below the dry basin during Build Phase.
- **AI 2.0 Naval Intelligence (Track 2)**:
  - **Full `VisEquipment` AI Crew Avatars**: Authentic Viking armor, helmets, capes, shields, weapons, hair, and beards synced cleanly across all remote clients.
  - **Cut-Vertex Structural Targeter (`RaftTargetSelector`)**: Graph articulation vulnerability scorer prioritizing load-bearing bridge pieces (`PredictedCascadeSinks > 0`), hull foundations, `piece_turret`/`piece_shieldgenerator`, and wounded blocks.
  - **3-Role Drakkar Warship AI Crew (`DrakkarCrewTactics`)**: Coordinated **Helmsman** (`65–85m` broadside orbit + `85%` arena drift guard), **Broadside Gunner** (`±35°` bearing arc + velocity-lead catapult fire), and **Bosun** (below-deck hull/mast repair with `12m` anti-boarder defense).
- **Audio, Tactical Radar, Starter Blueprints, Custom Harbors & Podium (Track 3)**:
  - **Zero-ZDO 3D Spatial Audio & VFX (`FloodSpatialAudioVfx`) + Dynamic Music (`FloodAtmosphereController`)**: Rising flood horn & looping water audio, `1.2s` tilting raft-sink animations, circling serpent dunk cues, mast-snap crashes, rhythmic plank-repair ticks, UI shop SFX, fireworks, and `AudioMan.SetIndoor` / `MusicMan` atmosphere switching.
  - **Tactical Minimap Radar (`FloodTacticalRadar`)**: Custom overlay tracking rafts, Drakkars, powder kegs, flotsam crates, Leviathan breaches, and Maelstrom hazards while suppressing survival world-map exploration fog (`Minimap.UpdateExplore` guard).
  - **1-Click Starter Raft Blueprints (`StarterRaftCatalog`) & Emergency Life-Raft**: Build or Replace `Pine Skiff (250g)`, `Corewood Bulwark Barge (440g)`, or `Marble Citadel (760g, Round 2+)` straight from `[N]` Haldor Shop during Build Phase, plus an automatic `80g` Emergency Life-Raft safety net if a team bay is empty at Flood Rise.
  - **Capture Nearby Harbor (`BasinCaptureSerializer` & `FloodBasinCaptureService`)**: Scan, sanitize, auto-clear build bays, validate, save, and sync custom Sky Basins directly from the `[F7]` Host Menu.
  - **MatchOver Podium Superlatives**: End-of-match Podium card celebrating the Champion plus 5 superlative titles (`Jarl of the Tide`, `Keelbreaker`, `Haldor's Magnate`, `Powder-Monkey`, `Serpent Bait`) with fireworks.
- **Six Valheim 1.0 Naval Twists (Track 4 — All Toggleable in `[F7]` Host Menu & `FloodBalance.json` Schema v2)**:
  - **Leviathan Island Breach**: Mid-round Abyssal Leviathan rises with high-value Barnacle Gold bonuses before diving on a timed delay.
  - **Yardarm Grapple & Harpoon Winch**: Swing between ships/rafts or winch enemy vessels inward for boarding skirmishes.
  - **Maelstrom Whirlpool**: Swirling vortex pulling vessels toward a crushing eye during Sudden Tide / Drakkar clashes.
  - **Ashlands Boiling Scald Tide (`BoilingTideRules`)**: Scalding waterline DPS on wooden hulls during `AshlandsCaldera` or Sudden Tide Overtime while black marble & stone remain 100% immune.
  - **Flotsam Crates & Gjall Overtime**: Salvageable drifting gold/supply crates and sudden-death Gjall air raids.
  - **Odin's Wind Squalls**: Dynamic gale shifts synced via `VF_WindSquallSync` across Drakkar fleets.
- **ValheimPartyHub Integration (`PartyHubBridge`)**: Zero-dependency AppDomain provider adapter registering `"Flood"` under `"ValheimPartyMods.Providers"` and publishing normalized `"Steam_<id64>"` round telemetry to `"ValheimPartyMods.OnRoundCompleted"`.

### Changed
- Upgraded `FloodBalance.json` to `SchemaVersion = 2` with 25 new Track 3 & 4 toggle/tunable fields and seamless backward-compatible migration from `SchemaVersion = 1` files.
- Expanded `FloodZdoKeys` allowlist (`vf_leviathan`, `vf_flotsam_crate`, `vf_overtime_gjall`, `vf_yardarm_grapple`) and `Mono.Cecil 0.11.6` static Valheim 1.0 verification suite.

## [1.0.0]

### Added
- **Four Playable Gamemodes**: Shipped `ClassicFlood` (FFA Build-a-Raft with 0 direct PvP weapon damage), `TeamFlood` (shared build bays and 70/30 pooled team treasury), `DrakkarWars` (live deep-ocean warship battles with boarding PvP), and `PracticeDockyard` (solo/co-op sandbox with 1–3 AI rival rafts and animated crews).
- **Server-Authoritative Structural Buoyancy Graph (`RaftStructuralGraph`)**: Full BFS connected-component buoyancy evaluation across 9 buildable raft pieces (`wood_floor`, `wood_wall`, `wood_logwall`, `wood_beam`, `darkwood_wall`, `stone_wall_2x1`, `blackmarble_floor`, `piece_shieldgenerator`, `piece_turret`) with dry-dock scaffold drop and catastrophic split-sinking VFX.
- **Dynamic Rising Tide & Water Hazards (`DynamicWaterController`)**: Synchronized `WaterVolume` + `LiquidSurface` elevation (`5598.0m -> 5606.5m`), `25 HP/s` submerged water hazard DPS, zero-ZDO orbiting Sea Serpents, and `[P]` `BombLava` emergency `8s` `FloatingTerrain` basalt pads.
- **Drakkar Ship Wars (`DrakkarShipEngine` & `OceanLocatorService`)**: NW-quadrant `WorldGenerator.GetHeight` `220m` deep-ocean pocket scanner, deterministic `EnvMan.SetDebugWind` lock/restore, Ashlands `VikingShip_Ashlands` & `Karve` support, kinematic deck-mounted broadside `Catapult`s auto-loaded with `BombSiege`, 4-zone ship integrity (Hull, 2 Mast Stages capping speed `Full -> Half -> Slow`, Rudder turn-rate penalties, below-deck Powder Keg `-40%` Hull sabotage), `SpearChitin` harpoon boarding, and `[P]` `2.5s` Deck Plank Repair.
- **Haldor Gold Economy & Balance Profiles (`FloodEconomyEngine`, `FloodBalanceConfig`, `FloodProfileManager`)**: Integer-exact Gold tracking (`500g` start, `+1g / 3 dmg` with remainder carry, `+15g / 10s` survival ticks, `+200g` win bonus, participation floor, 100% build dismantle refund), `[N]` Haldor Shop modal, JSON balance config, and 3 built-in presets (`classic_default`, `turbo_chaos`, `ironclad_siege`).
- **Three Embedded Sky Basins**: Shipped `MeadhallBasin`, `DvergrAtoll`, and `AshlandsCaldera` PlanBuild `.blueprint` arenas in the isolated NW sky sector `(-4096, 5600, 4096)`.
- **Suite Coexistence & Crash Safety**: Conflict-free hotkeys (`F7`, `N`, `O`, `P`), `"ValheimPartyMods.ActiveGamemode" = "Flood"` cross-mod mutex, `VF_*` RPC & strict `vf_*` ZDO namespaces, headless server gating (`GUIManager.IsHeadless()`), and character snapshot / save / tombstone / skill-loss locks.
- **Verification & Packaging**: Full xUnit + `Mono.Cecil 0.11.6` Valheim 1.0 Harmony hook, CIL reference, ZDO allowlist, blueprint validation, and 4-way version-verified Thunderstore packaging pipeline.
