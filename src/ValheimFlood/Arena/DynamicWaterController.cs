using System;
using System.Collections.Generic;
using HarmonyLib;
using Jotunn.Managers;
using UnityEngine;
using ValheimFlood.Audio;
using ValheimFlood.Combat;
using ValheimFlood.Core;

namespace ValheimFlood.Arena
{
    /// <summary>
    /// Manages the Sky Basin rising tide elevation, solid invisible safety floor collider,
    /// native sky-altitude swimming via Player.SetLiquidLevel, kinematic [P] Basalt Bomb pads,
    /// client-side animated water plane visuals, and zero-ZDO circling visual Sea Serpents.
    /// All visual/mesh/shader creation is strictly gated behind !GUIManager.IsHeadless().
    /// </summary>
    public static class DynamicWaterController
    {
        public const float DefaultBasaltPadLifetimeSec = 8.0f;
        public const float SuddenTideRiseRateMetersPerSec = 0.25f;
        private const float WaterPlaneSizeMeters = 92f;
        private const float BasinHalfExtentXZ = 48f;
        private const float DunkEventCooldownSec = 6.0f;
        private const float DunkSerpentSteerDurationSec = 4.0f;
        private const int VisualSerpentCount = 2;
        public const float MinVisualSerpentOrbitRadiusMeters = 38.0f;
        private const float MinVisualSerpentBuildBayClearanceMeters = 16.0f;

        private sealed class ActiveBasaltPad
        {
            public ZDOID ZdoId;
            public float RemainingSeconds;
        }

        private struct SlipwayLaunchPiece
        {
            public int PieceId;
            public ZDOID ZdoId;
            public Vector3 InitialPos;
        }

        private static readonly string[] SlipwaySplashVfxCandidates =
        {
            "vfx_water_splash",
            "sfx_water_splash"
        };

        private static readonly List<ActiveBasaltPad> ActiveBasaltPads = new List<ActiveBasaltPad>();
        private static readonly List<GameObject> VisualSerpents = new List<GameObject>();
        private static readonly List<SlipwayLaunchPiece> ActiveSlipwayPieces = new List<SlipwayLaunchPiece>(256);
        private static readonly Dictionary<WaterVolume, float> ModifiedWaterVolumeBaseOffsets =
            new Dictionary<WaterVolume, float>(16);

        private static GameObject _safetyFloor;
        private static GameObject _visualRoot;
        private static GameObject _waterPlane;
        private static Mesh _waterMesh;
        private static Material _waterMaterial;
        private static float _visualClock;
        private static bool _serpentsSpawnAttempted;

        private static bool _slipwayLaunchActive;
        private static float _slipwayLaunchElapsed;
        private static bool _slipwaySplashPlayed;
        private static bool _clientSlipwaySplashPlayed;
        private static RaftStructuralGraph _slipwayLaunchGraph;

        private static bool _droveLocalLiquidLevel;
        private static float _lastDunkEventTime = -999f;
        private static int _localDunkCount;
        private static int _serpentSteerIndex = -1;
        private static Vector2 _serpentSteerTargetXZ;
        private static float _serpentSteerUntilTime;

        public static float CurrentWaterY { get; private set; } = FloodConstants.DryWaterY;

        public static float TargetWaterY { get; private set; } = FloodConstants.DryWaterY;

        public static bool IsFloodActive { get; private set; }

        public static float CurrentRiseRate { get; private set; }

        public static bool IsSkySwimmingActive { get; set; }

        public static bool IsBuildSafetyWarpActive { get; set; }

        public static int LocalPlayerTeamIdForSafetyWarp { get; set; }

        /// <summary>
        /// Fired on the local client (rate-limited per 6.0s) when the local player dunks
        /// below CurrentWaterY - 0.35m inside the Sky Basin: (closestSerpentPos, isRepeatOrLowHp).
        /// </summary>
        public static event Action<Vector3, bool> OnLocalPlayerDunkedInWater;

        public static Vector3 GetWaterAudioPosition()
        {
            Vector3 origin = FloodBasinManager.BasinOrigin;
            return new Vector3(origin.x, CurrentWaterY, origin.z);
        }

        public static void EnsureBasinSafetyFloor()
        {
            // In real-ocean Coastal Harbor / OpenWorldCoast mode (Y < 5400m), Valheim's native WaterVolume
            // and seabed handle swimming and collisions — never spawn an artificial sky safety floor.
            if (FloodBasinManager.IsCoastalOceanMode)
            {
                DestroyBasinSafetyFloor();
                return;
            }

            Vector3 origin = FloodBasinManager.BasinOrigin;
            Vector3 floorPos = new Vector3(origin.x, origin.y - 0.5f, origin.z);

            if (_safetyFloor == null)
            {
                _safetyFloor = new GameObject("ValheimFlood_BasinSafetyFloor");
                int pieceLayer = LayerMask.NameToLayer("piece");
                _safetyFloor.layer = pieceLayer >= 0 ? pieceLayer : 0;

                BoxCollider box = _safetyFloor.AddComponent<BoxCollider>();
                box.size = new Vector3(96f, 1.0f, 96f);
                box.center = Vector3.zero;
                box.isTrigger = false;
            }

            _safetyFloor.transform.SetPositionAndRotation(floorPos, Quaternion.identity);
            if (!_safetyFloor.activeSelf)
            {
                _safetyFloor.SetActive(true);
            }
        }

        public static void DestroyBasinSafetyFloor()
        {
            if (_safetyFloor != null)
            {
                UnityEngine.Object.Destroy(_safetyFloor);
                _safetyFloor = null;
            }
        }

        public static void ResetToDry()
        {
            float dryY = FloodBasinManager.DryWaterWorldY;
            CurrentWaterY = dryY;
            TargetWaterY = dryY;
            CurrentRiseRate = 0f;
            IsFloodActive = false;
            IsSkySwimmingActive = false;

            if (ZNet.instance != null && ZNet.instance.IsServer() && ZDOMan.instance != null && ActiveBasaltPads.Count > 0)
            {
                long sessionId = ZDOMan.GetSessionID();
                for (int i = 0; i < ActiveBasaltPads.Count; i++)
                {
                    ZDO zdo = ZDOMan.instance.GetZDO(ActiveBasaltPads[i].ZdoId);
                    if (zdo != null && zdo.IsValid())
                    {
                        FloodBasinManager.DestroyZdoAndDetachInstance(zdo, sessionId);
                    }
                }
            }

            ActiveBasaltPads.Clear();
            CancelCoastalSlipwayLaunch();
            RestoreModifiedWaterVolumes();
            ResetLocalSwimmingAndDunkState();
            DestroyWaterVisualObjectsOnly();

            if (!FloodBasinManager.IsSkyBasinActive && !IsBuildSafetyWarpActive)
            {
                DestroyBasinSafetyFloor();
            }
        }

        /// <summary>
        /// Snapshots all surviving vf_raft_piece ZDOs on the server and smoothly launches them down
        /// from CoastalBuildDeckWorldY (32.2m) to CoastalRaftLaunchTargetWorldY (30.65m) over 2.2s
        /// so bottom raft planks kiss Valheim's real Y = 30.0m rolling Gerstner waves.
        /// </summary>
        public static void BeginCoastalSlipwayLaunchServer(
            RaftStructuralGraph graph,
            Dictionary<int, ZDOID> raftPieceZdosById)
        {
            CancelCoastalSlipwayLaunch();

            if (!FloodBasinManager.IsCoastalOceanMode ||
                ZNet.instance == null ||
                !ZNet.instance.IsServer() ||
                ZDOMan.instance == null)
            {
                return;
            }

            var seen = new HashSet<ZDOID>();
            if (raftPieceZdosById != null)
            {
                foreach (KeyValuePair<int, ZDOID> kvp in raftPieceZdosById)
                {
                    if (kvp.Value.IsNone() || !seen.Add(kvp.Value))
                    {
                        continue;
                    }

                    if (DrakkarShipEngine.IsPieceAnchoredToSailingChassis(kvp.Value))
                    {
                        continue;
                    }

                    ZDO zdo = ZDOMan.instance.GetZDO(kvp.Value);
                    if (zdo == null || !zdo.IsValid())
                    {
                        continue;
                    }

                    ActiveSlipwayPieces.Add(new SlipwayLaunchPiece
                    {
                        PieceId = kvp.Key,
                        ZdoId = kvp.Value,
                        InitialPos = zdo.GetPosition()
                    });
                }
            }

            foreach (ZDO zdo in ZDOMan.instance.m_objectsByID.Values)
            {
                if (zdo == null || !zdo.IsValid() || !zdo.GetBool(FloodZdoKeys.RaftPiece, false))
                {
                    continue;
                }

                if (!seen.Add(zdo.m_uid))
                {
                    continue;
                }

                if (DrakkarShipEngine.IsPieceAnchoredToSailingChassis(zdo.m_uid))
                {
                    continue;
                }

                ActiveSlipwayPieces.Add(new SlipwayLaunchPiece
                {
                    PieceId = zdo.GetInt(FloodZdoKeys.PieceId, 0),
                    ZdoId = zdo.m_uid,
                    InitialPos = zdo.GetPosition()
                });
            }

            if (ActiveSlipwayPieces.Count > 0)
            {
                _slipwayLaunchActive = true;
                _slipwayLaunchElapsed = 0f;
                _slipwaySplashPlayed = false;
                _slipwayLaunchGraph = graph;
            }
        }

        public static void CompleteCoastalSlipwayLaunchServer(RaftStructuralGraph graph)
        {
            if (!_slipwayLaunchActive)
            {
                return;
            }

            if (graph != null)
            {
                _slipwayLaunchGraph = graph;
            }

            ApplyCoastalSlipwayLaunchProgressServer(CoastalHarborMath.CoastalSlipwayLaunchDurationSec);
            if (!_slipwaySplashPlayed)
            {
                _slipwaySplashPlayed = true;
                PlayCoastalSlipwaySplashEffects();
            }

            CancelCoastalSlipwayLaunch();
        }

        private static void CancelCoastalSlipwayLaunch()
        {
            _slipwayLaunchActive = false;
            _slipwayLaunchElapsed = 0f;
            _slipwaySplashPlayed = false;
            _clientSlipwaySplashPlayed = false;
            _slipwayLaunchGraph = null;
            ActiveSlipwayPieces.Clear();
        }

        private static void TickCoastalSlipwayLaunchServer(float dt)
        {
            if (!_slipwayLaunchActive || dt <= 0f)
            {
                return;
            }

            _slipwayLaunchElapsed += dt;
            ApplyCoastalSlipwayLaunchProgressServer(_slipwayLaunchElapsed);

            if (!_slipwaySplashPlayed &&
                _slipwayLaunchElapsed >= CoastalHarborMath.CoastalSlipwayLaunchDurationSec * 0.72f)
            {
                _slipwaySplashPlayed = true;
                PlayCoastalSlipwaySplashEffects();
            }

            if (_slipwayLaunchElapsed >= CoastalHarborMath.CoastalSlipwayLaunchDurationSec)
            {
                CancelCoastalSlipwayLaunch();
            }
        }

        private static void ApplyCoastalSlipwayLaunchProgressServer(float elapsedSec)
        {
            if (ZDOMan.instance == null || ActiveSlipwayPieces.Count == 0)
            {
                return;
            }

            float offsetY = CoastalHarborMath.EvaluateSlipwayLaunchOffset(
                elapsedSec,
                CoastalHarborMath.CoastalSlipwayLaunchDurationSec);
            long sessionId = ZDOMan.GetSessionID();
            ZNetScene netScene = ZNetScene.instance;

            for (int i = 0; i < ActiveSlipwayPieces.Count; i++)
            {
                SlipwayLaunchPiece item = ActiveSlipwayPieces[i];
                ZDO zdo = ZDOMan.instance.GetZDO(item.ZdoId);
                if (zdo == null || !zdo.IsValid())
                {
                    continue;
                }

                Vector3 targetPos = new Vector3(
                    item.InitialPos.x,
                    item.InitialPos.y + offsetY,
                    item.InitialPos.z);

                if (!zdo.IsOwner())
                {
                    zdo.SetOwner(sessionId);
                }

                zdo.SetPosition(targetPos);

                if (netScene != null)
                {
                    ZNetView znv = netScene.FindInstance(zdo);
                    if (znv != null)
                    {
                        znv.transform.position = targetPos;
                    }
                }

                if (_slipwayLaunchGraph != null &&
                    item.PieceId > 0 &&
                    _slipwayLaunchGraph.TryGetNode(item.PieceId, out RaftNode node) &&
                    node != null)
                {
                    node.PosY = targetPos.y;
                }
            }
        }

        private static void PlayCoastalSlipwaySplashEffects()
        {
            if (GUIManager.IsHeadless())
            {
                return;
            }

            for (int bay = 1; bay <= 4; bay++)
            {
                Vector3 bayPos = FloodBasinManager.GetBuildBayCenter(bay);
                Vector3 splashPos = new Vector3(bayPos.x, FloodConstants.SeaLevelY + 0.1f, bayPos.z);
                FloodSpatialAudioVfx.SpawnFirstExistingEffect(SlipwaySplashVfxCandidates, splashPos, Quaternion.identity, 3.0f);
            }
        }

        private static void ApplyCoastalWaterVolumeSurge(float surgeOffsetMeters)
        {
            List<WaterVolume> instances = WaterVolume.Instances;
            if (instances == null || instances.Count == 0)
            {
                return;
            }

            Vector3 origin = FloodBasinManager.BasinOrigin;
            float clampedSurge = Mathf.Clamp(surgeOffsetMeters, 0f, CoastalHarborMath.CoastalOvertimeMaxSurgeMeters);
            const float maxRadiusSq = 180f * 180f;

            for (int i = 0; i < instances.Count; i++)
            {
                WaterVolume wv = instances[i];
                if (wv == null)
                {
                    continue;
                }

                Vector3 p = wv.transform.position;
                float dx = p.x - origin.x;
                float dz = p.z - origin.z;
                if ((dx * dx) + (dz * dz) > maxRadiusSq)
                {
                    continue;
                }

                if (!ModifiedWaterVolumeBaseOffsets.TryGetValue(wv, out float baseOffset))
                {
                    baseOffset = wv.m_surfaceOffset;
                    ModifiedWaterVolumeBaseOffsets[wv] = baseOffset;
                }

                wv.m_surfaceOffset = baseOffset + clampedSurge;
            }
        }

        public static void RestoreModifiedWaterVolumes()
        {
            if (ModifiedWaterVolumeBaseOffsets.Count == 0)
            {
                return;
            }

            foreach (KeyValuePair<WaterVolume, float> kvp in ModifiedWaterVolumeBaseOffsets)
            {
                if (kvp.Key != null)
                {
                    kvp.Key.m_surfaceOffset = kvp.Value;
                }
            }

            ModifiedWaterVolumeBaseOffsets.Clear();
        }

        private static void SyncClientCoastalRaftPiecePositions()
        {
            if (!FloodBasinManager.IsCoastalOceanMode ||
                !IsFloodActive ||
                ZNetScene.instance == null ||
                ZNetScene.instance.m_instances == null)
            {
                return;
            }

            bool isServer = ZNet.instance != null && ZNet.instance.IsServer();
            if (isServer)
            {
                return;
            }

            foreach (KeyValuePair<ZDO, ZNetView> kvp in ZNetScene.instance.m_instances)
            {
                ZDO zdo = kvp.Key;
                ZNetView znv = kvp.Value;
                if (zdo == null || !zdo.IsValid() || znv == null || !zdo.GetBool(FloodZdoKeys.RaftPiece, false))
                {
                    continue;
                }

                Vector3 zPos = zdo.GetPosition();
                Quaternion zRot = zdo.GetRotation();
                Vector3 curPos = znv.transform.position;
                if (DrakkarShipEngine.IsCoastalSailingActive)
                {
                    if ((curPos - zPos).sqrMagnitude > 0.0004f || Quaternion.Angle(znv.transform.rotation, zRot) > 0.25f)
                    {
                        znv.transform.SetPositionAndRotation(zPos, zRot);
                    }
                }
                else if (Mathf.Abs(curPos.y - zPos.y) > 0.01f)
                {
                    znv.transform.position = zPos;
                    if (!_clientSlipwaySplashPlayed && zPos.y <= CoastalHarborMath.CoastalRaftLaunchTargetWorldY + 0.35f)
                    {
                        _clientSlipwaySplashPlayed = true;
                        PlayCoastalSlipwaySplashEffects();
                    }
                }
            }
        }

        public static void BeginFloodRise(float targetY, float durationSec)
        {
            float dryY = FloodBasinManager.DryWaterWorldY;
            if (!IsFloodActive && Mathf.Abs(CurrentWaterY - dryY) > 100f)
            {
                CurrentWaterY = dryY;
            }

            TargetWaterY = targetY;
            IsFloodActive = true;
            EnsureBasinSafetyFloor();

            if (durationSec <= 0.01f)
            {
                CurrentWaterY = targetY;
                CurrentRiseRate = 0f;
            }
            else
            {
                CurrentRiseRate = (targetY - CurrentWaterY) / durationSec;
            }
        }

        public static void ApplySyncedWaterState(float currentY, float targetY, float riseRate, bool floodActive)
        {
            CurrentWaterY = currentY;
            TargetWaterY = targetY;
            CurrentRiseRate = riseRate;
            IsFloodActive = floodActive;

            if (floodActive)
            {
                EnsureBasinSafetyFloor();
            }
            else
            {
                RestoreModifiedWaterVolumes();
                _clientSlipwaySplashPlayed = false;
                ResetLocalSwimmingAndDunkState();
                DestroyWaterVisualObjectsOnly();
                if (!FloodBasinManager.IsSkyBasinActive && !IsBuildSafetyWarpActive)
                {
                    DestroyBasinSafetyFloor();
                }
            }
        }

        public static void TickServer(float dt, bool suddenTideOvertime)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer() || dt <= 0f)
            {
                return;
            }

            if (FloodBasinManager.IsSkyBasinActive || IsFloodActive)
            {
                EnsureBasinSafetyFloor();
            }

            bool coastal = FloodBasinManager.IsCoastalOceanMode;
            if (coastal && _slipwayLaunchActive)
            {
                TickCoastalSlipwayLaunchServer(dt);
            }

            if (IsFloodActive)
            {
                if (suddenTideOvertime)
                {
                    float maxOvertimeY = coastal
                        ? (FloodBasinManager.FloodTargetWorldY + CoastalHarborMath.CoastalOvertimeMaxSurgeMeters)
                        : (FloodBasinManager.BasinOrigin.y + 18.0f);
                    CurrentWaterY = Mathf.Min(maxOvertimeY, CurrentWaterY + SuddenTideRiseRateMetersPerSec * dt);
                    TargetWaterY = Mathf.Max(TargetWaterY, CurrentWaterY);
                    CurrentRiseRate = SuddenTideRiseRateMetersPerSec;

                    if (coastal)
                    {
                        float surge = Mathf.Clamp(
                            CurrentWaterY - FloodBasinManager.FloodTargetWorldY,
                            0f,
                            CoastalHarborMath.CoastalOvertimeMaxSurgeMeters);
                        ApplyCoastalWaterVolumeSurge(surge);
                    }
                }
                else if (Mathf.Abs(TargetWaterY - CurrentWaterY) > 0.001f)
                {
                    float speed = Mathf.Abs(CurrentRiseRate) > 0.001f ? Mathf.Abs(CurrentRiseRate) : 0.6f;
                    CurrentWaterY = Mathf.MoveTowards(CurrentWaterY, TargetWaterY, speed * dt);
                    if (Mathf.Approximately(CurrentWaterY, TargetWaterY))
                    {
                        CurrentRiseRate = 0f;
                    }
                }
            }

            TickBasaltPadsServer(dt);
            PinTrackedBasaltPadsKinematic();
        }

        public static void TickClientVisuals(float dt)
        {
            if (GUIManager.IsHeadless())
            {
                return;
            }

            if (FloodBasinManager.IsSkyBasinActive || IsSkySwimmingActive || IsBuildSafetyWarpActive || IsFloodActive)
            {
                EnsureBasinSafetyFloor();
            }

            if (!IsFloodActive)
            {
                if (ModifiedWaterVolumeBaseOffsets.Count > 0)
                {
                    RestoreModifiedWaterVolumes();
                }

                if (_visualRoot != null)
                {
                    DestroyWaterVisualObjectsOnly();
                }

                return;
            }

            if (dt > 0f)
            {
                _visualClock += dt;

                // Smooth client-side interpolation between 2 Hz server water state sync packets
                bool isServer = ZNet.instance != null && ZNet.instance.IsServer();
                if (!isServer && Mathf.Abs(TargetWaterY - CurrentWaterY) > 0.001f && Mathf.Abs(CurrentRiseRate) > 0.001f)
                {
                    CurrentWaterY = Mathf.MoveTowards(CurrentWaterY, TargetWaterY, Mathf.Abs(CurrentRiseRate) * dt);
                }
            }

            if (FloodBasinManager.IsCoastalOceanMode)
            {
                float surge = Mathf.Clamp(
                    CurrentWaterY - FloodBasinManager.FloodTargetWorldY,
                    0f,
                    CoastalHarborMath.CoastalOvertimeMaxSurgeMeters);
                if (surge > 0.01f)
                {
                    ApplyCoastalWaterVolumeSurge(surge);
                }
                else if (ModifiedWaterVolumeBaseOffsets.Count > 0)
                {
                    RestoreModifiedWaterVolumes();
                }

                SyncClientCoastalRaftPiecePositions();
            }

            EnsureWaterVisuals();
            UpdateWaterPlaneVisual();
            UpdateVisualSerpents();
            PinTrackedBasaltPadsKinematic();
        }

        public static bool IsPointSubmerged(Vector3 worldPos)
        {
            return IsFloodActive && worldPos.y < CurrentWaterY - 0.15f;
        }

        public static bool TrySpawnBasaltPadServer(Vector3 position, float lifetimeSec)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer() || ZNetScene.instance == null)
            {
                return false;
            }

            float ttl = lifetimeSec > 0.1f ? lifetimeSec : DefaultBasaltPadLifetimeSec;
            GameObject prefab = ZNetScene.instance.GetPrefab("FloatingTerrain")
                ?? ZNetScene.instance.GetPrefab("stone_floor_2x2")
                ?? ZNetScene.instance.GetPrefab("stone_floor");

            if (prefab == null)
            {
                return false;
            }

            Vector3 spawnPos = new Vector3(position.x, CurrentWaterY, position.z);
            GameObject go = UnityEngine.Object.Instantiate(prefab, spawnPos, Quaternion.identity);
            if (go == null)
            {
                return false;
            }

            WearNTear wnt = go.GetComponent<WearNTear>();
            if (wnt != null)
            {
                wnt.m_noSupportWear = true;
                wnt.m_noRoofWear = true;
            }

            Rigidbody rb = go.GetComponent<Rigidbody>();
            if (rb != null)
            {
                rb.isKinematic = true;
                rb.useGravity = false;
            }

            ZNetView znv = go.GetComponent<ZNetView>();
            if (znv == null || !znv.IsValid())
            {
                UnityEngine.Object.Destroy(go);
                return false;
            }

            ZDO zdo = znv.GetZDO();
            if (zdo == null)
            {
                UnityEngine.Object.Destroy(go);
                return false;
            }

            zdo.Persistent = false;
            zdo.Set(FloodZdoKeys.RoundPiece, true);
            zdo.Set(FloodZdoKeys.BasaltPad, true);

            ActiveBasaltPads.Add(new ActiveBasaltPad
            {
                ZdoId = zdo.m_uid,
                RemainingSeconds = ttl
            });

            return true;
        }

        public static void CleanupVisuals()
        {
            IsSkySwimmingActive = false;
            IsBuildSafetyWarpActive = false;
            CancelCoastalSlipwayLaunch();
            RestoreModifiedWaterVolumes();
            ResetLocalSwimmingAndDunkState();
            DestroyWaterVisualObjectsOnly();
            DestroyBasinSafetyFloor();
        }

        private static void DestroyWaterVisualObjectsOnly()
        {
            VisualSerpents.Clear();
            _serpentsSpawnAttempted = false;

            if (_waterPlane != null)
            {
                UnityEngine.Object.Destroy(_waterPlane);
                _waterPlane = null;
            }

            if (_waterMesh != null)
            {
                UnityEngine.Object.Destroy(_waterMesh);
                _waterMesh = null;
            }

            if (_visualRoot != null)
            {
                UnityEngine.Object.Destroy(_visualRoot);
                _visualRoot = null;
            }

            if (_waterMaterial != null)
            {
                UnityEngine.Object.Destroy(_waterMaterial);
                _waterMaterial = null;
            }
        }

        private static void ResetLocalSwimmingAndDunkState()
        {
            if (_droveLocalLiquidLevel)
            {
                Player local = Player.m_localPlayer;
                if (local != null)
                {
                    local.SetLiquidLevel(-10000f, LiquidType.Water, null);
                }

                _droveLocalLiquidLevel = false;
            }

            _lastDunkEventTime = -999f;
            _localDunkCount = 0;
            _serpentSteerIndex = -1;
            _serpentSteerUntilTime = 0f;
        }

        private static float ComputeBasaltPadBob(uint zdoNumericId)
        {
            return Mathf.Sin(Time.time * 2.5f + (zdoNumericId % 31u)) * 0.08f;
        }

        private static void TickBasaltPadsServer(float dt)
        {
            if (ActiveBasaltPads.Count == 0 || ZDOMan.instance == null)
            {
                return;
            }

            long sessionId = ZDOMan.GetSessionID();
            for (int i = ActiveBasaltPads.Count - 1; i >= 0; i--)
            {
                ActiveBasaltPad pad = ActiveBasaltPads[i];
                pad.RemainingSeconds -= dt;

                ZDO zdo = ZDOMan.instance.GetZDO(pad.ZdoId);
                if (zdo == null || !zdo.IsValid())
                {
                    ActiveBasaltPads.RemoveAt(i);
                    continue;
                }

                if (pad.RemainingSeconds <= 0f)
                {
                    FloodBasinManager.DestroyZdoAndDetachInstance(zdo, sessionId);
                    ActiveBasaltPads.RemoveAt(i);
                    continue;
                }

                if (zdo.IsOwner())
                {
                    Vector3 pos = zdo.GetPosition();
                    float bob = ComputeBasaltPadBob(zdo.m_uid.ID);
                    zdo.SetPosition(new Vector3(pos.x, CurrentWaterY + bob, pos.z));
                }
            }
        }

        private static void PinTrackedBasaltPadsKinematic()
        {
            if (ZNetScene.instance == null || ZNetScene.instance.m_instances == null)
            {
                return;
            }

            foreach (KeyValuePair<ZDO, ZNetView> kvp in ZNetScene.instance.m_instances)
            {
                ZDO zdo = kvp.Key;
                ZNetView znv = kvp.Value;
                if (zdo == null || !zdo.IsValid() || znv == null)
                {
                    continue;
                }

                if (!zdo.GetBool(FloodZdoKeys.BasaltPad, false))
                {
                    continue;
                }

                Rigidbody rb = znv.GetComponent<Rigidbody>();
                if (rb != null)
                {
                    if (!rb.isKinematic)
                    {
                        rb.isKinematic = true;
                    }

                    if (rb.useGravity)
                    {
                        rb.useGravity = false;
                    }
                }

                float targetY = CurrentWaterY + ComputeBasaltPadBob(zdo.m_uid.ID);
                Vector3 pos = znv.transform.position;
                if (Mathf.Abs(pos.y - targetY) > 0.001f)
                {
                    pos.y = targetY;
                    znv.transform.position = pos;
                }

                if (zdo.IsOwner())
                {
                    Vector3 zPos = zdo.GetPosition();
                    if (Mathf.Abs(zPos.y - targetY) > 0.001f)
                    {
                        zPos.y = targetY;
                        zdo.SetPosition(zPos);
                    }
                }
            }
        }

        private static void EnsureWaterVisuals()
        {
            if (_visualRoot == null)
            {
                _visualRoot = new GameObject("ValheimFlood_WaterVisuals");
            }

            if (FloodBasinManager.IsCoastalOceanMode)
            {
                // Retire fake flat blue Quad in Coastal Ocean mode: real Valheim WaterVolume waves render natively.
                if (_waterPlane != null)
                {
                    UnityEngine.Object.Destroy(_waterPlane);
                    _waterPlane = null;
                }

                if (_waterMesh != null)
                {
                    UnityEngine.Object.Destroy(_waterMesh);
                    _waterMesh = null;
                }

                if (_waterMaterial != null)
                {
                    UnityEngine.Object.Destroy(_waterMaterial);
                    _waterMaterial = null;
                }
            }
            else if (_waterPlane == null)
            {
                _waterPlane = new GameObject("ValheimFlood_WaterPlane");
                _waterPlane.hideFlags = HideFlags.HideAndDontSave;
                _waterPlane.transform.SetParent(_visualRoot.transform, false);
                _waterPlane.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
                _waterPlane.transform.localScale = new Vector3(WaterPlaneSizeMeters, WaterPlaneSizeMeters, 1f);

                _waterMesh = CreateUnitQuadMesh();
                MeshFilter mf = _waterPlane.AddComponent<MeshFilter>();
                mf.sharedMesh = _waterMesh;

                MeshRenderer renderer = _waterPlane.AddComponent<MeshRenderer>();
                _waterMaterial = CreateBasinWaterMaterial();
                if (_waterMaterial != null)
                {
                    renderer.sharedMaterial = _waterMaterial;
                }

                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                renderer.receiveShadows = false;
            }

            if (!_serpentsSpawnAttempted && VisualSerpents.Count < VisualSerpentCount && ZNetScene.instance != null)
            {
                _serpentsSpawnAttempted = true;
                SpawnZeroZdoVisualSerpents();
            }
        }

        private static Mesh CreateUnitQuadMesh()
        {
            var mesh = new Mesh
            {
                name = "ValheimFlood_WaterPlaneMesh",
                hideFlags = HideFlags.HideAndDontSave,
                vertices = new[]
                {
                    new Vector3(-0.5f, -0.5f, 0f),
                    new Vector3(0.5f, -0.5f, 0f),
                    new Vector3(0.5f, 0.5f, 0f),
                    new Vector3(-0.5f, 0.5f, 0f)
                },
                normals = new[]
                {
                    Vector3.back,
                    Vector3.back,
                    Vector3.back,
                    Vector3.back
                },
                uv = new[]
                {
                    new Vector2(0f, 0f),
                    new Vector2(1f, 0f),
                    new Vector2(1f, 1f),
                    new Vector2(0f, 1f)
                },
                triangles = new[] { 0, 2, 1, 0, 3, 2 }
            };
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Material CreateBasinWaterMaterial()
        {
            Shader shader = Shader.Find("Standard")
                ?? Shader.Find("Sprites/Default")
                ?? Shader.Find("Unlit/Color");

            if (shader == null)
            {
                return null;
            }

            var mat = new Material(shader);
            mat.color = new Color(0.05f, 0.28f, 0.42f, 0.80f);

            if (mat.HasProperty("_Mode"))
            {
                mat.SetFloat("_Mode", 3f);
            }

            if (mat.HasProperty("_SrcBlend"))
            {
                mat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
            }

            if (mat.HasProperty("_DstBlend"))
            {
                mat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            }

            if (mat.HasProperty("_ZWrite"))
            {
                mat.SetInt("_ZWrite", 0);
            }

            mat.EnableKeyword("_ALPHABLEND_ON");
            mat.renderQueue = 3000;
            return mat;
        }

        private static void UpdateWaterPlaneVisual()
        {
            if (_waterPlane == null)
            {
                return;
            }

            Vector3 origin = FloodBasinManager.BasinOrigin;
            float waveBob = Mathf.Sin(_visualClock * 1.6f) * 0.06f;
            _waterPlane.transform.position = new Vector3(origin.x, CurrentWaterY + waveBob, origin.z);
        }

        private static void SpawnZeroZdoVisualSerpents()
        {
            if (ZNetScene.instance == null || _visualRoot == null)
            {
                return;
            }

            GameObject serpentPrefab = ZNetScene.instance.GetPrefab("Serpent")
                ?? ZNetScene.instance.GetPrefab("BonemawSerpent");

            if (serpentPrefab == null)
            {
                return;
            }

            // Instantiate under an inactive staging holder with ZNetView.m_forceDisableInit = true
            // so zero ZDOs, zero AI scripts, and zero physics bodies ever activate.
            var stagingHolder = new GameObject("ValheimFlood_SerpentStaging");
            stagingHolder.SetActive(false);

            try
            {
                for (int i = 0; i < VisualSerpentCount; i++)
                {
                    GameObject clone = null;
                    bool prevForceDisable = ZNetView.m_forceDisableInit;
                    ZNetView.m_forceDisableInit = true;
                    try
                    {
                        clone = UnityEngine.Object.Instantiate(serpentPrefab, stagingHolder.transform, false);
                    }
                    finally
                    {
                        ZNetView.m_forceDisableInit = prevForceDisable;
                    }

                    if (clone == null)
                    {
                        continue;
                    }

                    clone.name = $"ValheimFlood_VisualSerpent_{i + 1}";
                    StripNetworkAiAndPhysics(clone);
                    Character.s_characters?.RemoveAll(c => c == null);

                    Animator anim = clone.GetComponentInChildren<Animator>(true);
                    if (anim != null)
                    {
                        anim.fireEvents = false;
                    }

                    clone.transform.SetParent(_visualRoot.transform, false);
                    clone.SetActive(true);
                    VisualSerpents.Add(clone);
                }
            }
            finally
            {
                Character.s_characters?.RemoveAll(c => c == null);
                UnityEngine.Object.Destroy(stagingHolder);
            }
        }

        private static void StripNetworkAiAndPhysics(GameObject root)
        {
            // Strip dependents first so Unity never blocks removal of required base components.
            DestroyComponentsInChildren<EffectArea>(root);
            DestroyComponentsInChildren<RandomMaterialValues>(root);
            DestroyComponentsInChildren<MonsterAI>(root);
            DestroyComponentsInChildren<BaseAI>(root);
            DestroyComponentsInChildren<CharacterDrop>(root);
            DestroyComponentsInChildren<CharacterAnimEvent>(root);
            DestroyComponentsInChildren<FootStep>(root);
            DestroyComponentsInChildren<MaterialVariation>(root);
            DestroyComponentsInChildren<StaticPhysics>(root);
            DestroyComponentsInChildren<ZSyncAnimation>(root);
            DestroyComponentsInChildren<ZSyncTransform>(root);
            DestroyComponentsInChildren<Floating>(root);
            DestroyComponentsInChildren<ImpactEffect>(root);
            DestroyComponentsInChildren<Character>(root);
            DestroyComponentsInChildren<ZNetView>(root);
            DestroyComponentsInChildren<Joint>(root);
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

        private static void UpdateVisualSerpents()
        {
            if (VisualSerpents.Count == 0)
            {
                return;
            }

            Vector3 origin = FloodBasinManager.BasinOrigin;
            bool coastal = FloodBasinManager.IsCoastalOceanMode;
            Player local = Player.m_localPlayer;
            bool localSubmerged = local != null && IsPointSubmerged(local.transform.position);

            bool steerActive = localSubmerged && _serpentSteerIndex >= 0 && Time.time < _serpentSteerUntilTime;

            for (int i = 0; i < VisualSerpents.Count; i++)
            {
                GameObject serpent = VisualSerpents[i];
                if (serpent == null)
                {
                    continue;
                }

                // Keep visual Sea Serpents patrolling the outer fjord ring (>= 38m from BasinOrigin)
                // with a smooth diagonal bulge around the 4 build bays ((±22, ±22), r = 31.1m)
                // so they frame the distant horizon cleanly instead of photobombing close-up raft bays.
                float baseRadius = i == 0
                    ? (coastal ? 42.0f : 39.5f)
                    : (coastal ? 50.0f : 43.0f);
                float bayBulge = i == 0
                    ? 7.5f
                    : (coastal ? 6.5f : 6.0f);
                float angularSpeed = i == 0
                    ? (coastal ? 0.16f : 0.18f)
                    : (coastal ? -0.13f : -0.15f);
                float angle = _visualClock * angularSpeed + i * Mathf.PI;

                float sin2 = Mathf.Sin(2f * angle);
                float radius = Mathf.Max(MinVisualSerpentOrbitRadiusMeters, baseRadius + (bayBulge * sin2 * sin2));
                float dRadiusDTheta = bayBulge * Mathf.Sin(4f * angle);

                float cosA = Mathf.Cos(angle);
                float sinA = Mathf.Sin(angle);
                float x = origin.x + (cosA * radius);
                float z = origin.z + (sinA * radius);
                float y = CurrentWaterY - 0.55f + Mathf.Sin(_visualClock * 2.1f + i * 1.7f) * 0.16f;
                Vector3 pos = new Vector3(x, y, z);

                float dirSign = angularSpeed >= 0f ? 1f : -1f;
                float dxDTheta = (dRadiusDTheta * cosA) - (radius * sinA);
                float dzDTheta = (dRadiusDTheta * sinA) + (radius * cosA);
                Vector3 tangent = new Vector3(dxDTheta * dirSign, 0f, dzDTheta * dirSign);

                if (steerActive && i == _serpentSteerIndex)
                {
                    Vector3 dunkTarget = new Vector3(_serpentSteerTargetXZ.x, y, _serpentSteerTargetXZ.y);
                    ClampSerpentOutsideHarborAndBuildBays(origin, ref dunkTarget);

                    Vector3 currentPos = serpent.transform.position;
                    Vector3 toDunk = dunkTarget - currentPos;
                    toDunk.y = 0f;
                    float dist = toDunk.magnitude;
                    if (dist > 4.5f)
                    {
                        Vector3 dir = toDunk / dist;
                        float step = Mathf.Min(dist - 4.5f, 11f * Time.deltaTime);
                        pos = new Vector3(currentPos.x + dir.x * step, y, currentPos.z + dir.z * step);
                        tangent = dir;
                    }
                    else if (dist > 0.01f)
                    {
                        tangent = Vector3.Slerp(tangent.normalized, (toDunk / dist), 0.65f);
                        pos = new Vector3(
                            Mathf.Lerp(currentPos.x, dunkTarget.x + Mathf.Cos(_visualClock * 1.4f) * 4.5f, 2.5f * Time.deltaTime),
                            y,
                            Mathf.Lerp(currentPos.z, dunkTarget.z + Mathf.Sin(_visualClock * 1.4f) * 4.5f, 2.5f * Time.deltaTime));
                    }
                }
                else if (localSubmerged && local != null)
                {
                    Vector3 toPlayer = local.transform.position - pos;
                    toPlayer.y = 0f;
                    if (toPlayer.sqrMagnitude > 1f)
                    {
                        tangent = Vector3.Slerp(tangent.normalized, toPlayer.normalized, 0.35f);
                    }
                }

                ClampSerpentOutsideHarborAndBuildBays(origin, ref pos);

                // In Coastal Ocean coves, smoothly dive under any shallow shoreline spit so the
                // patrolling serpent never clips through dry beaches or coastal rocks.
                if (coastal && WorldGenerator.instance != null)
                {
                    float seabedY = WorldGenerator.instance.GetHeight(pos.x, pos.z);
                    if (seabedY > CurrentWaterY - 2.0f)
                    {
                        float shallowExcess = seabedY - (CurrentWaterY - 2.0f);
                        pos.y -= Mathf.Clamp((shallowExcess * 1.5f) + 1.5f, 0f, 7.5f);
                    }
                }

                serpent.transform.position = pos;
                if (tangent.sqrMagnitude > 0.001f)
                {
                    serpent.transform.rotation = Quaternion.LookRotation(tangent.normalized, Vector3.up);
                }
            }
        }

        private static void ClampSerpentOutsideHarborAndBuildBays(Vector3 origin, ref Vector3 pos)
        {
            float dx = pos.x - origin.x;
            float dz = pos.z - origin.z;
            float distSq = (dx * dx) + (dz * dz);
            const float minOriginRadiusSq = MinVisualSerpentOrbitRadiusMeters * MinVisualSerpentOrbitRadiusMeters;

            if (distSq < minOriginRadiusSq)
            {
                if (distSq > 0.0001f)
                {
                    float invDist = MinVisualSerpentOrbitRadiusMeters / Mathf.Sqrt(distSq);
                    dx *= invDist;
                    dz *= invDist;
                }
                else
                {
                    dx = MinVisualSerpentOrbitRadiusMeters;
                    dz = 0f;
                }

                pos.x = origin.x + dx;
                pos.z = origin.z + dz;
            }

            // Guarantee clearance from all 4 build bays ((±22, ±22) relative to BasinOrigin)
            // by pushing radially outward from BasinOrigin if a steered serpent approaches a bay.
            const float bayOffset = CoastalHarborMath.BuildBayCenterOffsetXZ;
            const float minBayClearSq = MinVisualSerpentBuildBayClearanceMeters * MinVisualSerpentBuildBayClearanceMeters;
            float absX = Mathf.Abs(pos.x - origin.x);
            float absZ = Mathf.Abs(pos.z - origin.z);
            float bdx = absX - bayOffset;
            float bdz = absZ - bayOffset;
            if ((bdx * bdx) + (bdz * bdz) < minBayClearSq)
            {
                float curDist = Mathf.Sqrt(((pos.x - origin.x) * (pos.x - origin.x)) + ((pos.z - origin.z) * (pos.z - origin.z)));
                float targetRadius = (bayOffset * 1.41421356f) + MinVisualSerpentBuildBayClearanceMeters;
                if (curDist > 0.0001f && curDist < targetRadius)
                {
                    float scale = targetRadius / curDist;
                    pos.x = origin.x + ((pos.x - origin.x) * scale);
                    pos.z = origin.z + ((pos.z - origin.z) * scale);
                }
            }
        }

        private static Vector3 FindClosestSerpentAndSteer(Vector3 playerPos)
        {
            Vector3 fallbackPos = new Vector3(playerPos.x, CurrentWaterY, playerPos.z);
            int closestIndex = -1;
            float bestDistSq = float.MaxValue;
            Vector3 closestPos = fallbackPos;

            for (int i = 0; i < VisualSerpents.Count; i++)
            {
                GameObject serpent = VisualSerpents[i];
                if (serpent == null)
                {
                    continue;
                }

                Vector3 sPos = serpent.transform.position;
                float dx = sPos.x - playerPos.x;
                float dz = sPos.z - playerPos.z;
                float distSq = dx * dx + dz * dz;
                if (distSq < bestDistSq)
                {
                    bestDistSq = distSq;
                    closestIndex = i;
                    closestPos = sPos;
                }
            }

            if (closestIndex >= 0)
            {
                _serpentSteerIndex = closestIndex;
                _serpentSteerTargetXZ = new Vector2(playerPos.x, playerPos.z);
                _serpentSteerUntilTime = Time.time + DunkSerpentSteerDurationSec;
            }

            return closestPos;
        }

        [HarmonyPatch(typeof(Player), nameof(Player.FixedUpdate))]
        private static class PlayerFixedUpdatePatch
        {
            private static void Postfix(Player __instance)
            {
                if (__instance == null || __instance != Player.m_localPlayer)
                {
                    return;
                }

                Vector3 origin = FloodBasinManager.BasinOrigin;
                bool coastal = FloodBasinManager.IsCoastalOceanMode;
                Vector3 pos = __instance.transform.position;
                bool inBasinXZ =
                    Mathf.Abs(pos.x - origin.x) <= BasinHalfExtentXZ &&
                    Mathf.Abs(pos.z - origin.z) <= BasinHalfExtentXZ;

                if (IsBuildSafetyWarpActive)
                {
                    EnsureBasinSafetyFloor();
                    float buildWarpThresholdY = coastal
                        ? (FloodConstants.SeaLevelY + 0.15f)
                        : (origin.y - 1.0f);
                    if (inBasinXZ && pos.y < buildWarpThresholdY)
                    {
                        int safeTeam = Math.Max(1, LocalPlayerTeamIdForSafetyWarp);
                        Vector3 safePos = FloodBasinManager.GetBuildBayCenter(safeTeam) + Vector3.up * 1.5f;
                        if (__instance.m_body != null && !__instance.m_body.isKinematic)
                        {
                            __instance.m_body.linearVelocity = Vector3.zero;
                        }

                        __instance.m_maxAirAltitude = safePos.y;
                        __instance.transform.position = safePos;
                        pos = safePos;
                    }
                }

                float maxSwimY = Mathf.Max(FloodBasinManager.FloodTargetWorldY, CurrentWaterY) + 30f;
                bool inBasinY = pos.y >= origin.y - 10f && pos.y <= maxSwimY;

                if (IsSkySwimmingActive && inBasinXZ && inBasinY)
                {
                    EnsureBasinSafetyFloor();
                    bool needsManualLiquidLevel = !coastal ||
                                                  CurrentWaterY > (FloodBasinManager.FloodTargetWorldY + 0.05f);
                    if (needsManualLiquidLevel)
                    {
                        __instance.SetLiquidLevel(CurrentWaterY, LiquidType.Water, null);
                        _droveLocalLiquidLevel = true;
                    }
                    else if (_droveLocalLiquidLevel)
                    {
                        __instance.SetLiquidLevel(-10000f, LiquidType.Water, null);
                        _droveLocalLiquidLevel = false;
                    }

                    if (IsFloodActive &&
                        pos.y < CurrentWaterY - 0.35f &&
                        (Time.time - _lastDunkEventTime) >= DunkEventCooldownSec)
                    {
                        _lastDunkEventTime = Time.time;
                        _localDunkCount++;
                        float maxHp = __instance.GetMaxHealth();
                        bool isRepeatOrLowHp =
                            _localDunkCount >= 2 ||
                            (maxHp > 0f && (__instance.GetHealth() / maxHp) < 0.40f);
                        Vector3 serpentPos = FindClosestSerpentAndSteer(pos);
                        OnLocalPlayerDunkedInWater?.Invoke(serpentPos, isRepeatOrLowHp);
                    }
                }
                else if (_droveLocalLiquidLevel)
                {
                    __instance.SetLiquidLevel(-10000f, LiquidType.Water, null);
                    _droveLocalLiquidLevel = false;
                }
            }
        }
    }
}
