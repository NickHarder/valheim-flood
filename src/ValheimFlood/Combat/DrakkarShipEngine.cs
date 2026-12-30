using System;
using System.Collections.Generic;
using HarmonyLib;
using Jotunn.Managers;
using UnityEngine;
using ValheimFlood.Audio;
using ValheimFlood.Config;
using ValheimFlood.Core;

namespace ValheimFlood.Combat
{
    /// <summary>
    /// Interactive Valheim 1.0 Hoverable marker attached to each Drakkar/Karve below-deck Powder Keg.
    /// Implements all 3 required Valheim 1.0 Hoverable methods with exact signatures.
    /// </summary>
    public sealed class PowderKegMarker : MonoBehaviour, Hoverable
    {
        public int ShipTeamId { get; set; }
        public bool IsIntact { get; set; } = true;

        public string GetHoverText()
        {
            if (!IsIntact)
            {
                return "Detonated Powder Keg";
            }

            int localTeam = FloodBuildAndShopService.LocalTeamId;
            if (localTeam > 0 && localTeam == ShipTeamId)
            {
                return "Allied Powder Keg\n<color=#FFD700>Defend from enemy boarders! (-40% Hull if detonated)</color>";
            }

            return "Enemy Powder Keg\n<color=#FF4D4D>Smash to Detonate (-40% Hull HP!)</color>";
        }

        public string GetHoverName()
        {
            return "Powder Keg";
        }

        public float GetHoverOffset() => 0.5f;
    }

    /// <summary>
    /// Lightweight component attached to projectiles launched by deck-mounted broadside Catapults
    /// so FloodDamageFirewall prevents self-hull clipping during wave pitch.
    /// </summary>
    public sealed class FloodCatapultProjectileTag : MonoBehaviour
    {
        public int SourceShipTeam;
    }

    /// <summary>
    /// Server-authoritative &amp; client-synced Drakkar Ship Wars engine:
    /// - Spawns Red Ravens (team 1) and Blue Wolves (team 2) Ashlands Drakkar or Karve ships.
    /// - Syncs ocean center &amp; team deck spawn coordinates across remote/dedicated clients.
    /// - Anchors mounted broadside Catapults, below-deck Powder Kegs, and Yardarm GrapplingPoints
    ///   inside Ship.CustomFixedUpdate(float) on BOTH server and clients.
    /// - Enforces the 260m inward arena drift boundary &amp; AI helmsman steering on the Ship ZDO owner.
    /// - Tags catapult projectiles with FloodCatapultProjectileTag for self-hull immunity.
    /// - Drives Track 4 Maelstrom Whirlpool physics/VortexParticles and SpearChitin ship-to-ship winching.
    /// </summary>
    [HarmonyPatch]
    public static class DrakkarShipEngine
    {
        private const int RedTeamId = 1;
        private const int BlueTeamId = 2;
        private const float FleetHalfSeparationMeters = 65f;
        private const float OceanSeaLevelY = 30f;
        private const float ArenaMaxDriftRadiusMeters = 260f;
        private const float CapsizedWaterY = 18f;
        private const float ClientMountScanIntervalSec = 1.5f;
        private const float AiControlStaleTimeoutSec = 2.0f;
        private const float MaelstromBroadcastIntervalSec = 0.25f;
        private const float MaelstromSplashIntervalSec = 0.85f;
        private const float WinchMinSeparationMeters = 9.0f;
        private const float HarpoonWinchCooldownSec = 3.0f;
        private const float CatapultRecoilDurationSec = 0.55f;
        private const float CatapultRecoilDistanceMeters = 0.55f;
        private const float CatapultMuzzleHopDegrees = 4.0f;

        private static readonly Vector3 YardarmLocalOffset = new Vector3(0f, 6.8f, 0f);
        private static readonly string[] CatapultMuzzleVfxCandidates =
        {
            "fx_firestaff_launch",
            "vfx_smoke",
            "vfx_HitSparks"
        };

        public static ShipZoneState RedShipState { get; private set; }
        public static ShipZoneState BlueShipState { get; private set; }
        public static bool IsDrakkarMatchActive { get; private set; }
        public static bool IsSingleFlagshipMode { get; private set; }
        public static bool IsMaelstromActive { get; private set; }
        public static bool IsWinchActive => _winchActive;
        public static float ActiveMaelstromRadius => _activeMaelstromRadius;

        /// <summary>
        /// Optional server callbacks wired by FloodStateMachine / FloodRpcBus for network sync &amp; VFX.
        /// </summary>
        public static Action<ShipZoneState> OnShipZoneStateChangedServer;
        public static Action<int, string, Vector3> OnPowderKegDetonatedServer;
        public static Action<int, string> OnShipSunkServer;

        private sealed class MountedCatapult
        {
            public int TeamId;
            public Ship ParentShip;
            public Catapult Catapult;
            public ZNetView NetView;
            public Rigidbody Body;
            public ZSyncTransform SyncTransform;
            public Vector3 LocalPosition;
            public Quaternion LocalRotation;
            public float ReloadTimer;
            public float RecoilTimer;
        }

        private sealed class MountedPowderKeg
        {
            public int TeamId;
            public Ship ParentShip;
            public GameObject RootObject;
            public ZNetView NetView;
            public ZSyncTransform SyncTransform;
            public PowderKegMarker Marker;
            public Vector3 LocalPosition;
            public Quaternion LocalRotation;
        }

        private sealed class ClientCachedMount
        {
            public int TeamId;
            public ZNetView NetView;
            public Catapult Catapult;
            public Rigidbody Body;
            public ZSyncTransform SyncTransform;
            public Vector3 LocalPosition;
            public Quaternion LocalRotation;
            public bool IsPowderKeg;
            public float RecoilTimer;
        }

        private struct AiControlState
        {
            public bool Active;
            public float SteerInput;
            public int SailStage;
            public float LastUpdatedTime;
        }

        private static readonly List<MountedCatapult> MountedCatapults = new List<MountedCatapult>(8);
        private static readonly List<MountedPowderKeg> MountedPowderKegs = new List<MountedPowderKeg>(4);
        private static readonly List<ClientCachedMount> ClientCachedMounts = new List<ClientCachedMount>(12);

        private static Ship _redShip;
        private static Ship _blueShip;
        private static GameObject _redYardarmAnchor;
        private static GameObject _blueYardarmAnchor;
        private static Vector3 _oceanCenter;
        private static Vector3 _syncedRedDeckSpawn;
        private static Vector3 _syncedBlueDeckSpawn;
        private static bool _hasSyncedClientArena;
        private static FloodShipClass _activeShipClass = FloodShipClass.Drakkar;

        private static AiControlState _redAiControl;
        private static AiControlState _blueAiControl;

        // Track 4: Harpoon Ship-to-Ship Winch state
        private static bool _winchActive;
        private static int _winchTeamA;
        private static int _winchTeamB;
        private static float _winchRemainingSec;
        private static float _winchCooldownRemainingSec;
        private static float _activeWinchForce = 18500f;
        private static Vector3 _winchHitWorldPos;
        private static GameObject _winchLineObject;
        private static LineRenderer _winchLineRenderer;

        // Track 4: Maelstrom Whirlpool state & client zero-ZDO VFX
        private static float _activeMaelstromRadius = 55f;
        private static float _maelstromSyncAccum;
        private static float _maelstromSplashAccum;
        private static int _maelstromSplashIndex;
        private static GameObject _maelstromVortexRoot;
        private static VortexParticles _maelstromVortexComponent;

        // Client mount discovery & per-frame guard
        private static float _nextClientMountScanTime;
        private static int _lastClientVisualFrame = -1;

        private static Vector3 GetDeckSpawnLocalOffset(FloodShipClass shipClass)
        {
            return shipClass == FloodShipClass.Karve
                ? new Vector3(0f, 1.95f, -1.0f)
                : new Vector3(0f, 3.1f, -3.2f);
        }

        public static void SpawnFleetServer(Vector3 oceanCenter, FloodShipClass shipClass, FloodBalanceData balance)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return;
            }

            CleanupFleetServer();

            _oceanCenter = new Vector3(
                oceanCenter.x,
                oceanCenter.y >= 25f ? oceanCenter.y : OceanSeaLevelY,
                oceanCenter.z);
            _activeShipClass = shipClass;

            RedShipState = CreateInitialShipZoneState(RedTeamId, shipClass, balance);
            BlueShipState = CreateInitialShipZoneState(BlueTeamId, shipClass, balance);

            Vector3 redPos = new Vector3(_oceanCenter.x - FleetHalfSeparationMeters, OceanSeaLevelY, _oceanCenter.z);
            Vector3 bluePos = new Vector3(_oceanCenter.x + FleetHalfSeparationMeters, OceanSeaLevelY, _oceanCenter.z);
            Quaternion redRot = Quaternion.Euler(0f, 90f, 0f);
            Quaternion blueRot = Quaternion.Euler(0f, 270f, 0f);

            Vector3 deckLocalOffset = GetDeckSpawnLocalOffset(shipClass);
            _syncedRedDeckSpawn = redPos + (redRot * deckLocalOffset);
            _syncedBlueDeckSpawn = bluePos + (blueRot * deckLocalOffset);
            _hasSyncedClientArena = true;

            _redShip = SpawnTeamShip(RedTeamId, shipClass, redPos, redRot);
            _blueShip = SpawnTeamShip(BlueTeamId, shipClass, bluePos, blueRot);

            if (_redShip != null)
            {
                MountBroadsideCatapults(RedTeamId, _redShip, shipClass);
                MountPowderKeg(RedTeamId, _redShip, shipClass);
                EnsureYardarmGrappleAnchor(RedTeamId, _redShip, balance);
            }

            if (_blueShip != null)
            {
                MountBroadsideCatapults(BlueTeamId, _blueShip, shipClass);
                MountPowderKeg(BlueTeamId, _blueShip, shipClass);
                EnsureYardarmGrappleAnchor(BlueTeamId, _blueShip, balance);
            }

            IsDrakkarMatchActive = true;
            IsSingleFlagshipMode = false;
            IsMaelstromActive = false;
            _activeMaelstromRadius = balance != null && balance.MaelstromRadiusMeters > 1f
                ? balance.MaelstromRadiusMeters
                : 55f;
            _activeWinchForce = balance != null && balance.HarpoonWinchForce > 0f
                ? balance.HarpoonWinchForce
                : 18500f;
            _winchCooldownRemainingSec = 0f;

            BroadcastShipStateWithMetadata(RedShipState, _redShip, mastSnapped: false);
            BroadcastShipStateWithMetadata(BlueShipState, _blueShip, mastSnapped: false);
        }

        /// <summary>
        /// Single-flagship Team 1 spawner for RagnarokArmada co-op naval horde survival.
        /// Mounts 3 auto-reloading broadside Catapults and Yardarm GrapplingPoint with no
        /// self-detonating below-deck Powder Keg.
        /// </summary>
        public static void SpawnArmadaFlagshipServer(Vector3 oceanCenter, FloodShipClass shipClass, FloodBalanceData balance)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return;
            }

            CleanupFleetServer();

            _oceanCenter = new Vector3(
                oceanCenter.x,
                oceanCenter.y >= 25f ? oceanCenter.y : OceanSeaLevelY,
                oceanCenter.z);
            _activeShipClass = shipClass;

            RedShipState = CreateInitialShipZoneState(RedTeamId, shipClass, balance);
            // Co-op endurance hull boost (+15%) and disable powder-keg self-sabotage in co-op Armada.
            RedShipState.HullMaxHp = Mathf.Round(RedShipState.HullMaxHp * 1.15f);
            RedShipState.HullHp = RedShipState.HullMaxHp;
            RedShipState.PowderKegHp = 0f;
            RedShipState.PowderKegIntact = false;
            BlueShipState = null;

            Vector3 flagshipPos = new Vector3(_oceanCenter.x, OceanSeaLevelY, _oceanCenter.z);
            Quaternion flagshipRot = Quaternion.Euler(0f, 90f, 0f);

            _syncedRedDeckSpawn = flagshipPos + (flagshipRot * GetDeckSpawnLocalOffset(shipClass));
            _syncedBlueDeckSpawn = _syncedRedDeckSpawn;
            _hasSyncedClientArena = true;

            _redShip = SpawnTeamShip(RedTeamId, shipClass, flagshipPos, flagshipRot);
            _blueShip = null;

            if (_redShip != null)
            {
                MountBroadsideCatapults(RedTeamId, _redShip, shipClass, forceThreeArmadaMounts: true);
                EnsureYardarmGrappleAnchor(RedTeamId, _redShip, balance);
            }

            IsDrakkarMatchActive = true;
            IsSingleFlagshipMode = true;
            IsMaelstromActive = false;
            _activeMaelstromRadius = balance != null && balance.MaelstromRadiusMeters > 1f
                ? balance.MaelstromRadiusMeters
                : 55f;
            _activeWinchForce = balance != null && balance.HarpoonWinchForce > 0f
                ? balance.HarpoonWinchForce
                : 18500f;
            _winchCooldownRemainingSec = 0f;

            BroadcastShipStateWithMetadata(RedShipState, _redShip, mastSnapped: false);
        }

        public static bool HasControllingPlayer(int teamId)
        {
            Ship ship = ResolveLiveShipForTeam(teamId);
            return ship != null && ship.HaveControllingPlayer();
        }

        public static void ApplyClientOceanArena(Vector3 oceanCenter, Vector3 redSpawn, Vector3 blueSpawn)
        {
            if (oceanCenter.sqrMagnitude > 0.01f)
            {
                _oceanCenter = new Vector3(
                    oceanCenter.x,
                    oceanCenter.y >= 25f ? oceanCenter.y : OceanSeaLevelY,
                    oceanCenter.z);
            }

            if (redSpawn.sqrMagnitude > 0.01f)
            {
                _syncedRedDeckSpawn = redSpawn;
                _hasSyncedClientArena = true;
            }

            if (blueSpawn.sqrMagnitude > 0.01f)
            {
                _syncedBlueDeckSpawn = blueSpawn;
                _hasSyncedClientArena = true;
            }
        }

        public static void SetAiShipControlInput(int teamId, float steerInput, int sailStage)
        {
            var ctrl = new AiControlState
            {
                Active = true,
                SteerInput = Mathf.Clamp(steerInput, -1f, 1f),
                SailStage = Mathf.Clamp(sailStage, -1, 3),
                LastUpdatedTime = Time.time
            };

            if (teamId == RedTeamId)
            {
                _redAiControl = ctrl;
            }
            else if (teamId == BlueTeamId)
            {
                _blueAiControl = ctrl;
            }
        }

        public static bool TryFireAiBroadsideCatapult(int teamId, bool starboard, Vector3 aimWorldPos)
        {
            if (!IsDrakkarMatchActive || ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return false;
            }

            MountedCatapult chosen = null;
            MountedCatapult fallback = null;

            for (int i = 0; i < MountedCatapults.Count; i++)
            {
                MountedCatapult mount = MountedCatapults[i];
                if (mount == null || mount.TeamId != teamId || mount.Catapult == null || mount.ParentShip == null)
                {
                    continue;
                }

                if (mount.Catapult.m_loadedItem == null || mount.Catapult.m_armAnimTime > 0f)
                {
                    continue;
                }

                bool isStarboard = mount.LocalPosition.x >= 0.05f;
                bool isPort = mount.LocalPosition.x <= -0.05f;

                if ((starboard && isStarboard) || (!starboard && isPort))
                {
                    chosen = mount;
                    break;
                }

                if (fallback == null)
                {
                    fallback = mount;
                }
            }

            MountedCatapult target = chosen ?? fallback;
            if (target == null || target.Catapult == null)
            {
                return false;
            }

            if (aimWorldPos.sqrMagnitude > 0.01f && target.ParentShip != null)
            {
                Vector3 toAim = aimWorldPos - target.Catapult.transform.position;
                toAim.y = 0f;
                if (toAim.sqrMagnitude > 1.0f)
                {
                    Quaternion desiredWorldRot = Quaternion.LookRotation(toAim.normalized, Vector3.up);
                    target.Catapult.transform.rotation = desiredWorldRot;
                    if (target.NetView != null && target.NetView.IsValid())
                    {
                        ZDO zdo = target.NetView.GetZDO();
                        if (zdo != null)
                        {
                            zdo.SetRotation(desiredWorldRot);
                        }
                    }
                }
            }

            target.Catapult.Shoot();
            return true;
        }

        public static bool TryGetShipTransform(int teamId, out Vector3 pos, out Vector3 forward)
        {
            Ship ship = ResolveLiveShipForTeam(teamId);
            if (ship != null)
            {
                pos = ship.transform.position;
                forward = ship.transform.forward;
                return true;
            }

            pos = Vector3.zero;
            forward = Vector3.forward;
            return false;
        }

        public static void RegisterHarpoonWinchServer(int teamA, int teamB, Vector3 hitWorldPos)
        {
            TryRegisterHarpoonWinchServer(teamA, teamB, hitWorldPos);
        }

        public static bool TryRegisterHarpoonWinchServer(int teamA, int teamB, Vector3 hitWorldPos)
        {
            if (!IsDrakkarMatchActive || ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return false;
            }

            if (_winchCooldownRemainingSec > 0f)
            {
                return false;
            }

            if (teamA == teamB || (teamA != RedTeamId && teamA != BlueTeamId) || (teamB != RedTeamId && teamB != BlueTeamId))
            {
                return false;
            }

            FloodBalanceData balance = FloodBalanceConfig.Current;
            if (balance != null && !balance.EnableYardarmGrappleAndHarpoonWinch)
            {
                return false;
            }

            float duration = balance != null && balance.HarpoonWinchDurationSec > 0f
                ? balance.HarpoonWinchDurationSec
                : 10f;

            _winchActive = true;
            _winchTeamA = teamA;
            _winchTeamB = teamB;
            _winchRemainingSec = duration;
            _winchCooldownRemainingSec = HarpoonWinchCooldownSec;
            _activeWinchForce = balance != null && balance.HarpoonWinchForce > 0f
                ? balance.HarpoonWinchForce
                : 18500f;
            _winchHitWorldPos = hitWorldPos;

            if (!GUIManager.IsHeadless())
            {
                FloodSpatialAudioVfx.SpawnLocalEffect("sfx_ship_impact", hitWorldPos, Quaternion.identity, 3.0f);
            }

            BroadcastHazardStateServer();
            return true;
        }

        public static void SyncHazardStateToClientsServer(bool maelstromActive, FloodBalanceData balance)
        {
            if (!IsDrakkarMatchActive || ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return;
            }

            IsMaelstromActive = maelstromActive;
            if (balance != null)
            {
                if (balance.MaelstromRadiusMeters > 1f)
                {
                    _activeMaelstromRadius = balance.MaelstromRadiusMeters;
                }

                if (balance.HarpoonWinchForce > 0f)
                {
                    _activeWinchForce = balance.HarpoonWinchForce;
                }
            }

            BroadcastHazardStateServer();
        }

        public static void DeactivateMaelstromAndWinchServer()
        {
            bool changed = IsMaelstromActive || _winchActive;
            IsMaelstromActive = false;
            _winchActive = false;
            _winchRemainingSec = 0f;
            DestroyWinchLineVisual();

            if (changed && IsDrakkarMatchActive && ZNet.instance != null && ZNet.instance.IsServer())
            {
                BroadcastHazardStateServer();
            }
        }

        public static void GetSyncedHazardParams(
            out bool maelstromActive,
            out float maelstromRadius,
            out bool winchActive,
            out int winchTeamA,
            out int winchTeamB,
            out float winchRemainingSec,
            out float winchForce)
        {
            maelstromActive = IsMaelstromActive;
            maelstromRadius = _activeMaelstromRadius;
            winchActive = _winchActive;
            winchTeamA = _winchTeamA;
            winchTeamB = _winchTeamB;
            winchRemainingSec = _winchRemainingSec;
            winchForce = _activeWinchForce;
        }

        public static void ApplySyncedHazardState(
            bool maelstromActive,
            float maelstromRadius,
            bool winchActive,
            int winchTeamA,
            int winchTeamB,
            float winchRemainingSec,
            float winchForce)
        {
            if (ZNet.instance != null && ZNet.instance.IsServer())
            {
                return;
            }

            IsMaelstromActive = maelstromActive;
            if (maelstromRadius > 1f)
            {
                _activeMaelstromRadius = maelstromRadius;
            }

            _winchActive = winchActive && winchRemainingSec > 0f;
            _winchTeamA = winchTeamA;
            _winchTeamB = winchTeamB;
            _winchRemainingSec = Mathf.Max(0f, winchRemainingSec);
            if (winchForce > 0f)
            {
                _activeWinchForce = winchForce;
            }

            if (!_winchActive)
            {
                DestroyWinchLineVisual();
            }
        }

        public static void TickMaelstromAndWinchServer(
            float dt,
            bool maelstromEnabled,
            float maelstromRadius,
            float eyeRadius,
            float eyeCrushDps,
            float winchForce)
        {
            if (!IsDrakkarMatchActive || ZNet.instance == null || !ZNet.instance.IsServer() || dt <= 0f)
            {
                IsMaelstromActive = false;
                return;
            }

            bool prevMaelstrom = IsMaelstromActive;
            bool prevWinch = _winchActive;

            IsMaelstromActive = maelstromEnabled;
            if (maelstromRadius > 1f)
            {
                _activeMaelstromRadius = maelstromRadius;
            }

            if (winchForce > 0f)
            {
                _activeWinchForce = winchForce;
            }

            if (maelstromEnabled && maelstromRadius > 1f)
            {
                _maelstromSyncAccum += dt;
                bool allowBroadcast = _maelstromSyncAccum >= MaelstromBroadcastIntervalSec;
                if (allowBroadcast)
                {
                    _maelstromSyncAccum = 0f;
                }

                ApplyMaelstromToShipServer(RedTeamId, _redShip, RedShipState, dt, maelstromRadius, eyeRadius, eyeCrushDps, allowBroadcast);
                ApplyMaelstromToShipServer(BlueTeamId, _blueShip, BlueShipState, dt, maelstromRadius, eyeRadius, eyeCrushDps, allowBroadcast);
            }

            if (_winchActive)
            {
                _winchRemainingSec -= dt;
                Ship shipA = ResolveLiveShipForTeam(_winchTeamA);
                Ship shipB = ResolveLiveShipForTeam(_winchTeamB);
                ShipZoneState stateA = GetStateForTeam(_winchTeamA);
                ShipZoneState stateB = GetStateForTeam(_winchTeamB);

                if (_winchRemainingSec <= 0f ||
                    shipA == null || shipB == null ||
                    stateA == null || stateA.IsSunk ||
                    stateB == null || stateB.IsSunk)
                {
                    _winchActive = false;
                    _winchRemainingSec = 0f;
                    DestroyWinchLineVisual();
                }
            }

            if (prevMaelstrom != IsMaelstromActive || prevWinch != _winchActive)
            {
                BroadcastHazardStateServer();
            }
        }

        public static void TickServer(float dt, FloodBalanceData balance)
        {
            if (!IsDrakkarMatchActive || ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return;
            }

            float reloadSec = balance != null && balance.CatapultReloadSec > 0f
                ? balance.CatapultReloadSec
                : 6.0f;
            if (IsSingleFlagshipMode)
            {
                reloadSec = Mathf.Min(reloadSec, 5.0f);
            }

            // Keep mounted Catapults kinematically anchored to their ships (preserving recoil kickback) and auto-reload BombSiege.
            for (int i = MountedCatapults.Count - 1; i >= 0; i--)
            {
                MountedCatapult mount = MountedCatapults[i];
                if (mount == null || mount.Catapult == null || mount.ParentShip == null)
                {
                    MountedCatapults.RemoveAt(i);
                    continue;
                }

                Transform shipTr = mount.ParentShip.transform;
                ComputeCatapultRecoilPose(shipTr, mount.LocalPosition, mount.LocalRotation, mount.RecoilTimer, out Vector3 worldPos, out Quaternion worldRot);

                EnsureKinematicMountLocked(mount.Body, mount.SyncTransform, disableGravity: true);

                mount.Catapult.transform.SetPositionAndRotation(worldPos, worldRot);

                if (mount.NetView != null && mount.NetView.IsValid())
                {
                    ZDO zdo = mount.NetView.GetZDO();
                    if (zdo != null)
                    {
                        zdo.SetPosition(worldPos);
                        zdo.SetRotation(worldRot);
                    }
                }

                TickCatapultAutoReload(mount, dt, reloadSec);
            }

            // Keep below-deck Powder Kegs anchored inside their ship hold.
            for (int i = MountedPowderKegs.Count - 1; i >= 0; i--)
            {
                MountedPowderKeg keg = MountedPowderKegs[i];
                if (keg == null || keg.RootObject == null || keg.ParentShip == null)
                {
                    MountedPowderKegs.RemoveAt(i);
                    continue;
                }

                Transform shipTr = keg.ParentShip.transform;
                Vector3 worldPos = shipTr.TransformPoint(keg.LocalPosition);
                Quaternion worldRot = shipTr.rotation * keg.LocalRotation;

                keg.RootObject.transform.SetPositionAndRotation(worldPos, worldRot);
                if (keg.NetView != null && keg.NetView.IsValid())
                {
                    ZDO zdo = keg.NetView.GetZDO();
                    if (zdo != null)
                    {
                        zdo.SetPosition(worldPos);
                        zdo.SetRotation(worldRot);
                    }
                }
            }

            if (_winchCooldownRemainingSec > 0f)
            {
                _winchCooldownRemainingSec = Mathf.Max(0f, _winchCooldownRemainingSec - dt);
            }

            CheckShipBoundariesAndIntegrity(RedTeamId, _redShip, RedShipState);
            CheckShipBoundariesAndIntegrity(BlueTeamId, _blueShip, BlueShipState);

            if (!GUIManager.IsHeadless())
            {
                TickClient(dt);
            }
        }

        public static void TickClient(float dt)
        {
            if (GUIManager.IsHeadless())
            {
                return;
            }

            int frame = Time.frameCount;
            if (_lastClientVisualFrame == frame)
            {
                return;
            }

            _lastClientVisualFrame = frame;

            bool isServer = ZNet.instance != null && ZNet.instance.IsServer();
            if (!isServer && _winchActive && dt > 0f)
            {
                _winchRemainingSec -= dt;
                if (_winchRemainingSec <= 0f)
                {
                    _winchActive = false;
                    _winchRemainingSec = 0f;
                }
            }

            FloodBalanceData balance = FloodBalanceConfig.Current;
            float maelstromRadius = _activeMaelstromRadius > 1f
                ? _activeMaelstromRadius
                : (balance != null && balance.MaelstromRadiusMeters > 1f ? balance.MaelstromRadiusMeters : 55f);

            bool shouldShowMaelstrom = IsDrakkarMatchActive &&
                                       IsMaelstromActive &&
                                       _oceanCenter.sqrMagnitude > 0.01f;

            if (shouldShowMaelstrom)
            {
                EnsureMaelstromVortexVisual(maelstromRadius);
                UpdateMaelstromSplashRing(dt, maelstromRadius);
            }
            else if (_maelstromVortexRoot != null)
            {
                DestroyMaelstromVortexVisual();
            }

            if (_winchActive)
            {
                Ship shipA = ResolveLiveShipForTeam(_winchTeamA);
                Ship shipB = ResolveLiveShipForTeam(_winchTeamB);
                if (shipA != null && shipB != null)
                {
                    UpdateWinchLineVisual(
                        shipA.transform.TransformPoint(new Vector3(0f, 1.8f, 0f)),
                        shipB.transform.TransformPoint(new Vector3(0f, 1.8f, 0f)));
                }
                else
                {
                    DestroyWinchLineVisual();
                }
            }
            else if (_winchLineObject != null)
            {
                DestroyWinchLineVisual();
            }
        }

        public static void ApplyShipHitServer(
            int shipTeamId,
            Vector3 worldHitPoint,
            float damage,
            string attackerPeerId,
            out bool kegDetonated,
            out bool shipSunk)
        {
            kegDetonated = false;
            shipSunk = false;

            if (!IsDrakkarMatchActive || ZNet.instance == null || !ZNet.instance.IsServer() || damage <= 0f)
            {
                return;
            }

            ShipZoneState state = GetStateForTeam(shipTeamId);
            if (state == null || state.IsSunk)
            {
                return;
            }

            Ship ship = GetShipForTeam(shipTeamId);
            FloodShipZone zone = ClassifyHitZone(shipTeamId, ship, state, worldHitPoint);
            int prevMastStages = state.MastStagesRemaining;

            state.ApplyZoneDamage(zone, damage, out kegDetonated, out shipSunk);
            bool mastSnapped = state.MastStagesRemaining < prevMastStages;

            if (kegDetonated)
            {
                HandlePowderKegDetonationServer(shipTeamId, attackerPeerId, worldHitPoint);
            }

            if (shipSunk)
            {
                HandleShipSunkServer(shipTeamId, attackerPeerId);
            }

            BroadcastShipStateWithMetadata(state, ship, mastSnapped);
        }

        public static bool TryCompletePlankRepairServer(int teamId, FloodBalanceData balance)
        {
            if (!IsDrakkarMatchActive || ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return false;
            }

            ShipZoneState state = GetStateForTeam(teamId);
            if (state == null || state.IsSunk || state.HullHp <= 0f)
            {
                return false;
            }

            float hullFrac = balance != null && balance.PlankRepairHullFraction > 0f
                ? balance.PlankRepairHullFraction
                : 0.12f;
            float rudderFrac = balance != null && balance.PlankRepairRudderFraction > 0f
                ? balance.PlankRepairRudderFraction
                : 0.20f;
            if (IsSingleFlagshipMode)
            {
                hullFrac = Mathf.Max(hullFrac, 0.14f);
                rudderFrac = Mathf.Max(rudderFrac, 0.25f);
            }

            state.ApplyPlankRepair(hullFrac, rudderFrac);

            BroadcastShipStateWithMetadata(state, GetShipForTeam(teamId), mastSnapped: false);
            return true;
        }

        public static Vector3 GetTeamDeckSpawn(int teamId)
        {
            int effectiveTeam = IsSingleFlagshipMode ? RedTeamId : teamId;
            Vector3 deckLocalOffset = GetDeckSpawnLocalOffset(_activeShipClass);
            Ship ship = ResolveLiveShipForTeam(effectiveTeam);
            if (ship != null)
            {
                return ship.transform.TransformPoint(deckLocalOffset);
            }

            if (_hasSyncedClientArena)
            {
                if (effectiveTeam == RedTeamId && _syncedRedDeckSpawn.sqrMagnitude > 0.01f)
                {
                    return _syncedRedDeckSpawn;
                }

                if (effectiveTeam == BlueTeamId && _syncedBlueDeckSpawn.sqrMagnitude > 0.01f)
                {
                    return _syncedBlueDeckSpawn;
                }
            }

            if (IsSingleFlagshipMode)
            {
                return new Vector3(_oceanCenter.x, OceanSeaLevelY + deckLocalOffset.y, _oceanCenter.z);
            }

            float offsetX = effectiveTeam == RedTeamId ? -FleetHalfSeparationMeters : FleetHalfSeparationMeters;
            return new Vector3(_oceanCenter.x + offsetX, OceanSeaLevelY + deckLocalOffset.y, _oceanCenter.z);
        }

        public static void ApplySyncedZoneState(ShipZoneState state)
        {
            if (state == null)
            {
                return;
            }

            _activeShipClass = state.ShipClass;

            if (state.OceanCenterX != 0f || state.OceanCenterZ != 0f)
            {
                _oceanCenter = new Vector3(
                    state.OceanCenterX,
                    state.OceanCenterY >= 25f ? state.OceanCenterY : OceanSeaLevelY,
                    state.OceanCenterZ);
            }

            if (state.ShipPosX != 0f || state.ShipPosZ != 0f)
            {
                Vector3 deckOffset = GetDeckSpawnLocalOffset(state.ShipClass);
                Vector3 deckPos = new Vector3(state.ShipPosX, state.ShipPosY + deckOffset.y, state.ShipPosZ);
                if (state.TeamId == RedTeamId)
                {
                    _syncedRedDeckSpawn = deckPos;
                    _hasSyncedClientArena = true;
                }
                else if (state.TeamId == BlueTeamId)
                {
                    _syncedBlueDeckSpawn = deckPos;
                    _hasSyncedClientArena = true;
                }
            }

            if (state.TeamId == RedTeamId)
            {
                RedShipState = state;
                IsDrakkarMatchActive = true;
            }
            else if (state.TeamId == BlueTeamId)
            {
                BlueShipState = state;
                IsDrakkarMatchActive = true;
            }

            if (state.MastSnapped && !GUIManager.IsHeadless())
            {
                Ship liveShip = ResolveLiveShipForTeam(state.TeamId);
                Vector3 mastWorldPos = liveShip != null
                    ? liveShip.transform.TransformPoint(new Vector3(0f, 4.2f, 0f))
                    : new Vector3(state.ShipPosX, state.ShipPosY + 4.2f, state.ShipPosZ);
                FloodSpatialAudioVfx.PlayDrakkarMastSnap(mastWorldPos);
            }
        }

        public static void CleanupFleetServer()
        {
            for (int i = MountedCatapults.Count - 1; i >= 0; i--)
            {
                MountedCatapult mount = MountedCatapults[i];
                if (mount != null && mount.Catapult != null)
                {
                    DestroyNetworkedObject(mount.Catapult.gameObject, mount.NetView);
                }
            }

            MountedCatapults.Clear();

            for (int i = MountedPowderKegs.Count - 1; i >= 0; i--)
            {
                MountedPowderKeg keg = MountedPowderKegs[i];
                if (keg != null && keg.RootObject != null)
                {
                    DestroyNetworkedObject(keg.RootObject, keg.NetView);
                }
            }

            MountedPowderKegs.Clear();
            ClientCachedMounts.Clear();

            if (_redYardarmAnchor != null)
            {
                UnityEngine.Object.Destroy(_redYardarmAnchor);
                _redYardarmAnchor = null;
            }

            if (_blueYardarmAnchor != null)
            {
                UnityEngine.Object.Destroy(_blueYardarmAnchor);
                _blueYardarmAnchor = null;
            }

            if (_redShip != null)
            {
                DestroyNetworkedObject(_redShip.gameObject, _redShip.m_nview);
                _redShip = null;
            }

            if (_blueShip != null)
            {
                DestroyNetworkedObject(_blueShip.gameObject, _blueShip.m_nview);
                _blueShip = null;
            }

            DestroyWinchLineVisual();
            DestroyMaelstromVortexVisual();

            _winchActive = false;
            _winchTeamA = 0;
            _winchTeamB = 0;
            _winchRemainingSec = 0f;
            _winchCooldownRemainingSec = 0f;
            _activeMaelstromRadius = 55f;
            _activeWinchForce = 18500f;
            _redAiControl = default;
            _blueAiControl = default;
            _hasSyncedClientArena = false;
            _syncedRedDeckSpawn = Vector3.zero;
            _syncedBlueDeckSpawn = Vector3.zero;
            _nextClientMountScanTime = 0f;

            RedShipState = null;
            BlueShipState = null;
            IsDrakkarMatchActive = false;
            IsSingleFlagshipMode = false;
            IsMaelstromActive = false;
        }

        public static void ResetClientState()
        {
            DestroyWinchLineVisual();
            DestroyMaelstromVortexVisual();
            ClientCachedMounts.Clear();

            if (_redYardarmAnchor != null)
            {
                UnityEngine.Object.Destroy(_redYardarmAnchor);
                _redYardarmAnchor = null;
            }

            if (_blueYardarmAnchor != null)
            {
                UnityEngine.Object.Destroy(_blueYardarmAnchor);
                _blueYardarmAnchor = null;
            }

            _redShip = null;
            _blueShip = null;
            _winchActive = false;
            _winchTeamA = 0;
            _winchTeamB = 0;
            _winchRemainingSec = 0f;
            _winchCooldownRemainingSec = 0f;
            _hasSyncedClientArena = false;
            _syncedRedDeckSpawn = Vector3.zero;
            _syncedBlueDeckSpawn = Vector3.zero;
            _nextClientMountScanTime = 0f;
            RedShipState = null;
            BlueShipState = null;
            IsDrakkarMatchActive = false;
            IsSingleFlagshipMode = false;
            IsMaelstromActive = false;
        }

        // -----------------------------------------------------------------
        // Harmony Patch 1 — Ship.UpdateControlls(float dt)
        // Verified Valheim 1.0 spelling: UpdateControlls (double 'l').
        // -----------------------------------------------------------------

        [HarmonyPatch(typeof(Ship), nameof(Ship.UpdateControlls), new[] { typeof(float) })]
        [HarmonyPrefix]
        private static void Ship_UpdateControlls_Prefix(Ship __instance, float dt)
        {
            ApplyShipZoneMobilityPenalties(__instance);
        }

        [HarmonyPatch(typeof(Ship), nameof(Ship.UpdateControlls), new[] { typeof(float) })]
        [HarmonyPostfix]
        private static void Ship_UpdateControlls_Postfix(Ship __instance, float dt)
        {
            ApplyShipZoneMobilityPenalties(__instance);
        }

        // -----------------------------------------------------------------
        // Harmony Patch 2 — Ship.CustomFixedUpdate(float fixedDeltaTime)
        // Runs on BOTH server and clients: anchors mounted Catapults, Powder Kegs,
        // and Yardarm GrapplingPoints; enforces 260m boundary & AI rudder/sail on ZDO owner.
        // -----------------------------------------------------------------

        [HarmonyPatch(typeof(Ship), nameof(Ship.CustomFixedUpdate), new[] { typeof(float) })]
        [HarmonyPostfix]
        private static void Ship_CustomFixedUpdate_Postfix(Ship __instance, float fixedDeltaTime)
        {
            if (!IsDrakkarMatchActive || __instance == null || __instance.m_nview == null || !__instance.m_nview.IsValid())
            {
                return;
            }

            ZDO zdo = __instance.m_nview.GetZDO();
            if (zdo == null)
            {
                return;
            }

            int shipTeam = zdo.GetInt(FloodZdoKeys.ShipTeam, 0);
            if (shipTeam != RedTeamId && shipTeam != BlueTeamId)
            {
                return;
            }

            // Cache replicated ship references on clients as well as server.
            if (shipTeam == RedTeamId && _redShip == null)
            {
                _redShip = __instance;
            }
            else if (shipTeam == BlueTeamId && _blueShip == null)
            {
                _blueShip = __instance;
            }

            bool isServer = ZNet.instance != null && ZNet.instance.IsServer();
            Transform shipTr = __instance.transform;

            // Anchor Catapults and Powder Kegs on BOTH server and clients (with recoil animation).
            if (isServer)
            {
                SnapServerMountsToShip(shipTeam, shipTr, fixedDeltaTime);
            }
            else
            {
                SnapClientCachedMountsToShip(shipTeam, shipTr, fixedDeltaTime);
            }

            // Keep Track 4 Yardarm GrapplingPoint synced to ship mast crossbeam.
            FloodBalanceData balance = FloodBalanceConfig.Current;
            SyncYardarmAnchorToShip(shipTeam, __instance, balance);

            // Enforce 260m inward drift boundary, AI helmsman inputs, and Maelstrom/Winch forces on the authoritative ZDO owner.
            if (__instance.m_nview.IsOwner())
            {
                // Guard freshly spawned ocean ships against plunging below Y=30m before WaterVolume streams in on unloaded zones.
                ShipZoneState ownedState = shipTeam == RedTeamId ? RedShipState : BlueShipState;
                bool shipSunk = ownedState != null && ownedState.IsSunk;
                if (!shipSunk && shipTr.position.y < OceanSeaLevelY - 0.8f)
                {
                    Vector3 clampedPos = new Vector3(shipTr.position.x, OceanSeaLevelY, shipTr.position.z);
                    shipTr.position = clampedPos;
                    Rigidbody shipBody = __instance.m_body;
                    if (shipBody != null)
                    {
                        shipBody.position = clampedPos;
                        if (!shipBody.isKinematic && shipBody.linearVelocity.y < 0f)
                        {
                            shipBody.linearVelocity = new Vector3(shipBody.linearVelocity.x, 0f, shipBody.linearVelocity.z);
                        }
                    }
                }

                EnforceOwnerDriftBoundary(__instance);
                ApplyAiHelmsmanControlsIfOwner(shipTeam, __instance);
                ApplyOwnerMaelstromAndWinchForces(shipTeam, __instance);
            }

            if (!GUIManager.IsHeadless())
            {
                TickClient(fixedDeltaTime);
            }
        }

        // -----------------------------------------------------------------
        // Harmony Patch 3 — Catapult.ShootProjectile()
        // Tags spawned projectiles with FloodCatapultProjectileTag for self-hull immunity.
        // -----------------------------------------------------------------

        [HarmonyPatch(typeof(Catapult), nameof(Catapult.ShootProjectile), new Type[0])]
        [HarmonyPostfix]
        private static void Catapult_ShootProjectile_Postfix(Catapult __instance)
        {
            if (!IsDrakkarMatchActive || __instance == null || __instance.m_nview == null || !__instance.m_nview.IsValid())
            {
                return;
            }

            ZDO zdo = __instance.m_nview.GetZDO();
            if (zdo == null)
            {
                return;
            }

            int shipTeam = zdo.GetInt(FloodZdoKeys.ShipTeam, 0);
            if (shipTeam <= 0)
            {
                return;
            }

            Projectile spawned = __instance.m_lastProjectile;
            if (spawned != null)
            {
                TagCatapultProjectile(spawned, shipTeam);
                return;
            }

            // Defensive fallback if m_lastProjectile was cleared before postfix.
            Vector3 origin = __instance.m_shootPoint != null
                ? __instance.m_shootPoint.position
                : __instance.transform.position;

            Projectile[] projectiles = UnityEngine.Object.FindObjectsByType<Projectile>(FindObjectsSortMode.None);
            for (int i = 0; i < projectiles.Length; i++)
            {
                Projectile candidate = projectiles[i];
                if (candidate == null || candidate.GetComponent<FloodCatapultProjectileTag>() != null)
                {
                    continue;
                }

                if ((candidate.transform.position - origin).sqrMagnitude <= 20.25f)
                {
                    TagCatapultProjectile(candidate, shipTeam);
                }
            }
        }

        // -----------------------------------------------------------------
        // Harmony Patch 4 — Catapult.RPC_Shoot(long sender)
        // Kicks mounted Catapult carriage backward 0.55m with 4-deg muzzle hop over 0.55s,
        // spawns zero-ZDO smoke/muzzle flash, and applies broadside hull heel roll on ship owner.
        // -----------------------------------------------------------------

        [HarmonyPatch(typeof(Catapult), nameof(Catapult.RPC_Shoot), new[] { typeof(long) })]
        [HarmonyPostfix]
        private static void Catapult_RPC_Shoot_Postfix(Catapult __instance, long sender)
        {
            if (!IsDrakkarMatchActive || __instance == null || __instance.m_nview == null || !__instance.m_nview.IsValid())
            {
                return;
            }

            ZDO zdo = __instance.m_nview.GetZDO();
            if (zdo == null || !zdo.GetBool(FloodZdoKeys.ShipCatapult, false))
            {
                return;
            }

            int shipTeam = zdo.GetInt(FloodZdoKeys.ShipTeam, 0);
            if (shipTeam != RedTeamId && shipTeam != BlueTeamId)
            {
                return;
            }

            Ship parentShip = null;

            // Server-tracked mounted catapult recoil kickback
            for (int i = 0; i < MountedCatapults.Count; i++)
            {
                MountedCatapult mount = MountedCatapults[i];
                if (mount != null && mount.Catapult == __instance)
                {
                    mount.RecoilTimer = CatapultRecoilDurationSec;
                    parentShip = mount.ParentShip;
                    break;
                }
            }

            // Client-tracked mounted catapult recoil kickback
            bool matchedClient = false;
            for (int i = 0; i < ClientCachedMounts.Count; i++)
            {
                ClientCachedMount cached = ClientCachedMounts[i];
                if (cached != null && !cached.IsPowderKeg &&
                    (cached.Catapult == __instance || cached.NetView == __instance.m_nview))
                {
                    cached.RecoilTimer = CatapultRecoilDurationSec;
                    matchedClient = true;
                    break;
                }
            }

            if (!matchedClient && (ZNet.instance == null || !ZNet.instance.IsServer()))
            {
                DiscoverClientMounts();
                for (int i = 0; i < ClientCachedMounts.Count; i++)
                {
                    ClientCachedMount cached = ClientCachedMounts[i];
                    if (cached != null && !cached.IsPowderKeg &&
                        (cached.Catapult == __instance || cached.NetView == __instance.m_nview))
                    {
                        cached.RecoilTimer = CatapultRecoilDurationSec;
                        break;
                    }
                }
            }

            Transform shootTr = __instance.m_shootPoint != null ? __instance.m_shootPoint : __instance.transform;
            Vector3 shootPos = __instance.m_shootPoint != null
                ? __instance.m_shootPoint.position
                : __instance.transform.position + (Vector3.up * 1.1f) + (__instance.transform.forward * 0.6f);
            Vector3 worldMuzzleDir = shootTr.forward;
            if (worldMuzzleDir.sqrMagnitude < 0.0001f)
            {
                worldMuzzleDir = __instance.transform.forward;
            }
            else
            {
                worldMuzzleDir.Normalize();
            }

            // Zero-ZDO muzzle flash & powder smoke puff on non-headless peers
            if (!GUIManager.IsHeadless())
            {
                FloodSpatialAudioVfx.SpawnFirstExistingEffect(
                    CatapultMuzzleVfxCandidates,
                    shootPos,
                    Quaternion.LookRotation(worldMuzzleDir, Vector3.up),
                    1.5f);
            }

            // Broadside hull heel roll impulse on the authoritative Ship ZDO owner
            if (parentShip == null)
            {
                parentShip = ResolveLiveShipForTeam(shipTeam);
            }

            if (parentShip != null &&
                parentShip.m_nview != null &&
                parentShip.m_nview.IsValid() &&
                parentShip.m_nview.IsOwner() &&
                parentShip.m_body != null &&
                !parentShip.m_body.isKinematic)
            {
                parentShip.m_body.AddForceAtPosition(
                    (-worldMuzzleDir * 1400f) + (Vector3.down * 600f),
                    shootPos,
                    ForceMode.Impulse);
            }
        }

        private static void ComputeCatapultRecoilPose(
            Transform shipTr,
            Vector3 localPos,
            Quaternion localRot,
            float recoilTimer,
            out Vector3 worldPos,
            out Quaternion worldRot)
        {
            if (recoilTimer <= 0.0001f)
            {
                worldPos = shipTr.TransformPoint(localPos);
                worldRot = shipTr.rotation * localRot;
                return;
            }

            float elapsed = Mathf.Clamp(CatapultRecoilDurationSec - recoilTimer, 0f, CatapultRecoilDurationSec);
            const float kickPeakSec = 0.09f;
            float factor;
            if (elapsed < kickPeakSec)
            {
                factor = Mathf.Clamp01(elapsed / kickPeakSec);
            }
            else
            {
                float returnT = Mathf.Clamp01((elapsed - kickPeakSec) / (CatapultRecoilDurationSec - kickPeakSec));
                factor = (1f - returnT) * (1f - returnT);
            }

            Vector3 kickLocal = localRot * new Vector3(0f, 0f, -CatapultRecoilDistanceMeters * factor);
            Quaternion hopLocal = Quaternion.Euler(-CatapultMuzzleHopDegrees * factor, 0f, 0f);
            worldPos = shipTr.TransformPoint(localPos + kickLocal);
            worldRot = shipTr.rotation * (localRot * hopLocal);
        }

        private static void TagCatapultProjectile(Projectile proj, int shipTeam)
        {
            if (proj == null || shipTeam <= 0)
            {
                return;
            }

            FloodCatapultProjectileTag tag = proj.GetComponent<FloodCatapultProjectileTag>();
            if (tag == null)
            {
                tag = proj.gameObject.AddComponent<FloodCatapultProjectileTag>();
            }

            tag.SourceShipTeam = shipTeam;
        }

        private static void ApplyShipZoneMobilityPenalties(Ship ship)
        {
            if (!IsDrakkarMatchActive || ship == null || ship.m_nview == null || !ship.m_nview.IsValid())
            {
                return;
            }

            ZDO zdo = ship.m_nview.GetZDO();
            if (zdo == null)
            {
                return;
            }

            int shipTeam = zdo.GetInt(FloodZdoKeys.ShipTeam, 0);
            if (shipTeam == 0)
            {
                return;
            }

            ShipZoneState state = GetStateForTeam(shipTeam);
            if (state == null)
            {
                return;
            }

            // Mast Stage speed cap: Stage 1 destroyed -> Half max; Stage 2 destroyed -> Slow max.
            int maxSpeedStage = state.GetMaxAllowedSpeedStage();
            if (maxSpeedStage <= 0)
            {
                if (ship.m_speed == Ship.Speed.Full || ship.m_speed == Ship.Speed.Half)
                {
                    ship.m_speed = Ship.Speed.Slow;
                }
            }
            else if (maxSpeedStage == 1)
            {
                if (ship.m_speed == Ship.Speed.Full)
                {
                    ship.m_speed = Ship.Speed.Half;
                }
            }

            // Rudder integrity turn-rate cap: <50% -> 0.5x steering, 0% -> 0.25x steering.
            float rudderCap = state.GetRudderMultiplier();
            if (rudderCap < 1.0f)
            {
                ship.m_rudderValue = Mathf.Clamp(ship.m_rudderValue, -rudderCap, rudderCap);
                ship.m_rudder = Mathf.Clamp(ship.m_rudder, -rudderCap, rudderCap);
            }
        }

        private static void SnapServerMountsToShip(int shipTeam, Transform shipTr, float dt)
        {
            for (int i = 0; i < MountedCatapults.Count; i++)
            {
                MountedCatapult mount = MountedCatapults[i];
                if (mount == null || mount.TeamId != shipTeam || mount.Catapult == null)
                {
                    continue;
                }

                if (mount.RecoilTimer > 0f && dt > 0f)
                {
                    mount.RecoilTimer = Mathf.Max(0f, mount.RecoilTimer - dt);
                }

                ComputeCatapultRecoilPose(shipTr, mount.LocalPosition, mount.LocalRotation, mount.RecoilTimer, out Vector3 worldPos, out Quaternion worldRot);
                EnsureKinematicMountLocked(mount.Body, mount.SyncTransform, disableGravity: true);

                mount.Catapult.transform.SetPositionAndRotation(worldPos, worldRot);
            }

            for (int i = 0; i < MountedPowderKegs.Count; i++)
            {
                MountedPowderKeg keg = MountedPowderKegs[i];
                if (keg == null || keg.TeamId != shipTeam || keg.RootObject == null)
                {
                    continue;
                }

                Vector3 worldPos = shipTr.TransformPoint(keg.LocalPosition);
                Quaternion worldRot = shipTr.rotation * keg.LocalRotation;
                keg.RootObject.transform.SetPositionAndRotation(worldPos, worldRot);
            }
        }

        private static void SnapClientCachedMountsToShip(int shipTeam, Transform shipTr, float dt)
        {
            bool foundForTeam = false;
            for (int i = ClientCachedMounts.Count - 1; i >= 0; i--)
            {
                ClientCachedMount cached = ClientCachedMounts[i];
                if (cached == null || cached.NetView == null || !cached.NetView.IsValid())
                {
                    ClientCachedMounts.RemoveAt(i);
                    continue;
                }

                if (cached.TeamId != shipTeam)
                {
                    continue;
                }

                foundForTeam = true;
                if (!cached.IsPowderKeg && cached.RecoilTimer > 0f && dt > 0f)
                {
                    cached.RecoilTimer = Mathf.Max(0f, cached.RecoilTimer - dt);
                }

                Vector3 worldPos;
                Quaternion worldRot;
                if (!cached.IsPowderKeg)
                {
                    ComputeCatapultRecoilPose(shipTr, cached.LocalPosition, cached.LocalRotation, cached.RecoilTimer, out worldPos, out worldRot);
                }
                else
                {
                    worldPos = shipTr.TransformPoint(cached.LocalPosition);
                    worldRot = shipTr.rotation * cached.LocalRotation;
                }

                EnsureKinematicMountLocked(cached.Body, cached.SyncTransform, disableGravity: !cached.IsPowderKeg);

                cached.NetView.transform.SetPositionAndRotation(worldPos, worldRot);
            }

            if (!foundForTeam && Time.time >= _nextClientMountScanTime)
            {
                _nextClientMountScanTime = Time.time + ClientMountScanIntervalSec;
                DiscoverClientMounts();
            }
        }

        private static void DiscoverClientMounts()
        {
            ClientCachedMounts.Clear();
            ZNetView[] views = UnityEngine.Object.FindObjectsByType<ZNetView>(FindObjectsSortMode.None);
            if (views == null || views.Length == 0)
            {
                return;
            }

            int redCatIdx = 0;
            int blueCatIdx = 0;
            GetCatapultMountLayout(_activeShipClass, IsSingleFlagshipMode, out Vector3[] catOffsets, out Quaternion[] catRots);
            Vector3 kegOffset = GetPowderKegLocalOffset(_activeShipClass);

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

                int teamId = zdo.GetInt(FloodZdoKeys.ShipTeam, 0);
                if (teamId != RedTeamId && teamId != BlueTeamId)
                {
                    continue;
                }

                if (zdo.GetBool(FloodZdoKeys.ShipCatapult, false))
                {
                    int idx = teamId == RedTeamId ? redCatIdx++ : blueCatIdx++;
                    int clampedIdx = Math.Min(idx, catOffsets.Length - 1);
                    Rigidbody rb = nview.GetComponent<Rigidbody>();
                    ZSyncTransform zsync = ConfigureKinematicMountPhysics(nview.gameObject, rb, disableGravity: true);

                    ClientCachedMounts.Add(new ClientCachedMount
                    {
                        TeamId = teamId,
                        NetView = nview,
                        Catapult = nview.GetComponent<Catapult>(),
                        Body = rb,
                        SyncTransform = zsync,
                        LocalPosition = catOffsets[clampedIdx],
                        LocalRotation = catRots[clampedIdx],
                        IsPowderKeg = false,
                        RecoilTimer = 0f
                    });
                }
                else if (zdo.GetBool(FloodZdoKeys.PowderKeg, false))
                {
                    Rigidbody rb = nview.GetComponent<Rigidbody>();
                    ZSyncTransform zsync = ConfigureKinematicMountPhysics(nview.gameObject, rb, disableGravity: false);

                    PowderKegMarker marker = nview.GetComponent<PowderKegMarker>();
                    if (marker == null)
                    {
                        marker = nview.gameObject.AddComponent<PowderKegMarker>();
                    }

                    marker.ShipTeamId = teamId;
                    marker.IsIntact = true;

                    ClientCachedMounts.Add(new ClientCachedMount
                    {
                        TeamId = teamId,
                        NetView = nview,
                        Body = rb,
                        SyncTransform = zsync,
                        LocalPosition = kegOffset,
                        LocalRotation = Quaternion.identity,
                        IsPowderKeg = true
                    });
                }
            }
        }

        private static void EnforceOwnerDriftBoundary(Ship ship)
        {
            if (ship == null || ship.m_body == null || ship.m_body.isKinematic || _oceanCenter.sqrMagnitude <= 0.01f)
            {
                return;
            }

            Vector3 pos = ship.transform.position;
            Vector2 horizontalDelta = new Vector2(pos.x - _oceanCenter.x, pos.z - _oceanCenter.z);
            if (horizontalDelta.magnitude > ArenaMaxDriftRadiusMeters)
            {
                Vector3 inwardDir = new Vector3(-horizontalDelta.x, 0f, -horizontalDelta.y).normalized;
                ship.m_body.AddForce(inwardDir * 45f, ForceMode.Acceleration);
            }
        }

        private static void ApplyAiHelmsmanControlsIfOwner(int teamId, Ship ship)
        {
            if (ship == null || ship.HaveControllingPlayer())
            {
                return;
            }

            AiControlState ctrl = teamId == RedTeamId ? _redAiControl : _blueAiControl;
            if (!ctrl.Active || (Time.time - ctrl.LastUpdatedTime) > AiControlStaleTimeoutSec)
            {
                return;
            }

            ShipZoneState state = GetStateForTeam(teamId);
            int maxSpeedStage = state != null ? state.GetMaxAllowedSpeedStage() : 2;
            float rudderCap = state != null ? state.GetRudderMultiplier() : 1.0f;

            float clampedSteer = Mathf.Clamp(ctrl.SteerInput, -1f, 1f) * rudderCap;
            ship.m_rudder = clampedSteer;
            ship.m_rudderValue = clampedSteer;

            Ship.Speed desiredSpeed;
            if (ctrl.SailStage < 0)
            {
                desiredSpeed = Ship.Speed.Back;
            }
            else if (ctrl.SailStage == 0)
            {
                desiredSpeed = Ship.Speed.Stop;
            }
            else if (ctrl.SailStage == 1 || maxSpeedStage <= 0)
            {
                desiredSpeed = Ship.Speed.Slow;
            }
            else if (ctrl.SailStage == 2 || maxSpeedStage == 1)
            {
                desiredSpeed = Ship.Speed.Half;
            }
            else
            {
                desiredSpeed = Ship.Speed.Full;
            }

            ship.m_speed = desiredSpeed;
        }

        // -----------------------------------------------------------------
        // Track 4: Yardarm GrapplingPoint, Maelstrom & Harpoon Winch Helpers
        // -----------------------------------------------------------------

        private static void EnsureYardarmGrappleAnchor(int teamId, Ship ship, FloodBalanceData balance)
        {
            if (ship == null)
            {
                return;
            }

            bool enabled = balance == null || balance.EnableYardarmGrappleAndHarpoonWinch;
            GameObject existing = teamId == RedTeamId ? _redYardarmAnchor : _blueYardarmAnchor;

            if (!enabled)
            {
                if (existing != null)
                {
                    UnityEngine.Object.Destroy(existing);
                    if (teamId == RedTeamId) _redYardarmAnchor = null;
                    else _blueYardarmAnchor = null;
                }

                return;
            }

            float maxLength = balance != null && balance.YardarmGrappleMaxLength > 0f
                ? balance.YardarmGrappleMaxLength
                : 32f;

            if (existing == null)
            {
                existing = new GameObject(teamId == RedTeamId ? "ValheimFlood_RedYardarmGrapple" : "ValheimFlood_BlueYardarmGrapple");
                existing.transform.SetParent(ship.transform, false);
                existing.transform.localPosition = YardarmLocalOffset;
                existing.transform.localRotation = Quaternion.identity;

                GrapplingPoint gp = existing.AddComponent<GrapplingPoint>();
                gp.m_maxLength = maxLength;
                gp.m_pullForce = 22f;
                gp.m_stopOnPoint = false;
                gp.m_jumpOnDone = 8f;
                gp.m_repellingAirControl = 0.7f;
                gp.m_attachPoint = existing.transform;

                if (teamId == RedTeamId)
                {
                    _redYardarmAnchor = existing;
                }
                else
                {
                    _blueYardarmAnchor = existing;
                }
            }
            else
            {
                GrapplingPoint gp = existing.GetComponent<GrapplingPoint>();
                if (gp != null)
                {
                    gp.m_maxLength = maxLength;
                    gp.m_pullForce = 22f;
                    gp.m_stopOnPoint = false;
                }
            }
        }

        private static void SyncYardarmAnchorToShip(int teamId, Ship ship, FloodBalanceData balance)
        {
            EnsureYardarmGrappleAnchor(teamId, ship, balance);
            GameObject anchor = teamId == RedTeamId ? _redYardarmAnchor : _blueYardarmAnchor;
            if (anchor != null && ship != null)
            {
                anchor.transform.position = ship.transform.TransformPoint(YardarmLocalOffset);
            }
        }

        private static void ApplyOwnerMaelstromAndWinchForces(int shipTeam, Ship ship)
        {
            if (ship == null || ship.m_body == null || ship.m_body.isKinematic)
            {
                return;
            }

            ShipZoneState state = GetStateForTeam(shipTeam);
            if (state == null || state.IsSunk)
            {
                return;
            }

            // 1. Maelstrom orbital & inward vortex pull (applied on whichever peer owns ship.m_nview)
            if (IsMaelstromActive && _activeMaelstromRadius > 1f && _oceanCenter.sqrMagnitude > 0.01f)
            {
                Vector3 pos = ship.transform.position;
                float dx = pos.x - _oceanCenter.x;
                float dz = pos.z - _oceanCenter.z;
                float r = Mathf.Sqrt((dx * dx) + (dz * dz));
                if (r <= _activeMaelstromRadius)
                {
                    Vector3 tangent;
                    Vector3 inward;
                    if (r > 0.05f)
                    {
                        float invR = 1f / r;
                        tangent = new Vector3(-dz * invR, 0f, dx * invR);
                        inward = new Vector3(-dx * invR, 0f, -dz * invR);
                    }
                    else
                    {
                        tangent = Vector3.right;
                        inward = Vector3.zero;
                    }

                    bool isCrippled = state.MastStagesRemaining <= 0 || state.RudderHp <= 0.001f;
                    float falloff = Mathf.Clamp01(1f - (r / _activeMaelstromRadius) * 0.45f);
                    Vector3 force = isCrippled
                        ? (tangent * (4.0f * falloff)) + (inward * (2.2f * 2.8f * falloff))
                        : (tangent * (8.5f * falloff)) + (inward * (2.2f * falloff));
                    ship.m_body.AddForce(force, ForceMode.Acceleration);
                }
            }

            // 2. Harpoon Winch tether pull (applied on whichever peer owns ship.m_nview)
            if (_winchActive && _winchRemainingSec > 0f && _activeWinchForce > 0f &&
                (shipTeam == _winchTeamA || shipTeam == _winchTeamB))
            {
                int otherTeam = shipTeam == _winchTeamA ? _winchTeamB : _winchTeamA;
                Ship otherShip = ResolveLiveShipForTeam(otherTeam);
                ShipZoneState otherState = GetStateForTeam(otherTeam);

                if (otherShip != null && otherState != null && !otherState.IsSunk)
                {
                    Vector3 delta = otherShip.transform.position - ship.transform.position;
                    delta.y = 0f;
                    float dist = delta.magnitude;
                    if (dist > WinchMinSeparationMeters)
                    {
                        Vector3 pullDir = delta / dist;
                        ship.m_body.AddForce(pullDir * _activeWinchForce, ForceMode.Force);
                    }
                }
            }
        }

        private static void ApplyMaelstromToShipServer(
            int teamId,
            Ship ship,
            ShipZoneState state,
            float dt,
            float maelstromRadius,
            float eyeRadius,
            float eyeCrushDps,
            bool allowBroadcast)
        {
            if (ship == null || state == null || state.IsSunk)
            {
                return;
            }

            Vector3 pos = ship.transform.position;
            float dx = pos.x - _oceanCenter.x;
            float dz = pos.z - _oceanCenter.z;
            float r = Mathf.Sqrt((dx * dx) + (dz * dz));
            if (r > maelstromRadius)
            {
                return;
            }

            if (r <= eyeRadius && eyeCrushDps > 0f)
            {
                state.ApplyZoneDamage(FloodShipZone.Hull, eyeCrushDps * dt, out _, out bool shipSunk);
                if (shipSunk)
                {
                    HandleShipSunkServer(teamId, string.Empty);
                    BroadcastShipStateWithMetadata(state, ship, mastSnapped: false);
                }
                else if (allowBroadcast)
                {
                    BroadcastShipStateWithMetadata(state, ship, mastSnapped: false);
                    if (!GUIManager.IsHeadless())
                    {
                        FloodSpatialAudioVfx.SpawnLocalEffect("sfx_ship_impact", pos, Quaternion.identity, 2.5f);
                    }
                }
            }
        }

        private static void BroadcastHazardStateServer()
        {
            if (RedShipState != null)
            {
                BroadcastShipStateWithMetadata(RedShipState, _redShip, mastSnapped: false);
            }
            else if (BlueShipState != null)
            {
                BroadcastShipStateWithMetadata(BlueShipState, _blueShip, mastSnapped: false);
            }
        }

        private static void EnsureMaelstromVortexVisual(float maelstromRadius)
        {
            if (_maelstromVortexRoot != null)
            {
                _maelstromVortexRoot.transform.position = new Vector3(_oceanCenter.x, OceanSeaLevelY + 0.25f, _oceanCenter.z);
                return;
            }

            _maelstromVortexRoot = new GameObject("ValheimFlood_MaelstromVortex");
            _maelstromVortexRoot.transform.position = new Vector3(_oceanCenter.x, OceanSeaLevelY + 0.25f, _oceanCenter.z);

            ParticleSystem ps = _maelstromVortexRoot.AddComponent<ParticleSystem>();
            ParticleSystem.MainModule main = ps.main;
            main.loop = true;
            main.startLifetime = 2.6f;
            main.startSpeed = 1.5f;
            main.startSize = 1.8f;
            main.maxParticles = 240;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.startColor = new Color(0.55f, 0.88f, 1.0f, 0.65f);

            ParticleSystem.EmissionModule emission = ps.emission;
            emission.rateOverTime = 70f;

            ParticleSystem.ShapeModule shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Circle;
            shape.radius = Mathf.Clamp(maelstromRadius, 15f, 80f);
            shape.radiusThickness = 0.75f;

            ParticleSystemRenderer psr = _maelstromVortexRoot.GetComponent<ParticleSystemRenderer>();
            if (psr != null)
            {
                Shader shader = Shader.Find("Particles/Standard Unlit") ?? Shader.Find("Sprites/Default");
                if (shader != null)
                {
                    psr.material = new Material(shader);
                }
            }

            _maelstromVortexComponent = _maelstromVortexRoot.AddComponent<VortexParticles>();
            _maelstromVortexComponent.ps = ps;
            _maelstromVortexComponent.effectOn = true;
            _maelstromVortexComponent.centerOffset = Vector3.zero;
            _maelstromVortexComponent.vortexStrength = 12f;
            _maelstromVortexComponent.pullStrength = 4.5f;
            _maelstromVortexComponent.distanceStrengthFalloff = true;
        }

        private static void UpdateMaelstromSplashRing(float dt, float maelstromRadius)
        {
            _maelstromSplashAccum += dt;
            if (_maelstromSplashAccum < MaelstromSplashIntervalSec)
            {
                return;
            }

            _maelstromSplashAccum = 0f;
            float angleRad = (_maelstromSplashIndex * 55f) * Mathf.Deg2Rad;
            _maelstromSplashIndex++;
            float ringRadius = Mathf.Clamp(maelstromRadius * 0.45f, 8f, 32f);
            Vector3 splashPos = new Vector3(
                _oceanCenter.x + Mathf.Cos(angleRad) * ringRadius,
                OceanSeaLevelY + 0.1f,
                _oceanCenter.z + Mathf.Sin(angleRad) * ringRadius);
            FloodSpatialAudioVfx.SpawnLocalEffect("vfx_water_splash", splashPos, Quaternion.identity, 2.5f);
        }

        private static void DestroyMaelstromVortexVisual()
        {
            if (_maelstromVortexRoot != null)
            {
                UnityEngine.Object.Destroy(_maelstromVortexRoot);
                _maelstromVortexRoot = null;
                _maelstromVortexComponent = null;
            }
        }

        private static void UpdateWinchLineVisual(Vector3 startPos, Vector3 endPos)
        {
            if (_winchLineObject == null)
            {
                _winchLineObject = new GameObject("ValheimFlood_HarpoonWinchTether");
                _winchLineRenderer = _winchLineObject.AddComponent<LineRenderer>();
                _winchLineRenderer.positionCount = 2;
                _winchLineRenderer.startWidth = 0.14f;
                _winchLineRenderer.endWidth = 0.14f;
                _winchLineRenderer.useWorldSpace = true;

                Shader shader = Shader.Find("Sprites/Default") ?? Shader.Find("Unlit/Color");
                if (shader != null)
                {
                    Material mat = new Material(shader);
                    mat.color = new Color(0.88f, 0.76f, 0.48f, 0.95f);
                    _winchLineRenderer.material = mat;
                }

                _winchLineRenderer.startColor = new Color(0.95f, 0.82f, 0.45f, 1f);
                _winchLineRenderer.endColor = new Color(0.95f, 0.82f, 0.45f, 1f);
            }

            if (_winchLineRenderer != null)
            {
                _winchLineRenderer.SetPosition(0, startPos);
                _winchLineRenderer.SetPosition(1, endPos);
            }
        }

        private static void DestroyWinchLineVisual()
        {
            if (_winchLineObject != null)
            {
                UnityEngine.Object.Destroy(_winchLineObject);
                _winchLineObject = null;
                _winchLineRenderer = null;
            }
        }

        // -----------------------------------------------------------------
        // Fleet Spawning, Mounting & Zone Classification Internals
        // -----------------------------------------------------------------

        private static ShipZoneState CreateInitialShipZoneState(
            int teamId,
            FloodShipClass shipClass,
            FloodBalanceData balance)
        {
            bool isKarve = shipClass == FloodShipClass.Karve;

            float hullMax = isKarve
                ? (balance != null && balance.KarveHullHp > 0f ? balance.KarveHullHp : 1200f)
                : (balance != null && balance.DrakkarHullHp > 0f ? balance.DrakkarHullHp : 2500f);

            float mastStageMax = isKarve
                ? (balance != null && balance.KarveMastStageHp > 0f ? balance.KarveMastStageHp : 350f)
                : (balance != null && balance.DrakkarMastStageHp > 0f ? balance.DrakkarMastStageHp : 600f);

            float rudderMax = isKarve
                ? (balance != null && balance.KarveRudderHp > 0f ? balance.KarveRudderHp : 250f)
                : (balance != null && balance.DrakkarRudderHp > 0f ? balance.DrakkarRudderHp : 450f);

            float kegMax = isKarve
                ? (balance != null && balance.KarveKegHp > 0f ? balance.KarveKegHp : 150f)
                : (balance != null && balance.DrakkarKegHp > 0f ? balance.DrakkarKegHp : 200f);

            float kegHullFrac = balance != null && balance.PowderKegHullDamageFraction > 0f
                ? balance.PowderKegHullDamageFraction
                : 0.40f;

            return ShipZoneState.Create(teamId, shipClass, hullMax, mastStageMax, rudderMax, kegMax, kegHullFrac);
        }

        private static Ship SpawnTeamShip(int teamId, FloodShipClass shipClass, Vector3 pos, Quaternion rot)
        {
            if (ZNetScene.instance == null)
            {
                return null;
            }

            string preferredPrefab = shipClass == FloodShipClass.Karve ? "Karve" : "VikingShip_Ashlands";
            GameObject prefab = ZNetScene.instance.GetPrefab(preferredPrefab);
            if (prefab == null && shipClass == FloodShipClass.Drakkar)
            {
                prefab = ZNetScene.instance.GetPrefab("VikingShip");
            }

            if (prefab == null)
            {
                Jotunn.Logger.LogWarning($"[DrakkarShipEngine] Missing ship prefab '{preferredPrefab}'.");
                return null;
            }

            GameObject go = UnityEngine.Object.Instantiate(prefab, pos, rot);
            Ship ship = go.GetComponent<Ship>();
            ZNetView nview = go.GetComponent<ZNetView>();
            if (nview != null && nview.IsValid())
            {
                ZDO zdo = nview.GetZDO();
                if (zdo != null)
                {
                    zdo.Persistent = false;
                    zdo.Set(FloodZdoKeys.RoundPiece, true);
                    zdo.Set(FloodZdoKeys.ShipTeam, teamId);
                }
            }

            return ship;
        }

        private static void GetCatapultMountLayout(
            FloodShipClass shipClass,
            bool forceThreeArmadaMounts,
            out Vector3[] localOffsets,
            out Quaternion[] localRots)
        {
            if (shipClass == FloodShipClass.Karve)
            {
                if (forceThreeArmadaMounts)
                {
                    localOffsets = new[]
                    {
                        new Vector3(1.15f, 0.90f, 0.75f),
                        new Vector3(-1.15f, 0.90f, -0.75f),
                        new Vector3(0.00f, 1.15f, 3.10f)
                    };
                    localRots = new[]
                    {
                        Quaternion.Euler(0f, 90f, 0f),
                        Quaternion.Euler(0f, -90f, 0f),
                        Quaternion.identity
                    };
                }
                else
                {
                    localOffsets = new[]
                    {
                        new Vector3(1.15f, 0.90f, 0.75f),
                        new Vector3(-1.15f, 0.90f, -0.75f)
                    };
                    localRots = new[]
                    {
                        Quaternion.Euler(0f, 90f, 0f),
                        Quaternion.Euler(0f, -90f, 0f)
                    };
                }
            }
            else
            {
                localOffsets = new[]
                {
                    new Vector3(2.15f, 1.35f, 2.50f),
                    new Vector3(-2.15f, 1.35f, -1.00f),
                    new Vector3(0.00f, 1.65f, 6.20f)
                };
                localRots = new[]
                {
                    Quaternion.Euler(0f, 90f, 0f),
                    Quaternion.Euler(0f, -90f, 0f),
                    Quaternion.identity
                };
            }
        }

        private static Vector3 GetPowderKegLocalOffset(FloodShipClass shipClass)
        {
            return shipClass == FloodShipClass.Karve
                ? new Vector3(0f, 0.35f, -2.0f)
                : new Vector3(0f, 0.45f, -4.5f);
        }

        private static ZSyncTransform ConfigureKinematicMountPhysics(GameObject go, Rigidbody rb, bool disableGravity)
        {
            ZSyncTransform zsync = go != null ? go.GetComponent<ZSyncTransform>() : null;
            EnsureKinematicMountLocked(rb, zsync, disableGravity);
            return zsync;
        }

        private static void EnsureKinematicMountLocked(Rigidbody rb, ZSyncTransform zsync, bool disableGravity)
        {
            if (rb != null)
            {
                if (!rb.isKinematic)
                {
                    rb.linearVelocity = Vector3.zero;
                    rb.angularVelocity = Vector3.zero;
                    rb.isKinematic = true;
                }

                if (disableGravity && rb.useGravity)
                {
                    rb.useGravity = false;
                }
            }

            if (zsync != null)
            {
                zsync.m_syncBodyVelocity = false;
                zsync.m_isKinematicBody = true;
                if (disableGravity)
                {
                    zsync.m_useGravity = false;
                }
            }
        }

        private static void MountBroadsideCatapults(int teamId, Ship ship, FloodShipClass shipClass, bool forceThreeArmadaMounts = false)
        {
            if (ship == null || ZNetScene.instance == null)
            {
                return;
            }

            GameObject catPrefab = ZNetScene.instance.GetPrefab("Catapult");
            if (catPrefab == null)
            {
                Jotunn.Logger.LogWarning("[DrakkarShipEngine] Catapult prefab not found in ZNetScene.");
                return;
            }

            GetCatapultMountLayout(shipClass, forceThreeArmadaMounts, out Vector3[] localOffsets, out Quaternion[] localRots);

            for (int i = 0; i < localOffsets.Length; i++)
            {
                Vector3 worldPos = ship.transform.TransformPoint(localOffsets[i]);
                Quaternion worldRot = ship.transform.rotation * localRots[i];

                GameObject catGo = UnityEngine.Object.Instantiate(catPrefab, worldPos, worldRot);
                Catapult cat = catGo.GetComponent<Catapult>();
                ZNetView nview = catGo.GetComponent<ZNetView>();
                Rigidbody rb = catGo.GetComponent<Rigidbody>();
                ZSyncTransform zsync = ConfigureKinematicMountPhysics(catGo, rb, disableGravity: true);

                if (nview != null && nview.IsValid())
                {
                    ZDO zdo = nview.GetZDO();
                    if (zdo != null)
                    {
                        zdo.Persistent = false;
                        zdo.Set(FloodZdoKeys.RoundPiece, true);
                        zdo.Set(FloodZdoKeys.ShipTeam, teamId);
                        zdo.Set(FloodZdoKeys.ShipCatapult, true);
                    }
                }

                var mount = new MountedCatapult
                {
                    TeamId = teamId,
                    ParentShip = ship,
                    Catapult = cat,
                    NetView = nview,
                    Body = rb,
                    SyncTransform = zsync,
                    LocalPosition = localOffsets[i],
                    LocalRotation = localRots[i],
                    ReloadTimer = 0f
                };

                TryLoadBombSiege(mount);
                MountedCatapults.Add(mount);
            }
        }

        private static void MountPowderKeg(int teamId, Ship ship, FloodShipClass shipClass)
        {
            if (ship == null || ZNetScene.instance == null)
            {
                return;
            }

            Vector3 localPos = GetPowderKegLocalOffset(shipClass);
            Quaternion localRot = Quaternion.identity;

            Vector3 worldPos = ship.transform.TransformPoint(localPos);
            Quaternion worldRot = ship.transform.rotation * localRot;

            // FL-4: Prefer WearNTear-backed prefabs (piece_chest_barrel -> wood_stack -> fallback).
            GameObject kegPrefab = ZNetScene.instance.GetPrefab("piece_chest_barrel")
                ?? ZNetScene.instance.GetPrefab("wood_stack")
                ?? ZNetScene.instance.GetPrefab("barrell")
                ?? ZNetScene.instance.GetPrefab("piece_chest_wood");

            if (kegPrefab == null)
            {
                return;
            }

            GameObject kegGo = UnityEngine.Object.Instantiate(kegPrefab, worldPos, worldRot);
            Rigidbody rb = kegGo.GetComponent<Rigidbody>();
            ZSyncTransform zsync = ConfigureKinematicMountPhysics(kegGo, rb, disableGravity: false);

            WearNTear wnt = kegGo.GetComponent<WearNTear>();
            if (wnt != null)
            {
                wnt.m_noSupportWear = true;
                wnt.m_noRoofWear = true;
            }

            PowderKegMarker marker = kegGo.GetComponent<PowderKegMarker>();
            if (marker == null)
            {
                marker = kegGo.AddComponent<PowderKegMarker>();
            }

            marker.ShipTeamId = teamId;
            marker.IsIntact = true;

            ZNetView nview = kegGo.GetComponent<ZNetView>();
            if (nview != null && nview.IsValid())
            {
                ZDO zdo = nview.GetZDO();
                if (zdo != null)
                {
                    zdo.Persistent = false;
                    zdo.Set(FloodZdoKeys.RoundPiece, true);
                    zdo.Set(FloodZdoKeys.ShipTeam, teamId);
                    zdo.Set(FloodZdoKeys.PowderKeg, true);
                }
            }

            MountedPowderKegs.Add(new MountedPowderKeg
            {
                TeamId = teamId,
                ParentShip = ship,
                RootObject = kegGo,
                NetView = nview,
                SyncTransform = zsync,
                Marker = marker,
                LocalPosition = localPos,
                LocalRotation = localRot
            });
        }

        private static void TickCatapultAutoReload(MountedCatapult mount, float dt, float reloadSec)
        {
            Catapult cat = mount.Catapult;
            if (cat == null)
            {
                return;
            }

            if (cat.m_loadedItem != null)
            {
                mount.ReloadTimer = 0f;
                return;
            }

            if (cat.m_armAnimTime > 0f)
            {
                return;
            }

            mount.ReloadTimer += dt;
            if (mount.ReloadTimer >= reloadSec)
            {
                mount.ReloadTimer = 0f;
                TryLoadBombSiege(mount);
            }
        }

        private static void TryLoadBombSiege(MountedCatapult mount)
        {
            if (mount == null || mount.Catapult == null || ObjectDB.instance == null)
            {
                return;
            }

            GameObject ammoPrefab = ObjectDB.instance.GetItemPrefab("BombSiege")
                ?? ObjectDB.instance.GetItemPrefab("BombLava");
            if (ammoPrefab == null)
            {
                return;
            }

            ItemDrop drop = ammoPrefab.GetComponent<ItemDrop>();
            if (drop == null || drop.m_itemData == null)
            {
                return;
            }

            ItemDrop.ItemData ammoData = drop.m_itemData.Clone();
            ammoData.m_dropPrefab = ammoPrefab;
            ammoData.m_stack = 1;

            mount.Catapult.m_loadedItem = ammoData;
            mount.Catapult.m_loadStack = 1;

            if (mount.NetView != null && mount.NetView.IsValid())
            {
                mount.NetView.InvokeRPC(ZNetView.Everybody, "RPC_SetLoadedVisual", ammoPrefab.name);
            }
        }

        private static FloodShipZone ClassifyHitZone(
            int shipTeamId,
            Ship ship,
            ShipZoneState state,
            Vector3 worldHitPoint)
        {
            if (state.PowderKegIntact)
            {
                for (int i = 0; i < MountedPowderKegs.Count; i++)
                {
                    MountedPowderKeg keg = MountedPowderKegs[i];
                    if (keg != null &&
                        keg.TeamId == shipTeamId &&
                        keg.RootObject != null &&
                        (keg.RootObject.transform.position - worldHitPoint).sqrMagnitude <= 2.56f)
                    {
                        return FloodShipZone.PowderKeg;
                    }
                }
            }

            if (ship == null)
            {
                return FloodShipZone.Hull;
            }

            Vector3 localHit = ship.transform.InverseTransformPoint(worldHitPoint);

            // Mast & Sail Rigging vertical cylinder.
            if (localHit.y >= 2.2f && Mathf.Abs(localHit.x) <= 2.5f && Mathf.Abs(localHit.z) <= 3.0f)
            {
                return FloodShipZone.Mast;
            }

            // Stern Rudder Assembly quadrant.
            float rudderThresholdZ = _activeShipClass == FloodShipClass.Karve ? -3.2f : -6.5f;
            if (localHit.z <= rudderThresholdZ)
            {
                return FloodShipZone.Rudder;
            }

            return FloodShipZone.Hull;
        }

        private static void HandlePowderKegDetonationServer(
            int shipTeamId,
            string attackerPeerId,
            Vector3 fallbackPos)
        {
            Vector3 boomPos = fallbackPos;

            for (int i = MountedPowderKegs.Count - 1; i >= 0; i--)
            {
                MountedPowderKeg keg = MountedPowderKegs[i];
                if (keg == null || keg.TeamId != shipTeamId)
                {
                    continue;
                }

                if (keg.RootObject != null)
                {
                    boomPos = keg.RootObject.transform.position;
                }

                if (keg.Marker != null)
                {
                    keg.Marker.IsIntact = false;
                }

                if (keg.RootObject != null)
                {
                    DestroyNetworkedObject(keg.RootObject, keg.NetView);
                }

                MountedPowderKegs.RemoveAt(i);
            }

            // FL-4: Client VFX & local player knockback impulse are executed authoritatively on each client
            // via FloodRpcBus.BroadcastPowderKegBoom -> ApplyPowderKegBoomVisuals.
            OnPowderKegDetonatedServer?.Invoke(shipTeamId, attackerPeerId, boomPos);
        }

        private static void HandleShipSunkServer(int shipTeamId, string attackerPeerId)
        {
            for (int i = MountedCatapults.Count - 1; i >= 0; i--)
            {
                MountedCatapult mount = MountedCatapults[i];
                if (mount != null && mount.TeamId == shipTeamId)
                {
                    if (mount.Catapult != null)
                    {
                        DestroyNetworkedObject(mount.Catapult.gameObject, mount.NetView);
                    }

                    MountedCatapults.RemoveAt(i);
                }
            }

            for (int i = MountedPowderKegs.Count - 1; i >= 0; i--)
            {
                MountedPowderKeg keg = MountedPowderKegs[i];
                if (keg != null && keg.TeamId == shipTeamId)
                {
                    if (keg.RootObject != null)
                    {
                        DestroyNetworkedObject(keg.RootObject, keg.NetView);
                    }

                    MountedPowderKegs.RemoveAt(i);
                }
            }

            Ship ship = GetShipForTeam(shipTeamId);
            if (ship != null)
            {
                DestroyNetworkedObject(ship.gameObject, ship.m_nview);
                if (shipTeamId == RedTeamId)
                {
                    _redShip = null;
                }
                else if (shipTeamId == BlueTeamId)
                {
                    _blueShip = null;
                }
            }

            OnShipSunkServer?.Invoke(shipTeamId, attackerPeerId);
        }

        private static void CheckShipBoundariesAndIntegrity(int teamId, Ship ship, ShipZoneState state)
        {
            if (state == null || state.IsSunk)
            {
                return;
            }

            if (ship == null)
            {
                state.HullHp = 0f;
                state.IsSunk = true;
                HandleShipSunkServer(teamId, string.Empty);
                BroadcastShipStateWithMetadata(state, null, mastSnapped: false);
                return;
            }

            Vector3 pos = ship.transform.position;
            if (pos.y < CapsizedWaterY)
            {
                state.HullHp = 0f;
                state.IsSunk = true;
                HandleShipSunkServer(teamId, string.Empty);
                BroadcastShipStateWithMetadata(state, ship, mastSnapped: false);
                return;
            }

            if (ship.m_nview != null && ship.m_nview.IsValid() && ship.m_nview.IsOwner())
            {
                EnforceOwnerDriftBoundary(ship);
            }
        }

        private static void BroadcastShipStateWithMetadata(ShipZoneState state, Ship ship, bool mastSnapped)
        {
            if (state == null)
            {
                return;
            }

            Vector3 shipPos = ship != null ? ship.transform.position : _oceanCenter;
            state.OceanCenterX = _oceanCenter.x;
            state.OceanCenterY = _oceanCenter.y;
            state.OceanCenterZ = _oceanCenter.z;
            state.ShipPosX = shipPos.x;
            state.ShipPosY = shipPos.y;
            state.ShipPosZ = shipPos.z;
            state.MastSnapped = mastSnapped;

            OnShipZoneStateChangedServer?.Invoke(state);
            state.MastSnapped = false;
        }

        private static ShipZoneState GetStateForTeam(int teamId)
        {
            if (teamId == RedTeamId)
            {
                return RedShipState;
            }

            if (teamId == BlueTeamId)
            {
                return BlueShipState;
            }

            return null;
        }

        private static Ship GetShipForTeam(int teamId)
        {
            if (teamId == RedTeamId)
            {
                return _redShip;
            }

            if (teamId == BlueTeamId)
            {
                return _blueShip;
            }

            return null;
        }

        private static Ship ResolveLiveShipForTeam(int teamId)
        {
            Ship cached = GetShipForTeam(teamId);
            if (cached != null)
            {
                return cached;
            }

            List<Ship> allShips = Ship.s_currentShips;
            if (allShips != null)
            {
                for (int i = 0; i < allShips.Count; i++)
                {
                    Ship candidate = allShips[i];
                    if (candidate == null || candidate.m_nview == null || !candidate.m_nview.IsValid())
                    {
                        continue;
                    }

                    ZDO zdo = candidate.m_nview.GetZDO();
                    if (zdo != null && zdo.GetInt(FloodZdoKeys.ShipTeam, 0) == teamId)
                    {
                        if (teamId == RedTeamId) _redShip = candidate;
                        else if (teamId == BlueTeamId) _blueShip = candidate;
                        return candidate;
                    }
                }
            }

            return null;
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
