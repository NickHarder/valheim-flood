#nullable disable
using System;
using System.Collections.Generic;

namespace ValheimFlood.Core
{
    /// <summary>
    /// Server-authoritative pure-C# structural buoyancy graph for Classic/Team/Practice Flood.
    /// Uses List&lt;int&gt; + head cursor for BFS (never System.Collections.Generic.Queue&lt;T&gt;).
    /// </summary>
    public sealed class RaftStructuralGraph
    {
        private const float BuoyancyEpsilon = -0.0001f;

        private readonly Dictionary<int, RaftNode> _nodesById = new Dictionary<int, RaftNode>();
        private int _nextPieceId = 1;

        public int TotalNodeCount => _nodesById.Count;

        public int AddPiece(
            int teamId,
            string prefabName,
            float x,
            float y,
            float z,
            RaftPieceSpec spec = null)
        {
            int id = _nextPieceId++;
            AddPiece(id, teamId, prefabName, x, y, z, spec);
            return id;
        }

        public RaftNode AddPiece(
            int pieceId,
            int teamId,
            string prefabName,
            float x,
            float y,
            float z,
            RaftPieceSpec spec)
        {
            int assignedId = pieceId > 0 ? pieceId : _nextPieceId++;
            if (assignedId >= _nextPieceId)
            {
                _nextPieceId = assignedId + 1;
            }

            RaftPieceSpec resolvedSpec = spec;
            if (resolvedSpec == null)
            {
                FloodCatalog.TryGetRaftPiece(prefabName, out resolvedSpec);
            }

            string cleanName = FloodCatalog.CleanPrefabName(prefabName);
            float maxHp = resolvedSpec != null && resolvedSpec.MaxHp > 0f ? resolvedSpec.MaxHp : 250f;
            float buoyancy = resolvedSpec != null ? resolvedSpec.BuoyancyScore : 1.0f;
            float weight = resolvedSpec != null ? resolvedSpec.WeightScore : 1.0f;
            bool isHull = resolvedSpec != null && resolvedSpec.IsHullFoundation;
            float touchRadius = resolvedSpec != null && resolvedSpec.TouchRadius > 0f ? resolvedSpec.TouchRadius : 1.35f;

            var node = new RaftNode
            {
                PieceId = assignedId,
                TeamId = teamId,
                PrefabName = cleanName,
                PosX = x,
                PosY = y,
                PosZ = z,
                MaxHp = maxHp,
                CurrentHp = maxHp,
                BuoyancyScore = buoyancy,
                WeightScore = weight,
                IsHullFoundation = isHull,
                TouchRadius = touchRadius
            };

            _nodesById[assignedId] = node;
            return node;
        }

        public bool TryGetNode(int pieceId, out RaftNode node)
        {
            return _nodesById.TryGetValue(pieceId, out node);
        }

        /// <summary>
        /// Removes a piece without triggering sink evaluation (used during Build Phase dismantle).
        /// </summary>
        public bool RemovePiece(int pieceId)
        {
            return _nodesById.Remove(pieceId);
        }

        /// <summary>
        /// Applies structural damage to a raft piece. If HP drops to &lt;= 0, removes the piece and
        /// evaluates the team's connected components for structural sinking.
        /// </summary>
        public bool ApplyDamage(int pieceId, float damage, out bool destroyed, out RaftSinkBatch sinkBatch)
        {
            destroyed = false;
            sinkBatch = null;

            if (!_nodesById.TryGetValue(pieceId, out RaftNode node))
            {
                return false;
            }

            if (damage <= 0f || float.IsNaN(damage) || float.IsInfinity(damage))
            {
                return true;
            }

            node.CurrentHp -= damage;
            if (node.CurrentHp <= 0.0001f)
            {
                node.CurrentHp = 0f;
                destroyed = true;
                sinkBatch = RemovePieceAndEvaluate(pieceId);
            }

            return true;
        }

        public RaftSinkBatch RemovePieceAndEvaluate(int pieceId)
        {
            if (!_nodesById.TryGetValue(pieceId, out RaftNode removed))
            {
                return new RaftSinkBatch
                {
                    TeamId = 0,
                    Reason = RaftSinkReason.None
                };
            }

            int teamId = removed.TeamId;
            _nodesById.Remove(pieceId);
            return EvaluateTeam(teamId);
        }

        /// <summary>
        /// Decomposes all remaining pieces for a team into connected components via BFS and sinks
        /// every component that lacks a hull foundation or has negative net buoyancy.
        /// </summary>
        public RaftSinkBatch EvaluateTeam(int teamId)
        {
            var batch = new RaftSinkBatch
            {
                TeamId = teamId,
                Reason = RaftSinkReason.None
            };

            List<RaftNode> teamNodes = GetTeamNodes(teamId);
            if (teamNodes.Count == 0)
            {
                return batch;
            }

            List<List<RaftNode>> components = FindConnectedComponents(teamNodes);
            bool anySurvived = false;
            var doomedComponents = new List<List<RaftNode>>();
            var doomedReasons = new List<RaftSinkReason>();

            for (int c = 0; c < components.Count; c++)
            {
                List<RaftNode> comp = components[c];
                bool hasHull = false;
                float buoyancy = 0f;
                float weight = 0f;

                for (int i = 0; i < comp.Count; i++)
                {
                    RaftNode n = comp[i];
                    if (n.IsHullFoundation)
                    {
                        hasHull = true;
                    }

                    buoyancy += n.BuoyancyScore;
                    weight += n.WeightScore;
                }

                float net = buoyancy - weight;
                if (!hasHull)
                {
                    doomedComponents.Add(comp);
                    doomedReasons.Add(RaftSinkReason.NoHullFoundation);
                }
                else if (net < BuoyancyEpsilon)
                {
                    doomedComponents.Add(comp);
                    doomedReasons.Add(RaftSinkReason.NegativeBuoyancy);
                }
                else
                {
                    anySurvived = true;
                }
            }

            if (doomedComponents.Count == 0)
            {
                return batch;
            }

            RaftSinkReason chosenReason = RaftSinkReason.None;
            for (int d = 0; d < doomedComponents.Count; d++)
            {
                List<RaftNode> comp = doomedComponents[d];
                RaftSinkReason compReason = doomedReasons[d];

                if (chosenReason == RaftSinkReason.None)
                {
                    chosenReason = compReason;
                }
                else if (compReason == RaftSinkReason.NoHullFoundation && chosenReason == RaftSinkReason.NegativeBuoyancy)
                {
                    chosenReason = RaftSinkReason.NoHullFoundation;
                }

                for (int i = 0; i < comp.Count; i++)
                {
                    RaftNode sunk = comp[i];
                    _nodesById.Remove(sunk.PieceId);
                    batch.SunkNodes.Add(sunk);
                }
            }

            // Preserve explicit physical reason (NoHullFoundation / NegativeBuoyancy), falling back to DisconnectedCluster only if unknown.
            batch.Reason = chosenReason != RaftSinkReason.None
                ? chosenReason
                : (anySurvived ? RaftSinkReason.DisconnectedCluster : RaftSinkReason.NegativeBuoyancy);

            return batch;
        }

        public List<RaftSinkBatch> EvaluateAllTeams()
        {
            var teamIds = new List<int>();
            var seen = new HashSet<int>();
            foreach (RaftNode node in _nodesById.Values)
            {
                if (seen.Add(node.TeamId))
                {
                    teamIds.Add(node.TeamId);
                }
            }

            teamIds.Sort();

            var batches = new List<RaftSinkBatch>();
            for (int i = 0; i < teamIds.Count; i++)
            {
                RaftSinkBatch batch = EvaluateTeam(teamIds[i]);
                if (batch.HasSunkNodes)
                {
                    batches.Add(batch);
                }
            }

            return batches;
        }

        public TeamBuoyancySummary GetTeamSummary(int teamId)
        {
            List<RaftNode> teamNodes = GetTeamNodes(teamId);
            var summary = new TeamBuoyancySummary
            {
                TeamId = teamId,
                PieceCount = teamNodes.Count
            };

            if (teamNodes.Count == 0)
            {
                summary.IsAfloat = false;
                return summary;
            }

            List<List<RaftNode>> components = FindConnectedComponents(teamNodes);
            summary.ComponentCount = components.Count;

            bool allComponentsAfloat = true;
            for (int c = 0; c < components.Count; c++)
            {
                List<RaftNode> comp = components[c];
                bool compHull = false;
                float compBuoyancy = 0f;
                float compWeight = 0f;

                for (int i = 0; i < comp.Count; i++)
                {
                    RaftNode n = comp[i];
                    if (n.IsHullFoundation)
                    {
                        compHull = true;
                        summary.HullCount++;
                    }

                    compBuoyancy += n.BuoyancyScore;
                    compWeight += n.WeightScore;
                }

                summary.TotalBuoyancy += compBuoyancy;
                summary.TotalWeight += compWeight;

                if (!compHull || (compBuoyancy - compWeight) < BuoyancyEpsilon)
                {
                    allComponentsAfloat = false;
                }
            }

            summary.NetBuoyancy = summary.TotalBuoyancy - summary.TotalWeight;
            summary.IsAfloat = summary.PieceCount > 0 &&
                               summary.HullCount > 0 &&
                               summary.NetBuoyancy >= BuoyancyEpsilon &&
                               allComponentsAfloat;
            return summary;
        }

        public int GetTeamPieceCount(int teamId, string prefabFilter = null)
        {
            string cleanFilter = string.IsNullOrWhiteSpace(prefabFilter)
                ? null
                : FloodCatalog.CleanPrefabName(prefabFilter);

            int count = 0;
            foreach (RaftNode node in _nodesById.Values)
            {
                if (node.TeamId != teamId)
                {
                    continue;
                }

                if (cleanFilter == null || string.Equals(node.PrefabName, cleanFilter, StringComparison.OrdinalIgnoreCase))
                {
                    count++;
                }
            }

            return count;
        }

        public List<RaftNode> GetTeamNodes(int teamId)
        {
            var result = new List<RaftNode>();
            foreach (RaftNode node in _nodesById.Values)
            {
                if (node.TeamId == teamId)
                {
                    result.Add(node);
                }
            }

            result.Sort((a, b) => a.PieceId.CompareTo(b.PieceId));
            return result;
        }

        public void Clear()
        {
            _nodesById.Clear();
            _nextPieceId = 1;
        }

        private static List<List<RaftNode>> FindConnectedComponents(List<RaftNode> nodes)
        {
            int n = nodes.Count;
            var components = new List<List<RaftNode>>();
            if (n == 0)
            {
                return components;
            }

            bool[] visited = new bool[n];
            var bfsQueue = new List<int>(n);

            for (int start = 0; start < n; start++)
            {
                if (visited[start])
                {
                    continue;
                }

                var comp = new List<RaftNode>();
                bfsQueue.Clear();
                int head = 0;

                visited[start] = true;
                bfsQueue.Add(start);

                while (head < bfsQueue.Count)
                {
                    int currentIdx = bfsQueue[head++];
                    RaftNode current = nodes[currentIdx];
                    comp.Add(current);

                    for (int nextIdx = 0; nextIdx < n; nextIdx++)
                    {
                        if (visited[nextIdx])
                        {
                            continue;
                        }

                        if (AreNodesConnected(current, nodes[nextIdx]))
                        {
                            visited[nextIdx] = true;
                            bfsQueue.Add(nextIdx);
                        }
                    }
                }

                components.Add(comp);
            }

            return components;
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
