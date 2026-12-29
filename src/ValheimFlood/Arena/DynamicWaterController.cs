using System.Collections.Generic;
using Jotunn.Managers;
using UnityEngine;
using ValheimFlood.Core;

namespace ValheimFlood.Arena
{
    /// <summary>
    /// Manages the Sky Basin rising tide elevation, temporary 8-second Basalt Bomb floating pads,
    /// client-side animated water plane visuals, and zero-ZDO circling visual Sea Serpents.
    /// All visual/mesh/shader creation is strictly gated behind !GUIManager.IsHeadless().
    /// </summary>
    public static class DynamicWaterController
    {
        public const float DefaultBasaltPadLifetimeSec = 8.0f;
        public const float SuddenTideRiseRateMetersPerSec = 0.25f;
        private const float WaterPlaneSizeMeters = 92f;
        private const int VisualSerpentCount = 2;

        private sealed class ActiveBasaltPad
        {
            public ZDOID ZdoId;
            public float RemainingSeconds;
        }

        private static readonly List<ActiveBasaltPad> ActiveBasaltPads = new List<ActiveBasaltPad>();
        private static readonly List<GameObject> VisualSerpents = new List<GameObject>();

        private static GameObject _visualRoot;
        private static GameObject _waterPlane;
        private static Material _waterMaterial;
        private static float _visualClock;
        private static bool _serpentsSpawnAttempted;

        public static float CurrentWaterY { get; private set; } = FloodConstants.DryWaterY;

        public static float TargetWaterY { get; private set; } = FloodConstants.DryWaterY;

        public static bool IsFloodActive { get; private set; }

        public static float CurrentRiseRate { get; private set; }

        public static void ResetToDry()
        {
            float dryY = FloodBasinManager.DryWaterWorldY;
            CurrentWaterY = dryY;
            TargetWaterY = dryY;
            CurrentRiseRate = 0f;
            IsFloodActive = false;

            if (ZNet.instance != null && ZNet.instance.IsServer() && ZDOMan.instance != null && ActiveBasaltPads.Count > 0)
            {
                long sessionId = ZDOMan.GetSessionID();
                for (int i = 0; i < ActiveBasaltPads.Count; i++)
                {
                    ZDO zdo = ZDOMan.instance.GetZDO(ActiveBasaltPads[i].ZdoId);
                    if (zdo != null && zdo.IsValid())
                    {
                        if (!zdo.IsOwner())
                        {
                            zdo.SetOwner(sessionId);
                        }

                        ZDOMan.instance.DestroyZDO(zdo);
                    }
                }
            }

            ActiveBasaltPads.Clear();
            CleanupVisuals();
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

            if (!floodActive)
            {
                CleanupVisuals();
            }
        }

        public static void TickServer(float dt, bool suddenTideOvertime)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer() || dt <= 0f)
            {
                return;
            }

            if (IsFloodActive)
            {
                if (suddenTideOvertime)
                {
                    float maxOvertimeY = FloodBasinManager.BasinOrigin.y + 18.0f;
                    CurrentWaterY = Mathf.Min(maxOvertimeY, CurrentWaterY + SuddenTideRiseRateMetersPerSec * dt);
                    TargetWaterY = Mathf.Max(TargetWaterY, CurrentWaterY);
                    CurrentRiseRate = SuddenTideRiseRateMetersPerSec;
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
        }

        public static void TickClientVisuals(float dt)
        {
            if (GUIManager.IsHeadless())
            {
                return;
            }

            if (!IsFloodActive)
            {
                if (_visualRoot != null)
                {
                    CleanupVisuals();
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

            EnsureWaterVisuals();
            UpdateWaterPlaneVisual();
            UpdateVisualSerpents();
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
            VisualSerpents.Clear();
            _serpentsSpawnAttempted = false;

            if (_waterPlane != null)
            {
                UnityEngine.Object.Destroy(_waterPlane);
                _waterPlane = null;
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
                    if (!zdo.IsOwner())
                    {
                        zdo.SetOwner(sessionId);
                    }

                    ZDOMan.instance.DestroyZDO(zdo);
                    ActiveBasaltPads.RemoveAt(i);
                    continue;
                }

                if (zdo.IsOwner())
                {
                    Vector3 pos = zdo.GetPosition();
                    float bob = Mathf.Sin(Time.time * 2.5f + i) * 0.08f;
                    zdo.SetPosition(new Vector3(pos.x, CurrentWaterY + bob, pos.z));
                }
            }
        }

        private static void EnsureWaterVisuals()
        {
            if (_visualRoot == null)
            {
                _visualRoot = new GameObject("ValheimFlood_WaterVisuals");
            }

            if (_waterPlane == null)
            {
                _waterPlane = GameObject.CreatePrimitive(PrimitiveType.Quad);
                _waterPlane.name = "ValheimFlood_WaterPlane";
                _waterPlane.transform.SetParent(_visualRoot.transform, false);
                _waterPlane.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
                _waterPlane.transform.localScale = new Vector3(WaterPlaneSizeMeters, WaterPlaneSizeMeters, 1f);

                Collider col = _waterPlane.GetComponent<Collider>();
                if (col != null)
                {
                    UnityEngine.Object.Destroy(col);
                }

                Renderer renderer = _waterPlane.GetComponent<Renderer>();
                if (renderer != null)
                {
                    _waterMaterial = CreateBasinWaterMaterial();
                    if (_waterMaterial != null)
                    {
                        renderer.sharedMaterial = _waterMaterial;
                    }

                    renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    renderer.receiveShadows = false;
                }
            }

            if (!_serpentsSpawnAttempted && VisualSerpents.Count < VisualSerpentCount && ZNetScene.instance != null)
            {
                _serpentsSpawnAttempted = true;
                SpawnZeroZdoVisualSerpents();
            }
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
                    ZNetView.m_forceDisableInit = true;
                    try
                    {
                        clone = UnityEngine.Object.Instantiate(serpentPrefab, stagingHolder.transform, false);
                    }
                    finally
                    {
                        ZNetView.m_forceDisableInit = false;
                    }

                    if (clone == null)
                    {
                        continue;
                    }

                    clone.name = $"ValheimFlood_VisualSerpent_{i + 1}";
                    StripNetworkAiAndPhysics(clone);
                    clone.transform.SetParent(_visualRoot.transform, false);
                    clone.SetActive(true);
                    VisualSerpents.Add(clone);
                }
            }
            finally
            {
                UnityEngine.Object.Destroy(stagingHolder);
            }
        }

        private static void StripNetworkAiAndPhysics(GameObject root)
        {
            // Strip dependents first so Unity never blocks removal of required base components.
            DestroyComponentsInChildren<MonsterAI>(root);
            DestroyComponentsInChildren<BaseAI>(root);
            DestroyComponentsInChildren<CharacterAnimEvent>(root);
            DestroyComponentsInChildren<FootStep>(root);
            DestroyComponentsInChildren<ZSyncAnimation>(root);
            DestroyComponentsInChildren<ZSyncTransform>(root);
            DestroyComponentsInChildren<Character>(root);
            DestroyComponentsInChildren<ZNetView>(root);
            DestroyComponentsInChildren<Rigidbody>(root);
            DestroyComponentsInChildren<Collider>(root);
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
            Player local = Player.m_localPlayer;
            bool localSubmerged = local != null && IsPointSubmerged(local.transform.position);

            for (int i = 0; i < VisualSerpents.Count; i++)
            {
                GameObject serpent = VisualSerpents[i];
                if (serpent == null)
                {
                    continue;
                }

                float radius = i == 0 ? 17.5f : 29.0f;
                float angularSpeed = i == 0 ? 0.34f : -0.24f;
                float angle = _visualClock * angularSpeed + i * Mathf.PI;

                float x = origin.x + Mathf.Cos(angle) * radius;
                float z = origin.z + Mathf.Sin(angle) * radius;
                float y = CurrentWaterY - 0.55f + Mathf.Sin(_visualClock * 2.1f + i * 1.7f) * 0.16f;
                Vector3 pos = new Vector3(x, y, z);

                float dirSign = angularSpeed >= 0f ? 1f : -1f;
                Vector3 tangent = new Vector3(-Mathf.Sin(angle) * dirSign, 0f, Mathf.Cos(angle) * dirSign);

                if (localSubmerged && local != null)
                {
                    Vector3 toPlayer = local.transform.position - pos;
                    toPlayer.y = 0f;
                    if (toPlayer.sqrMagnitude > 1f)
                    {
                        tangent = Vector3.Slerp(tangent.normalized, toPlayer.normalized, 0.35f);
                    }
                }

                serpent.transform.position = pos;
                if (tangent.sqrMagnitude > 0.001f)
                {
                    serpent.transform.rotation = Quaternion.LookRotation(tangent.normalized, Vector3.up);
                }
            }
        }
    }
}
