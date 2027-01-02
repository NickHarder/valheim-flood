#nullable disable
using System;
using System.Collections.Generic;

namespace ValheimFlood.Core
{
    public sealed class RaftTargetCandidate
    {
        public int PieceId { get; set; }
        public int TeamId { get; set; }
        public float PosX { get; set; }
        public float PosY { get; set; }
        public float PosZ { get; set; }
        public float Score { get; set; }
        public int PredictedCascadeSinks { get; set; }
        public bool IsHullFoundation { get; set; }
        public bool IsHighValueSystem { get; set; }
    }

    /// <summary>
    /// Pure-C# cut-vertex articulation vulnerability scorer over RaftStructuralGraph.
    /// Uses List&lt;int&gt; + index pointer for BFS (never System.Collections.Generic.Queue&lt;T&gt;).
    /// </summary>
    public static class RaftTargetSelector
    {
        private const float BuoyancyEpsilon = -0.0001f;
        private const float BaseNodeScore = 10.0f;

        public static bool IsHighValueSystem(string prefabName)
        {
            string clean = FloodCatalog.CleanPrefabName(prefabName);
            return string.Equals(clean, "piece_turret", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(clean, "piece_shieldgenerator", StringComparison.OrdinalIgnoreCase);
        }

        public static RaftTargetCandidate SelectBestTarget(
            RaftStructuralGraph graph,
            int attackerTeamId,
            float attackerX,
            float attackerZ)
        {
            return SelectBestTarget(graph, attackerTeamId, attackerX, attackerZ, enemyTeamIds: null);
        }

        public static RaftTargetCandidate SelectBestTarget(
            RaftStructuralGraph graph,
            int attackerTeamId,
            float attackerX,
            float attackerZ,
            IReadOnlyList<int> enemyTeamIds)
        {
            if (graph == null || graph.TotalNodeCount <= 0)
            {
                return null;
            }

            List<int> teamsToInspect = CollectEnemyTeams(graph, attackerTeamId, enemyTeamIds);
            if (teamsToInspect.Count == 0)
            {
                return null;
            }

            RaftTargetCandidate best = null;
            for (int t = 0; t < teamsToInspect.Count; t++)
            {
                int teamId = teamsToInspect[t];
                if (teamId == attackerTeamId)
                {
                    continue;
                }

                List<RaftNode> teamNodes = graph.GetTeamNodes(teamId);
                if (teamNodes == null || teamNodes.Count == 0)
                {
                    continue;
                }

                EvaluateTeamCandidates(teamNodes, attackerX, attackerZ, ref best);
            }

            return best;
        }

        private static List<int> CollectEnemyTeams(
            RaftStructuralGraph graph,
            int attackerTeamId,
            IReadOnlyList<int> explicitTeams)
        {
            var teams = new List<int>();
            var seen = new HashSet<int>();

            if (explicitTeams != null && explicitTeams.Count > 0)
            {
                for (int i = 0; i < explicitTeams.Count; i++)
                {
                    int tid = explicitTeams[i];
                    if (tid != attackerTeamId && seen.Add(tid))
                    {
                        teams.Add(tid);
                    }
                }

                return teams;
            }

            int accountedNodes = 0;

            // Fast-path standard human bay teams (1..16) and AI rival teams (100..116).
            for (int tid = 1; tid <= 16; tid++)
            {
                int count = graph.GetTeamPieceCount(tid);
                if (count > 0)
                {
                    accountedNodes += count;
                    if (tid != attackerTeamId && seen.Add(tid))
                    {
                        teams.Add(tid);
                    }
                }
            }

            for (int tid = 100; tid <= 116; tid++)
            {
                int count = graph.GetTeamPieceCount(tid);
                if (count > 0)
                {
                    accountedNodes += count;
                    if (tid != attackerTeamId && seen.Add(tid))
                    {
                        teams.Add(tid);
                    }
                }
            }

            // Fallback probe for any non-standard team IDs if unaccounted nodes remain.
            int total = graph.TotalNodeCount;
            if (accountedNodes < total)
            {
                int maxProbeId = Math.Max(4096, total * 16);
                var discoveredExtraTeams = new HashSet<int>();
                for (int pieceId = 1; pieceId <= maxProbeId && accountedNodes < total; pieceId++)
                {
                    if (!graph.TryGetNode(pieceId, out RaftNode node) || node == null)
                    {
                        continue;
                    }

                    int tid = node.TeamId;
                    if (tid >= 1 && tid <= 16) continue;
                    if (tid >= 100 && tid <= 116) continue;

                    if (discoveredExtraTeams.Add(tid))
                    {
                        accountedNodes += graph.GetTeamPieceCount(tid);
                        if (tid != attackerTeamId && seen.Add(tid))
                        {
                            teams.Add(tid);
                        }
                    }
                }
            }

            teams.Sort();
            return teams;
        }

        private static void EvaluateTeamCandidates(
            List<RaftNode> rawTeamNodes,
            float attackerX,
            float attackerZ,
            ref RaftTargetCandidate best)
        {
            var teamNodes = new List<RaftNode>(rawTeamNodes.Count);
            for (int i = 0; i < rawTeamNodes.Count; i++)
            {
                RaftNode node = rawTeamNodes[i];
                if (node == null ||
                    node.CurrentHp <= 0f ||
                    float.IsNaN(node.PosX) || float.IsInfinity(node.PosX) ||
                    float.IsNaN(node.PosY) || float.IsInfinity(node.PosY) ||
                    float.IsNaN(node.PosZ) || float.IsInfinity(node.PosZ))
                {
                    continue;
                }

                teamNodes.Add(node);
            }

            int n = teamNodes.Count;
            if (n == 0)
            {
                return;
            }

            var adj = BuildAdjacency(teamNodes);
            bool[] compVisited = new bool[n];
            var bfs = new List<int>(n);
            var compIndices = new List<int>(n);

            for (int start = 0; start < n; start++)
            {
                if (compVisited[start])
                {
                    continue;
                }

                // Extract one original connected component using List<int> + head cursor.
                compIndices.Clear();
                bfs.Clear();
                int head = 0;
                compVisited[start] = true;
                bfs.Add(start);

                while (head < bfs.Count)
                {
                    int cur = bfs[head++];
                    compIndices.Add(cur);
                    List<int> neighbors = adj[cur];
                    for (int k = 0; k < neighbors.Count; k++)
                    {
                        int next = neighbors[k];
                        if (!compVisited[next])
                        {
                            compVisited[next] = true;
                            bfs.Add(next);
                        }
                    }
                }

                int compSize = compIndices.Count;
                bool[] subVisited = new bool[n];

                for (int cIdx = 0; cIdx < compSize; cIdx++)
                {
                    int removedIdx = compIndices[cIdx];
                    RaftNode node = teamNodes[removedIdx];

                    // Reset subVisited only for nodes in this component.
                    for (int j = 0; j < compSize; j++)
                    {
                        subVisited[compIndices[j]] = false;
                    }

                    subVisited[removedIdx] = true;

                    int cascadeSunkCount = 0;
                    for (int j = 0; j < compSize; j++)
                    {
                        int seed = compIndices[j];
                        if (subVisited[seed])
                        {
                            continue;
                        }

                        bfs.Clear();
                        int subHead = 0;
                        subVisited[seed] = true;
                        bfs.Add(seed);

                        bool subHasHull = false;
                        float subBuoyancy = 0f;
                        float subWeight = 0f;
                        int subCount = 0;

                        while (subHead < bfs.Count)
                        {
                            int cur = bfs[subHead++];
                            RaftNode curNode = teamNodes[cur];
                            subCount++;
                            if (curNode.IsHullFoundation)
                            {
                                subHasHull = true;
                            }

                            subBuoyancy += curNode.BuoyancyScore;
                            subWeight += curNode.WeightScore;

                            List<int> neighbors = adj[cur];
                            for (int k = 0; k < neighbors.Count; k++)
                            {
                                int next = neighbors[k];
                                if (!subVisited[next])
                                {
                                    subVisited[next] = true;
                                    bfs.Add(next);
                                }
                            }
                        }

                        if (!subHasHull || (subBuoyancy - subWeight) < BuoyancyEpsilon)
                        {
                            cascadeSunkCount += subCount;
                        }
                    }

                    bool isHighValue = IsHighValueSystem(node.PrefabName);
                    float score = ComputeTargetScore(
                        node,
                        cascadeSunkCount,
                        isHighValue,
                        attackerX,
                        attackerZ);

                    if (best == null ||
                        score > best.Score + 0.0001f ||
                        (Math.Abs(score - best.Score) <= 0.0001f &&
                         (cascadeSunkCount > best.PredictedCascadeSinks ||
                          (cascadeSunkCount == best.PredictedCascadeSinks && node.PieceId < best.PieceId))))
                    {
                        best = new RaftTargetCandidate
                        {
                            PieceId = node.PieceId,
                            TeamId = node.TeamId,
                            PosX = node.PosX,
                            PosY = node.PosY,
                            PosZ = node.PosZ,
                            Score = score,
                            PredictedCascadeSinks = cascadeSunkCount,
                            IsHullFoundation = node.IsHullFoundation,
                            IsHighValueSystem = isHighValue
                        };
                    }
                }
            }
        }

        private static float ComputeTargetScore(
            RaftNode node,
            int cascadeSunkCount,
            bool isHighValue,
            float attackerX,
            float attackerZ)
        {
            float baseScore = BaseNodeScore;
            if (cascadeSunkCount > 0)
            {
                baseScore *= 4.0f * (1.0f + 0.25f * Math.Min(cascadeSunkCount, 8));
            }

            if (node.IsHullFoundation)
            {
                baseScore *= 2.5f;
            }

            if (isHighValue)
            {
                baseScore *= 2.2f;
            }

            if (node.MaxHp > 0f && node.CurrentHp < node.MaxHp * 0.65f)
            {
                baseScore *= 1.8f;
            }

            float horizontalDist = 0f;
            if (!float.IsNaN(attackerX) && !float.IsInfinity(attackerX) &&
                !float.IsNaN(attackerZ) && !float.IsInfinity(attackerZ))
            {
                float dx = node.PosX - attackerX;
                float dz = node.PosZ - attackerZ;
                float dist = (float)Math.Sqrt((dx * dx) + (dz * dz));
                if (!float.IsNaN(dist) && !float.IsInfinity(dist))
                {
                    horizontalDist = dist;
                }
            }

            float finalScore = baseScore / (1.0f + (horizontalDist * 0.015f));
            return (float.IsNaN(finalScore) || float.IsInfinity(finalScore)) ? 0f : finalScore;
        }

        private static List<int>[] BuildAdjacency(List<RaftNode> nodes)
        {
            int n = nodes.Count;
            var adj = new List<int>[n];
            for (int i = 0; i < n; i++)
            {
                adj[i] = new List<int>(6);
            }

            for (int i = 0; i < n; i++)
            {
                RaftNode a = nodes[i];
                for (int j = i + 1; j < n; j++)
                {
                    if (AreNodesConnected(a, nodes[j]))
                    {
                        adj[i].Add(j);
                        adj[j].Add(i);
                    }
                }
            }

            return adj;
        }

        private static bool AreNodesConnected(RaftNode a, RaftNode b)
        {
            float dx = a.PosX - b.PosX;
            float dy = a.PosY - b.PosY;
            float dz = a.PosZ - b.PosZ;
            float distSq = (dx * dx) + (dy * dy) + (dz * dz);
            float threshold = Math.Max(0.1f, a.TouchRadius) + Math.Max(0.1f, b.TouchRadius);
            return distSq <= (threshold * threshold) + 0.0001f;
        }
    }
}
