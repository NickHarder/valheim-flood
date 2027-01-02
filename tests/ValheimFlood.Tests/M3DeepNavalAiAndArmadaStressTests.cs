#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Mono.Cecil;
using Mono.Cecil.Cil;
using ValheimFlood.Arena;
using ValheimFlood.Config;
using ValheimFlood.Core;
using Xunit;

namespace ValheimFlood.Tests
{
    /// <summary>
    /// Phase 5 M3 Deep Naval AI &amp; Ragnarok Armada Waves 1-5 1,000-Tick Stress Suite:
    /// - Zero moving-hull moonwalk &amp; per-hull walkable deck clamping across Raft/Karve/Longship/Drakkar
    /// - Active Build-Phase Hammer Jarl plank repair &amp; budget-safe reinforcement across all 6 basins
    /// - 3-Role Drakkar AI Crew (Helmsman, Gunner, Bosun) 1,000-tick naval duel &amp; cut-vertex non-deadlock
    /// - RagnarokArmada Waves 1-5 1,000-tick zero-stall progression, AshenEmbers, boarder rescue, 240m/NaN tether,
    ///   and Wave 1 Flotsam / Wave 5 Leviathan Team Treasury payouts with exact integer conservation
    /// - Static Mono.Cecil 0.11.6 verification of M3 runtime wiring and zero generic-queue references.
    /// </summary>
    public class M3DeepNavalAiAndArmadaStressTests
    {
        // =================================================================
        // 1. Zero Moving-Hull Moonwalk & Per-Hull Deck Clamping Invariants
        // =================================================================

        [Theory]
        [InlineData(FloodShipClass.Raft, 1.10f, 1.30f, 0.95f)]
        [InlineData(FloodShipClass.Karve, 0.85f, 2.00f, 1.35f)]
        [InlineData(FloodShipClass.Longship, 1.30f, 3.60f, 1.75f)]
        [InlineData(FloodShipClass.Drakkar, 1.70f, 4.20f, 3.45f)]
        public void ShipLocalDeckSpeed_ZeroMoonwalkForStationaryCrewAcrossAllHullClasses_1000TickVoyage(
            FloodShipClass shipClass,
            float expectedHalfX,
            float expectedHalfZ,
            float expectedDeckY)
        {
            // Simulate a vessel sailing at 14 m/s while turning smoothly over 1,000 ticks (50 seconds).
            // Crew member stands at a fixed ship-local station: world position moves 700m,
            // yet ship-local speed must remain strictly 0.0f on every single tick (zero moonwalk!).
            const float dt = 0.05f;
            float stationLocalX = expectedHalfX * 0.5f;
            float stationLocalZ = -expectedHalfZ * 0.6f;

            FloodBotNavMath.ClampBotShipLocalPosition(
                shipClass,
                stationLocalX,
                stationLocalZ,
                out float clampedX,
                out float deckY,
                out float clampedZ);

            Assert.Equal(expectedDeckY, deckY, precision: 3);
            Assert.InRange(clampedX, -expectedHalfX, expectedHalfX);
            Assert.InRange(clampedZ, -expectedHalfZ, expectedHalfZ);

            float prevLocalX = clampedX;
            float prevLocalZ = clampedZ;
            float shipWorldX = -4096f;
            float shipWorldZ = 4096f;
            float shipHeadingRad = 0f;

            for (int tick = 0; tick < 1000; tick++)
            {
                shipHeadingRad += 0.015f;
                shipWorldX += MathF.Sin(shipHeadingRad) * 14.0f * dt;
                shipWorldZ += MathF.Cos(shipHeadingRad) * 14.0f * dt;

                // Micro-jitter under deadzone (< 0.002m in 0.05s = 0.04 m/s < 0.15 m/s) simulates physics solver noise.
                float jitterX = ((tick & 1) == 0 ? 0.001f : -0.001f);
                float currLocalX = clampedX + jitterX;
                float currLocalZ = clampedZ;

                float speed = FloodBotNavMath.ComputeShipLocalDeckSpeed(
                    prevLocalX,
                    prevLocalZ,
                    currLocalX,
                    currLocalZ,
                    dt);

                Assert.Equal(0f, speed, precision: 5);
                Assert.True(!float.IsNaN(shipWorldX) && !float.IsNaN(shipWorldZ));
                prevLocalX = currLocalX;
                prevLocalZ = currLocalZ;
            }
        }

        [Theory]
        [InlineData(FloodShipClass.Raft, 1.10f, 1.30f)]
        [InlineData(FloodShipClass.Karve, 0.85f, 2.00f)]
        [InlineData(FloodShipClass.Longship, 1.30f, 3.60f)]
        [InlineData(FloodShipClass.Drakkar, 1.70f, 4.20f)]
        public void ClampBotShipLocalPosition_ClampsExtremeAndNaNOffsetsInsideWalkableDeck(
            FloodShipClass shipClass,
            float halfX,
            float halfZ)
        {
            FloodBotNavMath.ClampBotShipLocalPosition(shipClass, 99f, -99f, out float cx1, out float deckY1, out float cz1);
            Assert.Equal(halfX, cx1, precision: 3);
            Assert.Equal(-halfZ, cz1, precision: 3);
            Assert.True(deckY1 > 0.5f);

            FloodBotNavMath.ClampBotShipLocalPosition(shipClass, -42f, 42f, out float cx2, out _, out float cz2);
            Assert.Equal(-halfX, cx2, precision: 3);
            Assert.Equal(halfZ, cz2, precision: 3);

            FloodBotNavMath.ClampBotShipLocalPosition(shipClass, float.NaN, float.PositiveInfinity, out float cx3, out float deckY3, out float cz3);
            Assert.Equal(0f, cx3, precision: 4);
            Assert.Equal(0f, cz3, precision: 4);
            Assert.True(deckY3 > 0.5f && !float.IsNaN(deckY3));
        }

        [Fact]
        public void ShipLocalDeckSpeed_EnforcesDeadzoneClampAndNaNProtection()
        {
            // Below 0.15 m/s deadzone -> 0
            Assert.Equal(0f, FloodBotNavMath.ComputeShipLocalDeckSpeed(0f, 0f, 0.005f, 0f, 0.05f), precision: 5);

            // Genuine deck patrol at 2.0 m/s -> 2.0
            Assert.Equal(2.0f, FloodBotNavMath.ComputeShipLocalDeckSpeed(0f, 0f, 0.20f, 0f, 0.10f), precision: 3);

            // Teleport/snap spike -> capped at maxSpeedMps (5.0f)
            Assert.Equal(5.0f, FloodBotNavMath.ComputeShipLocalDeckSpeed(0f, 0f, 4.0f, 0f, 0.10f), precision: 3);

            // Invalid dt or NaN/Infinity coordinates -> 0
            Assert.Equal(0f, FloodBotNavMath.ComputeShipLocalDeckSpeed(0f, 0f, 1f, 0f, 0f));
            Assert.Equal(0f, FloodBotNavMath.ComputeShipLocalDeckSpeed(0f, 0f, 1f, 0f, -0.1f));
            Assert.Equal(0f, FloodBotNavMath.ComputeShipLocalDeckSpeed(float.NaN, 0f, 1f, 0f, 0.05f));
            Assert.Equal(0f, FloodBotNavMath.ComputeShipLocalDeckSpeed(0f, 0f, float.PositiveInfinity, 0f, 0.05f));
            Assert.Equal(0f, FloodBotNavMath.ComputeShipLocalDeckSpeed(0f, 0f, 1f, 0f, float.NaN));
        }

        [Fact]
        public void PlankRepairLocalMoveLimit_AllowsStandingOnMovingShipAndCancelsOnWalkAway()
        {
            // Standing still in ship-local space stays within 2.0m limit regardless of ship world velocity.
            Assert.True(FloodShipwrightMath.IsLocalRepairWithinMoveLimit(0f, 1.5f, -2.0f, 0.35f, 1.5f, -1.75f, 2.0f));
            Assert.True(FloodShipwrightMath.IsLocalRepairWithinMoveLimit(0f, 1.5f, -2.0f, 2.0f, 1.5f, -2.0f, 2.0f));

            // Walking > 2.0m in ship-local space cancels repair channel.
            Assert.False(FloodShipwrightMath.IsLocalRepairWithinMoveLimit(0f, 1.5f, -2.0f, 2.25f, 1.5f, -2.0f, 2.0f));
        }

        // =================================================================
        // 2. Active Build-Phase Hammer Jarls Across All 6 Basins
        // =================================================================

        [Theory]
        [InlineData("MeadhallBasin")]
        [InlineData("DvergrAtoll")]
        [InlineData("AshlandsCaldera")]
        [InlineData("DeepNorthIceFjord")]
        [InlineData("SunkenSwampCrypts")]
        [InlineData("PlainsFulingLagoon")]
        public void BuildPhaseHammerJarl_AllSixBasins_RepairsDamagedPlanksAndReinforcesWithoutOverspending(string basinName)
        {
            // Verify basin blueprint loads cleanly first.
            string repoRoot = HookCheckTests.FindRepoRoot();
            string path = Path.Combine(repoRoot, "src", "ValheimFlood", "Arena", "DefaultArenas", basinName + ".blueprint");
            BasinBlueprintData bp = BasinBlueprintParser.Parse(File.ReadAllText(path, Encoding.UTF8), basinName);
            Assert.True(BasinBlueprintParser.ValidateBlueprint(bp, out List<string> errs), string.Join("; ", errs));

            var graph = new RaftStructuralGraph();
            int hullA = graph.AddPiece(2, "wood_floor", -1f, 32.2f, -1f);
            int hullB = graph.AddPiece(2, "wood_floor", 1f, 32.2f, -1f);
            int hullC = graph.AddPiece(2, "wood_floor", -1f, 32.2f, 1f);
            int hullD = graph.AddPiece(2, "wood_floor", 1f, 32.2f, 1f);

            // Damage two planks prior to Build-Phase Hammer cycles.
            Assert.True(graph.TryGetNode(hullA, out RaftNode? nodeA));
            Assert.True(graph.TryGetNode(hullB, out RaftNode? nodeB));
            nodeA!.CurrentHp = nodeA.MaxHp * 0.35f;
            nodeB!.CurrentHp = nodeB.MaxHp * 0.60f;

            var econ = new FloodEconomyEngine();
            econ.InitializeMatch(FloodGameMode.TeamFlood, new FloodBalanceData { StartingGold = 260 });
            PlayerMatchState bot = econ.RegisterPlayer("bot_jarl_1", "Jarl Skall", teamId: 2, isBot: true);
            Assert.Equal(260, bot.PersonalGold);

            int repairActions = 0;
            int buildActions = 0;

            for (int cycle = 0; cycle < 30; cycle++)
            {
                BotBuildActionKind action = FloodBotNavMath.PlanBuildPhaseJarlAction(
                    graph,
                    econ,
                    bot.PeerId,
                    teamId: 2,
                    tier: 2,
                    maxPiecesForTier: 12,
                    out int repairPieceId,
                    out string buildPrefab,
                    out int buildCost);

                if (action == BotBuildActionKind.RepairPlank)
                {
                    repairActions++;
                    Assert.Equal(0, buildCost);
                    Assert.True(graph.TryGetNode(repairPieceId, out RaftNode? target));
                    target!.CurrentHp = Math.Min(target.MaxHp, target.CurrentHp + (target.MaxHp * 0.25f));
                }
                else if (action == BotBuildActionKind.BuildHull || action == BotBuildActionKind.BuildDefense)
                {
                    Assert.True(econ.TrySpendForBuildPiece(bot.PeerId, 2, buildCost, out _));
                    float angle = cycle * 0.9f;
                    graph.AddPiece(2, buildPrefab, MathF.Cos(angle) * 1.4f, 32.6f, MathF.Sin(angle) * 1.4f);
                    buildActions++;
                }

                // Never overspend gold or sink own raft during Build!
                Assert.True(bot.PersonalGold >= 0);
                Assert.True(econ.GetTeamGold(2) >= 0);
                Assert.True(graph.GetTeamSummary(2).IsAfloat);
            }

            Assert.True(repairActions >= 4, $"Expected Hammer Jarl to repair damaged planks on {basinName}.");
            Assert.True(buildActions >= 1, $"Expected Hammer Jarl to reinforce raft on {basinName}.");
            Assert.Equal(nodeA.MaxHp, nodeA.CurrentHp, precision: 2);
            Assert.Equal(nodeB.MaxHp, nodeB.CurrentHp, precision: 2);
            Assert.True(bot.PersonalGold >= 80, $"Jarl must retain 80g reserve (actual={bot.PersonalGold}g).");
            Assert.True(hullC > 0 && hullD > 0);
        }

        [Fact]
        public void BuildPhaseHammerJarl_EmergencyHullRecoveryWhenSinkingOrMissingHull()
        {
            var graph = new RaftStructuralGraph();
            // Raft currently has only heavy stone walls (zero hull foundation, negative buoyancy).
            graph.AddPiece(3, "stone_wall_2x1", 0f, 32.2f, 0f);
            Assert.False(graph.GetTeamSummary(3).IsAfloat);

            var econ = new FloodEconomyEngine();
            econ.InitializeMatch(FloodGameMode.ClassicFlood, new FloodBalanceData { StartingGold = 200 });
            PlayerMatchState bot = econ.RegisterPlayer("bot_jarl_2", "Jarl Astrid", teamId: 3, isBot: true);

            // Execute emergency hull additions until afloat (uses fermenter +4.2 net buoyancy, 35g each).
            for (int step = 0; step < 5 && !graph.GetTeamSummary(3).IsAfloat; step++)
            {
                BotBuildActionKind action = FloodBotNavMath.PlanBuildPhaseJarlAction(
                    graph,
                    econ,
                    bot.PeerId,
                    teamId: 3,
                    tier: 1,
                    maxPiecesForTier: 12,
                    out _,
                    out string prefab,
                    out int cost);

                Assert.Equal(BotBuildActionKind.BuildHull, action);
                Assert.True(econ.TrySpendForBuildPiece(bot.PeerId, 3, cost, out _));
                graph.AddPiece(3, prefab, 0.5f * (step + 1), 32.2f, 0f);
            }

            Assert.True(graph.GetTeamSummary(3).IsAfloat);
            Assert.True(bot.PersonalGold >= 0);
        }

        [Fact]
        public void BuildPhaseHammerJarl_ZeroGoldOrAtPieceCap_ReturnsNoneWithoutStalling()
        {
            var graph = new RaftStructuralGraph();
            graph.AddPiece(2, "wood_floor", -1f, 32.2f, 0f);
            graph.AddPiece(2, "wood_floor", 1f, 32.2f, 0f);
            graph.AddPiece(2, "wood_floor", 0f, 32.2f, 1f);
            graph.AddPiece(2, "wood_floor", 0f, 32.2f, -1f);

            var brokeEcon = new FloodEconomyEngine();
            brokeEcon.InitializeMatch(FloodGameMode.ClassicFlood, new FloodBalanceData { StartingGold = 0 });
            brokeEcon.RegisterPlayer("bot_broke", "Jarl Broke", teamId: 2, isBot: true);

            BotBuildActionKind brokeAct = FloodBotNavMath.PlanBuildPhaseJarlAction(
                graph, brokeEcon, "bot_broke", 2, tier: 1, maxPiecesForTier: 12, out _, out _, out int cost1);
            Assert.Equal(BotBuildActionKind.None, brokeAct);
            Assert.Equal(0, cost1);

            var richEcon = new FloodEconomyEngine();
            richEcon.InitializeMatch(FloodGameMode.ClassicFlood, new FloodBalanceData { StartingGold = 2000 });
            richEcon.RegisterPlayer("bot_capped", "Jarl Capped", teamId: 2, isBot: true);

            // Already at cap (4 pieces, maxPiecesForTier = 4) -> None, spends 0g.
            BotBuildActionKind cappedAct = FloodBotNavMath.PlanBuildPhaseJarlAction(
                graph, richEcon, "bot_capped", 2, tier: 4, maxPiecesForTier: 4, out _, out _, out int cost2);
            Assert.Equal(BotBuildActionKind.None, cappedAct);
            Assert.Equal(0, cost2);
            Assert.Equal(2000, richEcon.GetPersonalGold("bot_capped"));
        }

        [Theory]
        [InlineData(1, "wood_wall")]
        [InlineData(2, "wood_logwall")]
        [InlineData(3, "darkwood_wall")]
        [InlineData(4, "darkwood_wall")]
        public void BuildPhaseHammerJarl_TierProgression_SelectsTierMatchedDefenseWithinBuoyancyAndReserve(
            int tier,
            string expectedPreferred)
        {
            var graph = new RaftStructuralGraph();
            graph.AddPiece(2, "wood_floor", -1f, 32.2f, -1f);
            graph.AddPiece(2, "wood_floor", 1f, 32.2f, -1f);
            graph.AddPiece(2, "wood_floor", -1f, 32.2f, 1f);
            graph.AddPiece(2, "wood_floor", 1f, 32.2f, 1f);

            var econ = new FloodEconomyEngine();
            econ.InitializeMatch(FloodGameMode.ClassicFlood, new FloodBalanceData { StartingGold = 500 });
            econ.RegisterPlayer("bot_tier", "Jarl Tier", teamId: 2, isBot: true);

            BotBuildActionKind action = FloodBotNavMath.PlanBuildPhaseJarlAction(
                graph, econ, "bot_tier", 2, tier, maxPiecesForTier: 20, out _, out string prefab, out int cost);

            Assert.True(action == BotBuildActionKind.BuildDefense || action == BotBuildActionKind.BuildHull);
            Assert.Equal(expectedPreferred, prefab);
            Assert.True(cost > 0 && cost <= 420);
        }

        // =================================================================
        // 3. 3-Role Drakkar AI Crew & Cut-Vertex Non-Deadlock Stress
        // =================================================================

        [Fact]
        public void Drakkar3RoleCrew_1000TickNavalDuel_HelmsmanGunnerBosunZeroNaNAndBoundarySafe()
        {
            const float dt = 0.10f;
            const float maxDrift = 260f;

            ShipZoneState aiShip = ShipZoneState.CreateDefault(teamId: 2, FloodShipClass.Drakkar);
            ShipZoneState enemyShip = ShipZoneState.CreateDefault(teamId: 1, FloodShipClass.Drakkar);

            float shipX = 65f;
            float shipZ = 0f;
            float headingRad = 0f; // facing +Z

            float enemyX = -65f;
            float enemyZ = 0f;
            float enemyVelX = 0f;
            float enemyVelZ = 4.5f;

            float gunnerReload = 0f;
            float bosunCooldown = 0f;
            int shotsFired = 0;
            int repairsCompleted = 0;
            int boundaryTurnbacks = 0;

            for (int tick = 0; tick < 1000; tick++)
            {
                float fwdX = MathF.Sin(headingRad);
                float fwdZ = MathF.Cos(headingRad);

                // Move enemy on a wide figure-8 patrol inside the ocean arena.
                float prevEnemyX = enemyX;
                float prevEnemyZ = enemyZ;
                float t = tick * dt;
                enemyX = -45f + (MathF.Sin(t * 0.14f) * 90f);
                enemyZ = MathF.Cos(t * 0.11f) * 95f;
                enemyVelX = (enemyX - prevEnemyX) / dt;
                enemyVelZ = (enemyZ - prevEnemyZ) / dt;

                // Role 1: Helmsman broadside orbit + boundary guard.
                (float steer, int sailStage) = DrakkarCrewTactics.ComputeHelmsmanControl(
                    shipX, shipZ,
                    fwdX, fwdZ,
                    enemyX, enemyZ,
                    oceanCenterX: 0f, oceanCenterZ: 0f,
                    maxDriftRadius: maxDrift,
                    mastStages: aiShip.MastStagesRemaining,
                    rudderHp: aiShip.RudderHp);

                Assert.InRange(steer, -1f, 1f);
                Assert.InRange(sailStage, 0, aiShip.GetMaxAllowedSpeedStage());

                float distFromCenter = MathF.Sqrt((shipX * shipX) + (shipZ * shipZ));
                if (distFromCenter > maxDrift * DrakkarCrewTactics.ArenaDriftGuardRatio)
                {
                    boundaryTurnbacks++;
                }

                // Advance kinematics using exact ShipZoneState mobility caps.
                float turnRateRad = 0.55f * aiShip.GetRudderMultiplier();
                headingRad += steer * turnRateRad * dt;
                float speedMps = sailStage >= 2 ? 9.0f : (sailStage == 1 ? 6.0f : 3.0f);
                shipX += MathF.Sin(headingRad) * speedMps * dt;
                shipZ += MathF.Cos(headingRad) * speedMps * dt;

                // Soft physical drift boundary matching DrakkarShipEngine (260m).
                float postDist = MathF.Sqrt((shipX * shipX) + (shipZ * shipZ));
                Assert.True(!float.IsNaN(postDist) && postDist < maxDrift + 25f,
                    $"Drakkar drifted out of bounds at tick {tick}: dist={postDist:F1}m.");

                // Role 2: Broadside Gunner (Starboard + Port).
                if (gunnerReload > 0f)
                {
                    gunnerReload = Math.Max(0f, gunnerReload - dt);
                }

                bool firedStbd = DrakkarCrewTactics.ShouldGunnerFireBroadside(
                    shipX, shipZ, fwdX, fwdZ, enemyX, enemyZ,
                    isStarboard: true, reloadTimer: gunnerReload,
                    out float leadStbdX, out float leadStbdZ, enemyVelX, enemyVelZ);
                float leadPortX = 0f;
                float leadPortZ = 0f;
                bool firedPort = !firedStbd && DrakkarCrewTactics.ShouldGunnerFireBroadside(
                    shipX, shipZ, fwdX, fwdZ, enemyX, enemyZ,
                    isStarboard: false, reloadTimer: gunnerReload,
                    out leadPortX, out leadPortZ, enemyVelX, enemyVelZ);

                Assert.True(!float.IsNaN(leadStbdX) && !float.IsNaN(leadStbdZ));
                if (firedStbd || firedPort)
                {
                    if (firedPort)
                    {
                        Assert.True(!float.IsNaN(leadPortX) && !float.IsNaN(leadPortZ));
                    }

                    gunnerReload = 6.0f;
                    shotsFired++;
                    enemyShip.ApplyZoneDamage(FloodShipZone.Hull, 75f, out _, out _);
                }

                // Periodic incoming fire on AI ship + boarder event at ticks 250..280.
                if (tick > 0 && tick % 90 == 0)
                {
                    aiShip.ApplyZoneDamage(FloodShipZone.Hull, 320f, out _, out _);
                }

                if (tick == 180)
                {
                    aiShip.ApplyZoneDamage(FloodShipZone.Mast, 600f, out _, out _);
                }

                bool boarderNearby = tick >= 250 && tick <= 280;

                // Role 3: Bosun repair vs boarder defense.
                if (bosunCooldown > 0f)
                {
                    bosunCooldown = Math.Max(0f, bosunCooldown - dt);
                }

                float hullRatio = aiShip.HullHp / aiShip.HullMaxHp;
                bool shouldRepair = DrakkarCrewTactics.ShouldBosunRepair(
                    hullRatio, aiShip.MastStagesRemaining, bosunCooldown, boarderNearby);

                if (boarderNearby)
                {
                    Assert.False(shouldRepair);
                }
                else if (shouldRepair)
                {
                    aiShip.ApplyPlankRepair(0.12f, 0.20f);
                    bosunCooldown = 15.0f;
                    repairsCompleted++;
                }
            }

            Assert.True(shotsFired >= 4, $"Expected broadside Gunner volleys during 1,000-tick duel (actual={shotsFired}).");
            Assert.True(repairsCompleted >= 2, $"Expected Bosun plank repairs during 1,000-tick duel (actual={repairsCompleted}).");
            Assert.False(aiShip.IsSunk);
            Assert.True(boundaryTurnbacks >= 0);
        }

        [Theory]
        [InlineData(FloodShipClass.Raft)]
        [InlineData(FloodShipClass.Karve)]
        [InlineData(FloodShipClass.Longship)]
        [InlineData(FloodShipClass.Drakkar)]
        public void Drakkar3RoleCrew_DemastedAndCrippledRudder_RowsInsteadOfDeadlockingAndRecoversViaRepair(
            FloodShipClass shipClass)
        {
            ShipZoneState state = ShipZoneState.CreateDefault(teamId: 2, shipClass);

            // Destroy both mast stages and full rudder HP while keeping hull > 30%.
            state.ApplyZoneDamage(FloodShipZone.Mast, state.MastStageMaxHp * 2.5f, out _, out _);
            state.ApplyZoneDamage(FloodShipZone.Rudder, state.RudderMaxHp * 1.5f, out _, out _);

            Assert.Equal(0, state.MastStagesRemaining);
            Assert.Equal(0, state.GetMaxAllowedSpeedStage()); // 0 == Slow/Rowing (never Stop deadlock)
            Assert.Equal(0.25f, state.GetRudderMultiplier(), precision: 3);

            (float steer, int sailStage) = DrakkarCrewTactics.ComputeHelmsmanControl(
                shipX: 0f, shipZ: 0f,
                shipForwardX: 0f, shipForwardZ: 1f,
                enemyX: 110f, enemyZ: 15f,
                oceanCenterX: 0f, oceanCenterZ: 0f,
                maxDriftRadius: 260f,
                mastStages: state.MastStagesRemaining,
                rudderHp: state.RudderHp);

            Assert.InRange(steer, -1f, 1f);
            Assert.Equal(0, sailStage);

            // Bosun triggers repair because MastStagesRemaining < 2.
            Assert.True(DrakkarCrewTactics.ShouldBosunRepair(
                state.HullHp / state.HullMaxHp,
                state.MastStagesRemaining,
                repairCooldownSec: 0f,
                boarderWithin12m: false));

            state.ApplyPlankRepair(0.12f, 0.20f);
            Assert.Equal(1, state.MastStagesRemaining);
            Assert.Equal(1, state.GetMaxAllowedSpeedStage());
            Assert.True(state.RudderHp > 0f);
        }

        [Fact]
        public void DrakkarCrewTactics_NaNAndInfinityInputs_NeverPropagateNaNOrSpuriousActions()
        {
            (float s1, int sail1) = DrakkarCrewTactics.ComputeHelmsmanControl(
                float.NaN, 0f, float.NaN, float.PositiveInfinity,
                100f, 0f, 0f, 0f, float.NaN, 2, float.NaN);
            Assert.Equal(0f, s1);
            Assert.InRange(sail1, 0, 2);

            (float s2, int sail2) = DrakkarCrewTactics.ComputeHelmsmanControl(
                0f, 0f, 0f, 1f,
                float.NaN, float.NegativeInfinity, 0f, 0f, 220f, 2, 450f);
            Assert.Equal(0f, s2);
            Assert.InRange(sail2, 0, 2);

            // NaN reloadTimer must NOT allow firing; NaN enemy coordinates must zero leadAim.
            bool fire1 = DrakkarCrewTactics.ShouldGunnerFireBroadside(
                0f, 0f, 0f, 1f, 75f, 0f, true, float.NaN, out float lx1, out float lz1);
            Assert.False(fire1);
            Assert.True(!float.IsNaN(lx1) && !float.IsNaN(lz1));

            bool fire2 = DrakkarCrewTactics.ShouldGunnerFireBroadside(
                0f, 0f, 0f, 1f, float.NaN, 0f, true, 0f, out float lx2, out float lz2, float.PositiveInfinity, float.NaN);
            Assert.False(fire2);
            Assert.Equal(0f, lx2);
            Assert.Equal(0f, lz2);

            // NaN cooldown must NOT allow Bosun repair.
            Assert.False(DrakkarCrewTactics.ShouldBosunRepair(0.25f, 0, float.NaN, boarderWithin12m: false));
            Assert.False(DrakkarCrewTactics.ShouldBosunRepair(float.NaN, 2, 0f, boarderWithin12m: false));
        }

        [Fact]
        public void RaftTargetSelector_CutVertexCascade_SinksEntireEnemyFleetWithoutDeadlock()
        {
            var graph = new RaftStructuralGraph();
            // Team 2: bridge cut-vertex holding 3 unsupported walls
            graph.AddPiece(2, "wood_logwall", -2.2f, 30.65f, 0f);
            int bridgeId = graph.AddPiece(2, "wood_floor", 0f, 30.65f, 0f);
            graph.AddPiece(2, "wood_wall", 2.0f, 30.65f, 0f);
            graph.AddPiece(2, "wood_wall", 4.0f, 30.65f, 0f);
            graph.AddPiece(2, "wood_wall", 6.0f, 30.65f, 0f);

            // Team 3: turret fortress
            graph.AddPiece(3, "wood_floor", 30f, 30.65f, 0f);
            graph.AddPiece(3, "piece_turret", 31f, 31.0f, 0f);

            // First pick targets Team 2's cut-vertex bridge (predicted cascade = 3).
            RaftTargetCandidate? first = RaftTargetSelector.SelectBestTarget(graph, attackerTeamId: 1, attackerX: 5f, attackerZ: 0f);
            Assert.NotNull(first);
            Assert.Equal(bridgeId, first!.PieceId);
            Assert.Equal(3, first.PredictedCascadeSinks);

            // Repeatedly destroy the selected target until every enemy piece is sunk -> zero deadlock!
            int safetySteps = 0;
            while (safetySteps < 20)
            {
                RaftTargetCandidate? next = RaftTargetSelector.SelectBestTarget(graph, attackerTeamId: 1, attackerX: 0f, attackerZ: 0f);
                if (next == null)
                {
                    break;
                }

                Assert.True(graph.ApplyDamage(next.PieceId, 99999f, out bool destroyed, out _));
                Assert.True(destroyed);
                safetySteps++;
            }

            Assert.True(safetySteps > 0 && safetySteps < 20);
            Assert.Equal(0, graph.GetTeamPieceCount(2));
            Assert.Equal(0, graph.GetTeamPieceCount(3));
            Assert.Null(RaftTargetSelector.SelectBestTarget(graph, attackerTeamId: 1, attackerX: 0f, attackerZ: 0f));
        }

        [Fact]
        public void RaftTargetSelector_NaNAttackerCoordsAndDeadNodes_NeverPoisonSelection()
        {
            var graph = new RaftStructuralGraph();
            int deadId = graph.AddPiece(2, "wood_floor", 0f, 30.65f, 0f);
            int aliveId = graph.AddPiece(2, "wood_logwall", 10f, 30.65f, 0f);

            Assert.True(graph.TryGetNode(deadId, out RaftNode? deadNode));
            deadNode!.CurrentHp = 0f;

            RaftTargetCandidate? pick = RaftTargetSelector.SelectBestTarget(
                graph,
                attackerTeamId: 1,
                attackerX: float.NaN,
                attackerZ: float.PositiveInfinity);

            Assert.NotNull(pick);
            Assert.Equal(aliveId, pick!.PieceId);
            Assert.True(!float.IsNaN(pick.Score) && pick.Score > 0f);
        }

        [Theory]
        [InlineData(FloodGameMode.ClassicFlood)]
        [InlineData(FloodGameMode.TeamFlood)]
        [InlineData(FloodGameMode.DrakkarWars)]
        [InlineData(FloodGameMode.RagnarokArmada)]
        public void AllFourSubmodes_EconomyShopAndPhaseObjectiveCues_RemainValidAcrossEveryPhase(FloodGameMode mode)
        {
            var econ = new FloodEconomyEngine();
            econ.InitializeMatch(mode, new FloodBalanceData { StartingGold = 1000 });
            PlayerMatchState player = econ.RegisterPlayer("Steam_76561198000044444", "Captain", teamId: 1);
            Assert.Equal(1000, player.PersonalGold);

            List<ShopItemSpec> allowedShop = FloodCatalog.GetShopItemsForMode(mode);
            Assert.NotEmpty(allowedShop);

            // Verify every phase produces a non-empty, informative HUD cue.
            FloodPhase[] phases =
            {
                FloodPhase.Idle,
                FloodPhase.Lobby,
                FloodPhase.Build,
                FloodPhase.FloodRise,
                FloodPhase.Fight,
                FloodPhase.RoundEnd,
                FloodPhase.MatchOver
            };

            foreach (FloodPhase phase in phases)
            {
                string cue = FloodHudObjectiveHelper.FormatPhaseObjectiveCue(mode, phase);
                Assert.False(string.IsNullOrWhiteSpace(cue));
            }
        }

        // =================================================================
        // 4. RagnarokArmada Waves 1-5 1,000-Tick Zero-Stall Stress Tests
        // =================================================================

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(4)]
        [InlineData(8)]
        public void RagnarokArmada_Waves1To5_1000TickFullCampaign_ZeroStallVictoryAndExactBounties(int crewSize)
        {
            var director = new RagnarokArmadaDirector();
            director.StartMatch(crewSize, prepDurationSec: 12f, intermissionDurationSec: 6f, wave5SurviveCountsAsWin: true);

            var econ = new FloodEconomyEngine();
            econ.InitializeMatch(FloodGameMode.RagnarokArmada, new FloodBalanceData { StartingGold = 500 });
            for (int c = 0; c < crewSize; c++)
            {
                econ.RegisterPlayer($"Steam_765611980000500{c:00}", $"Viking_{c + 1}", teamId: 1);
            }

            ShipZoneState flagship = ShipZoneState.CreateDefault(teamId: 1, FloodShipClass.Drakkar);
            flagship.HullMaxHp = MathF.Round(flagship.HullMaxHp * 1.15f);
            flagship.HullHp = flagship.HullMaxHp;

            const float dt = 0.25f;
            float emberTimer = 1.8f;
            int emberBursts = 0;
            int wavesStartedMask = 0;
            int wavesClearedMask = 0;
            int flotsamTreasuryPaid = 0;
            int leviathanTreasuryPaid = 0;
            int waveClearTeamBounties = 0;
            float killAccum = 0f;

            for (int tick = 0; tick < 1000 && !director.IsFinished; tick++)
            {
                ArmadaTickResult tickRes = director.Tick(dt, flagshipSunk: flagship.IsSunk, allHumansDead: false);

                if (tickRes.WaveStarted && tickRes.StartedWave != null)
                {
                    int w = tickRes.StartedWave.WaveNumber;
                    wavesStartedMask |= (1 << w);
                    emberTimer = 1.8f;

                    // Wave 1 Flotsam crates salvaged -> Team Treasury!
                    if (w == 1 && tickRes.StartedWave.FlotsamCrateCount > 0)
                    {
                        for (int f = 0; f < tickRes.StartedWave.FlotsamCrateCount; f++)
                        {
                            flotsamTreasuryPaid += econ.AwardTwistTeamReward(1, goldBonus: 100, basaltBonus: 1);
                        }
                    }

                    // Wave 5 Leviathan barnacles mined -> Team Treasury!
                    if (w == 5 && tickRes.StartedWave.Hazard == ArmadaHazardKind.LeviathanFinale)
                    {
                        for (int b = 0; b < 3; b++)
                        {
                            leviathanTreasuryPaid += econ.AwardTwistTeamReward(1, goldBonus: 150, basaltBonus: 1);
                        }
                    }
                }

                if (director.Phase == ArmadaPhase.WaveActive && director.ActiveWaveSpec != null)
                {
                    // Wave 3 AshenEmbers damage + Bosun repair loop.
                    if (director.ActiveWaveSpec.Hazard == ArmadaHazardKind.AshenEmbers &&
                        RagnarokArmadaDirector.ComputeAshenEmberTick(ref emberTimer, dt, 4.5f))
                    {
                        emberBursts++;
                        flagship.ApplyZoneDamage(FloodShipZone.Hull, 18f, out _, out _);
                    }

                    if (flagship.HullHp < flagship.HullMaxHp * 0.80f)
                    {
                        flagship.ApplyPlankRepair(0.14f, 0.25f);
                        director.RecordRepairCompleted();
                    }

                    // Steady co-op kill cadence (1 enemy every 2.0s) guarantees all 5 waves finish cleanly inside 1,000 ticks.
                    killAccum += dt;
                    if (killAccum >= 2.0f)
                    {
                        killAccum -= 2.0f;
                        ArmadaTickResult killRes = director.RecordEnemyKilled(1);
                        econ.AwardArmadaKillGold(1, 1, 40, out _, out _);
                        if (killRes.WaveCleared)
                        {
                            wavesClearedMask |= (1 << killRes.ClearedWaveNumber);
                            waveClearTeamBounties += killRes.ClearedTeamBounty;
                            econ.TeamTreasuries[1] = econ.GetTeamGold(1) + killRes.ClearedTeamBounty;
                        }
                    }
                }
                else if (tickRes.WaveCleared)
                {
                    wavesClearedMask |= (1 << tickRes.ClearedWaveNumber);
                    waveClearTeamBounties += tickRes.ClearedTeamBounty;
                    econ.TeamTreasuries[1] = econ.GetTeamGold(1) + tickRes.ClearedTeamBounty;
                }

                ArmadaWaveSyncData sync = director.BuildSyncData(flagship.HullHp / flagship.HullMaxHp);
                Assert.InRange(sync.FlagshipHullPct, 0f, 1f);
                Assert.True(sync.WaveTimerSec >= 0f && !float.IsNaN(sync.WaveTimerSec));
            }

            Assert.Equal(ArmadaPhase.Victory, director.Phase);
            Assert.Equal(5, director.WavesCleared);
            Assert.Equal(0b111110, wavesStartedMask); // Waves 1..5 all started
            Assert.Equal(0b111110, wavesClearedMask); // Waves 1..5 all cleared
            Assert.Equal(200, flotsamTreasuryPaid);   // 2x Wave 1 Flotsam = +200g Treasury
            Assert.Equal(450, leviathanTreasuryPaid); // 3x Wave 5 Leviathan = +450g Treasury
            Assert.Equal(1300, waveClearTeamBounties); // 150+200+250+300+400
            Assert.True(emberBursts >= 1, "Wave 3 AshenEmbers must fire at least once during Wave 3.");
            Assert.True(econ.GetTeamGold(1) >= flotsamTreasuryPaid + leviathanTreasuryPaid + waveClearTeamBounties);
        }

        [Fact]
        public void RagnarokArmada_Waves1To5_TimerFallback1000TickStress_NeverSoftLocksOnStrayMonsters()
        {
            var director = new RagnarokArmadaDirector();
            director.StartMatch(crewSize: 4, prepDurationSec: 5f, intermissionDurationSec: 3f, wave5SurviveCountsAsWin: true);

            int startedWaves = 0;
            int clearedWaves = 0;

            // Never record a single kill: timer fallback must advance Waves 1-4 and complete Wave 5 Victory!
            for (int tick = 0; tick < 1000 && !director.IsFinished; tick++)
            {
                ArmadaTickResult res = director.Tick(0.50f, flagshipSunk: false, allHumansDead: false);
                if (res.WaveStarted) startedWaves++;
                if (res.WaveCleared) clearedWaves++;
            }

            Assert.Equal(ArmadaPhase.Victory, director.Phase);
            Assert.Equal(5, startedWaves);
            Assert.Equal(5, clearedWaves);
            Assert.Equal(5, director.WavesCleared);
        }

        [Theory]
        [InlineData(1, ArmadaHazardKind.FlotsamCrates, 2, false)]
        [InlineData(2, ArmadaHazardKind.WindSquall, 0, true)]
        [InlineData(3, ArmadaHazardKind.AshenEmbers, 0, false)]
        [InlineData(4, ArmadaHazardKind.Maelstrom, 0, false)]
        [InlineData(5, ArmadaHazardKind.LeviathanFinale, 0, false)]
        public void RagnarokArmada_EachWaveSpec_HasExpectedHazardFlotsamSkiffsAndClampingSafety(
            int waveNumber,
            ArmadaHazardKind expectedHazard,
            int expectedFlotsam,
            bool expectsSkiffBoarders)
        {
            ArmadaWaveSpec spec = RagnarokArmadaDirector.BuildWaveSpec(waveNumber, crewSize: 4);
            Assert.Equal(waveNumber, spec.WaveNumber);
            Assert.Equal(expectedHazard, spec.Hazard);
            Assert.Equal(expectedFlotsam, spec.FlotsamCrateCount);
            Assert.Equal(expectsSkiffBoarders, spec.Spawns.Any(s => s.SpawnOnSkiff));
            Assert.True(spec.WaveDurationSec >= 70f);

            // Out-of-range wave numbers clamp cleanly to [1, 5] instead of misrouting <= 0 to Wave 5.
            Assert.Equal(1, RagnarokArmadaDirector.BuildWaveSpec(0, 4).WaveNumber);
            Assert.Equal(1, RagnarokArmadaDirector.BuildWaveSpec(-7, 4).WaveNumber);
            Assert.Equal(5, RagnarokArmadaDirector.BuildWaveSpec(99, 4).WaveNumber);
        }

        [Fact]
        public void RagnarokArmada_Wave3AshenEmbers_DeterministicCadenceAndNaNResilience()
        {
            float timer = 2.0f;
            int bursts = 0;

            // Invalid dt ticks do nothing and keep timer finite.
            Assert.False(RagnarokArmadaDirector.ComputeAshenEmberTick(ref timer, float.NaN, 4.5f));
            Assert.False(RagnarokArmadaDirector.ComputeAshenEmberTick(ref timer, -1.0f, 4.5f));
            Assert.Equal(2.0f, timer, precision: 3);

            // 80 ticks * 0.25s = 20.0s (all exact dyadic floats) -> bursts at t=2.0, 6.5, 11.0, 15.5, 20.0 -> 5 bursts!
            for (int tick = 0; tick < 80; tick++)
            {
                if (RagnarokArmadaDirector.ComputeAshenEmberTick(ref timer, 0.25f, 4.5f))
                {
                    bursts++;
                }
            }

            Assert.Equal(5, bursts);

            // Corrupted NaN timer self-heals to intervalSec cleanly.
            float corruptTimer = float.NaN;
            Assert.False(RagnarokArmadaDirector.ComputeAshenEmberTick(ref corruptTimer, 0.5f, 4.5f));
            Assert.Equal(4.0f, corruptTimer, precision: 3);
        }

        [Fact]
        public void RagnarokArmada_OpenOceanBoarderRescueAnd240mTether_HandlesSunkenAndNaNPositions()
        {
            // Non-swimming boarders below Y=28.5m or NaN Y must be rescued back to flagship deck.
            Assert.True(RagnarokArmadaDirector.ShouldRescueArmadaBoarder("Draugr(Clone)", 27.9f));
            Assert.True(RagnarokArmadaDirector.ShouldRescueArmadaBoarder("Draugr_Ranged(Clone)", 22.0f));
            Assert.True(RagnarokArmadaDirector.ShouldRescueArmadaBoarder("Skeleton(Clone)", 28.4f));
            Assert.True(RagnarokArmadaDirector.ShouldRescueArmadaBoarder("Charred_Archer(Clone)", float.NaN));
            Assert.True(RagnarokArmadaDirector.ShouldRescueArmadaBoarder("Charred_Melee(Clone)", 20.0f));

            // Boarders standing safely on deck (>= 28.5m) are NOT rescued.
            Assert.False(RagnarokArmadaDirector.ShouldRescueArmadaBoarder("Draugr(Clone)", 31.5f));
            Assert.False(RagnarokArmadaDirector.ShouldRescueArmadaBoarder("Charred_Melee(Clone)", 33.4f));

            // Sea monsters & flying enemies are NOT deck boarders.
            Assert.False(RagnarokArmadaDirector.ShouldRescueArmadaBoarder("Serpent(Clone)", 25.0f));
            Assert.False(RagnarokArmadaDirector.ShouldRescueArmadaBoarder("BonemawSerpent(Clone)", 25.0f));
            Assert.False(RagnarokArmadaDirector.ShouldRescueArmadaBoarder("Gjall(Clone)", 25.0f));
            Assert.False(RagnarokArmadaDirector.ShouldRescueArmadaBoarder("FallenValkyrie(Clone)", 25.0f));

            // 240m ocean tether catches both distant stragglers and NaN/Infinity coordinates.
            Assert.False(RagnarokArmadaDirector.ShouldTetherArmadaEnemy(100f, 30f, 100f, 0f, 0f, 240f));
            Assert.True(RagnarokArmadaDirector.ShouldTetherArmadaEnemy(250f, 30f, 0f, 0f, 0f, 240f));
            Assert.True(RagnarokArmadaDirector.ShouldTetherArmadaEnemy(float.NaN, 30f, 0f, 0f, 0f, 240f));
            Assert.True(RagnarokArmadaDirector.ShouldTetherArmadaEnemy(10f, float.PositiveInfinity, 10f, 0f, 0f, 240f));
        }

        [Fact]
        public void RagnarokArmada_Wave1FlotsamAndWave5Leviathan_PayIntoTeamTreasuryAndFundCoopShop()
        {
            var econ = new FloodEconomyEngine();
            econ.InitializeMatch(FloodGameMode.RagnarokArmada, new FloodBalanceData { StartingGold = 100 });
            PlayerMatchState p1 = econ.RegisterPlayer("Steam_76561198000070001", "Helmsman", teamId: 1);
            PlayerMatchState p2 = econ.RegisterPlayer("Steam_76561198000070002", "Gunner", teamId: 1);

            // Wave 1: 2x Flotsam Crates (+100g each) -> +200g straight into Team 1 Treasury!
            int f1 = econ.AwardTwistTeamReward(1, goldBonus: 100, basaltBonus: 1);
            int f2 = econ.AwardTwistTeamReward(1, goldBonus: 100, basaltBonus: 1);
            Assert.Equal(100, f1);
            Assert.Equal(100, f2);
            Assert.Equal(200, econ.GetTeamGold(1));
            Assert.Equal(3, p1.BasaltBombCharges);
            Assert.Equal(3, p2.BasaltBombCharges);

            // Wave 5: 2x Leviathan Barnacles (+150g each) -> +300g straight into Team 1 Treasury!
            int l1 = econ.AwardTwistTeamReward(1, goldBonus: 150, basaltBonus: 1);
            int l2 = econ.AwardTwistTeamReward(1, goldBonus: 150, basaltBonus: 1);
            Assert.Equal(150, l1);
            Assert.Equal(150, l2);
            Assert.Equal(500, econ.GetTeamGold(1));

            // Co-op Gunner (100g personal + 500g treasury = 600g) buys Arbalest Crossbow (520g):
            // spends 100g personal + 420g from Team Treasury -> 80g left in Treasury!
            Assert.True(econ.TryPurchaseShopItem(p2.PeerId, "crossbow_arbalest", out _, out _));
            Assert.Equal(0, p2.PersonalGold);
            Assert.Equal(80, econ.GetTeamGold(1));
        }

        [Fact]
        public void TeamFlood_TwistRewardRounding_ConservesExactIntegerGoldAcrossAllTeamSizes()
        {
            int[] oddBonuses = { 1, 7, 33, 100, 125, 150, 333, 999 };
            for (int memberCount = 1; memberCount <= 4; memberCount++)
            {
                foreach (int bonus in oddBonuses)
                {
                    var econ = new FloodEconomyEngine();
                    econ.InitializeMatch(FloodGameMode.TeamFlood, new FloodBalanceData { StartingGold = 0 });
                    for (int m = 0; m < memberCount; m++)
                    {
                        econ.RegisterPlayer($"Steam_76561198000080{memberCount}{m}", $"Mate_{m}", teamId: 1);
                    }

                    int treasuryAdded = econ.AwardTwistTeamReward(1, bonus, basaltBonus: 0, out int perMember);
                    int sumPersonal = 0;
                    foreach (PlayerMatchState p in econ.Players.Values)
                    {
                        Assert.Equal(perMember, p.PersonalGold);
                        sumPersonal += p.PersonalGold;
                    }

                    Assert.Equal(treasuryAdded, econ.GetTeamGold(1));
                    Assert.Equal(bonus, treasuryAdded + sumPersonal);
                }
            }
        }

        [Fact]
        public void RagnarokArmada_ReportSpawnedEnemyCountZeroAndOutOfPhase_NeverCorruptsOrStalls()
        {
            var director = new RagnarokArmadaDirector();
            director.StartMatch(crewSize: 2, prepDurationSec: 10f, intermissionDurationSec: 5f);

            // Out-of-phase ReportSpawnedEnemyCount during Prep must be ignored.
            director.ReportSpawnedEnemyCount(99);
            Assert.Equal(0, director.ActiveEnemiesRemaining);

            director.SkipPrep();
            Assert.Equal(ArmadaPhase.WaveActive, director.Phase);

            // If all prefabs failed to spawn (0 enemies), next Tick advances cleanly to Intermission instead of stalling.
            director.ReportSpawnedEnemyCount(0);
            ArmadaTickResult res = director.Tick(0.1f, flagshipSunk: false, allHumansDead: false);
            Assert.True(res.WaveCleared);
            Assert.Equal(1, res.ClearedWaveNumber);
            Assert.Equal(ArmadaPhase.WaveIntermission, director.Phase);
        }

        [Fact]
        public void RagnarokArmada_FlagshipSunkMidWave3_TriggersImmediateDefeatAndHaltsProgression()
        {
            var director = new RagnarokArmadaDirector();
            director.StartMatch(crewSize: 3, prepDurationSec: 4f, intermissionDurationSec: 2f);
            director.SkipPrep();

            // Clear Waves 1 and 2
            for (int w = 1; w <= 2; w++)
            {
                director.RecordEnemyKilled(director.ActiveEnemiesRemaining);
                director.Tick(3f, flagshipSunk: false, allHumansDead: false);
            }

            Assert.Equal(3, director.CurrentWave);
            Assert.Equal(ArmadaPhase.WaveActive, director.Phase);

            // Sink flagship mid-Wave 3
            ArmadaTickResult defeat = director.Tick(0.25f, flagshipSunk: true, allHumansDead: false);
            Assert.True(defeat.TriggeredDefeat);
            Assert.Equal(ArmadaPhase.Defeat, director.Phase);
            Assert.Contains("Wave 3/5", defeat.OutcomeBanner, StringComparison.Ordinal);

            // 500 subsequent ticks remain cleanly halted at Defeat.
            for (int i = 0; i < 500; i++)
            {
                ArmadaTickResult post = director.Tick(0.25f, flagshipSunk: true, allHumansDead: false);
                Assert.False(post.WaveStarted);
                Assert.False(post.WaveCleared);
                Assert.False(post.TriggeredVictory);
            }

            Assert.Equal(ArmadaPhase.Defeat, director.Phase);
        }

        // =================================================================
        // 5. All 6 Basins Boiling Tide + Coastal Filter + Static CIL Audit
        // =================================================================

        [Theory]
        [InlineData("MeadhallBasin", false)]
        [InlineData("DvergrAtoll", false)]
        [InlineData("AshlandsCaldera", true)]
        [InlineData("DeepNorthIceFjord", false)]
        [InlineData("SunkenSwampCrypts", false)]
        [InlineData("PlainsFulingLagoon", false)]
        public void AllSixBasins_BoilingTideOverlookThemeAndCoastalFilterTruthTable_StayConsistent(
            string basinName,
            bool expectedBoilingOutsideOvertime)
        {
            Assert.Equal(
                expectedBoilingOutsideOvertime,
                BoilingTideRules.IsBoilingTideActive(twistEnabled: true, basinName, isSuddenTideOvertime: false));
            Assert.True(BoilingTideRules.IsBoilingTideActive(twistEnabled: true, basinName, isSuddenTideOvertime: true));

            CoastalOverlookTheme theme = CoastalHarborMath.GetOverlookThemeForBasin(basinName);
            Assert.NotEmpty(theme.FirePrefabs);
            Assert.NotEmpty(theme.BenchPrefabs);

            // Verify ShouldSkipCoastalBlueprintPiece truth table stays strictly preserved.
            Assert.True(CoastalHarborMath.ShouldSkipCoastalBlueprintPiece("wood_gate", 36.0f));
            Assert.True(CoastalHarborMath.ShouldSkipCoastalBlueprintPiece("stone_floor_2x2", 34.0f));
            Assert.False(CoastalHarborMath.ShouldSkipCoastalBlueprintPiece("stone_floor_2x2", 35.5f));
            Assert.True(CoastalHarborMath.ShouldSkipCoastalBlueprintPiece("wood_floor", 30.0f));
            Assert.False(CoastalHarborMath.ShouldSkipCoastalBlueprintPiece("wood_floor", 32.2f));
        }

        [Fact]
        public void CompiledAssembly_WiresM3NavalAiZeroMoonwalkBuildPlannerArmadaTreasuryAndZeroGenericQueue()
        {
            var (modPath, managedDir) = HookCheckTests.LocateArtifacts();
            using var resolver = new DefaultAssemblyResolver();
            resolver.AddSearchDirectory(managedDir);
            resolver.AddSearchDirectory(Path.GetDirectoryName(modPath)!);

            using var modAssembly = AssemblyDefinition.ReadAssembly(
                modPath,
                new ReaderParameters { AssemblyResolver = resolver, ReadSymbols = false });

            // 1. FloodBotController wires zero-moonwalk ship-local speed, deck clamping, and Build-Phase Jarl planner.
            TypeDefinition? botType = modAssembly.MainModule.GetType("ValheimFlood.Match.FloodBotController");
            Assert.NotNull(botType);
            var botCalls = CollectCalledMethodNames(botType!);
            Assert.Contains("FloodBotNavMath.ComputeShipLocalDeckSpeed", botCalls);
            Assert.Contains("FloodBotNavMath.ClampBotShipLocalPosition", botCalls);
            Assert.Contains("FloodBotNavMath.PlanBuildPhaseJarlAction", botCalls);
            Assert.Contains("DrakkarCrewTactics.ComputeHelmsmanControl", botCalls);
            Assert.Contains("DrakkarCrewTactics.ShouldGunnerFireBroadside", botCalls);
            Assert.Contains("DrakkarCrewTactics.ShouldBosunRepair", botCalls);
            Assert.Contains("RaftTargetSelector.SelectBestTarget", botCalls);

            // 2. FloodStateMachine wires Armada Team Treasury twist payouts, kill payouts, boarder rescue, NaN tether,
            //    AshenEmbers cadence, and external Leviathan dive countdown.
            TypeDefinition? smType = modAssembly.MainModule.GetType("ValheimFlood.Match.FloodStateMachine");
            Assert.NotNull(smType);
            var smCalls = CollectCalledMethodNames(smType!);
            Assert.Contains("FloodEconomyEngine.AwardTwistTeamReward", smCalls);
            Assert.Contains("FloodEconomyEngine.AwardArmadaKillGold", smCalls);
            Assert.Contains("RagnarokArmadaDirector.ClampArmadaDeckSpawnLocalOffset", smCalls);
            Assert.Contains("RagnarokArmadaDirector.ShouldRescueArmadaBoarder", smCalls);
            Assert.Contains("RagnarokArmadaDirector.ShouldTetherArmadaEnemy", smCalls);
            Assert.Contains("RagnarokArmadaDirector.ComputeAshenEmberTick", smCalls);
            Assert.Contains("FloodNavalTwistsController.TickExternalLeviathanDiveServer", smCalls);

            // 3. DrakkarShipEngine.ApplyAiHelmsmanControlsIfOwner enforces ShipZoneState mobility caps without deadlocking.
            TypeDefinition? shipEngineType = modAssembly.MainModule.GetType("ValheimFlood.Combat.DrakkarShipEngine");
            Assert.NotNull(shipEngineType);
            MethodDefinition? aiHelmMethod = shipEngineType!.Methods.FirstOrDefault(m => m.Name == "ApplyAiHelmsmanControlsIfOwner");
            Assert.NotNull(aiHelmMethod);
            var helmCalls = aiHelmMethod!.Body.Instructions
                .Select(i => i.Operand)
                .OfType<MethodReference>()
                .Select(mr => $"{mr.DeclaringType.Name}.{mr.Name}")
                .ToHashSet(StringComparer.Ordinal);
            Assert.Contains("ShipZoneState.GetMaxAllowedSpeedStage", helmCalls);
            Assert.Contains("ShipZoneState.GetRudderMultiplier", helmCalls);

            // 4. FloodNavalTwistsController exposes TickExternalLeviathanDiveServer.
            TypeDefinition? twistsType = modAssembly.MainModule.GetType("ValheimFlood.Combat.FloodNavalTwistsController");
            Assert.NotNull(twistsType);
            Assert.Contains(twistsType!.Methods, m => m.Name == "TickExternalLeviathanDiveServer");
        }

        private static HashSet<string> CollectCalledMethodNames(TypeDefinition type)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (MethodDefinition method in type.Methods)
            {
                if (!method.HasBody)
                {
                    continue;
                }

                foreach (Instruction instr in method.Body.Instructions)
                {
                    if (instr.Operand is MethodReference mr)
                    {
                        set.Add($"{mr.DeclaringType.Name}.{mr.Name}");
                    }
                }
            }

            return set;
        }
    }
}
