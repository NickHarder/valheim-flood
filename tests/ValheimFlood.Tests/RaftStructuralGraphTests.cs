#nullable enable
using System.Linq;
using ValheimFlood.Core;
using Xunit;

namespace ValheimFlood.Tests
{
    public class RaftStructuralGraphTests
    {
        [Fact]
        public void BuoyantTimberRaft_RemainsAfloatWithPositiveNetBuoyancy()
        {
            var graph = new RaftStructuralGraph();
            // 2 Pine Float Decks (+3.0 / -1.0 each) + 1 Corewood Log (+4.5 / -1.5) + 2 Pine Bulwarks (+0.5 / -1.0 each)
            // Total Buoyancy = 11.5, Total Weight = 5.5 -> Net = +6.0
            graph.AddPiece(teamId: 1, "wood_floor", 0f, 0f, 0f);
            graph.AddPiece(teamId: 1, "wood_floor", 2f, 0f, 0f);
            graph.AddPiece(teamId: 1, "wood_logwall", 1f, 0f, 2f);
            graph.AddPiece(teamId: 1, "wood_wall", 0f, 1.5f, 0f);
            graph.AddPiece(teamId: 1, "wood_wall", 2f, 1.5f, 0f);

            TeamBuoyancySummary summary = graph.GetTeamSummary(1);
            Assert.Equal(5, summary.PieceCount);
            Assert.Equal(3, summary.HullCount);
            Assert.Equal(1, summary.ComponentCount);
            Assert.Equal(11.5f, summary.TotalBuoyancy, precision: 3);
            Assert.Equal(5.5f, summary.TotalWeight, precision: 3);
            Assert.Equal(6.0f, summary.NetBuoyancy, precision: 3);
            Assert.True(summary.IsAfloat);

            RaftSinkBatch batch = graph.EvaluateTeam(1);
            Assert.False(batch.HasSunkNodes);
            Assert.Equal(RaftSinkReason.None, batch.Reason);
            Assert.Equal(5, graph.TotalNodeCount);
        }

        [Fact]
        public void HeavyStoneFortressWithoutEnoughPontoons_SinksForNegativeBuoyancy()
        {
            var graph = new RaftStructuralGraph();
            // 1 wood_floor hull (+3.0 / -1.0 => +2.0) + 2 stone_wall_2x1 (0.0 / -4.5 each => -9.0) => Net = -7.0
            graph.AddPiece(teamId: 1, "wood_floor", 0f, 0f, 0f);
            graph.AddPiece(teamId: 1, "stone_wall_2x1", 0f, 1.5f, 0f);
            graph.AddPiece(teamId: 1, "stone_wall_2x1", 1.8f, 1.5f, 0f);

            TeamBuoyancySummary pre = graph.GetTeamSummary(1);
            Assert.Equal(1, pre.HullCount);
            Assert.True(pre.NetBuoyancy < 0f);
            Assert.False(pre.IsAfloat);

            RaftSinkBatch batch = graph.EvaluateTeam(1);
            Assert.True(batch.HasSunkNodes);
            Assert.Equal(3, batch.SunkNodes.Count);
            Assert.Equal(RaftSinkReason.NegativeBuoyancy, batch.Reason);
            Assert.Equal(0, graph.TotalNodeCount);
        }

        [Fact]
        public void StructureWithNoHullFoundation_SinksForNoHullFoundation()
        {
            var graph = new RaftStructuralGraph();
            // wood_beam (+1.0 / -0.5) has positive net buoyancy, but is NOT a hull foundation!
            graph.AddPiece(teamId: 1, "wood_beam", 0f, 0f, 0f);
            graph.AddPiece(teamId: 1, "wood_beam", 2f, 0f, 0f);

            TeamBuoyancySummary pre = graph.GetTeamSummary(1);
            Assert.Equal(0, pre.HullCount);
            Assert.True(pre.NetBuoyancy > 0f);
            Assert.False(pre.IsAfloat);

            RaftSinkBatch batch = graph.EvaluateTeam(1);
            Assert.True(batch.HasSunkNodes);
            Assert.Equal(2, batch.SunkNodes.Count);
            Assert.Equal(RaftSinkReason.NoHullFoundation, batch.Reason);
            Assert.Equal(0, graph.TotalNodeCount);
        }

        [Fact]
        public void BridgeCut_SplitsRaftIntoOneFloatingAndOneSinkingCluster_NoHull()
        {
            var graph = new RaftStructuralGraph();
            // Left floating cluster: 2 corewood logs (+9.0 / -3.0 => +6.0 net, hull)
            int leftLogA = graph.AddPiece(teamId: 1, "wood_logwall", 0f, 0f, 0f);
            int leftLogB = graph.AddPiece(teamId: 1, "wood_logwall", 0f, 0f, 2f);

            // Bridge connecting left to right: 1 timber crossbeam (+1.0 / -0.5 => +0.5)
            int bridge = graph.AddPiece(teamId: 1, "wood_beam", 2.5f, 0f, 0f);

            // Right superstructure (no hull): 1 stone wall (0/-4.5) + 1 darkwood wall (+1.5/-2.0) => -5.0
            // While connected: total net = +6.0 + 0.5 - 5.0 = +1.5 -> ENTIRE RAFT FLOATS!
            int rightDark = graph.AddPiece(teamId: 1, "darkwood_wall", 4.5f, 0f, 0f);
            int rightStone = graph.AddPiece(teamId: 1, "stone_wall_2x1", 6.0f, 0f, 0f);

            Assert.True(graph.GetTeamSummary(1).IsAfloat);
            Assert.False(graph.EvaluateTeam(1).HasSunkNodes);

            // Shatter the connecting bridge beam via combat damage (MaxHp = 180)
            bool found = graph.ApplyDamage(bridge, 180f, out bool destroyed, out RaftSinkBatch sinkBatch);
            Assert.True(found);
            Assert.True(destroyed);
            Assert.NotNull(sinkBatch);
            Assert.True(sinkBatch.HasSunkNodes);
            Assert.Equal(RaftSinkReason.NoHullFoundation, sinkBatch.Reason);

            int[] sunkIds = sinkBatch.SunkNodes.Select(n => n.PieceId).OrderBy(id => id).ToArray();
            Assert.Equal(new[] { rightDark, rightStone }.OrderBy(id => id).ToArray(), sunkIds);

            // Left floating hull cluster remains alive and afloat!
            Assert.Equal(2, graph.TotalNodeCount);
            Assert.True(graph.TryGetNode(leftLogA, out _));
            Assert.True(graph.TryGetNode(leftLogB, out _));
            Assert.True(graph.GetTeamSummary(1).IsAfloat);
        }

        [Fact]
        public void BridgeCut_SplitsRaftIntoOneFloatingAndOneOverloadedCluster_NegativeBuoyancy()
        {
            var graph = new RaftStructuralGraph();
            // Left floating cluster: 3 corewood logs (+13.5 / -4.5 => +9.0 net)
            int log1 = graph.AddPiece(teamId: 2, "wood_logwall", 0f, 0f, 0f);
            int log2 = graph.AddPiece(teamId: 2, "wood_logwall", 0f, 0f, 2f);
            int log3 = graph.AddPiece(teamId: 2, "wood_logwall", 0f, 0f, -2f);

            // Bridge beam
            int bridge = graph.AddPiece(teamId: 2, "wood_beam", 2.5f, 0f, 0f);

            // Right armored turret deck: HAS a hull (blackmarble_floor: +1.0/-4.0 = -3.0) + piece_turret (0/-3.5) => -6.5 net
            // While bridged: +9.0 + 0.5 - 6.5 = +3.0 -> FLOATS!
            int marbleDeck = graph.AddPiece(teamId: 2, "blackmarble_floor", 4.5f, 0f, 0f);
            int turret = graph.AddPiece(teamId: 2, "piece_turret", 4.5f, 1.5f, 0f);

            Assert.True(graph.GetTeamSummary(2).IsAfloat);

            RaftSinkBatch batch = graph.RemovePieceAndEvaluate(bridge);
            Assert.True(batch.HasSunkNodes);
            Assert.Equal(RaftSinkReason.NegativeBuoyancy, batch.Reason);
            Assert.Equal(2, batch.SunkNodes.Count);
            Assert.Contains(batch.SunkNodes, n => n.PieceId == marbleDeck);
            Assert.Contains(batch.SunkNodes, n => n.PieceId == turret);

            // Left pontoon cluster survives
            Assert.Equal(3, graph.TotalNodeCount);
            Assert.True(graph.TryGetNode(log1, out _));
            Assert.True(graph.TryGetNode(log2, out _));
            Assert.True(graph.TryGetNode(log3, out _));
            Assert.True(graph.GetTeamSummary(2).IsAfloat);
        }

        [Fact]
        public void HullFoundationDestruction_SinksSupportedDeck()
        {
            var graph = new RaftStructuralGraph();
            int hull = graph.AddPiece(teamId: 1, "wood_floor", 0f, 0f, 0f);
            int wallA = graph.AddPiece(teamId: 1, "wood_wall", 0f, 1.5f, 0f);
            int wallB = graph.AddPiece(teamId: 1, "wood_beam", 1.5f, 0.5f, 0f);

            // Partial hit leaves hull intact
            Assert.True(graph.ApplyDamage(hull, 100f, out bool destroyed1, out RaftSinkBatch batch1));
            Assert.False(destroyed1);
            Assert.Null(batch1);
            Assert.True(graph.TryGetNode(hull, out RaftNode hullNode));
            Assert.Equal(150f, hullNode.CurrentHp, precision: 3);

            // Finishing blow destroys hull -> supported walls/beams lose hull foundation and sink
            Assert.True(graph.ApplyDamage(hull, 150f, out bool destroyed2, out RaftSinkBatch batch2));
            Assert.True(destroyed2);
            Assert.NotNull(batch2);
            Assert.Equal(RaftSinkReason.NoHullFoundation, batch2.Reason);
            Assert.Equal(2, batch2.SunkNodes.Count);
            Assert.Contains(batch2.SunkNodes, n => n.PieceId == wallA);
            Assert.Contains(batch2.SunkNodes, n => n.PieceId == wallB);
            Assert.Equal(0, graph.TotalNodeCount);
        }

        [Fact]
        public void BuildPhaseDismantle_RemovesPieceWithoutSinkingRemainingPieces()
        {
            var graph = new RaftStructuralGraph();
            int hull = graph.AddPiece(teamId: 1, "wood_floor", 0f, 0f, 0f);
            int wall = graph.AddPiece(teamId: 1, "wood_wall", 0f, 1.5f, 0f);

            // Dismantling the hull during Build Phase does NOT immediately sink the wall so players can swap hull pieces.
            Assert.True(graph.RemovePiece(hull));
            Assert.False(graph.TryGetNode(hull, out _));
            Assert.True(graph.TryGetNode(wall, out _));
            Assert.Equal(1, graph.TotalNodeCount);

            // Replacing with a corewood hull makes the raft afloat again!
            graph.AddPiece(teamId: 1, "wood_logwall", 0f, 0f, 0f);
            Assert.True(graph.GetTeamSummary(1).IsAfloat);
            Assert.False(graph.EvaluateTeam(1).HasSunkNodes);
        }

        [Fact]
        public void MultiTeamIsolation_AdjacentEnemyPiecesNeverLinkOrSinkTogether()
        {
            var graph = new RaftStructuralGraph();
            // Team 1 has a hull + wall at exact same world positions as Team 2's wall-only (unstable) build
            int t1Hull = graph.AddPiece(teamId: 1, "wood_logwall", 0f, 0f, 0f);
            int t1Wall = graph.AddPiece(teamId: 1, "wood_wall", 0f, 1.5f, 0f);

            int t2Wall = graph.AddPiece(teamId: 2, "wood_wall", 0.5f, 1.5f, 0f);

            Assert.True(graph.GetTeamSummary(1).IsAfloat);
            Assert.False(graph.GetTeamSummary(2).IsAfloat);

            var batches = graph.EvaluateAllTeams();
            Assert.Single(batches);
            Assert.Equal(2, batches[0].TeamId);
            Assert.Single(batches[0].SunkNodes);
            Assert.Equal(t2Wall, batches[0].SunkNodes[0].PieceId);

            // Team 1 raft is 100% untouched
            Assert.Equal(2, graph.TotalNodeCount);
            Assert.True(graph.TryGetNode(t1Hull, out _));
            Assert.True(graph.TryGetNode(t1Wall, out _));
            Assert.Equal(2, graph.GetTeamPieceCount(1));
            Assert.Equal(1, graph.GetTeamPieceCount(1, "wood_logwall(Clone)"));
            Assert.Equal(0, graph.GetTeamPieceCount(2));
        }
    }
}
