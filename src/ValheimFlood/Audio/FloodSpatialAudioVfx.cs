using System;
using System.Collections;
using System.Collections.Generic;
using Jotunn.Managers;
using UnityEngine;

namespace ValheimFlood.Audio
{
    /// <summary>
    /// Strictly client-side, zero-ZDO 3D spatial audio and VFX engine for ValheimFlood.
    /// Every local prefab clone is instantiated under an inactive holder with
    /// <see cref="ZNetView.m_forceDisableInit"/> toggled inside a try/finally block,
    /// stripping all network and physics components before activation so zero ZDOs are ever created.
    /// </summary>
    public static class FloodSpatialAudioVfx
    {
        private const int MaxSinkClusterPieces = 24;
        private const float SinkDurationSec = 1.2f;
        private const float SinkMidSplashSec = 0.6f;
        private const float SinkDropAccel = 4.8f;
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

        private static readonly Dictionary<string, GameObject> PrefabCache =
            new Dictionary<string, GameObject>(StringComparer.Ordinal);

        private static readonly List<GameObject> ActiveSinkClusters = new List<GameObject>(8);

        private static GameObject _inactiveHolder;
        private static GameObject _risingWaterLoopGo;
        private static AudioSource _risingWaterLoopSource;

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

            float targetTiltDeg = 28f + ((seed % 1401) / 1400f) * 14f;
            coroutineHost.StartCoroutine(RaftSinkVisualCoroutine(clusterRoot, centroid, tiltAxis, targetTiltDeg));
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
            bool midSplashEmitted = false;

            while (elapsed < SinkDurationSec)
            {
                if (clusterRoot == null)
                {
                    yield break;
                }

                elapsed += Time.deltaTime;
                float t = Mathf.Min(elapsed, SinkDurationSec);
                float progress01 = Mathf.Clamp01(t / SinkDurationSec);

                Vector3 pos = centroid;
                pos.y = centroid.y - SinkDropAccel * t * t;
                clusterRoot.transform.position = pos;
                clusterRoot.transform.rotation = Quaternion.AngleAxis(targetTiltDeg * progress01, tiltAxis);

                if (!midSplashEmitted && elapsed >= SinkMidSplashSec)
                {
                    midSplashEmitted = true;
                    SpawnLocalEffect("vfx_water_splash", centroid, Quaternion.identity, 3.5f);
                }

                yield return null;
            }

            if (clusterRoot != null)
            {
                ActiveSinkClusters.Remove(clusterRoot);
                UnityEngine.Object.Destroy(clusterRoot);
            }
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
