using System;
using System.Collections;
using System.Collections.Generic;
using Jotunn.Managers;
using UnityEngine;
using UnityEngine.Rendering;
using ValheimFlood.Combat;
using ValheimFlood.Core;

namespace ValheimFlood.Audio
{
    /// <summary>
    /// Strictly client-side, zero-ZDO 3D spatial audio and VFX engine for ValheimFlood.
    /// Every local prefab clone is instantiated under an inactive holder with
    /// <see cref="ZNetView.m_forceDisableInit"/> toggled inside a try/finally block,
    /// stripping all network and physics components before activation so zero ZDOs are ever created.
    /// </summary>
    /// <summary>
    /// Lightweight post-LateUpdate subtle camera roll pulse when a player is dunked from a sinking raft.
    /// Automatically disables itself upon decay so zero persistent camera tilt ever occurs.
    /// </summary>
    internal sealed class FloodDunkCameraRollEffect : MonoBehaviour
    {
        private float _elapsed;
        private float _duration = 0.50f;
        private float _maxRollDeg = 4.2f;
        private float _directionSign = 1f;
        private bool _active;

        public void Trigger(float maxRollDeg = 4.2f, float durationSec = 0.50f)
        {
            _maxRollDeg = Mathf.Clamp(maxRollDeg, 0.5f, 8.0f);
            _duration = Mathf.Clamp(durationSec, 0.15f, 1.5f);
            _elapsed = 0f;
            _directionSign = -_directionSign;
            _active = true;
            enabled = true;
        }

        private void LateUpdate()
        {
            if (!_active)
            {
                enabled = false;
                return;
            }

            _elapsed += Time.deltaTime;
            if (_elapsed >= _duration)
            {
                _active = false;
                enabled = false;
                return;
            }

            float t = Mathf.Clamp01(_elapsed / _duration);
            float envelope = (1f - t) * (1f - t);
            float wave = Mathf.Sin(t * Mathf.PI * 2.5f);
            float rollDeg = _directionSign * _maxRollDeg * envelope * wave;
            transform.localRotation = transform.localRotation * Quaternion.Euler(0f, 0f, rollDeg);
        }
    }

    public static class FloodSpatialAudioVfx
    {
        private const int MaxSinkClusterPieces = 24;
        private const float SinkShudderDurationSec = 0.35f;
        private const float SinkShudderAmplitudeMeters = 0.08f;
        private const float SinkPlungeDurationSec = 1.2f;
        private const float SinkTotalDurationSec = SinkShudderDurationSec + SinkPlungeDurationSec;
        private const float SinkSternUpPlungeDeg = 55.0f;
        private const float SinkMidSplashSec = 0.6f;
        private const float SinkDropAccel = 4.8f;
        private const float ShipCapsizeDurationSec = 1.6f;
        private const float ShipCapsizeHeelDeg = 36.0f;
        private const float ShipCapsizePlungePitchDeg = 42.0f;
        private const float BallistaBoltSpeedMps = 27.5f;
        private const float BallistaBoltMaxRangeMeters = 52.0f;
        private const float BallistaBoltMinFlightDurationSec = 0.12f;
        private const float BallistaMuzzlePuffDurationSec = 0.20f;
        private const float LocalDunkStaggerCadenceSec = 1.4f;
        private const float SinkDunkDetectRadiusMeters = 8.5f;
        private const int FireworksBurstCount = 5;
        private const float FireworksTotalDurationSec = 3.5f;
        private static readonly int ColorShaderId = Shader.PropertyToID("_Color");

        private static readonly string[] FloodHornCandidates =
        {
            "sfx_raid_start",
            "sfx_horn",
            "sfx_Gjall_horn"
        };

        private static readonly string[] SerpentTauntCandidates =
        {
            "sfx_serpent_taunt",
            "sfx_serpent_alerted"
        };

        private static readonly string[] MastSnapSfxCandidates =
        {
            "sfx_tree_fall",
            "sfx_wood_destroyed"
        };

        private static readonly string[] MastSnapVfxCandidates =
        {
            "vfx_wood_break",
            "vfx_SawDust"
        };

        private static readonly string[] PlankRepairCompleteSfxCandidates =
        {
            "sfx_build_hammer_stone",
            "sfx_build_hammer_wood"
        };

        private static readonly string[] FireworkCandidates =
        {
            "vfx_firework_explosion",
            "fx_firework_explosion"
        };

        private static readonly string[] BallistaTwangSfxCandidates =
        {
            "sfx_crossbow_fire",
            "sfx_bow_fire",
            "sfx_arbalest_fire"
        };

        private static readonly Dictionary<string, GameObject> PrefabCache =
            new Dictionary<string, GameObject>(StringComparer.Ordinal);

        private static readonly List<GameObject> ActiveSinkClusters = new List<GameObject>(8);

        private static GameObject _inactiveHolder;
        private static GameObject _risingWaterLoopGo;
        private static AudioSource _risingWaterLoopSource;
        private static FloodDunkCameraRollEffect _cameraRollEffect;
        private static float _lastLocalStaggerTime = -999f;
        private static Mesh _ballistaBoltMesh;
        private static Material _ballistaBoltMaterial;
        private static Mesh _ballistaBoltHeadMesh;
        private static Material _ballistaBoltHeadMaterial;
        private static Mesh _ballistaBoltFletchMesh;
        private static Material _ballistaBoltGlowMaterial;
        private static Texture2D _ballistaBoltTrailTexture;
        private static Material _ballistaBoltTrailMaterial;
        private static Mesh _ballistaMuzzlePuffMesh;
        private static Texture2D _ballistaMuzzlePuffTexture;
        private static Material _ballistaMuzzlePuffMaterial;

        public static bool IsRisingWaterLoopActive =>
            _risingWaterLoopSource != null && _risingWaterLoopSource.isPlaying;

        /// <summary>
        /// Spawns a client-local, zero-ZDO clone of <paramref name="prefabName"/> at <paramref name="pos"/>,
        /// stripping all network/piece/physics components before activation and destroying after <paramref name="destroyAfterSec"/>.
        /// </summary>
        public static GameObject SpawnLocalEffect(
            string prefabName,
            Vector3 pos,
            Quaternion rot,
            float destroyAfterSec = 4f)
        {
            if (GUIManager.IsHeadless() || string.IsNullOrEmpty(prefabName))
            {
                return null;
            }

            GameObject prefab = ResolvePrefab(prefabName);
            if (prefab == null)
            {
                return null;
            }

            GameObject clone = InstantiateZeroZdoClone(prefab, pos, rot, null);
            if (clone == null)
            {
                return null;
            }

            clone.SetActive(true);
            if (destroyAfterSec > 0f)
            {
                UnityEngine.Object.Destroy(clone, destroyAfterSec);
            }

            return clone;
        }

        /// <summary>
        /// Spawns the first prefab in <paramref name="candidatePrefabs"/> that resolves in <see cref="ZNetScene"/>.
        /// </summary>
        public static GameObject SpawnFirstExistingEffect(
            string[] candidatePrefabs,
            Vector3 pos,
            Quaternion rot,
            float destroyAfterSec = 4f)
        {
            if (GUIManager.IsHeadless() || candidatePrefabs == null || candidatePrefabs.Length == 0)
            {
                return null;
            }

            for (int i = 0; i < candidatePrefabs.Length; i++)
            {
                string candidate = candidatePrefabs[i];
                if (string.IsNullOrEmpty(candidate))
                {
                    continue;
                }

                GameObject prefab = ResolvePrefab(candidate);
                if (prefab == null)
                {
                    continue;
                }

                GameObject clone = InstantiateZeroZdoClone(prefab, pos, rot, null);
                if (clone == null)
                {
                    continue;
                }

                clone.SetActive(true);
                if (destroyAfterSec > 0f)
                {
                    UnityEngine.Object.Destroy(clone, destroyAfterSec);
                }

                return clone;
            }

            return null;
        }

        /// <summary>
        /// Plays a non-spatialized 2D UI sound (<c>spatialBlend = 0f</c>) for Haldor shop buttons, coins, or errors.
        /// </summary>
        public static void PlayUiSound(string prefabName, float pitch = 1.0f)
        {
            if (GUIManager.IsHeadless())
            {
                return;
            }

            string resolvedName = string.IsNullOrEmpty(prefabName) ? "sfx_gui_button" : prefabName;
            GameObject prefab = ResolvePrefab(resolvedName);
            if (prefab == null)
            {
                return;
            }

            Vector3 pos = Player.m_localPlayer != null
                ? Player.m_localPlayer.transform.position
                : Vector3.zero;

            GameObject clone = InstantiateZeroZdoClone(prefab, pos, Quaternion.identity, null);
            if (clone == null)
            {
                return;
            }

            float clampedPitch = Mathf.Clamp(pitch, 0.5f, 2.0f);
            ZSFX zsfx = clone.GetComponentInChildren<ZSFX>(true);
            AudioSource source = clone.GetComponentInChildren<AudioSource>(true);
            if (source == null)
            {
                source = clone.AddComponent<AudioSource>();
            }

            source.spatialBlend = 0f;
            source.dopplerLevel = 0f;
            source.pitch = clampedPitch;
            if (AudioMan.instance != null && AudioMan.instance.m_guiMixer != null)
            {
                source.outputAudioMixerGroup = AudioMan.instance.m_guiMixer;
            }

            if (zsfx != null)
            {
                zsfx.m_playOnAwake = false;
                zsfx.m_minPitch = clampedPitch;
                zsfx.m_maxPitch = clampedPitch;
                if (zsfx.m_audioSource == null)
                {
                    zsfx.m_audioSource = source;
                }
            }

            clone.SetActive(true);

            if (zsfx != null)
            {
                zsfx.Play();
            }
            else if (source.clip != null)
            {
                source.Play();
            }

            float lifetime = source.clip != null ? Mathf.Max(2.0f, source.clip.length + 0.4f) : 2.5f;
            UnityEngine.Object.Destroy(clone, lifetime);
        }

        /// <summary>
        /// Triggers the flood-rise horn at <paramref name="waterCenter"/> and starts the looping
        /// 3D rising-water audio source (<c>spatialBlend = 0.65f</c>).
        /// </summary>
        public static void PlayFloodRiseHornAndStartLoop(Vector3 waterCenter)
        {
            if (GUIManager.IsHeadless())
            {
                return;
            }

            SpawnFirstExistingEffect(FloodHornCandidates, waterCenter, Quaternion.identity, 6.0f);
            StartOrUpdateRisingWaterLoopInternal(waterCenter, 0.5f);
        }

        /// <summary>
        /// Updates the looping rising-water audio source position and ramps volume/pitch with <paramref name="normalizedRiseRate"/>.
        /// </summary>
        public static void UpdateRisingWaterLoop(Vector3 waterPos, float normalizedRiseRate)
        {
            if (GUIManager.IsHeadless() || _risingWaterLoopGo == null || _risingWaterLoopSource == null)
            {
                return;
            }

            _risingWaterLoopGo.transform.position = waterPos;
            float rate01 = Mathf.Clamp01(normalizedRiseRate);
            _risingWaterLoopSource.volume = Mathf.Lerp(0.12f, 0.68f, rate01);
            _risingWaterLoopSource.pitch = Mathf.Lerp(0.88f, 1.16f, rate01);

            if (!_risingWaterLoopSource.isPlaying && _risingWaterLoopSource.clip != null)
            {
                _risingWaterLoopSource.Play();
            }
        }

        /// <summary>
        /// Stops and destroys the looping rising-water audio source cleanly.
        /// </summary>
        public static void StopRisingWaterLoop()
        {
            if (_risingWaterLoopSource != null)
            {
                _risingWaterLoopSource.Stop();
                _risingWaterLoopSource = null;
            }

            if (_risingWaterLoopGo != null)
            {
                UnityEngine.Object.Destroy(_risingWaterLoopGo);
                _risingWaterLoopGo = null;
            }
        }

        /// <summary>
        /// Plays the 1.2s dramatic sinking visual coroutine for a lost raft cluster using strictly
        /// zero-ZDO visual clones tilted 28-42 degrees along a deterministic axis while accelerating downward.
        /// </summary>
        public static void PlayRaftSinkAnimation(
            MonoBehaviour coroutineHost,
            Vector3 centroid,
            IReadOnlyList<(string PrefabName, Vector3 Pos, Quaternion Rot)> pieces)
        {
            if (GUIManager.IsHeadless())
            {
                return;
            }

            SpawnLocalEffect("sfx_wood_destroyed", centroid, Quaternion.identity, 4.0f);
            SpawnLocalEffect("sfx_ship_impact", centroid, Quaternion.identity, 4.0f);
            SpawnLocalEffect("vfx_water_splash", centroid, Quaternion.identity, 4.0f);

            if (coroutineHost == null || pieces == null || pieces.Count == 0)
            {
                return;
            }

            int count = Math.Min(pieces.Count, MaxSinkClusterPieces);
            GameObject clusterRoot = new GameObject("ValheimFlood_SinkCluster");
            clusterRoot.transform.position = centroid;
            clusterRoot.transform.rotation = Quaternion.identity;

            int spawnedPieces = 0;
            for (int i = 0; i < count; i++)
            {
                var entry = pieces[i];
                if (string.IsNullOrEmpty(entry.PrefabName))
                {
                    continue;
                }

                GameObject prefab = ResolvePrefab(entry.PrefabName);
                if (prefab == null)
                {
                    continue;
                }

                GameObject clone = InstantiateZeroZdoClone(prefab, entry.Pos, entry.Rot, clusterRoot.transform);
                if (clone != null)
                {
                    clone.SetActive(true);
                    spawnedPieces++;
                }
            }

            if (spawnedPieces == 0)
            {
                UnityEngine.Object.Destroy(clusterRoot);
                return;
            }

            ActiveSinkClusters.Add(clusterRoot);

            int seed = Math.Abs(
                Mathf.RoundToInt(centroid.x * 13f) ^
                Mathf.RoundToInt(centroid.z * 31f) ^
                (spawnedPieces * 7));
            float axisRad = (seed % 360) * Mathf.Deg2Rad;
            Vector3 tiltAxis = new Vector3(Mathf.Cos(axisRad), 0f, Mathf.Sin(axisRad));
            if (tiltAxis.sqrMagnitude < 0.0001f)
            {
                tiltAxis = Vector3.right;
            }
            else
            {
                tiltAxis.Normalize();
            }

            float targetTiltDeg = SinkSternUpPlungeDeg;
            coroutineHost.StartCoroutine(RaftSinkVisualCoroutine(clusterRoot, centroid, tiltAxis, targetTiltDeg));

            Player local = Player.m_localPlayer;
            if (local != null && !local.IsDead())
            {
                Vector3 delta = local.transform.position - centroid;
                delta.y = 0f;
                if (delta.sqrMagnitude <= SinkDunkDetectRadiusMeters * SinkDunkDetectRadiusMeters)
                {
                    PlayDunkStaggerAndCameraRoll(local.transform.position, forceImmediate: true);
                }
            }
        }

        /// <summary>
        /// Triggers the Valheim 1.0 "stagger" drowning-flail animation and a subtle damped camera roll
        /// when a Viking is dunked into boiling/freezing water or drops off a sinking raft.
        /// Rate-limited to a 1.4s cadence unless <paramref name="forceImmediate"/> is true.
        /// </summary>
        public static void PlayDunkStaggerAndCameraRoll(Vector3 dunkPos, bool forceImmediate = false)
        {
            if (GUIManager.IsHeadless())
            {
                return;
            }

            float now = Time.time;
            if (!forceImmediate && (now - _lastLocalStaggerTime) < LocalDunkStaggerCadenceSec)
            {
                return;
            }

            _lastLocalStaggerTime = now;

            Player local = Player.m_localPlayer;
            if (local != null && !local.IsDead())
            {
                local.m_zanim?.SetTrigger("stagger");
            }

            GameCamera cam = GameCamera.instance;
            if (cam != null)
            {
                cam.AddShake(dunkPos, 18f, 0.32f, false);
                if (_cameraRollEffect == null)
                {
                    _cameraRollEffect = cam.GetComponent<FloodDunkCameraRollEffect>()
                        ?? cam.gameObject.AddComponent<FloodDunkCameraRollEffect>();
                }

                _cameraRollEffect?.Trigger(maxRollDeg: 4.2f, durationSec: 0.50f);
            }
        }

        /// <summary>
        /// Emits zero-ZDO circling Sea Serpent taunt/alert audio when a Viking dunks into rising water.
        /// </summary>
        public static void PlaySerpentDunkAudio(Vector3 serpentPos, bool isRepeatOrLowHp)
        {
            if (GUIManager.IsHeadless())
            {
                return;
            }

            SpawnFirstExistingEffect(SerpentTauntCandidates, serpentPos, Quaternion.identity, 4.5f);
            if (isRepeatOrLowHp)
            {
                SpawnLocalEffect("sfx_serpent_alerted", serpentPos, Quaternion.identity, 4.5f);
            }
        }

        /// <summary>
        /// Emits zero-ZDO mast-snap timber crash SFX and wood-break VFX at <paramref name="mastWorldPos"/>.
        /// </summary>
        public static void PlayDrakkarMastSnap(Vector3 mastWorldPos)
        {
            if (GUIManager.IsHeadless())
            {
                return;
            }

            SpawnFirstExistingEffect(MastSnapSfxCandidates, mastWorldPos, Quaternion.identity, 5.0f);
            SpawnFirstExistingEffect(MastSnapVfxCandidates, mastWorldPos, Quaternion.identity, 4.0f);
        }

        /// <summary>
        /// Emits rhythmic plank-repair hammer & sawdust effects on channel ticks and stone-hammer completion cue.
        /// </summary>
        public static void PlayPlankRepairTick(Vector3 playerPos, bool completed)
        {
            if (GUIManager.IsHeadless())
            {
                return;
            }

            if (completed)
            {
                SpawnFirstExistingEffect(PlankRepairCompleteSfxCandidates, playerPos, Quaternion.identity, 3.0f);
                SpawnLocalEffect("vfx_SawDust", playerPos, Quaternion.identity, 2.5f);
                return;
            }

            SpawnLocalEffect("sfx_build_hammer_wood", playerPos, Quaternion.identity, 2.5f);
            SpawnLocalEffect("vfx_SawDust", playerPos, Quaternion.identity, 2.5f);
        }

        /// <summary>
        /// Spawns a dramatic 1.6s zero-ZDO ship capsize (36-deg heel + 42-deg stern/bow plunge + splash/wood-break VFX/SFX)
        /// before a sunk Ship (Raft / Karve / Longship / Drakkar) is destroyed so it sinks under the waves smoothly.
        /// </summary>
        public static void PlayShipCapsizeSinkAnimation(
            MonoBehaviour coroutineHost,
            FloodShipClass shipClass,
            Vector3 worldPos,
            Quaternion worldRot,
            bool useCustomBargeHull = false)
        {
            if (GUIManager.IsHeadless())
            {
                return;
            }

            SpawnLocalEffect("sfx_ship_impact", worldPos, Quaternion.identity, 4.5f);
            SpawnLocalEffect("sfx_wood_destroyed", worldPos, Quaternion.identity, 4.5f);
            SpawnLocalEffect("vfx_water_splash", worldPos, Quaternion.identity, 4.5f);
            SpawnFirstExistingEffect(MastSnapVfxCandidates, worldPos + new Vector3(0f, 1.2f, 0f), Quaternion.identity, 4.0f);

            if (coroutineHost == null)
            {
                return;
            }

            var sinkRoot = new GameObject("ValheimFlood_ShipCapsizeSink")
            {
                hideFlags = HideFlags.HideAndDontSave
            };
            sinkRoot.transform.SetPositionAndRotation(worldPos, worldRot);

            bool hasVisual = false;
            if (shipClass == FloodShipClass.Raft && useCustomBargeHull)
            {
                GameObject barge = FloodCustomModelBuilder.CreateVikingBargeHullInstance(
                    sinkRoot.transform,
                    FloodCustomModelBuilder.BargeHullLocalOffset,
                    Quaternion.identity);
                GameObject sail = FloodCustomModelBuilder.CreateVikingSquareSailInstance(
                    sinkRoot.transform,
                    FloodCustomModelBuilder.SquareSailLocalOffset,
                    Quaternion.identity);
                if (barge != null || sail != null)
                {
                    hasVisual = true;
                }
            }

            if (!hasVisual)
            {
                string shipPrefabName = ResolveShipPrefabNameForClass(shipClass);
                GameObject prefab = ResolvePrefab(shipPrefabName);
                if (prefab != null)
                {
                    GameObject clone = InstantiateZeroZdoShipHullClone(prefab, worldPos, worldRot, sinkRoot.transform);
                    if (clone != null)
                    {
                        clone.SetActive(true);
                        hasVisual = true;
                    }
                }
            }

            if (!hasVisual)
            {
                UnityEngine.Object.Destroy(sinkRoot);
                return;
            }

            // Attach zero-ZDO clones of every visible anchored custom raft piece / deck mount belonging
            // to this vessel directly onto sinkRoot AND hide their live renderers so zero detached
            // flat deck slabs ever remain floating horizontally on the water surface.
            DrakkarShipEngine.AttachAndHideCapsizeSuperstructure(worldPos, worldRot, sinkRoot.transform, useCustomBargeHull);

            // Strip any trigger colliders from custom visual pieces (e.g. steering oar / ward pylon)
            // so the sinking animation never exposes phantom hover prompts while capsizing.
            DestroyComponentsInChildren<Collider>(sinkRoot);

            ActiveSinkClusters.Add(sinkRoot);
            float heelSign = (((Mathf.RoundToInt(worldPos.x) ^ Mathf.RoundToInt(worldPos.z)) & 1) == 0) ? 1f : -1f;
            coroutineHost.StartCoroutine(ShipCapsizeSinkCoroutine(sinkRoot, worldPos, worldRot, heelSign));

            Player local = Player.m_localPlayer;
            if (local != null && !local.IsDead())
            {
                Vector3 delta = local.transform.position - worldPos;
                delta.y = 0f;
                if (delta.sqrMagnitude <= 14.0f * 14.0f)
                {
                    PlayDunkStaggerAndCameraRoll(local.transform.position, forceImmediate: true);
                }
            }
        }

        /// <summary>
        /// Spawns a stripped, zero-ZDO visual child clone of <paramref name="prefabName"/> parented
        /// under <paramref name="parentRoot"/> with <see cref="HideFlags.HideAndDontSave"/> so anchored
        /// deck planks, bulwarks, and railings capsize cohesively with a sinking vessel.
        /// </summary>
        internal static GameObject SpawnZeroZdoVisualChild(
            string prefabName,
            Vector3 worldPos,
            Quaternion worldRot,
            Vector3 localScale,
            Transform parentRoot)
        {
            if (GUIManager.IsHeadless() || string.IsNullOrEmpty(prefabName) || parentRoot == null)
            {
                return null;
            }

            GameObject prefab = ResolvePrefab(prefabName);
            if (prefab == null)
            {
                return null;
            }

            GameObject clone = InstantiateZeroZdoClone(prefab, worldPos, worldRot, parentRoot);
            if (clone == null)
            {
                return null;
            }

            clone.hideFlags = HideFlags.HideAndDontSave;
            clone.transform.localScale = localScale;
            clone.SetActive(true);
            return clone;
        }

        /// <summary>
        /// Emits a zero-ZDO deck ballista bowstring twang SFX, a small translucent muzzle release puff
        /// strictly at the muzzle tip, and an unmistakable dark-oak harpoon bolt with a bright iron barbed
        /// head, glowing gold/amber fletching fins, and a crisp golden-amber trail flying along muzzle <c>+Z</c>.
        /// </summary>
        public static void PlayBallistaBoltLaunch(
            Vector3 muzzlePos,
            Vector3 targetPos,
            MonoBehaviour coroutineHost = null)
        {
            if (GUIManager.IsHeadless())
            {
                return;
            }

            Vector3 dir = targetPos - muzzlePos;
            float dist = dir.magnitude;
            if (dist < 0.25f)
            {
                dir = Vector3.forward;
                dist = 36f;
                targetPos = muzzlePos + (dir * dist);
            }
            else
            {
                dir /= dist;
            }

            Quaternion lookRot = Quaternion.LookRotation(dir, Vector3.up);
            SpawnFirstExistingEffect(BallistaTwangSfxCandidates, muzzlePos, Quaternion.identity, 3.0f);

            if (coroutineHost == null)
            {
                return;
            }

            // 1. Small translucent release puff strictly at the muzzle tip (keeps carriage recoil unobstructed)
            Mesh puffMesh = GetOrBuildBallistaMuzzlePuffMesh();
            Material puffMat = GetOrBuildBallistaMuzzlePuffMaterial();
            if (puffMesh != null && puffMat != null)
            {
                Vector3 puffOrigin = muzzlePos + (dir * 0.10f);
                var puffGo = new GameObject("ValheimFlood_BallistaMuzzlePuff")
                {
                    hideFlags = HideFlags.HideAndDontSave
                };
                puffGo.transform.SetPositionAndRotation(puffOrigin, lookRot);
                puffGo.transform.localScale = Vector3.one * 0.55f;

                MeshFilter puffMf = puffGo.AddComponent<MeshFilter>();
                puffMf.sharedMesh = puffMesh;

                MeshRenderer puffMr = puffGo.AddComponent<MeshRenderer>();
                puffMr.sharedMaterial = puffMat;
                puffMr.shadowCastingMode = ShadowCastingMode.Off;
                puffMr.receiveShadows = false;

                ActiveSinkClusters.Add(puffGo);
                coroutineHost.StartCoroutine(BallistaMuzzlePuffCoroutine(puffGo, puffMr, puffOrigin, dir));
            }

            // 2. Unmistakable fired harpoon bolt (dark-oak shaft + bright iron barbed head + gold/amber fins + trail)
            Mesh boltMesh = GetOrBuildBallistaBoltMesh();
            Material boltMat = GetOrBuildBallistaBoltMaterial();
            if (boltMesh == null || boltMat == null)
            {
                return;
            }

            Vector3 boltStartPos = muzzlePos + (dir * 0.35f);
            float flightDist = Mathf.Clamp(dist - 0.35f, 3.5f, BallistaBoltMaxRangeMeters);
            Vector3 boltEndPos = boltStartPos + (dir * flightDist);
            float durationSec = Mathf.Max(BallistaBoltMinFlightDurationSec, flightDist / BallistaBoltSpeedMps);

            var boltGo = new GameObject("ValheimFlood_BallistaBoltTracer")
            {
                hideFlags = HideFlags.HideAndDontSave
            };
            boltGo.transform.SetPositionAndRotation(boltStartPos, lookRot);

            MeshFilter mf = boltGo.AddComponent<MeshFilter>();
            mf.sharedMesh = boltMesh;

            MeshRenderer mr = boltGo.AddComponent<MeshRenderer>();
            mr.sharedMaterial = boltMat;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;

            Mesh headMesh = GetOrBuildBallistaBoltHeadMesh();
            Material headMat = GetOrBuildBallistaBoltHeadMaterial();
            if (headMesh != null && headMat != null)
            {
                var headGo = new GameObject("ValheimFlood_BallistaBoltHead")
                {
                    hideFlags = HideFlags.HideAndDontSave
                };
                headGo.transform.SetParent(boltGo.transform, false);
                headGo.transform.localPosition = Vector3.zero;
                headGo.transform.localRotation = Quaternion.identity;
                headGo.transform.localScale = Vector3.one;

                MeshFilter hmf = headGo.AddComponent<MeshFilter>();
                hmf.sharedMesh = headMesh;

                MeshRenderer hmr = headGo.AddComponent<MeshRenderer>();
                hmr.sharedMaterial = headMat;
                hmr.shadowCastingMode = ShadowCastingMode.Off;
                hmr.receiveShadows = false;
            }

            Mesh fletchMesh = GetOrBuildBallistaBoltFletchMesh();
            Material glowMat = GetOrBuildBallistaBoltGlowMaterial();
            if (fletchMesh != null && glowMat != null)
            {
                var fletchGo = new GameObject("ValheimFlood_BallistaBoltFletch")
                {
                    hideFlags = HideFlags.HideAndDontSave
                };
                fletchGo.transform.SetParent(boltGo.transform, false);
                fletchGo.transform.localPosition = Vector3.zero;
                fletchGo.transform.localRotation = Quaternion.identity;
                fletchGo.transform.localScale = Vector3.one;

                MeshFilter fmf = fletchGo.AddComponent<MeshFilter>();
                fmf.sharedMesh = fletchMesh;

                MeshRenderer fmr = fletchGo.AddComponent<MeshRenderer>();
                fmr.sharedMaterial = glowMat;
                fmr.shadowCastingMode = ShadowCastingMode.Off;
                fmr.receiveShadows = false;
            }

            Material trailMat = GetOrBuildBallistaBoltTrailMaterial();
            if (trailMat != null)
            {
                var trailGo = new GameObject("ValheimFlood_BallistaBoltTrail")
                {
                    hideFlags = HideFlags.HideAndDontSave
                };
                trailGo.transform.SetParent(boltGo.transform, false);
                trailGo.transform.localPosition = new Vector3(0f, 0f, -0.35f);
                trailGo.transform.localRotation = Quaternion.identity;
                trailGo.transform.localScale = Vector3.one;

                TrailRenderer trail = trailGo.AddComponent<TrailRenderer>();
                trail.sharedMaterial = trailMat;
                trail.time = 0.16f;
                trail.startWidth = 0.12f;
                trail.endWidth = 0.01f;
                trail.minVertexDistance = 0.04f;
                trail.numCornerVertices = 2;
                trail.numCapVertices = 2;
                trail.shadowCastingMode = ShadowCastingMode.Off;
                trail.receiveShadows = false;

                var grad = new Gradient();
                grad.SetKeys(
                    new[]
                    {
                        new GradientColorKey(new Color(1.0f, 0.92f, 0.45f), 0.0f),
                        new GradientColorKey(new Color(1.0f, 0.66f, 0.16f), 0.45f),
                        new GradientColorKey(new Color(0.88f, 0.36f, 0.06f), 1.0f)
                    },
                    new[]
                    {
                        new GradientAlphaKey(0.92f, 0.0f),
                        new GradientAlphaKey(0.62f, 0.55f),
                        new GradientAlphaKey(0.0f, 1.0f)
                    });
                trail.colorGradient = grad;
            }

            ActiveSinkClusters.Add(boltGo);
            coroutineHost.StartCoroutine(BallistaBoltFlightCoroutine(boltGo, boltStartPos, boltEndPos, durationSec));
        }

        /// <summary>
        /// Plays 5 staggered zero-ZDO firework explosions over 3.5s around <paramref name="center"/> for MatchOver celebration.
        /// </summary>
        public static void PlayMatchOverFireworks(MonoBehaviour coroutineHost, Vector3 center)
        {
            if (GUIManager.IsHeadless())
            {
                return;
            }

            if (coroutineHost == null)
            {
                SpawnFirstExistingEffect(FireworkCandidates, center + new Vector3(0f, 12f, 0f), Quaternion.identity, 5.0f);
                return;
            }

            coroutineHost.StartCoroutine(MatchOverFireworksCoroutine(center));
        }

        /// <summary>
        /// Stops looping audio, destroys active sink clusters and inactive staging holder, and clears the prefab cache.
        /// </summary>
        public static void Cleanup()
        {
            StopRisingWaterLoop();

            for (int i = 0; i < ActiveSinkClusters.Count; i++)
            {
                if (ActiveSinkClusters[i] != null)
                {
                    UnityEngine.Object.Destroy(ActiveSinkClusters[i]);
                }
            }

            ActiveSinkClusters.Clear();
            PrefabCache.Clear();

            if (_inactiveHolder != null)
            {
                UnityEngine.Object.Destroy(_inactiveHolder);
                _inactiveHolder = null;
            }

            if (_cameraRollEffect != null)
            {
                UnityEngine.Object.Destroy(_cameraRollEffect);
                _cameraRollEffect = null;
            }

            if (_ballistaBoltMaterial != null)
            {
                UnityEngine.Object.Destroy(_ballistaBoltMaterial);
                _ballistaBoltMaterial = null;
            }

            if (_ballistaBoltMesh != null)
            {
                UnityEngine.Object.Destroy(_ballistaBoltMesh);
                _ballistaBoltMesh = null;
            }

            if (_ballistaBoltHeadMaterial != null)
            {
                UnityEngine.Object.Destroy(_ballistaBoltHeadMaterial);
                _ballistaBoltHeadMaterial = null;
            }

            if (_ballistaBoltHeadMesh != null)
            {
                UnityEngine.Object.Destroy(_ballistaBoltHeadMesh);
                _ballistaBoltHeadMesh = null;
            }

            if (_ballistaBoltFletchMesh != null)
            {
                UnityEngine.Object.Destroy(_ballistaBoltFletchMesh);
                _ballistaBoltFletchMesh = null;
            }

            if (_ballistaBoltGlowMaterial != null)
            {
                UnityEngine.Object.Destroy(_ballistaBoltGlowMaterial);
                _ballistaBoltGlowMaterial = null;
            }

            if (_ballistaBoltTrailMaterial != null)
            {
                UnityEngine.Object.Destroy(_ballistaBoltTrailMaterial);
                _ballistaBoltTrailMaterial = null;
            }

            if (_ballistaBoltTrailTexture != null)
            {
                UnityEngine.Object.Destroy(_ballistaBoltTrailTexture);
                _ballistaBoltTrailTexture = null;
            }

            if (_ballistaMuzzlePuffMaterial != null)
            {
                UnityEngine.Object.Destroy(_ballistaMuzzlePuffMaterial);
                _ballistaMuzzlePuffMaterial = null;
            }

            if (_ballistaMuzzlePuffTexture != null)
            {
                UnityEngine.Object.Destroy(_ballistaMuzzlePuffTexture);
                _ballistaMuzzlePuffTexture = null;
            }

            if (_ballistaMuzzlePuffMesh != null)
            {
                UnityEngine.Object.Destroy(_ballistaMuzzlePuffMesh);
                _ballistaMuzzlePuffMesh = null;
            }

            _lastLocalStaggerTime = -999f;
        }

        private static void StartOrUpdateRisingWaterLoopInternal(Vector3 waterCenter, float normalizedRiseRate)
        {
            if (_risingWaterLoopGo == null)
            {
                _risingWaterLoopGo = new GameObject("ValheimFlood_RisingWaterLoop");
                _risingWaterLoopSource = _risingWaterLoopGo.AddComponent<AudioSource>();
                _risingWaterLoopSource.loop = true;
                _risingWaterLoopSource.spatialBlend = 0.65f;
                _risingWaterLoopSource.rolloffMode = AudioRolloffMode.Linear;
                _risingWaterLoopSource.minDistance = 8f;
                _risingWaterLoopSource.maxDistance = 95f;
                _risingWaterLoopSource.dopplerLevel = 0f;
                if (AudioMan.instance != null && AudioMan.instance.m_ambientMixer != null)
                {
                    _risingWaterLoopSource.outputAudioMixerGroup = AudioMan.instance.m_ambientMixer;
                }

                AudioClip clip = ResolveRisingWaterClip();
                if (clip != null)
                {
                    _risingWaterLoopSource.clip = clip;
                }
            }

            UpdateRisingWaterLoop(waterCenter, normalizedRiseRate);
        }

        private static AudioClip ResolveRisingWaterClip()
        {
            if (AudioMan.instance != null && AudioMan.instance.m_oceanAudio != null)
            {
                return AudioMan.instance.m_oceanAudio;
            }

            GameObject splashPrefab = ResolvePrefab("sfx_water_splash");
            if (splashPrefab != null)
            {
                ZSFX zsfx = splashPrefab.GetComponentInChildren<ZSFX>(true);
                if (zsfx != null && zsfx.m_audioClips != null)
                {
                    for (int i = 0; i < zsfx.m_audioClips.Length; i++)
                    {
                        if (zsfx.m_audioClips[i] != null)
                        {
                            return zsfx.m_audioClips[i];
                        }
                    }
                }

                AudioSource source = splashPrefab.GetComponentInChildren<AudioSource>(true);
                if (source != null && source.clip != null)
                {
                    return source.clip;
                }
            }

            return null;
        }

        private static GameObject ResolvePrefab(string prefabName)
        {
            if (string.IsNullOrEmpty(prefabName))
            {
                return null;
            }

            if (PrefabCache.TryGetValue(prefabName, out GameObject cached) && cached != null)
            {
                return cached;
            }

            if (ZNetScene.instance == null)
            {
                return null;
            }

            GameObject prefab = ZNetScene.instance.GetPrefab(prefabName);
            if (prefab != null)
            {
                PrefabCache[prefabName] = prefab;
            }

            return prefab;
        }

        private static GameObject EnsureInactiveHolder()
        {
            if (_inactiveHolder == null)
            {
                _inactiveHolder = new GameObject("ValheimFlood_ZeroZdoInactiveHolder");
                _inactiveHolder.SetActive(false);
            }
            else if (_inactiveHolder.activeSelf)
            {
                _inactiveHolder.SetActive(false);
            }

            return _inactiveHolder;
        }

        private static GameObject InstantiateZeroZdoClone(
            GameObject prefab,
            Vector3 pos,
            Quaternion rot,
            Transform targetParent)
        {
            if (prefab == null)
            {
                return null;
            }

            GameObject holder = EnsureInactiveHolder();
            GameObject clone = null;

            ZNetView.m_forceDisableInit = true;
            try
            {
                clone = UnityEngine.Object.Instantiate(prefab, pos, rot, holder.transform);
            }
            finally
            {
                ZNetView.m_forceDisableInit = false;
            }

            if (clone == null)
            {
                return null;
            }

            StripNetworkPieceAndPhysicsComponents(clone);
            clone.transform.SetParent(targetParent, true);
            clone.transform.position = pos;
            clone.transform.rotation = rot;
            return clone;
        }

        private static void StripNetworkPieceAndPhysicsComponents(GameObject root)
        {
            // Strip dependents before ZNetView/Rigidbody so Unity never blocks removal.
            DestroyComponentsInChildren<EffectArea>(root);
            DestroyComponentsInChildren<RandomMaterialValues>(root);
            DestroyComponentsInChildren<Fireplace>(root);
            DestroyComponentsInChildren<SmokeSpawner>(root);
            DestroyComponentsInChildren<MaterialVariation>(root);
            DestroyComponentsInChildren<StaticPhysics>(root);
            DestroyComponentsInChildren<WearNTear>(root);
            DestroyComponentsInChildren<Piece>(root);
            DestroyComponentsInChildren<ZSyncTransform>(root);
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

        private static IEnumerator RaftSinkVisualCoroutine(
            GameObject clusterRoot,
            Vector3 centroid,
            Vector3 tiltAxis,
            float targetTiltDeg)
        {
            float elapsed = 0f;
            bool shudderSplashEmitted = false;
            bool midSplashEmitted = false;

            while (elapsed < SinkTotalDurationSec)
            {
                if (clusterRoot == null)
                {
                    yield break;
                }

                elapsed += Time.deltaTime;

                if (elapsed < SinkShudderDurationSec)
                {
                    // 0..0.35s structural groan shudder (+/- 0.08m high-frequency lateral jitter)
                    float shudderFrac = Mathf.Clamp01(elapsed / SinkShudderDurationSec);
                    float amp = SinkShudderAmplitudeMeters * (0.45f + 0.55f * shudderFrac);
                    float jitterX = Mathf.Sin(elapsed * 150f) * amp;
                    float jitterZ = Mathf.Cos(elapsed * 133f) * amp;
                    float groanTilt = Mathf.Sin(elapsed * 95f) * 2.5f * shudderFrac;

                    clusterRoot.transform.position = new Vector3(
                        centroid.x + jitterX,
                        centroid.y - (0.06f * shudderFrac),
                        centroid.z + jitterZ);
                    clusterRoot.transform.rotation = Quaternion.AngleAxis(groanTilt, tiltAxis);
                }
                else
                {
                    if (!shudderSplashEmitted)
                    {
                        shudderSplashEmitted = true;
                        SpawnLocalEffect("vfx_water_splash", centroid, Quaternion.identity, 3.0f);
                    }

                    // 0.35..1.55s dramatic 55-degree stern-up plunge beneath the waves
                    float plungeT = Mathf.Min(elapsed - SinkShudderDurationSec, SinkPlungeDurationSec);
                    float progress01 = Mathf.Clamp01(plungeT / SinkPlungeDurationSec);
                    float easedTilt = Mathf.SmoothStep(0f, targetTiltDeg, progress01);

                    Vector3 pos = centroid;
                    pos.y = centroid.y - 0.06f - (SinkDropAccel * plungeT * plungeT);
                    clusterRoot.transform.position = pos;
                    clusterRoot.transform.rotation = Quaternion.AngleAxis(easedTilt, tiltAxis);

                    if (!midSplashEmitted && plungeT >= SinkMidSplashSec)
                    {
                        midSplashEmitted = true;
                        SpawnLocalEffect("vfx_water_splash", centroid, Quaternion.identity, 3.5f);
                    }
                }

                yield return null;
            }

            if (clusterRoot != null)
            {
                ActiveSinkClusters.Remove(clusterRoot);
                UnityEngine.Object.Destroy(clusterRoot);
            }
        }

        private static string ResolveShipPrefabNameForClass(FloodShipClass shipClass)
        {
            switch (shipClass)
            {
                case FloodShipClass.Raft:
                    return "Raft";
                case FloodShipClass.Karve:
                    return "Karve";
                case FloodShipClass.Longship:
                    return "VikingShip";
                default:
                    return "VikingShip_Ashlands";
            }
        }

        private static GameObject InstantiateZeroZdoShipHullClone(
            GameObject prefab,
            Vector3 pos,
            Quaternion rot,
            Transform targetParent)
        {
            if (prefab == null)
            {
                return null;
            }

            GameObject holder = EnsureInactiveHolder();
            GameObject clone = null;

            bool prevForceDisable = ZNetView.m_forceDisableInit;
            ZNetView.m_forceDisableInit = true;
            try
            {
                clone = UnityEngine.Object.Instantiate(prefab, pos, rot, holder.transform);
            }
            finally
            {
                ZNetView.m_forceDisableInit = prevForceDisable;
            }

            if (clone == null)
            {
                return null;
            }

            clone.hideFlags = HideFlags.HideAndDontSave;

            // Strip Ship gameplay, controls, physics, networking, and audio before activation.
            DestroyComponentsInChildren<ShipControlls>(clone);
            DestroyComponentsInChildren<Ship>(clone);
            DestroyComponentsInChildren<Floating>(clone);
            DestroyComponentsInChildren<ImpactEffect>(clone);
            DestroyComponentsInChildren<Container>(clone);
            DestroyComponentsInChildren<Switch>(clone);
            DestroyComponentsInChildren<ZSFX>(clone);
            DestroyComponentsInChildren<AudioSource>(clone);
            StripNetworkPieceAndPhysicsComponents(clone);

            Animator[] animators = clone.GetComponentsInChildren<Animator>(true);
            for (int i = 0; i < animators.Length; i++)
            {
                if (animators[i] != null)
                {
                    animators[i].fireEvents = false;
                }
            }

            clone.transform.SetParent(targetParent, true);
            clone.transform.SetPositionAndRotation(pos, rot);
            return clone;
        }

        private static IEnumerator ShipCapsizeSinkCoroutine(
            GameObject sinkRoot,
            Vector3 startPos,
            Quaternion startRot,
            float heelSign)
        {
            float elapsed = 0f;
            bool midSplashEmitted = false;
            bool lateCrackEmitted = false;

            while (elapsed < ShipCapsizeDurationSec)
            {
                if (sinkRoot == null)
                {
                    yield break;
                }

                elapsed += Time.deltaTime;
                float t = Mathf.Clamp01(elapsed / ShipCapsizeDurationSec);
                float smoothT = Mathf.SmoothStep(0f, 1f, t);
                float dropY = 6.2f * (t * t);

                float heelDeg = heelSign * ShipCapsizeHeelDeg * smoothT;
                float plungePitchDeg = ShipCapsizePlungePitchDeg * (t * t);

                Vector3 pos = startPos;
                pos.y = startPos.y - dropY;
                sinkRoot.transform.position = pos;
                sinkRoot.transform.rotation = startRot * Quaternion.Euler(plungePitchDeg, 0f, heelDeg);

                if (!midSplashEmitted && elapsed >= ShipCapsizeDurationSec * 0.45f)
                {
                    midSplashEmitted = true;
                    SpawnLocalEffect("vfx_water_splash", startPos, Quaternion.identity, 3.8f);
                    SpawnFirstExistingEffect(MastSnapVfxCandidates, startPos + new Vector3(0f, 0.8f, 0f), Quaternion.identity, 3.2f);
                }

                if (!lateCrackEmitted && elapsed >= ShipCapsizeDurationSec * 0.78f)
                {
                    lateCrackEmitted = true;
                    SpawnLocalEffect("sfx_wood_destroyed", startPos, Quaternion.identity, 3.5f);
                    SpawnLocalEffect("vfx_water_splash", startPos, Quaternion.identity, 3.5f);
                }

                yield return null;
            }

            if (sinkRoot != null)
            {
                ActiveSinkClusters.Remove(sinkRoot);
                UnityEngine.Object.Destroy(sinkRoot);
            }
        }

        private static IEnumerator BallistaBoltFlightCoroutine(
            GameObject boltGo,
            Vector3 startPos,
            Vector3 targetPos,
            float durationSec)
        {
            float safeDuration = Mathf.Max(0.05f, durationSec);
            float arcLift = Mathf.Clamp(Vector3.Distance(startPos, targetPos) * 0.025f, 0.10f, 1.1f);
            float elapsed = 0f;
            Vector3 prevPos = startPos;

            // Yield one frame first so TrailRenderer anchors its origin at muzzlePos
            // and elapsed tracks true post-launch flight time (~27.5 m/s).
            yield return null;

            while (elapsed < safeDuration)
            {
                if (boltGo == null)
                {
                    yield break;
                }

                elapsed += Time.deltaTime;
                float t = Mathf.Clamp01(elapsed / safeDuration);
                Vector3 pos = Vector3.Lerp(startPos, targetPos, t);
                pos.y += 4f * arcLift * t * (1f - t);

                Vector3 vel = pos - prevPos;
                if (vel.sqrMagnitude > 0.0001f)
                {
                    boltGo.transform.rotation = Quaternion.LookRotation(vel.normalized, Vector3.up);
                }

                boltGo.transform.position = pos;
                prevPos = pos;
                yield return null;
            }

            SpawnLocalEffect("vfx_HitSparks", targetPos, Quaternion.identity, 2.0f);
            if (boltGo != null)
            {
                ActiveSinkClusters.Remove(boltGo);
                UnityEngine.Object.Destroy(boltGo);
            }
        }

        private static IEnumerator BallistaMuzzlePuffCoroutine(
            GameObject puffGo,
            MeshRenderer puffMr,
            Vector3 startPos,
            Vector3 forwardDir)
        {
            var mpb = new MaterialPropertyBlock();
            float elapsed = 0f;

            if (puffMr != null)
            {
                puffMr.GetPropertyBlock(mpb);
                mpb.SetColor(ColorShaderId, new Color(0.95f, 0.90f, 0.80f, 0.32f));
                puffMr.SetPropertyBlock(mpb);
            }

            yield return null;

            while (elapsed < BallistaMuzzlePuffDurationSec)
            {
                if (puffGo == null)
                {
                    yield break;
                }

                elapsed += Time.deltaTime;
                float t = Mathf.Clamp01(elapsed / BallistaMuzzlePuffDurationSec);
                float easeOut = 1f - ((1f - t) * (1f - t));

                puffGo.transform.position = startPos + (forwardDir * (0.26f * easeOut)) + (Vector3.up * (0.08f * easeOut));
                float scale = Mathf.Lerp(0.55f, 1.05f, easeOut);
                puffGo.transform.localScale = new Vector3(scale, scale * 0.92f, scale * 1.08f);

                if (puffMr != null)
                {
                    float alpha = 0.32f * (1f - t) * (1f - t);
                    puffMr.GetPropertyBlock(mpb);
                    mpb.SetColor(ColorShaderId, new Color(0.95f, 0.90f, 0.80f, alpha));
                    puffMr.SetPropertyBlock(mpb);
                }

                yield return null;
            }

            if (puffGo != null)
            {
                ActiveSinkClusters.Remove(puffGo);
                UnityEngine.Object.Destroy(puffGo);
            }
        }

        private static Mesh GetOrBuildBallistaBoltMesh()
        {
            if (_ballistaBoltMesh != null)
            {
                return _ballistaBoltMesh;
            }

            // Sturdy 8-sided dark-oak harpoon shaft (zero GameObject.CreatePrimitive):
            // length = 1.45m (z = -0.825m .. +0.625m), radius = 0.045m, verified outward winding.
            const int sides = 8;
            const float radius = 0.045f;
            const float zBack = -0.825f;
            const float zFront = 0.625f;

            var verts = new Vector3[(sides * 2) + 2];
            for (int i = 0; i < sides; i++)
            {
                float angle = i * (Mathf.PI * 2f / sides);
                float x = Mathf.Cos(angle) * radius;
                float y = Mathf.Sin(angle) * radius;
                verts[i] = new Vector3(x, y, zBack);
                verts[sides + i] = new Vector3(x, y, zFront);
            }

            int backCenter = sides * 2;
            int frontCenter = backCenter + 1;
            verts[backCenter] = new Vector3(0f, 0f, zBack);
            verts[frontCenter] = new Vector3(0f, 0f, zFront);

            var tris = new int[sides * 12];
            int ti = 0;
            for (int i = 0; i < sides; i++)
            {
                int next = (i + 1) % sides;
                int b0 = i;
                int b1 = next;
                int f0 = sides + i;
                int f1 = sides + next;

                // Outward-facing cylindrical side quad
                tris[ti++] = b0;
                tris[ti++] = f1;
                tris[ti++] = f0;

                tris[ti++] = b0;
                tris[ti++] = b1;
                tris[ti++] = f1;

                // Rear cap (-Z normal)
                tris[ti++] = backCenter;
                tris[ti++] = b1;
                tris[ti++] = b0;

                // Front cap (+Z normal)
                tris[ti++] = frontCenter;
                tris[ti++] = f0;
                tris[ti++] = f1;
            }

            var mesh = new Mesh
            {
                name = "ValheimFlood_BallistaBoltMesh",
                hideFlags = HideFlags.HideAndDontSave
            };
            mesh.vertices = verts;
            mesh.triangles = tris;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            _ballistaBoltMesh = mesh;
            return _ballistaBoltMesh;
        }

        private static Material GetOrBuildBallistaBoltMaterial()
        {
            if (_ballistaBoltMaterial != null)
            {
                return _ballistaBoltMaterial;
            }

            Shader shader = Shader.Find("Standard")
                ?? Shader.Find("Particles/Standard Unlit")
                ?? Shader.Find("Sprites/Default");
            if (shader == null)
            {
                return null;
            }

            var mat = new Material(shader)
            {
                name = "ValheimFlood_BallistaBoltMat",
                hideFlags = HideFlags.HideAndDontSave
            };
            if (mat.HasProperty("_Color"))
            {
                mat.SetColor("_Color", new Color(0.28f, 0.17f, 0.09f, 1.0f));
            }

            if (mat.HasProperty("_Metallic"))
            {
                mat.SetFloat("_Metallic", 0.08f);
            }

            if (mat.HasProperty("_Glossiness"))
            {
                mat.SetFloat("_Glossiness", 0.32f);
            }

            if (mat.HasProperty("_EmissionColor"))
            {
                mat.SetColor("_EmissionColor", new Color(0.08f, 0.045f, 0.02f, 1.0f));
                mat.EnableKeyword("_EMISSION");
            }

            _ballistaBoltMaterial = mat;
            return _ballistaBoltMaterial;
        }

        private static Mesh GetOrBuildBallistaBoltHeadMesh()
        {
            if (_ballistaBoltHeadMesh != null)
            {
                return _ballistaBoltHeadMesh;
            }

            // Bright iron barbed harpoon head + socket collar (zero GameObject.CreatePrimitive):
            // 8-sided iron socket wrapping the shaft nose (z = +0.44..+0.64m) + flared barbed broadhead (z = +0.54..+0.96m).
            const int sides = 8;
            const float collarRadius = 0.056f;
            const float taperRadius = 0.046f;
            const float zTaper = 0.42f;
            const float zCollarBack = 0.46f;
            const float zCollarFront = 0.64f;

            var verts = new List<Vector3>(64);
            var tris = new List<int>(144);

            // Socket collar rings (0..7 taper, 8..15 back collar, 16..23 front collar)
            for (int i = 0; i < sides; i++)
            {
                float angle = i * (Mathf.PI * 2f / sides);
                float cos = Mathf.Cos(angle);
                float sin = Mathf.Sin(angle);
                verts.Add(new Vector3(cos * taperRadius, sin * taperRadius, zTaper));
            }

            for (int i = 0; i < sides; i++)
            {
                float angle = i * (Mathf.PI * 2f / sides);
                float cos = Mathf.Cos(angle);
                float sin = Mathf.Sin(angle);
                verts.Add(new Vector3(cos * collarRadius, sin * collarRadius, zCollarBack));
            }

            for (int i = 0; i < sides; i++)
            {
                float angle = i * (Mathf.PI * 2f / sides);
                float cos = Mathf.Cos(angle);
                float sin = Mathf.Sin(angle);
                verts.Add(new Vector3(cos * collarRadius, sin * collarRadius, zCollarFront));
            }

            for (int i = 0; i < sides; i++)
            {
                int next = (i + 1) % sides;
                // Rear bevel ring -> back collar
                tris.Add(i);
                tris.Add(sides + next);
                tris.Add(sides + i);
                tris.Add(i);
                tris.Add(next);
                tris.Add(sides + next);

                // Collar cylinder body
                int c0 = sides + i;
                int c1 = sides + next;
                int f0 = (sides * 2) + i;
                int f1 = (sides * 2) + next;
                tris.Add(c0);
                tris.Add(f1);
                tris.Add(f0);
                tris.Add(c0);
                tris.Add(c1);
                tris.Add(f1);
            }

            // Faceted flared barbed spearhead (separate vertices per face for crisp metallic shading)
            Vector3 tip = new Vector3(0f, 0f, 0.96f);
            Vector3 neck = new Vector3(0f, 0f, 0.62f);
            Vector3 w0 = new Vector3(0.145f, 0f, 0.54f);   // +X barb wing
            Vector3 w1 = new Vector3(0f, 0.095f, 0.58f);   // +Y spine ridge
            Vector3 w2 = new Vector3(-0.145f, 0f, 0.54f);  // -X barb wing
            Vector3 w3 = new Vector3(0f, -0.095f, 0.58f);  // -Y spine ridge

            // 4 forward blade faces (verified outward winding)
            AddFacetedTriangle(verts, tris, tip, w0, w1);
            AddFacetedTriangle(verts, tris, tip, w1, w2);
            AddFacetedTriangle(verts, tris, tip, w2, w3);
            AddFacetedTriangle(verts, tris, tip, w3, w0);

            // 4 swept-back barb undersides (verified outward -Z winding)
            AddFacetedTriangle(verts, tris, neck, w1, w0);
            AddFacetedTriangle(verts, tris, neck, w2, w1);
            AddFacetedTriangle(verts, tris, neck, w3, w2);
            AddFacetedTriangle(verts, tris, neck, w0, w3);

            var mesh = new Mesh
            {
                name = "ValheimFlood_BallistaBoltHeadMesh",
                hideFlags = HideFlags.HideAndDontSave
            };
            mesh.SetVertices(verts);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            _ballistaBoltHeadMesh = mesh;
            return _ballistaBoltHeadMesh;
        }

        private static void AddFacetedTriangle(
            List<Vector3> verts,
            List<int> tris,
            Vector3 a,
            Vector3 b,
            Vector3 c)
        {
            int idx = verts.Count;
            verts.Add(a);
            verts.Add(b);
            verts.Add(c);
            tris.Add(idx);
            tris.Add(idx + 1);
            tris.Add(idx + 2);
        }

        private static Material GetOrBuildBallistaBoltHeadMaterial()
        {
            if (_ballistaBoltHeadMaterial != null)
            {
                return _ballistaBoltHeadMaterial;
            }

            Shader shader = Shader.Find("Standard")
                ?? Shader.Find("Particles/Standard Unlit")
                ?? Shader.Find("Sprites/Default");
            if (shader == null)
            {
                return null;
            }

            var mat = new Material(shader)
            {
                name = "ValheimFlood_BallistaBoltHeadMat",
                hideFlags = HideFlags.HideAndDontSave
            };
            if (mat.HasProperty("_Color"))
            {
                mat.SetColor("_Color", new Color(0.84f, 0.88f, 0.93f, 1.0f));
            }

            if (mat.HasProperty("_Metallic"))
            {
                mat.SetFloat("_Metallic", 0.85f);
            }

            if (mat.HasProperty("_Glossiness"))
            {
                mat.SetFloat("_Glossiness", 0.78f);
            }

            if (mat.HasProperty("_EmissionColor"))
            {
                mat.SetColor("_EmissionColor", new Color(0.28f, 0.32f, 0.38f, 1.0f));
                mat.EnableKeyword("_EMISSION");
            }

            _ballistaBoltHeadMaterial = mat;
            return _ballistaBoltHeadMaterial;
        }

        private static Mesh GetOrBuildBallistaBoltFletchMesh()
        {
            if (_ballistaBoltFletchMesh != null)
            {
                return _ballistaBoltFletchMesh;
            }

            // 4 crossed glowing gold/amber swept-back trapezoid fletching fins (width = 0.24m, double-sided, zero CreatePrimitive).
            const float rootR = 0.042f;
            const float halfWidth = 0.12f;
            const float zLeadRoot = -0.30f;
            const float zLeadTip = -0.46f;
            const float zTrailTip = -0.78f;
            const float zTrailRoot = -0.80f;

            var verts = new Vector3[]
            {
                // +X fin
                new Vector3(rootR, 0f, zLeadRoot),       // 0
                new Vector3(halfWidth, 0f, zLeadTip),    // 1
                new Vector3(halfWidth, 0f, zTrailTip),   // 2
                new Vector3(rootR, 0f, zTrailRoot),      // 3
                // -X fin
                new Vector3(-rootR, 0f, zLeadRoot),      // 4
                new Vector3(-halfWidth, 0f, zLeadTip),   // 5
                new Vector3(-halfWidth, 0f, zTrailTip),  // 6
                new Vector3(-rootR, 0f, zTrailRoot),     // 7
                // +Y fin
                new Vector3(0f, rootR, zLeadRoot),       // 8
                new Vector3(0f, halfWidth, zLeadTip),    // 9
                new Vector3(0f, halfWidth, zTrailTip),   // 10
                new Vector3(0f, rootR, zTrailRoot),      // 11
                // -Y fin
                new Vector3(0f, -rootR, zLeadRoot),      // 12
                new Vector3(0f, -halfWidth, zLeadTip),   // 13
                new Vector3(0f, -halfWidth, zTrailTip),  // 14
                new Vector3(0f, -rootR, zTrailRoot)      // 15
            };

            var tris = new int[]
            {
                // +X fin (both sides)
                0, 1, 2,  0, 2, 3,
                0, 2, 1,  0, 3, 2,
                // -X fin (both sides)
                4, 5, 6,  4, 6, 7,
                4, 6, 5,  4, 7, 6,
                // +Y fin (both sides)
                8, 9, 10,  8, 10, 11,
                8, 10, 9,  8, 11, 10,
                // -Y fin (both sides)
                12, 13, 14,  12, 14, 15,
                12, 14, 13,  12, 15, 14
            };

            var mesh = new Mesh
            {
                name = "ValheimFlood_BallistaBoltFletchMesh",
                hideFlags = HideFlags.HideAndDontSave
            };
            mesh.vertices = verts;
            mesh.triangles = tris;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            _ballistaBoltFletchMesh = mesh;
            return _ballistaBoltFletchMesh;
        }

        private static Material GetOrBuildBallistaBoltGlowMaterial()
        {
            if (_ballistaBoltGlowMaterial != null)
            {
                return _ballistaBoltGlowMaterial;
            }

            Shader shader = Shader.Find("Particles/Standard Unlit")
                ?? Shader.Find("Sprites/Default")
                ?? Shader.Find("Standard");
            if (shader == null)
            {
                return null;
            }

            var mat = new Material(shader)
            {
                name = "ValheimFlood_BallistaBoltGlowMat",
                hideFlags = HideFlags.HideAndDontSave
            };
            if (mat.HasProperty("_Color"))
            {
                mat.SetColor("_Color", new Color(1.0f, 0.82f, 0.22f, 1.0f));
            }

            if (mat.HasProperty("_EmissionColor"))
            {
                mat.SetColor("_EmissionColor", new Color(1.0f, 0.70f, 0.14f, 1.0f) * 2.2f);
                mat.EnableKeyword("_EMISSION");
            }

            _ballistaBoltGlowMaterial = mat;
            return _ballistaBoltGlowMaterial;
        }

        private static Material GetOrBuildBallistaBoltTrailMaterial()
        {
            if (_ballistaBoltTrailMaterial != null)
            {
                return _ballistaBoltTrailMaterial;
            }

            Shader shader = Shader.Find("Sprites/Default")
                ?? Shader.Find("Particles/Standard Unlit");
            if (shader == null)
            {
                return null;
            }

            if (_ballistaBoltTrailTexture == null)
            {
                const int w = 32;
                const int h = 16;
                var tex = new Texture2D(w, h, TextureFormat.RGBA32, mipChain: false)
                {
                    name = "ValheimFlood_BallistaTrailTex",
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear,
                    hideFlags = HideFlags.HideAndDontSave
                };
                var pixels = new Color[w * h];
                for (int y = 0; y < h; y++)
                {
                    float v = ((y + 0.5f) / h) * 2f - 1f;
                    float radial = Mathf.Clamp01(1f - (v * v));
                    for (int x = 0; x < w; x++)
                    {
                        float u = (x + 0.5f) / w;
                        float a = radial * radial * Mathf.Lerp(1.0f, 0.15f, u);
                        pixels[(y * w) + x] = new Color(1.0f, 0.94f, 0.75f, a);
                    }
                }

                tex.SetPixels(pixels);
                tex.Apply(updateMipmaps: false, makeNoLongerReadable: true);
                _ballistaBoltTrailTexture = tex;
            }

            var mat = new Material(shader)
            {
                name = "ValheimFlood_BallistaBoltTrailMat",
                hideFlags = HideFlags.HideAndDontSave,
                renderQueue = 3100
            };
            if (mat.HasProperty("_MainTex"))
            {
                mat.SetTexture("_MainTex", _ballistaBoltTrailTexture);
            }

            if (mat.HasProperty("_Color"))
            {
                mat.SetColor("_Color", Color.white);
            }

            _ballistaBoltTrailMaterial = mat;
            return _ballistaBoltTrailMaterial;
        }

        private static Mesh GetOrBuildBallistaMuzzlePuffMesh()
        {
            if (_ballistaMuzzlePuffMesh != null)
            {
                return _ballistaMuzzlePuffMesh;
            }

            // 3 overlapping compact faceted octahedron release puffs strictly <= 0.19m radius (zero GameObject.CreatePrimitive).
            var verts = new List<Vector3>(18);
            var uvs = new List<Vector2>(18);
            var tris = new List<int>(72);

            AddOctahedronPuffLobe(verts, uvs, tris, new Vector3(0f, 0.01f, 0.04f), 0.13f);
            AddOctahedronPuffLobe(verts, uvs, tris, new Vector3(0.07f, 0.03f, 0.06f), 0.09f);
            AddOctahedronPuffLobe(verts, uvs, tris, new Vector3(-0.07f, 0.02f, 0.05f), 0.085f);

            var mesh = new Mesh
            {
                name = "ValheimFlood_BallistaMuzzlePuffMesh",
                hideFlags = HideFlags.HideAndDontSave
            };
            mesh.SetVertices(verts);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            _ballistaMuzzlePuffMesh = mesh;
            return _ballistaMuzzlePuffMesh;
        }

        private static void AddOctahedronPuffLobe(
            List<Vector3> verts,
            List<Vector2> uvs,
            List<int> tris,
            Vector3 center,
            float radius)
        {
            int b = verts.Count;
            verts.Add(center + new Vector3(0f, radius, 0f));   // 0 top
            verts.Add(center + new Vector3(0f, -radius, 0f));  // 1 bottom
            verts.Add(center + new Vector3(radius, 0f, 0f));   // 2 +X
            verts.Add(center + new Vector3(-radius, 0f, 0f));  // 3 -X
            verts.Add(center + new Vector3(0f, 0f, radius));   // 4 +Z
            verts.Add(center + new Vector3(0f, 0f, -radius));  // 5 -Z

            for (int i = 0; i < 6; i++)
            {
                uvs.Add(new Vector2(0.5f, 0.5f));
            }

            // Upper 4 faces
            tris.Add(b + 0); tris.Add(b + 4); tris.Add(b + 2);
            tris.Add(b + 0); tris.Add(b + 2); tris.Add(b + 5);
            tris.Add(b + 0); tris.Add(b + 5); tris.Add(b + 3);
            tris.Add(b + 0); tris.Add(b + 3); tris.Add(b + 4);
            // Lower 4 faces
            tris.Add(b + 1); tris.Add(b + 2); tris.Add(b + 4);
            tris.Add(b + 1); tris.Add(b + 5); tris.Add(b + 2);
            tris.Add(b + 1); tris.Add(b + 3); tris.Add(b + 5);
            tris.Add(b + 1); tris.Add(b + 4); tris.Add(b + 3);
        }

        private static Material GetOrBuildBallistaMuzzlePuffMaterial()
        {
            if (_ballistaMuzzlePuffMaterial != null)
            {
                return _ballistaMuzzlePuffMaterial;
            }

            Shader shader = Shader.Find("Sprites/Default")
                ?? Shader.Find("Particles/Standard Unlit");
            if (shader == null)
            {
                return null;
            }

            if (_ballistaMuzzlePuffTexture == null)
            {
                const int size = 32;
                var tex = new Texture2D(size, size, TextureFormat.RGBA32, mipChain: false)
                {
                    name = "ValheimFlood_BallistaMuzzlePuffTex",
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear,
                    hideFlags = HideFlags.HideAndDontSave
                };
                var pixels = new Color[size * size];
                for (int y = 0; y < size; y++)
                {
                    float dy = (((y + 0.5f) / size) * 2f) - 1f;
                    for (int x = 0; x < size; x++)
                    {
                        float dx = (((x + 0.5f) / size) * 2f) - 1f;
                        float r = Mathf.Sqrt((dx * dx) + (dy * dy));
                        float a = Mathf.Clamp01(1f - r);
                        pixels[(y * size) + x] = new Color(1f, 0.96f, 0.88f, a * a);
                    }
                }

                tex.SetPixels(pixels);
                tex.Apply(updateMipmaps: false, makeNoLongerReadable: true);
                _ballistaMuzzlePuffTexture = tex;
            }

            var mat = new Material(shader)
            {
                name = "ValheimFlood_BallistaMuzzlePuffMat",
                hideFlags = HideFlags.HideAndDontSave,
                renderQueue = 3100
            };
            if (mat.HasProperty("_MainTex"))
            {
                mat.SetTexture("_MainTex", _ballistaMuzzlePuffTexture);
            }

            if (mat.HasProperty("_Color"))
            {
                mat.SetColor("_Color", new Color(0.95f, 0.90f, 0.80f, 0.32f));
            }

            if (mat.HasProperty("_Mode"))
            {
                mat.SetFloat("_Mode", 2f);
            }

            if (mat.HasProperty("_SrcBlend"))
            {
                mat.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
            }

            if (mat.HasProperty("_DstBlend"))
            {
                mat.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
            }

            if (mat.HasProperty("_ZWrite"))
            {
                mat.SetInt("_ZWrite", 0);
            }

            mat.EnableKeyword("_ALPHABLEND_ON");
            _ballistaMuzzlePuffMaterial = mat;
            return _ballistaMuzzlePuffMaterial;
        }

        private static IEnumerator MatchOverFireworksCoroutine(Vector3 center)
        {
            float intervalSec = FireworksBurstCount > 1
                ? FireworksTotalDurationSec / (FireworksBurstCount - 1)
                : 0f;

            for (int i = 0; i < FireworksBurstCount; i++)
            {
                float angleRad = (i * (360f / FireworksBurstCount) + 25f) * Mathf.Deg2Rad;
                float radius = 10f + (i % 2) * 5.5f;
                float height = 11f + (i % 3) * 3.0f;
                Vector3 burstPos = new Vector3(
                    center.x + Mathf.Cos(angleRad) * radius,
                    center.y + height,
                    center.z + Mathf.Sin(angleRad) * radius);

                SpawnFirstExistingEffect(FireworkCandidates, burstPos, Quaternion.identity, 5.0f);

                if (i < FireworksBurstCount - 1 && intervalSec > 0f)
                {
                    yield return new WaitForSeconds(intervalSec);
                }
            }
        }
    }
}
