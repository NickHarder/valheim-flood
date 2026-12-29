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
        private static readonly int HashOnGround = Animator.StringToHash("onground");
        private static readonly int HashInWater = Animator.StringToHash("inWater");
        private static readonly int HashBowFire = Animator.StringToHash("bow_fire");
        private static readonly int HashSwingLongsword = Animator.StringToHash("swing_longsword");
        private static readonly int HashThrow = Animator.StringToHash("throw");
        private static readonly int HashEmoteCheer = Animator.StringToHash("emote_cheer");

        private static readonly Color[] TeamCloakColors =
        {
            new Color(0.86f, 0.24f, 0.20f, 1f),
            new Color(0.24f, 0.56f, 0.92f, 1f),
            new Color(0.92f, 0.72f, 0.18f, 1f),
            new Color(0.26f, 0.80f, 0.42f, 1f)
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
        private static readonly List<Material> FallbackMaterials = new List<Material>(16);

        private static GameObject _stagingHolder;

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
            private bool _equipmentApplied;

            private bool _hasPose;
            private Vector3 _smoothedPos;
            private float _smoothedYaw;
            private float _animPhase;
            private float _actionCooldown;
            private bool _wasFiring;
            private bool _wasThrowingBomb;
            private float _repairSwingTimer;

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
                if (Root == null || GUIManager.IsHeadless())
                {
                    return;
                }

                float safeDt = dt > 0f && !float.IsNaN(dt) && !float.IsInfinity(dt)
                    ? Mathf.Min(dt, 0.25f)
                    : 0.016f;

                if (float.IsNaN(pos.x) || float.IsNaN(pos.y) || float.IsNaN(pos.z))
                {
                    return;
                }

                if (!_hasPose || (pos - _smoothedPos).sqrMagnitude > 225f)
                {
                    _smoothedPos = pos;
                    _smoothedYaw = yawDeg;
                    _hasPose = true;
                }
                else
                {
                    float posLerp = Mathf.Clamp01(safeDt * 12f);
                    _smoothedPos = Vector3.Lerp(_smoothedPos, pos, posLerp);
                    _smoothedYaw = Mathf.LerpAngle(_smoothedYaw, yawDeg, Mathf.Clamp01(safeDt * 12f));
                }

                float prevYaw = _smoothedYaw;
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

                if (IsRealPlayerMesh && Animator != null && Animator.isActiveAndEnabled)
                {
                    if (Animator.fireEvents)
                    {
                        Animator.fireEvents = false;
                    }

                    HashSet<int> valid = EnsureAnimatorParams(this);
                    float safeSpeed = float.IsNaN(speed) || float.IsInfinity(speed)
                        ? 0f
                        : Mathf.Clamp(speed, -8f, 8f);

                    if (valid.Contains(HashForwardSpeed))
                    {
                        Animator.SetFloat(HashForwardSpeed, safeSpeed);
                    }

                    if (valid.Contains(HashSidewaySpeed))
                    {
                        Animator.SetFloat(HashSidewaySpeed, 0f);
                    }

                    if (valid.Contains(HashTurnSpeed))
                    {
                        Animator.SetFloat(HashTurnSpeed, turnSpeed);
                    }

                    if (valid.Contains(HashOnGround))
                    {
                        Animator.SetBool(HashOnGround, !swimming);
                    }

                    if (valid.Contains(HashInWater))
                    {
                        Animator.SetBool(HashInWater, inWater || swimming);
                    }

                    if (firing && (!_wasFiring || _actionCooldown <= 0f))
                    {
                        _actionCooldown = 0.65f;
                        int trigger = valid.Contains(HashBowFire) ? HashBowFire : HashSwingLongsword;
                        if (valid.Contains(trigger))
                        {
                            Animator.SetTrigger(trigger);
                        }
                    }

                    if (throwingBomb && !_wasThrowingBomb)
                    {
                        int throwTrigger = valid.Contains(HashThrow) ? HashThrow : HashSwingLongsword;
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
                            _repairSwingTimer = 0.65f;
                            if (valid.Contains(HashSwingLongsword))
                            {
                                Animator.SetTrigger(HashSwingLongsword);
                            }
                        }
                    }
                    else
                    {
                        _repairSwingTimer = 0f;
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
                if (GUIManager.IsHeadless() || VisEquipment == null || Root == null)
                {
                    return;
                }

                if (_equipmentApplied &&
                    _weaponHash == weaponHash &&
                    _chestHash == chestHash &&
                    _legHash == legHash &&
                    _helmetHash == helmetHash &&
                    _capeHash == capeHash &&
                    _shieldHash == shieldHash &&
                    _hairHash == hairHash &&
                    _beardHash == beardHash)
                {
                    return;
                }

                _weaponHash = weaponHash;
                _chestHash = chestHash;
                _legHash = legHash;
                _helmetHash = helmetHash;
                _capeHash = capeHash;
                _shieldHash = shieldHash;
                _hairHash = hairHash;
                _beardHash = beardHash;
                _equipmentApplied = true;

                int shoulderVariant = Math.Abs(TeamId) % 5;
                int shieldVariant = Math.Abs(TeamId) % 4;

                VisEquipment.m_nview = null;
                VisEquipment.m_isPlayer = true;
                VisEquipment.SetChestItem(chestHash);
                VisEquipment.SetLegItem(legHash);
                VisEquipment.SetHelmetItem(helmetHash);
                VisEquipment.SetBeardItem(beardHash);
                VisEquipment.SetHairItem(hairHash);
                VisEquipment.SetShoulderItem(capeHash, shoulderVariant, 1);
                VisEquipment.SetRightItem(weaponHash, 1);
                VisEquipment.SetLeftItem(shieldHash, shieldVariant, 1);
                VisEquipment.UpdateVisuals();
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

            clone.name = $"VF_VikingProxy_{teamId}_{(string.IsNullOrEmpty(displayName) ? "Jarl" : displayName)}";
            StripCloneInDependencyOrder(clone);

            VisEquipment visEq = clone.GetComponent<VisEquipment>() ?? clone.GetComponentInChildren<VisEquipment>(true);
            if (visEq != null)
            {
                visEq.m_nview = null;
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

            for (int i = 0; i < FallbackMaterials.Count; i++)
            {
                if (FallbackMaterials[i] != null)
                {
                    UnityEngine.Object.Destroy(FallbackMaterials[i]);
                }
            }

            FallbackMaterials.Clear();

            if (_stagingHolder != null)
            {
                UnityEngine.Object.Destroy(_stagingHolder);
                _stagingHolder = null;
            }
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

            Color cloakColor = TeamCloakColors[Math.Abs(Math.Max(0, teamId - 1)) % TeamCloakColors.Length];
            Material tunicMat = CreateSolidMaterial(cloakColor);
            Material ironMat = CreateSolidMaterial(new Color(0.55f, 0.58f, 0.62f, 1f));
            Material woodMat = CreateSolidMaterial(new Color(0.46f, 0.30f, 0.16f, 1f));
            Material skinMat = CreateSolidMaterial(new Color(0.84f, 0.68f, 0.55f, 1f));

            CreateVisualPrimitive(PrimitiveType.Capsule, "Torso", root.transform, new Vector3(0f, 0.95f, 0f), new Vector3(0.55f, 0.55f, 0.45f), tunicMat);
            CreateVisualPrimitive(PrimitiveType.Sphere, "Head", root.transform, new Vector3(0f, 1.68f, 0f), new Vector3(0.38f, 0.38f, 0.38f), skinMat);
            CreateVisualPrimitive(PrimitiveType.Sphere, "Helm", root.transform, new Vector3(0f, 1.80f, 0f), new Vector3(0.42f, 0.24f, 0.42f), ironMat);
            CreateVisualPrimitive(PrimitiveType.Cylinder, "Shield", root.transform, new Vector3(-0.36f, 1.05f, 0.15f), new Vector3(0.58f, 0.06f, 0.58f), woodMat)
                .transform.localRotation = Quaternion.Euler(90f, 0f, 25f);

            var pivotObj = new GameObject("WeaponArmPivot");
            pivotObj.transform.SetParent(root.transform, false);
            pivotObj.transform.localPosition = new Vector3(0.34f, 1.22f, 0.08f);
            CreateVisualPrimitive(PrimitiveType.Cube, "WeaponStave", pivotObj.transform, new Vector3(0f, 0f, 0.38f), new Vector3(0.08f, 0.95f, 0.08f), woodMat);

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
            FallbackMaterials.Add(mat);
            return mat;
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
    }
}
