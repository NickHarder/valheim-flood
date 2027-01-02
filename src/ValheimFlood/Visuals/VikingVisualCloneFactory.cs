#nullable disable
using System;
using System.Collections.Generic;
using Jotunn.Managers;
using UnityEngine;
using ValheimFlood.Core;

namespace ValheimFlood.Visuals
{
    /// <summary>
    /// Zero-ZDO Valheim 1.0 skinned Viking visual clone factory for ValheimFlood AI Jarls and
    /// 3-role Drakkar warship crews. Uses verified Valheim 1.0 <see cref="VisEquipment"/> int-hash
    /// setters, inactive staging + <see cref="ZNetView.m_forceDisableInit"/>, dependency-ordered
    /// component stripping, and <c>animator.fireEvents = false</c>.
    /// </summary>
    public static class VikingVisualCloneFactory
    {
        private static readonly int HashForwardSpeed = Animator.StringToHash("forward_speed");
        private static readonly int HashSidewaySpeed = Animator.StringToHash("sideway_speed");
        private static readonly int HashTurnSpeed = Animator.StringToHash("turn_speed");
        private static readonly int HashOnGround = Animator.StringToHash("onGround");
        private static readonly int HashInWater = Animator.StringToHash("inWater");
        private static readonly int HashCrouching = Animator.StringToHash("crouching");
        private static readonly int HashGrappling = Animator.StringToHash("grappling");
        private static readonly int HashStateI = Animator.StringToHash("statei");
        private static readonly int HashStateF = Animator.StringToHash("statef");
        private static readonly int HashBowFire = Animator.StringToHash("bow_fire");
        private static readonly int HashCrossbowFire = Animator.StringToHash("crossbow_fire");
        private static readonly int HashSwingLongsword0 = Animator.StringToHash("swing_longsword0");
        private static readonly int HashKnifeStab0 = Animator.StringToHash("knife_stab0");
        private static readonly int HashSwingHammer = Animator.StringToHash("swing_hammer");
        private static readonly int HashThrowBomb = Animator.StringToHash("throw_bomb");
        private static readonly int HashStagger = Animator.StringToHash("stagger");
        private static readonly int HashEat = Animator.StringToHash("eat");
        private static readonly int HashEmoteRoar = Animator.StringToHash("emote_roar");
        private static readonly int HashEmoteCheer = Animator.StringToHash("emote_cheer");
        private static readonly int HashAttachBoat = Animator.StringToHash("attach_boat");
        private static readonly int HashAttachChair = Animator.StringToHash("attach_chair");

        private static readonly Dictionary<int, int> KnownWeaponHashStances = BuildKnownWeaponHashStances();

        private static Dictionary<int, int> BuildKnownWeaponHashStances()
        {
            string[] prefabs =
            {
                "Bow", "BowFineWood", "BowHuntsman", "BowDraugrFang", "BowSpineSnap", "BowAshlands",
                "CrossbowArbalest", "CrossbowRipper",
                "KnifeCopper", "KnifeSilver", "KnifeChitin", "KnifeBlackMetal", "KnifeSkollAndHati",
                "AtgeirBronze", "AtgeirIron", "AtgeirBlackmetal", "AtgeirHimminAfl",
                "Battleaxe", "BattleaxeCrystal", "SledgeStagbreaker", "SledgeIron", "SledgeDemolisher",
                "StaffFireball", "StaffIceShards", "StaffShield", "StaffSkeleton",
                "Hammer", "AxeBronze", "AxeIron", "AxeBlackMetal", "SwordSilver", "SwordIron",
                "SpearChitin", "SpearCarapace", "BombSiege", "BombLava", "BombOoze"
            };

            var map = new Dictionary<int, int>(prefabs.Length);
            for (int i = 0; i < prefabs.Length; i++)
            {
                map[prefabs[i].GetStableHashCode()] = ResolveWeaponStance(prefabs[i]);
            }

            return map;
        }

        internal static int ResolveWeaponStance(string prefabName)
        {
            if (string.IsNullOrEmpty(prefabName)) return 0;
            if (prefabName.IndexOf("Crossbow", StringComparison.OrdinalIgnoreCase) >= 0) return 10;
            if (prefabName.IndexOf("Bow", StringComparison.OrdinalIgnoreCase) >= 0) return 3;
            if (prefabName.IndexOf("Knife", StringComparison.OrdinalIgnoreCase) >= 0) return 11;
            if (prefabName.IndexOf("Atgeir", StringComparison.OrdinalIgnoreCase) >= 0) return 7;
            if (prefabName.IndexOf("Battleaxe", StringComparison.OrdinalIgnoreCase) >= 0 ||
                prefabName.IndexOf("Sledge", StringComparison.OrdinalIgnoreCase) >= 0) return 2;
            if (prefabName.IndexOf("Staff", StringComparison.OrdinalIgnoreCase) >= 0) return 12;
            return 1;
        }

        internal static int ResolveWeaponStanceByHash(int weaponHash)
        {
            if (weaponHash == 0)
            {
                return 0;
            }

            return KnownWeaponHashStances.TryGetValue(weaponHash, out int stance) ? stance : 1;
        }

        private static readonly string[] TeamBannerPrefabs =
        {
            "piece_banner01",
            "piece_banner04",
            "piece_banner03",
            "piece_banner02"
        };

        private static readonly string[] FallbackVikingPrefabs =
        {
            "piece_banner01",
            "piece_banner02",
            "piece_banner03",
            "piece_banner04",
            "piece_groundtorch_wood",
            "piece_brazierfloor01"
        };

        private static readonly Vector3[] HairPalette =
        {
            new Vector3(0.82f, 0.68f, 0.38f),
            new Vector3(0.62f, 0.25f, 0.14f),
            new Vector3(0.32f, 0.22f, 0.15f),
            new Vector3(0.68f, 0.68f, 0.70f)
        };

        private static readonly List<Component> SharedComponents = new List<Component>(128);
        private static readonly List<Component> Stage1Gameplay = new List<Component>(24);
        private static readonly List<Component> Stage2Bridges = new List<Component>(24);
        private static readonly List<Component> Stage3NetView = new List<Component>(8);
        private static readonly List<Component> Stage4Physics = new List<Component>(32);

        private static readonly List<VikingVisualProxy> ActiveProxies = new List<VikingVisualProxy>(16);

        private static GameObject _stagingHolder;
        private static GameObject _dummyNetViewHolder;
        private static ZNetView _dummyZeroZdoNetView;

        /// <summary>
        /// Live client-side visual proxy for a single AI Viking bot (real skinned Player mesh with
        /// <see cref="VisEquipment"/> + <see cref="Animator"/>, or lightweight procedural fallback).
        /// </summary>
        public sealed class VikingVisualProxy
        {
            public GameObject Root { get; internal set; }
            public Animator Animator { get; internal set; }
            public VisEquipment VisEquipment { get; internal set; }
            public Transform FallbackArmPivot { get; internal set; }
            public bool IsRealPlayerMesh { get; internal set; }
            public int TeamId { get; internal set; }
            public string DisplayName { get; internal set; } = string.Empty;

            internal HashSet<int> ValidAnimatorParams;

            private int _weaponHash;
            private int _chestHash;
            private int _legHash;
            private int _helmetHash;
            private int _capeHash;
            private int _shieldHash;
            private int _hairHash;
            private int _beardHash;
            private string _utilityName = string.Empty;
            private bool _equipmentApplied;

            private bool _hasPose;
            private Vector3 _smoothedPos;
            private bool _hasShipLocalPose;
            private Vector3 _smoothedShipLocalPos;
            private Vector3 _prevShipLocalPos;
            private Transform _attachedShipTransform;
            private float _smoothedYaw;
            private float _animPhase;
            private float _actionCooldown;
            private bool _wasFiring;
            private bool _wasThrowingBomb;
            private bool _wasRoaring;
            private float _repairSwingTimer;
            private float _staggerTimer;
            private int _weaponStance;
            private float _smoothedStateF;

            public void ApplyPose(
                Vector3 pos,
                float yawDeg,
                float speed,
                bool inWater,
                bool swimming,
                bool firing,
                bool repairing,
                bool throwingBomb,
                float dt)
            {
                ApplyPose(
                    pos,
                    yawDeg,
                    speed,
                    inWater,
                    swimming,
                    firing,
                    repairing,
                    throwingBomb,
                    grappling: false,
                    staggered: false,
                    waveRoar: false,
                    dt);
            }

            public void ApplyPose(
                Vector3 pos,
                float yawDeg,
                float speed,
                bool inWater,
                bool swimming,
                bool firing,
                bool repairing,
                bool throwingBomb,
                bool grappling,
                bool staggered,
                bool waveRoar,
                float dt)
            {
                ApplyPose(
                    pos,
                    yawDeg,
                    speed,
                    inWater,
                    swimming,
                    firing,
                    repairing,
                    throwingBomb,
                    grappling,
                    staggered,
                    waveRoar,
                    dt,
                    shipTransform: null,
                    isHelmsman: false);
            }

            public void ApplyPose(
                Vector3 pos,
                float yawDeg,
                float speed,
                bool inWater,
                bool swimming,
                bool firing,
                bool repairing,
                bool throwingBomb,
                bool grappling,
                bool staggered,
                bool waveRoar,
                float dt,
                Transform shipTransform,
                bool isHelmsman)
            {
                if (Root == null || GUIManager.IsHeadless())
                {
                    return;
                }

                float safeDt = dt > 0f && !float.IsNaN(dt) && !float.IsInfinity(dt)
                    ? Mathf.Min(dt, 0.25f)
                    : 0.016f;

                if (float.IsNaN(pos.x) || float.IsNaN(pos.y) || float.IsNaN(pos.z) ||
                    float.IsInfinity(pos.x) || float.IsInfinity(pos.y) || float.IsInfinity(pos.z))
                {
                    return;
                }

                if (float.IsNaN(yawDeg) || float.IsInfinity(yawDeg))
                {
                    yawDeg = _smoothedYaw;
                }

                float prevYaw = _smoothedYaw;
                float projectedForwardSpeed = 0f;
                float projectedSidewaySpeed = 0f;
                bool ridingShipDeck = shipTransform != null && !inWater && !swimming && !grappling;

                if (ridingShipDeck)
                {
                    Vector3 targetLocal = shipTransform.InverseTransformPoint(pos);
                    if (!_hasShipLocalPose ||
                        _attachedShipTransform != shipTransform ||
                        (targetLocal - _smoothedShipLocalPos).sqrMagnitude > 100f)
                    {
                        _attachedShipTransform = shipTransform;
                        _smoothedShipLocalPos = targetLocal;
                        _prevShipLocalPos = targetLocal;
                        _smoothedYaw = yawDeg;
                        _hasShipLocalPose = true;
                        _hasPose = true;
                    }
                    else
                    {
                        _prevShipLocalPos = _smoothedShipLocalPos;
                        float localLerp = Mathf.Clamp01(safeDt * 14f);
                        _smoothedShipLocalPos = Vector3.Lerp(_smoothedShipLocalPos, targetLocal, localLerp);
                        _smoothedYaw = Mathf.LerpAngle(_smoothedYaw, yawDeg, Mathf.Clamp01(safeDt * 12f));
                    }

                    _smoothedPos = shipTransform.TransformPoint(_smoothedShipLocalPos);

                    Vector3 localDisp = _smoothedShipLocalPos - _prevShipLocalPos;
                    localDisp.y = 0f;
                    Vector3 worldDeckVel = safeDt > 0.0001f
                        ? shipTransform.TransformDirection(localDisp / safeDt)
                        : Vector3.zero;
                    worldDeckVel.y = 0f;

                    Quaternion facingRot = Quaternion.Euler(0f, _smoothedYaw, 0f);
                    Vector3 facingFwd = facingRot * Vector3.forward;
                    Vector3 facingRight = facingRot * Vector3.right;
                    projectedForwardSpeed = Vector3.Dot(worldDeckVel, facingFwd);
                    projectedSidewaySpeed = Vector3.Dot(worldDeckVel, facingRight);
                }
                else
                {
                    _hasShipLocalPose = false;
                    _attachedShipTransform = null;

                    Vector3 prevWorld = _smoothedPos;
                    if (!_hasPose || (pos - _smoothedPos).sqrMagnitude > 225f)
                    {
                        _smoothedPos = pos;
                        _smoothedYaw = yawDeg;
                        _hasPose = true;
                        prevWorld = pos;
                    }
                    else
                    {
                        float posLerp = Mathf.Clamp01(safeDt * 12f);
                        _smoothedPos = Vector3.Lerp(_smoothedPos, pos, posLerp);
                        _smoothedYaw = Mathf.LerpAngle(_smoothedYaw, yawDeg, Mathf.Clamp01(safeDt * 12f));
                    }

                    Vector3 worldVel = safeDt > 0.0001f ? (_smoothedPos - prevWorld) / safeDt : Vector3.zero;
                    worldVel.y = 0f;
                    Quaternion facingRot = Quaternion.Euler(0f, _smoothedYaw, 0f);
                    projectedForwardSpeed = Vector3.Dot(worldVel, facingRot * Vector3.forward);
                    projectedSidewaySpeed = Vector3.Dot(worldVel, facingRot * Vector3.right);
                }

                float yawDeltaRad = Mathf.DeltaAngle(prevYaw, yawDeg) * Mathf.Deg2Rad;
                float turnSpeed = safeDt > 0.0001f ? Mathf.Clamp(yawDeltaRad / safeDt, -4f, 4f) : 0f;

                _animPhase += safeDt * (swimming ? 4.5f : 2.8f);
                float visualBob = swimming ? Mathf.Sin(_animPhase) * 0.12f : 0f;
                Root.transform.position = new Vector3(_smoothedPos.x, _smoothedPos.y + visualBob, _smoothedPos.z);
                Root.transform.rotation = Quaternion.Euler(0f, _smoothedYaw, 0f);

                if (_actionCooldown > 0f)
                {
                    _actionCooldown = Mathf.Max(0f, _actionCooldown - safeDt);
                }

                if (_staggerTimer > 0f)
                {
                    _staggerTimer = Mathf.Max(0f, _staggerTimer - safeDt);
                }

                if (IsRealPlayerMesh && Animator != null && Animator.isActiveAndEnabled)
                {
                    if (Animator.fireEvents)
                    {
                        Animator.fireEvents = false;
                    }

                    HashSet<int> valid = EnsureAnimatorParams(this);
                    float safeServerSpeed = float.IsNaN(speed) || float.IsInfinity(speed)
                        ? 0f
                        : Mathf.Clamp(speed, -8f, 8f);

                    bool seatHelmsman = isHelmsman && ridingShipDeck && safeServerSpeed < 0.25f && !repairing;

                    float finalForwardSpeed;
                    float finalSidewaySpeed;
                    if (seatHelmsman || safeServerSpeed < 0.10f)
                    {
                        finalForwardSpeed = 0f;
                        finalSidewaySpeed = 0f;
                    }
                    else if (ridingShipDeck)
                    {
                        finalForwardSpeed = Mathf.Clamp(projectedForwardSpeed, -6f, 6f);
                        finalSidewaySpeed = Mathf.Clamp(projectedSidewaySpeed, -5f, 5f);
                        if (Mathf.Abs(finalForwardSpeed) < 0.08f && Mathf.Abs(finalSidewaySpeed) < 0.08f)
                        {
                            finalForwardSpeed = safeServerSpeed;
                        }
                    }
                    else
                    {
                        finalForwardSpeed = Mathf.Abs(projectedForwardSpeed) > 0.12f
                            ? Mathf.Clamp(projectedForwardSpeed, -6f, 6f)
                            : safeServerSpeed;
                        finalSidewaySpeed = Mathf.Clamp(projectedSidewaySpeed, -5f, 5f);
                    }

                    if (valid.Contains(HashForwardSpeed))
                    {
                        Animator.SetFloat(HashForwardSpeed, finalForwardSpeed);
                    }

                    if (valid.Contains(HashSidewaySpeed))
                    {
                        Animator.SetFloat(HashSidewaySpeed, finalSidewaySpeed);
                    }

                    if (valid.Contains(HashTurnSpeed))
                    {
                        Animator.SetFloat(HashTurnSpeed, seatHelmsman ? 0f : turnSpeed);
                    }

                    if (valid.Contains(HashAttachBoat))
                    {
                        Animator.SetBool(HashAttachBoat, seatHelmsman);
                    }
                    else if (valid.Contains(HashAttachChair))
                    {
                        Animator.SetBool(HashAttachChair, seatHelmsman);
                    }

                    if (valid.Contains(HashOnGround))
                    {
                        Animator.SetBool(HashOnGround, !swimming && !grappling);
                    }

                    if (valid.Contains(HashInWater))
                    {
                        Animator.SetBool(HashInWater, inWater || swimming);
                    }

                    if (valid.Contains(HashGrappling))
                    {
                        Animator.SetBool(HashGrappling, grappling);
                    }

                    if (valid.Contains(HashCrouching))
                    {
                        Animator.SetBool(HashCrouching, repairing && !swimming && !grappling && !seatHelmsman);
                    }

                    int activeStance = repairing ? 1 : _weaponStance;
                    _smoothedStateF = Mathf.Lerp(_smoothedStateF, activeStance, Mathf.Clamp01(safeDt * 10f));
                    if (valid.Contains(HashStateI))
                    {
                        Animator.SetInteger(HashStateI, activeStance);
                    }

                    if (valid.Contains(HashStateF))
                    {
                        Animator.SetFloat(HashStateF, _smoothedStateF);
                    }

                    if (firing && (!_wasFiring || _actionCooldown <= 0f))
                    {
                        _actionCooldown = 0.65f;
                        int trigger = SelectAttackTrigger(valid, _weaponStance);
                        if (valid.Contains(trigger))
                        {
                            Animator.SetTrigger(trigger);
                        }
                    }

                    if (throwingBomb && !_wasThrowingBomb)
                    {
                        int throwTrigger = valid.Contains(HashThrowBomb) ? HashThrowBomb : HashSwingLongsword0;
                        if (valid.Contains(throwTrigger))
                        {
                            Animator.SetTrigger(throwTrigger);
                        }
                    }

                    if (repairing)
                    {
                        _repairSwingTimer -= safeDt;
                        if (_repairSwingTimer <= 0f)
                        {
                            _repairSwingTimer = 0.85f;
                            int hammerTrigger = valid.Contains(HashSwingHammer) ? HashSwingHammer : HashSwingLongsword0;
                            if (valid.Contains(hammerTrigger))
                            {
                                Animator.SetTrigger(hammerTrigger);
                            }
                        }
                    }
                    else
                    {
                        _repairSwingTimer = 0f;
                    }

                    if (staggered && _staggerTimer <= 0f)
                    {
                        _staggerTimer = 1.4f;
                        if (valid.Contains(HashStagger))
                        {
                            Animator.SetTrigger(HashStagger);
                        }
                    }

                    if (waveRoar && !_wasRoaring)
                    {
                        int roarTrigger = valid.Contains(HashEmoteRoar)
                            ? HashEmoteRoar
                            : (valid.Contains(HashEat) ? HashEat : HashEmoteCheer);
                        if (valid.Contains(roarTrigger))
                        {
                            Animator.SetTrigger(roarTrigger);
                        }
                    }
                }
                else if (FallbackArmPivot != null)
                {
                    if (firing || repairing || throwingBomb)
                    {
                        FallbackArmPivot.localRotation = Quaternion.Euler(-28f + Mathf.Sin(_animPhase * 4f) * 14f, 0f, 0f);
                    }
                    else
                    {
                        FallbackArmPivot.localRotation = Quaternion.Euler(-8f + Mathf.Sin(_animPhase * 0.7f) * 4f, 0f, 0f);
                    }
                }

                _wasFiring = firing;
                _wasThrowingBomb = throwingBomb;
                _wasRoaring = waveRoar;
            }

            private static int SelectAttackTrigger(HashSet<int> valid, int weaponStance)
            {
                if (weaponStance == 10 && valid.Contains(HashCrossbowFire))
                {
                    return HashCrossbowFire;
                }

                if (weaponStance == 3 && valid.Contains(HashBowFire))
                {
                    return HashBowFire;
                }

                if (weaponStance == 11 && valid.Contains(HashKnifeStab0))
                {
                    return HashKnifeStab0;
                }

                return HashSwingLongsword0;
            }

            public void ApplyEquipment(
                int weaponHash,
                int chestHash,
                int legHash,
                int helmetHash,
                int capeHash,
                int shieldHash,
                int hairHash,
                int beardHash)
            {
                ApplyEquipment(
                    weaponHash,
                    chestHash,
                    legHash,
                    helmetHash,
                    capeHash,
                    shieldHash,
                    hairHash,
                    beardHash,
                    string.Empty);
            }

            public void ApplyEquipmentByNames(
                string weaponName,
                string chestName,
                string legName,
                string helmetName,
                string capeName,
                string shieldName,
                string hairName,
                string beardName,
                string utilityName = "")
            {
                string safeWeapon = ResolveSafeVisItemName(weaponName, "Bow");
                string safeChest = ResolveSafeVisItemName(chestName, "ArmorLeatherChest");
                string safeLegs = ResolveSafeVisItemName(legName, "ArmorLeatherLegs");
                string safeHelmet = ResolveSafeVisItemName(helmetName, "HelmetLeather");
                string safeCape = ResolveSafeVisItemName(capeName, "CapeLinen");
                string safeShield = string.IsNullOrWhiteSpace(shieldName)
                    ? string.Empty
                    : ResolveSafeVisItemName(shieldName, "ShieldWood");
                string safeHair = ResolveSafeVisItemName(hairName, "Hair1");
                string safeBeard = ResolveSafeVisItemName(beardName, "Beard1");
                string safeUtility = ResolveSafeVisItemName(utilityName, string.Empty);

                ApplyEquipment(
                    HashOrZero(safeWeapon),
                    HashOrZero(safeChest),
                    HashOrZero(safeLegs),
                    HashOrZero(safeHelmet),
                    HashOrZero(safeCape),
                    HashOrZero(safeShield),
                    HashOrZero(safeHair),
                    HashOrZero(safeBeard),
                    safeUtility);
            }

            public void ApplyEquipment(
                int weaponHash,
                int chestHash,
                int legHash,
                int helmetHash,
                int capeHash,
                int shieldHash,
                int hairHash,
                int beardHash,
                string utilityName)
            {
                if (GUIManager.IsHeadless() || VisEquipment == null || Root == null)
                {
                    return;
                }

                // Never attach equipment before ObjectDB is ready; retry on next sync tick so
                // Valheim VisEquipment never logs "Missing attach item".
                if (ObjectDB.instance == null)
                {
                    return;
                }

                int safeWeaponHash = ResolveSafeVisItemHash(weaponHash, "Bow");
                int safeChestHash = ResolveSafeVisItemHash(chestHash, "ArmorLeatherChest");
                int safeLegHash = ResolveSafeVisItemHash(legHash, "ArmorLeatherLegs");
                int safeHelmetHash = ResolveSafeVisItemHash(helmetHash, "HelmetLeather");
                int safeCapeHash = ResolveSafeVisItemHash(capeHash, "CapeLinen");
                int safeShieldHash = ResolveSafeVisItemHash(shieldHash, "ShieldWood");
                int safeHairHash = ResolveSafeVisItemHash(hairHash, "Hair1");
                int safeBeardHash = ResolveSafeVisItemHash(beardHash, "Beard1");
                string safeUtility = ResolveSafeVisItemName(utilityName, string.Empty);
                int safeUtilityHash = HashOrZero(safeUtility);

                if (_equipmentApplied &&
                    _weaponHash == safeWeaponHash &&
                    _chestHash == safeChestHash &&
                    _legHash == safeLegHash &&
                    _helmetHash == safeHelmetHash &&
                    _capeHash == safeCapeHash &&
                    _shieldHash == safeShieldHash &&
                    _hairHash == safeHairHash &&
                    _beardHash == safeBeardHash &&
                    string.Equals(_utilityName, safeUtility, StringComparison.Ordinal))
                {
                    return;
                }

                _weaponHash = safeWeaponHash;
                _chestHash = safeChestHash;
                _legHash = safeLegHash;
                _helmetHash = safeHelmetHash;
                _capeHash = safeCapeHash;
                _shieldHash = safeShieldHash;
                _hairHash = safeHairHash;
                _beardHash = safeBeardHash;
                _utilityName = safeUtility;
                _equipmentApplied = true;

                int shoulderVariant = Math.Abs(TeamId) % 5;
                int shieldVariant = Math.Abs(TeamId) % 4;

                ZNetView dummy = EnsureDummyZeroZdoNetView();
                if (dummy == null)
                {
                    return;
                }

                VisEquipment.m_nViewOverride = dummy;
                VisEquipment.m_nview = dummy;
                VisEquipment.m_isPlayer = true;
                VisEquipment.SetChestItem(safeChestHash);
                VisEquipment.SetLegItem(safeLegHash);
                VisEquipment.SetHelmetItem(safeHelmetHash);
                VisEquipment.SetBeardItem(safeBeardHash);
                VisEquipment.SetHairItem(safeHairHash);
                VisEquipment.SetShoulderItem(safeCapeHash, shoulderVariant, 1);
                VisEquipment.SetRightItem(safeWeaponHash, 1);
                VisEquipment.SetLeftItem(safeShieldHash, shieldVariant, 1);
                VisEquipment.SetUtilityItem(safeUtilityHash);
                VisEquipment.UpdateVisuals();

                _weaponStance = ResolveWeaponStanceByHash(safeWeaponHash);
                _smoothedStateF = _weaponStance;
                if (IsRealPlayerMesh && Animator != null && Animator.isActiveAndEnabled)
                {
                    HashSet<int> valid = EnsureAnimatorParams(this);
                    if (valid.Contains(HashStateI))
                    {
                        Animator.SetInteger(HashStateI, _weaponStance);
                    }

                    if (valid.Contains(HashStateF))
                    {
                        Animator.SetFloat(HashStateF, _smoothedStateF);
                    }
                }
            }

            public void SetActive(bool active)
            {
                if (Root != null && Root.activeSelf != active)
                {
                    Root.SetActive(active);
                }
            }

            public void Dispose()
            {
                if (Root != null)
                {
                    UnityEngine.Object.Destroy(Root);
                    Root = null;
                }

                Animator = null;
                VisEquipment = null;
                FallbackArmPivot = null;
                ValidAnimatorParams = null;
                ActiveProxies.Remove(this);
            }
        }

        /// <summary>
        /// Verifies that <paramref name="itemName"/> (or <paramref name="fallbackItemName"/>) exists in
        /// <see cref="ObjectDB.instance"/> before passing it to <see cref="VisEquipment"/> setters,
        /// eliminating <c>"Missing attach item"</c> warnings. Returns <c>""</c> if neither exists.
        /// </summary>
        public static string ResolveSafeVisItemName(string itemName, string fallbackItemName = "")
        {
            ObjectDB odb = ObjectDB.instance;
            if (odb == null)
            {
                return string.Empty;
            }

            if (!string.IsNullOrWhiteSpace(itemName))
            {
                string candidate = itemName.Trim();
                if (odb.GetItemPrefab(candidate) != null)
                {
                    return candidate;
                }
            }

            if (!string.IsNullOrWhiteSpace(fallbackItemName))
            {
                string fallback = fallbackItemName.Trim();
                if (odb.GetItemPrefab(fallback) != null)
                {
                    return fallback;
                }
            }

            return string.Empty;
        }

        /// <summary>
        /// Validates a prefab name via <see cref="ResolveSafeVisItemName"/> and returns its stable hash
        /// (or <c>0</c> if unavailable in <see cref="ObjectDB.instance"/>).
        /// </summary>
        public static int SafeHashOrZero(string itemName, string fallbackItemName = "")
        {
            string safeName = ResolveSafeVisItemName(itemName, fallbackItemName);
            return HashOrZero(safeName);
        }

        /// <summary>
        /// Validates a synced equipment item hash against <see cref="ObjectDB.instance"/> before calling
        /// <see cref="VisEquipment"/> setters. Preserves intentional <c>0</c> (empty slot) values and
        /// falls back via <see cref="ResolveSafeVisItemName"/> or <c>0</c> when a non-zero hash is missing.
        /// </summary>
        public static int ResolveSafeVisItemHash(int itemHash, string fallbackItemName = "")
        {
            if (itemHash == 0)
            {
                return 0;
            }

            ObjectDB odb = ObjectDB.instance;
            if (odb == null)
            {
                return 0;
            }

            if (odb.GetItemPrefab(itemHash) != null)
            {
                return itemHash;
            }

            string safeFallback = ResolveSafeVisItemName(fallbackItemName, string.Empty);
            return HashOrZero(safeFallback);
        }

        public static int HashOrZero(string prefabName)
        {
            return string.IsNullOrWhiteSpace(prefabName) ? 0 : prefabName.Trim().GetStableHashCode();
        }

        public static VikingVisualProxy CreateProxy(string displayName, int teamId, FloodBotSyncEntry initial)
        {
            if (GUIManager.IsHeadless())
            {
                return null;
            }

            Vector3 spawnPos = initial != null
                ? new Vector3(initial.PosX, initial.PosY, initial.PosZ)
                : Vector3.zero;
            float spawnYaw = initial != null ? initial.YawDeg : 0f;

            GameObject prefab = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab("Player") : null;
            if (prefab == null)
            {
                return CreateProceduralFallbackProxy(displayName, teamId, spawnPos, spawnYaw);
            }

            GameObject staging = EnsureStagingHolder();
            if (staging == null)
            {
                return CreateProceduralFallbackProxy(displayName, teamId, spawnPos, spawnYaw);
            }

            GameObject clone = null;
            bool prevForceDisable = ZNetView.m_forceDisableInit;
            ZNetView.m_forceDisableInit = true;
            try
            {
                clone = UnityEngine.Object.Instantiate(prefab, Vector3.zero, Quaternion.identity, staging.transform);
            }
            finally
            {
                ZNetView.m_forceDisableInit = prevForceDisable;
            }

            if (clone == null)
            {
                return CreateProceduralFallbackProxy(displayName, teamId, spawnPos, spawnYaw);
            }

            try
            {
                clone.name = $"VF_VikingProxy_{teamId}_{(string.IsNullOrEmpty(displayName) ? "Jarl" : displayName)}";
                StripCloneInDependencyOrder(clone);
                Character.s_characters?.RemoveAll(c => c == null);

                VisEquipment visEq = clone.GetComponent<VisEquipment>() ?? clone.GetComponentInChildren<VisEquipment>(true);
                if (visEq != null)
                {
                    ZNetView dummy = EnsureDummyZeroZdoNetView();
                    visEq.m_nViewOverride = dummy;
                    visEq.m_nview = dummy;
                    visEq.m_isPlayer = true;
                    visEq.SetModel(0);
                    visEq.SetSkinColor(new Vector3(0.92f, 0.78f, 0.68f));
                    visEq.SetHairColor(HairPalette[Math.Abs(teamId + (initial != null ? initial.BotId : 0)) % HairPalette.Length]);
                }

                Animator animator = clone.GetComponentInChildren<Animator>(true);
                if (animator != null)
                {
                    animator.fireEvents = false;
                    animator.applyRootMotion = false;
                    animator.cullingMode = AnimatorCullingMode.CullUpdateTransforms;
                }

                clone.transform.SetParent(null, false);
                clone.transform.SetPositionAndRotation(spawnPos, Quaternion.Euler(0f, spawnYaw, 0f));
                clone.SetActive(true);

                var proxy = new VikingVisualProxy
                {
                    Root = clone,
                    Animator = animator,
                    VisEquipment = visEq,
                    IsRealPlayerMesh = true,
                    TeamId = teamId,
                    DisplayName = displayName ?? string.Empty
                };

                if (animator != null)
                {
                    EnsureAnimatorParams(proxy);
                }

                if (visEq != null)
                {
                    if (initial != null)
                    {
                        proxy.ApplyEquipment(
                            initial.WeaponHash,
                            initial.ChestHash,
                            initial.LegHash,
                            initial.HelmetHash,
                            initial.CapeHash,
                            initial.ShieldHash,
                            initial.HairHash,
                            initial.BeardHash);
                    }
                    else
                    {
                        visEq.UpdateVisuals();
                    }
                }

                ActiveProxies.Add(proxy);
                return proxy;
            }
            catch (Exception ex)
            {
                Jotunn.Logger.LogWarning($"[VikingVisualCloneFactory] Failed to initialize skinned Viking proxy '{displayName}': {ex.Message}. Falling back to procedural proxy.");
                if (clone != null)
                {
                    UnityEngine.Object.Destroy(clone);
                }

                Character.s_characters?.RemoveAll(c => c == null);
                return CreateProceduralFallbackProxy(displayName, teamId, spawnPos, spawnYaw);
            }
        }

        public static void DisposeAll()
        {
            for (int i = ActiveProxies.Count - 1; i >= 0; i--)
            {
                VikingVisualProxy proxy = ActiveProxies[i];
                if (proxy != null && proxy.Root != null)
                {
                    UnityEngine.Object.Destroy(proxy.Root);
                    proxy.Root = null;
                }
            }

            ActiveProxies.Clear();

            if (_stagingHolder != null)
            {
                UnityEngine.Object.Destroy(_stagingHolder);
                _stagingHolder = null;
            }

            if (_dummyNetViewHolder != null)
            {
                UnityEngine.Object.Destroy(_dummyNetViewHolder);
                _dummyNetViewHolder = null;
            }

            _dummyZeroZdoNetView = null;
        }

        private static void StripCloneInDependencyOrder(GameObject root)
        {
            if (root == null)
            {
                return;
            }

            try
            {
                SharedComponents.Clear();
                Stage1Gameplay.Clear();
                Stage2Bridges.Clear();
                Stage3NetView.Clear();
                Stage4Physics.Clear();

                root.GetComponentsInChildren(true, SharedComponents);
                for (int i = 0; i < SharedComponents.Count; i++)
                {
                    Component comp = SharedComponents[i];
                    if (comp == null)
                    {
                        continue;
                    }

                    if (comp is Player ||
                        comp is PlayerController ||
                        comp is Humanoid ||
                        comp is MonsterAI ||
                        comp is BaseAI ||
                        comp is Character ||
                        comp is Skills ||
                        comp is Ragdoll)
                    {
                        Stage1Gameplay.Add(comp);
                    }
                    else if (comp is CharacterAnimEvent ||
                             comp is FootStep ||
                             comp is Talker ||
                             comp is ZSyncTransform ||
                             comp is ZSyncAnimation ||
                             comp is ImpactEffect ||
                             comp is Floating ||
                             comp is ZSFX ||
                             comp is AudioSource)
                    {
                        Stage2Bridges.Add(comp);
                    }
                    else if (comp is ZNetView)
                    {
                        Stage3NetView.Add(comp);
                    }
                    else if (comp is Joint || comp is Collider || comp is Rigidbody)
                    {
                        Stage4Physics.Add(comp);
                    }
                }

                DestroyComponentsImmediate(Stage1Gameplay);
                DestroyComponentsImmediate(Stage2Bridges);
                DestroyComponentsImmediate(Stage3NetView);

                for (int i = 0; i < Stage4Physics.Count; i++)
                {
                    if (Stage4Physics[i] is Joint && Stage4Physics[i] != null)
                    {
                        UnityEngine.Object.DestroyImmediate(Stage4Physics[i], false);
                    }
                }

                for (int i = 0; i < Stage4Physics.Count; i++)
                {
                    if (Stage4Physics[i] is Collider && Stage4Physics[i] != null)
                    {
                        UnityEngine.Object.DestroyImmediate(Stage4Physics[i], false);
                    }
                }

                for (int i = 0; i < Stage4Physics.Count; i++)
                {
                    if (Stage4Physics[i] is Rigidbody && Stage4Physics[i] != null)
                    {
                        UnityEngine.Object.DestroyImmediate(Stage4Physics[i], false);
                    }
                }
            }
            finally
            {
                SharedComponents.Clear();
                Stage1Gameplay.Clear();
                Stage2Bridges.Clear();
                Stage3NetView.Clear();
                Stage4Physics.Clear();
            }
        }

        private static void DestroyComponentsImmediate(List<Component> list)
        {
            for (int i = 0; i < list.Count; i++)
            {
                Component comp = list[i];
                if (comp != null)
                {
                    UnityEngine.Object.DestroyImmediate(comp, false);
                }
            }
        }

        private static HashSet<int> EnsureAnimatorParams(VikingVisualProxy proxy)
        {
            if (proxy.ValidAnimatorParams != null)
            {
                return proxy.ValidAnimatorParams;
            }

            var set = new HashSet<int>();
            if (proxy.Animator != null)
            {
                AnimatorControllerParameter[] parameters = proxy.Animator.parameters;
                if (parameters != null)
                {
                    for (int i = 0; i < parameters.Length; i++)
                    {
                        set.Add(parameters[i].nameHash);
                    }
                }
            }

            proxy.ValidAnimatorParams = set;
            return set;
        }

        private static VikingVisualProxy CreateProceduralFallbackProxy(
            string displayName,
            int teamId,
            Vector3 worldPos,
            float yawDeg)
        {
            var root = new GameObject("VF_VikingFallback_" + (displayName ?? "Bot"));
            root.transform.SetPositionAndRotation(worldPos, Quaternion.Euler(0f, yawDeg, 0f));

            GameObject fallbackPrefab = ResolveFallbackVikingPrefab(teamId, out string resolvedPrefabName);
            if (fallbackPrefab != null)
            {
                GameObject staging = EnsureStagingHolder();
                if (staging != null)
                {
                    GameObject visual = null;
                    bool prevForceDisable = ZNetView.m_forceDisableInit;
                    ZNetView.m_forceDisableInit = true;
                    try
                    {
                        visual = UnityEngine.Object.Instantiate(fallbackPrefab, Vector3.zero, Quaternion.identity, staging.transform);
                    }
                    finally
                    {
                        ZNetView.m_forceDisableInit = prevForceDisable;
                    }

                    if (visual != null)
                    {
                        visual.name = "FallbackVisual";
                        StripFallbackDecorativeComponents(visual);
                        visual.transform.SetParent(root.transform, false);
                        bool isBanner = !string.IsNullOrEmpty(resolvedPrefabName) &&
                                        resolvedPrefabName.StartsWith("piece_banner", StringComparison.OrdinalIgnoreCase);
                        visual.transform.localPosition = isBanner ? new Vector3(0f, 1.85f, 0f) : Vector3.zero;
                        visual.transform.localRotation = Quaternion.identity;
                        visual.SetActive(true);
                    }
                }
            }

            var pivotObj = new GameObject("WeaponArmPivot");
            pivotObj.transform.SetParent(root.transform, false);
            pivotObj.transform.localPosition = new Vector3(0.34f, 1.22f, 0.08f);

            var proxy = new VikingVisualProxy
            {
                Root = root,
                Animator = null,
                VisEquipment = null,
                FallbackArmPivot = pivotObj.transform,
                IsRealPlayerMesh = false,
                TeamId = teamId,
                DisplayName = displayName ?? string.Empty
            };

            ActiveProxies.Add(proxy);
            return proxy;
        }

        private static GameObject ResolveFallbackVikingPrefab(int teamId, out string resolvedName)
        {
            resolvedName = string.Empty;
            ZNetScene netScene = ZNetScene.instance;
            if (netScene == null)
            {
                return null;
            }

            GameObject armorStand = netScene.GetPrefab("armor_stand");
            if (armorStand != null)
            {
                resolvedName = "armor_stand";
                return armorStand;
            }

            int slot = teamId > 0 ? ((teamId - 1) % TeamBannerPrefabs.Length + TeamBannerPrefabs.Length) % TeamBannerPrefabs.Length : 0;
            string teamBannerName = TeamBannerPrefabs[slot];
            GameObject teamBanner = netScene.GetPrefab(teamBannerName);
            if (teamBanner != null)
            {
                resolvedName = teamBannerName;
                return teamBanner;
            }

            for (int i = 0; i < FallbackVikingPrefabs.Length; i++)
            {
                string candidate = FallbackVikingPrefabs[i];
                if (string.Equals(candidate, teamBannerName, StringComparison.Ordinal))
                {
                    continue;
                }

                GameObject prefab = netScene.GetPrefab(candidate);
                if (prefab != null)
                {
                    resolvedName = candidate;
                    return prefab;
                }
            }

            return null;
        }

        private static void StripFallbackDecorativeComponents(GameObject root)
        {
            if (root == null)
            {
                return;
            }

            MonoBehaviour[] behaviours = root.GetComponentsInChildren<MonoBehaviour>(true);
            for (int i = 0; i < behaviours.Length; i++)
            {
                MonoBehaviour mb = behaviours[i];
                if (mb == null)
                {
                    continue;
                }

                string typeName = mb.GetType().Name;
                if (string.Equals(typeName, "ArmorStand", StringComparison.Ordinal) ||
                    string.Equals(typeName, "ItemStand", StringComparison.Ordinal))
                {
                    UnityEngine.Object.DestroyImmediate(mb, false);
                }
            }

            DestroyFallbackComponentsImmediate<EffectArea>(root);
            DestroyFallbackComponentsImmediate<RandomMaterialValues>(root);
            DestroyFallbackComponentsImmediate<MaterialVariation>(root);
            DestroyFallbackComponentsImmediate<StaticPhysics>(root);
            DestroyFallbackComponentsImmediate<CinderSpawner>(root);
            DestroyFallbackComponentsImmediate<Fireplace>(root);
            DestroyFallbackComponentsImmediate<SmokeSpawner>(root);
            DestroyFallbackComponentsImmediate<Piece>(root);
            DestroyFallbackComponentsImmediate<WearNTear>(root);
            DestroyFallbackComponentsImmediate<ZSyncTransform>(root);
            DestroyFallbackComponentsImmediate<ZNetView>(root);
            DestroyFallbackComponentsImmediate<Joint>(root);
            DestroyFallbackComponentsImmediate<Collider>(root);
            DestroyFallbackComponentsImmediate<Rigidbody>(root);
        }

        private static void DestroyFallbackComponentsImmediate<T>(GameObject root) where T : Component
        {
            T[] components = root.GetComponentsInChildren<T>(true);
            for (int i = 0; i < components.Length; i++)
            {
                if (components[i] != null)
                {
                    UnityEngine.Object.DestroyImmediate(components[i], false);
                }
            }
        }

        private static GameObject EnsureStagingHolder()
        {
            if (_stagingHolder == null)
            {
                _stagingHolder = new GameObject("VF_VikingCloneStaging");
                _stagingHolder.SetActive(false);
                _stagingHolder.hideFlags = HideFlags.HideAndDontSave;
                UnityEngine.Object.DontDestroyOnLoad(_stagingHolder);
            }
            else if (_stagingHolder.activeSelf)
            {
                _stagingHolder.SetActive(false);
            }

            return _stagingHolder;
        }

        private static ZNetView EnsureDummyZeroZdoNetView()
        {
            if (_dummyNetViewHolder == null)
            {
                _dummyNetViewHolder = new GameObject("VF_ZeroZdoNetViewHolder");
                _dummyNetViewHolder.SetActive(false);
                _dummyNetViewHolder.hideFlags = HideFlags.HideAndDontSave;
                UnityEngine.Object.DontDestroyOnLoad(_dummyNetViewHolder);
                _dummyZeroZdoNetView = null;
            }
            else if (_dummyNetViewHolder.activeSelf)
            {
                _dummyNetViewHolder.SetActive(false);
            }

            if (_dummyZeroZdoNetView == null)
            {
                bool prevForceDisable = ZNetView.m_forceDisableInit;
                ZNetView.m_forceDisableInit = true;
                try
                {
                    _dummyZeroZdoNetView = _dummyNetViewHolder.AddComponent<ZNetView>();
                }
                finally
                {
                    ZNetView.m_forceDisableInit = prevForceDisable;
                }
            }

            return _dummyZeroZdoNetView;
        }
    }
}
