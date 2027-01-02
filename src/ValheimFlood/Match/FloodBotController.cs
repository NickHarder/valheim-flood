#nullable disable
using System;
using System.Collections.Generic;
using Jotunn.Managers;
using UnityEngine;
using ValheimFlood.Arena;
using ValheimFlood.Combat;
using ValheimFlood.Config;
using ValheimFlood.Core;
using ValheimFlood.UI;
using ValheimFlood.Visuals;

namespace ValheimFlood.Match
{
    /// <summary>
    /// Server-authoritative AI 2.0 controller for ValheimFlood v1.1.0:
    /// - Multi-mode slot-filling AI Jarls across ClassicFlood, TeamFlood, and PracticeDockyard
    ///   registered in FloodEconomyEngine so they appear live on [O] Scoreboard.
    /// - 4-tier cross-round raft &amp; weapon/armor progression with non-persistent ZDOs.
    /// - Cut-vertex vulnerability targeting via RaftTargetSelector.
    /// - Connected-component-anchored movement + [P] BombLava survival clutches.
    /// - 3-Role Drakkar AI Warship Crew (Helmsman, Broadside Gunner, Bosun) using DrakkarCrewTactics.
    /// - 10 Hz zero-GC VF_BotSync broadcast driving client VikingVisualCloneFactory proxies.
    /// </summary>
    public static class FloodBotController
    {
        public const byte RoleRaftJarl = 0;
        public const byte RoleDrakkarHelmsman = 1;
        public const byte RoleDrakkarGunner = 2;
        public const byte RoleDrakkarBosun = 3;

        private const float BotSyncIntervalSec = 0.10f; // 10 Hz
        private const float DefaultBotMaxHp = 120f;
        private const float BoarderDetectRadiusMeters = 12f;
        private const float BasaltSearchRadiusMeters = 14f;
        private const float SubmergeHeadOffsetMeters = 0.65f;
        // Exclude IgnoreRaycast (2), Water (4), character (9), and character_trigger (26)
        private const int BotNavSurfaceMask = ~((1 << 2) | (1 << 4) | (1 << 9) | (1 << 26));
        private static readonly RaycastHit[] NavSnapHitsBuffer = new RaycastHit[12];

        private sealed class BotProgression
        {
            public int Tier = 1; // 1..4
        }

        private sealed class BotAgent
        {
            public int BotId;
            public int Index;
            public int TeamId;
            public byte Role;
            public int Tier = 1;
            public string PeerId = string.Empty;
            public string DisplayName = string.Empty;
            public Vector3 Pos;
            public Vector3 TargetPos;
            public float YawDeg;
            public float Speed;
            public float Hp = DefaultBotMaxHp;
            public float MaxHp = DefaultBotMaxHp;
            public bool IsAlive = true;
            public bool IsDrakkarBot;

            // Flood survival state
            public bool InWater;
            public bool IsSwimming;
            public float SwimElapsed;
            public int BasaltCharges = 1;
            public bool OnBasaltPad;
            public Vector3 BasaltPadPos;
            public float BasaltPadRemaining;

            // Action flags / timers
            public float FireTimer;
            public float FiringVisualTimer;
            public float BombThrowVisualTimer;
            public float GrapplingVisualTimer;
            public float WaveRoarVisualTimer;
            public float RepairChannelRemaining;
            public float RepairCooldown;
            public float CatapultReloadTimer;
            public float BosunPatrolPhase;

            // Drakkar crew local anchor offset & ship-local motion tracking (zero moonwalk!)
            public Vector3 ShipLocalOffset;
            public bool HasPrevShipLocalPos;
            public Vector3 PrevShipLocalPos;
            public float BuildPatrolPhase;
            public float BuildHammerCycleTimer;
            public int CombatWeaponHash;

            // Grounded & Naval Bot AI 3.0 navigation state (zero Queue<T>)
            public Vector3 StuckCheckAnchorPos;
            public bool HasStuckAnchor;
            public float StuckWindowElapsed;
            public int UnwedgeAttemptCount;
            public float UnwedgeHoldRemaining;
            public Vector3 UnwedgeDir;
            public Vector3 MoveHeading = Vector3.forward;

            // Cached Valheim 1.0 VisEquipment int hashes
            public int WeaponHash;
            public int ChestHash;
            public int LegHash;
            public int HelmetHash;
            public int CapeHash;
            public int ShieldHash;
            public int HairHash;
            public int BeardHash;

            public readonly List<ZDOID> SpawnedPieceZdos = new List<ZDOID>(24);
        }

        private sealed class ClientBotVisualState
        {
            public int BotId;
            public int TeamId;
            public byte Role;
            public string DisplayName = string.Empty;
            public Vector3 TargetPos;
            public float YawDeg;
            public float Speed;
            public byte ActionFlags;
            public bool IsAlive = true;
            public VikingVisualCloneFactory.VikingVisualProxy Proxy;
        }

        private sealed class ActiveArcShot
        {
            public int SourceTeamId;
            public string SourcePeerId = string.Empty;
            public Vector3 StartPos;
            public Vector3 TargetPos;
            public float ArcHeight;
            public float Duration;
            public float Elapsed;
            public float Damage;
            public bool IsDrakkarShot;
            public bool IsArmadaShot;
            public bool IsExplosive;
            public Character DirectTargetCreature;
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

        private static readonly string[] JarlNames =
        {
            "Jarl Skall",
            "Jarl Astrid",
            "Jarl Bjorn"
        };

        private static readonly string[] BotHairPrefabs = { "Hair1", "Hair2", "Hair3", "Hair4", "Hair5" };
        private static readonly string[] BotBeardPrefabs = { "Beard1", "Beard2", "Beard3", "Beard4", "Beard5", "Beard6" };

        // Tier 1 (10 pieces): Pine Raft — 4 wood_floor + 2 wood_logwall + 4 wood_wall (Net +12.0)
        private static readonly RaftTemplatePiece[] Tier1PineRaft =
        {
            new RaftTemplatePiece("wood_floor",   -1f,  0.0f, -1f,   0f),
            new RaftTemplatePiece("wood_floor",    1f,  0.0f, -1f,   0f),
            new RaftTemplatePiece("wood_floor",   -1f,  0.0f,  1f,   0f),
            new RaftTemplatePiece("wood_floor",    1f,  0.0f,  1f,   0f),
            new RaftTemplatePiece("wood_logwall", -2.1f, -0.1f, 0f,  90f),
            new RaftTemplatePiece("wood_logwall",  2.1f, -0.1f, 0f,  90f),
            new RaftTemplatePiece("wood_wall",     0f,  0.6f, -2.0f,  0f),
            new RaftTemplatePiece("wood_wall",     0f,  0.6f,  2.0f, 180f),
            new RaftTemplatePiece("wood_wall",    -2.0f, 0.6f,  0f,  90f),
            new RaftTemplatePiece("wood_wall",     2.0f, 0.6f,  0f,  90f)
        };

        // Tier 2 (14 pieces): Corewood Catamaran — 6 wood_floor + 4 wood_logwall + 2 wood_wall + 2 wood_beam (Net +24.0)
        private static readonly RaftTemplatePiece[] Tier2CorewoodCatamaran =
        {
            new RaftTemplatePiece("wood_floor",   -2f,  0.0f, -1f,   0f),
            new RaftTemplatePiece("wood_floor",    0f,  0.0f, -1f,   0f),
            new RaftTemplatePiece("wood_floor",    2f,  0.0f, -1f,   0f),
            new RaftTemplatePiece("wood_floor",   -2f,  0.0f,  1f,   0f),
            new RaftTemplatePiece("wood_floor",    0f,  0.0f,  1f,   0f),
            new RaftTemplatePiece("wood_floor",    2f,  0.0f,  1f,   0f),
            new RaftTemplatePiece("wood_logwall", -3.0f, -0.1f, 0f,  90f),
            new RaftTemplatePiece("wood_logwall",  3.0f, -0.1f, 0f,  90f),
            new RaftTemplatePiece("wood_logwall",  0f,  -0.1f, -2.0f, 0f),
            new RaftTemplatePiece("wood_logwall",  0f,  -0.1f,  2.0f, 0f),
            new RaftTemplatePiece("wood_wall",    -1f,  0.8f, -2.0f,  0f),
            new RaftTemplatePiece("wood_wall",     1f,  0.8f,  2.0f, 180f),
            new RaftTemplatePiece("wood_beam",    -1f,  0.2f,  0f,    0f),
            new RaftTemplatePiece("wood_beam",     1f,  0.2f,  0f,    0f)
        };

        // Tier 3 (18 pieces): Darkwood Bulwark Fortress — 6 wood_floor + 4 wood_logwall + 6 darkwood_wall + 2 wood_beam (Net +22.0)
        private static readonly RaftTemplatePiece[] Tier3DarkwoodFortress =
        {
            new RaftTemplatePiece("wood_floor",    -2f,  0.0f, -1f,   0f),
            new RaftTemplatePiece("wood_floor",     0f,  0.0f, -1f,   0f),
            new RaftTemplatePiece("wood_floor",     2f,  0.0f, -1f,   0f),
            new RaftTemplatePiece("wood_floor",    -2f,  0.0f,  1f,   0f),
            new RaftTemplatePiece("wood_floor",     0f,  0.0f,  1f,   0f),
            new RaftTemplatePiece("wood_floor",     2f,  0.0f,  1f,   0f),
            new RaftTemplatePiece("wood_logwall",  -3.0f, -0.1f, 0f,  90f),
            new RaftTemplatePiece("wood_logwall",   3.0f, -0.1f, 0f,  90f),
            new RaftTemplatePiece("wood_logwall",   0f,  -0.1f, -2.0f, 0f),
            new RaftTemplatePiece("wood_logwall",   0f,  -0.1f,  2.0f, 0f),
            new RaftTemplatePiece("darkwood_wall", -2f,  0.8f, -2.0f,  0f),
            new RaftTemplatePiece("darkwood_wall",  0f,  0.8f, -2.0f,  0f),
            new RaftTemplatePiece("darkwood_wall",  2f,  0.8f, -2.0f,  0f),
            new RaftTemplatePiece("darkwood_wall", -2f,  0.8f,  2.0f, 180f),
            new RaftTemplatePiece("darkwood_wall",  0f,  0.8f,  2.0f, 180f),
            new RaftTemplatePiece("darkwood_wall",  2f,  0.8f,  2.0f, 180f),
            new RaftTemplatePiece("wood_beam",     -1f,  0.2f,  0f,    0f),
            new RaftTemplatePiece("wood_beam",      1f,  0.2f,  0f,    0f)
        };

        // Tier 4 (22 pieces): Turret & Shield Bastion (Net +9.0)
        private static readonly RaftTemplatePiece[] Tier4TurretBastion =
        {
            new RaftTemplatePiece("wood_floor",            -2f,  0.0f, -2f,   0f),
            new RaftTemplatePiece("wood_floor",             0f,  0.0f, -2f,   0f),
            new RaftTemplatePiece("wood_floor",             2f,  0.0f, -2f,   0f),
            new RaftTemplatePiece("wood_floor",            -2f,  0.0f,  2f,   0f),
            new RaftTemplatePiece("wood_floor",             0f,  0.0f,  2f,   0f),
            new RaftTemplatePiece("wood_floor",             2f,  0.0f,  2f,   0f),
            new RaftTemplatePiece("blackmarble_floor",     -1f,  0.0f,  0f,   0f),
            new RaftTemplatePiece("blackmarble_floor",      1f,  0.0f,  0f,   0f),
            new RaftTemplatePiece("wood_logwall",          -3.0f, -0.1f, 0f,  90f),
            new RaftTemplatePiece("wood_logwall",           3.0f, -0.1f, 0f,  90f),
            new RaftTemplatePiece("wood_logwall",           0f,  -0.1f, -3.0f, 0f),
            new RaftTemplatePiece("wood_logwall",           0f,  -0.1f,  3.0f, 0f),
            new RaftTemplatePiece("darkwood_wall",         -2f,  0.8f, -3.0f,  0f),
            new RaftTemplatePiece("darkwood_wall",          0f,  0.8f, -3.0f,  0f),
            new RaftTemplatePiece("darkwood_wall",          2f,  0.8f, -3.0f,  0f),
            new RaftTemplatePiece("darkwood_wall",         -2f,  0.8f,  3.0f, 180f),
            new RaftTemplatePiece("darkwood_wall",          0f,  0.8f,  3.0f, 180f),
            new RaftTemplatePiece("darkwood_wall",          2f,  0.8f,  3.0f, 180f),
            new RaftTemplatePiece("wood_beam",             -1f,  0.2f, -1f,    0f),
            new RaftTemplatePiece("wood_beam",              1f,  0.2f,  1f,    0f),
            new RaftTemplatePiece("piece_shieldgenerator", -1f,  0.3f,  0f,    0f),
            new RaftTemplatePiece("piece_turret",           1f,  0.3f,  0f,    0f)
        };

        private static readonly Dictionary<string, BotProgression> ProgressionByPeer =
            new Dictionary<string, BotProgression>(StringComparer.OrdinalIgnoreCase);

        private static readonly List<BotAgent> ActiveBots = new List<BotAgent>(6);
        private static readonly List<ActiveArcShot> ActiveShots = new List<ActiveArcShot>(24);
        private static readonly List<Material> CreatedMaterials = new List<Material>(8);

        // Pre-allocated zero-GC scratch collections (NEVER use Queue<T>!)
        private static readonly List<FloodBotSyncEntry> SyncPool = new List<FloodBotSyncEntry>(12);
        private static readonly List<FloodBotSyncEntry> SyncScratch = new List<FloodBotSyncEntry>(12);
        private static readonly List<int> BfsScratch = new List<int>(64);
        private static readonly List<int> CompScratch = new List<int>(64);
        private static readonly List<int> BestCompScratch = new List<int>(64);
        private static readonly List<bool> VisitedScratch = new List<bool>(64);
        private static readonly List<int> StaleClientBotIds = new List<int>(12);
        private static readonly HashSet<int> SeenClientBotIds = new HashSet<int>();

        private static readonly Dictionary<int, ClientBotVisualState> ClientBots =
            new Dictionary<int, ClientBotVisualState>(12);

        private static RaftStructuralGraph _trackedGraph;
        private static FloodEconomyEngine _trackedEconomy;
        private static Dictionary<int, ZDOID> _trackedRaftZdoMap;
        private static Vector3 _trackedOceanCenter;
        private static Vector3 _prevEnemyShipPos;
        private static bool _hasPrevEnemyShipPos;
        private static Vector3 _enemyShipVelocity;
        private static float _botSyncAccum;
        private static Material _shotMaterial;

        /// <summary>
        /// Server callback invoked when a bot's arcing shot hits an enemy raft piece: (botPeerId, pieceId, damage).
        /// </summary>
        public static Action<string, int, float> OnBotDealtRaftDamageServer;

        /// <summary>
        /// Server callback wired by FloodStateMachine to resolve the highest-priority live RagnarokArmada creature target.
        /// </summary>
        public static Func<Vector3, float, (bool Found, Vector3 Pos, Character Target)> ResolvePriorityArmadaTargetServer;

        /// <summary>
        /// Server callback wired by FloodStateMachine when a friendly Armada Bosun bot completes a Plank Repair.
        /// </summary>
        public static Action<string> OnArmadaBotRepairCompletedServer;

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

        public static void ResetMatchProgression()
        {
            ProgressionByPeer.Clear();
        }

        /// <summary>
        /// Backward-compatible PracticeDockyard overload.
        /// </summary>
        public static void SpawnAiRivalRaftsServer(int botCount, RaftStructuralGraph graph, FloodBalanceData balance)
        {
            SpawnAiRivalRaftsServer(
                botCount,
                FloodGameMode.PracticeDockyard,
                1,
                graph,
                null,
                balance,
                null,
                new[] { 1 });
        }

        /// <summary>
        /// Multi-mode slot-filling AI Jarl spawner for ClassicFlood, TeamFlood, and PracticeDockyard.
        /// Fills unoccupied dry-dock bays 1..4 up to <paramref name="botCount"/>, registers bots in
        /// <see cref="FloodEconomyEngine"/> (<c>isBot: true</c>), upgrades across 4 raft/weapon tiers
        /// using earned gold, and records non-persistent ZDOs in <paramref name="raftZdoMap"/>.
        /// </summary>
        public static void SpawnAiRivalRaftsServer(
            int botCount,
            FloodGameMode mode,
            int currentRound,
            RaftStructuralGraph graph,
            FloodEconomyEngine economy,
            FloodBalanceData balance,
            Dictionary<int, ZDOID> raftZdoMap,
            ICollection<int> occupiedHumanBays)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return;
            }

            ClearBotsServer();
            _trackedGraph = graph;
            _trackedEconomy = economy;
            _trackedRaftZdoMap = raftZdoMap;

            int desiredBots = mode == FloodGameMode.PracticeDockyard
                ? Mathf.Clamp(botCount > 0 ? botCount : 2, 1, 3)
                : Mathf.Clamp(botCount, 0, 3);

            if (desiredBots <= 0)
            {
                return;
            }

            var freeBays = new List<int>(4);
            for (int bay = 1; bay <= 4; bay++)
            {
                if (occupiedHumanBays == null || !occupiedHumanBays.Contains(bay))
                {
                    freeBays.Add(bay);
                }
            }

            int spawnCount = Math.Min(desiredBots, freeBays.Count);
            if (spawnCount <= 0)
            {
                return;
            }

            float baseFireInterval = balance != null ? Mathf.Max(0.5f, balance.BotFireIntervalSec) : 3.2f;
            ZNetScene netScene = ZNetScene.instance;

            for (int idx = 0; idx < spawnCount; idx++)
            {
                int baySlot = freeBays[idx];
                int teamId = baySlot;
                string peerId = $"bot_jarl_{idx + 1}";
                string displayName = JarlNames[idx % JarlNames.Length];

                PlayerMatchState econState = economy != null
                    ? economy.RegisterPlayer(peerId, displayName, teamId, isBot: true)
                    : null;

                int tier = ResolveAndPurchaseNextBotTier(peerId, econState, currentRound);
                RaftTemplatePiece[] template = GetRaftTemplateForTier(tier);
                Vector3 rawBayCenter = FloodBasinManager.GetBuildBayCenter(baySlot);
                Vector3 bayCenter = FloodBasinManager.IsCoastalOceanMode
                    ? FloodBasinManager.ResolveDeepOffshoreWaterPosition(
                        rawBayCenter,
                        CoastalHarborMath.MinRivalBoatWaterDepthMeters)
                    : rawBayCenter;

                var agent = new BotAgent
                {
                    BotId = idx + 1,
                    Index = idx,
                    TeamId = teamId,
                    Role = RoleRaftJarl,
                    Tier = tier,
                    PeerId = peerId,
                    DisplayName = displayName,
                    Pos = bayCenter + new Vector3(0f, 0.35f, 0f),
                    TargetPos = bayCenter + new Vector3(0f, 0.35f, 0f),
                    YawDeg = ComputeYawToward(bayCenter, FloodBasinManager.BasinOrigin),
                    Hp = DefaultBotMaxHp,
                    MaxHp = DefaultBotMaxHp,
                    IsAlive = true,
                    IsDrakkarBot = false,
                    BasaltCharges = 1,
                    FireTimer = baseFireInterval * (0.65f + (0.30f * idx))
                };

                AssignJarlEquipmentHashes(agent, tier, idx, teamId);

                // Coastal Shipwright AI upgrade: in CoastalOcean mode on Round >= 2 (or higher tier with gold),
                // some AI Jarls upgrade directly to a real sailing Karve or Longship + deck turret mount!
                bool upgradedToShipwrightHull = false;
                if (FloodBasinManager.IsCoastalOceanMode && (currentRound >= 2 || tier >= 2))
                {
                    int botGold = econState != null ? econState.PersonalGold : (currentRound * 220);
                    int longshipCost = DrakkarShipEngine.GetShipwrightHullCost(FloodShipClass.Longship);
                    int karveCost = DrakkarShipEngine.GetShipwrightHullCost(FloodShipClass.Karve);
                    int turretCost = DrakkarShipEngine.GetShipwrightMountCost("turret");
                    Vector3 harborOrigin = FloodBasinManager.BasinOrigin;

                    FloodShipClass? desiredHull = null;
                    int hullCost = 0;
                    if ((currentRound >= 3 || tier >= 3) && botGold >= longshipCost)
                    {
                        desiredHull = FloodShipClass.Longship;
                        hullCost = longshipCost;
                    }
                    else if ((currentRound >= 2 && (idx % 2 == 0 || botGold >= karveCost + turretCost)) && botGold >= karveCost)
                    {
                        desiredHull = FloodShipClass.Karve;
                        hullCost = karveCost;
                    }

                    if (desiredHull.HasValue &&
                        DrakkarShipEngine.SpawnOrUpgradeCoastalShipwrightHullServer(
                            teamId,
                            desiredHull.Value,
                            bayCenter,
                            harborOrigin,
                            balance))
                    {
                        upgradedToShipwrightHull = true;
                        // Ensure zero loose custom raft nodes remain in graph/map beside the upgraded Karve/Longship.
                        if (graph != null)
                        {
                            List<RaftNode> staleNodes = graph.GetTeamNodes(teamId);
                            for (int s = 0; s < staleNodes.Count; s++)
                            {
                                int staleId = staleNodes[s].PieceId;
                                graph.RemovePiece(staleId);
                                raftZdoMap?.Remove(staleId);
                            }
                        }
                        agent.SpawnedPieceZdos.Clear();

                        if (econState != null && hullCost > 0)
                        {
                            econState.PersonalGold = Math.Max(0, econState.PersonalGold - hullCost);
                        }

                        botGold -= hullCost;
                        if (botGold >= turretCost &&
                            DrakkarShipEngine.AddCoastalShipwrightMountServer(
                                teamId,
                                "turret",
                                bayCenter,
                                harborOrigin,
                                balance))
                        {
                            if (econState != null)
                            {
                                econState.PersonalGold = Math.Max(0, econState.PersonalGold - turretCost);
                            }
                        }

                        Vector3 deckSpawn = DrakkarShipEngine.GetTeamDeckSpawn(teamId);
                        if (deckSpawn.sqrMagnitude > 0.01f)
                        {
                            agent.Pos = deckSpawn;
                            agent.TargetPos = deckSpawn;
                        }
                    }
                }

                if (!upgradedToShipwrightHull)
                {
                    for (int p = 0; p < template.Length; p++)
                    {
                        RaftTemplatePiece tpl = template[p];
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
                            wnt.m_noRoofWear = true;
                            wnt.m_support = 100f;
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
                                zdo.Persistent = false;
                                zdo.Set(FloodZdoKeys.RoundPiece, true);
                                zdo.Set(FloodZdoKeys.RaftPiece, true);
                                zdo.Set(FloodZdoKeys.OwnerTeam, teamId);
                                zdo.Set(FloodZdoKeys.PieceId, pieceId);

                                if (string.Equals(tpl.PrefabName, "piece_shieldgenerator", StringComparison.OrdinalIgnoreCase))
                                {
                                    zdo.Set(ZDOVars.s_fuel, 10f);
                                    ShieldGenerator sg = spawned.GetComponent<ShieldGenerator>();
                                    if (sg != null)
                                    {
                                        sg.SetFuel(10f);
                                    }
                                }
                                else if (string.Equals(tpl.PrefabName, "piece_turret", StringComparison.OrdinalIgnoreCase))
                                {
                                    zdo.Set(ZDOVars.s_ammo, 20);
                                    zdo.Set(ZDOVars.s_ammoType, "TurretBolt");
                                    Turret turret = spawned.GetComponent<Turret>();
                                    if (turret != null)
                                    {
                                        turret.m_targetPlayers = false;
                                        turret.m_targetEnemies = false;
                                    }
                                }

                                agent.SpawnedPieceZdos.Add(zdo.m_uid);
                                if (raftZdoMap != null)
                                {
                                    raftZdoMap[pieceId] = zdo.m_uid;
                                }
                            }
                        }
                    }
                }

                ActiveBots.Add(agent);
            }

            BroadcastBotSyncNowServer();
            Jotunn.Logger.LogInfo($"[ValheimFlood] Spawned {ActiveBots.Count} AI Jarl(s) in {mode} (Round {currentRound}).");
        }

        /// <summary>
        /// Backward-compatible Drakkar solo practice entry point — spawns the full 3-role Drakkar AI Warship Crew.
        /// </summary>
        public static void SpawnDrakkarPracticeBotServer(Vector3 enemyShipPos, int enemyTeamId, FloodBalanceData balance)
        {
            SpawnDrakkarCrewServer(enemyTeamId, enemyShipPos, Vector3.zero, null, balance);
        }

        /// <summary>
        /// Spawns a 3-Role Drakkar AI Warship Crew (Helmsman, Broadside Gunner, Bosun) on <paramref name="aiTeamId"/>.
        /// </summary>
        public static void SpawnDrakkarCrewServer(
            int aiTeamId,
            Vector3 fallbackShipPos,
            Vector3 oceanCenter,
            FloodEconomyEngine economy,
            FloodBalanceData balance)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return;
            }

            ClearBotsServer();
            _trackedEconomy = economy;
            _trackedOceanCenter = oceanCenter;
            _hasPrevEnemyShipPos = false;
            _enemyShipVelocity = Vector3.zero;

            float baseFireInterval = balance != null ? Mathf.Max(0.5f, balance.BotFireIntervalSec) : 3.2f;
            bool isKarve = (aiTeamId == 1 ? DrakkarShipEngine.RedShipState : DrakkarShipEngine.BlueShipState)?.ShipClass == FloodShipClass.Karve;

            Vector3 shipPos = fallbackShipPos;
            Vector3 shipFwd = Vector3.forward;
            if (DrakkarShipEngine.TryGetShipTransform(aiTeamId, out Vector3 livePos, out Vector3 liveFwd))
            {
                shipPos = livePos;
                shipFwd = liveFwd;
            }

            string fleetTag = aiTeamId == 1 ? "Ravens" : "Wolves";

            // Role 1: Helmsman (stern rudder)
            Vector3 helmOffset = isKarve ? new Vector3(0f, 1.25f, -2.7f) : new Vector3(0f, 1.65f, -5.2f);
            AddDrakkarCrewMember(
                botId: 1,
                index: 0,
                teamId: aiTeamId,
                role: RoleDrakkarHelmsman,
                peerId: $"bot_drakkar_helm_{aiTeamId}",
                displayName: $"{fleetTag} Helmsman",
                shipPos: shipPos,
                shipFwd: shipFwd,
                localOffset: helmOffset,
                fireInterval: baseFireInterval * 1.4f,
                economy: economy);

            // Role 2: Broadside Gunner (midship catapult)
            Vector3 gunnerOffset = isKarve ? new Vector3(1.0f, 1.15f, 0.7f) : new Vector3(1.9f, 1.55f, 2.0f);
            AddDrakkarCrewMember(
                botId: 2,
                index: 1,
                teamId: aiTeamId,
                role: RoleDrakkarGunner,
                peerId: $"bot_drakkar_gunner_{aiTeamId}",
                displayName: $"{fleetTag} Gunner",
                shipPos: shipPos,
                shipFwd: shipFwd,
                localOffset: gunnerOffset,
                fireInterval: baseFireInterval,
                economy: economy);

            // Role 3: Bosun (patrolling above PowderKeg, fighting boarders, channeling [P] repair)
            Vector3 bosunOffset = isKarve ? new Vector3(0f, 1.15f, -1.6f) : new Vector3(0f, 1.50f, -3.5f);
            AddDrakkarCrewMember(
                botId: 3,
                index: 2,
                teamId: aiTeamId,
                role: RoleDrakkarBosun,
                peerId: $"bot_drakkar_bosun_{aiTeamId}",
                displayName: $"{fleetTag} Bosun",
                shipPos: shipPos,
                shipFwd: shipFwd,
                localOffset: bosunOffset,
                fireInterval: baseFireInterval * 0.9f,
                economy: economy);

            BroadcastBotSyncNowServer();
            Jotunn.Logger.LogInfo($"[ValheimFlood] Spawned 3-role Drakkar AI crew for Team {aiTeamId}.");
        }

        /// <summary>
        /// Spawns up to 2 friendly Team 1 AI crewmates (Bosun Bjorn + Gunner Astrid) aboard the
        /// RagnarokArmada co-op flagship whenever human crew count &lt; 4.
        /// </summary>
        public static void SpawnArmadaFriendlyCrewServer(
            int humanCount,
            Vector3 flagshipPos,
            Vector3 oceanCenter,
            FloodEconomyEngine economy,
            FloodBalanceData balance)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return;
            }

            ClearBotsServer();
            _trackedEconomy = economy;
            _trackedOceanCenter = oceanCenter;
            _hasPrevEnemyShipPos = false;
            _enemyShipVelocity = Vector3.zero;

            int desiredCrew = Math.Min(2, Math.Max(0, 4 - Math.Max(0, humanCount)));
            if (desiredCrew <= 0)
            {
                return;
            }

            float baseFireInterval = balance != null ? Mathf.Max(0.5f, balance.BotFireIntervalSec) : 3.2f;
            bool isKarve = DrakkarShipEngine.RedShipState?.ShipClass == FloodShipClass.Karve;

            Vector3 shipPos = flagshipPos;
            Vector3 shipFwd = Vector3.forward;
            if (DrakkarShipEngine.TryGetShipTransform(1, out Vector3 livePos, out Vector3 liveFwd))
            {
                shipPos = livePos;
                shipFwd = liveFwd;
            }

            // Friendly Bosun Bjorn (takes helm when unmanned + channels [P] Plank Repair + repels boarders)
            Vector3 bosunOffset = isKarve ? new Vector3(0f, 1.25f, -2.2f) : new Vector3(0f, 1.60f, -4.6f);
            AddDrakkarCrewMember(
                botId: 101,
                index: 0,
                teamId: 1,
                role: RoleDrakkarBosun,
                peerId: "bot_armada_bosun",
                displayName: "Bosun Bjorn",
                shipPos: shipPos,
                shipFwd: shipFwd,
                localOffset: bosunOffset,
                fireInterval: baseFireInterval * 0.85f,
                economy: economy);

            if (desiredCrew >= 2)
            {
                // Friendly Gunner Astrid (fires broadside Catapults + targets priority mythic waves)
                Vector3 gunnerOffset = isKarve ? new Vector3(1.0f, 1.15f, 0.7f) : new Vector3(1.9f, 1.55f, 2.0f);
                AddDrakkarCrewMember(
                    botId: 102,
                    index: 1,
                    teamId: 1,
                    role: RoleDrakkarGunner,
                    peerId: "bot_armada_gunner",
                    displayName: "Gunner Astrid",
                    shipPos: shipPos,
                    shipFwd: shipFwd,
                    localOffset: gunnerOffset,
                    fireInterval: baseFireInterval * 0.80f,
                    economy: economy);
            }

            BroadcastBotSyncNowServer();
            Jotunn.Logger.LogInfo($"[ValheimFlood] Spawned {ActiveBots.Count} friendly RagnarokArmada AI crewmate(s) on Team 1.");
        }

        /// <summary>
        /// Triggers the "emote_roar" wave warhorn animation across all active AI crew bots.
        /// </summary>
        public static void TriggerWaveRoarServer(float durationSec = 2.2f)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return;
            }

            float safeDur = Mathf.Clamp(durationSec, 0.5f, 5.0f);
            for (int i = 0; i < ActiveBots.Count; i++)
            {
                if (ActiveBots[i] != null && ActiveBots[i].IsAlive)
                {
                    ActiveBots[i].WaveRoarVisualTimer = safeDur;
                }
            }

            BroadcastBotSyncNowServer();
        }

        public static void TickServer(
            float dt,
            FloodPhase phase,
            FloodGameMode mode,
            Vector3 playerTargetPos,
            FloodBalanceData balance)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer() || dt <= 0f)
            {
                return;
            }

            TickActiveArcShots(dt);

            if (ActiveBots.Count == 0)
            {
                return;
            }

            if (mode == FloodGameMode.DrakkarWars)
            {
                TickDrakkarCrewServer(dt, phase, playerTargetPos, balance);
            }
            else if (mode == FloodGameMode.RagnarokArmada)
            {
                TickArmadaFriendlyCrewServer(dt, phase, balance);
            }
            else
            {
                TickFloodJarlsServer(dt, phase, mode, playerTargetPos, balance);
            }

            _botSyncAccum += dt;
            if (_botSyncAccum >= BotSyncIntervalSec)
            {
                _botSyncAccum -= BotSyncIntervalSec;
                BroadcastBotSyncNowServer();
            }
        }

        public static void ApplyClientBotSync(List<FloodBotSyncEntry> entries)
        {
            if (GUIManager.IsHeadless())
            {
                return;
            }

            SeenClientBotIds.Clear();

            if (entries != null)
            {
                for (int i = 0; i < entries.Count; i++)
                {
                    FloodBotSyncEntry e = entries[i];
                    if (e == null)
                    {
                        continue;
                    }

                    SeenClientBotIds.Add(e.BotId);

                    if (!e.IsAlive)
                    {
                        if (ClientBots.TryGetValue(e.BotId, out ClientBotVisualState deadState))
                        {
                            deadState.IsAlive = false;
                            deadState.Proxy?.Dispose();
                            deadState.Proxy = null;
                            ClientBots.Remove(e.BotId);
                        }

                        continue;
                    }

                    if (!ClientBots.TryGetValue(e.BotId, out ClientBotVisualState state))
                    {
                        state = new ClientBotVisualState
                        {
                            BotId = e.BotId,
                            TeamId = e.TeamId,
                            Role = e.Role,
                            DisplayName = e.DisplayName ?? string.Empty,
                            TargetPos = new Vector3(e.PosX, e.PosY, e.PosZ),
                            YawDeg = e.YawDeg,
                            Speed = e.Speed,
                            ActionFlags = e.ActionFlags,
                            IsAlive = true,
                            Proxy = VikingVisualCloneFactory.CreateProxy(e.DisplayName, e.TeamId, e)
                        };
                        ClientBots[e.BotId] = state;
                    }
                    else
                    {
                        state.TeamId = e.TeamId;
                        state.Role = e.Role;
                        state.TargetPos = new Vector3(e.PosX, e.PosY, e.PosZ);
                        state.YawDeg = e.YawDeg;
                        state.Speed = e.Speed;
                        state.ActionFlags = e.ActionFlags;
                        state.IsAlive = true;

                        if (state.Proxy == null)
                        {
                            state.Proxy = VikingVisualCloneFactory.CreateProxy(e.DisplayName, e.TeamId, e);
                        }
                        else
                        {
                            state.Proxy.ApplyEquipment(
                                e.WeaponHash,
                                e.ChestHash,
                                e.LegHash,
                                e.HelmetHash,
                                e.CapeHash,
                                e.ShieldHash,
                                e.HairHash,
                                e.BeardHash);
                        }
                    }
                }
            }

            StaleClientBotIds.Clear();
            foreach (KeyValuePair<int, ClientBotVisualState> kvp in ClientBots)
            {
                if (!SeenClientBotIds.Contains(kvp.Key))
                {
                    StaleClientBotIds.Add(kvp.Key);
                }
            }

            for (int i = 0; i < StaleClientBotIds.Count; i++)
            {
                int id = StaleClientBotIds[i];
                if (ClientBots.TryGetValue(id, out ClientBotVisualState stale))
                {
                    stale.Proxy?.Dispose();
                    ClientBots.Remove(id);
                }
            }

            StaleClientBotIds.Clear();
        }

        public static void TickClientVisuals(float dt)
        {
            if (GUIManager.IsHeadless() || ClientBots.Count == 0 || dt <= 0f)
            {
                return;
            }

            foreach (KeyValuePair<int, ClientBotVisualState> kvp in ClientBots)
            {
                ClientBotVisualState state = kvp.Value;
                if (state == null || !state.IsAlive || state.Proxy == null)
                {
                    continue;
                }

                bool inWater = (state.ActionFlags & FloodBotSyncEntry.FlagInWater) != 0;
                bool firing = (state.ActionFlags & FloodBotSyncEntry.FlagFiring) != 0;
                bool swimming = (state.ActionFlags & FloodBotSyncEntry.FlagSwimming) != 0;
                bool repairing = (state.ActionFlags & FloodBotSyncEntry.FlagRepairing) != 0;
                bool throwingBomb = (state.ActionFlags & FloodBotSyncEntry.FlagBombLavaThrow) != 0;
                bool grappling = (state.ActionFlags & FloodBotSyncEntry.FlagGrappling) != 0;
                bool staggered = (state.ActionFlags & FloodBotSyncEntry.FlagStaggered) != 0;
                bool waveRoar = (state.ActionFlags & FloodBotSyncEntry.FlagWaveRoar) != 0;

                Ship teamShip = DrakkarShipEngine.TryGetLiveTeamShip(state.TeamId);
                Transform shipTr = teamShip != null ? teamShip.transform : null;
                bool isHelmsman = state.Role == RoleDrakkarHelmsman;

                state.Proxy.ApplyPose(
                    state.TargetPos,
                    state.YawDeg,
                    state.Speed,
                    inWater,
                    swimming,
                    firing,
                    repairing,
                    throwingBomb,
                    grappling,
                    staggered,
                    waveRoar,
                    dt,
                    shipTr,
                    isHelmsman);
            }
        }

        public static void CopyBotRadarBlips(List<RadarBlip> outBlips)
        {
            if (outBlips == null)
            {
                return;
            }

            if (ZNet.instance != null && ZNet.instance.IsServer() && ActiveBots.Count > 0)
            {
                for (int i = 0; i < ActiveBots.Count; i++)
                {
                    BotAgent bot = ActiveBots[i];
                    if (bot != null && bot.IsAlive)
                    {
                        outBlips.Add(new RadarBlip(bot.Pos.x, bot.Pos.z, RadarBlip.KindBot));
                    }
                }

                return;
            }

            foreach (KeyValuePair<int, ClientBotVisualState> kvp in ClientBots)
            {
                ClientBotVisualState state = kvp.Value;
                if (state != null && state.IsAlive)
                {
                    outBlips.Add(new RadarBlip(state.TargetPos.x, state.TargetPos.z, RadarBlip.KindBot));
                }
            }
        }

        public static void ClearClientVisuals()
        {
            foreach (KeyValuePair<int, ClientBotVisualState> kvp in ClientBots)
            {
                kvp.Value?.Proxy?.Dispose();
            }

            ClientBots.Clear();
            VikingVisualCloneFactory.DisposeAll();
        }

        public static void ClearBotsServer()
        {
            long localSessionId = ZDOMan.GetSessionID();
            bool isServer = ZNet.instance != null && ZNet.instance.IsServer();

            for (int i = 0; i < ActiveBots.Count; i++)
            {
                BotAgent bot = ActiveBots[i];
                if (isServer && ZDOMan.instance != null)
                {
                    for (int z = 0; z < bot.SpawnedPieceZdos.Count; z++)
                    {
                        ZDO zdo = ZDOMan.instance.GetZDO(bot.SpawnedPieceZdos[z]);
                        if (zdo != null && zdo.IsValid())
                        {
                            if (!zdo.IsOwner())
                            {
                                zdo.SetOwner(localSessionId);
                            }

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
            _trackedEconomy = null;
            _trackedRaftZdoMap = null;
            _botSyncAccum = 0f;
            _hasPrevEnemyShipPos = false;

            if (isServer)
            {
                SyncScratch.Clear();
                FloodRpcBus.BroadcastBotSync(SyncScratch);
            }

            ClearClientVisuals();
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

            ClearClientVisuals();
        }

        // -----------------------------------------------------------------
        // Flood AI Jarls Tick (Component-Anchored Movement + Cut-Vertex + BombLava)
        // -----------------------------------------------------------------

        private static void TickFloodJarlsServer(
            float dt,
            FloodPhase phase,
            FloodGameMode mode,
            Vector3 playerTargetPos,
            FloodBalanceData balance)
        {
            float fireInterval = balance != null ? Mathf.Max(0.5f, balance.BotFireIntervalSec) : 3.2f;
            float waterDps = balance != null ? Mathf.Max(1f, balance.WaterHazardDps) : 25f;
            float basaltLife = balance != null ? Mathf.Max(2f, balance.BasaltPadLifetimeSec) : 8f;
            bool waterActive = DynamicWaterController.IsFloodActive;
            float waterY = DynamicWaterController.CurrentWaterY;

            for (int i = 0; i < ActiveBots.Count; i++)
            {
                BotAgent bot = ActiveBots[i];
                if (!bot.IsAlive)
                {
                    continue;
                }

                if (bot.FiringVisualTimer > 0f)
                {
                    bot.FiringVisualTimer = Mathf.Max(0f, bot.FiringVisualTimer - dt);
                }

                if (bot.BombThrowVisualTimer > 0f)
                {
                    bot.BombThrowVisualTimer = Mathf.Max(0f, bot.BombThrowVisualTimer - dt);
                }

                if (bot.GrapplingVisualTimer > 0f)
                {
                    bot.GrapplingVisualTimer = Mathf.Max(0f, bot.GrapplingVisualTimer - dt);
                }

                if (bot.WaveRoarVisualTimer > 0f)
                {
                    bot.WaveRoarVisualTimer = Mathf.Max(0f, bot.WaveRoarVisualTimer - dt);
                }

                // 1. Strictly separate Shipwright hull bots from custom raft bots so AI Jarls stay cleanly
                //    anchored to their upgraded Karve/Longship OR their custom raft (never mixed debris).
                bool hasShipwrightHull = DrakkarShipEngine.HasTeamShipwrightHull(bot.TeamId);
                Vector3 myShipPos = Vector3.zero;
                Vector3 myShipFwd = Vector3.forward;
                bool hasLiveVessel = DrakkarShipEngine.IsCoastalSailingActive &&
                                     DrakkarShipEngine.TryGetShipTransform(bot.TeamId, out myShipPos, out myShipFwd);
                ShipZoneState myShipState = hasLiveVessel ? DrakkarShipEngine.GetTeamShipState(bot.TeamId) : null;
                bool myShipAfloat = hasLiveVessel && (myShipState == null || !myShipState.IsSunk);

                bool hasDeckAnchor = false;
                Vector3 anchorPos = bot.Pos;
                bool hasHighestRecoveryPiece = false;
                Vector3 highestRaftPos = bot.Pos;

                if (hasShipwrightHull)
                {
                    if (myShipAfloat)
                    {
                        Vector3 liveDeckSpawn = DrakkarShipEngine.GetTeamDeckSpawn(bot.TeamId);
                        Vector3 vesselAnchor = liveDeckSpawn.sqrMagnitude > 0.01f
                            ? liveDeckSpawn
                            : (myShipPos + new Vector3(0f, 1.25f, 0f));

                        hasDeckAnchor = true;
                        anchorPos = vesselAnchor;
                        hasHighestRecoveryPiece = true;
                        highestRaftPos = vesselAnchor;
                    }
                }
                else
                {
                    hasDeckAnchor = TryFindBestComponentAnchor(bot, out anchorPos);
                    hasHighestRecoveryPiece = TryGetHighestSurvivingTeamRaftTarget(bot.TeamId, out highestRaftPos);
                    if (!hasHighestRecoveryPiece && hasDeckAnchor)
                    {
                        hasHighestRecoveryPiece = true;
                        highestRaftPos = anchorPos;
                    }

                    if (myShipAfloat)
                    {
                        Vector3 liveDeckSpawn = DrakkarShipEngine.GetTeamDeckSpawn(bot.TeamId);
                        Vector3 vesselAnchor = liveDeckSpawn.sqrMagnitude > 0.01f
                            ? liveDeckSpawn
                            : (myShipPos + new Vector3(0f, 0.85f, 0f));

                        if (!hasDeckAnchor)
                        {
                            hasDeckAnchor = true;
                            anchorPos = vesselAnchor;
                        }

                        if (!hasHighestRecoveryPiece || vesselAnchor.y > highestRaftPos.y)
                        {
                            hasHighestRecoveryPiece = true;
                            highestRaftPos = vesselAnchor;
                        }
                    }
                }

                // Resolve combat aim target early so sailing helmsman steering & weapons share the same target.
                Vector3 aimTarget = playerTargetPos;
                RaftTargetCandidate bestTarget = null;
                if (_trackedGraph != null && phase == FloodPhase.Fight)
                {
                    bestTarget = RaftTargetSelector.SelectBestTarget(_trackedGraph, bot.TeamId, bot.Pos.x, bot.Pos.z);
                    if (bestTarget != null)
                    {
                        aimTarget = new Vector3(bestTarget.PosX, bestTarget.PosY + 0.4f, bestTarget.PosZ);
                    }
                    else if (DrakkarShipEngine.IsCoastalSailingActive)
                    {
                        float bestVesselDistSq = float.MaxValue;
                        for (int otherTeam = 1; otherTeam <= 4; otherTeam++)
                        {
                            if (otherTeam == bot.TeamId)
                            {
                                continue;
                            }

                            ShipZoneState otherState = DrakkarShipEngine.GetTeamShipState(otherTeam);
                            if (otherState != null && otherState.IsSunk)
                            {
                                continue;
                            }

                            if (DrakkarShipEngine.TryGetShipTransform(otherTeam, out Vector3 otherPos, out _))
                            {
                                float dSq = (otherPos - bot.Pos).sqrMagnitude;
                                if (dSq < bestVesselDistSq)
                                {
                                    bestVesselDistSq = dSq;
                                    aimTarget = otherPos + new Vector3(0f, 1.2f, 0f);
                                }
                            }
                        }
                    }
                }

                // Steer the bot's sailing raft / Shipwright warship into broadside combat range during Fight!
                if (myShipAfloat && phase == FloodPhase.Fight)
                {
                    Vector3 fwdFlat = new Vector3(myShipFwd.x, 0f, myShipFwd.z);
                    if (fwdFlat.sqrMagnitude < 0.0001f)
                    {
                        fwdFlat = Vector3.forward;
                    }
                    else
                    {
                        fwdFlat.Normalize();
                    }

                    Vector3 harborOrigin = FloodBasinManager.BasinOrigin;
                    int mastStages = myShipState != null ? myShipState.MastStagesRemaining : 2;
                    float rudderHp = myShipState != null ? myShipState.RudderHp : 180f;
                    (float steerInput, int sailStage) = DrakkarCrewTactics.ComputeHelmsmanControl(
                        myShipPos.x,
                        myShipPos.z,
                        fwdFlat.x,
                        fwdFlat.z,
                        aimTarget.x,
                        aimTarget.z,
                        harborOrigin.x,
                        harborOrigin.z,
                        95f,
                        mastStages,
                        rudderHp);

                    DrakkarShipEngine.SetAiShipControlInput(bot.TeamId, steerInput, sailStage);
                }

                float effectiveWaterY = waterActive
                    ? waterY
                    : (FloodBasinManager.IsCoastalOceanMode ? FloodConstants.SeaLevelY : waterY);

                if (bot.OnBasaltPad)
                {
                    bot.BasaltPadRemaining -= dt;
                    bot.BasaltPadPos.y = effectiveWaterY + 0.20f;
                    if (bot.BasaltPadRemaining <= 0f)
                    {
                        bot.OnBasaltPad = false;
                    }
                    else if (hasDeckAnchor && Vector3.Distance(bot.BasaltPadPos, anchorPos) <= 6.5f)
                    {
                        // Step back onto our surviving raft island!
                        bot.OnBasaltPad = false;
                    }
                }

                if (hasDeckAnchor && !bot.OnBasaltPad)
                {
                    if (phase == FloodPhase.Build)
                    {
                        // Build-Phase AI Jarls patrol their raft footprint swinging a Hammer!
                        if (bot.CombatWeaponHash == 0)
                        {
                            bot.CombatWeaponHash = bot.WeaponHash;
                        }

                        bot.WeaponHash = VikingVisualCloneFactory.SafeHashOrZero("Hammer", "AxeBronze");
                        bot.BuildPatrolPhase += dt * (0.72f + (0.08f * bot.Index));
                        float patrolRadius = hasShipwrightHull ? 1.15f : 1.45f;
                        Vector3 patrolOffset = new Vector3(
                            Mathf.Cos(bot.BuildPatrolPhase) * patrolRadius,
                            0f,
                            Mathf.Sin(bot.BuildPatrolPhase) * patrolRadius);
                        bot.TargetPos = anchorPos + patrolOffset;

                        bot.BuildHammerCycleTimer += dt;
                        if (bot.BuildHammerCycleTimer >= 2.2f)
                        {
                            bot.BuildHammerCycleTimer = 0f;
                            bot.RepairChannelRemaining = 0.75f;
                            ExecuteBuildPhaseJarlActionServer(bot, hasShipwrightHull, myShipState, anchorPos, balance);
                        }
                        else if (bot.RepairChannelRemaining > 0f)
                        {
                            bot.RepairChannelRemaining = Mathf.Max(0f, bot.RepairChannelRemaining - dt);
                        }
                    }
                    else
                    {
                        if (bot.CombatWeaponHash != 0)
                        {
                            bot.WeaponHash = bot.CombatWeaponHash;
                            bot.CombatWeaponHash = 0;
                        }

                        bot.RepairChannelRemaining = 0f;
                        bot.TargetPos = anchorPos;
                    }
                }
                else if (bot.OnBasaltPad)
                {
                    bot.TargetPos = bot.BasaltPadPos;
                }
                else
                {
                    // No raft pieces left: float/swim toward Leviathan island if present, else basin center.
                    Vector3 safetyGoal = FloodBasinManager.BasinOrigin;
                    if (FloodNavalTwistsController.TryGetLeviathanPosition(out Vector3 levPos))
                    {
                        safetyGoal = levPos;
                    }

                    bot.TargetPos = new Vector3(
                        safetyGoal.x,
                        waterActive ? effectiveWaterY - FloodBotNavMath.SwimSurfaceDepthOffsetMeters : bot.Pos.y,
                        safetyGoal.z);
                }

                // 2. Sailing deck riding OR Ocean Water Swim & Re-Board Recovery + 3-Ray Whisker Avoidance + Dual-Layer Vertical Snap
                Vector3 prevPos = bot.Pos;
                bool inOceanRecovery = false;
                bool canReboardNearbyDeck = false;

                if (myShipAfloat && !bot.OnBasaltPad)
                {
                    UpdateShipCrewNavigation(bot, bot.TargetPos, dt);
                }
                else
                {
                    float swimClampedY = bot.Pos.y;
                    float recSteerX = 0f;
                    float recSteerZ = 0f;
                    bool triggerInWaterAnim = false;
                    inOceanRecovery = !bot.OnBasaltPad && FloodBotNavMath.ComputeWaterRecoverySteer(
                        bot.Pos.x,
                        bot.Pos.y,
                        bot.Pos.z,
                        bot.IsAlive,
                        effectiveWaterY,
                        hasHighestRecoveryPiece,
                        highestRaftPos.x,
                        highestRaftPos.y,
                        highestRaftPos.z,
                        out swimClampedY,
                        out recSteerX,
                        out recSteerZ,
                        out triggerInWaterAnim);

                    canReboardNearbyDeck = inOceanRecovery &&
                        hasHighestRecoveryPiece &&
                        HorizontalDistance(bot.Pos, highestRaftPos) <= 2.35f &&
                        highestRaftPos.y <= bot.Pos.y + FloodBotNavMath.MaxStepUpMeters;

                    if (inOceanRecovery && !canReboardNearbyDeck)
                    {
                        bot.InWater = true;
                        bot.IsSwimming = triggerInWaterAnim;

                        Vector3 recoveryGoal = hasHighestRecoveryPiece
                            ? highestRaftPos
                            : new Vector3(bot.Pos.x + (recSteerX * 3f), swimClampedY, bot.Pos.z + (recSteerZ * 3f));
                        Vector3 steppedPos = StepWithWhiskerAndUnwedge(bot, recoveryGoal, 2.8f, dt);
                        steppedPos.y = swimClampedY;
                        bot.Pos = steppedPos;
                    }
                    else
                    {
                        float moveSpeed = bot.IsSwimming ? 2.6f : 4.2f;
                        Vector3 steppedPos = StepWithWhiskerAndUnwedge(bot, bot.TargetPos, moveSpeed, dt);
                        steppedPos.y = SampleDualLayerVerticalSnap(
                            bot.Pos,
                            steppedPos.x,
                            steppedPos.z,
                            bot.TargetPos.y,
                            effectiveWaterY,
                            isSwimming: false,
                            dt);
                        bot.Pos = steppedPos;
                    }

                    Vector3 delta = bot.Pos - prevPos;
                    delta.y = 0f;
                    bot.Speed = dt > 0.0001f ? Mathf.Clamp(delta.magnitude / dt, 0f, 6f) : 0f;
                }

                // 3. Evaluate submersion, 25 HP/s toxic water hazard, and [P] BombLava survival clutch.
                bool submerged = !bot.OnBasaltPad &&
                                 !myShipAfloat &&
                                 ((inOceanRecovery && !canReboardNearbyDeck) ||
                                  (waterActive && (waterY > bot.Pos.y + SubmergeHeadOffsetMeters || !hasDeckAnchor)));
                bot.InWater = !myShipAfloat &&
                              ((inOceanRecovery && !canReboardNearbyDeck) || (waterActive && (waterY > bot.Pos.y + 0.15f)));
                bot.IsSwimming = submerged;

                if (submerged)
                {
                    bot.Pos.y = Mathf.Min(bot.Pos.y, effectiveWaterY - FloodBotNavMath.SwimSurfaceDepthOffsetMeters);
                    bot.SwimElapsed += dt;

                    if (phase == FloodPhase.Fight)
                    {
                        bot.Hp -= waterDps * dt;
                    }

                    // Within 0.8s of dunking, spend 1 round BombLava charge to spawn a basalt pad toward safety!
                    if (bot.BasaltCharges > 0 && bot.SwimElapsed >= 0.45f && phase == FloodPhase.Fight)
                    {
                        TryBotBasaltClutchSave(bot, hasDeckAnchor, anchorPos, effectiveWaterY, basaltLife);
                    }

                    if (bot.Hp <= 0f)
                    {
                        KillBotAgentServer(bot);
                        continue;
                    }
                }
                else
                {
                    bot.SwimElapsed = 0f;
                }

                bot.YawDeg = Mathf.LerpAngle(bot.YawDeg, ComputeYawToward(bot.Pos, aimTarget), Mathf.Clamp01(dt * 8f));

                if (phase != FloodPhase.Fight || bot.IsSwimming)
                {
                    continue;
                }

                bot.FireTimer -= dt;
                if (bot.FireTimer <= 0f)
                {
                    float tierCadenceMult = 1.0f - ((bot.Tier - 1) * 0.08f);
                    bot.FireTimer = fireInterval * tierCadenceMult * UnityEngine.Random.Range(0.85f, 1.15f);
                    bot.FiringVisualTimer = 0.55f;
                    FireFloodBotVolley(bot, mode, aimTarget);
                }
            }
        }

        private static void TryBotBasaltClutchSave(
            BotAgent bot,
            bool hasDeckAnchor,
            Vector3 anchorPos,
            float waterY,
            float basaltLifetimeSec)
        {
            Vector3 safetyTarget = FloodBasinManager.BasinOrigin;
            bool foundCloseSafety = false;

            if (hasDeckAnchor && Vector3.Distance(bot.Pos, anchorPos) <= BasaltSearchRadiusMeters)
            {
                safetyTarget = anchorPos;
                foundCloseSafety = true;
            }
            else if (FloodNavalTwistsController.TryGetLeviathanPosition(out Vector3 levPos) &&
                     Vector3.Distance(bot.Pos, levPos) <= BasaltSearchRadiusMeters)
            {
                safetyTarget = levPos;
                foundCloseSafety = true;
            }

            Vector3 dir = safetyTarget - bot.Pos;
            dir.y = 0f;
            float dist = dir.magnitude;
            Vector3 aimPos = foundCloseSafety && dist > 0.5f
                ? Vector3.Lerp(bot.Pos, safetyTarget, 0.5f)
                : (dist > 0.5f ? bot.Pos + (dir / dist) * Mathf.Min(3.5f, dist) : bot.Pos);
            aimPos.y = waterY;

            if (DynamicWaterController.TrySpawnBasaltPadServer(aimPos, basaltLifetimeSec))
            {
                bot.BasaltCharges--;
                bot.BombThrowVisualTimer = 0.65f;
                bot.OnBasaltPad = true;
                bot.BasaltPadPos = new Vector3(aimPos.x, waterY + 0.25f, aimPos.z);
                bot.BasaltPadRemaining = basaltLifetimeSec;
                bot.Pos = bot.BasaltPadPos;
                bot.IsSwimming = false;
                bot.SwimElapsed = 0f;
            }
        }

        // -----------------------------------------------------------------
        // 3-Role Drakkar AI Warship Crew Tick (Helmsman, Gunner, Bosun)
        // -----------------------------------------------------------------

        private static void TickDrakkarCrewServer(
            float dt,
            FloodPhase phase,
            Vector3 playerTargetPos,
            FloodBalanceData balance)
        {
            if (ActiveBots.Count == 0)
            {
                return;
            }

            int aiTeamId = ActiveBots[0].TeamId;
            int enemyTeamId = aiTeamId == 1 ? 2 : 1;

            ShipZoneState aiShipState = aiTeamId == 1 ? DrakkarShipEngine.RedShipState : DrakkarShipEngine.BlueShipState;
            if (aiShipState != null && aiShipState.IsSunk)
            {
                for (int i = 0; i < ActiveBots.Count; i++)
                {
                    if (ActiveBots[i].IsAlive)
                    {
                        KillBotAgentServer(ActiveBots[i]);
                    }
                }

                return;
            }

            ShipZoneState enemyShipState = enemyTeamId == 1 ? DrakkarShipEngine.RedShipState : DrakkarShipEngine.BlueShipState;
            bool enemyShipSunk = enemyShipState != null && enemyShipState.IsSunk;

            bool hasAiTransform = DrakkarShipEngine.TryGetShipTransform(aiTeamId, out Vector3 shipPos, out Vector3 shipFwd);
            bool hasEnemyTransform = DrakkarShipEngine.TryGetShipTransform(enemyTeamId, out Vector3 enemyShipPos, out _);
            if (!hasEnemyTransform)
            {
                enemyShipPos = playerTargetPos;
            }

            if (_hasPrevEnemyShipPos && dt > 0.001f)
            {
                Vector3 instVel = (enemyShipPos - _prevEnemyShipPos) / dt;
                if (!float.IsNaN(instVel.x) && !float.IsInfinity(instVel.x) &&
                    !float.IsNaN(instVel.z) && !float.IsInfinity(instVel.z))
                {
                    _enemyShipVelocity = Vector3.Lerp(_enemyShipVelocity, instVel, Mathf.Clamp01(dt * 4f));
                }
            }

            _prevEnemyShipPos = enemyShipPos;
            _hasPrevEnemyShipPos = true;

            Vector3 forwardFlat = new Vector3(shipFwd.x, 0f, shipFwd.z);
            if (forwardFlat.sqrMagnitude < 0.0001f)
            {
                forwardFlat = Vector3.forward;
            }
            else
            {
                forwardFlat.Normalize();
            }

            Quaternion shipYawRot = Quaternion.LookRotation(forwardFlat, Vector3.up);
            float catapultReloadSec = balance != null ? Mathf.Max(1.0f, balance.CatapultReloadSec) : 6.0f;
            float repairDurSec = balance != null ? Mathf.Max(0.5f, balance.PlankRepairDurationSec) : 2.5f;
            float repairCdSec = balance != null ? Mathf.Max(2.0f, balance.PlankRepairCooldownSec) : 15.0f;
            float fireInterval = balance != null ? Mathf.Max(0.5f, balance.BotFireIntervalSec) : 3.2f;

            bool boarderDetected = FindNearestEnemyBoarder(shipPos, aiTeamId, BoarderDetectRadiusMeters, out Vector3 boarderPos);

            for (int i = 0; i < ActiveBots.Count; i++)
            {
                BotAgent bot = ActiveBots[i];
                if (!bot.IsAlive)
                {
                    continue;
                }

                if (bot.FiringVisualTimer > 0f)
                {
                    bot.FiringVisualTimer = Mathf.Max(0f, bot.FiringVisualTimer - dt);
                }

                if (bot.RepairCooldown > 0f)
                {
                    bot.RepairCooldown = Mathf.Max(0f, bot.RepairCooldown - dt);
                }

                if (bot.CatapultReloadTimer > 0f)
                {
                    bot.CatapultReloadTimer = Mathf.Max(0f, bot.CatapultReloadTimer - dt);
                }

                if (hasAiTransform)
                {
                    Vector3 offset = bot.ShipLocalOffset;
                    if (bot.Role == RoleDrakkarBosun && bot.RepairChannelRemaining <= 0f)
                    {
                        bot.BosunPatrolPhase += dt * 1.4f;
                        offset.x += Mathf.Sin(bot.BosunPatrolPhase) * 1.2f;
                    }

                    Vector3 worldAnchor = shipPos + (shipYawRot * offset);
                    UpdateShipCrewNavigation(bot, worldAnchor, dt);
                }

                if (phase != FloodPhase.Fight || !hasAiTransform)
                {
                    bot.YawDeg = ComputeYawToward(bot.Pos, enemyShipPos);
                    continue;
                }

                switch (bot.Role)
                {
                    case RoleDrakkarHelmsman:
                    {
                        int mastStages = aiShipState != null ? aiShipState.MastStagesRemaining : 2;
                        float rudderHp = aiShipState != null ? aiShipState.RudderHp : 450f;
                        (float steerInput, int sailStage) = DrakkarCrewTactics.ComputeHelmsmanControl(
                            shipPos.x,
                            shipPos.z,
                            forwardFlat.x,
                            forwardFlat.z,
                            enemyShipPos.x,
                            enemyShipPos.z,
                            _trackedOceanCenter.x,
                            _trackedOceanCenter.z,
                            260f,
                            mastStages,
                            rudderHp);

                        DrakkarShipEngine.SetAiShipControlInput(aiTeamId, steerInput, sailStage);
                        bot.YawDeg = shipYawRot.eulerAngles.y;
                        break;
                    }

                    case RoleDrakkarGunner:
                    {
                        if (enemyShipSunk && !boarderDetected)
                        {
                            bot.YawDeg = shipYawRot.eulerAngles.y;
                            break;
                        }

                        bot.YawDeg = ComputeYawToward(bot.Pos, enemyShipPos);
                        bool firedBroadside = false;

                        if (!enemyShipSunk && DrakkarCrewTactics.ShouldGunnerFireBroadside(
                                shipPos.x, shipPos.z,
                                forwardFlat.x, forwardFlat.z,
                                enemyShipPos.x, enemyShipPos.z,
                                isStarboard: true,
                                reloadTimer: bot.CatapultReloadTimer,
                                out float stbdAimX, out float stbdAimZ,
                                _enemyShipVelocity.x, _enemyShipVelocity.z))
                        {
                            Vector3 aimPos = new Vector3(stbdAimX, enemyShipPos.y + 1.4f, stbdAimZ);
                            if (DrakkarShipEngine.TryFireAiBroadsideCatapult(aiTeamId, starboard: true, aimPos))
                            {
                                bot.CatapultReloadTimer = catapultReloadSec;
                                bot.FiringVisualTimer = 0.7f;
                                firedBroadside = true;
                            }
                        }
                        else if (!enemyShipSunk && DrakkarCrewTactics.ShouldGunnerFireBroadside(
                                shipPos.x, shipPos.z,
                                forwardFlat.x, forwardFlat.z,
                                enemyShipPos.x, enemyShipPos.z,
                                isStarboard: false,
                                reloadTimer: bot.CatapultReloadTimer,
                                out float portAimX, out float portAimZ,
                                _enemyShipVelocity.x, _enemyShipVelocity.z))
                        {
                            Vector3 aimPos = new Vector3(portAimX, enemyShipPos.y + 1.4f, portAimZ);
                            if (DrakkarShipEngine.TryFireAiBroadsideCatapult(aiTeamId, starboard: false, aimPos))
                            {
                                bot.CatapultReloadTimer = catapultReloadSec;
                                bot.FiringVisualTimer = 0.7f;
                                firedBroadside = true;
                            }
                        }

                        if (!firedBroadside)
                        {
                            bot.FireTimer -= dt;
                            if (bot.FireTimer <= 0f)
                            {
                                bot.FireTimer = fireInterval * UnityEngine.Random.Range(0.90f, 1.25f);
                                bot.FiringVisualTimer = 0.55f;
                                Vector3 harassTarget = boarderDetected ? boarderPos : enemyShipPos;
                                FireDrakkarHarassShot(bot, harassTarget);
                            }
                        }

                        break;
                    }

                    case RoleDrakkarBosun:
                    {
                        if (boarderDetected)
                        {
                            // Interrupt repair and fight enemy boarder!
                            bot.RepairChannelRemaining = 0f;
                            bot.YawDeg = ComputeYawToward(bot.Pos, boarderPos);
                            bot.FireTimer -= dt;
                            if (bot.FireTimer <= 0f)
                            {
                                bot.FireTimer = Mathf.Max(0.9f, fireInterval * 0.6f);
                                bot.FiringVisualTimer = 0.55f;
                                FireDrakkarHarassShot(bot, boarderPos);
                            }
                        }
                        else if (bot.RepairChannelRemaining > 0f)
                        {
                            bot.RepairChannelRemaining -= dt;
                            if (bot.RepairChannelRemaining <= 0f)
                            {
                                bot.RepairChannelRemaining = 0f;
                                bot.RepairCooldown = repairCdSec;
                                DrakkarShipEngine.TryCompletePlankRepairServer(aiTeamId, balance);
                            }
                        }
                        else
                        {
                            float hullRatio = aiShipState != null && aiShipState.HullMaxHp > 0f
                                ? aiShipState.HullHp / aiShipState.HullMaxHp
                                : 1f;
                            int mastStages = aiShipState != null ? aiShipState.MastStagesRemaining : 2;

                            if (DrakkarCrewTactics.ShouldBosunRepair(hullRatio, mastStages, bot.RepairCooldown, boarderWithin12m: false))
                            {
                                bot.RepairChannelRemaining = repairDurSec;
                            }
                            else
                            {
                                bot.YawDeg = ComputeYawToward(bot.Pos, enemyShipPos);
                            }
                        }

                        break;
                    }
                }
            }
        }

        // -----------------------------------------------------------------
        // RagnarokArmada Friendly Team 1 AI Crew Tick (Bosun Bjorn + Gunner Astrid)
        // -----------------------------------------------------------------

        private static void TickArmadaFriendlyCrewServer(
            float dt,
            FloodPhase phase,
            FloodBalanceData balance)
        {
            if (ActiveBots.Count == 0)
            {
                return;
            }

            ShipZoneState flagshipState = DrakkarShipEngine.RedShipState;
            if (flagshipState != null && flagshipState.IsSunk)
            {
                for (int i = 0; i < ActiveBots.Count; i++)
                {
                    if (ActiveBots[i].IsAlive)
                    {
                        KillBotAgentServer(ActiveBots[i]);
                    }
                }

                return;
            }

            bool hasShipTransform = DrakkarShipEngine.TryGetShipTransform(1, out Vector3 shipPos, out Vector3 shipFwd);
            Vector3 forwardFlat = new Vector3(shipFwd.x, 0f, shipFwd.z);
            if (forwardFlat.sqrMagnitude < 0.0001f)
            {
                forwardFlat = Vector3.forward;
            }
            else
            {
                forwardFlat.Normalize();
            }

            Quaternion shipYawRot = Quaternion.LookRotation(forwardFlat, Vector3.up);
            float catapultReloadSec = balance != null ? Mathf.Clamp(balance.CatapultReloadSec, 1.0f, 5.0f) : 5.0f;
            float repairDurSec = balance != null ? Mathf.Max(0.5f, balance.PlankRepairDurationSec) : 2.5f;
            float repairCdSec = balance != null ? Mathf.Clamp(balance.PlankRepairCooldownSec, 2.0f, 12.0f) : 12.0f;
            float fireInterval = balance != null ? Mathf.Max(0.5f, balance.BotFireIntervalSec * 0.8f) : 2.4f;

            bool hasPriorityTarget = false;
            Vector3 priorityTargetPos = _trackedOceanCenter;
            Character priorityCreature = null;
            if (ResolvePriorityArmadaTargetServer != null)
            {
                (bool found, Vector3 tPos, Character tChar) = ResolvePriorityArmadaTargetServer(shipPos, 150f);
                hasPriorityTarget = found;
                if (found)
                {
                    priorityTargetPos = tPos;
                    priorityCreature = tChar;
                }
            }

            bool boarderClose = hasPriorityTarget && (priorityTargetPos - shipPos).sqrMagnitude <= (11f * 11f);
            bool helmUnmanned = !DrakkarShipEngine.HasControllingPlayer(1);

            for (int i = 0; i < ActiveBots.Count; i++)
            {
                BotAgent bot = ActiveBots[i];
                if (!bot.IsAlive)
                {
                    continue;
                }

                if (bot.FiringVisualTimer > 0f) bot.FiringVisualTimer = Mathf.Max(0f, bot.FiringVisualTimer - dt);
                if (bot.WaveRoarVisualTimer > 0f) bot.WaveRoarVisualTimer = Mathf.Max(0f, bot.WaveRoarVisualTimer - dt);
                if (bot.GrapplingVisualTimer > 0f) bot.GrapplingVisualTimer = Mathf.Max(0f, bot.GrapplingVisualTimer - dt);
                if (bot.RepairCooldown > 0f) bot.RepairCooldown = Mathf.Max(0f, bot.RepairCooldown - dt);
                if (bot.CatapultReloadTimer > 0f) bot.CatapultReloadTimer = Mathf.Max(0f, bot.CatapultReloadTimer - dt);

                if (hasShipTransform)
                {
                    Vector3 offset = bot.ShipLocalOffset;
                    if (bot.Role == RoleDrakkarBosun && bot.RepairChannelRemaining <= 0f)
                    {
                        bot.BosunPatrolPhase += dt * 1.3f;
                        offset.x += Mathf.Sin(bot.BosunPatrolPhase) * 1.1f;
                    }

                    Vector3 worldAnchor = shipPos + (shipYawRot * offset);
                    UpdateShipCrewNavigation(bot, worldAnchor, dt);
                }

                if (phase != FloodPhase.Fight)
                {
                    bot.YawDeg = shipYawRot.eulerAngles.y;
                    continue;
                }

                if (bot.Role == RoleDrakkarBosun)
                {
                    // Take helm automatically if no human player is steering the flagship!
                    if (helmUnmanned && hasShipTransform)
                    {
                        int mastStages = flagshipState != null ? flagshipState.MastStagesRemaining : 2;
                        float rudderHp = flagshipState != null ? flagshipState.RudderHp : 450f;
                        // Orbit safely around ocean center (radius ~70m) so Wave 4 Maelstrom eye (14m) is avoided!
                        (float steerInput, int sailStage) = DrakkarCrewTactics.ComputeHelmsmanControl(
                            shipPos.x,
                            shipPos.z,
                            forwardFlat.x,
                            forwardFlat.z,
                            _trackedOceanCenter.x,
                            _trackedOceanCenter.z,
                            _trackedOceanCenter.x,
                            _trackedOceanCenter.z,
                            245f,
                            mastStages,
                            rudderHp);
                        DrakkarShipEngine.SetAiShipControlInput(1, steerInput, Math.Max(1, sailStage));
                    }

                    if (bot.RepairChannelRemaining > 0f)
                    {
                        bot.RepairChannelRemaining -= dt;
                        if (bot.RepairChannelRemaining <= 0f)
                        {
                            bot.RepairChannelRemaining = 0f;
                            bot.RepairCooldown = repairCdSec;
                            if (DrakkarShipEngine.TryCompletePlankRepairServer(1, balance))
                            {
                                OnArmadaBotRepairCompletedServer?.Invoke(bot.PeerId);
                            }
                        }
                    }
                    else
                    {
                        float hullRatio = flagshipState != null && flagshipState.HullMaxHp > 0f
                            ? flagshipState.HullHp / flagshipState.HullMaxHp
                            : 1f;
                        int mastStages = flagshipState != null ? flagshipState.MastStagesRemaining : 2;

                        if ((hullRatio < 0.75f || mastStages < 2) && bot.RepairCooldown <= 0f)
                        {
                            bot.RepairChannelRemaining = repairDurSec;
                        }
                        else if (boarderClose && priorityCreature != null)
                        {
                            bot.YawDeg = ComputeYawToward(bot.Pos, priorityTargetPos);
                            bot.FireTimer -= dt;
                            if (bot.FireTimer <= 0f)
                            {
                                bot.FireTimer = Mathf.Max(0.85f, fireInterval * 0.75f);
                                bot.FiringVisualTimer = 0.55f;
                                FireArmadaCrewShot(bot, priorityTargetPos, priorityCreature, 52f);
                            }
                        }
                        else
                        {
                            bot.YawDeg = shipYawRot.eulerAngles.y;
                        }
                    }
                }
                else if (bot.Role == RoleDrakkarGunner)
                {
                    if (!hasPriorityTarget)
                    {
                        bot.YawDeg = shipYawRot.eulerAngles.y;
                        continue;
                    }

                    bot.YawDeg = ComputeYawToward(bot.Pos, priorityTargetPos);
                    bool firedBroadside = false;

                    if (bot.CatapultReloadTimer <= 0f)
                    {
                        Vector3 toTarget = priorityTargetPos - shipPos;
                        toTarget.y = 0f;
                        float distSq = toTarget.sqrMagnitude;
                        if (distSq >= 12f * 12f && distSq <= 135f * 135f)
                        {
                            Vector3 starboardDir = new Vector3(forwardFlat.z, 0f, -forwardFlat.x);
                            bool preferStarboard = Vector3.Dot(toTarget, starboardDir) >= 0f;
                            if (DrakkarShipEngine.TryFireAiBroadsideCatapult(1, preferStarboard, priorityTargetPos))
                            {
                                bot.CatapultReloadTimer = catapultReloadSec;
                                bot.FiringVisualTimer = 0.70f;
                                firedBroadside = true;
                            }
                        }
                    }

                    if (!firedBroadside)
                    {
                        bot.FireTimer -= dt;
                        if (bot.FireTimer <= 0f)
                        {
                            bot.FireTimer = fireInterval * UnityEngine.Random.Range(0.85f, 1.15f);
                            bot.FiringVisualTimer = 0.55f;
                            FireArmadaCrewShot(bot, priorityTargetPos, priorityCreature, 64f);
                        }
                    }
                }
            }
        }

        private static void FireArmadaCrewShot(BotAgent bot, Vector3 aimTarget, Character targetCreature, float damage)
        {
            Vector3 startPos = bot.Pos + new Vector3(0f, 1.7f, 0f);
            float dist = Vector3.Distance(startPos, aimTarget);
            float duration = Mathf.Clamp(dist / 36f, 0.25f, 1.35f);
            float arcHeight = Mathf.Clamp(dist * 0.14f, 0.8f, 6.5f);

            var shot = new ActiveArcShot
            {
                SourceTeamId = bot.TeamId,
                SourcePeerId = bot.PeerId,
                StartPos = startPos,
                TargetPos = aimTarget + Vector3.up * 0.9f,
                ArcHeight = arcHeight,
                Duration = duration,
                Elapsed = 0f,
                Damage = damage,
                IsDrakkarShot = false,
                IsArmadaShot = true,
                IsExplosive = false,
                DirectTargetCreature = targetCreature
            };

            if (!GUIManager.IsHeadless())
            {
                shot.VisualObj = CreateZeroZdoArcShotVisual(startPos, false);
            }

            ActiveShots.Add(shot);
        }

        // -----------------------------------------------------------------
        // Grounded & Naval Bot Navigation 3.0 Live Helpers (Zero Queue<T>)
        // -----------------------------------------------------------------

        private static bool TryGetHighestSurvivingTeamRaftTarget(int teamId, out Vector3 targetPos)
        {
            targetPos = Vector3.zero;
            if (_trackedGraph == null)
            {
                return false;
            }

            List<RaftNode> nodes = _trackedGraph.GetTeamNodes(teamId);
            if (FloodBotNavMath.TrySelectHighestSurvivingRaftPiece(nodes, out float tx, out float ty, out float tz))
            {
                targetPos = new Vector3(tx, ty, tz);
                return true;
            }

            return false;
        }

        private static void ExecuteBuildPhaseJarlActionServer(
            BotAgent bot,
            bool hasShipwrightHull,
            ShipZoneState shipState,
            Vector3 anchorPos,
            FloodBalanceData balance)
        {
            if (bot == null)
            {
                return;
            }

            if (hasShipwrightHull)
            {
                if (shipState != null && !shipState.IsSunk && shipState.HullHp < shipState.HullMaxHp - 0.5f)
                {
                    DrakkarShipEngine.TryCompletePlankRepairServer(bot.TeamId, balance);
                }

                return;
            }

            if (_trackedGraph == null)
            {
                return;
            }

            int maxPieces = Math.Min(
                balance != null && balance.MaxPiecesPerTeam > 0 ? balance.MaxPiecesPerTeam : 40,
                10 + (Mathf.Clamp(bot.Tier, 1, 4) * 4));

            BotBuildActionKind action = FloodBotNavMath.PlanBuildPhaseJarlAction(
                _trackedGraph,
                _trackedEconomy,
                bot.PeerId,
                bot.TeamId,
                bot.Tier,
                maxPieces,
                out int repairPieceId,
                out string buildPrefabName,
                out int buildCostGold);

            if (action == BotBuildActionKind.RepairPlank &&
                repairPieceId > 0 &&
                _trackedGraph.TryGetNode(repairPieceId, out RaftNode damagedNode) &&
                damagedNode != null &&
                damagedNode.CurrentHp > 0f)
            {
                float healAmount = Mathf.Max(25f, damagedNode.MaxHp * 0.25f);
                damagedNode.CurrentHp = Mathf.Min(damagedNode.MaxHp, damagedNode.CurrentHp + healAmount);

                if (_trackedRaftZdoMap != null &&
                    _trackedRaftZdoMap.TryGetValue(repairPieceId, out ZDOID zdoId) &&
                    ZDOMan.instance != null)
                {
                    ZDO zdo = ZDOMan.instance.GetZDO(zdoId);
                    if (zdo != null && zdo.IsValid())
                    {
                        if (!zdo.IsOwner())
                        {
                            zdo.SetOwner(ZDOMan.GetSessionID());
                        }

                        zdo.Set(ZDOVars.s_health, damagedNode.CurrentHp);
                    }
                }

                return;
            }

            if ((action == BotBuildActionKind.BuildHull || action == BotBuildActionKind.BuildDefense) &&
                !string.IsNullOrEmpty(buildPrefabName) &&
                _trackedEconomy != null &&
                _trackedEconomy.TrySpendForBuildPiece(bot.PeerId, bot.TeamId, buildCostGold, out _))
            {
                FloodCatalog.TryGetRaftPiece(buildPrefabName, out RaftPieceSpec spec);
                float angle = (bot.SpawnedPieceZdos.Count * 1.15f) + (bot.Index * 0.7f);
                float radius = action == BotBuildActionKind.BuildHull ? 1.55f : 1.75f;
                float localY = action == BotBuildActionKind.BuildHull ? 0.0f : 0.65f;
                Vector3 piecePos = new Vector3(
                    anchorPos.x + (Mathf.Cos(angle) * radius),
                    anchorPos.y - 0.35f + localY,
                    anchorPos.z + (Mathf.Sin(angle) * radius));

                int pieceId = _trackedGraph.AddPiece(bot.TeamId, buildPrefabName, piecePos.x, piecePos.y, piecePos.z, spec);
                if (ZNetScene.instance == null)
                {
                    return;
                }

                GameObject prefab = ZNetScene.instance.GetPrefab(buildPrefabName);
                if (prefab == null)
                {
                    return;
                }

                GameObject spawned = UnityEngine.Object.Instantiate(
                    prefab,
                    piecePos,
                    Quaternion.Euler(0f, angle * Mathf.Rad2Deg, 0f));
                if (spawned == null)
                {
                    return;
                }

                WearNTear wnt = spawned.GetComponent<WearNTear>();
                if (wnt != null)
                {
                    wnt.m_noSupportWear = true;
                    wnt.m_noRoofWear = true;
                    wnt.m_support = 100f;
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
                        zdo.Persistent = false;
                        zdo.Set(FloodZdoKeys.RoundPiece, true);
                        zdo.Set(FloodZdoKeys.RaftPiece, true);
                        zdo.Set(FloodZdoKeys.OwnerTeam, bot.TeamId);
                        zdo.Set(FloodZdoKeys.PieceId, pieceId);
                        bot.SpawnedPieceZdos.Add(zdo.m_uid);
                        if (_trackedRaftZdoMap != null)
                        {
                            _trackedRaftZdoMap[pieceId] = zdo.m_uid;
                        }
                    }
                }
            }
        }

        private static void UpdateShipCrewNavigation(BotAgent bot, Vector3 shipDeckAnchor, float dt)
        {
            if (bot == null || dt <= 0f || float.IsNaN(dt) || float.IsInfinity(dt))
            {
                return;
            }

            if (float.IsNaN(shipDeckAnchor.x) || float.IsInfinity(shipDeckAnchor.x) ||
                float.IsNaN(shipDeckAnchor.y) || float.IsInfinity(shipDeckAnchor.y) ||
                float.IsNaN(shipDeckAnchor.z) || float.IsInfinity(shipDeckAnchor.z))
            {
                bot.Speed = 0f;
                return;
            }

            float oceanWaterY = FloodConstants.SeaLevelY;
            bool inOceanRecovery = FloodBotNavMath.ComputeWaterRecoverySteer(
                bot.Pos.x,
                bot.Pos.y,
                bot.Pos.z,
                bot.IsAlive,
                oceanWaterY,
                hasRecoveryTarget: true,
                shipDeckAnchor.x,
                shipDeckAnchor.y,
                shipDeckAnchor.z,
                out float swimClampedY,
                out _,
                out _,
                out bool triggerInWaterAnim);

            float horizDistToDeck = HorizontalDistance(bot.Pos, shipDeckAnchor);
            if (inOceanRecovery && horizDistToDeck > 2.4f)
            {
                bot.InWater = true;
                bot.IsSwimming = triggerInWaterAnim;
                bot.HasPrevShipLocalPos = false;
                Vector3 prev = bot.Pos;
                Vector3 swum = StepWithWhiskerAndUnwedge(bot, shipDeckAnchor, 3.2f, dt);
                swum.y = swimClampedY;
                bot.Pos = swum;
                bot.Speed = dt > 0.0001f ? Mathf.Clamp(HorizontalDistance(prev, bot.Pos) / dt, 0f, 5f) : 0f;
                return;
            }

            bot.InWater = false;
            bot.IsSwimming = false;
            bot.SwimElapsed = 0f;

            // Track crew & Shipwright Jarls directly in ship-local coordinates with per-hull walkable
            // deck clamping so moving hulls NEVER induce moonwalk or step bots off the gunwale.
            Ship liveShip = DrakkarShipEngine.TryGetLiveTeamShip(bot.TeamId);
            if (liveShip != null)
            {
                FloodShipClass hullClass = DrakkarShipEngine.GetTeamShipClass(bot.TeamId);
                Vector3 rawTargetLocal = liveShip.transform.InverseTransformPoint(shipDeckAnchor);
                FloodBotNavMath.ClampBotShipLocalPosition(
                    hullClass,
                    rawTargetLocal.x,
                    rawTargetLocal.z,
                    out float clampedTargetX,
                    out float clampedDeckY,
                    out float clampedTargetZ);

                float desiredLocalY = !float.IsNaN(rawTargetLocal.y) && !float.IsInfinity(rawTargetLocal.y)
                    ? Mathf.Clamp(rawTargetLocal.y, clampedDeckY - 0.6f, clampedDeckY + 1.2f)
                    : clampedDeckY;
                Vector3 targetLocal = new Vector3(clampedTargetX, desiredLocalY, clampedTargetZ);

                Vector3 prevLocal;
                Vector3 currLocal;
                if (!bot.HasPrevShipLocalPos || (targetLocal - bot.PrevShipLocalPos).sqrMagnitude > 42.25f)
                {
                    currLocal = targetLocal;
                    prevLocal = targetLocal;
                    bot.HasStuckAnchor = false;
                    bot.StuckWindowElapsed = 0f;
                }
                else
                {
                    prevLocal = bot.PrevShipLocalPos;
                    Vector3 localDelta = targetLocal - prevLocal;
                    localDelta.y = 0f;
                    float localDist = localDelta.magnitude;
                    if (localDist <= 0.08f)
                    {
                        currLocal = targetLocal;
                    }
                    else
                    {
                        float maxStep = Mathf.Min(localDist, 3.6f * dt);
                        Vector3 nextXZ = prevLocal + ((localDelta / localDist) * maxStep);
                        FloodBotNavMath.ClampBotShipLocalPosition(
                            hullClass,
                            nextXZ.x,
                            nextXZ.z,
                            out float cx,
                            out _,
                            out float cz);
                        currLocal = new Vector3(cx, desiredLocalY, cz);
                    }
                }

                Vector3 worldPos = liveShip.transform.TransformPoint(currLocal);
                worldPos.y = SampleDualLayerVerticalSnap(bot.Pos, worldPos.x, worldPos.z, worldPos.y, oceanWaterY, false, dt);
                bot.Pos = worldPos;
                bot.PrevShipLocalPos = currLocal;
                bot.HasPrevShipLocalPos = true;
                bot.Speed = FloodBotNavMath.ComputeShipLocalDeckSpeed(
                    prevLocal.x,
                    prevLocal.z,
                    currLocal.x,
                    currLocal.z,
                    dt);
                return;
            }

            bot.HasPrevShipLocalPos = false;
            Vector3 prevPos = bot.Pos;
            if (horizDistToDeck > 6.5f)
            {
                bot.Pos = new Vector3(
                    shipDeckAnchor.x,
                    SampleDualLayerVerticalSnap(bot.Pos, shipDeckAnchor.x, shipDeckAnchor.z, shipDeckAnchor.y, oceanWaterY, false, dt),
                    shipDeckAnchor.z);
                bot.HasStuckAnchor = false;
                bot.StuckWindowElapsed = 0f;
            }
            else if (horizDistToDeck > 0.12f)
            {
                float deckTrackSpeed = Mathf.Max(4.5f, horizDistToDeck * 4.5f);
                Vector3 stepped = StepWithWhiskerAndUnwedge(bot, shipDeckAnchor, deckTrackSpeed, dt);
                stepped.y = SampleDualLayerVerticalSnap(bot.Pos, stepped.x, stepped.z, shipDeckAnchor.y, oceanWaterY, false, dt);
                bot.Pos = stepped;
            }
            else
            {
                bot.Pos = new Vector3(
                    shipDeckAnchor.x,
                    SampleDualLayerVerticalSnap(bot.Pos, shipDeckAnchor.x, shipDeckAnchor.z, shipDeckAnchor.y, oceanWaterY, false, dt),
                    shipDeckAnchor.z);
            }

            float moveSpeed = dt > 0.0001f ? HorizontalDistance(prevPos, bot.Pos) / dt : 0f;
            bot.Speed = moveSpeed < 0.15f ? 0f : Mathf.Clamp(moveSpeed, 0f, 5f);
        }

        private static float SampleDualLayerVerticalSnap(
            Vector3 currentPos,
            float sampleX,
            float sampleZ,
            float fallbackAnchorY,
            float waterSurfaceY,
            bool isSwimming,
            float dt)
        {
            // Layer 1: Downward collider raycast for raft planks, coastal pier timbers, or ship decks.
            // Starts above currentPos and ignores any overhead masts/roofs (> 1.8m above feet).
            Vector3 rayOrigin = new Vector3(sampleX, currentPos.y + 3.5f, sampleZ);
            int hitCount = Physics.RaycastNonAlloc(
                rayOrigin,
                Vector3.down,
                NavSnapHitsBuffer,
                10.5f,
                BotNavSurfaceMask,
                QueryTriggerInteraction.Ignore);

            bool hasColliderSurface = false;
            float bestColliderY = float.NegativeInfinity;
            float overheadCeilingY = currentPos.y + FloodBotNavMath.OverheadIgnoreAboveMeters;

            for (int i = 0; i < hitCount; i++)
            {
                RaycastHit hit = NavSnapHitsBuffer[i];
                if (hit.collider == null)
                {
                    continue;
                }

                float hitY = hit.point.y;
                if (hitY > overheadCeilingY)
                {
                    continue;
                }

                if (!hasColliderSurface || hitY > bestColliderY)
                {
                    bestColliderY = hitY;
                    hasColliderSurface = true;
                }
            }

            // Layer 2: Terrain / anchor fallback when colliders are absent or unloaded.
            bool hasTerrainFallback = false;
            float terrainFallbackY = fallbackAnchorY;
            if (ZoneSystem.instance != null &&
                ZoneSystem.instance.GetGroundHeight(new Vector3(sampleX, currentPos.y, sampleZ), out float groundY) &&
                !float.IsNaN(groundY) &&
                !float.IsInfinity(groundY))
            {
                terrainFallbackY = Mathf.Max(groundY, fallbackAnchorY);
                hasTerrainFallback = true;
            }
            else if (!float.IsNaN(fallbackAnchorY) && !float.IsInfinity(fallbackAnchorY))
            {
                terrainFallbackY = fallbackAnchorY;
                hasTerrainFallback = true;
            }

            return FloodBotNavMath.ComputeSmoothedVerticalSnap(
                currentPos.y,
                hasColliderSurface,
                bestColliderY,
                hasTerrainFallback,
                terrainFallbackY,
                waterSurfaceY,
                isSwimming,
                dt);
        }

        private static Vector3 StepWithWhiskerAndUnwedge(
            BotAgent bot,
            Vector3 goalPos,
            float moveSpeed,
            float dt)
        {
            float dx = goalPos.x - bot.Pos.x;
            float dz = goalPos.z - bot.Pos.z;
            float horizDistSq = (dx * dx) + (dz * dz);
            if (horizDistSq <= 0.0225f) // <= 0.15m
            {
                bot.HasStuckAnchor = false;
                bot.StuckWindowElapsed = 0f;
                bot.UnwedgeHoldRemaining = 0f;
                return new Vector3(goalPos.x, bot.Pos.y, goalPos.z);
            }

            float horizDist = Mathf.Sqrt(horizDistSq);
            float desX = dx / horizDist;
            float desZ = dz / horizDist;

            float steerX;
            float steerZ;
            bool deflected;

            if (bot.UnwedgeHoldRemaining > 0f)
            {
                bot.UnwedgeHoldRemaining = Mathf.Max(0f, bot.UnwedgeHoldRemaining - dt);
                steerX = bot.UnwedgeDir.x;
                steerZ = bot.UnwedgeDir.z;
                deflected = true;
            }
            else
            {
                Vector3 rayOrigin = new Vector3(bot.Pos.x, bot.Pos.y + 0.90f, bot.Pos.z);
                float range = FloodBotNavMath.WhiskerForwardDistanceMeters;

                bool centerBlocked = Physics.Raycast(
                    rayOrigin,
                    new Vector3(desX, 0f, desZ),
                    out RaycastHit centerHit,
                    range,
                    BotNavSurfaceMask,
                    QueryTriggerInteraction.Ignore);

                FloodBotNavMath.RotateXZ(desX, desZ, -FloodBotNavMath.WhiskerSideAngleDeg, out float lx, out float lz);
                bool leftBlocked = Physics.Raycast(
                    rayOrigin,
                    new Vector3(lx, 0f, lz),
                    out RaycastHit leftHit,
                    range,
                    BotNavSurfaceMask,
                    QueryTriggerInteraction.Ignore);

                FloodBotNavMath.RotateXZ(desX, desZ, FloodBotNavMath.WhiskerSideAngleDeg, out float rx, out float rz);
                bool rightBlocked = Physics.Raycast(
                    rayOrigin,
                    new Vector3(rx, 0f, rz),
                    out RaycastHit rightHit,
                    range,
                    BotNavSurfaceMask,
                    QueryTriggerInteraction.Ignore);

                deflected = FloodBotNavMath.ComputeWhiskerSteerDirection(
                    desX,
                    desZ,
                    centerBlocked,
                    centerBlocked ? centerHit.distance : range,
                    leftBlocked,
                    leftBlocked ? leftHit.distance : range,
                    rightBlocked,
                    rightBlocked ? rightHit.distance : range,
                    out steerX,
                    out steerZ,
                    range,
                    FloodBotNavMath.WhiskerSideAngleDeg,
                    (bot.BotId & 1) == 0 ? 1 : -1);
            }

            // Stuck-unwedge tracker: < 0.35m horizontal progress over 1.1s triggers 80°-115° escape turn.
            if (!bot.HasStuckAnchor)
            {
                bot.StuckCheckAnchorPos = bot.Pos;
                bot.HasStuckAnchor = true;
                bot.StuckWindowElapsed = 0f;
            }
            else
            {
                bot.StuckWindowElapsed += dt;
                if (bot.StuckWindowElapsed >= FloodBotNavMath.StuckWindowSeconds)
                {
                    float progressMeters = HorizontalDistance(bot.Pos, bot.StuckCheckAnchorPos);
                    if (FloodBotNavMath.ComputeUnwedgeHeading(
                            steerX,
                            steerZ,
                            progressMeters,
                            bot.StuckWindowElapsed,
                            bot.UnwedgeAttemptCount,
                            out float unwedgeX,
                            out float unwedgeZ,
                            out _))
                    {
                        bot.UnwedgeAttemptCount++;
                        bot.UnwedgeDir = new Vector3(unwedgeX, 0f, unwedgeZ);
                        bot.UnwedgeHoldRemaining = 0.85f;
                        steerX = unwedgeX;
                        steerZ = unwedgeZ;
                        deflected = true;
                    }
                    else
                    {
                        bot.UnwedgeAttemptCount = 0;
                    }

                    bot.StuckCheckAnchorPos = bot.Pos;
                    bot.StuckWindowElapsed = 0f;
                }
            }

            bot.MoveHeading = new Vector3(steerX, 0f, steerZ);
            float step = deflected ? (moveSpeed * dt) : Mathf.Min(moveSpeed * dt, horizDist);
            return new Vector3(
                bot.Pos.x + (steerX * step),
                bot.Pos.y,
                bot.Pos.z + (steerZ * step));
        }

        private static float HorizontalDistance(Vector3 a, Vector3 b)
        {
            float dx = a.x - b.x;
            float dz = a.z - b.z;
            return Mathf.Sqrt((dx * dx) + (dz * dz));
        }

        // -----------------------------------------------------------------
        // Connected-Component Best-Buoyancy Anchor (Zero-GC, List<int> BFS)
        // -----------------------------------------------------------------

        private static bool TryFindBestComponentAnchor(BotAgent bot, out Vector3 anchorPos)
        {
            anchorPos = bot.Pos;
            if (_trackedGraph == null)
            {
                return false;
            }

            List<RaftNode> nodes = _trackedGraph.GetTeamNodes(bot.TeamId);
            int n = nodes.Count;
            if (n == 0)
            {
                return false;
            }

            VisitedScratch.Clear();
            for (int i = 0; i < n; i++)
            {
                VisitedScratch.Add(false);
            }

            BestCompScratch.Clear();
            bool bestHasHull = false;
            float bestNetBuoyancy = float.NegativeInfinity;

            for (int start = 0; start < n; start++)
            {
                if (VisitedScratch[start])
                {
                    continue;
                }

                CompScratch.Clear();
                BfsScratch.Clear();
                int head = 0;
                VisitedScratch[start] = true;
                BfsScratch.Add(start);

                bool hasHull = false;
                float buoy = 0f;
                float weight = 0f;

                while (head < BfsScratch.Count)
                {
                    int cur = BfsScratch[head++];
                    CompScratch.Add(cur);
                    RaftNode curNode = nodes[cur];
                    if (curNode.IsHullFoundation)
                    {
                        hasHull = true;
                    }

                    buoy += curNode.BuoyancyScore;
                    weight += curNode.WeightScore;

                    for (int next = 0; next < n; next++)
                    {
                        if (VisitedScratch[next])
                        {
                            continue;
                        }

                        if (AreNodesConnected(curNode, nodes[next]))
                        {
                            VisitedScratch[next] = true;
                            BfsScratch.Add(next);
                        }
                    }
                }

                float net = buoy - weight;
                bool isBetter = BestCompScratch.Count == 0 ||
                                (hasHull && !bestHasHull) ||
                                (hasHull == bestHasHull && net > bestNetBuoyancy + 0.001f);

                if (isBetter)
                {
                    bestHasHull = hasHull;
                    bestNetBuoyancy = net;
                    BestCompScratch.Clear();
                    for (int k = 0; k < CompScratch.Count; k++)
                    {
                        BestCompScratch.Add(CompScratch[k]);
                    }
                }
            }

            if (BestCompScratch.Count == 0)
            {
                return false;
            }

            // Pick a deck/hull piece inside the best component closest to the bot's current position.
            RaftNode bestNode = nodes[BestCompScratch[0]];
            float bestScore = float.NegativeInfinity;

            for (int i = 0; i < BestCompScratch.Count; i++)
            {
                RaftNode candidate = nodes[BestCompScratch[i]];
                float dx = candidate.PosX - bot.Pos.x;
                float dz = candidate.PosZ - bot.Pos.z;
                float distSq = (dx * dx) + (dz * dz);
                float score = (candidate.IsHullFoundation ? 20f : 0f) + (candidate.PosY * 2f) - (distSq * 0.15f);
                if (score > bestScore)
                {
                    bestScore = score;
                    bestNode = candidate;
                }
            }

            anchorPos = new Vector3(bestNode.PosX, bestNode.PosY + 0.35f, bestNode.PosZ);
            return true;
        }

        private static bool AreNodesConnected(RaftNode a, RaftNode b)
        {
            float dx = a.PosX - b.PosX;
            float dy = a.PosY - b.PosY;
            float dz = a.PosZ - b.PosZ;
            float distSq = (dx * dx) + (dy * dy) + (dz * dz);
            float threshold = Mathf.Max(0.1f, a.TouchRadius) + Mathf.Max(0.1f, b.TouchRadius);
            return distSq <= (threshold * threshold) + 0.0001f;
        }

        // -----------------------------------------------------------------
        // Arcing Shots & Ballistics
        // -----------------------------------------------------------------

        private static void FireFloodBotVolley(BotAgent bot, FloodGameMode mode, Vector3 aimTarget)
        {
            Vector3 startPos = bot.Pos + new Vector3(0f, 1.7f, 0f);
            float scatterRadius = Mathf.Max(0.75f, 1.75f - (bot.Tier * 0.25f));
            Vector2 scatter = UnityEngine.Random.insideUnitCircle * scatterRadius;
            Vector3 targetPos = aimTarget + new Vector3(scatter.x, 0f, scatter.y);

            float dist = Vector3.Distance(startPos, targetPos);
            float duration = Mathf.Clamp(dist / 28f, 0.45f, 1.85f);
            float arcHeight = Mathf.Clamp(dist * 0.22f, 2.5f, 12.0f);

            float damage;
            switch (bot.Tier)
            {
                case 4:
                    damage = 82f;
                    break;
                case 3:
                    damage = 60f;
                    break;
                case 2:
                    damage = 46f;
                    break;
                default:
                    damage = 36f;
                    break;
            }

            var shot = new ActiveArcShot
            {
                SourceTeamId = bot.TeamId,
                SourcePeerId = bot.PeerId,
                StartPos = startPos,
                TargetPos = targetPos,
                ArcHeight = arcHeight,
                Duration = duration,
                Elapsed = 0f,
                Damage = damage,
                IsDrakkarShot = false,
                IsExplosive = bot.Tier >= 4
            };

            if (!GUIManager.IsHeadless())
            {
                shot.VisualObj = CreateZeroZdoArcShotVisual(startPos, shot.IsExplosive);
            }

            ActiveShots.Add(shot);
        }

        private static void FireDrakkarHarassShot(BotAgent bot, Vector3 aimTarget)
        {
            Vector3 startPos = bot.Pos + new Vector3(0f, 1.7f, 0f);
            Vector2 scatter = UnityEngine.Random.insideUnitCircle * 2.4f;
            Vector3 targetPos = aimTarget + new Vector3(scatter.x, 0.8f, scatter.y);

            float dist = Vector3.Distance(startPos, targetPos);
            float duration = Mathf.Clamp(dist / 32f, 0.35f, 1.65f);
            float arcHeight = Mathf.Clamp(dist * 0.16f, 1.5f, 9.5f);

            var shot = new ActiveArcShot
            {
                SourceTeamId = bot.TeamId,
                SourcePeerId = bot.PeerId,
                StartPos = startPos,
                TargetPos = targetPos,
                ArcHeight = arcHeight,
                Duration = duration,
                Elapsed = 0f,
                Damage = 42f,
                IsDrakkarShot = true,
                IsExplosive = false
            };

            if (!GUIManager.IsHeadless())
            {
                shot.VisualObj = CreateZeroZdoArcShotVisual(startPos, false);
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
            if (shot.IsArmadaShot)
            {
                Character victim = shot.DirectTargetCreature;
                if (victim != null && !victim.IsDead())
                {
                    Vector3 dir = (shot.TargetPos - shot.StartPos).normalized;
                    var hit = new HitData();
                    hit.m_damage.m_pierce = shot.Damage * 0.7f;
                    hit.m_damage.m_fire = shot.Damage * 0.3f;
                    hit.m_point = victim.GetCenterPoint();
                    hit.m_dir = dir;
                    hit.m_toolTier = 2;
                    victim.Damage(hit);
                }
            }
            else if (shot.IsDrakkarShot)
            {
                int victimTeam = shot.SourceTeamId == 1 ? 2 : 1;
                DrakkarShipEngine.ApplyShipHitServer(victimTeam, shot.TargetPos, shot.Damage, shot.SourcePeerId, out _, out _);
            }
            else
            {
                float searchRadius = shot.IsExplosive ? 6.0f : 4.5f;
                Collider[] hits = Physics.OverlapSphere(shot.TargetPos, searchRadius);
                WearNTear closestTarget = null;
                int closestPieceId = 0;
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
                    if (zdo == null || !zdo.GetBool(FloodZdoKeys.RaftPiece, false))
                    {
                        continue;
                    }

                    int pieceTeam = zdo.GetInt(FloodZdoKeys.OwnerTeam, 0);
                    if (pieceTeam <= 0 || pieceTeam == shot.SourceTeamId)
                    {
                        continue;
                    }

                    float dSq = (wnt.transform.position - shot.TargetPos).sqrMagnitude;
                    if (dSq < bestDistSq)
                    {
                        bestDistSq = dSq;
                        closestTarget = wnt;
                        closestPieceId = zdo.GetInt(FloodZdoKeys.PieceId, 0);
                    }
                }

                if (closestTarget != null)
                {
                    if (closestPieceId > 0 && OnBotDealtRaftDamageServer != null)
                    {
                        OnBotDealtRaftDamageServer(shot.SourcePeerId, closestPieceId, shot.Damage);
                    }
                    else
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
                }
                else if (DrakkarShipEngine.IsCoastalSailingActive)
                {
                    int closestShipTeam = 0;
                    float bestShipDistSq = (searchRadius + 3.5f) * (searchRadius + 3.5f);
                    for (int t = 1; t <= 4; t++)
                    {
                        if (t == shot.SourceTeamId)
                        {
                            continue;
                        }

                        if (DrakkarShipEngine.TryGetShipTransform(t, out Vector3 shipPos, out _))
                        {
                            float dSq = (shipPos - shot.TargetPos).sqrMagnitude;
                            if (dSq <= bestShipDistSq)
                            {
                                bestShipDistSq = dSq;
                                closestShipTeam = t;
                            }
                        }
                    }

                    if (closestShipTeam > 0)
                    {
                        DrakkarShipEngine.ApplyShipHitServer(
                            closestShipTeam,
                            shot.TargetPos,
                            shot.Damage,
                            shot.SourcePeerId,
                            out _,
                            out _);
                    }
                }
            }

            if (!GUIManager.IsHeadless() && ZNetScene.instance != null)
            {
                string vfxName = shot.IsExplosive || shot.IsDrakkarShot ? "vfx_siege_explosion" : "vfx_HitSparks";
                GameObject vfxPrefab = ZNetScene.instance.GetPrefab(vfxName);
                if (vfxPrefab != null)
                {
                    bool prevDisable = ZNetView.m_forceDisableInit;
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
                        ZNetView.m_forceDisableInit = prevDisable;
                    }
                }
            }
        }

        // -----------------------------------------------------------------
        // 10 Hz VF_BotSync Zero-GC Broadcast
        // -----------------------------------------------------------------

        private static void BroadcastBotSyncNowServer()
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return;
            }

            SyncScratch.Clear();
            while (SyncPool.Count < ActiveBots.Count)
            {
                SyncPool.Add(new FloodBotSyncEntry());
            }

            for (int i = 0; i < ActiveBots.Count; i++)
            {
                BotAgent bot = ActiveBots[i];
                FloodBotSyncEntry e = SyncPool[i];
                e.BotId = bot.BotId;
                e.TeamId = bot.TeamId;
                e.Role = bot.Role;
                e.DisplayName = bot.DisplayName;
                e.PosX = bot.Pos.x;
                e.PosY = bot.Pos.y;
                e.PosZ = bot.Pos.z;
                e.YawDeg = bot.YawDeg;
                e.Speed = bot.Speed;

                byte flags = 0;
                if (bot.InWater) flags |= FloodBotSyncEntry.FlagInWater;
                if (bot.FiringVisualTimer > 0f) flags |= FloodBotSyncEntry.FlagFiring;
                if (bot.IsSwimming) flags |= FloodBotSyncEntry.FlagSwimming;
                if (bot.RepairChannelRemaining > 0f) flags |= FloodBotSyncEntry.FlagRepairing;
                if (bot.BombThrowVisualTimer > 0f) flags |= FloodBotSyncEntry.FlagBombLavaThrow;
                if (bot.GrapplingVisualTimer > 0f) flags |= FloodBotSyncEntry.FlagGrappling;
                if (bot.IsSwimming && bot.SwimElapsed > 0.1f) flags |= FloodBotSyncEntry.FlagStaggered;
                if (bot.WaveRoarVisualTimer > 0f) flags |= FloodBotSyncEntry.FlagWaveRoar;
                e.ActionFlags = flags;

                e.WeaponHash = bot.WeaponHash;
                e.ChestHash = bot.ChestHash;
                e.LegHash = bot.LegHash;
                e.HelmetHash = bot.HelmetHash;
                e.CapeHash = bot.CapeHash;
                e.ShieldHash = bot.ShieldHash;
                e.HairHash = bot.HairHash;
                e.BeardHash = bot.BeardHash;
                e.Hp = bot.Hp;
                e.MaxHp = bot.MaxHp;
                e.IsAlive = bot.IsAlive;

                SyncScratch.Add(e);
            }

            FloodRpcBus.BroadcastBotSync(SyncScratch);
        }

        // -----------------------------------------------------------------
        // Helpers (Progression, Equipment Hashes, Boarder Scan, Visual Shots)
        // -----------------------------------------------------------------

        private static int ResolveAndPurchaseNextBotTier(string peerId, PlayerMatchState econState, int currentRound)
        {
            if (!ProgressionByPeer.TryGetValue(peerId, out BotProgression prog))
            {
                prog = new BotProgression { Tier = 1 };
                ProgressionByPeer[peerId] = prog;
            }

            if (currentRound <= 1)
            {
                prog.Tier = 1;
                return 1;
            }

            // Between rounds, spend earned gold to climb across Tier 1 -> 2 -> 3 -> 4!
            if (econState != null)
            {
                if (prog.Tier < 2 && econState.PersonalGold >= 350)
                {
                    econState.PersonalGold -= 200;
                    prog.Tier = 2;
                }
                else if (prog.Tier < 3 && econState.PersonalGold >= 550)
                {
                    econState.PersonalGold -= 350;
                    prog.Tier = 3;
                }
                else if (prog.Tier < 4 && econState.PersonalGold >= 750)
                {
                    econState.PersonalGold -= 500;
                    prog.Tier = 4;
                }
            }
            else
            {
                prog.Tier = Mathf.Clamp(currentRound, 1, 4);
            }

            return prog.Tier;
        }

        private static RaftTemplatePiece[] GetRaftTemplateForTier(int tier)
        {
            switch (tier)
            {
                case 4:
                    return Tier4TurretBastion;
                case 3:
                    return Tier3DarkwoodFortress;
                case 2:
                    return Tier2CorewoodCatamaran;
                default:
                    return Tier1PineRaft;
            }
        }

        private static void AssignJarlEquipmentHashes(BotAgent agent, int tier, int idx, int teamId)
        {
            string weapon;
            string chest;
            string legs;
            string helmet;
            string cape;
            string shield;

            switch (tier)
            {
                case 4:
                    weapon = "BombSiege";
                    chest = "ArmorPaddedCuirass";
                    legs = "ArmorPaddedGreaves";
                    helmet = "HelmetPadded";
                    cape = "CapeLox";
                    shield = "ShieldBlackmetal";
                    break;
                case 3:
                    weapon = "CrossbowArbalest";
                    chest = "ArmorIronChest";
                    legs = "ArmorIronLegs";
                    helmet = "HelmetIron";
                    cape = "CapeWolf";
                    shield = "ShieldBanded";
                    break;
                case 2:
                    weapon = "BowDraugrFang";
                    chest = "ArmorBronzeChest";
                    legs = "ArmorBronzeLegs";
                    helmet = "HelmetBronze";
                    cape = "CapeLinen";
                    shield = "ShieldBronzeBuckler";
                    break;
                default:
                    weapon = "BowFineWood";
                    chest = "ArmorLeatherChest";
                    legs = "ArmorLeatherLegs";
                    helmet = "HelmetLeather";
                    cape = "CapeLinen";
                    shield = "ShieldWood";
                    break;
            }

            agent.WeaponHash = VikingVisualCloneFactory.SafeHashOrZero(weapon, "Bow");
            agent.ChestHash = VikingVisualCloneFactory.SafeHashOrZero(chest, "ArmorLeatherChest");
            agent.LegHash = VikingVisualCloneFactory.SafeHashOrZero(legs, "ArmorLeatherLegs");
            agent.HelmetHash = VikingVisualCloneFactory.SafeHashOrZero(helmet, "HelmetLeather");
            agent.CapeHash = VikingVisualCloneFactory.SafeHashOrZero(cape, "CapeLinen");
            agent.ShieldHash = VikingVisualCloneFactory.SafeHashOrZero(shield, "ShieldWood");
            agent.HairHash = VikingVisualCloneFactory.SafeHashOrZero(BotHairPrefabs[(idx + teamId) % BotHairPrefabs.Length], "Hair1");
            agent.BeardHash = VikingVisualCloneFactory.SafeHashOrZero(BotBeardPrefabs[(idx + teamId) % BotBeardPrefabs.Length], "Beard1");
        }

        private static void AddDrakkarCrewMember(
            int botId,
            int index,
            int teamId,
            byte role,
            string peerId,
            string displayName,
            Vector3 shipPos,
            Vector3 shipFwd,
            Vector3 localOffset,
            float fireInterval,
            FloodEconomyEngine economy)
        {
            economy?.RegisterPlayer(peerId, displayName, teamId, isBot: true);

            Quaternion rot = shipFwd.sqrMagnitude > 0.001f
                ? Quaternion.LookRotation(new Vector3(shipFwd.x, 0f, shipFwd.z).normalized, Vector3.up)
                : Quaternion.identity;

            var agent = new BotAgent
            {
                BotId = botId,
                Index = index,
                TeamId = teamId,
                Role = role,
                Tier = 3,
                PeerId = peerId,
                DisplayName = displayName,
                Pos = shipPos + (rot * localOffset),
                TargetPos = shipPos + (rot * localOffset),
                YawDeg = rot.eulerAngles.y,
                Hp = DefaultBotMaxHp,
                MaxHp = DefaultBotMaxHp,
                IsAlive = true,
                IsDrakkarBot = true,
                ShipLocalOffset = localOffset,
                FireTimer = fireInterval,
                CatapultReloadTimer = 1.5f
            };

            string weapon = role == RoleDrakkarHelmsman
                ? "AxeIron"
                : (role == RoleDrakkarGunner ? "BowHuntsman" : "Hammer");
            string helmet = role == RoleDrakkarHelmsman
                ? "HelmetDrake"
                : (role == RoleDrakkarGunner ? "HelmetIron" : "HelmetBronze");

            agent.WeaponHash = VikingVisualCloneFactory.SafeHashOrZero(weapon, "Bow");
            agent.ChestHash = VikingVisualCloneFactory.SafeHashOrZero("ArmorWolfChest", "ArmorLeatherChest");
            agent.LegHash = VikingVisualCloneFactory.SafeHashOrZero("ArmorWolfLegs", "ArmorLeatherLegs");
            agent.HelmetHash = VikingVisualCloneFactory.SafeHashOrZero(helmet, "HelmetLeather");
            agent.CapeHash = VikingVisualCloneFactory.SafeHashOrZero("CapeLinen", string.Empty);
            agent.ShieldHash = role == RoleDrakkarBosun
                ? VikingVisualCloneFactory.SafeHashOrZero("ShieldBanded", "ShieldWood")
                : 0;
            agent.HairHash = VikingVisualCloneFactory.SafeHashOrZero(BotHairPrefabs[index % BotHairPrefabs.Length], "Hair1");
            agent.BeardHash = VikingVisualCloneFactory.SafeHashOrZero(BotBeardPrefabs[(index + 2) % BotBeardPrefabs.Length], "Beard1");

            ActiveBots.Add(agent);
        }

        private static bool FindNearestEnemyBoarder(
            Vector3 shipPos,
            int aiTeamId,
            float radiusMeters,
            out Vector3 boarderPos)
        {
            boarderPos = Vector3.zero;
            float bestDistSq = radiusMeters * radiusMeters;
            bool found = false;

            if (!GUIManager.IsHeadless() && Player.m_localPlayer != null && !Player.m_localPlayer.IsDead())
            {
                string localPeer = FloodRpcBus.ResolveLocalPeerId();
                int localTeam = FloodDamageFirewall.ResolvePlayerTeam != null
                    ? FloodDamageFirewall.ResolvePlayerTeam(localPeer)
                    : 1;
                if (localTeam != aiTeamId)
                {
                    float dSq = (Player.m_localPlayer.transform.position - shipPos).sqrMagnitude;
                    if (dSq <= bestDistSq)
                    {
                        bestDistSq = dSq;
                        boarderPos = Player.m_localPlayer.transform.position;
                        found = true;
                    }
                }
            }

            ZNet znet = ZNet.instance;
            if (znet != null && ZDOMan.instance != null)
            {
                List<ZNetPeer> peers = znet.GetPeers();
                for (int i = 0; i < peers.Count; i++)
                {
                    ZNetPeer peer = peers[i];
                    if (peer == null || peer.m_characterID.IsNone())
                    {
                        continue;
                    }

                    string peerId = FloodRpcBus.ResolvePeerIdFromSender(peer.m_uid);
                    int peerTeam = FloodDamageFirewall.ResolvePlayerTeam != null
                        ? FloodDamageFirewall.ResolvePlayerTeam(peerId)
                        : 0;
                    if (peerTeam == aiTeamId)
                    {
                        continue;
                    }

                    ZDO charZdo = ZDOMan.instance.GetZDO(peer.m_characterID);
                    if (charZdo == null || !charZdo.IsValid())
                    {
                        continue;
                    }

                    Vector3 p = charZdo.GetPosition();
                    float dSq = (p - shipPos).sqrMagnitude;
                    if (dSq <= bestDistSq)
                    {
                        bestDistSq = dSq;
                        boarderPos = p;
                        found = true;
                    }
                }
            }

            return found;
        }

        private static void KillBotAgentServer(BotAgent bot)
        {
            if (bot == null)
            {
                return;
            }

            bot.IsAlive = false;
            bot.Hp = 0f;
            if (_trackedEconomy != null &&
                !string.IsNullOrEmpty(bot.PeerId) &&
                _trackedEconomy.Players.TryGetValue(bot.PeerId, out PlayerMatchState ps))
            {
                ps.IsAlive = false;
            }
        }

        private static float ComputeYawToward(Vector3 from, Vector3 to)
        {
            float dx = to.x - from.x;
            float dz = to.z - from.z;
            if ((dx * dx) + (dz * dz) < 0.0001f)
            {
                return 0f;
            }

            return Mathf.Atan2(dx, dz) * Mathf.Rad2Deg;
        }

        private static GameObject CreateZeroZdoArcShotVisual(Vector3 startPos, bool isBomb)
        {
            GameObject prefab = null;
            if (ZNetScene.instance != null)
            {
                if (isBomb)
                {
                    prefab = ZNetScene.instance.GetPrefab("BombLava")
                        ?? ZNetScene.instance.GetPrefab("ArrowFire")
                        ?? ZNetScene.instance.GetPrefab("piece_groundtorch_wood");
                }
                else
                {
                    prefab = ZNetScene.instance.GetPrefab("ArrowFire")
                        ?? ZNetScene.instance.GetPrefab("BombLava")
                        ?? ZNetScene.instance.GetPrefab("piece_groundtorch_wood");
                }
            }

            if (prefab != null)
            {
                var stagingHolder = new GameObject("VF_BotArcShotStaging");
                stagingHolder.SetActive(false);

                try
                {
                    GameObject clone = null;
                    bool prevForceDisable = ZNetView.m_forceDisableInit;
                    ZNetView.m_forceDisableInit = true;
                    try
                    {
                        clone = UnityEngine.Object.Instantiate(prefab, stagingHolder.transform, false);
                    }
                    finally
                    {
                        ZNetView.m_forceDisableInit = prevForceDisable;
                    }

                    if (clone != null)
                    {
                        clone.name = "VF_BotArcShot";
                        StripArcShotComponents(clone);
                        clone.transform.SetParent(null, false);
                        clone.transform.position = startPos;
                        clone.transform.localScale = isBomb
                            ? new Vector3(0.65f, 0.65f, 0.65f)
                            : new Vector3(1.0f, 1.0f, 1.0f);
                        clone.SetActive(true);
                        return clone;
                    }
                }
                finally
                {
                    UnityEngine.Object.Destroy(stagingHolder);
                }
            }

            // Fallback when Valheim prefabs are unavailable: zero-primitive warm amber Point Light marker.
            var fallback = new GameObject("VF_BotArcShot");
            fallback.transform.position = startPos;
            Light glow = fallback.AddComponent<Light>();
            glow.type = LightType.Point;
            glow.color = new Color(1.0f, 0.58f, 0.18f, 1f);
            glow.range = isBomb ? 4.5f : 2.8f;
            glow.intensity = isBomb ? 2.4f : 1.6f;
            return fallback;
        }

        private static void StripArcShotComponents(GameObject root)
        {
            DestroyComponentsInChildren<EffectArea>(root);
            DestroyComponentsInChildren<RandomMaterialValues>(root);
            DestroyComponentsInChildren<MaterialVariation>(root);
            DestroyComponentsInChildren<StaticPhysics>(root);
            DestroyComponentsInChildren<Projectile>(root);
            DestroyComponentsInChildren<ItemDrop>(root);
            DestroyComponentsInChildren<ZSyncTransform>(root);
            DestroyComponentsInChildren<ZNetView>(root);
            DestroyComponentsInChildren<Collider>(root);
            DestroyComponentsInChildren<Rigidbody>(root);
        }

        private static void DestroyComponentsInChildren<T>(GameObject root) where T : Component
        {
            T[] components = root.GetComponentsInChildren<T>(true);
            for (int i = 0; i < components.Length; i++)
            {
                if (components[i] != null)
                {
                    UnityEngine.Object.DestroyImmediate(components[i]);
                }
            }
        }
    }
}
