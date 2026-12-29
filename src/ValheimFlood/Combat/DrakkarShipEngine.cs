using System;
using System.Collections.Generic;
using HarmonyLib;
using Jotunn.Managers;
using UnityEngine;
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
    /// Server-authoritative Drakkar Ship Wars engine:
    /// - Spawns Red Ravens (team 1) and Blue Wolves (team 2) Ashlands Drakkar or Karve ships.
    /// - Mounts kinematic deck-synced broadside Catapults with automatic BombSiege reloading.
    /// - Spawns and tracks below-deck Powder Keg sabotage objectives.
    /// - Projects incoming ship damage into ship-local space across 4 tactical zones
    ///   (Hull, 2-stage Mast Rigging, Rudder Assembly, Powder Keg).
    /// - Enforces Mast speed caps (Full -> Half -> Slow) and Rudder steering penalties via
    ///   Harmony patch on Ship.UpdateControlls(float dt).
    /// - Handles [P] Deck Plank Repair (+12% Hull, +20% Rudder, +1 Mast Stage if Hull > 30%).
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
        private const float PowderKegKnockbackRadiusMeters = 10f;
        private const float PowderKegUpwardImpulse = 16f;

        public static ShipZoneState RedShipState { get; private set; }
        public static ShipZoneState BlueShipState { get; private set; }
        public static bool IsDrakkarMatchActive { get; private set; }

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
            public Vector3 LocalPosition;
            public Quaternion LocalRotation;
            public float ReloadTimer;
        }

        private sealed class MountedPowderKeg
        {
            public int TeamId;
            public Ship ParentShip;
            public GameObject RootObject;
            public ZNetView NetView;
            public PowderKegMarker Marker;
            public Vector3 LocalPosition;
            public Quaternion LocalRotation;
        }

        private static readonly List<MountedCatapult> MountedCatapults = new List<MountedCatapult>(8);
        private static readonly List<MountedPowderKeg> MountedPowderKegs = new List<MountedPowderKeg>(4);

        private static Ship _redShip;
        private static Ship _blueShip;
        private static Vector3 _oceanCenter;
        private static FloodShipClass _activeShipClass = FloodShipClass.Drakkar;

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

            _redShip = SpawnTeamShip(RedTeamId, shipClass, redPos, redRot);
            _blueShip = SpawnTeamShip(BlueTeamId, shipClass, bluePos, blueRot);

            if (_redShip != null)
            {
                MountBroadsideCatapults(RedTeamId, _redShip, shipClass);
                MountPowderKeg(RedTeamId, _redShip, shipClass);
            }

            if (_blueShip != null)
            {
                MountBroadsideCatapults(BlueTeamId, _blueShip, shipClass);
                MountPowderKeg(BlueTeamId, _blueShip, shipClass);
            }

            IsDrakkarMatchActive = true;
            OnShipZoneStateChangedServer?.Invoke(RedShipState);
            OnShipZoneStateChangedServer?.Invoke(BlueShipState);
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

            // Keep mounted Catapults kinematically anchored to their ships and auto-reload BombSiege.
            for (int i = MountedCatapults.Count - 1; i >= 0; i--)
            {
                MountedCatapult mount = MountedCatapults[i];
                if (mount == null || mount.Catapult == null || mount.ParentShip == null)
                {
                    MountedCatapults.RemoveAt(i);
                    continue;
                }

                Transform shipTr = mount.ParentShip.transform;
                Vector3 worldPos = shipTr.TransformPoint(mount.LocalPosition);
                Quaternion worldRot = shipTr.rotation * mount.LocalRotation;

                if (mount.Body != null)
                {
                    mount.Body.isKinematic = true;
                    mount.Body.linearVelocity = Vector3.zero;
                    mount.Body.angularVelocity = Vector3.zero;
                }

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

            CheckShipBoundariesAndIntegrity(RedTeamId, _redShip, RedShipState);
            CheckShipBoundariesAndIntegrity(BlueTeamId, _blueShip, BlueShipState);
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

            state.ApplyZoneDamage(zone, damage, out kegDetonated, out shipSunk);

            if (kegDetonated)
            {
                HandlePowderKegDetonationServer(shipTeamId, attackerPeerId, worldHitPoint);
            }

            if (shipSunk)
            {
                HandleShipSunkServer(shipTeamId, attackerPeerId);
            }

            OnShipZoneStateChangedServer?.Invoke(state);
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

            state.ApplyPlankRepair(hullFrac, rudderFrac);

            OnShipZoneStateChangedServer?.Invoke(state);
            return true;
        }

        public static Vector3 GetTeamDeckSpawn(int teamId)
        {
            Ship ship = GetShipForTeam(teamId);
            if (ship != null)
            {
                return ship.transform.TransformPoint(new Vector3(0f, 1.8f, 0f));
            }

            float offsetX = teamId == RedTeamId ? -FleetHalfSeparationMeters : FleetHalfSeparationMeters;
            return new Vector3(_oceanCenter.x + offsetX, OceanSeaLevelY + 2.5f, _oceanCenter.z);
        }

        public static void ApplySyncedZoneState(ShipZoneState state)
        {
            if (state == null)
            {
                return;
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

            RedShipState = null;
            BlueShipState = null;
            IsDrakkarMatchActive = false;
        }

        // -----------------------------------------------------------------
        // Harmony Patch — Ship.UpdateControlls(float dt)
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
                    zdo.Set(FloodZdoKeys.RoundPiece, true);
                    zdo.Set(FloodZdoKeys.ShipTeam, teamId);
                }
            }

            return ship;
        }

        private static void MountBroadsideCatapults(int teamId, Ship ship, FloodShipClass shipClass)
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

            Vector3[] localOffsets;
            Quaternion[] localRots;

            if (shipClass == FloodShipClass.Karve)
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

            for (int i = 0; i < localOffsets.Length; i++)
            {
                Vector3 worldPos = ship.transform.TransformPoint(localOffsets[i]);
                Quaternion worldRot = ship.transform.rotation * localRots[i];

                GameObject catGo = UnityEngine.Object.Instantiate(catPrefab, worldPos, worldRot);
                Catapult cat = catGo.GetComponent<Catapult>();
                ZNetView nview = catGo.GetComponent<ZNetView>();
                Rigidbody rb = catGo.GetComponent<Rigidbody>();

                if (rb != null)
                {
                    rb.isKinematic = true;
                    rb.useGravity = false;
                }

                if (nview != null && nview.IsValid())
                {
                    ZDO zdo = nview.GetZDO();
                    if (zdo != null)
                    {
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

            Vector3 localPos = shipClass == FloodShipClass.Karve
                ? new Vector3(0f, 0.35f, -2.0f)
                : new Vector3(0f, 0.45f, -4.5f);
            Quaternion localRot = Quaternion.identity;

            Vector3 worldPos = ship.transform.TransformPoint(localPos);
            Quaternion worldRot = ship.transform.rotation * localRot;

            GameObject kegPrefab = ZNetScene.instance.GetPrefab("barrell")
                ?? ZNetScene.instance.GetPrefab("wood_stack")
                ?? ZNetScene.instance.GetPrefab("piece_chest_wood");

            if (kegPrefab == null)
            {
                return;
            }

            GameObject kegGo = UnityEngine.Object.Instantiate(kegPrefab, worldPos, worldRot);
            Rigidbody rb = kegGo.GetComponent<Rigidbody>();
            if (rb != null)
            {
                rb.isKinematic = true;
            }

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

            if (!GUIManager.IsHeadless() && ZNetScene.instance != null)
            {
                GameObject vfx = ZNetScene.instance.GetPrefab("vfx_siege_explosion")
                    ?? ZNetScene.instance.GetPrefab("vfx_firework_explosion");
                if (vfx != null)
                {
                    UnityEngine.Object.Instantiate(vfx, boomPos, Quaternion.identity);
                }
            }

            // Launch nearby sailors skyward for dramatic boarding sabotage chaos.
            List<Player> players = Player.GetAllPlayers();
            if (players != null)
            {
                float radiusSq = PowderKegKnockbackRadiusMeters * PowderKegKnockbackRadiusMeters;
                for (int i = 0; i < players.Count; i++)
                {
                    Player p = players[i];
                    if (p == null || p.m_body == null || p.m_body.isKinematic)
                    {
                        continue;
                    }

                    Vector3 delta = p.transform.position - boomPos;
                    if (delta.sqrMagnitude <= radiusSq)
                    {
                        Vector3 impulseDir = (delta.normalized + Vector3.up * 1.4f).normalized;
                        p.m_body.linearVelocity = impulseDir * PowderKegUpwardImpulse;
                    }
                }
            }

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
                OnShipZoneStateChangedServer?.Invoke(state);
                return;
            }

            Vector3 pos = ship.transform.position;
            if (pos.y < CapsizedWaterY)
            {
                state.HullHp = 0f;
                state.IsSunk = true;
                HandleShipSunkServer(teamId, string.Empty);
                OnShipZoneStateChangedServer?.Invoke(state);
                return;
            }

            Vector2 horizontalDelta = new Vector2(pos.x - _oceanCenter.x, pos.z - _oceanCenter.z);
            if (horizontalDelta.magnitude > ArenaMaxDriftRadiusMeters && ship.m_body != null && !ship.m_body.isKinematic)
            {
                Vector3 inwardDir = new Vector3(-horizontalDelta.x, 0f, -horizontalDelta.y).normalized;
                ship.m_body.AddForce(inwardDir * 45f, ForceMode.Acceleration);
            }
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
