#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using ValheimFlood.Arena;
using ValheimFlood.Config;
using ValheimFlood.Core;
using Xunit;

namespace ValheimFlood.Tests
{
    /// <summary>
    /// ValheimFlood v1.1.0 unit and Mono.Cecil 0.11.6 static regression suite covering:
    /// StarterRaftCatalog, RaftTargetSelector, DrakkarCrewTactics, BoilingTideRules,
    /// BasinCaptureSerializer, FloodBalanceConfig v2 schema migration, PartyHubBridge,
    /// and compiled ValheimFlood.dll Valheim 1.0 safety invariants.
    /// </summary>
    public class ExpansionsV11Tests
    {
        // =================================================================
        // 1. StarterRaftCatalog
        // =================================================================

        [Fact]
        public void StarterRaftCatalog_HasAllFourTemplatesWithExactCountsCostsAndValidPrefabs()
        {
            Assert.Equal(4, StarterRaftCatalog.AllTemplates.Count);
            Assert.Equal(3, StarterRaftCatalog.ShopTemplates.Count);
            Assert.DoesNotContain(StarterRaftCatalog.ShopTemplates, t => t.IsEmergencyAuto);

            Assert.True(StarterRaftCatalog.TryGetTemplate("pine_skiff", out StarterRaftTemplate? pine));
            Assert.NotNull(pine);
            Assert.Equal(250, pine!.CostGold);
            Assert.Equal(1, pine.MinRound);
            Assert.False(pine.IsEmergencyAuto);
            Assert.Equal(7, pine.Pieces.Count);

            Assert.True(StarterRaftCatalog.TryGetTemplate("COREWOOD_BARGE", out StarterRaftTemplate? barge));
            Assert.NotNull(barge);
            Assert.Equal(440, barge!.CostGold);
            Assert.Equal(1, barge.MinRound);
            Assert.False(barge.IsEmergencyAuto);
            Assert.Equal(9, barge.Pieces.Count);

            Assert.True(StarterRaftCatalog.TryGetTemplate("marble_citadel", out StarterRaftTemplate? citadel));
            Assert.NotNull(citadel);
            Assert.Equal(760, citadel!.CostGold);
            Assert.Equal(2, citadel.MinRound);
            Assert.False(citadel.IsEmergencyAuto);
            Assert.Equal(9, citadel.Pieces.Count);

            Assert.True(StarterRaftCatalog.TryGetTemplate("emergency_liferaft", out StarterRaftTemplate? lifeRaft));
            Assert.NotNull(lifeRaft);
            Assert.Equal(80, lifeRaft!.CostGold);
            Assert.Equal(1, lifeRaft.MinRound);
            Assert.True(lifeRaft.IsEmergencyAuto);
            Assert.Equal(2, lifeRaft.Pieces.Count);
            Assert.Same(StarterRaftCatalog.EmergencyLifeRaft, lifeRaft);

            Assert.False(StarterRaftCatalog.TryGetTemplate("nonexistent_template", out _));
            Assert.False(StarterRaftCatalog.TryGetTemplate("   ", out _));

            foreach (StarterRaftTemplate tpl in StarterRaftCatalog.AllTemplates)
            {
                Assert.NotEmpty(tpl.Pieces);
                foreach (StarterRaftPieceOffset piece in tpl.Pieces)
                {
                    Assert.True(
                        FloodCatalog.TryGetRaftPiece(piece.PrefabName, out _),
                        $"Template '{tpl.Id}' references prefab '{piece.PrefabName}' which does not exist in FloodCatalog.");
                }
            }
        }

        // =================================================================
        // 2. RaftTargetSelector (Cut-Vertex Vulnerability Scoring)
        // =================================================================

        [Fact]
        public void RaftTargetSelector_PrefersCutVertexBridgeOverLeafWithPositiveCascadeSinks()
        {
            var graph = new RaftStructuralGraph();
            // Team 2 chain raft: Corewood Hull A (-2.5,0,0) -- Bridge B (0,0,0) -- Wall C (2,0,0) -- Leaf Wall D (4,0,0)
            // Removing B isolates {C, D} with zero hull -> PredictedCascadeSinks = 2.
            // Removing leaf D leaves {A, B, C} afloat -> PredictedCascadeSinks = 0.
            int idA = graph.AddPiece(2, "wood_logwall", -2.5f, 0f, 0f);
            int idB = graph.AddPiece(2, "wood_floor", 0f, 0f, 0f);
            int idC = graph.AddPiece(2, "wood_wall", 2.0f, 0f, 0f);
            int idD = graph.AddPiece(2, "wood_wall", 4.0f, 0f, 0f);

            TeamBuoyancySummary summary = graph.GetTeamSummary(2);
            Assert.True(summary.IsAfloat);
            Assert.Equal(1, summary.ComponentCount);

            // Place attacker closer to leaf D so cut-vertex bonus must overcome distance.
            RaftTargetCandidate? best = RaftTargetSelector.SelectBestTarget(graph, attackerTeamId: 1, attackerX: 6.0f, attackerZ: 0f);
            Assert.NotNull(best);
            Assert.Equal(idB, best!.PieceId);
            Assert.Equal(2, best.TeamId);
            Assert.Equal(2, best.PredictedCascadeSinks);
            Assert.True(best.PredictedCascadeSinks > 0);

            // Verify leaf alone scores strictly lower than bridge B.
            var leafOnlyGraph = new RaftStructuralGraph();
            leafOnlyGraph.AddPiece(idD, 2, "wood_wall", 4.0f, 0f, 0f, spec: null);
            RaftTargetCandidate? leafCand = RaftTargetSelector.SelectBestTarget(leafOnlyGraph, attackerTeamId: 1, attackerX: 6.0f, attackerZ: 0f);
            Assert.NotNull(leafCand);
            Assert.Equal(0, leafCand!.PredictedCascadeSinks);
            Assert.True(best.Score > leafCand.Score);
            Assert.NotEqual(idA, best.PieceId);
            Assert.NotEqual(idC, best.PieceId);
        }

        [Fact]
        public void RaftTargetSelector_BoostsHullFoundationsHighValueSystemsAndWoundedPieces()
        {
            // 1. Hull foundation beats non-hull at equal distance
            var hullGraph = new RaftStructuralGraph();
            int wallId = hullGraph.AddPiece(2, "wood_wall", 10f, 0f, 0f);
            int hullId = hullGraph.AddPiece(2, "wood_floor", -10f, 0f, 0f);
            RaftTargetCandidate? hullPick = RaftTargetSelector.SelectBestTarget(hullGraph, attackerTeamId: 1, attackerX: 0f, attackerZ: 0f);
            Assert.NotNull(hullPick);
            Assert.Equal(hullId, hullPick!.PieceId);
            Assert.True(hullPick.IsHullFoundation);
            Assert.NotEqual(wallId, hullPick.PieceId);

            // 2. High-value systems (piece_turret / piece_shieldgenerator) beat ordinary walls
            var turretGraph = new RaftStructuralGraph();
            turretGraph.AddPiece(2, "wood_wall", 10f, 0f, 0f);
            int turretId = turretGraph.AddPiece(2, "piece_turret", -10f, 0f, 0f);
            RaftTargetCandidate? turretPick = RaftTargetSelector.SelectBestTarget(turretGraph, attackerTeamId: 1, attackerX: 0f, attackerZ: 0f);
            Assert.NotNull(turretPick);
            Assert.Equal(turretId, turretPick!.PieceId);
            Assert.True(turretPick.IsHighValueSystem);

            var wardGraph = new RaftStructuralGraph();
            wardGraph.AddPiece(2, "wood_wall", 10f, 0f, 0f);
            int wardId = wardGraph.AddPiece(2, "piece_shieldgenerator", -10f, 0f, 0f);
            RaftTargetCandidate? wardPick = RaftTargetSelector.SelectBestTarget(wardGraph, attackerTeamId: 1, attackerX: 0f, attackerZ: 0f);
            Assert.NotNull(wardPick);
            Assert.Equal(wardId, wardPick!.PieceId);
            Assert.True(wardPick.IsHighValueSystem);

            // 3. Wounded piece (< 65% HP) beats healthy identical piece at equal distance
            var woundedGraph = new RaftStructuralGraph();
            woundedGraph.AddPiece(2, "wood_floor", 10f, 0f, 0f);
            int woundedId = woundedGraph.AddPiece(2, "wood_floor", -10f, 0f, 0f);
            Assert.True(woundedGraph.TryGetNode(woundedId, out RaftNode? woundedNode));
            woundedNode!.CurrentHp = woundedNode.MaxHp * 0.40f;

            RaftTargetCandidate? woundedPick = RaftTargetSelector.SelectBestTarget(woundedGraph, attackerTeamId: 1, attackerX: 0f, attackerZ: 0f);
            Assert.NotNull(woundedPick);
            Assert.Equal(woundedId, woundedPick!.PieceId);
        }

        [Fact]
        public void RaftTargetSelector_NeverTargetsAttackerOwnTeam()
        {
            var graph = new RaftStructuralGraph();
            graph.AddPiece(1, "wood_floor", 0f, 0f, 0f);
            graph.AddPiece(1, "piece_turret", 2f, 0f, 0f);

            Assert.Null(RaftTargetSelector.SelectBestTarget(graph, attackerTeamId: 1, attackerX: 0f, attackerZ: 0f));

            int enemyId = graph.AddPiece(3, "wood_wall", 45f, 0f, 45f);
            RaftTargetCandidate? pick = RaftTargetSelector.SelectBestTarget(graph, attackerTeamId: 1, attackerX: 0f, attackerZ: 0f);
            Assert.NotNull(pick);
            Assert.Equal(3, pick!.TeamId);
            Assert.Equal(enemyId, pick.PieceId);
        }

        // =================================================================
        // 3. DrakkarCrewTactics (3-Role AI Warship Crew)
        // =================================================================

        [Fact]
        public void DrakkarCrewTactics_HelmsmanOrbitsBroadsideBandAndTurnsInwardAtBoundary()
        {
            // Ideal 75m broadside orbit: ship at (0,0) facing +Z (0,1), enemy at (75,0)
            var (orbitSteer, orbitSail) = DrakkarCrewTactics.ComputeHelmsmanControl(
                shipX: 0f, shipZ: 0f,
                shipForwardX: 0f, shipForwardZ: 1f,
                enemyX: 75f, enemyZ: 0f,
                oceanCenterX: 0f, oceanCenterZ: 0f,
                maxDriftRadius: 220f,
                mastStages: 2,
                rudderHp: 450f);

            Assert.InRange(Math.Abs(orbitSteer), 0f, 0.1f);
            Assert.Equal(1, orbitSail);

            // Far away (130m): accelerates to full sail (stage 2) and steers toward enemy (+X = starboard)
            var (farSteer, farSail) = DrakkarCrewTactics.ComputeHelmsmanControl(
                shipX: 0f, shipZ: 0f,
                shipForwardX: 0f, shipForwardZ: 1f,
                enemyX: 130f, enemyZ: 0f,
                oceanCenterX: 0f, oceanCenterZ: 0f,
                maxDriftRadius: 220f,
                mastStages: 2,
                rudderHp: 450f);

            Assert.True(farSteer > 0.2f);
            Assert.Equal(2, farSail);

            // Mast damage caps sail stage strictly
            var (_, damagedMastSail) = DrakkarCrewTactics.ComputeHelmsmanControl(
                shipX: 0f, shipZ: 0f,
                shipForwardX: 0f, shipForwardZ: 1f,
                enemyX: 130f, enemyZ: 0f,
                oceanCenterX: 0f, oceanCenterZ: 0f,
                maxDriftRadius: 220f,
                mastStages: 1,
                rudderHp: 450f);
            Assert.Equal(1, damagedMastSail);

            // Past 85% drift boundary (200m > 0.85 * 220 = 187m), facing outward (+X): must hard-turn inward!
            var (boundarySteer, boundarySail) = DrakkarCrewTactics.ComputeHelmsmanControl(
                shipX: 200f, shipZ: 0f,
                shipForwardX: 1f, shipForwardZ: 0f,
                enemyX: 260f, enemyZ: 0f,
                oceanCenterX: 0f, oceanCenterZ: 0f,
                maxDriftRadius: 220f,
                mastStages: 2,
                rudderHp: 450f);

            Assert.True(Math.Abs(boundarySteer) >= 0.9f);
            Assert.InRange(boundarySail, 1, 2);
        }

        [Fact]
        public void DrakkarCrewTactics_GunnerRespectsBroadsideArcLeadAndReloadCooldown()
        {
            // Ship at (0,0) facing +Z -> Starboard is +X, Port is -X.
            bool firesStarboard = DrakkarCrewTactics.ShouldGunnerFireBroadside(
                shipX: 0f, shipZ: 0f,
                shipForwardX: 0f, shipForwardZ: 1f,
                enemyX: 76f, enemyZ: 0f,
                isStarboard: true,
                reloadTimer: 0f,
                out float leadX,
                out float leadZ,
                enemyVelX: 0f,
                enemyVelZ: 5f);

            Assert.True(firesStarboard);
            Assert.Equal(76f, leadX, precision: 2);
            Assert.True(leadZ > 5f, "Velocity lead should offset Z ahead of a moving enemy ship.");

            // Inside +/-35 deg arc (~18 deg off starboard) -> fires
            bool firesAt18Deg = DrakkarCrewTactics.ShouldGunnerFireBroadside(
                0f, 0f, 0f, 1f, 75f, 24f, isStarboard: true, reloadTimer: 0f, out _, out _);
            Assert.True(firesAt18Deg);

            // Outside +/-35 deg arc (45 deg off starboard) -> holds fire
            bool holdsAt45Deg = DrakkarCrewTactics.ShouldGunnerFireBroadside(
                0f, 0f, 0f, 1f, 75f, 75f, isStarboard: true, reloadTimer: 0f, out _, out _);
            Assert.False(holdsAt45Deg);

            // Opposite broadside (port side enemy when testing starboard gunner) -> holds fire
            bool holdsWrongSide = DrakkarCrewTactics.ShouldGunnerFireBroadside(
                0f, 0f, 0f, 1f, -75f, 0f, isStarboard: true, reloadTimer: 0f, out _, out _);
            Assert.False(holdsWrongSide);

            // Same port side enemy with port gunner -> fires
            bool firesPort = DrakkarCrewTactics.ShouldGunnerFireBroadside(
                0f, 0f, 0f, 1f, -75f, 0f, isStarboard: false, reloadTimer: 0f, out _, out _);
            Assert.True(firesPort);

            // On reload cooldown -> holds fire
            bool holdsOnCooldown = DrakkarCrewTactics.ShouldGunnerFireBroadside(
                0f, 0f, 0f, 1f, 75f, 0f, isStarboard: true, reloadTimer: 1.2f, out _, out _);
            Assert.False(holdsOnCooldown);

            // Beyond 120m max range -> holds fire
            bool holdsOutOfRange = DrakkarCrewTactics.ShouldGunnerFireBroadside(
                0f, 0f, 0f, 1f, 135f, 0f, isStarboard: true, reloadTimer: 0f, out _, out _);
            Assert.False(holdsOutOfRange);
        }

        [Fact]
        public void DrakkarCrewTactics_BosunRepairsHullOrMastUnlessBoarderOrCooldown()
        {
            Assert.True(DrakkarCrewTactics.ShouldBosunRepair(hullRatio: 0.55f, mastStage: 2, repairCooldownSec: 0f, boarderWithin12m: false));
            Assert.True(DrakkarCrewTactics.ShouldBosunRepair(hullRatio: 0.95f, mastStage: 1, repairCooldownSec: 0f, boarderWithin12m: false));
            Assert.False(DrakkarCrewTactics.ShouldBosunRepair(hullRatio: 0.90f, mastStage: 2, repairCooldownSec: 0f, boarderWithin12m: false));
            Assert.False(DrakkarCrewTactics.ShouldBosunRepair(hullRatio: 0.40f, mastStage: 1, repairCooldownSec: 0f, boarderWithin12m: true));
            Assert.False(DrakkarCrewTactics.ShouldBosunRepair(hullRatio: 0.40f, mastStage: 1, repairCooldownSec: 2.5f, boarderWithin12m: false));
        }

        // =================================================================
        // 4. BoilingTideRules
        // =================================================================

        [Fact]
        public void BoilingTideRules_ActivationImmunityAndWaterlineScaldDamage()
        {
            Assert.True(BoilingTideRules.IsBoilingTideActive(true, "AshlandsCaldera", isSuddenTideOvertime: false));
            Assert.True(BoilingTideRules.IsBoilingTideActive(true, "ashlandscaldera", isSuddenTideOvertime: false));
            Assert.True(BoilingTideRules.IsBoilingTideActive(true, "MeadhallBasin", isSuddenTideOvertime: true));
            Assert.False(BoilingTideRules.IsBoilingTideActive(true, "MeadhallBasin", isSuddenTideOvertime: false));
            Assert.False(BoilingTideRules.IsBoilingTideActive(false, "AshlandsCaldera", isSuddenTideOvertime: true));

            Assert.True(BoilingTideRules.IsBoilingScaldImmune("blackmarble_floor"));
            Assert.True(BoilingTideRules.IsBoilingScaldImmune("blackmarble_2x2x2"));
            Assert.True(BoilingTideRules.IsBoilingScaldImmune("blackmarble_floor(Clone)"));
            Assert.False(BoilingTideRules.IsBoilingScaldImmune("wood_floor"));

            const float waterY = 5606.5f;
            const float dps = 5.0f;
            const float dt = 0.25f;

            Assert.Equal(0f, BoilingTideRules.ComputeWaterlineScaldDamage("blackmarble_floor", waterY, waterY, dps, dt));
            Assert.Equal(0f, BoilingTideRules.ComputeWaterlineScaldDamage("blackmarble_2x2x2", waterY, waterY, dps, dt));

            // Waterline wood_floor takes scaldDps * dt
            Assert.Equal(dps * dt, BoilingTideRules.ComputeWaterlineScaldDamage("wood_floor", waterY, waterY, dps, dt), precision: 4);
            Assert.Equal(dps * dt, BoilingTideRules.ComputeWaterlineScaldDamage("wood_floor", waterY + 1.15f, waterY, dps, dt), precision: 4);

            // Elevated wood_floor above waterY + 1.2m takes 0 damage
            Assert.Equal(0f, BoilingTideRules.ComputeWaterlineScaldDamage("wood_floor", waterY + 1.25f, waterY, dps, dt));
        }

        // =================================================================
        // 5. BasinCaptureSerializer
        // =================================================================

        [Fact]
        public void BasinCaptureSerializer_SanitizesStripsDisallowedClearsBaysAndValidates()
        {
            Assert.Equal("Viking_Harbor-01", BasinCaptureSerializer.SanitizeBasinName("  Viking   Harbor-01!!! "));
            Assert.Equal("CustomBasin", BasinCaptureSerializer.SanitizeBasinName("   ***   "));
            Assert.True(BasinCaptureSerializer.SanitizeBasinName(new string('A', 60)).Length <= BasinCaptureSerializer.MaxBasinNameLength);

            var scanned = new List<CapturedBasinPieceInput>();
            const float cx = 100f;
            const float cy = 50f;
            const float cz = 200f;

            // 24 valid floor/wall pieces around central dock & outer walls (well outside +/-22 +/- 8.5 build bays)
            for (int ix = -2; ix <= 2; ix++)
            {
                for (int iz = -2; iz <= 2; iz++)
                {
                    scanned.Add(new CapturedBasinPieceInput("stone_floor_2x2(Clone)", cx + ix * 2f, cy, cz + iz * 2f));
                }
            }

            // Disallowed prefabs (must be stripped)
            scanned.Add(new CapturedBasinPieceInput("Player", cx, cy + 1f, cz));
            scanned.Add(new CapturedBasinPieceInput("guard_stone", cx + 4f, cy + 1f, cz));
            scanned.Add(new CapturedBasinPieceInput("portal_wood", cx - 4f, cy + 1f, cz));

            // Intruding build bay pieces at (-22, -22) and (+22, +22)
            scanned.Add(new CapturedBasinPieceInput("wood_floor", cx - 22f, cy + 2f, cz - 22f));
            scanned.Add(new CapturedBasinPieceInput("wood_wall", cx + 22f, cy + 2f, cz + 22f));

            BasinCaptureResult cleanResult = BasinCaptureSerializer.BuildAndValidateBlueprint(
                "My Custom Harbor!",
                cx, cy, cz,
                scanned,
                autoClearBays: true);

            Assert.True(cleanResult.Success, "Expected clean blueprint capture: " + string.Join("; ", cleanResult.Errors));
            Assert.Equal("My_Custom_Harbor", cleanResult.SanitizedName);
            Assert.Equal(25, cleanResult.IncludedPieceCount);
            Assert.Equal(3, cleanResult.SkippedDisallowedCount);
            Assert.Equal(2, cleanResult.ClearedBayPieceCount);
            Assert.DoesNotContain("guard_stone", cleanResult.BlueprintText, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("portal_wood", cleanResult.BlueprintText, StringComparison.OrdinalIgnoreCase);

            BasinBlueprintData parsed = BasinBlueprintParser.Parse(cleanResult.BlueprintText, cleanResult.SanitizedName);
            Assert.True(BasinBlueprintParser.ValidateBlueprint(parsed, out List<string> parseErrors), string.Join("; ", parseErrors));

            // With autoClearBays == false, intruding bay pieces must remain and trigger validation errors
            BasinCaptureResult intrudingResult = BasinCaptureSerializer.BuildAndValidateBlueprint(
                "IntrudingHarbor",
                cx, cy, cz,
                scanned,
                autoClearBays: false);

            Assert.False(intrudingResult.Success);
            Assert.Equal(0, intrudingResult.ClearedBayPieceCount);
            Assert.NotEmpty(intrudingResult.Errors);
        }

        // =================================================================
        // 6. FloodBalanceConfig SchemaVersion 2 Round-Trip & v1 Migration
        // =================================================================

        [Fact]
        public void FloodBalanceConfig_V2RoundTripPreservesAll25Track3And4Fields()
        {
            var defaults = new FloodBalanceData();
            Assert.Equal(2, defaults.SchemaVersion);

            var custom = new FloodBalanceData
            {
                SchemaVersion = 2,
                EnableDynamicMusicAndIndoorAudio = false,
                EnableTacticalMinimapRadar = false,
                EnableStarterRaftBlueprints = false,
                EnableAutoLifeRaftSafetyNet = false,
                EnableLeviathanIslandTwist = false,
                LeviathanBreachTimeSec = 115f,
                LeviathanBarnacleGoldBonus = 240,
                LeviathanDiveDelaySec = 18f,
                EnableYardarmGrappleAndHarpoonWinch = false,
                YardarmGrappleMaxLength = 42f,
                HarpoonWinchDurationSec = 14f,
                HarpoonWinchForce = 24000f,
                EnableMaelstromWhirlpool = false,
                MaelstromRadiusMeters = 72f,
                MaelstromEyeRadiusMeters = 19f,
                MaelstromEyeCrushDps = 85f,
                EnableBoilingScaldTide = false,
                BoilingScaldHullDps = 9.5f,
                EnableFlotsamAndGjallOvertime = false,
                FlotsamSpawnIntervalSec = 60f,
                OvertimeGjallCount = 4,
                EnableOdinWindSqualls = false,
                WindSquallIntervalSec = 75f,
                WindSquallDurationSec = 30f,
                WindSquallGaleIntensity = 0.72f
            };

            string json = FloodBalanceConfig.SerializeJson(custom);
            Assert.True(FloodBalanceConfig.TryDeserializeJson(json, out FloodBalanceData? rt, out string err), err);
            Assert.NotNull(rt);

            Assert.Equal(2, rt!.SchemaVersion);
            Assert.Equal(custom.EnableDynamicMusicAndIndoorAudio, rt.EnableDynamicMusicAndIndoorAudio);
            Assert.Equal(custom.EnableTacticalMinimapRadar, rt.EnableTacticalMinimapRadar);
            Assert.Equal(custom.EnableStarterRaftBlueprints, rt.EnableStarterRaftBlueprints);
            Assert.Equal(custom.EnableAutoLifeRaftSafetyNet, rt.EnableAutoLifeRaftSafetyNet);
            Assert.Equal(custom.EnableLeviathanIslandTwist, rt.EnableLeviathanIslandTwist);
            Assert.Equal(custom.LeviathanBreachTimeSec, rt.LeviathanBreachTimeSec, precision: 2);
            Assert.Equal(custom.LeviathanBarnacleGoldBonus, rt.LeviathanBarnacleGoldBonus);
            Assert.Equal(custom.LeviathanDiveDelaySec, rt.LeviathanDiveDelaySec, precision: 2);
            Assert.Equal(custom.EnableYardarmGrappleAndHarpoonWinch, rt.EnableYardarmGrappleAndHarpoonWinch);
            Assert.Equal(custom.YardarmGrappleMaxLength, rt.YardarmGrappleMaxLength, precision: 2);
            Assert.Equal(custom.HarpoonWinchDurationSec, rt.HarpoonWinchDurationSec, precision: 2);
            Assert.Equal(custom.HarpoonWinchForce, rt.HarpoonWinchForce, precision: 1);
            Assert.Equal(custom.EnableMaelstromWhirlpool, rt.EnableMaelstromWhirlpool);
            Assert.Equal(custom.MaelstromRadiusMeters, rt.MaelstromRadiusMeters, precision: 2);
            Assert.Equal(custom.MaelstromEyeRadiusMeters, rt.MaelstromEyeRadiusMeters, precision: 2);
            Assert.Equal(custom.MaelstromEyeCrushDps, rt.MaelstromEyeCrushDps, precision: 2);
            Assert.Equal(custom.EnableBoilingScaldTide, rt.EnableBoilingScaldTide);
            Assert.Equal(custom.BoilingScaldHullDps, rt.BoilingScaldHullDps, precision: 2);
            Assert.Equal(custom.EnableFlotsamAndGjallOvertime, rt.EnableFlotsamAndGjallOvertime);
            Assert.Equal(custom.FlotsamSpawnIntervalSec, rt.FlotsamSpawnIntervalSec, precision: 2);
            Assert.Equal(custom.OvertimeGjallCount, rt.OvertimeGjallCount);
            Assert.Equal(custom.EnableOdinWindSqualls, rt.EnableOdinWindSqualls);
            Assert.Equal(custom.WindSquallIntervalSec, rt.WindSquallIntervalSec, precision: 2);
            Assert.Equal(custom.WindSquallDurationSec, rt.WindSquallDurationSec, precision: 2);
            Assert.Equal(custom.WindSquallGaleIntensity, rt.WindSquallGaleIntensity, precision: 2);
        }

        [Fact]
        public void FloodBalanceConfig_SchemaV1JsonDeserializesCleanlyWithTrack3And4Defaults()
        {
            const string v1Json = @"{
  ""SchemaVersion"": 1,
  ""BuildDurationSec"": 75,
  ""FightDurationSec"": 150,
  ""StartingGold"": 650
}";

            Assert.True(FloodBalanceConfig.TryDeserializeJson(v1Json, out FloodBalanceData? migrated, out string err), err);
            Assert.NotNull(migrated);

            Assert.Equal(75f, migrated!.BuildDurationSec);
            Assert.Equal(150f, migrated.FightDurationSec);
            Assert.Equal(650, migrated.StartingGold);

            // All Track 3 & 4 fields must default cleanly
            Assert.True(migrated.EnableDynamicMusicAndIndoorAudio);
            Assert.True(migrated.EnableTacticalMinimapRadar);
            Assert.True(migrated.EnableStarterRaftBlueprints);
            Assert.True(migrated.EnableAutoLifeRaftSafetyNet);
            Assert.True(migrated.EnableLeviathanIslandTwist);
            Assert.Equal(90f, migrated.LeviathanBreachTimeSec);
            Assert.Equal(125, migrated.LeviathanBarnacleGoldBonus);
            Assert.Equal(12f, migrated.LeviathanDiveDelaySec);
            Assert.True(migrated.EnableYardarmGrappleAndHarpoonWinch);
            Assert.Equal(32f, migrated.YardarmGrappleMaxLength);
            Assert.Equal(10f, migrated.HarpoonWinchDurationSec);
            Assert.Equal(18500f, migrated.HarpoonWinchForce);
            Assert.True(migrated.EnableMaelstromWhirlpool);
            Assert.Equal(55f, migrated.MaelstromRadiusMeters);
            Assert.Equal(14f, migrated.MaelstromEyeRadiusMeters);
            Assert.Equal(60f, migrated.MaelstromEyeCrushDps);
            Assert.True(migrated.EnableBoilingScaldTide);
            Assert.Equal(5f, migrated.BoilingScaldHullDps);
            Assert.True(migrated.EnableFlotsamAndGjallOvertime);
            Assert.Equal(45f, migrated.FlotsamSpawnIntervalSec);
            Assert.Equal(2, migrated.OvertimeGjallCount);
            Assert.True(migrated.EnableOdinWindSqualls);
            Assert.Equal(50f, migrated.WindSquallIntervalSec);
            Assert.Equal(20f, migrated.WindSquallDurationSec);
            Assert.Equal(0.95f, migrated.WindSquallGaleIntensity, precision: 2);
        }

        // =================================================================
        // 7. PartyHubBridge (AppDomain Provider Bus)
        // =================================================================

        [Fact]
        public void PartyHubBridge_RegistersPublishesNormalizesAndUnregistersCleanly()
        {
            object? prevProviders = AppDomain.CurrentDomain.GetData(PartyHubBridge.ProvidersKey);
            object? prevListeners = AppDomain.CurrentDomain.GetData(PartyHubBridge.RoundCompletedKey);

            try
            {
                Assert.Equal("Steam_76561198000000001", PartyHubBridge.NormalizeSteamId("76561198000000001"));
                Assert.Equal("Steam_76561198000000001", PartyHubBridge.NormalizeSteamId("steam_76561198000000001"));
                Assert.Equal("Steam_76561198000000001", PartyHubBridge.FormatSteamId(76561198000000001UL));
                Assert.Equal(string.Empty, PartyHubBridge.FormatSteamId(0UL));

                PartyHubBridge.Register(
                    displayName: "Valheim Flood",
                    version: FloodConstants.PluginVersion,
                    menuKey: "F7",
                    subModes: new[] { "ClassicFlood", "TeamFlood", "DrakkarWars", "PracticeDockyard", "RagnarokArmada" },
                    getArenas: () => new[] { "MeadhallBasin", "DvergrAtoll", "AshlandsCaldera", "DeepNorthIceFjord", "SunkenSwampCrypts", "PlainsFulingLagoon" },
                    startLegServer: _ => true,
                    stopLegServer: _ => { },
                    isActive: () => false);

                var providers = AppDomain.CurrentDomain.GetData(PartyHubBridge.ProvidersKey)
                    as ConcurrentDictionary<string, IDictionary<string, object>>;
                Assert.NotNull(providers);
                Assert.True(providers!.TryGetValue("Flood", out IDictionary<string, object>? entry));
                Assert.NotNull(entry);
                Assert.Equal("Flood", entry!["ModId"]);
                Assert.Equal("1.2.0", entry["Version"]);
                Assert.Equal("F7", entry["MenuKey"]);

                IDictionary<string, object>? received = null;
                var listeners = new List<Action<IDictionary<string, object>>>
                {
                    _ => throw new InvalidOperationException("Faulty subscriber must be isolated."),
                    payload => received = payload
                };
                AppDomain.CurrentDomain.SetData(PartyHubBridge.RoundCompletedKey, listeners);

                var playerEntry = PartyHubBridge.BuildPlayerEntry(
                    "76561198000000042",
                    "Eirik",
                    wonRound: true,
                    placement: 1,
                    rawScore: 840f,
                    isMvp: true,
                    mvpTitle: "Jarl of the Tide");

                var summary = PartyHubBridge.BuildRoundCompletedPayload(
                    "ClassicFlood",
                    "MeadhallBasin",
                    roundIndex: 1,
                    targetRounds: 5,
                    isLegComplete: false,
                    players: new List<IDictionary<string, object>> { playerEntry });

                PartyHubBridge.PublishRoundCompleted(summary);

                Assert.NotNull(received);
                Assert.Equal("Flood", received!["ModId"]);
                Assert.Equal("ClassicFlood", received["SubMode"]);
                var playersList = received["Players"] as IList<IDictionary<string, object>>;
                Assert.NotNull(playersList);
                Assert.Single(playersList!);
                Assert.Equal("Steam_76561198000000042", playersList![0]["SteamId"]);

                PartyHubBridge.Unregister();
                Assert.False(providers.ContainsKey("Flood"));
            }
            finally
            {
                AppDomain.CurrentDomain.SetData(PartyHubBridge.ProvidersKey, prevProviders);
                AppDomain.CurrentDomain.SetData(PartyHubBridge.RoundCompletedKey, prevListeners);
            }
        }

        // =================================================================
        // 8. Mono.Cecil 0.11.6 Static Assertions on ValheimFlood.dll
        // =================================================================

        [Fact]
        public void PluginVersionConstant_IsV120()
        {
            Assert.Equal("1.2.0", FloodConstants.PluginVersion);
        }

        [Fact]
        public void HarpoonWinchReq_HasVfPrefixRegisteredAndWiredToFirewallAndStateMachine()
        {
            Assert.Equal("VF_HarpoonWinchReq", FloodRpcNames.HarpoonWinchReq);
            Assert.StartsWith("VF_", FloodRpcNames.HarpoonWinchReq, StringComparison.Ordinal);

            var (modPath, managedDir) = HookCheckTests.LocateArtifacts();
            using var resolver = new DefaultAssemblyResolver();
            resolver.AddSearchDirectory(managedDir);
            resolver.AddSearchDirectory(Path.GetDirectoryName(modPath)!);

            using var modAssembly = AssemblyDefinition.ReadAssembly(
                modPath,
                new ReaderParameters { AssemblyResolver = resolver, ReadSymbols = false });

            TypeDefinition? rpcBus = modAssembly.MainModule.GetType("ValheimFlood.Match.FloodRpcBus");
            TypeDefinition? firewall = modAssembly.MainModule.GetType("ValheimFlood.Combat.FloodDamageFirewall");
            TypeDefinition? stateMachine = modAssembly.MainModule.GetType("ValheimFlood.Match.FloodStateMachine");
            Assert.NotNull(rpcBus);
            Assert.NotNull(firewall);
            Assert.NotNull(stateMachine);

            MethodDefinition? registerRpcs = rpcBus!.Methods.FirstOrDefault(m => m.Name == "RegisterRpcs");
            Assert.NotNull(registerRpcs);
            bool registersHarpoonReq = registerRpcs!.Body.Instructions.Any(i =>
                i.OpCode == OpCodes.Ldstr &&
                string.Equals(i.Operand as string, FloodRpcNames.HarpoonWinchReq, StringComparison.Ordinal));
            Assert.True(registersHarpoonReq, "FloodRpcBus.RegisterRpcs must register VF_HarpoonWinchReq.");

            bool hasHandlerMethod = rpcBus.Methods.Any(m => m.Name == "RPC_HarpoonWinchReq");
            Assert.True(hasHandlerMethod, "FloodRpcBus must define RPC_HarpoonWinchReq.");

            MethodDefinition? onHitPostfix = firewall!.Methods.FirstOrDefault(m => m.Name == "Projectile_OnHit_Postfix");
            Assert.NotNull(onHitPostfix);
            bool sendsHarpoonReq = onHitPostfix!.Body.Instructions.Any(i =>
                i.Operand is MethodReference mr &&
                mr.DeclaringType?.Name == "FloodRpcBus" &&
                mr.Name == "SendHarpoonWinchReq");
            Assert.True(sendsHarpoonReq, "FloodDamageFirewall.Projectile_OnHit_Postfix must send VF_HarpoonWinchReq for remote clients.");

            MethodDefinition? initMethod = stateMachine!.Methods.FirstOrDefault(m => m.Name == "Initialize");
            Assert.NotNull(initMethod);
            bool wiresServerEvent = initMethod!.Body.Instructions.Any(i =>
                i.Operand is MethodReference mr &&
                mr.DeclaringType?.Name == "FloodRpcBus" &&
                mr.Name == "add_OnHarpoonWinchReqServer");
            Assert.True(wiresServerEvent, "FloodStateMachine.Initialize must wire FloodRpcBus.OnHarpoonWinchReqServer.");

            MethodDefinition? serverHandler = stateMachine.Methods.FirstOrDefault(m => m.Name == "HandleHarpoonWinchReqServer");
            Assert.NotNull(serverHandler);
            bool engagesWinch = serverHandler!.Body.Instructions.Any(i =>
                i.Operand is MethodReference mr &&
                mr.DeclaringType?.Name == "DrakkarShipEngine" &&
                mr.Name == "TryRegisterHarpoonWinchServer");
            Assert.True(engagesWinch, "FloodStateMachine.HandleHarpoonWinchReqServer must engage DrakkarShipEngine.TryRegisterHarpoonWinchServer.");
        }

        [Fact]
        public void DrakkarMaelstromAndWinch_SingleTickFightOnlyGuardAndOwnerForceSync()
        {
            var (modPath, managedDir) = HookCheckTests.LocateArtifacts();
            using var resolver = new DefaultAssemblyResolver();
            resolver.AddSearchDirectory(managedDir);
            resolver.AddSearchDirectory(Path.GetDirectoryName(modPath)!);

            using var modAssembly = AssemblyDefinition.ReadAssembly(
                modPath,
                new ReaderParameters { AssemblyResolver = resolver, ReadSymbols = false });

            TypeDefinition? shipEngine = modAssembly.MainModule.GetType("ValheimFlood.Combat.DrakkarShipEngine");
            TypeDefinition? stateMachine = modAssembly.MainModule.GetType("ValheimFlood.Match.FloodStateMachine");
            Assert.NotNull(shipEngine);
            Assert.NotNull(stateMachine);

            // 1. DrakkarShipEngine.TickServer must NOT call TickMaelstromAndWinchServer (no duplicate / Lobby tick).
            MethodDefinition? shipTickServer = shipEngine!.Methods.FirstOrDefault(m => m.Name == "TickServer");
            Assert.NotNull(shipTickServer);
            int shipTickMaelstromCalls = shipTickServer!.Body.Instructions.Count(i =>
                i.Operand is MethodReference mr &&
                mr.DeclaringType?.Name == "DrakkarShipEngine" &&
                mr.Name == "TickMaelstromAndWinchServer");
            Assert.Equal(0, shipTickMaelstromCalls);

            // 2. FloodStateMachine.TickServer must call TickMaelstromAndWinchServer exactly ONCE and guard with Fight phase.
            MethodDefinition? smTickServer = stateMachine!.Methods.FirstOrDefault(m => m.Name == "TickServer");
            Assert.NotNull(smTickServer);
            var smInstrs = smTickServer!.Body.Instructions;
            int smMaelstromCallIdx = -1;
            int smMaelstromCallCount = 0;
            for (int idx = 0; idx < smInstrs.Count; idx++)
            {
                if (smInstrs[idx].Operand is MethodReference mr &&
                    mr.DeclaringType?.Name == "DrakkarShipEngine" &&
                    mr.Name == "TickMaelstromAndWinchServer")
                {
                    smMaelstromCallIdx = idx;
                    smMaelstromCallCount++;
                }
            }

            Assert.Equal(1, smMaelstromCallCount);
            Assert.True(smMaelstromCallIdx > 0);

            bool checksCurrentPhaseFightBeforeCall = false;
            int scanStart = Math.Max(0, smMaelstromCallIdx - 25);
            for (int idx = scanStart; idx < smMaelstromCallIdx; idx++)
            {
                if (smInstrs[idx].Operand is MethodReference mr &&
                    mr.Name == "get_CurrentPhase")
                {
                    for (int k = idx + 1; k < Math.Min(smMaelstromCallIdx, idx + 4); k++)
                    {
                        if (smInstrs[k].OpCode == OpCodes.Ldc_I4_4 ||
                            (smInstrs[k].OpCode == OpCodes.Ldc_I4_S && smInstrs[k].Operand is sbyte sb && sb == (sbyte)FloodPhase.Fight))
                        {
                            checksCurrentPhaseFightBeforeCall = true;
                            break;
                        }
                    }
                }
            }

            Assert.True(checksCurrentPhaseFightBeforeCall, "FloodStateMachine.TickServer must guard TickMaelstromAndWinchServer with CurrentPhase == FloodPhase.Fight.");

            // 3. Maelstrom & Winch physics forces must be applied in Ship_CustomFixedUpdate_Postfix on the ZDO owner, not in server tick.
            MethodDefinition? shipFixedPostfix = shipEngine.Methods.FirstOrDefault(m => m.Name == "Ship_CustomFixedUpdate_Postfix");
            Assert.NotNull(shipFixedPostfix);
            bool callsOwnerForces = shipFixedPostfix!.Body.Instructions.Any(i =>
                i.Operand is MethodReference mr &&
                mr.DeclaringType?.Name == "DrakkarShipEngine" &&
                mr.Name == "ApplyOwnerMaelstromAndWinchForces");
            Assert.True(callsOwnerForces, "Ship_CustomFixedUpdate_Postfix must call ApplyOwnerMaelstromAndWinchForces on ZDO owner.");

            MethodDefinition? tickMaelstrom = shipEngine.Methods.FirstOrDefault(m => m.Name == "TickMaelstromAndWinchServer");
            MethodDefinition? applyMaelstromServer = shipEngine.Methods.FirstOrDefault(m => m.Name == "ApplyMaelstromToShipServer");
            Assert.NotNull(tickMaelstrom);
            Assert.NotNull(applyMaelstromServer);
            Assert.False(
                tickMaelstrom!.Body.Instructions.Any(i => i.Operand is MethodReference mr && mr.Name == "AddForce"),
                "TickMaelstromAndWinchServer must not directly call Rigidbody.AddForce (owner applies force in Ship.CustomFixedUpdate).");
            Assert.False(
                applyMaelstromServer!.Body.Instructions.Any(i => i.Operand is MethodReference mr && mr.Name == "AddForce"),
                "ApplyMaelstromToShipServer must not directly call Rigidbody.AddForce (owner applies force in Ship.CustomFixedUpdate).");
        }

        [Fact]
        public void StopMatchServer_RestoresPrePartyHubBalanceAndResetsHeadlessReferencePosition()
        {
            var (modPath, managedDir) = HookCheckTests.LocateArtifacts();
            using var resolver = new DefaultAssemblyResolver();
            resolver.AddSearchDirectory(managedDir);
            resolver.AddSearchDirectory(Path.GetDirectoryName(modPath)!);

            using var modAssembly = AssemblyDefinition.ReadAssembly(
                modPath,
                new ReaderParameters { AssemblyResolver = resolver, ReadSymbols = false });

            TypeDefinition? stateMachine = modAssembly.MainModule.GetType("ValheimFlood.Match.FloodStateMachine");
            Assert.NotNull(stateMachine);

            MethodDefinition? stopMatch = stateMachine!.Methods.FirstOrDefault(m => m.Name == "StopMatchServer");
            MethodDefinition? onShutdown = stateMachine.Methods.FirstOrDefault(m => m.Name == "OnShutdown");
            MethodDefinition? startMatch = stateMachine.Methods.FirstOrDefault(m => m.Name == "StartMatchServer");
            MethodDefinition? beginRound = stateMachine.Methods.FirstOrDefault(m => m.Name == "BeginRoundServer");
            MethodDefinition? tickServer = stateMachine.Methods.FirstOrDefault(m => m.Name == "TickServer");

            Assert.NotNull(stopMatch);
            Assert.NotNull(onShutdown);
            Assert.NotNull(startMatch);
            Assert.NotNull(beginRound);
            Assert.NotNull(tickServer);

            Assert.True(
                stopMatch!.Body.Instructions.Any(i => i.Operand is MethodReference mr && mr.Name == "RestorePrePartyHubBalanceServer"),
                "FloodStateMachine.StopMatchServer must call RestorePrePartyHubBalanceServer so /flood stop and [F7] Stop never leak PartyHub balance twists.");
            Assert.True(
                stopMatch.Body.Instructions.Any(i => i.Operand is MethodReference mr && mr.Name == "ResetHeadlessReferencePositionServer"),
                "FloodStateMachine.StopMatchServer must reset headless server reference position.");
            Assert.True(
                onShutdown!.Body.Instructions.Any(i => i.Operand is MethodReference mr && mr.Name == "ResetHeadlessReferencePositionServer"),
                "FloodStateMachine.OnShutdown must reset headless server reference position.");
            Assert.True(
                startMatch!.Body.Instructions.Any(i => i.Operand is MethodReference mr && mr.Name == "RefreshHeadlessReferencePositionServer"),
                "FloodStateMachine.StartMatchServer must refresh headless server reference position.");
            Assert.True(
                beginRound!.Body.Instructions.Any(i => i.Operand is MethodReference mr && mr.Name == "RefreshHeadlessReferencePositionServer"),
                "FloodStateMachine.BeginRoundServer must refresh headless server reference position.");
            Assert.True(
                tickServer!.Body.Instructions.Any(i => i.Operand is MethodReference mr && mr.Name == "RefreshHeadlessReferencePositionServer"),
                "FloodStateMachine.TickServer must refresh headless server reference position.");
        }

        [Fact]
        public void TacticalRadarAndSkyBasinLeviathan_LockMaterialUvRectAndZeroSkyLeviathanSpeed()
        {
            var (modPath, managedDir) = HookCheckTests.LocateArtifacts();
            using var resolver = new DefaultAssemblyResolver();
            resolver.AddSearchDirectory(managedDir);
            resolver.AddSearchDirectory(Path.GetDirectoryName(modPath)!);

            using var modAssembly = AssemblyDefinition.ReadAssembly(
                modPath,
                new ReaderParameters { AssemblyResolver = resolver, ReadSymbols = false });

            TypeDefinition? radar = modAssembly.MainModule.GetType("ValheimFlood.UI.FloodTacticalRadar");
            TypeDefinition? twists = modAssembly.MainModule.GetType("ValheimFlood.Combat.FloodNavalTwistsController");
            Assert.NotNull(radar);
            Assert.NotNull(twists);

            MethodDefinition? lockMethod = radar!.Methods.FirstOrDefault(m => m.Name == "EnforceRadarRawImageLock");
            MethodDefinition? restoreMethod = radar.Methods.FirstOrDefault(m => m.Name == "RestoreOriginalMap");
            Assert.NotNull(lockMethod);
            Assert.NotNull(restoreMethod);

            Assert.Contains(lockMethod!.Body.Instructions, i => i.Operand is MethodReference mr && mr.Name == "set_material");
            Assert.Contains(lockMethod.Body.Instructions, i => i.Operand is MethodReference mr && mr.Name == "set_uvRect");
            Assert.Contains(restoreMethod!.Body.Instructions, i => i.Operand is MethodReference mr && mr.Name == "set_material");
            Assert.Contains(restoreMethod.Body.Instructions, i => i.Operand is MethodReference mr && mr.Name == "set_uvRect");

            MethodDefinition? spawnLev = twists!.Methods.FirstOrDefault(m => m.Name == "SpawnLeviathanServer");
            MethodDefinition? tickLev = twists.Methods.FirstOrDefault(m => m.Name == "TickLeviathanServer");
            Assert.NotNull(spawnLev);
            Assert.NotNull(tickLev);

            Assert.Contains(spawnLev!.Body.Instructions, i => i.Operand is FieldReference fr && fr.Name == "m_movementSpeed");
            Assert.Contains(spawnLev.Body.Instructions, i => i.Operand is FieldReference fr && fr.Name == "m_maxSpeed");
            Assert.Contains(tickLev!.Body.Instructions, i => i.Operand is FieldReference fr && fr.Name == "m_movementSpeed");
            Assert.Contains(tickLev.Body.Instructions, i => i.Operand is FieldReference fr && fr.Name == "m_maxSpeed");
        }

        [Fact]
        public void CompiledAssembly_HasZeroGenericQueueZeroZNetIsDedicatedAndValidHoverables()
        {
            var (modPath, managedDir) = HookCheckTests.LocateArtifacts();
            using var resolver = new DefaultAssemblyResolver();
            resolver.AddSearchDirectory(managedDir);
            resolver.AddSearchDirectory(Path.GetDirectoryName(modPath)!);

            using var modAssembly = AssemblyDefinition.ReadAssembly(
                modPath,
                new ReaderParameters { AssemblyResolver = resolver, ReadSymbols = false });

            var queueViolations = new List<string>();
            var dedicatedViolations = new List<string>();
            var hoverableViolations = new List<string>();

            foreach (TypeDefinition type in EnumerateAllTypes(modAssembly.MainModule))
            {
                CheckNoGenericQueue(type.BaseType, $"{type.FullName} (BaseType)", queueViolations);
                foreach (FieldDefinition f in type.Fields)
                {
                    CheckNoGenericQueue(f.FieldType, $"{type.FullName}.{f.Name}", queueViolations);
                }

                foreach (PropertyDefinition p in type.Properties)
                {
                    CheckNoGenericQueue(p.PropertyType, $"{type.FullName}.{p.Name}", queueViolations);
                }

                if (!type.IsInterface && !type.IsAbstract && ImplementsInterfaceNamed(type, "Hoverable"))
                {
                    MethodDefinition? hoverText = FindZeroArgMethod(type, "GetHoverText");
                    MethodDefinition? hoverName = FindZeroArgMethod(type, "GetHoverName");
                    MethodDefinition? hoverOffset = FindZeroArgMethod(type, "GetHoverOffset");

                    if (hoverText == null || hoverText.ReturnType.FullName != "System.String")
                    {
                        hoverableViolations.Add($"{type.FullName}: missing string GetHoverText()");
                    }

                    if (hoverName == null || hoverName.ReturnType.FullName != "System.String")
                    {
                        hoverableViolations.Add($"{type.FullName}: missing string GetHoverName()");
                    }

                    if (hoverOffset == null || hoverOffset.ReturnType.FullName != "System.Single")
                    {
                        hoverableViolations.Add($"{type.FullName}: missing float GetHoverOffset()");
                    }
                }

                foreach (MethodDefinition method in type.Methods)
                {
                    string ctx = $"{type.FullName}.{method.Name}";
                    CheckNoGenericQueue(method.ReturnType, ctx, queueViolations);
                    foreach (ParameterDefinition param in method.Parameters)
                    {
                        CheckNoGenericQueue(param.ParameterType, $"{ctx}({param.Name})", queueViolations);
                    }

                    if (!method.HasBody)
                    {
                        continue;
                    }

                    foreach (VariableDefinition v in method.Body.Variables)
                    {
                        CheckNoGenericQueue(v.VariableType, $"{ctx}[local {v.Index}]", queueViolations);
                    }

                    foreach (Instruction instr in method.Body.Instructions)
                    {
                        switch (instr.Operand)
                        {
                            case TypeReference tr:
                                CheckNoGenericQueue(tr, $"{ctx} IL_{instr.Offset:X4}", queueViolations);
                                break;
                            case MethodReference mr:
                                CheckNoGenericQueue(mr.DeclaringType, $"{ctx} IL_{instr.Offset:X4}", queueViolations);
                                if (string.Equals(mr.DeclaringType?.Name, "ZNet", StringComparison.Ordinal) &&
                                    string.Equals(mr.Name, "IsDedicated", StringComparison.Ordinal))
                                {
                                    dedicatedViolations.Add($"{ctx} IL_{instr.Offset:X4} -> {mr.FullName}");
                                }
                                break;
                            case FieldReference fr:
                                CheckNoGenericQueue(fr.DeclaringType, $"{ctx} IL_{instr.Offset:X4}", queueViolations);
                                CheckNoGenericQueue(fr.FieldType, $"{ctx} IL_{instr.Offset:X4}", queueViolations);
                                break;
                        }
                    }
                }
            }

            Assert.Empty(queueViolations);
            Assert.Empty(dedicatedViolations);
            Assert.Empty(hoverableViolations);
        }

        private static IEnumerable<TypeDefinition> EnumerateAllTypes(ModuleDefinition module)
        {
            foreach (TypeDefinition t in module.Types)
            {
                yield return t;
                foreach (TypeDefinition nested in EnumerateNested(t))
                {
                    yield return nested;
                }
            }
        }

        private static IEnumerable<TypeDefinition> EnumerateNested(TypeDefinition parent)
        {
            foreach (TypeDefinition n in parent.NestedTypes)
            {
                yield return n;
                foreach (TypeDefinition deep in EnumerateNested(n))
                {
                    yield return deep;
                }
            }
        }

        private static void CheckNoGenericQueue(TypeReference? tr, string context, List<string> violations)
        {
            if (tr == null)
            {
                return;
            }

            if (tr is GenericInstanceType git)
            {
                CheckNoGenericQueue(git.ElementType, context, violations);
                foreach (TypeReference ga in git.GenericArguments)
                {
                    CheckNoGenericQueue(ga, context, violations);
                }

                return;
            }

            while (tr is TypeSpecification spec)
            {
                tr = spec.ElementType;
            }

            if (tr.FullName.StartsWith("System.Collections.Generic.Queue`1", StringComparison.Ordinal))
            {
                violations.Add($"{context} -> {tr.FullName}");
            }
        }

        private static TypeDefinition? TryResolveSameAssemblyBase(TypeDefinition cur)
        {
            if (cur.BaseType == null || cur.BaseType.Scope != cur.Module)
            {
                return null;
            }

            try
            {
                return cur.BaseType.Resolve();
            }
            catch (AssemblyResolutionException)
            {
                return null;
            }
        }

        private static bool ImplementsInterfaceNamed(TypeDefinition type, string interfaceName)
        {
            TypeDefinition? cur = type;
            while (cur != null)
            {
                if (cur.Interfaces.Any(i => string.Equals(i.InterfaceType.Name, interfaceName, StringComparison.Ordinal)))
                {
                    return true;
                }

                cur = TryResolveSameAssemblyBase(cur);
            }

            return false;
        }

        private static MethodDefinition? FindZeroArgMethod(TypeDefinition type, string methodName)
        {
            TypeDefinition? cur = type;
            while (cur != null)
            {
                MethodDefinition? found = cur.Methods.FirstOrDefault(m =>
                    string.Equals(m.Name, methodName, StringComparison.Ordinal) &&
                    m.Parameters.Count == 0);
                if (found != null)
                {
                    return found;
                }

                cur = TryResolveSameAssemblyBase(cur);
            }

            return null;
        }
    }
}
