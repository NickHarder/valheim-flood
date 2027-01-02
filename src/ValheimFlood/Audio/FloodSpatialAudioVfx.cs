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
        private const float LocalDunkStaggerCadenceSec = 1.4f;
        private const float SinkDunkDetectRadiusMeters = 8.5f;
        private const int FireworksBurstCount = 5;
        private const float FireworksTotalDurationSec = 3.5f;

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
        /// Emits a zero-ZDO deck ballista bowstring twang SFX and visible oak-and-iron bolt tracer
        /// from <paramref name="muzzlePos"/> toward <paramref name="targetPos"/>.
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

            SpawnFirstExistingEffect(BallistaTwangSfxCandidates, muzzlePos, Quaternion.identity, 3.0f);

            if (coroutineHost == null)
            {
                return;
            }

            Mesh boltMesh = GetOrBuildBallistaBoltMesh();
            Material boltMat = GetOrBuildBallistaBoltMaterial();
            if (boltMesh == null || boltMat == null)
            {
                return;
            }

            var boltGo = new GameObject("ValheimFlood_BallistaBoltTracer")
            {
                hideFlags = HideFlags.HideAndDontSave
            };

            Vector3 dir = targetPos - muzzlePos;
            float dist = dir.magnitude;
            if (dist < 0.25f)
            {
                dir = Vector3.forward;
                dist = 10f;
                targetPos = muzzlePos + (dir * dist);
            }
            else
            {
                dir /= dist;
            }

            boltGo.transform.SetPositionAndRotation(muzzlePos, Quaternion.LookRotation(dir, Vector3.up));

            MeshFilter mf = boltGo.AddComponent<MeshFilter>();
            mf.sharedMesh = boltMesh;

            MeshRenderer mr = boltGo.AddComponent<MeshRenderer>();
            mr.sharedMaterial = boltMat;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;

            ActiveSinkClusters.Add(boltGo);
            float flightDuration = Mathf.Clamp(dist / 68f, 0.14f, 0.95f);
            coroutineHost.StartCoroutine(BallistaBoltFlightCoroutine(boltGo, muzzlePos, targetPos, flightDuration));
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
            float elapsed = 0f;
            float arcLift = Mathf.Clamp(Vector3.Distance(startPos, targetPos) * 0.045f, 0.25f, 2.2f);
            Vector3 prevPos = startPos;

            while (elapsed < durationSec)
            {
                if (boltGo == null)
                {
                    yield break;
                }

                elapsed += Time.deltaTime;
                float t = Mathf.Clamp01(elapsed / Mathf.Max(0.05f, durationSec));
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

        private static Mesh GetOrBuildBallistaBoltMesh()
        {
            if (_ballistaBoltMesh != null)
            {
                return _ballistaBoltMesh;
            }

            // Sleek procedural oak-and-iron ballista bolt (zero GameObject.CreatePrimitive):
            // 4-sided tapered shaft + flared iron bolt head + fletching fin along +Z.
            var verts = new Vector3[]
            {
                // Tip (+Z)
                new Vector3(0f, 0f, 0.92f),
                // Head shoulder ring
                new Vector3(0.065f, 0f, 0.62f),
                new Vector3(0f, 0.065f, 0.62f),
                new Vector3(-0.065f, 0f, 0.62f),
                new Vector3(0f, -0.065f, 0.62f),
                // Tail shaft ring
                new Vector3(0.032f, 0f, -0.68f),
                new Vector3(0f, 0.032f, -0.68f),
                new Vector3(-0.032f, 0f, -0.68f),
                new Vector3(0f, -0.032f, -0.68f),
                // Rear cap
                new Vector3(0f, 0f, -0.78f)
            };

            var tris = new int[]
            {
                // Iron spearhead
                0, 2, 1,  0, 3, 2,  0, 4, 3,  0, 1, 4,
                // Shaft quads
                1, 2, 6,  1, 6, 5,
                2, 3, 7,  2, 7, 6,
                3, 4, 8,  3, 8, 7,
                4, 1, 5,  4, 5, 8,
                // Rear cap
                9, 5, 6,  9, 6, 7,  9, 7, 8,  9, 8, 5
            };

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

            Shader shader = Shader.Find("Particles/Standard Unlit")
                ?? Shader.Find("Standard")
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
                mat.SetColor("_Color", new Color(1.0f, 0.80f, 0.34f, 1.0f));
            }

            if (mat.HasProperty("_EmissionColor"))
            {
                mat.SetColor("_EmissionColor", new Color(1.0f, 0.62f, 0.18f, 1.0f) * 1.4f);
                mat.EnableKeyword("_EMISSION");
            }

            _ballistaBoltMaterial = mat;
            return _ballistaBoltMaterial;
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
