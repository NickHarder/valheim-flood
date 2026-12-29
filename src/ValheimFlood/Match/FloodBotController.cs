#nullable disable
using System;
using System.Collections.Generic;
using Jotunn.Managers;
using UnityEngine;
using ValheimFlood.Arena;
using ValheimFlood.Config;
using ValheimFlood.Core;

namespace ValheimFlood.Match
{
    /// <summary>
    /// Server-authoritative PracticeDockyard &amp; solo Drakkar practice AI rival raft/crew controller.
    /// Spawns real destructible WearNTear rival rafts registered in RaftStructuralGraph plus
    /// zero-ZDO procedural Viking crew visuals that fire arcing arrows/bombs at the player's raft/ship.
    /// </summary>
    public static class FloodBotController
    {
        private sealed class BotAgent
        {
            public int Index;
            public int TeamId;
            public string DisplayName = string.Empty;
            public Vector3 CenterPos;
            public bool IsAlive = true;
            public bool IsDrakkarBot;
            public float FireTimer;
            public float AnimPhase;
            public float RecoilTimer;
            public GameObject CrewVisualRoot;
            public Transform BowArmPivot;
            public readonly List<ZDOID> SpawnedPieceZdos = new List<ZDOID>(16);
        }

        private sealed class ActiveArcShot
        {
            public int SourceTeamId;
            public Vector3 StartPos;
            public Vector3 TargetPos;
            public float ArcHeight;
            public float Duration;
            public float Elapsed;
            public float Damage;
            public bool IsDrakkarShot;
            public GameObject VisualObj;
        }

        private struct RaftTemplatePiece
        {
            public string PrefabName;
            public float LocalX;
            public float LocalY;
            public float LocalZ;
            public float YawDeg;

            public RaftTemplatePiece(string prefabName, float x, float y, float z, float yawDeg = 0f)
            {
                PrefabName = prefabName;
                LocalX = x;
                LocalY = y;
                LocalZ = z;
                YawDeg = yawDeg;
            }
        }

        // Bays 1, 2, 3 are used for AI rival rafts; Bay 0 (-22, -22) is reserved for the human player.
        private static readonly float[] RivalBaySignX = { 1f, -1f, 1f };
        private static readonly float[] RivalBaySignZ = { -1f, 1f, 1f };

        private static readonly string[] BotNames =
        {
            "Rival Jarl Skall",
            "Rival Jarl Astrid",
            "Rival Jarl Bjorn"
        };

        private static readonly Color[] BotCloakColors =
        {
            new Color(0.85f, 0.24f, 0.20f, 1f),
            new Color(0.24f, 0.56f, 0.90f, 1f),
            new Color(0.90f, 0.68f, 0.18f, 1f)
        };

        // Sturdy 10-piece Viking raft: 4 pine deck foundations + 2 corewood pontoons + 4 bulwark walls.
        // Net buoyancy = (4*3.0 + 2*4.5 + 4*0.5) - (4*1.0 + 2*1.5 + 4*1.0) = 23.0 - 11.0 = +12.0 (floats cleanly,
        // and collapses dramatically when hull decks/pontoons are destroyed!).
        private static readonly RaftTemplatePiece[] RivalRaftTemplate =
        {
            new RaftTemplatePiece("wood_floor", -1f, 0f, -1f, 0f),
            new RaftTemplatePiece("wood_floor",  1f, 0f, -1f, 0f),
            new RaftTemplatePiece("wood_floor", -1f, 0f,  1f, 0f),
            new RaftTemplatePiece("wood_floor",  1f, 0f,  1f, 0f),
            new RaftTemplatePiece("wood_logwall", -2.1f, -0.2f, 0f, 90f),
            new RaftTemplatePiece("wood_logwall",  2.1f, -0.2f, 0f, 90f),
            new RaftTemplatePiece("wood_wall",  0f, 0.1f, -2.0f, 0f),
            new RaftTemplatePiece("wood_wall",  0f, 0.1f,  2.0f, 180f),
            new RaftTemplatePiece("darkwood_wall", -2.0f, 0.6f, 0f, 90f),
            new RaftTemplatePiece("darkwood_wall",  2.0f, 0.6f, 0f, 90f)
        };

        private static readonly List<BotAgent> ActiveBots = new List<BotAgent>(3);
        private static readonly List<ActiveArcShot> ActiveShots = new List<ActiveArcShot>(16);
        private static readonly List<Material> CreatedMaterials = new List<Material>(8);

        private static RaftStructuralGraph _trackedGraph;
        private static Material _shotMaterial;

        public static bool HasActiveBots => ActiveBots.Count > 0;

        public static int ActiveAliveBotCount
        {
            get
            {
                int alive = 0;
                for (int i = 0; i < ActiveBots.Count; i++)
                {
                    if (ActiveBots[i].IsAlive)
                    {
                        alive++;
                    }
                }

                return alive;
            }
        }

        public static List<int> GetAliveBotTeamIds()
        {
            var teams = new List<int>(ActiveBots.Count);
            for (int i = 0; i < ActiveBots.Count; i++)
            {
                if (ActiveBots[i].IsAlive)
                {
                    teams.Add(ActiveBots[i].TeamId);
                }
            }

            return teams;
        }

        /// <summary>
        /// Spawns 1-3 destructible AI Rival Rafts in unused dry-dock bays using real WearNTear pieces
        /// tagged with FloodZdoKeys (vf_round_piece, vf_raft_piece, vf_owner_team = 100 + idx, vf_piece_id)
        /// and registered in the server's RaftStructuralGraph.
        /// </summary>
        public static void SpawnAiRivalRaftsServer(int botCount, RaftStructuralGraph graph, FloodBalanceData balance)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return;
            }

            ClearBotsServer();
            _trackedGraph = graph;

            int clampedCount = Mathf.Clamp(botCount, 1, 3);
            float centerX = FloodConfig.BasinCenterX != null ? FloodConfig.BasinCenterX.Value : FloodConstants.BasinCenterX;
            float floorY = FloodConfig.BasinFloorY != null ? FloodConfig.BasinFloorY.Value : FloodConstants.BasinFloorY;
            float centerZ = FloodConfig.BasinCenterZ != null ? FloodConfig.BasinCenterZ.Value : FloodConstants.BasinCenterZ;
            float deckY = floorY + (FloodConstants.BuildDeckY - FloodConstants.BasinFloorY);
            float bayOffset = BasinBlueprintParser.BuildBayOffsetMeters;
            float baseFireInterval = balance != null ? Mathf.Max(0.5f, balance.BotFireIntervalSec) : 3.2f;

            ZNetScene netScene = ZNetScene.instance;

            for (int idx = 0; idx < clampedCount; idx++)
            {
                int teamId = 100 + idx;
                Vector3 bayCenter = new Vector3(
                    centerX + (RivalBaySignX[idx] * bayOffset),
                    deckY,
                    centerZ + (RivalBaySignZ[idx] * bayOffset));

                var agent = new BotAgent
                {
                    Index = idx,
                    TeamId = teamId,
                    DisplayName = BotNames[idx % BotNames.Length],
                    CenterPos = bayCenter,
                    IsAlive = true,
                    IsDrakkarBot = false,
                    FireTimer = baseFireInterval * (0.7f + (0.35f * idx)),
                    AnimPhase = idx * 1.7f
                };

                for (int p = 0; p < RivalRaftTemplate.Length; p++)
                {
                    RaftTemplatePiece tpl = RivalRaftTemplate[p];
                    Vector3 piecePos = bayCenter + new Vector3(tpl.LocalX, tpl.LocalY, tpl.LocalZ);
                    Quaternion pieceRot = Quaternion.Euler(0f, tpl.YawDeg, 0f);

                    FloodCatalog.TryGetRaftPiece(tpl.PrefabName, out RaftPieceSpec spec);
                    int pieceId = graph != null
                        ? graph.AddPiece(teamId, tpl.PrefabName, piecePos.x, piecePos.y, piecePos.z, spec)
                        : ((idx + 1) * 1000) + p + 1;

                    if (netScene == null)
                    {
                        continue;
                    }

                    GameObject prefab = netScene.GetPrefab(tpl.PrefabName);
                    if (prefab == null)
                    {
                        continue;
                    }

                    GameObject spawned = UnityEngine.Object.Instantiate(prefab, piecePos, pieceRot);
                    if (spawned == null)
                    {
                        continue;
                    }

                    WearNTear wnt = spawned.GetComponent<WearNTear>();
                    if (wnt != null)
                    {
                        wnt.m_noSupportWear = true;
                        if (spec != null && spec.MaxHp > 0f)
                        {
                            wnt.m_health = spec.MaxHp;
                        }
                    }

                    ZNetView znv = spawned.GetComponent<ZNetView>();
                    if (znv != null && znv.IsValid())
                    {
                        ZDO zdo = znv.GetZDO();
                        if (zdo != null)
                        {
                            zdo.Set(FloodZdoKeys.RoundPiece, true);
                            zdo.Set(FloodZdoKeys.RaftPiece, true);
                            zdo.Set(FloodZdoKeys.OwnerTeam, teamId);
                            zdo.Set(FloodZdoKeys.PieceId, pieceId);
                            agent.SpawnedPieceZdos.Add(zdo.m_uid);
                        }
                    }
                }

                if (!GUIManager.IsHeadless())
                {
                    agent.CrewVisualRoot = CreateZeroZdoVikingCrewVisual(
                        agent.DisplayName,
                        bayCenter + new Vector3(0f, 0.35f, 0f),
                        BotCloakColors[idx % BotCloakColors.Length],
                        out Transform bowArmPivot);
                    agent.BowArmPivot = bowArmPivot;
                }

                ActiveBots.Add(agent);
            }

            Jotunn.Logger.LogInfo($"[ValheimFlood] Spawned {ActiveBots.Count} AI rival raft(s) for practice.");
        }

        /// <summary>
        /// Spawns a solo Drakkar practice AI gunner anchored to an opposing enemy warship position.
        /// </summary>
        public static void SpawnDrakkarPracticeBotServer(Vector3 enemyShipPos, int enemyTeamId, FloodBalanceData balance)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return;
            }

            ClearBotsServer();

            float baseFireInterval = balance != null ? Mathf.Max(0.5f, balance.BotFireIntervalSec) : 3.2f;
            var agent = new BotAgent
            {
                Index = 0,
                TeamId = enemyTeamId,
                DisplayName = "AI Blue Wolves Gunner",
                CenterPos = enemyShipPos + new Vector3(0f, 2.2f, 0f),
                IsAlive = true,
                IsDrakkarBot = true,
                FireTimer = baseFireInterval,
                AnimPhase = 0f
            };

            if (!GUIManager.IsHeadless())
            {
                agent.CrewVisualRoot = CreateZeroZdoVikingCrewVisual(
                    agent.DisplayName,
                    agent.CenterPos,
                    BotCloakColors[1],
                    out Transform bowArmPivot);
                agent.BowArmPivot = bowArmPivot;
            }

            ActiveBots.Add(agent);
        }

        /// <summary>
        /// Ticks active AI rival bots on the server: tracks surviving raft integrity, animates zero-ZDO
        /// Viking crew visuals, and fires arcing arrows/bombs at enemy rafts or ships every BotFireIntervalSec.
        /// </summary>
        public static void TickServer(
            float dt,
            FloodPhase phase,
            FloodGameMode mode,
            Vector3 playerTargetPos,
            FloodBalanceData balance)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return;
            }

            if (dt <= 0f)
            {
                return;
            }

            TickActiveArcShots(dt);

            if (ActiveBots.Count == 0)
            {
                return;
            }

            float fireInterval = balance != null ? Mathf.Max(0.5f, balance.BotFireIntervalSec) : 3.2f;

            for (int i = 0; i < ActiveBots.Count; i++)
            {
                BotAgent bot = ActiveBots[i];
                if (!bot.IsAlive)
                {
                    continue;
                }

                // In Flood modes, verify the AI rival raft still has pieces afloat in RaftStructuralGraph.
                if (!bot.IsDrakkarBot && _trackedGraph != null)
                {
                    List<RaftNode> remaining = _trackedGraph.GetTeamNodes(bot.TeamId);
                    if (remaining.Count == 0)
                    {
                        bot.IsAlive = false;
                        DestroyCrewVisual(bot);
                        continue;
                    }

                    // Keep crew visual standing on the centroid of surviving pieces.
                    float sumX = 0f;
                    float maxY = float.MinValue;
                    float sumZ = 0f;
                    for (int n = 0; n < remaining.Count; n++)
                    {
                        sumX += remaining[n].PosX;
                        if (remaining[n].PosY > maxY)
                        {
                            maxY = remaining[n].PosY;
                        }
                        sumZ += remaining[n].PosZ;
                    }

                    bot.CenterPos = new Vector3(
                        sumX / remaining.Count,
                        maxY + 0.35f,
                        sumZ / remaining.Count);
                }

                UpdateCrewVisual(bot, dt, playerTargetPos);

                if (phase != FloodPhase.Fight)
                {
                    continue;
                }

                bot.FireTimer -= dt;
                if (bot.FireTimer <= 0f)
                {
                    bot.FireTimer = fireInterval * UnityEngine.Random.Range(0.85f, 1.20f);
                    bot.RecoilTimer = 0.35f;
                    FireArcVolley(bot, mode, playerTargetPos);
                }
            }
        }

        /// <summary>
        /// Clears all AI bot state, visual crew GameObjects, active arcing projectiles, and any tracked bot ZDOs.
        /// </summary>
        public static void ClearBotsServer()
        {
            long localSessionId = ZDOMan.GetSessionID();

            for (int i = 0; i < ActiveBots.Count; i++)
            {
                BotAgent bot = ActiveBots[i];
                DestroyCrewVisual(bot);

                if (ZDOMan.instance != null && ZNet.instance != null && ZNet.instance.IsServer())
                {
                    for (int z = 0; z < bot.SpawnedPieceZdos.Count; z++)
                    {
                        ZDO zdo = ZDOMan.instance.GetZDO(bot.SpawnedPieceZdos[z]);
                        if (zdo != null && zdo.IsValid())
                        {
                            zdo.SetOwner(localSessionId);
                            ZDOMan.instance.DestroyZDO(zdo);
                        }
                    }
                }

                bot.SpawnedPieceZdos.Clear();
            }

            ActiveBots.Clear();

            for (int i = 0; i < ActiveShots.Count; i++)
            {
                if (ActiveShots[i].VisualObj != null)
                {
                    UnityEngine.Object.Destroy(ActiveShots[i].VisualObj);
                }
            }

            ActiveShots.Clear();
            _trackedGraph = null;
        }

        public static void DisposeMaterials()
        {
            for (int i = 0; i < CreatedMaterials.Count; i++)
            {
                if (CreatedMaterials[i] != null)
                {
                    UnityEngine.Object.Destroy(CreatedMaterials[i]);
                }
            }

            CreatedMaterials.Clear();

            if (_shotMaterial != null)
            {
                UnityEngine.Object.Destroy(_shotMaterial);
                _shotMaterial = null;
            }
        }

        private static void FireArcVolley(BotAgent bot, FloodGameMode mode, Vector3 playerTargetPos)
        {
            Vector3 startPos = bot.CenterPos + new Vector3(0f, 1.7f, 0f);
            Vector3 aimTarget = playerTargetPos;

            // Prefer aiming at an actual surviving player raft piece when available.
            if (!bot.IsDrakkarBot && _trackedGraph != null)
            {
                List<RaftNode> playerNodes = _trackedGraph.GetTeamNodes(1);
                if (playerNodes.Count > 0)
                {
                    RaftNode chosen = playerNodes[UnityEngine.Random.Range(0, playerNodes.Count)];
                    aimTarget = new Vector3(chosen.PosX, chosen.PosY + 0.4f, chosen.PosZ);
                }
            }

            // Add light realistic scatter so shots feel dynamic.
            float scatterRadius = bot.IsDrakkarBot ? 3.5f : 1.6f;
            Vector2 scatter = UnityEngine.Random.insideUnitCircle * scatterRadius;
            aimTarget += new Vector3(scatter.x, 0f, scatter.y);

            float dist = Vector3.Distance(startPos, aimTarget);
            float duration = Mathf.Clamp(dist / 28f, 0.45f, 1.85f);
            float arcHeight = Mathf.Clamp(dist * 0.22f, 2.5f, 12.0f);

            var shot = new ActiveArcShot
            {
                SourceTeamId = bot.TeamId,
                StartPos = startPos,
                TargetPos = aimTarget,
                ArcHeight = arcHeight,
                Duration = duration,
                Elapsed = 0f,
                Damage = mode == FloodGameMode.DrakkarWars ? 75f : 38f,
                IsDrakkarShot = bot.IsDrakkarBot
            };

            if (!GUIManager.IsHeadless())
            {
                shot.VisualObj = CreateZeroZdoArcShotVisual(startPos, bot.IsDrakkarBot);
            }

            ActiveShots.Add(shot);
        }

        private static void TickActiveArcShots(float dt)
        {
            for (int i = ActiveShots.Count - 1; i >= 0; i--)
            {
                ActiveArcShot shot = ActiveShots[i];
                shot.Elapsed += dt;
                float t = Mathf.Clamp01(shot.Elapsed / Mathf.Max(0.05f, shot.Duration));

                Vector3 pos = Vector3.Lerp(shot.StartPos, shot.TargetPos, t);
                pos.y += 4f * shot.ArcHeight * t * (1f - t);

                if (shot.VisualObj != null)
                {
                    Vector3 prevPos = shot.VisualObj.transform.position;
                    shot.VisualObj.transform.position = pos;
                    Vector3 vel = pos - prevPos;
                    if (vel.sqrMagnitude > 0.0001f)
                    {
                        shot.VisualObj.transform.rotation = Quaternion.LookRotation(vel.normalized);
                    }
                }

                if (t >= 1f)
                {
                    ResolveArcShotImpact(shot);
                    if (shot.VisualObj != null)
                    {
                        UnityEngine.Object.Destroy(shot.VisualObj);
                    }

                    ActiveShots.RemoveAt(i);
                }
            }
        }

        private static void ResolveArcShotImpact(ActiveArcShot shot)
        {
            float searchRadius = shot.IsDrakkarShot ? 10.0f : 4.5f;
            Collider[] hits = Physics.OverlapSphere(shot.TargetPos, searchRadius);
            WearNTear closestTarget = null;
            float bestDistSq = float.MaxValue;

            for (int i = 0; i < hits.Length; i++)
            {
                Collider col = hits[i];
                if (col == null)
                {
                    continue;
                }

                WearNTear wnt = col.GetComponentInParent<WearNTear>();
                if (wnt == null)
                {
                    continue;
                }

                ZNetView znv = wnt.GetComponent<ZNetView>();
                ZDO zdo = znv != null && znv.IsValid() ? znv.GetZDO() : null;
                if (zdo == null)
                {
                    continue;
                }

                if (shot.IsDrakkarShot)
                {
                    int shipTeam = zdo.GetInt(FloodZdoKeys.ShipTeam, 0);
                    if (shipTeam <= 0 || shipTeam == shot.SourceTeamId)
                    {
                        continue;
                    }
                }
                else
                {
                    if (!zdo.GetBool(FloodZdoKeys.RaftPiece, false))
                    {
                        continue;
                    }

                    int pieceTeam = zdo.GetInt(FloodZdoKeys.OwnerTeam, 0);
                    if (pieceTeam <= 0 || pieceTeam == shot.SourceTeamId)
                    {
                        continue;
                    }
                }

                float dSq = (wnt.transform.position - shot.TargetPos).sqrMagnitude;
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    closestTarget = wnt;
                }
            }

            if (closestTarget != null)
            {
                Vector3 dir = (shot.TargetPos - shot.StartPos).normalized;
                var hit = new HitData();
                hit.m_damage.m_pierce = shot.Damage * 0.55f;
                hit.m_damage.m_chop = shot.Damage * 0.45f;
                hit.m_point = closestTarget.transform.position;
                hit.m_dir = dir;
                hit.m_toolTier = 2;
                closestTarget.Damage(hit);
            }

            if (!GUIManager.IsHeadless() && ZNetScene.instance != null)
            {
                string vfxName = shot.IsDrakkarShot ? "vfx_siege_explosion" : "vfx_HitSparks";
                GameObject vfxPrefab = ZNetScene.instance.GetPrefab(vfxName);
                if (vfxPrefab != null)
                {
                    ZNetView.m_forceDisableInit = true;
                    try
                    {
                        GameObject vfx = UnityEngine.Object.Instantiate(vfxPrefab, shot.TargetPos, Quaternion.identity);
                        if (vfx != null)
                        {
                            UnityEngine.Object.Destroy(vfx, 3.0f);
                        }
                    }
                    finally
                    {
                        ZNetView.m_forceDisableInit = false;
                    }
                }
            }
        }

        private static GameObject CreateZeroZdoVikingCrewVisual(
            string botName,
            Vector3 worldPos,
            Color cloakColor,
            out Transform bowArmPivot)
        {
            var root = new GameObject("VF_BotCrew_" + botName);
            root.transform.position = worldPos;

            Material tunicMat = CreateSolidMaterial(cloakColor);
            Material ironMat = CreateSolidMaterial(new Color(0.55f, 0.58f, 0.62f, 1f));
            Material woodMat = CreateSolidMaterial(new Color(0.46f, 0.30f, 0.16f, 1f));
            Material skinMat = CreateSolidMaterial(new Color(0.84f, 0.68f, 0.55f, 1f));

            // Torso capsule
            GameObject torso = CreateVisualPrimitive(PrimitiveType.Capsule, "Torso", root.transform, new Vector3(0f, 0.95f, 0f), new Vector3(0.55f, 0.55f, 0.45f), tunicMat);
            torso.transform.localRotation = Quaternion.identity;

            // Head + Viking helm
            CreateVisualPrimitive(PrimitiveType.Sphere, "Head", root.transform, new Vector3(0f, 1.68f, 0f), new Vector3(0.38f, 0.38f, 0.38f), skinMat);
            CreateVisualPrimitive(PrimitiveType.Sphere, "Helm", root.transform, new Vector3(0f, 1.80f, 0f), new Vector3(0.42f, 0.24f, 0.42f), ironMat);

            // Round wooden shield on left side
            CreateVisualPrimitive(PrimitiveType.Cylinder, "Shield", root.transform, new Vector3(-0.36f, 1.05f, 0.15f), new Vector3(0.58f, 0.06f, 0.58f), woodMat)
                .transform.localRotation = Quaternion.Euler(90f, 0f, 25f);

            // Bow arm pivot on right side
            var pivotObj = new GameObject("BowArmPivot");
            pivotObj.transform.SetParent(root.transform, false);
            pivotObj.transform.localPosition = new Vector3(0.34f, 1.22f, 0.08f);
            bowArmPivot = pivotObj.transform;

            CreateVisualPrimitive(PrimitiveType.Cube, "BowStave", bowArmPivot, new Vector3(0f, 0f, 0.38f), new Vector3(0.08f, 0.95f, 0.08f), woodMat);

            return root;
        }

        private static GameObject CreateZeroZdoArcShotVisual(Vector3 startPos, bool isBomb)
        {
            if (_shotMaterial == null)
            {
                _shotMaterial = CreateSolidMaterial(new Color(1.0f, 0.55f, 0.15f, 1f));
            }

            PrimitiveType prim = isBomb ? PrimitiveType.Sphere : PrimitiveType.Capsule;
            GameObject obj = GameObject.CreatePrimitive(prim);
            obj.name = "VF_BotArcShot";
            Collider col = obj.GetComponent<Collider>();
            if (col != null)
            {
                UnityEngine.Object.Destroy(col);
            }

            obj.transform.position = startPos;
            obj.transform.localScale = isBomb ? new Vector3(0.45f, 0.45f, 0.45f) : new Vector3(0.14f, 0.45f, 0.14f);

            Renderer r = obj.GetComponent<Renderer>();
            if (r != null && _shotMaterial != null)
            {
                r.sharedMaterial = _shotMaterial;
            }

            return obj;
        }

        private static GameObject CreateVisualPrimitive(
            PrimitiveType type,
            string name,
            Transform parent,
            Vector3 localPos,
            Vector3 localScale,
            Material mat)
        {
            GameObject go = GameObject.CreatePrimitive(type);
            go.name = name;
            Collider col = go.GetComponent<Collider>();
            if (col != null)
            {
                UnityEngine.Object.Destroy(col);
            }

            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localScale = localScale;

            Renderer r = go.GetComponent<Renderer>();
            if (r != null && mat != null)
            {
                r.sharedMaterial = mat;
            }

            return go;
        }

        private static Material CreateSolidMaterial(Color color)
        {
            Shader shader = Shader.Find("Standard") ?? Shader.Find("Unlit/Color");
            if (shader == null)
            {
                return null;
            }

            var mat = new Material(shader);
            mat.color = color;
            CreatedMaterials.Add(mat);
            return mat;
        }

        private static void UpdateCrewVisual(BotAgent bot, float dt, Vector3 playerTargetPos)
        {
            if (GUIManager.IsHeadless() || bot.CrewVisualRoot == null)
            {
                return;
            }

            bot.AnimPhase += dt * 3.2f;
            float bobY = Mathf.Sin(bot.AnimPhase) * 0.08f;
            bot.CrewVisualRoot.transform.position = bot.CenterPos + new Vector3(0f, bobY, 0f);

            Vector3 flatLook = playerTargetPos - bot.CenterPos;
            flatLook.y = 0f;
            if (flatLook.sqrMagnitude > 0.01f)
            {
                Quaternion targetRot = Quaternion.LookRotation(flatLook.normalized);
                bot.CrewVisualRoot.transform.rotation = Quaternion.Slerp(
                    bot.CrewVisualRoot.transform.rotation,
                    targetRot,
                    Mathf.Clamp01(dt * 6f));
            }

            if (bot.BowArmPivot != null)
            {
                if (bot.RecoilTimer > 0f)
                {
                    bot.RecoilTimer = Mathf.Max(0f, bot.RecoilTimer - dt);
                    bot.BowArmPivot.localRotation = Quaternion.Euler(-24f * (bot.RecoilTimer / 0.35f), 0f, 0f);
                }
                else
                {
                    bot.BowArmPivot.localRotation = Quaternion.Euler(-8f + (Mathf.Sin(bot.AnimPhase * 0.7f) * 4f), 0f, 0f);
                }
            }
        }

        private static void DestroyCrewVisual(BotAgent bot)
        {
            if (bot != null && bot.CrewVisualRoot != null)
            {
                UnityEngine.Object.Destroy(bot.CrewVisualRoot);
                bot.CrewVisualRoot = null;
                bot.BowArmPivot = null;
            }
        }
    }
}
