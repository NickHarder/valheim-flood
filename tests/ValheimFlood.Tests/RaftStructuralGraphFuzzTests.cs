#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using ValheimFlood.Core;
using Xunit;

namespace ValheimFlood.Tests
{
    /// <summary>
    /// Deterministic seeded property fuzzing of RaftStructuralGraph BFS connected-component
    /// buoyancy evaluation and RaftTargetSelector cut-vertex articulation scoring.
    /// Zero Queue&lt;T&gt;, zero flaky randomness (explicit [InlineData] seeds).
    /// </summary>
    public class RaftStructuralGraphFuzzTests
    {
        private static readonly string[] HullPrefabs = { "wood_floor", "wood_logwall", "blackmarble_floor" };
        private static readonly string[] DeckPrefabs = { "wood_wall", "wood_beam", "darkwood_wall", "stone_wall_2x1", "piece_turret", "piece_shieldgenerator" };

        [Theory]
        [InlineData(1001)]
        [InlineData(1002)]
        [InlineData(1003)]
        [InlineData(1004)]
        [InlineData(1005)]
        [InlineData(1006)]
        [InlineData(1007)]
        [InlineData(1008)]
        [InlineData(1009)]
        [InlineData(1010)]
        [InlineData(1011)]
        [InlineData(1012)]
        public void FourTeamRandomRaftFuzz_PreservesBuoyancyDisjointnessTeamIsolationAndConservation(int seed)
        {
            var rng = new Random(seed);
            var graph = new RaftStructuralGraph();

            int totalCreated = 0;
            int totalDirectDestroyed = 0;
            int totalCascadeSunk = 0;
            var pieceIdsByTeam = new Dictionary<int, List<int>>
            {
                [1] = new List<int>(),
                [2] = new List<int>(),
                [3] = new List<int>(),
                [4] = new List<int>()
            };

            // Build 4 isolated team rafts (8..32 pieces each) in separate quadrants
            for (int team = 1; team <= 4; team++)
            {
                float originX = (team == 1 || team == 3) ? -22f : 22f;
                float originZ = (team == 1 || team == 2) ? -22f : 22f;
                int count = rng.Next(8, 33);

                // Seed a buoyant 2x2 pine hull base so the raft starts afloat
                int baseHulls = Math.Min(4, count);
                for (int h = 0; h < baseHulls; h++)
                {
                    float hx = originX + ((h % 2) * 2.0f);
                    float hz = originZ + ((h / 2) * 2.0f);
                    int id = graph.AddPiece(team, "wood_floor", hx, 0f, hz);
                    pieceIdsByTeam[team].Add(id);
                    totalCreated++;
                }

                // Grow connected pieces adjacent to existing nodes of the same team
                for (int p = baseHulls; p < count; p++)
                {
                    List<int> existingIds = pieceIdsByTeam[team];
                    int anchorId = existingIds[rng.Next(existingIds.Count)];
                    Assert.True(graph.TryGetNode(anchorId, out RaftNode anchor));

                    int dir = rng.Next(6);
                    float nx = anchor.PosX + (dir == 0 ? 1.9f : (dir == 1 ? -1.9f : 0f));
                    float ny = anchor.PosY + (dir == 4 ? 1.4f : (dir == 5 ? 0.5f : 0f));
                    float nz = anchor.PosZ + (dir == 2 ? 1.9f : (dir == 3 ? -1.9f : 0f));

                    string prefab = rng.NextDouble() < 0.45
                        ? HullPrefabs[rng.Next(HullPrefabs.Length)]
                        : DeckPrefabs[rng.Next(DeckPrefabs.Length)];

                    int id = graph.AddPiece(team, prefab, nx, ny, nz);
                    pieceIdsByTeam[team].Add(id);
                    totalCreated++;
                }
            }

            // Initial evaluation drops any randomly overloaded initial clusters cleanly
            List<RaftSinkBatch> initBatches = graph.EvaluateAllTeams();
            for (int i = 0; i < initBatches.Count; i++)
            {
                totalCascadeSunk += initBatches[i].SunkNodes.Count;
                foreach (RaftNode sunk in initBatches[i].SunkNodes)
                {
                    Assert.False(graph.TryGetNode(sunk.PieceId, out _));
                }
            }

            AssertAllSurvivingComponentsSeaworthy(graph);
            Assert.Equal(totalCreated, graph.TotalNodeCount + totalDirectDestroyed + totalCascadeSunk);

            // Iteratively apply random combat damage bursts until all 4 teams collapse
            int safetyIterations = 0;
            while (graph.TotalNodeCount > 0 && safetyIterations < 1000)
            {
                safetyIterations++;

                // Snapshot every other team's piece IDs and HPs before attacking one team
                int targetTeam = 1 + rng.Next(4);
                List<RaftNode> targetNodes = graph.GetTeamNodes(targetTeam);
                if (targetNodes.Count == 0)
                {
                    continue;
                }

                var otherTeamsBefore = SnapshotOtherTeams(graph, targetTeam);

                RaftNode victim = targetNodes[rng.Next(targetNodes.Count)];
                float roll = (float)rng.NextDouble();
                float damage = roll switch
                {
                    < 0.05f => 0f,
                    < 0.10f => -15f,
                    < 0.13f => float.NaN,
                    < 0.16f => float.PositiveInfinity,
                    _ => rng.Next(50, 1600)
                };

                bool found = graph.ApplyDamage(victim.PieceId, damage, out bool destroyed, out RaftSinkBatch sinkBatch);
                Assert.True(found);

                if (damage <= 0f || float.IsNaN(damage) || float.IsInfinity(damage))
                {
                    Assert.False(destroyed);
                    Assert.Null(sinkBatch);
                }
                else if (destroyed)
                {
                    totalDirectDestroyed++;
                    Assert.False(graph.TryGetNode(victim.PieceId, out _));

                    if (sinkBatch != null && sinkBatch.HasSunkNodes)
                    {
                        Assert.Equal(targetTeam, sinkBatch.TeamId);
                        var sunkIds = new HashSet<int>();
                        foreach (RaftNode sunk in sinkBatch.SunkNodes)
                        {
                            Assert.Equal(targetTeam, sunk.TeamId);
                            Assert.True(sunkIds.Add(sunk.PieceId), "Duplicate piece ID reported in sink batch.");
                            Assert.NotEqual(victim.PieceId, sunk.PieceId);
                            Assert.False(graph.TryGetNode(sunk.PieceId, out _));
                        }

                        totalCascadeSunk += sinkBatch.SunkNodes.Count;
                    }
                }

                // Invariant 1: Every surviving component across all 4 teams has >= 1 hull and net buoyancy >= -0.0001f
                AssertAllSurvivingComponentsSeaworthy(graph);

                // Invariant 2: Strict team isolation — attacking targetTeam never alters other teams' nodes or HP
                AssertOtherTeamsUntouched(graph, targetTeam, otherTeamsBefore);

                // Invariant 3: Exact conservation of pieces
                Assert.Equal(totalCreated, graph.TotalNodeCount + totalDirectDestroyed + totalCascadeSunk);
            }

            Assert.Equal(0, graph.TotalNodeCount);
            Assert.Equal(totalCreated, totalDirectDestroyed + totalCascadeSunk);
        }

        [Theory]
        [InlineData(2001)]
        [InlineData(2002)]
        [InlineData(2003)]
        [InlineData(2004)]
        [InlineData(2005)]
        [InlineData(2006)]
        [InlineData(2007)]
        [InlineData(2008)]
        public void CutVertexTargetSelector_IdentifiesLoadBearingBridgeAndTriggersCascadeCollapse(int seed)
        {
            var rng = new Random(seed);
            var graph = new RaftStructuralGraph();

            // Build a barbell/bridge enemy raft (Team 2):
            // Buoyant pontoon anchor on the left + 1-piece neck bridge + non-hull superstructure wing on the right
            int leftHulls = 2 + rng.Next(2);
            for (int i = 0; i < leftHulls; i++)
            {
                graph.AddPiece(2, "wood_logwall", -4.5f, 0f, i * 2.0f);
            }

            // Single critical bridge piece joining left hulls to right wing
            int bridgeId = graph.AddPiece(2, "wood_beam", -1.6f, 0f, 0f);

            // Right wing: 3..5 non-hull pieces that depend strictly on the bridge for hull connectivity
            int rightWingCount = 3 + rng.Next(3);
            var rightWingIds = new List<int>(rightWingCount);
            for (int i = 0; i < rightWingCount; i++)
            {
                string piece = (i % 2 == 0) ? "wood_wall" : "wood_beam";
                int rid = graph.AddPiece(2, piece, 0.5f + (i * 1.6f), 0f, 0f);
                rightWingIds.Add(rid);
            }

            Assert.True(graph.GetTeamSummary(2).IsAfloat);

            // Attacker sits near the outer right leaf so bridge cut-vertex priority must beat raw proximity
            float attackerX = 3.0f + (rightWingCount * 1.6f);
            RaftTargetCandidate? best = RaftTargetSelector.SelectBestTarget(graph, attackerTeamId: 1, attackerX: attackerX, attackerZ: 0f);

            Assert.NotNull(best);
            Assert.Equal(2, best!.TeamId);
            Assert.True(best.PredictedCascadeSinks >= 2, $"Expected cut-vertex target to collapse >= 2 pieces, predicted {best.PredictedCascadeSinks}.");

            // Actually destroying the selected target MUST cascade-sink >= 2 dependent pieces!
            RaftSinkBatch batch = graph.RemovePieceAndEvaluate(best.PieceId);
            Assert.True(batch.HasSunkNodes);
            Assert.True(
                batch.SunkNodes.Count >= 2,
                $"Destroying selected target {best.PieceId} (bridge={bridgeId}) collapsed only {batch.SunkNodes.Count} pieces.");
            AssertAllSurvivingComponentsSeaworthy(graph);
        }

        [Fact]
        public void Degenerate_EmptyAndUnknownTeamEvaluations_AreSafeNoOps()
        {
            var graph = new RaftStructuralGraph();
            Assert.Equal(0, graph.TotalNodeCount);
            Assert.False(graph.EvaluateTeam(1).HasSunkNodes);
            Assert.Empty(graph.EvaluateAllTeams());
            Assert.False(graph.GetTeamSummary(1).IsAfloat);
            Assert.Null(RaftTargetSelector.SelectBestTarget(graph, attackerTeamId: 1, attackerX: 0f, attackerZ: 0f));

            Assert.False(graph.RemovePiece(9999));
            Assert.False(graph.ApplyDamage(9999, 500f, out bool destroyed, out RaftSinkBatch batch));
            Assert.False(destroyed);
            Assert.Null(batch);
        }

        [Fact]
        public void MaxCapChain_SixtyPiecesFromSingleHull_CollapsesWithoutStackOverflow()
        {
            var graph = new RaftStructuralGraph();
            int rootHull = graph.AddPiece(1, "wood_logwall", 0f, 0f, 0f);

            // 59 connected timber crossbeams (+1.0 / -0.5 each -> +0.5 net each; positive buoyancy, 0 hull)
            for (int i = 1; i < 60; i++)
            {
                graph.AddPiece(1, "wood_beam", i * 2.0f, 0f, 0f);
            }

            Assert.Equal(60, graph.TotalNodeCount);
            Assert.True(graph.GetTeamSummary(1).IsAfloat);

            RaftSinkBatch collapse = graph.RemovePieceAndEvaluate(rootHull);
            Assert.True(collapse.HasSunkNodes);
            Assert.Equal(59, collapse.SunkNodes.Count);
            Assert.Equal(RaftSinkReason.NoHullFoundation, collapse.Reason);
            Assert.Equal(0, graph.TotalNodeCount);
        }

        [Fact]
        public void DuplicatePieceId_ReplacesNodeCleanlyWithoutPhantomDuplicates()
        {
            var graph = new RaftStructuralGraph();
            graph.AddPiece(pieceId: 42, teamId: 1, "wood_floor", 0f, 0f, 0f, spec: null);
            graph.AddPiece(pieceId: 42, teamId: 1, "wood_logwall", 0f, 0f, 0f, spec: null);

            Assert.Equal(1, graph.TotalNodeCount);
            Assert.True(graph.TryGetNode(42, out RaftNode node));
            Assert.Equal("wood_logwall", node.PrefabName);
            Assert.Equal(450f, node.MaxHp, precision: 2);
        }

        [Fact]
        public void BuildPhaseDismantle_RemovesAnyPieceWithoutPrematureCascade()
        {
            var graph = new RaftStructuralGraph();
            int hull = graph.AddPiece(1, "wood_floor", 0f, 0f, 0f);
            int wall1 = graph.AddPiece(1, "wood_wall", 0f, 1.5f, 0f);
            int wall2 = graph.AddPiece(1, "stone_wall_2x1", 1.8f, 1.5f, 0f);

            Assert.True(graph.RemovePiece(hull));
            Assert.Equal(2, graph.TotalNodeCount);
            Assert.True(graph.TryGetNode(wall1, out _));
            Assert.True(graph.TryGetNode(wall2, out _));
        }

        [Fact]
        public void NonFiniteAndNegativeDamage_NeverMutatesNodeHpOrTriggersSink()
        {
            var graph = new RaftStructuralGraph();
            int hull = graph.AddPiece(1, "wood_floor", 0f, 0f, 0f);

            float[] badDamages = { 0f, -1f, -500f, float.NaN, float.PositiveInfinity, float.NegativeInfinity };
            foreach (float dmg in badDamages)
            {
                Assert.True(graph.ApplyDamage(hull, dmg, out bool destroyed, out RaftSinkBatch batch));
                Assert.False(destroyed);
                Assert.Null(batch);
                Assert.True(graph.TryGetNode(hull, out RaftNode node));
                Assert.Equal(node.MaxHp, node.CurrentHp, precision: 3);
            }
        }

        [Fact]
        public void MultiComponentPartialSink_PreservesBuoyantIslandWhileSinkingOverloadedIsland()
        {
            var graph = new RaftStructuralGraph();
            // Island A (buoyant): 2 pine decks at X=0..2
            int a1 = graph.AddPiece(1, "wood_floor", 0f, 0f, 0f);
            int a2 = graph.AddPiece(1, "wood_floor", 2f, 0f, 0f);

            // Island B (disconnected 20m away, overloaded): 1 marble deck + 2 stone walls
            int b1 = graph.AddPiece(1, "blackmarble_floor", 20f, 0f, 0f);
            int b2 = graph.AddPiece(1, "stone_wall_2x1", 20f, 1.5f, 0f);
            int b3 = graph.AddPiece(1, "stone_wall_2x1", 22f, 1.5f, 0f);

            RaftSinkBatch batch = graph.EvaluateTeam(1);
            Assert.True(batch.HasSunkNodes);
            Assert.Equal(3, batch.SunkNodes.Count);
            Assert.Contains(batch.SunkNodes, n => n.PieceId == b1);
            Assert.Contains(batch.SunkNodes, n => n.PieceId == b2);
            Assert.Contains(batch.SunkNodes, n => n.PieceId == b3);

            Assert.Equal(2, graph.TotalNodeCount);
            Assert.True(graph.TryGetNode(a1, out _));
            Assert.True(graph.TryGetNode(a2, out _));
            Assert.True(graph.GetTeamSummary(1).IsAfloat);
        }

        private static void AssertAllSurvivingComponentsSeaworthy(RaftStructuralGraph graph)
        {
            for (int team = 1; team <= 4; team++)
            {
                List<RaftNode> nodes = graph.GetTeamNodes(team);
                if (nodes.Count == 0)
                {
                    continue;
                }

                TeamBuoyancySummary summary = graph.GetTeamSummary(team);
                Assert.True(summary.IsAfloat, $"Team {team} has {nodes.Count} surviving pieces but IsAfloat == false.");
                Assert.True(summary.HullCount >= 1, $"Team {team} has surviving pieces with 0 hulls.");
                Assert.True(summary.NetBuoyancy >= -0.0001f, $"Team {team} has negative net buoyancy {summary.NetBuoyancy}.");
            }
        }

        private static Dictionary<int, float> SnapshotOtherTeams(RaftStructuralGraph graph, int excludedTeam)
        {
            var snap = new Dictionary<int, float>();
            for (int team = 1; team <= 4; team++)
            {
                if (team == excludedTeam) continue;
                foreach (RaftNode node in graph.GetTeamNodes(team))
                {
                    snap[node.PieceId] = node.CurrentHp;
                }
            }
            return snap;
        }

        private static void AssertOtherTeamsUntouched(
            RaftStructuralGraph graph,
            int excludedTeam,
            Dictionary<int, float> expected)
        {
            int actualCount = 0;
            for (int team = 1; team <= 4; team++)
            {
                if (team == excludedTeam) continue;
                foreach (RaftNode node in graph.GetTeamNodes(team))
                {
                    actualCount++;
                    Assert.True(expected.TryGetValue(node.PieceId, out float prevHp), $"Unexpected piece {node.PieceId} appeared on Team {team}.");
                    Assert.Equal(prevHp, node.CurrentHp, precision: 3);
                }
            }

            Assert.Equal(expected.Count, actualCount);
        }
    }
}
