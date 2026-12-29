# Changelog

All notable changes to **ValheimFlood** are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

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
