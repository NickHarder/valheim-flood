using System;
using System.Collections.Generic;
using HarmonyLib;
using Jotunn.Managers;
using UnityEngine;
using ValheimFlood.Arena;
using ValheimFlood.Audio;
using ValheimFlood.Config;
using ValheimFlood.Core;
using ValheimFlood.Match;

namespace ValheimFlood.Combat
{
    /// <summary>
    /// Valheim 1.0 3-method Hoverable marker attached to surfacing Leviathan chitin barnacles.
    /// </summary>
    public sealed class LeviathanBarnacleMarker : MonoBehaviour, Hoverable
    {
        public int GoldBonus { get; set; } = 125;

        public string GetHoverText()
        {
            return $"Leviathan Chitin Island\n<color=#FFD700>Mine barnacles for +{GoldBonus}g + Basalt Bomb!</color>";
        }

        public string GetHoverName()
        {
            return "Leviathan Barnacle";
        }

        public float GetHoverOffset() => 0.75f;
    }

    /// <summary>
    /// Valheim 1.0 3-method Hoverable + Interactable component attached to buoyant Supply Flotsam crates.
    /// Supports both direct salvage and shooting/smashing on host and remote clients, with a zero-leak
    /// 3.8m MaterialPropertyBlock proximity wakeup highlight matching ballista/catapult/rudder stations.
    /// </summary>
    public sealed class FlotsamCrateInteractable : MonoBehaviour, Hoverable, Interactable
    {
        private static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");

        public int CrateId { get; set; }
        public bool IsClaimed { get; set; }

        private Renderer[] _renderers;
        private MaterialPropertyBlock _mpb;
        private bool _highlighted;

        private void Awake()
        {
            _mpb = new MaterialPropertyBlock();
        }

        public string GetHoverText()
        {
            if (IsClaimed)
            {
                return "Salvaged Supply Crate";
            }

            const string raw = "Supply Flotsam Crate\n[<color=yellow><b>$KEY_Use</b></color>] Salvage (+100g & 2x Ooze Bombs / +1 Basalt)";
            return Localization.instance != null ? Localization.instance.Localize(raw) : raw.Replace("$KEY_Use", "E");
        }

        public string GetHoverName()
        {
            return "Supply Flotsam";
        }

        public float GetHoverOffset() => 0.5f;

        public bool Interact(Humanoid user, bool hold, bool alt)
        {
            if (hold || IsClaimed || user == null)
            {
                return false;
            }

            if (user is Player player)
            {
                return FloodNavalTwistsController.TryClaimFlotsamCrate(this, player);
            }

            return false;
        }

        public bool UseItem(Humanoid user, ItemDrop.ItemData item)
        {
            return false;
        }

        private void Update()
        {
            if (GUIManager.IsHeadless() || _mpb == null)
            {
                return;
            }

            Player local = Player.m_localPlayer;
            bool inRange = !IsClaimed &&
                           local != null &&
                           !local.IsDead() &&
                           (local.transform.position - transform.position).sqrMagnitude <=
                           FloodCustomModelBuilder.ProximityHighlightDistanceMeters * FloodCustomModelBuilder.ProximityHighlightDistanceMeters;

            if (!inRange && !_highlighted)
            {
                return;
            }

            _highlighted = inRange;
            if (_renderers == null)
            {
                _renderers = GetComponentsInChildren<Renderer>(false);
            }

            if (_renderers == null)
            {
                return;
            }

            Color glow = inRange
                ? new Color(0.24f, 0.19f, 0.06f, 1.0f) * (0.85f + 0.15f * Mathf.Sin(Time.time * 3.8f))
                : Color.black;

            for (int i = 0; i < _renderers.Length; i++)
            {
                Renderer r = _renderers[i];
                if (r == null || r is ParticleSystemRenderer)
                {
                    continue;
                }

                r.GetPropertyBlock(_mpb);
                if (inRange)
                {
                    _mpb.SetColor(EmissionColorId, glow);
                }
                else
                {
                    _mpb.Clear();
                }

                r.SetPropertyBlock(_mpb);
            }
        }
    }

    /// <summary>
    /// Orchestrates all 5 Track 4 authentic Valheim 1.0 Naval Twists for ValheimFlood v1.1.0:
    /// 1. Surfacing Leviathan Chitin Island (+125g + Basalt Bomb per mined barnacle, 12s dive timer).
    /// 2. Buoyant CargoCrate Supply Flotsam (+100g + 2x BombOoze + 1 Basalt charge).
    /// 3. Gjall Airship Overtime during Sudden Tide Overtime.
    /// 4. Odin's Dynamic Wind Squalls (5s early compass warning + EnvMan.SetDebugWind / ResetDebugWind).
    /// 5. Ashlands Boiling Scald Tide (BoilingTideRules waterline wooden hull scald, blackmarble/stone immune).
    /// Every spawned ZDO sets zdo.Persistent = false and uses strictly allowlisted FloodZdoKeys.
    /// </summary>
    [HarmonyPatch]
    public static class FloodNavalTwistsController
    {
        private const int FlotsamGoldBonus = 100;
        private const int FlotsamOozeBombCount = 2;
        private const int FlotsamBasaltBonus = 1;
        private const int MaxActiveFlotsamCrates = 4;
        private const float LeviathanPostDiveCleanupSec = 6.0f;
        private const float LeviathanDiveMovementSpeed = 12f;
        private const float LeviathanDiveMaxSpeed = 8f;
        private const float DrakkarBaselineWindAngleDeg = 90f;
        private const float DrakkarBaselineWindIntensity = 0.65f;
        private const float BoilingScaldTickIntervalSec = 1.0f;
        private const float ClientTwistCacheScanIntervalSec = 1.0f;

        private sealed class ActiveFlotsamCrate
        {
            public int CrateId;
            public GameObject Root;
            public ZNetView NetView;
            public ZDOID ZdoId;
            public FlotsamCrateInteractable Interactable;
            public Vector3 BasePosition;
            public bool UseBuoyantBob;
            public float SpawnTime;
        }

        private sealed class ActiveGjallEntry
        {
            public GameObject Root;
            public ZNetView NetView;
        }

        private static readonly List<ActiveFlotsamCrate> ActiveFlotsamCrates = new List<ActiveFlotsamCrate>(8);
        private static readonly List<ActiveGjallEntry> ActiveOvertimeGjalls = new List<ActiveGjallEntry>(6);
        private static readonly List<Vector3> ClientCachedFlotsamPositions = new List<Vector3>(8);

        // Active server callbacks (refreshed each TickServer call)
        private static Action<int, int, int> _awardTeamGoldAndBasaltCallback;
        private static Action<string, string, string, float> _broadcastBannerCallback;

        // Twist 1: Surfacing Leviathan state
        private static Leviathan _activeLeviathan;
        private static MineRock _activeLeviathanMineRock;
        private static ZNetView _activeLeviathanNetView;
        private static bool _leviathanSpawnedThisRound;
        private static bool _leviathanAwakened;
        private static bool _leviathanDiving;
        private static bool _leviathanIsSkyBasinMode;
        private static Vector3 _leviathanSkyAnchorXZ;
        private static float _leviathanDiveCountdown;
        private static float _leviathanCleanupTimer;

        // Twist 2: Supply Flotsam state
        private static float _flotsamSpawnAccum;
        private static int _nextFlotsamCrateId = 1;
        private static int _flotsamSpawnSeq;

        // Twist 3: Gjall Overtime state
        private static bool _overtimeGjallsSpawned;

        // Twist 4: Odin's Wind Squalls state
        private static float _windSquallTimer;
        private static bool _windSquallWarned;
        private static bool _windSquallActive;
        private static float _windSquallRemaining;
        private static float _pendingSquallAngleDeg;
        private static int _squallSequence;
        private static bool _clientWindSquallActive;
        private static float _clientWindSquallRemaining;

        public static bool IsClientWindSquallActive => _clientWindSquallActive;

        // Twist 5: Ashlands Boiling Scald Tide state
        private static float _boilingScaldAccum;

        // Client-side radar & remote-interactable discovery cache
        private static float _clientScanAccum;
        private static bool _clientHasLeviathan;
        private static Vector3 _clientLeviathanPos;

        public static void ResetAll()
        {
            bool isServer = ZNet.instance != null && ZNet.instance.IsServer();

            // Clean up Wind Squalls cleanly on both server and clients.
            if (_windSquallActive && isServer)
            {
                FloodRpcBus.BroadcastWindSquall(new FloodWindSquallData
                {
                    AngleDeg = 0f,
                    Intensity = 0f,
                    DurationSec = 0f,
                    ResetToVanilla = true
                });
            }

            if ((_windSquallActive || _clientWindSquallActive) && EnvMan.instance != null)
            {
                EnvMan.instance.ResetDebugWind();
            }

            _windSquallTimer = 0f;
            _windSquallWarned = false;
            _windSquallActive = false;
            _windSquallRemaining = 0f;
            _pendingSquallAngleDeg = 0f;
            _squallSequence = 0;
            _clientWindSquallActive = false;
            _clientWindSquallRemaining = 0f;

            // Destroy active Leviathan
            if (isServer && _activeLeviathan != null)
            {
                DestroyNetworkedObject(_activeLeviathan.gameObject, _activeLeviathanNetView);
            }

            _activeLeviathan = null;
            _activeLeviathanMineRock = null;
            _activeLeviathanNetView = null;
            _leviathanSpawnedThisRound = false;
            _leviathanAwakened = false;
            _leviathanDiving = false;
            _leviathanIsSkyBasinMode = false;
            _leviathanSkyAnchorXZ = Vector3.zero;
            _leviathanDiveCountdown = 0f;
            _leviathanCleanupTimer = 0f;

            // Destroy active Flotsam Crates
            if (isServer)
            {
                for (int i = ActiveFlotsamCrates.Count - 1; i >= 0; i--)
                {
                    ActiveFlotsamCrate crate = ActiveFlotsamCrates[i];
                    if (crate != null)
                    {
                        DestroyNetworkedObject(crate.Root, crate.NetView);
                    }
                }
            }

            ActiveFlotsamCrates.Clear();
            _flotsamSpawnAccum = 0f;
            _flotsamSpawnSeq = 0;

            // Destroy active Overtime Gjalls
            if (isServer)
            {
                for (int i = ActiveOvertimeGjalls.Count - 1; i >= 0; i--)
                {
                    ActiveGjallEntry entry = ActiveOvertimeGjalls[i];
                    if (entry != null)
                    {
                        DestroyNetworkedObject(entry.Root, entry.NetView);
                    }
                }
            }

            ActiveOvertimeGjalls.Clear();
            _overtimeGjallsSpawned = false;

            // Reset Boiling Scald & client caches
            _boilingScaldAccum = 0f;
            _clientScanAccum = 0f;
            _clientHasLeviathan = false;
            _clientLeviathanPos = Vector3.zero;
            ClientCachedFlotsamPositions.Clear();

            _awardTeamGoldAndBasaltCallback = null;
            _broadcastBannerCallback = null;
        }

        public static void SetServerCallbacks(
            Action<int, int, int> awardTeamGoldAndBasaltCallback,
            Action<string, string, string, float> broadcastBannerCallback)
        {
            _awardTeamGoldAndBasaltCallback = awardTeamGoldAndBasaltCallback;
            _broadcastBannerCallback = broadcastBannerCallback;
        }

        public static void RegisterExternalFlotsamCrateServer(
            GameObject go,
            ZNetView nview,
            FlotsamCrateInteractable interactable,
            int crateId)
        {
            if (go == null)
            {
                return;
            }

            ZDOID zdoId = nview != null && nview.IsValid() ? nview.GetZDO().m_uid : ZDOID.None;
            for (int i = 0; i < ActiveFlotsamCrates.Count; i++)
            {
                ActiveFlotsamCrate existing = ActiveFlotsamCrates[i];
                if (existing != null && (existing.Root == go || (!zdoId.IsNone() && existing.ZdoId == zdoId)))
                {
                    return;
                }
            }

            ActiveFlotsamCrates.Add(new ActiveFlotsamCrate
            {
                CrateId = crateId,
                Root = go,
                NetView = nview,
                ZdoId = zdoId,
                Interactable = interactable,
                BasePosition = go.transform.position,
                UseBuoyantBob = false,
                SpawnTime = Time.time
            });
        }

        public static void RegisterExternalLeviathanServer(
            Leviathan lev,
            MineRock mineRock,
            ZNetView nview)
        {
            _activeLeviathan = lev;
            _activeLeviathanMineRock = mineRock;
            _activeLeviathanNetView = nview;
            _leviathanSpawnedThisRound = true;
            _leviathanAwakened = false;
            _leviathanDiving = false;
            _leviathanIsSkyBasinMode = false;
            _leviathanDiveCountdown = 0f;
            _leviathanCleanupTimer = 0f;
        }

        /// <summary>
        /// Advances the awakened dive countdown &amp; cleanup for externally spawned Wave 5 RagnarokArmada
        /// Leviathans when <see cref="TickServer"/> is bypassed in Armada mode.
        /// </summary>
        public static void TickExternalLeviathanDiveServer(float dt)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer() || _activeLeviathan == null || dt <= 0f)
            {
                return;
            }

            if (_leviathanAwakened && !_leviathanDiving)
            {
                _leviathanDiveCountdown -= dt;
                if (_leviathanDiveCountdown <= 0f)
                {
                    _leviathanDiving = true;
                    _leviathanCleanupTimer = LeviathanPostDiveCleanupSec;
                    _activeLeviathan.Leave();
                }
            }
            else if (_leviathanDiving)
            {
                _leviathanCleanupTimer -= dt;
                if (_leviathanCleanupTimer <= 0f)
                {
                    DestroyNetworkedObject(_activeLeviathan.gameObject, _activeLeviathanNetView);
                    _activeLeviathan = null;
                    _activeLeviathanMineRock = null;
                    _activeLeviathanNetView = null;
                    _leviathanDiving = false;
                }
            }
        }

        public static void TickServer(
            float dt,
            FloodGameMode mode,
            FloodPhase phase,
            float phaseElapsedSec,
            bool isSuddenTideOvertime,
            string activeBasinName,
            Vector3 arenaCenter,
            float currentWaterY,
            RaftStructuralGraph graph,
            Action<int, float> applyStructureDamageCallback,
            Action<int, int, int> awardTeamGoldAndBasaltCallback,
            Action<string, string, string, float> broadcastBannerCallback)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer() || dt <= 0f)
            {
                return;
            }

            _awardTeamGoldAndBasaltCallback = awardTeamGoldAndBasaltCallback;
            _broadcastBannerCallback = broadcastBannerCallback;

            if (phase != FloodPhase.Fight)
            {
                return;
            }

            FloodBalanceData balance = FloodBalanceConfig.Current ?? new FloodBalanceData();

            TickLeviathanServer(dt, mode, phaseElapsedSec, arenaCenter, currentWaterY, balance);
            TickFlotsamCratesServer(dt, mode, arenaCenter, currentWaterY, balance);
            TickOvertimeGjallsServer(mode, isSuddenTideOvertime, arenaCenter, currentWaterY, balance);
            TickWindSquallsServer(dt, mode, balance);
            TickBoilingScaldTideServer(dt, mode, isSuddenTideOvertime, activeBasinName, currentWaterY, graph, applyStructureDamageCallback, balance);
        }

        public static void TickClient(float dt)
        {
            if (dt <= 0f)
            {
                return;
            }

            if (_clientWindSquallActive)
            {
                _clientWindSquallRemaining -= dt;
                if (_clientWindSquallRemaining <= 0f)
                {
                    _clientWindSquallActive = false;
                    _clientWindSquallRemaining = 0f;
                    RestorePostSquallWindClient();
                }
            }

            if (GUIManager.IsHeadless())
            {
                return;
            }

            _clientScanAccum += dt;
            if (_clientScanAccum < ClientTwistCacheScanIntervalSec)
            {
                return;
            }

            _clientScanAccum = 0f;
            RefreshClientTwistMarkersAndPositions();
        }

        public static void ApplyWindSquallClient(FloodWindSquallData squall)
        {
            if (EnvMan.instance == null)
            {
                return;
            }

            if (squall == null || squall.ResetToVanilla)
            {
                EnvMan.instance.ResetDebugWind();
                _clientWindSquallActive = false;
                _clientWindSquallRemaining = 0f;
                return;
            }

            float intensity = Mathf.Clamp01(squall.Intensity);
            EnvMan.instance.SetDebugWind(squall.AngleDeg, intensity);
            if (squall.DurationSec > 0f)
            {
                _clientWindSquallActive = true;
                _clientWindSquallRemaining = squall.DurationSec;
            }
            else
            {
                _clientWindSquallActive = false;
                _clientWindSquallRemaining = 0f;
            }
        }

        private static void RestorePostSquallWindClient()
        {
            if (EnvMan.instance == null)
            {
                return;
            }

            if (FloodStateMachine.IsMatchActive &&
                FloodStateMachine.IsOceanShipMode(FloodStateMachine.CurrentMode) &&
                (FloodStateMachine.CurrentPhase == FloodPhase.Lobby || FloodStateMachine.CurrentPhase == FloodPhase.Fight))
            {
                EnvMan.instance.SetDebugWind(DrakkarBaselineWindAngleDeg, DrakkarBaselineWindIntensity);
            }
            else
            {
                EnvMan.instance.ResetDebugWind();
            }
        }

        public static bool TryGetLeviathanPosition(out Vector3 pos)
        {
            if (_activeLeviathan != null)
            {
                pos = _activeLeviathan.transform.position;
                return true;
            }

            if (_clientHasLeviathan)
            {
                pos = _clientLeviathanPos;
                return true;
            }

            pos = Vector3.zero;
            return false;
        }

        public static void CopyFlotsamPositions(List<Vector3> destination)
        {
            if (destination == null)
            {
                return;
            }

            destination.Clear();

            if (ZNet.instance != null && ZNet.instance.IsServer())
            {
                for (int i = 0; i < ActiveFlotsamCrates.Count; i++)
                {
                    ActiveFlotsamCrate crate = ActiveFlotsamCrates[i];
                    if (crate != null && crate.Root != null)
                    {
                        destination.Add(crate.Root.transform.position);
                    }
                }

                return;
            }

            for (int i = 0; i < ClientCachedFlotsamPositions.Count; i++)
            {
                destination.Add(ClientCachedFlotsamPositions[i]);
            }
        }

        // -----------------------------------------------------------------
        // Twist 1: Surfacing Leviathan Chitin Island
        // -----------------------------------------------------------------

        private static void TickLeviathanServer(
            float dt,
            FloodGameMode mode,
            float phaseElapsedSec,
            Vector3 arenaCenter,
            float currentWaterY,
            FloodBalanceData balance)
        {
            if (!balance.EnableLeviathanIslandTwist)
            {
                return;
            }

            if (!_leviathanSpawnedThisRound && phaseElapsedSec >= balance.LeviathanBreachTimeSec)
            {
                float readyThresholdY = FloodBasinManager.IsCoastalOceanMode
                    ? (FloodBasinManager.FloodTargetWorldY - 0.45f)
                    : (FloodConstants.BuildDeckY - 0.25f);
                bool waterReady = mode == FloodGameMode.DrakkarWars || currentWaterY >= readyThresholdY;
                if (waterReady)
                {
                    SpawnLeviathanServer(mode, arenaCenter, currentWaterY, balance);
                }
            }

            if (_activeLeviathan == null)
            {
                return;
            }

            bool clampSkyLeviathan = _leviathanIsSkyBasinMode &&
                                     FloodBasinManager.BasinOrigin.y >= CoastalHarborMath.SkyBasinAltitudeThresholdY;
            if (!_leviathanDiving && clampSkyLeviathan)
            {
                _activeLeviathan.m_movementSpeed = 0f;
                _activeLeviathan.m_maxSpeed = 0f;
                PinSkyBasinLeviathanToWaterline(_activeLeviathan, _leviathanSkyAnchorXZ, DynamicWaterController.CurrentWaterY);
            }

            if (_leviathanAwakened && !_leviathanDiving)
            {
                _leviathanDiveCountdown -= dt;
                if (_leviathanDiveCountdown <= 0f)
                {
                    _leviathanDiving = true;
                    _leviathanCleanupTimer = LeviathanPostDiveCleanupSec;
                    if (clampSkyLeviathan)
                    {
                        _activeLeviathan.m_movementSpeed = LeviathanDiveMovementSpeed;
                        _activeLeviathan.m_maxSpeed = LeviathanDiveMaxSpeed;
                    }

                    _activeLeviathan.Leave();
                }
            }
            else if (_leviathanDiving)
            {
                _leviathanCleanupTimer -= dt;
                if (_leviathanCleanupTimer <= 0f)
                {
                    DestroyNetworkedObject(_activeLeviathan.gameObject, _activeLeviathanNetView);
                    _activeLeviathan = null;
                    _activeLeviathanMineRock = null;
                    _activeLeviathanNetView = null;
                    _leviathanDiving = false;
                }
            }
        }

        private static void SpawnLeviathanServer(
            FloodGameMode mode,
            Vector3 arenaCenter,
            float currentWaterY,
            FloodBalanceData balance)
        {
            _leviathanSpawnedThisRound = true;
            if (ZNetScene.instance == null)
            {
                return;
            }

            GameObject prefab = ZNetScene.instance.GetPrefab("Leviathan");
            if (prefab == null)
            {
                Jotunn.Logger.LogWarning("[FloodNavalTwistsController] Missing vanilla 'Leviathan' prefab.");
                return;
            }

            bool isOceanMode = mode == FloodGameMode.DrakkarWars;
            Vector3 spawnPos;
            if (isOceanMode)
            {
                float angleRad = UnityEngine.Random.Range(0f, Mathf.PI * 2f);
                float radius = UnityEngine.Random.Range(35f, 50f);
                spawnPos = new Vector3(
                    arenaCenter.x + Mathf.Cos(angleRad) * radius,
                    FloodConstants.SeaLevelY,
                    arenaCenter.z + Mathf.Sin(angleRad) * radius);
            }
            else
            {
                spawnPos = new Vector3(arenaCenter.x, DynamicWaterController.CurrentWaterY - 0.5f, arenaCenter.z);
            }

            GameObject go = UnityEngine.Object.Instantiate(prefab, spawnPos, Quaternion.Euler(0f, UnityEngine.Random.Range(0f, 360f), 0f));
            if (go == null)
            {
                return;
            }

            Leviathan lev = go.GetComponent<Leviathan>();
            ZNetView nview = go.GetComponent<ZNetView>();
            if (nview != null && nview.IsValid())
            {
                ZDO zdo = nview.GetZDO();
                if (zdo != null)
                {
                    zdo.Persistent = false;
                    zdo.Set(FloodZdoKeys.RoundPiece, true);
                    zdo.Set(FloodZdoKeys.Leviathan, true);
                }
            }

            bool isSkyBasinAltitude = !isOceanMode &&
                                      FloodBasinManager.BasinOrigin.y >= CoastalHarborMath.SkyBasinAltitudeThresholdY;
            _leviathanIsSkyBasinMode = isSkyBasinAltitude;
            _leviathanSkyAnchorXZ = spawnPos;

            if (lev != null)
            {
                lev.m_hitReactionChance = 0f;
                lev.m_leaveDelay = Math.Max(3, Mathf.RoundToInt(balance.LeviathanDiveDelaySec));
                if (isSkyBasinAltitude)
                {
                    lev.m_movementSpeed = 0f;
                    lev.m_maxSpeed = 0f;
                    PinSkyBasinLeviathanToWaterline(lev, _leviathanSkyAnchorXZ, DynamicWaterController.CurrentWaterY);
                }
            }

            MineRock mineRock = lev != null && lev.m_mineRock != null
                ? lev.m_mineRock
                : go.GetComponentInChildren<MineRock>(true);

            GameObject markerHost = mineRock != null ? mineRock.gameObject : go;
            LeviathanBarnacleMarker marker = markerHost.GetComponent<LeviathanBarnacleMarker>();
            if (marker == null)
            {
                marker = markerHost.AddComponent<LeviathanBarnacleMarker>();
            }

            marker.GoldBonus = balance.LeviathanBarnacleGoldBonus;

            if (mineRock != null && mineRock.m_nview != null && mineRock.m_nview.IsValid())
            {
                ZDO rockZdo = mineRock.m_nview.GetZDO();
                if (rockZdo != null)
                {
                    rockZdo.Persistent = false;
                    rockZdo.Set(FloodZdoKeys.RoundPiece, true);
                    rockZdo.Set(FloodZdoKeys.Leviathan, true);
                }
            }

            _activeLeviathan = lev;
            _activeLeviathanMineRock = mineRock;
            _activeLeviathanNetView = nview;
            _leviathanAwakened = false;
            _leviathanDiving = false;

            _broadcastBannerCallback?.Invoke(
                "LEVIATHAN SURFACING!",
                $"Mine barnacles for +{balance.LeviathanBarnacleGoldBonus}g & Basalt Bombs!",
                "#FFA22A",
                4.0f);
        }

        private static void PinSkyBasinLeviathanToWaterline(Leviathan lev, Vector3 anchorXZ, float currentWaterY)
        {
            if (lev == null)
            {
                return;
            }

            float targetY = currentWaterY - 0.5f;
            Vector3 pinnedPos = new Vector3(anchorXZ.x, targetY, anchorXZ.z);
            lev.transform.position = pinnedPos;

            if (lev.m_body != null)
            {
                lev.m_body.position = pinnedPos;
                if (!lev.m_body.isKinematic)
                {
                    lev.m_body.linearVelocity = Vector3.zero;
                    lev.m_body.angularVelocity = Vector3.zero;
                }
            }

            if (lev.m_nview != null && lev.m_nview.IsValid())
            {
                ZDO zdo = lev.m_nview.GetZDO();
                if (zdo != null && zdo.IsOwner())
                {
                    zdo.SetPosition(pinnedPos);
                }
            }
        }

        [HarmonyPatch(typeof(Leviathan), nameof(Leviathan.FixedUpdate), new Type[0])]
        [HarmonyPostfix]
        private static void Leviathan_FixedUpdate_Postfix(Leviathan __instance)
        {
            if (!FloodDamageFirewall.IsMatchActive ||
                FloodDamageFirewall.ActiveMode == FloodGameMode.DrakkarWars ||
                FloodBasinManager.BasinOrigin.y < CoastalHarborMath.SkyBasinAltitudeThresholdY ||
                __instance == null)
            {
                return;
            }

            bool isTrackedSkyLeviathan = _activeLeviathan != null && __instance == _activeLeviathan;
            if (!isTrackedSkyLeviathan)
            {
                if (__instance.m_nview == null || !__instance.m_nview.IsValid())
                {
                    return;
                }

                ZDO zdo = __instance.m_nview.GetZDO();
                if (zdo == null || !zdo.GetBool(FloodZdoKeys.Leviathan, false))
                {
                    return;
                }
            }

            bool isDiving = (isTrackedSkyLeviathan && _leviathanDiving) || __instance.m_left;
            if (isDiving)
            {
                if (__instance.m_movementSpeed <= 0f)
                {
                    __instance.m_movementSpeed = LeviathanDiveMovementSpeed;
                }

                if (__instance.m_maxSpeed <= 0f)
                {
                    __instance.m_maxSpeed = LeviathanDiveMaxSpeed;
                }

                return;
            }

            __instance.m_movementSpeed = 0f;
            __instance.m_maxSpeed = 0f;

            Vector3 anchor = isTrackedSkyLeviathan && _leviathanSkyAnchorXZ.sqrMagnitude > 1f
                ? _leviathanSkyAnchorXZ
                : __instance.transform.position;
            PinSkyBasinLeviathanToWaterline(__instance, anchor, DynamicWaterController.CurrentWaterY);
        }

        [HarmonyPatch(typeof(MineRock), nameof(MineRock.RPC_Hit), new[] { typeof(long), typeof(HitData), typeof(int) })]
        [HarmonyPrefix]
        private static void MineRock_RPC_Hit_Prefix(MineRock __instance, int hitAreaIndex, ref bool __state)
        {
            __state = IsMineRockHitAreaActive(__instance, hitAreaIndex);
        }

        [HarmonyPatch(typeof(MineRock), nameof(MineRock.RPC_Hit), new[] { typeof(long), typeof(HitData), typeof(int) })]
        [HarmonyPostfix]
        private static void MineRock_RPC_Hit_Postfix(
            MineRock __instance,
            long sender,
            HitData hit,
            int hitAreaIndex,
            bool __state)
        {
            if (!FloodDamageFirewall.IsMatchActive ||
                __instance == null ||
                ZNet.instance == null ||
                !ZNet.instance.IsServer())
            {
                return;
            }

            if (!IsTrackedLeviathanMineRock(__instance))
            {
                return;
            }

            FloodBalanceData balance = FloodBalanceConfig.Current ?? new FloodBalanceData();

            // First hit wakes the Leviathan and starts the deterministic dive countdown.
            if (!_leviathanAwakened)
            {
                _leviathanAwakened = true;
                _leviathanDiveCountdown = Mathf.Max(3f, balance.LeviathanDiveDelaySec);
                int diveSec = Mathf.RoundToInt(_leviathanDiveCountdown);
                _broadcastBannerCallback?.Invoke(
                    $"THE LEVIATHAN AWAKENS — {diveSec}s UNTIL DIVE!",
                    "Grab barnacles before it sinks beneath the waves!",
                    "#FF7B29",
                    4.0f);
            }

            // Detect barnacle node destruction (was active before RPC_Hit, inactive/destroyed after).
            bool stillActive = IsMineRockHitAreaActive(__instance, hitAreaIndex);
            if (__state && !stillActive)
            {
                int teamId = ResolveAttackerTeam(sender, hit);
                if (teamId <= 0 && FloodDamageFirewall.ActiveMode == FloodGameMode.RagnarokArmada)
                {
                    teamId = 1;
                }

                LeviathanBarnacleMarker marker = __instance.GetComponent<LeviathanBarnacleMarker>()
                    ?? __instance.GetComponentInParent<LeviathanBarnacleMarker>();
                int payoutGold = marker != null && marker.GoldBonus > 0
                    ? marker.GoldBonus
                    : balance.LeviathanBarnacleGoldBonus;

                if (teamId > 0)
                {
                    _awardTeamGoldAndBasaltCallback?.Invoke(teamId, payoutGold, 1);
                }

                if (!GUIManager.IsHeadless())
                {
                    Vector3 vfxPos = hit != null && hit.m_point.sqrMagnitude > 0.01f
                        ? hit.m_point
                        : __instance.transform.position;
                    FloodSpatialAudioVfx.SpawnLocalEffect("sfx_coins_placed", vfxPos, Quaternion.identity, 3.0f);
                }
            }
        }

        private static bool IsTrackedLeviathanMineRock(MineRock rock)
        {
            if (rock == null)
            {
                return false;
            }

            if (_activeLeviathanMineRock != null && rock == _activeLeviathanMineRock)
            {
                return true;
            }

            if (rock.m_nview != null && rock.m_nview.IsValid())
            {
                ZDO zdo = rock.m_nview.GetZDO();
                if (zdo != null && zdo.GetBool(FloodZdoKeys.Leviathan, false))
                {
                    return true;
                }
            }

            Leviathan parent = rock.GetComponentInParent<Leviathan>();
            return parent != null && _activeLeviathan != null && parent == _activeLeviathan;
        }

        private static bool IsMineRockHitAreaActive(MineRock rock, int hitAreaIndex)
        {
            if (rock == null || hitAreaIndex < 0)
            {
                return false;
            }

            Collider area = rock.GetHitArea(hitAreaIndex);
            return area != null && area.gameObject != null && area.gameObject.activeSelf;
        }

        // -----------------------------------------------------------------
        // Twist 2: CargoCrate Supply Flotsam
        // -----------------------------------------------------------------

        private static void TickFlotsamCratesServer(
            float dt,
            FloodGameMode mode,
            Vector3 arenaCenter,
            float currentWaterY,
            FloodBalanceData balance)
        {
            if (!balance.EnableFlotsamAndGjallOvertime)
            {
                return;
            }

            float waterY = mode == FloodGameMode.DrakkarWars ? FloodConstants.SeaLevelY : currentWaterY;

            // Prune destroyed crates & bob active sky-basin crates smoothly on the waterline.
            for (int i = ActiveFlotsamCrates.Count - 1; i >= 0; i--)
            {
                ActiveFlotsamCrate crate = ActiveFlotsamCrates[i];
                if (crate == null || crate.Root == null)
                {
                    ActiveFlotsamCrates.RemoveAt(i);
                    continue;
                }

                if (crate.UseBuoyantBob)
                {
                    float bobY = waterY + 0.12f + Mathf.Sin((Time.time - crate.SpawnTime) * 2.2f + crate.CrateId) * 0.16f;
                    Vector3 p = new Vector3(crate.BasePosition.x, bobY, crate.BasePosition.z);
                    crate.Root.transform.position = p;
                    if (crate.NetView != null && crate.NetView.IsValid())
                    {
                        ZDO zdo = crate.NetView.GetZDO();
                        if (zdo != null)
                        {
                            zdo.SetPosition(p);
                        }
                    }
                }
            }

            float interval = Mathf.Max(10f, balance.FlotsamSpawnIntervalSec);
            _flotsamSpawnAccum += dt;
            if (_flotsamSpawnAccum < interval)
            {
                return;
            }

            _flotsamSpawnAccum = 0f;
            if (ActiveFlotsamCrates.Count >= MaxActiveFlotsamCrates)
            {
                return;
            }

            int spawnCount = ActiveFlotsamCrates.Count <= MaxActiveFlotsamCrates - 2 ? 2 : 1;
            for (int i = 0; i < spawnCount; i++)
            {
                SpawnSingleFlotsamCrateServer(mode, arenaCenter, waterY);
            }
        }

        private static void SpawnSingleFlotsamCrateServer(FloodGameMode mode, Vector3 arenaCenter, float waterY)
        {
            if (ZNetScene.instance == null)
            {
                return;
            }

            GameObject prefab = ZNetScene.instance.GetPrefab("barrell")
                ?? ZNetScene.instance.GetPrefab("piece_chest_wood")
                ?? ZNetScene.instance.GetPrefab("wood_stack");
            if (prefab == null)
            {
                return;
            }

            float minRadius = mode == FloodGameMode.DrakkarWars ? 22f : 12f;
            float maxRadius = mode == FloodGameMode.DrakkarWars ? 62f : 32f;
            float angle = ((_flotsamSpawnSeq * 137.5f) % 360f) * Mathf.Deg2Rad;
            float radius = Mathf.Lerp(minRadius, maxRadius, ((_flotsamSpawnSeq * 37) % 100) / 100f);
            _flotsamSpawnSeq++;

            Vector3 pos = new Vector3(
                arenaCenter.x + Mathf.Cos(angle) * radius,
                waterY + 0.15f,
                arenaCenter.z + Mathf.Sin(angle) * radius);

            GameObject go = UnityEngine.Object.Instantiate(prefab, pos, Quaternion.Euler(0f, angle * Mathf.Rad2Deg, 0f));
            if (go == null)
            {
                return;
            }

            Rigidbody rb = go.GetComponent<Rigidbody>();
            if (rb != null)
            {
                rb.isKinematic = true;
            }

            WearNTear wnt = go.GetComponent<WearNTear>();
            if (wnt != null)
            {
                wnt.m_noSupportWear = true;
                wnt.m_noRoofWear = true;
            }

            int crateId = _nextFlotsamCrateId++;
            FlotsamCrateInteractable interactable = go.GetComponent<FlotsamCrateInteractable>();
            if (interactable == null)
            {
                interactable = go.AddComponent<FlotsamCrateInteractable>();
            }

            interactable.CrateId = crateId;
            interactable.IsClaimed = false;

            ZNetView nview = go.GetComponent<ZNetView>();
            ZDOID zdoId = ZDOID.None;
            if (nview != null && nview.IsValid())
            {
                ZDO zdo = nview.GetZDO();
                if (zdo != null)
                {
                    zdo.Persistent = false;
                    zdo.Set(FloodZdoKeys.RoundPiece, true);
                    zdo.Set(FloodZdoKeys.FlotsamCrate, true);
                    zdoId = zdo.m_uid;
                }
            }

            ActiveFlotsamCrates.Add(new ActiveFlotsamCrate
            {
                CrateId = crateId,
                Root = go,
                NetView = nview,
                ZdoId = zdoId,
                Interactable = interactable,
                BasePosition = pos,
                UseBuoyantBob = true,
                SpawnTime = Time.time
            });
        }

        internal static bool TryClaimFlotsamCrate(FlotsamCrateInteractable crate, Player player)
        {
            if (crate == null || crate.IsClaimed || player == null || player.IsDead())
            {
                return false;
            }

            // Server/listen-host claims directly; remote clients send a lightweight damage strike to
            // route cleanly through Valheim's native RPC_Damage -> FloodDamageFirewall -> server award.
            if (ZNet.instance != null && !ZNet.instance.IsServer())
            {
                crate.IsClaimed = true;
                var proxyHit = new HitData();
                proxyHit.m_damage.m_blunt = 10f;
                proxyHit.m_point = crate.transform.position;
                proxyHit.SetAttacker(player);

                Destructible dest = crate.GetComponent<Destructible>();
                if (dest != null)
                {
                    dest.Damage(proxyHit);
                }
                else
                {
                    WearNTear wnt = crate.GetComponent<WearNTear>();
                    if (wnt != null)
                    {
                        wnt.Damage(proxyHit);
                    }
                }

                PlayFlotsamSalvageVisuals(crate.transform.position);
                return true;
            }

            ZNetView nview = crate.GetComponent<ZNetView>();
            ZDO zdo = nview != null && nview.IsValid() ? nview.GetZDO() : null;
            string peerId = FloodDamageFirewall.ResolvePeerIdByPlayer != null
                ? FloodDamageFirewall.ResolvePeerIdByPlayer(player)
                : FloodRpcBus.ResolveLocalPeerId();
            long targetUid = ResolvePeerUidFromPlayer(player);

            CompleteFlotsamClaimServer(zdo, crate.gameObject, targetUid, peerId, crate.transform.position);
            return true;
        }

        internal static void HandleFlotsamCrateDamagedServer(
            ZDO zdo,
            long senderPeerUid,
            string attackerPeerId,
            Vector3 hitPoint)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer() || zdo == null)
            {
                return;
            }

            CompleteFlotsamClaimServer(zdo, null, senderPeerUid, attackerPeerId, hitPoint);
        }

        private static void CompleteFlotsamClaimServer(
            ZDO zdo,
            GameObject fallbackRoot,
            long targetPeerUid,
            string attackerPeerId,
            Vector3 pos)
        {
            ActiveFlotsamCrate matched = null;
            int matchedIdx = -1;
            ZDOID uid = zdo != null ? zdo.m_uid : ZDOID.None;

            for (int i = 0; i < ActiveFlotsamCrates.Count; i++)
            {
                ActiveFlotsamCrate c = ActiveFlotsamCrates[i];
                if (c == null)
                {
                    continue;
                }

                if ((uid != ZDOID.None && c.ZdoId == uid) ||
                    (fallbackRoot != null && c.Root == fallbackRoot))
                {
                    matched = c;
                    matchedIdx = i;
                    break;
                }
            }

            if (matched != null && matched.Interactable != null && matched.Interactable.IsClaimed)
            {
                return;
            }

            if (matched != null && matched.Interactable != null)
            {
                matched.Interactable.IsClaimed = true;
            }

            int teamId = 0;
            if (!string.IsNullOrEmpty(attackerPeerId) && FloodDamageFirewall.ResolvePlayerTeam != null)
            {
                teamId = FloodDamageFirewall.ResolvePlayerTeam(attackerPeerId);
            }

            if (teamId <= 0 && FloodDamageFirewall.ActiveMode == FloodGameMode.RagnarokArmada)
            {
                teamId = 1;
            }

            if (teamId > 0)
            {
                _awardTeamGoldAndBasaltCallback?.Invoke(teamId, FlotsamGoldBonus, FlotsamBasaltBonus);
            }

            FloodRpcBus.SendGrantConsumableToPeer(targetPeerUid, "BombOoze", FlotsamOozeBombCount);

            Vector3 effectPos = matched != null && matched.Root != null
                ? matched.Root.transform.position
                : pos;
            PlayFlotsamSalvageVisuals(effectPos);

            if (matched != null)
            {
                DestroyNetworkedObject(matched.Root, matched.NetView);
                ActiveFlotsamCrates.RemoveAt(matchedIdx);
            }
            else if (zdo != null && ZDOMan.instance != null)
            {
                zdo.SetOwner(ZDOMan.GetSessionID());
                ZDOMan.instance.DestroyZDO(zdo);
            }
        }

        private static void PlayFlotsamSalvageVisuals(Vector3 pos)
        {
            if (GUIManager.IsHeadless())
            {
                return;
            }

            FloodSpatialAudioVfx.SpawnLocalEffect("vfx_water_splash", pos, Quaternion.identity, 3.0f);
            FloodSpatialAudioVfx.SpawnLocalEffect("sfx_coins_placed", pos, Quaternion.identity, 3.0f);
        }

        // -----------------------------------------------------------------
        // Twist 3: Gjall Airship Overtime
        // -----------------------------------------------------------------

        private static void TickOvertimeGjallsServer(
            FloodGameMode mode,
            bool isSuddenTideOvertime,
            Vector3 arenaCenter,
            float currentWaterY,
            FloodBalanceData balance)
        {
            if (!balance.EnableFlotsamAndGjallOvertime ||
                !isSuddenTideOvertime ||
                _overtimeGjallsSpawned ||
                balance.OvertimeGjallCount <= 0)
            {
                return;
            }

            _overtimeGjallsSpawned = true;
            if (ZNetScene.instance == null)
            {
                return;
            }

            GameObject gjallPrefab = ZNetScene.instance.GetPrefab("Gjall");
            if (gjallPrefab == null)
            {
                Jotunn.Logger.LogWarning("[FloodNavalTwistsController] Missing vanilla 'Gjall' prefab.");
                return;
            }

            int count = Mathf.Clamp(balance.OvertimeGjallCount, 1, 6);
            float baseY = mode == FloodGameMode.DrakkarWars ? FloodConstants.SeaLevelY : currentWaterY;

            for (int i = 0; i < count; i++)
            {
                float signZ = (i % 2 == 0) ? 1f : -1f;
                float offsetX = (i >= 2) ? (((i / 2) % 2 == 0 ? 1f : -1f) * 24f) : 0f;
                Vector3 spawnPos = new Vector3(
                    arenaCenter.x + offsetX,
                    baseY + 26f,
                    arenaCenter.z + (signZ * 35f));

                GameObject go = UnityEngine.Object.Instantiate(gjallPrefab, spawnPos, Quaternion.identity);
                if (go == null)
                {
                    continue;
                }

                Character ch = go.GetComponent<Character>();
                if (ch != null)
                {
                    ch.m_faction = Character.Faction.Boss;
                }

                ZNetView nview = go.GetComponent<ZNetView>();
                if (nview != null && nview.IsValid())
                {
                    ZDO zdo = nview.GetZDO();
                    if (zdo != null)
                    {
                        zdo.Persistent = false;
                        zdo.Set(FloodZdoKeys.RoundPiece, true);
                        zdo.Set(FloodZdoKeys.OvertimeGjall, true);
                    }
                }

                ActiveOvertimeGjalls.Add(new ActiveGjallEntry
                {
                    Root = go,
                    NetView = nview
                });
            }

            if (ActiveOvertimeGjalls.Count > 0)
            {
                _broadcastBannerCallback?.Invoke(
                    "GJALL AIRSHIP OVERTIME!",
                    "Hostile Gjalls descend on all remaining fleets!",
                    "#FF4D4D",
                    4.5f);
            }
        }

        // -----------------------------------------------------------------
        // Twist 4: Odin's Dynamic Wind Squalls
        // -----------------------------------------------------------------

        private static void TickWindSquallsServer(float dt, FloodGameMode mode, FloodBalanceData balance)
        {
            if (!balance.EnableOdinWindSqualls || mode != FloodGameMode.DrakkarWars)
            {
                if (_windSquallActive)
                {
                    _windSquallActive = false;
                    var restore = mode == FloodGameMode.DrakkarWars
                        ? new FloodWindSquallData
                        {
                            AngleDeg = DrakkarBaselineWindAngleDeg,
                            Intensity = DrakkarBaselineWindIntensity,
                            DurationSec = 0f,
                            ResetToVanilla = false
                        }
                        : new FloodWindSquallData { ResetToVanilla = true };
                    FloodRpcBus.BroadcastWindSquall(restore);
                    ApplyWindSquallClient(restore);
                }

                return;
            }

            float interval = Mathf.Max(15f, balance.WindSquallIntervalSec);
            float duration = Mathf.Max(5f, balance.WindSquallDurationSec);

            if (!_windSquallActive)
            {
                _windSquallTimer += dt;

                if (!_windSquallWarned && _windSquallTimer >= Mathf.Max(0f, interval - 5f))
                {
                    _windSquallWarned = true;
                    _pendingSquallAngleDeg = ((_squallSequence * 115f) + 45f) % 360f;
                    string compass = AngleToCompass(_pendingSquallAngleDeg);
                    _broadcastBannerCallback?.Invoke(
                        $"ODIN'S GALE APPROACHING FROM {compass} IN 5s!",
                        "Brace sails and turn into the squall!",
                        "#68D8FF",
                        4.5f);
                }

                if (_windSquallTimer >= interval)
                {
                    _windSquallTimer = 0f;
                    _windSquallWarned = false;
                    _windSquallActive = true;
                    _windSquallRemaining = duration;
                    _squallSequence++;

                    var squall = new FloodWindSquallData
                    {
                        AngleDeg = _pendingSquallAngleDeg,
                        Intensity = Mathf.Clamp(balance.WindSquallGaleIntensity, 0.1f, 1.0f),
                        DurationSec = duration,
                        ResetToVanilla = false
                    };

                    FloodRpcBus.BroadcastWindSquall(squall);
                    ApplyWindSquallClient(squall);
                }
            }
            else
            {
                _windSquallRemaining -= dt;
                if (_windSquallRemaining <= 0f)
                {
                    _windSquallActive = false;
                    _windSquallRemaining = 0f;

                    var restoreBaseline = new FloodWindSquallData
                    {
                        AngleDeg = DrakkarBaselineWindAngleDeg,
                        Intensity = DrakkarBaselineWindIntensity,
                        DurationSec = 0f,
                        ResetToVanilla = false
                    };

                    FloodRpcBus.BroadcastWindSquall(restoreBaseline);
                    ApplyWindSquallClient(restoreBaseline);
                }
            }
        }

        // -----------------------------------------------------------------
        // Twist 5: Ashlands Boiling Scald Tide
        // -----------------------------------------------------------------

        private static void TickBoilingScaldTideServer(
            float dt,
            FloodGameMode mode,
            bool isSuddenTideOvertime,
            string activeBasinName,
            float currentWaterY,
            RaftStructuralGraph graph,
            Action<int, float> applyStructureDamageCallback,
            FloodBalanceData balance)
        {
            if (mode == FloodGameMode.DrakkarWars || graph == null || applyStructureDamageCallback == null)
            {
                return;
            }

            if (!BoilingTideRules.IsBoilingTideActive(balance.EnableBoilingScaldTide, activeBasinName, isSuddenTideOvertime))
            {
                return;
            }

            _boilingScaldAccum += dt;
            if (_boilingScaldAccum < BoilingScaldTickIntervalSec)
            {
                return;
            }

            float tickDt = _boilingScaldAccum;
            _boilingScaldAccum = 0f;

            int vfxEmitted = 0;
            for (int teamId = 1; teamId <= 4; teamId++)
            {
                List<RaftNode> nodes = graph.GetTeamNodes(teamId);
                for (int i = 0; i < nodes.Count; i++)
                {
                    RaftNode node = nodes[i];
                    if (node == null)
                    {
                        continue;
                    }

                    float dmg = BoilingTideRules.ComputeWaterlineScaldDamage(
                        node.PrefabName,
                        node.PosY,
                        currentWaterY,
                        balance.BoilingScaldHullDps,
                        tickDt);

                    if (dmg <= 0f)
                    {
                        continue;
                    }

                    applyStructureDamageCallback(node.PieceId, dmg);

                    if (!GUIManager.IsHeadless() && vfxEmitted < 4)
                    {
                        vfxEmitted++;
                        FloodSpatialAudioVfx.SpawnLocalEffect(
                            "vfx_fire_addfuel",
                            new Vector3(node.PosX, currentWaterY + 0.15f, node.PosZ),
                            Quaternion.identity,
                            2.2f);
                    }
                }
            }
        }

        // -----------------------------------------------------------------
        // Client Marker & Radar Discovery + Helpers
        // -----------------------------------------------------------------

        private static void RefreshClientTwistMarkersAndPositions()
        {
            _clientHasLeviathan = false;
            ClientCachedFlotsamPositions.Clear();

            ZNetView[] views = UnityEngine.Object.FindObjectsByType<ZNetView>(FindObjectsSortMode.None);
            if (views == null || views.Length == 0)
            {
                return;
            }

            int goldBonus = FloodBalanceConfig.Current != null
                ? FloodBalanceConfig.Current.LeviathanBarnacleGoldBonus
                : 125;

            for (int i = 0; i < views.Length; i++)
            {
                ZNetView nview = views[i];
                if (nview == null || !nview.IsValid())
                {
                    continue;
                }

                ZDO zdo = nview.GetZDO();
                if (zdo == null)
                {
                    continue;
                }

                if (zdo.GetBool(FloodZdoKeys.Leviathan, false))
                {
                    _clientHasLeviathan = true;
                    _clientLeviathanPos = nview.transform.position;

                    Leviathan lev = nview.GetComponent<Leviathan>();
                    GameObject host = lev != null && lev.m_mineRock != null ? lev.m_mineRock.gameObject : nview.gameObject;
                    LeviathanBarnacleMarker marker = host.GetComponent<LeviathanBarnacleMarker>();
                    if (marker == null)
                    {
                        marker = host.AddComponent<LeviathanBarnacleMarker>();
                    }

                    marker.GoldBonus = goldBonus;
                }
                else if (zdo.GetBool(FloodZdoKeys.FlotsamCrate, false))
                {
                    ClientCachedFlotsamPositions.Add(nview.transform.position);

                    FlotsamCrateInteractable interactable = nview.GetComponent<FlotsamCrateInteractable>();
                    if (interactable == null)
                    {
                        interactable = nview.gameObject.AddComponent<FlotsamCrateInteractable>();
                        interactable.IsClaimed = false;
                    }
                }
            }
        }

        private static int ResolveAttackerTeam(long senderPeerUid, HitData hit)
        {
            if (FloodDamageFirewall.ResolvePlayerTeam == null)
            {
                return 0;
            }

            if (hit != null && hit.GetAttacker() is Player player)
            {
                string peerId = FloodDamageFirewall.ResolvePeerIdByPlayer != null
                    ? FloodDamageFirewall.ResolvePeerIdByPlayer(player)
                    : string.Empty;
                if (!string.IsNullOrEmpty(peerId))
                {
                    int byPlayer = FloodDamageFirewall.ResolvePlayerTeam(peerId);
                    if (byPlayer > 0)
                    {
                        return byPlayer;
                    }
                }
            }

            string senderPeerId = FloodRpcBus.ResolvePeerIdFromSender(senderPeerUid);
            return string.IsNullOrEmpty(senderPeerId) ? 0 : FloodDamageFirewall.ResolvePlayerTeam(senderPeerId);
        }

        private static long ResolvePeerUidFromPlayer(Player player)
        {
            if (player == null)
            {
                return 0L;
            }

            if (player == Player.m_localPlayer)
            {
                return 0L;
            }

            ZNet znet = ZNet.instance;
            if (znet != null)
            {
                ZDOID charId = player.GetZDOID();
                List<ZNetPeer> peers = znet.GetPeers();
                if (peers != null)
                {
                    for (int i = 0; i < peers.Count; i++)
                    {
                        ZNetPeer peer = peers[i];
                        if (peer != null && peer.m_characterID == charId)
                        {
                            return peer.m_uid;
                        }
                    }
                }
            }

            return 0L;
        }

        private static string AngleToCompass(float angleDeg)
        {
            float normalized = ((angleDeg % 360f) + 360f) % 360f;
            if (normalized >= 337.5f || normalized < 22.5f) return "N";
            if (normalized < 67.5f) return "NE";
            if (normalized < 112.5f) return "E";
            if (normalized < 157.5f) return "SE";
            if (normalized < 202.5f) return "S";
            if (normalized < 247.5f) return "SW";
            if (normalized < 292.5f) return "W";
            return "NW";
        }

        private static void DestroyNetworkedObject(GameObject go, ZNetView nview)
        {
            if (nview != null && nview.IsValid())
            {
                ZDO zdo = nview.GetZDO();
                if (zdo != null && ZDOMan.instance != null)
                {
                    zdo.SetOwner(ZDOMan.GetSessionID());
                    ZDOMan.instance.DestroyZDO(zdo);
                    return;
                }
            }

            if (go != null)
            {
                if (ZNetScene.instance != null)
                {
                    ZNetScene.instance.Destroy(go);
                }
                else
                {
                    UnityEngine.Object.Destroy(go);
                }
            }
        }
    }
}
