using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using BepInEx;
using HarmonyLib;
using Jotunn.Managers;
using UnityEngine;
using ValheimFlood.Combat;
using ValheimFlood.Config;
using ValheimFlood.Core;
using ValheimFlood.Match;

namespace ValheimFlood.Arena
{
    /// <summary>
    /// Server-authoritative Sky Basin arena manager for Classic Flood, Team Flood, and Practice Dockyard.
    /// Spawns embedded PlanBuild blueprints at NW quadrant (-4096, 5600, 4096), constructs temporary
    /// dry-dock build scaffolds, drops scaffolds on flood completion, and performs ownership-claiming
    /// ZDOMan teardown of all vf_round_piece ZDOs.
    /// </summary>
    public static class FloodBasinManager
    {
        public const string OpenWorldCoastBasinName = "OpenWorldCoast";

        private const string EmbeddedResourcePrefix = "ValheimFlood.Arena.DefaultArenas.";
        private const float SkyBasinMinAltitudeY = CoastalHarborMath.SkyBasinAltitudeThresholdY;
        private const float BuildDeckRelativeY = FloodConstants.BuildDeckY - FloodConstants.BasinFloorY;
        private const float DryWaterRelativeY = FloodConstants.DryWaterY - FloodConstants.BasinFloorY;
        private const float FloodWaterRelativeY = FloodConstants.FloodTargetWaterY - FloodConstants.BasinFloorY;

        private static readonly int PlayerPrefabHash = "Player".GetStableHashCode();
        private static bool _hasActiveBasinOrigin;
        private static Vector3 _activeBasinOrigin;

        public static readonly string[] BuiltInBasinNames =
        {
            "MeadhallBasin",
            "DvergrAtoll",
            "AshlandsCaldera",
            "DeepNorthIceFjord",
            "SunkenSwampCrypts",
            "PlainsFulingLagoon"
        };

        private static readonly Vector2[] BuildBayOffsetsXZ =
        {
            new Vector2(-22f, -22f),
            new Vector2(22f, -22f),
            new Vector2(-22f, 22f),
            new Vector2(22f, 22f)
        };

        private static readonly List<ZDOID> TrackedBasinZdoIds = new List<ZDOID>();
        private static readonly List<ZDOID> TrackedScaffoldZdoIds = new List<ZDOID>();
        private static readonly List<ZDOID>[] TrackedTeamScaffoldZdoIds =
        {
            new List<ZDOID>(),
            new List<ZDOID>(),
            new List<ZDOID>(),
            new List<ZDOID>(),
            new List<ZDOID>()
        };
        private static readonly Dictionary<string, string> RemoteCustomBasins =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private const float BayBannerPilingOffsetMeters = 7.8f;

        private static readonly Color[] BuildBayTeamColors =
        {
            new Color(0.95f, 0.25f, 0.22f, 1f),
            new Color(0.22f, 0.58f, 0.98f, 1f),
            new Color(0.24f, 0.88f, 0.42f, 1f),
            new Color(0.98f, 0.78f, 0.18f, 1f)
        };

        private static GameObject _cornerLanternRoot;
        private static readonly GameObject[] BayCornerLanternRoots = new GameObject[5];

        private static GameObject _coastalHarborDressingRoot;
        private static bool _hasCoastalDressingOrigin;
        private static Vector3 _coastalDressingOrigin;
        private static bool _hasCachedShorelineOverlook;
        private static Vector3 _cachedShorelineOverlookPos;
        private static Quaternion _cachedShorelineOverlookRot = Quaternion.identity;

        private static readonly string[] CornerLanternPrefabFallbacks =
        {
            "piece_brazier_standing01",
            "piece_groundtorch_wood",
            "piece_dvergr_lantern",
            "piece_dvergr_wall_lantern"
        };

        private static readonly string[] TeamBayPrimaryBanners =
        {
            "piece_banner01",
            "piece_banner04",
            "piece_banner03",
            "piece_banner02"
        };

        private static readonly string[] BannerFallbackChain =
        {
            "piece_banner01",
            "piece_banner02",
            "piece_banner03",
            "piece_banner04",
            "piece_groundtorch_wood",
            "piece_brazier_standing01"
        };

        private static readonly string[] HarborMooringPrefabFallbacks =
        {
            "wood_pole_log_4",
            "wood_pole2",
            "wood_pole"
        };

        private static readonly string[] CampfirePrefabFallbacks =
        {
            "fire_pit",
            "bonfire",
            "piece_brazier_standing01",
            "piece_groundtorch_wood"
        };

        private static readonly string[] BenchPrefabFallbacks =
        {
            "piece_bench01",
            "wood_bench",
            "piece_logbench",
            "wood_beam"
        };

        private static readonly Vector2[] HarborOuterPierCornerOffsetsXZ =
        {
            new Vector2(-36f, -36f),
            new Vector2(36f, -36f),
            new Vector2(-36f, 36f),
            new Vector2(36f, 36f)
        };

        private const float BuildBayClutterSweepIntervalSec = 1.0f;
        private static float _nextBuildBayClutterSweepTime;
        private static readonly List<GameObject> HiddenBuildBayClutter = new List<GameObject>(32);
        private static readonly HashSet<int> HiddenBuildBayClutterIds = new HashSet<int>();

        public static string CustomBasinsDirectory =>
            Path.Combine(Paths.ConfigPath, "ValheimFlood", "Basins");

        public static Vector3 ConfiguredSkyBasinOrigin => new Vector3(
            FloodConfig.BasinCenterX != null ? FloodConfig.BasinCenterX.Value : FloodConstants.BasinCenterX,
            FloodConfig.BasinFloorY != null ? FloodConfig.BasinFloorY.Value : FloodConstants.BasinFloorY,
            FloodConfig.BasinCenterZ != null ? FloodConfig.BasinCenterZ.Value : FloodConstants.BasinCenterZ);

        public static Vector3 ActiveBasinOrigin => _hasActiveBasinOrigin ? _activeBasinOrigin : ConfiguredSkyBasinOrigin;

        public static Vector3 BasinOrigin => ActiveBasinOrigin;

        public static bool IsCoastalOceanMode => ActiveBasinOrigin.y < SkyBasinMinAltitudeY;

        public static float BuildDeckWorldY => IsCoastalOceanMode
            ? CoastalHarborMath.CoastalBuildDeckWorldY
            : (BasinOrigin.y + BuildDeckRelativeY);

        public static float DryWaterWorldY => IsCoastalOceanMode
            ? CoastalHarborMath.CoastalDryWaterWorldY
            : (BasinOrigin.y + DryWaterRelativeY);

        public static float FloodTargetWorldY => IsCoastalOceanMode
            ? CoastalHarborMath.CoastalFloodTargetWorldY
            : (BasinOrigin.y + FloodWaterRelativeY);

        public static void SetActiveBasinOrigin(Vector3 origin)
        {
            if (CoastalHarborMath.IsValidBasinOrigin(origin.x, origin.y, origin.z))
            {
                _activeBasinOrigin = origin;
                _hasActiveBasinOrigin = true;
            }
        }

        public static void ApplySyncedBasinOriginClient(Vector3 origin)
        {
            SetActiveBasinOrigin(origin);
        }

        public static void ResetActiveBasinOrigin()
        {
            _hasActiveBasinOrigin = false;
            _activeBasinOrigin = Vector3.zero;
            ClearCoastalHarborDressing();
        }

        public static bool IsSkyBasinActive { get; private set; }

        public static string ActiveBasinName { get; private set; } = string.Empty;

        public static float BuildBayHalfExtent => BasinBlueprintParser.BuildBayClearHalfExtentMeters;

        public static Vector3 GetBuildBayCenter(int teamIndex)
        {
            int slot = ((teamIndex - 1) % 4 + 4) % 4;
            Vector2 offset = BuildBayOffsetsXZ[slot];
            Vector3 origin = BasinOrigin;
            return new Vector3(origin.x + offset.x, BuildDeckWorldY, origin.z + offset.y);
        }

        /// <summary>
        /// Ensures coastal rival/player boat spawns sit in deep offshore bay water (&gt;= 3.0m water depth
        /// across a 6.0m vessel hull clearance ring) so vessels float level and upright rather than
        /// half-beaching near shallow shoreline sand. Preserves <paramref name="candidatePos"/>.y.
        /// </summary>
        public static Vector3 ResolveDeepOffshoreWaterPosition(
            Vector3 candidatePos,
            float minWaterDepthMeters = CoastalHarborMath.MinRivalBoatWaterDepthMeters)
        {
            if (!IsCoastalOceanMode)
            {
                return candidatePos;
            }

            WorldGenerator wg = WorldGenerator.instance;
            ZoneSystem zs = ZoneSystem.instance;
            if (wg == null && zs == null)
            {
                return candidatePos;
            }

            Vector3 origin = ActiveBasinOrigin;
            float SampleMaxGroundY(float x, float z)
            {
                float worst = float.NegativeInfinity;
                if (wg != null)
                {
                    float wgh = wg.GetHeight(x, z);
                    if (!float.IsNaN(wgh) && !float.IsInfinity(wgh) && wgh > worst)
                    {
                        worst = wgh;
                    }
                }

                if (zs != null &&
                    zs.GetGroundHeight(new Vector3(x, FloodConstants.SeaLevelY, z), out float zsh) &&
                    !float.IsNaN(zsh) && !float.IsInfinity(zsh) && zsh > worst)
                {
                    worst = zsh;
                }

                return float.IsNegativeInfinity(worst) ? (FloodConstants.SeaLevelY - minWaterDepthMeters) : worst;
            }

            if (CoastalHarborMath.ResolveDeepOffshorePosition(
                    candidatePos.x,
                    candidatePos.z,
                    origin.x,
                    origin.z,
                    SampleMaxGroundY,
                    minWaterDepthMeters,
                    out float resolvedX,
                    out float resolvedZ))
            {
                return new Vector3(resolvedX, candidatePos.y, resolvedZ);
            }

            return candidatePos;
        }

        public static bool IsInsideBuildBay(int teamId, Vector3 worldPos)
        {
            Vector3 center = GetBuildBayCenter(teamId);
            float dx = Mathf.Abs(worldPos.x - center.x);
            float dz = Mathf.Abs(worldPos.z - center.z);
            float minY = BasinOrigin.y - 1.5f;
            float maxY = BasinOrigin.y + 26.0f;
            return dx <= BuildBayHalfExtent &&
                   dz <= BuildBayHalfExtent &&
                   worldPos.y >= minY &&
                   worldPos.y <= maxY;
        }

        public static Vector3 GetSpectatorSpawnPoint()
        {
            return BasinOrigin + new Vector3(0f, 11.5f, -36f);
        }

        /// <summary>
        /// Resolves (and caches per active CoastalOcean basin origin) the dry-land Shoreline Spectator
        /// Overlook position and look rotation facing the harbor battle.
        /// </summary>
        public static bool TryGetShorelineSpectatorOverlook(out Vector3 perchPos, out Quaternion lookRot)
        {
            perchPos = Vector3.zero;
            lookRot = Quaternion.identity;

            if (!IsCoastalOceanMode)
            {
                return false;
            }

            Vector3 origin = ActiveBasinOrigin;
            if (_hasCachedShorelineOverlook &&
                _hasCoastalDressingOrigin &&
                (origin - _coastalDressingOrigin).sqrMagnitude <= 0.25f)
            {
                perchPos = _cachedShorelineOverlookPos;
                lookRot = _cachedShorelineOverlookRot;
                return true;
            }

            if (OceanLocatorService.TryResolveShorelineSpectatorPerch(origin, out perchPos, out lookRot))
            {
                _hasCachedShorelineOverlook = true;
                _cachedShorelineOverlookPos = perchPos;
                _cachedShorelineOverlookRot = lookRot;
                return true;
            }

            return false;
        }

        /// <summary>
        /// Allows client-side RPC handlers to mirror whether the Flood Basin is active
        /// so sky daylight overrides / safety floors apply only in SkyBasinFallback mode.
        /// </summary>
        public static void SetSkyBasinActiveClient(bool active, string basinName = "")
        {
            IsSkyBasinActive = active;
            ActiveBasinName = active ? (basinName ?? string.Empty) : string.Empty;

            if (active)
            {
                if (!IsCoastalOceanMode)
                {
                    ClearCoastalHarborDressing();
                    DynamicWaterController.EnsureBasinSafetyFloor();
                }
                else
                {
                    DynamicWaterController.DestroyBasinSafetyFloor();
                    _nextBuildBayClutterSweepTime = 0f;
                    SpawnCoastalHarborDressingClient();
                }
            }
            else
            {
                RestoreHiddenBuildBayClutter();
                ClearBuildBayCornerLanterns();
                ClearCoastalHarborDressing();
                DynamicWaterController.DestroyBasinSafetyFloor();
                ResetActiveBasinOrigin();
            }
        }

        public static void RegisterRemoteCustomBasin(string name, string blueprintText)
        {
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(blueprintText))
            {
                return;
            }

            string sanitized = BasinCaptureSerializer.SanitizeBasinName(name);
            RemoteCustomBasins[sanitized] = blueprintText;
        }

        public static void ClearRemoteCustomBasins()
        {
            RemoteCustomBasins.Clear();
        }

        public static string[] GetAvailableBasinNames()
        {
            return ListAvailableBasins();
        }

        public static string[] ListAvailableBasins()
        {
            var result = new List<string>(BuiltInBasinNames.Length + RemoteCustomBasins.Count + 9);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < BuiltInBasinNames.Length; i++)
            {
                if (seen.Add(BuiltInBasinNames[i]))
                {
                    result.Add(BuiltInBasinNames[i]);
                }
            }

            if (seen.Add(OpenWorldCoastBasinName))
            {
                result.Add(OpenWorldCoastBasinName);
            }

            try
            {
                string customDir = CustomBasinsDirectory;
                if (Directory.Exists(customDir))
                {
                    string[] files = Directory.GetFiles(customDir, "*.blueprint", SearchOption.TopDirectoryOnly);
                    Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < files.Length; i++)
                    {
                        string fileName = Path.GetFileNameWithoutExtension(files[i]);
                        if (!string.IsNullOrWhiteSpace(fileName) && seen.Add(fileName))
                        {
                            result.Add(fileName);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Jotunn.Logger.LogWarning($"[FloodBasinManager] Error scanning custom basins directory: {ex.Message}");
            }

            if (RemoteCustomBasins.Count > 0)
            {
                var remoteNames = new List<string>(RemoteCustomBasins.Keys);
                remoteNames.Sort(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < remoteNames.Count; i++)
                {
                    if (seen.Add(remoteNames[i]))
                    {
                        result.Add(remoteNames[i]);
                    }
                }
            }

            return result.ToArray();
        }

        public static bool TryGetRawBlueprintText(string basinName, out string blueprintText)
        {
            blueprintText = string.Empty;
            if (string.IsNullOrWhiteSpace(basinName))
            {
                return false;
            }

            string trimmed = basinName.Trim();
            string sanitized = BasinCaptureSerializer.SanitizeBasinName(trimmed);

            // 1. Remote synced custom basin cache (VF_CustomBasinSync)
            if (RemoteCustomBasins.TryGetValue(trimmed, out string remoteRaw) && !string.IsNullOrWhiteSpace(remoteRaw))
            {
                blueprintText = remoteRaw;
                return true;
            }

            if (!string.Equals(sanitized, trimmed, StringComparison.OrdinalIgnoreCase) &&
                RemoteCustomBasins.TryGetValue(sanitized, out string remoteSanitized) &&
                !string.IsNullOrWhiteSpace(remoteSanitized))
            {
                blueprintText = remoteSanitized;
                return true;
            }

            // 2. External BepInEx/config/ValheimFlood/Basins/*.blueprint
            try
            {
                string customDir = CustomBasinsDirectory;
                if (Directory.Exists(customDir))
                {
                    string directPath = Path.Combine(customDir, trimmed + ".blueprint");
                    if (File.Exists(directPath))
                    {
                        blueprintText = File.ReadAllText(directPath);
                        if (!string.IsNullOrWhiteSpace(blueprintText))
                        {
                            return true;
                        }
                    }

                    string[] files = Directory.GetFiles(customDir, "*.blueprint", SearchOption.TopDirectoryOnly);
                    for (int i = 0; i < files.Length; i++)
                    {
                        string fileBase = Path.GetFileNameWithoutExtension(files[i]);
                        if (string.Equals(fileBase, trimmed, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(fileBase, sanitized, StringComparison.OrdinalIgnoreCase))
                        {
                            blueprintText = File.ReadAllText(files[i]);
                            if (!string.IsNullOrWhiteSpace(blueprintText))
                            {
                                return true;
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Jotunn.Logger.LogWarning($"[FloodBasinManager] Failed reading custom basin '{trimmed}': {ex.Message}");
            }

            // 3. Embedded built-in Sky Basin resources
            string builtInName = trimmed;
            for (int i = 0; i < BuiltInBasinNames.Length; i++)
            {
                if (string.Equals(BuiltInBasinNames[i], trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    builtInName = BuiltInBasinNames[i];
                    break;
                }
            }

            string embedded = LoadEmbeddedBlueprintText(builtInName);
            if (!string.IsNullOrWhiteSpace(embedded))
            {
                blueprintText = embedded;
                return true;
            }

            return false;
        }

        public static BasinBlueprintData LoadBasinBlueprint(string basinName)
        {
            if (!TryGetRawBlueprintText(basinName, out string text))
            {
                return null;
            }

            return BasinBlueprintParser.Parse(text, basinName);
        }

        public static string ResolveBasinName(string requestedName)
        {
            if (string.IsNullOrWhiteSpace(requestedName))
            {
                return BuiltInBasinNames[0];
            }

            string trimmed = requestedName.Trim();
            if (string.Equals(trimmed, OpenWorldCoastBasinName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "here", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "coast", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "openworld", StringComparison.OrdinalIgnoreCase))
            {
                return OpenWorldCoastBasinName;
            }

            string[] available = ListAvailableBasins();
            for (int i = 0; i < available.Length; i++)
            {
                if (string.Equals(available[i], trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    return available[i];
                }
            }

            // Friendly ValheimPartyHub arena aliases mapped before fallback
            if (string.Equals(trimmed, "MeadowsBay", StringComparison.OrdinalIgnoreCase))
            {
                return "MeadhallBasin";
            }

            if (string.Equals(trimmed, "BlackForestFjord", StringComparison.OrdinalIgnoreCase))
            {
                return "DvergrAtoll";
            }

            if (string.Equals(trimmed, "Ashlands", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "Caldera", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "OceanArena", StringComparison.OrdinalIgnoreCase))
            {
                return "AshlandsCaldera";
            }

            if (string.Equals(trimmed, "IceFjord", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "DeepNorth", StringComparison.OrdinalIgnoreCase))
            {
                return "DeepNorthIceFjord";
            }

            if (string.Equals(trimmed, "SwampCrypts", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "SunkenCrypts", StringComparison.OrdinalIgnoreCase))
            {
                return "SunkenSwampCrypts";
            }

            if (string.Equals(trimmed, "FulingLagoon", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "PlainsLagoon", StringComparison.OrdinalIgnoreCase))
            {
                return "PlainsFulingLagoon";
            }

            return BuiltInBasinNames[0];
        }

        private static GameObject ResolveFirstAvailablePrefab(ZNetScene netScene, string[] prefabNames, string preferredFirst = null)
        {
            if (netScene == null)
            {
                return null;
            }

            if (!string.IsNullOrEmpty(preferredFirst))
            {
                GameObject preferred = netScene.GetPrefab(preferredFirst);
                if (preferred != null)
                {
                    return preferred;
                }
            }

            if (prefabNames == null)
            {
                return null;
            }

            for (int i = 0; i < prefabNames.Length; i++)
            {
                string name = prefabNames[i];
                if (string.IsNullOrEmpty(name) || string.Equals(name, preferredFirst, StringComparison.Ordinal))
                {
                    continue;
                }

                GameObject prefab = netScene.GetPrefab(name);
                if (prefab != null)
                {
                    return prefab;
                }
            }

            return null;
        }

        public static void SpawnBuildBayCornerLanterns(int activeTeamCount)
        {
            if (GUIManager.IsHeadless())
            {
                return;
            }

            ClearBuildBayCornerLanterns();

            int bayCount = activeTeamCount <= 0 ? 4 : Mathf.Clamp(activeTeamCount, 1, 4);
            _cornerLanternRoot = new GameObject("ValheimFlood_BayCornerLanterns");

            ZNetScene netScene = ZNetScene.instance;
            GameObject lanternPrefab = ResolveFirstAvailablePrefab(netScene, CornerLanternPrefabFallbacks);

            // Seat corner lanterns cleanly atop the ±7.8m vertical wood_pole_log_4 seabed pilings
            // (bay banners are mounted server-side directly onto those same pilings — zero mid-air floating banners).
            float pilingOffset = BayBannerPilingOffsetMeters;
            float lanternY = BuildDeckWorldY + 3.25f;

            GameObject stagingHolder = new GameObject("ValheimFlood_LanternStaging");
            stagingHolder.hideFlags = HideFlags.HideAndDontSave;
            stagingHolder.SetActive(false);

            try
            {
                float[] signs = { -1f, 1f };
                for (int bay = 1; bay <= bayCount; bay++)
                {
                    GameObject bayRoot = new GameObject($"ValheimFlood_Bay{bay}_LanternRoot");
                    bayRoot.transform.SetParent(_cornerLanternRoot.transform, false);
                    BayCornerLanternRoots[bay] = bayRoot;

                    Vector3 bayCenter = GetBuildBayCenter(bay);
                    int slot = (bay - 1) % BuildBayTeamColors.Length;
                    Color teamColor = BuildBayTeamColors[slot];

                    for (int sx = 0; sx < signs.Length; sx++)
                    {
                        for (int sz = 0; sz < signs.Length; sz++)
                        {
                            int cornerIndex = sx * 2 + sz + 1;
                            Vector3 cornerPos = new Vector3(
                                bayCenter.x + signs[sx] * pilingOffset,
                                lanternY,
                                bayCenter.z + signs[sz] * pilingOffset);

                            GameObject beacon = CreateCornerLanternVisual(
                                lanternPrefab,
                                stagingHolder,
                                cornerPos,
                                teamColor,
                                bay,
                                cornerIndex);

                            if (beacon != null)
                            {
                                beacon.transform.SetParent(bayRoot.transform, true);
                                beacon.SetActive(true);
                            }
                        }
                    }
                }
            }
            finally
            {
                if (stagingHolder != null)
                {
                    UnityEngine.Object.Destroy(stagingHolder);
                }
            }
        }

        public static void ClearTeamBuildBayCornerLanterns(int teamId)
        {
            if (teamId < 1 || teamId >= BayCornerLanternRoots.Length)
            {
                return;
            }

            if (BayCornerLanternRoots[teamId] != null)
            {
                UnityEngine.Object.Destroy(BayCornerLanternRoots[teamId]);
                BayCornerLanternRoots[teamId] = null;
            }
        }

        public static void ClearBuildBayCornerLanterns()
        {
            for (int i = 0; i < BayCornerLanternRoots.Length; i++)
            {
                BayCornerLanternRoots[i] = null;
            }

            if (_cornerLanternRoot != null)
            {
                UnityEngine.Object.Destroy(_cornerLanternRoot);
                _cornerLanternRoot = null;
            }
        }

        /// <summary>
        /// Spawns zero-ZDO client-side CoastalOcean harbor dressing (headless-gated):
        /// 1. At the resolved dry-land Shoreline Spectator Overlook: Viking Beach Campfire &amp; Mead Bench
        ///    Overlook (warm campfire flame/light, wooden bench, and Viking banner facing the harbor).
        /// 2. Around the CoastalOcean outer pier corners: Norse mooring posts &amp; fluttering Viking banner pennants.
        /// Every decorative prefab is instantiated under an inactive HideFlags.HideAndDontSave staging holder
        /// with ZNetView.m_forceDisableInit = true in try/finally and stripped of gameplay/ZDO components
        /// before reparenting and activation.
        /// </summary>
        public static void SpawnCoastalHarborDressingClient()
        {
            if (GUIManager.IsHeadless() || !IsCoastalOceanMode)
            {
                return;
            }

            Vector3 origin = ActiveBasinOrigin;
            if (_coastalHarborDressingRoot != null &&
                _hasCoastalDressingOrigin &&
                (origin - _coastalDressingOrigin).sqrMagnitude <= 0.25f)
            {
                return;
            }

            ClearCoastalHarborDressing();

            _coastalHarborDressingRoot = new GameObject("ValheimFlood_CoastalHarborDressing");
            _coastalHarborDressingRoot.hideFlags = HideFlags.HideAndDontSave;
            _hasCoastalDressingOrigin = true;
            _coastalDressingOrigin = origin;

            GameObject stagingHolder = new GameObject("ValheimFlood_CoastalDressingStaging");
            stagingHolder.hideFlags = HideFlags.HideAndDontSave;
            stagingHolder.SetActive(false);

            try
            {
                ZNetScene netScene = ZNetScene.instance;

                // 1. CoastalOcean outer pier corners: Norse mooring posts & fluttering Viking banner pennants
                GameObject mooringPrefab = ResolveFirstAvailablePrefab(netScene, HarborMooringPrefabFallbacks);
                GameObject bannerPrimary = ResolveFirstAvailablePrefab(netScene, BannerFallbackChain, "piece_banner01");
                GameObject bannerSecondary = ResolveFirstAvailablePrefab(netScene, BannerFallbackChain, "piece_banner04");

                float mooringTopY = BuildDeckWorldY + 1.2f;
                float bannerBaseY = BuildDeckWorldY + 2.1f;

                for (int i = 0; i < HarborOuterPierCornerOffsetsXZ.Length; i++)
                {
                    Vector2 corner = HarborOuterPierCornerOffsetsXZ[i];
                    Vector3 cornerWorld = new Vector3(origin.x + corner.x, BuildDeckWorldY, origin.z + corner.y);
                    Vector3 toHarbor = new Vector3(origin.x - cornerWorld.x, 0f, origin.z - cornerWorld.z);
                    Vector3 toHarborNorm = toHarbor.sqrMagnitude > 0.001f ? toHarbor.normalized : Vector3.forward;
                    Quaternion faceHarbor = Quaternion.LookRotation(toHarborNorm, Vector3.up);
                    Vector3 outward = -toHarborNorm;

                    // Vertical seabed-to-deck mooring piling flanking the sea-wall corner
                    float postX = cornerWorld.x + outward.x * 1.4f;
                    float postZ = cornerWorld.z + outward.z * 1.4f;
                    for (float py = mooringTopY; py >= CoastalHarborMath.CoastalHarborSeabedY; py -= 4.0f)
                    {
                        Vector3 postPos = new Vector3(postX, py, postZ);
                        GameObject post = InstantiateZeroZdoDecorativeVisual(
                            mooringPrefab,
                            stagingHolder.transform,
                            postPos,
                            faceHarbor,
                            $"ValheimFlood_HarborMooringPost_{i + 1}_{Mathf.RoundToInt(py)}");

                        if (post != null)
                        {
                            post.transform.SetParent(_coastalHarborDressingRoot.transform, true);
                            post.SetActive(true);
                        }
                    }

                    // Fluttering Viking banner pennant mounted flush onto the inward face of the mooring piling
                    GameObject bannerPrefab = (i % 2 == 0) ? bannerPrimary : bannerSecondary;
                    Vector3 bannerPos = new Vector3(
                        postX + toHarborNorm.x * 0.16f,
                        bannerBaseY,
                        postZ + toHarborNorm.z * 0.16f);
                    GameObject banner = InstantiateZeroZdoDecorativeVisual(
                        bannerPrefab,
                        stagingHolder.transform,
                        bannerPos,
                        faceHarbor,
                        $"ValheimFlood_HarborBanner_{i + 1}");

                    if (banner != null)
                    {
                        banner.transform.SetParent(_coastalHarborDressingRoot.transform, true);
                        banner.SetActive(true);
                    }

                    // Crown the two front Shipwright harbor entrance mooring posts with custom 3D dragonhead prows
                    if (i == 0 || i == 1)
                    {
                        Vector3 prowPos = new Vector3(postX, mooringTopY + 2.02f, postZ);
                        FloodCustomModelBuilder.CreateHarborPierDragonProw(
                            prowPos,
                            faceHarbor,
                            _coastalHarborDressingRoot.transform,
                            $"ValheimFlood_HarborPierDragonProw_{i + 1}");
                    }
                }

                // 2. Shoreline Spectator Overlook: Cozy Viking Beach Campfire & Mead Bench Overlook
                if (OceanLocatorService.TryResolveShorelineSpectatorPerch(origin, out Vector3 perchPos, out Quaternion lookRot))
                {
                    _hasCachedShorelineOverlook = true;
                    _cachedShorelineOverlookPos = perchPos;
                    _cachedShorelineOverlookRot = lookRot;

                    SpawnShorelineCampfireOverlookDressing(
                        netScene,
                        stagingHolder.transform,
                        _coastalHarborDressingRoot.transform,
                        perchPos,
                        lookRot);
                }
            }
            finally
            {
                if (stagingHolder != null)
                {
                    UnityEngine.Object.Destroy(stagingHolder);
                }
            }
        }

        public static void ClearCoastalHarborDressing()
        {
            if (_coastalHarborDressingRoot != null)
            {
                UnityEngine.Object.Destroy(_coastalHarborDressingRoot);
                _coastalHarborDressingRoot = null;
            }

            _hasCoastalDressingOrigin = false;
            _coastalDressingOrigin = Vector3.zero;
            _hasCachedShorelineOverlook = false;
            _cachedShorelineOverlookPos = Vector3.zero;
            _cachedShorelineOverlookRot = Quaternion.identity;
        }

        private static void SpawnShorelineCampfireOverlookDressing(
            ZNetScene netScene,
            Transform stagingParent,
            Transform dressingRoot,
            Vector3 perchPos,
            Quaternion lookRot)
        {
            Vector3 forward = lookRot * Vector3.forward;
            Vector3 right = lookRot * Vector3.right;

            // Warm Viking Beach Campfire slightly forward-right of the spectator landing spot
            Vector3 firePos = perchPos + (forward * 1.9f) + (right * 1.35f);
            firePos.y = SampleShorelineGroundY(firePos.x, firePos.z, perchPos.y);

            GameObject firePrefab = ResolveFirstAvailablePrefab(netScene, CampfirePrefabFallbacks);
            GameObject campfire = InstantiateZeroZdoDecorativeVisual(
                firePrefab,
                stagingParent,
                firePos,
                lookRot,
                "ValheimFlood_OverlookCampfire");

            if (campfire != null)
            {
                ActivateCampfireFlameVisuals(campfire);
            }
            else
            {
                campfire = new GameObject("ValheimFlood_OverlookCampfire");
                campfire.transform.SetPositionAndRotation(firePos, lookRot);
            }

            EnsureWarmCampfirePointLight(campfire);
            campfire.transform.SetParent(dressingRoot, true);
            campfire.SetActive(true);

            // Wooden Viking Mead Bench facing the harbor battle
            Vector3 benchPos = perchPos - (forward * 1.0f) - (right * 1.45f);
            benchPos.y = SampleShorelineGroundY(benchPos.x, benchPos.z, perchPos.y);

            GameObject benchPrefab = ResolveFirstAvailablePrefab(netScene, BenchPrefabFallbacks);
            GameObject bench = InstantiateZeroZdoDecorativeVisual(
                benchPrefab,
                stagingParent,
                benchPos,
                lookRot,
                "ValheimFlood_OverlookMeadBench");

            if (bench != null)
            {
                bench.transform.SetParent(dressingRoot, true);
                bench.SetActive(true);
            }

            // Viking Shoreline Banner mounted on a grounded timber piling facing the harbor
            Vector3 bannerBasePos = perchPos + (forward * 1.15f) - (right * 2.35f);
            float bannerGroundY = SampleShorelineGroundY(bannerBasePos.x, bannerBasePos.z, perchPos.y);

            GameObject overlookPostPrefab = ResolveFirstAvailablePrefab(netScene, HarborMooringPrefabFallbacks);
            GameObject overlookPost = InstantiateZeroZdoDecorativeVisual(
                overlookPostPrefab,
                stagingParent,
                new Vector3(bannerBasePos.x, bannerGroundY + 1.4f, bannerBasePos.z),
                lookRot,
                "ValheimFlood_OverlookBannerPost");

            if (overlookPost != null)
            {
                overlookPost.transform.SetParent(dressingRoot, true);
                overlookPost.SetActive(true);
            }

            Vector3 bannerPos = new Vector3(
                bannerBasePos.x + forward.x * 0.16f,
                bannerGroundY + 2.3f,
                bannerBasePos.z + forward.z * 0.16f);

            GameObject bannerPrefab = ResolveFirstAvailablePrefab(netScene, BannerFallbackChain, "piece_banner01");
            GameObject banner = InstantiateZeroZdoDecorativeVisual(
                bannerPrefab,
                stagingParent,
                bannerPos,
                lookRot,
                "ValheimFlood_OverlookBanner");

            if (banner != null)
            {
                banner.transform.SetParent(dressingRoot, true);
                banner.SetActive(true);
            }
        }

        private static GameObject InstantiateZeroZdoDecorativeVisual(
            GameObject prefab,
            Transform stagingParent,
            Vector3 pos,
            Quaternion rot,
            string objectName)
        {
            if (prefab == null || stagingParent == null)
            {
                return null;
            }

            GameObject clone = null;
            bool prevForceDisable = ZNetView.m_forceDisableInit;
            ZNetView.m_forceDisableInit = true;
            try
            {
                clone = UnityEngine.Object.Instantiate(prefab, pos, rot, stagingParent);
            }
            finally
            {
                ZNetView.m_forceDisableInit = prevForceDisable;
            }

            if (clone == null)
            {
                return null;
            }

            clone.name = objectName;
            StripZeroZdoDecorativeComponents(clone);
            return clone;
        }

        private static void StripZeroZdoDecorativeComponents(GameObject root)
        {
            if (root == null)
            {
                return;
            }

            DestroyComponentsImmediate<EffectArea>(root);
            DestroyComponentsImmediate<RandomMaterialValues>(root);
            DestroyComponentsImmediate<MaterialVariation>(root);
            DestroyComponentsImmediate<StaticPhysics>(root);
            DestroyComponentsImmediate<CinderSpawner>(root);
            DestroyComponentsImmediate<Fireplace>(root);
            DestroyComponentsImmediate<SmokeSpawner>(root);
            DestroyComponentsImmediate<Piece>(root);
            DestroyComponentsImmediate<WearNTear>(root);
            DestroyComponentsImmediate<ZSyncTransform>(root);
            DestroyComponentsImmediate<ZNetView>(root);
            DestroyComponentsImmediate<Collider>(root);
            DestroyComponentsImmediate<Rigidbody>(root);
        }

        private static void ActivateCampfireFlameVisuals(GameObject campfireRoot)
        {
            Transform[] children = campfireRoot.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < children.Length; i++)
            {
                Transform child = children[i];
                if (child == null || child == campfireRoot.transform)
                {
                    continue;
                }

                string lower = child.name.ToLowerInvariant();
                if (lower.Contains("_enabled") || lower.Contains("flame") || lower.Contains("fire") || lower.Contains("ember"))
                {
                    child.gameObject.SetActive(true);
                }
            }
        }

        private static void EnsureWarmCampfirePointLight(GameObject campfireRoot)
        {
            Color warmAmber = new Color(1.0f, 0.58f, 0.20f, 1f);
            Light[] existingLights = campfireRoot.GetComponentsInChildren<Light>(true);
            if (existingLights != null && existingLights.Length > 0)
            {
                for (int i = 0; i < existingLights.Length; i++)
                {
                    if (existingLights[i] != null)
                    {
                        existingLights[i].enabled = true;
                        existingLights[i].color = warmAmber;
                        existingLights[i].range = Mathf.Max(existingLights[i].range, 12.0f);
                        existingLights[i].intensity = Mathf.Max(existingLights[i].intensity, 1.85f);
                    }
                }

                return;
            }

            var lightHolder = new GameObject("CampfireLight");
            lightHolder.transform.SetParent(campfireRoot.transform, false);
            lightHolder.transform.localPosition = new Vector3(0f, 0.85f, 0f);
            Light point = lightHolder.AddComponent<Light>();
            point.type = LightType.Point;
            point.color = warmAmber;
            point.range = 13.5f;
            point.intensity = 2.1f;
        }

        private static float SampleShorelineGroundY(float worldX, float worldZ, float fallbackY)
        {
            if (ZoneSystem.instance != null &&
                ZoneSystem.instance.GetGroundHeight(new Vector3(worldX, fallbackY, worldZ), out float groundY) &&
                !float.IsNaN(groundY) &&
                !float.IsInfinity(groundY))
            {
                return groundY;
            }

            if (WorldGenerator.instance != null)
            {
                float wgY = WorldGenerator.instance.GetHeight(worldX, worldZ);
                if (!float.IsNaN(wgY) && !float.IsInfinity(wgY))
                {
                    return wgY;
                }
            }

            return fallbackY;
        }

        public static bool SpawnBasinServer(string basinName)
        {
            return SpawnBasinServer(basinName, null);
        }

        public static bool SpawnBasinServer(string basinName, Vector3? openWorldAnchor)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer() || ZNetScene.instance == null)
            {
                return false;
            }

            string resolvedName = ResolveBasinName(basinName);
            bool isOpenWorldCoast = string.Equals(resolvedName, OpenWorldCoastBasinName, StringComparison.OrdinalIgnoreCase);
            string blueprintName = isOpenWorldCoast ? BuiltInBasinNames[0] : resolvedName;

            BasinBlueprintData blueprint = LoadBasinBlueprint(blueprintName);
            if (blueprint == null)
            {
                Jotunn.Logger.LogError($"[FloodBasinManager] Blueprint not found for '{blueprintName}'.");
                return false;
            }

            if (!BasinBlueprintParser.ValidateBlueprint(blueprint, out List<string> errors))
            {
                Jotunn.Logger.LogError(
                    $"[FloodBasinManager] Blueprint '{blueprintName}' failed validation ({errors.Count} error(s)): " +
                    (errors.Count > 0 ? errors[0] : "Unknown"));
                return false;
            }

            string placementMode = FloodConfig.GetEffectiveBasinPlacementMode();
            Vector3 resolvedOrigin = ResolveBasinOriginServer(resolvedName, placementMode, openWorldAnchor, out bool coastalMode);

            CleanupAllRoundZdosServer();
            SetActiveBasinOrigin(resolvedOrigin);

            Vector3 origin = ActiveBasinOrigin;
            int spawnedStatic = 0;
            int spawnedPilings = 0;
            WorldGenerator wg = coastalMode ? WorldGenerator.instance : null;
            var pilingColumns = coastalMode
                ? new Dictionary<long, (Vector3 LowestPos, bool PreferStone)>(64)
                : null;

            for (int i = 0; i < blueprint.Pieces.Count; i++)
            {
                BlueprintPieceEntry entry = blueprint.Pieces[i];
                if (entry == null || string.IsNullOrWhiteSpace(entry.PrefabName))
                {
                    continue;
                }

                Vector3 worldPos = origin + new Vector3(entry.PosX, entry.PosY, entry.PosZ);

                if (coastalMode && ShouldSkipCoastalBlueprintPiece(entry.PrefabName, worldPos.y))
                {
                    continue;
                }

                // In CoastalOcean harbor mode, skip non-harbor blueprint pieces hovering/sinking over water below 35.5m
                // so the natural cove water remains spotless with zero submerged rubble or sunken tents.
                if (coastalMode && worldPos.y < CoastalHarborMath.CoastalSubmergedStoneMaxY && wg != null)
                {
                    float seabedY = wg.GetHeight(worldPos.x, worldPos.z);
                    if (seabedY < FloodConstants.SeaLevelY)
                    {
                        continue;
                    }
                }

                GameObject prefab = ResolveStaticPrefab(entry.PrefabName);
                if (prefab == null)
                {
                    continue;
                }

                // In OpenWorldCoast mode, avoid burying static perimeter walls inside natural shoreline hills.
                if (coastalMode && isOpenWorldCoast && wg != null)
                {
                    float groundH = wg.GetHeight(worldPos.x, worldPos.z);
                    if (groundH > worldPos.y + 0.75f)
                    {
                        continue;
                    }
                }

                Quaternion worldRot = NormalizeOrIdentity(entry.RotX, entry.RotY, entry.RotZ, entry.RotW);

                GameObject go = UnityEngine.Object.Instantiate(prefab, worldPos, worldRot);
                if (go == null)
                {
                    continue;
                }

                if (Mathf.Abs(entry.ScaleX - 1f) > 0.001f ||
                    Mathf.Abs(entry.ScaleY - 1f) > 0.001f ||
                    Mathf.Abs(entry.ScaleZ - 1f) > 0.001f)
                {
                    go.transform.localScale = new Vector3(entry.ScaleX, entry.ScaleY, entry.ScaleZ);
                }

                ConfigureStaticPieceWear(go);

                ZNetView znv = go.GetComponent<ZNetView>();
                if (znv != null && znv.IsValid())
                {
                    ZDO zdo = znv.GetZDO();
                    if (zdo != null)
                    {
                        zdo.Persistent = false;
                        zdo.Set(FloodZdoKeys.RoundPiece, true);
                        zdo.Set(FloodZdoKeys.BasinStatic, true);
                        TrackedBasinZdoIds.Add(zdo.m_uid);
                    }
                }

                if (coastalMode && pilingColumns != null && ShouldSupportWithCoastalPiling(entry))
                {
                    int qx = Mathf.RoundToInt(worldPos.x * 0.5f);
                    int qz = Mathf.RoundToInt(worldPos.z * 0.5f);
                    long colKey = ((long)qx << 32) ^ (uint)qz;
                    bool preferStone = IsStoneLikePrefab(entry.PrefabName);
                    if (!pilingColumns.TryGetValue(colKey, out var existing) || worldPos.y < existing.LowestPos.y)
                    {
                        pilingColumns[colKey] = (worldPos, preferStone);
                    }
                }

                spawnedStatic++;
            }

            if (coastalMode && pilingColumns != null && pilingColumns.Count > 0)
            {
                spawnedPilings = SpawnCoastalHarborPilingsServer(pilingColumns);
            }

            int spawnedScaffolds = SpawnDryDockScaffoldsServer();

            IsSkyBasinActive = true;
            ActiveBasinName = resolvedName;

            if (!coastalMode)
            {
                ClearCoastalHarborDressing();
                DynamicWaterController.EnsureBasinSafetyFloor();
            }
            else
            {
                DynamicWaterController.DestroyBasinSafetyFloor();
                _nextBuildBayClutterSweepTime = 0f;
                SweepBuildBayClutterNow();
                SpawnCoastalHarborDressingClient();
            }

            SkyArenaPathfindingPatches.PokeArenaNavMesh(origin);

            Jotunn.Logger.LogInfo(
                $"[FloodBasinManager] Spawned {(coastalMode ? "Coastal Harbor" : "Sky Basin")} '{resolvedName}' at {origin} " +
                $"({spawnedStatic} static pieces, {spawnedPilings} seabed pilings, {spawnedScaffolds} dry-dock scaffold pieces).");
            return spawnedStatic > 0 || spawnedScaffolds > 0;
        }

        private static Vector3 ResolveBasinOriginServer(
            string resolvedName,
            string placementMode,
            Vector3? openWorldAnchor,
            out bool coastalMode)
        {
            bool requestOpenWorld =
                string.Equals(resolvedName, OpenWorldCoastBasinName, StringComparison.OrdinalIgnoreCase) ||
                openWorldAnchor.HasValue ||
                string.Equals(placementMode, "OpenWorldCoast", StringComparison.OrdinalIgnoreCase);

            if (requestOpenWorld)
            {
                Vector3 anchor = openWorldAnchor.HasValue
                    ? openWorldAnchor.Value
                    : (!GUIManager.IsHeadless() && Player.m_localPlayer != null
                        ? Player.m_localPlayer.transform.position
                        : Vector3.zero);

                if (anchor.sqrMagnitude > 1f &&
                    OceanLocatorService.TryLocateOpenWorldCoastNear(anchor, out Vector3 nearOrigin))
                {
                    coastalMode = true;
                    return nearOrigin;
                }

                if (OceanLocatorService.TryLocateCoastalHarborBasin(BuiltInBasinNames[0], out Vector3 fallbackCoast))
                {
                    coastalMode = true;
                    return fallbackCoast;
                }
            }
            else if (string.Equals(placementMode, "SkyBasinFallback", StringComparison.OrdinalIgnoreCase))
            {
                coastalMode = false;
                return ConfiguredSkyBasinOrigin;
            }
            else if (OceanLocatorService.TryLocateCoastalHarborBasin(resolvedName, out Vector3 coastalOrigin))
            {
                coastalMode = true;
                return coastalOrigin;
            }

            coastalMode = false;
            return ConfiguredSkyBasinOrigin;
        }

        public static bool ShouldSkipCoastalBlueprintPiece(string prefabName, float worldY)
        {
            return CoastalHarborMath.ShouldSkipCoastalBlueprintPiece(prefabName, worldY);
        }

        internal static bool ShouldSkipCoastalBlueprintPiece(BlueprintPieceEntry entry, float originY)
        {
            if (entry == null)
            {
                return true;
            }

            return ShouldSkipCoastalBlueprintPiece(entry.PrefabName, originY + entry.PosY);
        }

        private static bool ShouldSupportWithCoastalPiling(BlueprintPieceEntry entry)
        {
            if (entry == null || string.IsNullOrWhiteSpace(entry.PrefabName))
            {
                return false;
            }

            string lower = entry.PrefabName.ToLowerInvariant();
            if (lower.Contains("torch") || lower.Contains("brazier") || lower.Contains("lantern") ||
                lower.Contains("banner") || lower.Contains("gate"))
            {
                return false;
            }

            bool isPerimeter = Mathf.Abs(entry.PosX) >= 28f || Mathf.Abs(entry.PosZ) >= 28f;
            bool isPierOrTower = lower.Contains("pillar") || lower.Contains("pole") ||
                                 lower.Contains("wall") || lower.Contains("floor");
            return isPierOrTower && (isPerimeter || entry.PosY >= 4.0f);
        }

        private static bool IsStoneLikePrefab(string prefabName)
        {
            if (string.IsNullOrWhiteSpace(prefabName))
            {
                return false;
            }

            string lower = prefabName.ToLowerInvariant();
            return lower.Contains("stone") || lower.Contains("marble") || lower.Contains("grausten") || lower.Contains("iron");
        }

        private static int SpawnCoastalHarborPilingsServer(Dictionary<long, (Vector3 LowestPos, bool PreferStone)> columns)
        {
            GameObject woodPiling = ZNetScene.instance.GetPrefab("wood_pole_log_4")
                ?? ZNetScene.instance.GetPrefab("wood_pole2")
                ?? ZNetScene.instance.GetPrefab("stone_pillar");
            GameObject stonePiling = ZNetScene.instance.GetPrefab("stone_pillar")
                ?? woodPiling;

            if (woodPiling == null && stonePiling == null)
            {
                return 0;
            }

            int spawned = 0;
            const float stepY = 4.0f;
            const float seabedY = CoastalHarborMath.CoastalHarborSeabedY;

            foreach (var kvp in columns)
            {
                Vector3 topPos = kvp.Value.LowestPos;
                if (topPos.y <= seabedY + 0.5f)
                {
                    continue;
                }

                GameObject pilingPrefab = kvp.Value.PreferStone ? (stonePiling ?? woodPiling) : (woodPiling ?? stonePiling);
                if (pilingPrefab == null)
                {
                    continue;
                }

                for (float py = topPos.y - 2.0f; py >= seabedY; py -= stepY)
                {
                    Vector3 pPos = new Vector3(topPos.x, py, topPos.z);
                    GameObject go = UnityEngine.Object.Instantiate(pilingPrefab, pPos, Quaternion.identity);
                    if (go == null)
                    {
                        continue;
                    }

                    ConfigureStaticPieceWear(go);
                    ZNetView znv = go.GetComponent<ZNetView>();
                    if (znv != null && znv.IsValid())
                    {
                        ZDO zdo = znv.GetZDO();
                        if (zdo != null)
                        {
                            zdo.Persistent = false;
                            zdo.Set(FloodZdoKeys.RoundPiece, true);
                            zdo.Set(FloodZdoKeys.BasinStatic, true);
                            TrackedBasinZdoIds.Add(zdo.m_uid);
                            spawned++;
                        }
                    }
                }
            }

            return spawned;
        }

        public static int DropTeamDryDockScaffoldServer(int teamId)
        {
            ClearTeamBuildBayCornerLanterns(teamId);

            if (teamId < 1 || teamId > 4 || ZNet.instance == null || !ZNet.instance.IsServer() || ZDOMan.instance == null)
            {
                return 0;
            }

            var toDestroy = new List<ZDO>();
            var seen = new HashSet<ZDOID>();
            HashSet<ZDOID> protectedPlayers = CollectProtectedPlayerZdos();

            List<ZDOID> teamTracked = TrackedTeamScaffoldZdoIds[teamId];
            for (int i = 0; i < teamTracked.Count; i++)
            {
                ZDOID id = teamTracked[i];
                if (id.IsNone() || protectedPlayers.Contains(id) || !seen.Add(id))
                {
                    continue;
                }

                ZDO zdo = ZDOMan.instance.GetZDO(id);
                if (zdo != null && zdo.IsValid() && zdo.GetPrefab() != PlayerPrefabHash)
                {
                    toDestroy.Add(zdo);
                }
            }

            foreach (ZDO zdo in ZDOMan.instance.m_objectsByID.Values)
            {
                if (zdo == null || !zdo.IsValid())
                {
                    continue;
                }

                if (protectedPlayers.Contains(zdo.m_uid) || zdo.GetPrefab() == PlayerPrefabHash)
                {
                    continue;
                }

                if (zdo.GetBool(FloodZdoKeys.DockScaffold, false) &&
                    zdo.GetInt(FloodZdoKeys.OwnerTeam, 0) == teamId &&
                    seen.Add(zdo.m_uid))
                {
                    toDestroy.Add(zdo);
                }
            }

            teamTracked.Clear();
            for (int i = TrackedScaffoldZdoIds.Count - 1; i >= 0; i--)
            {
                if (seen.Contains(TrackedScaffoldZdoIds[i]))
                {
                    TrackedScaffoldZdoIds.RemoveAt(i);
                }
            }

            int destroyed = DestroyZdosWithOwnershipClaim(toDestroy);
            if (destroyed > 0)
            {
                Jotunn.Logger.LogInfo($"[FloodBasinManager] Dropped {destroyed} dry-dock scaffold/piling/banner ZDO(s) for Team {teamId}.");
            }

            return destroyed;
        }

        public static int DropDockScaffoldsServer()
        {
            ClearBuildBayCornerLanterns();

            if (ZNet.instance == null || !ZNet.instance.IsServer() || ZDOMan.instance == null)
            {
                return 0;
            }

            var toDestroy = new List<ZDO>();
            var seen = new HashSet<ZDOID>();
            HashSet<ZDOID> protectedPlayers = CollectProtectedPlayerZdos();

            for (int i = 0; i < TrackedScaffoldZdoIds.Count; i++)
            {
                ZDOID id = TrackedScaffoldZdoIds[i];
                if (id.IsNone() || protectedPlayers.Contains(id) || !seen.Add(id))
                {
                    continue;
                }

                ZDO zdo = ZDOMan.instance.GetZDO(id);
                if (zdo != null && zdo.IsValid() && zdo.GetPrefab() != PlayerPrefabHash)
                {
                    toDestroy.Add(zdo);
                }
            }

            foreach (ZDO zdo in ZDOMan.instance.m_objectsByID.Values)
            {
                if (zdo == null || !zdo.IsValid())
                {
                    continue;
                }

                if (protectedPlayers.Contains(zdo.m_uid) || zdo.GetPrefab() == PlayerPrefabHash)
                {
                    continue;
                }

                if (zdo.GetBool(FloodZdoKeys.DockScaffold, false) && seen.Add(zdo.m_uid))
                {
                    toDestroy.Add(zdo);
                }
            }

            TrackedScaffoldZdoIds.Clear();
            for (int t = 0; t < TrackedTeamScaffoldZdoIds.Length; t++)
            {
                TrackedTeamScaffoldZdoIds[t].Clear();
            }

            int destroyed = DestroyZdosWithOwnershipClaim(toDestroy);
            if (destroyed > 0)
            {
                Jotunn.Logger.LogInfo($"[FloodBasinManager] Dropped {destroyed} dry-dock scaffold ZDO(s).");
            }

            return destroyed;
        }

        public static int CleanupAllRoundZdosServer()
        {
            TrackedBasinZdoIds.Clear();
            TrackedScaffoldZdoIds.Clear();
            for (int t = 0; t < TrackedTeamScaffoldZdoIds.Length; t++)
            {
                TrackedTeamScaffoldZdoIds[t].Clear();
            }
            IsSkyBasinActive = false;
            ActiveBasinName = string.Empty;
            RestoreHiddenBuildBayClutter();
            ClearBuildBayCornerLanterns();
            ClearCoastalHarborDressing();
            DynamicWaterController.DestroyBasinSafetyFloor();

            if (ZNet.instance == null || !ZNet.instance.IsServer() || ZDOMan.instance == null)
            {
                return 0;
            }

            HashSet<ZDOID> protectedPlayers = CollectProtectedPlayerZdos();
            var toDestroy = new List<ZDO>();

            foreach (ZDO zdo in ZDOMan.instance.m_objectsByID.Values)
            {
                if (zdo == null || !zdo.IsValid())
                {
                    continue;
                }

                if (protectedPlayers.Contains(zdo.m_uid) || zdo.GetPrefab() == PlayerPrefabHash)
                {
                    continue;
                }

                bool isFloodRoundPiece =
                    zdo.GetBool(FloodZdoKeys.RoundPiece, false) ||
                    zdo.GetBool(FloodZdoKeys.BasinStatic, false) ||
                    zdo.GetBool(FloodZdoKeys.DockScaffold, false) ||
                    zdo.GetBool(FloodZdoKeys.RaftPiece, false) ||
                    zdo.GetBool(FloodZdoKeys.BasaltPad, false) ||
                    zdo.GetBool(FloodZdoKeys.ShipCatapult, false) ||
                    zdo.GetBool(FloodZdoKeys.PowderKeg, false) ||
                    zdo.GetInt(FloodZdoKeys.ShipTeam, 0) != 0;

                if (isFloodRoundPiece)
                {
                    toDestroy.Add(zdo);
                }
            }

            int destroyed = DestroyZdosWithOwnershipClaim(toDestroy);
            if (destroyed > 0)
            {
                Jotunn.Logger.LogInfo($"[FloodBasinManager] Cleaned up {destroyed} ValheimFlood round ZDO(s).");
            }

            return destroyed;
        }

        public static void SweepOrphanedBasinZdosOnStartup()
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer() || ZDOMan.instance == null)
            {
                return;
            }

            if (FloodConfig.AutoCleanupOrphansOnBoot != null && !FloodConfig.AutoCleanupOrphansOnBoot.Value)
            {
                return;
            }

            int destroyed = CleanupAllRoundZdosServer();
            if (destroyed > 0)
            {
                Jotunn.Logger.LogInfo($"[FloodBasinManager] Swept {destroyed} orphaned vf_round_piece ZDO(s) on server startup.");
            }
        }

        private static int SpawnDryDockScaffoldsServer()
        {
            ZNetScene netScene = ZNetScene.instance;
            GameObject floorPrefab = netScene.GetPrefab("wood_floor");
            GameObject pierPrefab = IsCoastalOceanMode
                ? (netScene.GetPrefab("wood_pole_log_4")
                    ?? netScene.GetPrefab("wood_pole2")
                    ?? netScene.GetPrefab("stone_pillar")
                    ?? floorPrefab)
                : (netScene.GetPrefab("wood_pole2")
                    ?? netScene.GetPrefab("stone_pillar")
                    ?? floorPrefab);
            GameObject bannerPilingPrefab = ResolveFirstAvailablePrefab(netScene, HarborMooringPrefabFallbacks) ?? pierPrefab;

            if (floorPrefab == null)
            {
                return 0;
            }

            for (int t = 0; t < TrackedTeamScaffoldZdoIds.Length; t++)
            {
                TrackedTeamScaffoldZdoIds[t].Clear();
            }

            int spawned = 0;
            bool coastal = IsCoastalOceanMode;
            float[] legOffsets = { -4f, 4f };
            float[] bannerPilingSigns = { -1f, 1f };

            for (int bay = 1; bay <= 4; bay++)
            {
                Vector3 bayCenter = GetBuildBayCenter(bay);
                float deckY = bayCenter.y - 0.1f;

                // 10m x 10m dry-dock slipway deck (5x5 of 2m wood_floor tiles) centered inside the 17m build bay
                for (int dx = -4; dx <= 4; dx += 2)
                {
                    for (int dz = -4; dz <= 4; dz += 2)
                    {
                        Vector3 tilePos = new Vector3(bayCenter.x + dx, deckY, bayCenter.z + dz);
                        if (SpawnScaffoldPiece(floorPrefab, tilePos, Quaternion.identity, bay))
                        {
                            spawned++;
                        }
                    }
                }

                // 4 corner vertical cradle legs beneath the dry-dock deck (extending to Y = 20m seabed in coastal mode)
                if (pierPrefab != null)
                {
                    for (int ix = 0; ix < legOffsets.Length; ix++)
                    {
                        for (int iz = 0; iz < legOffsets.Length; iz++)
                        {
                            if (coastal)
                            {
                                for (float ly = bayCenter.y - 2.0f; ly >= CoastalHarborMath.CoastalHarborSeabedY; ly -= 4.0f)
                                {
                                    Vector3 legPos = new Vector3(bayCenter.x + legOffsets[ix], ly, bayCenter.z + legOffsets[iz]);
                                    if (SpawnScaffoldPiece(pierPrefab, legPos, Quaternion.identity, bay))
                                    {
                                        spawned++;
                                    }
                                }
                            }
                            else
                            {
                                Vector3 legPos = new Vector3(
                                    bayCenter.x + legOffsets[ix],
                                    bayCenter.y - 2.6f,
                                    bayCenter.z + legOffsets[iz]);
                                if (SpawnScaffoldPiece(pierPrefab, legPos, Quaternion.identity, bay))
                                {
                                    spawned++;
                                }
                            }
                        }
                    }
                }

                // 4 outer bay vertical wood_pole_log_4 seabed pilings at ±7.8m with team banners mounted flush onto each piling
                int slot = (bay - 1) % TeamBayPrimaryBanners.Length;
                GameObject bannerPrefab = ResolveFirstAvailablePrefab(netScene, BannerFallbackChain, TeamBayPrimaryBanners[slot]);
                float minPilingY = coastal ? CoastalHarborMath.CoastalHarborSeabedY : (bayCenter.y - 4.0f);

                for (int sx = 0; sx < bannerPilingSigns.Length; sx++)
                {
                    for (int sz = 0; sz < bannerPilingSigns.Length; sz++)
                    {
                        float px = bayCenter.x + bannerPilingSigns[sx] * BayBannerPilingOffsetMeters;
                        float pz = bayCenter.z + bannerPilingSigns[sz] * BayBannerPilingOffsetMeters;

                        if (bannerPilingPrefab != null)
                        {
                            for (float py = bayCenter.y + 1.2f; py >= minPilingY; py -= 4.0f)
                            {
                                Vector3 pilingPos = new Vector3(px, py, pz);
                                if (SpawnScaffoldPiece(bannerPilingPrefab, pilingPos, Quaternion.identity, bay))
                                {
                                    spawned++;
                                }
                            }
                        }

                        if (bannerPrefab != null && bannerPilingPrefab != null)
                        {
                            Vector3 toCenter = new Vector3(bayCenter.x - px, 0f, bayCenter.z - pz);
                            Vector3 toCenterNorm = toCenter.sqrMagnitude > 0.001f ? toCenter.normalized : Vector3.forward;
                            Quaternion faceCenter = Quaternion.LookRotation(toCenterNorm, Vector3.up);
                            Vector3 bannerPos = new Vector3(
                                px + toCenterNorm.x * 0.16f,
                                bayCenter.y + 2.15f,
                                pz + toCenterNorm.z * 0.16f);

                            if (SpawnScaffoldPiece(bannerPrefab, bannerPos, faceCenter, bay))
                            {
                                spawned++;
                            }
                        }
                    }
                }
            }

            return spawned;
        }

        private static bool SpawnScaffoldPiece(GameObject prefab, Vector3 pos, Quaternion rot, int ownerTeamId)
        {
            GameObject go = UnityEngine.Object.Instantiate(prefab, pos, rot);
            if (go == null)
            {
                return false;
            }

            ConfigureStaticPieceWear(go);

            ZNetView znv = go.GetComponent<ZNetView>();
            if (znv != null && znv.IsValid())
            {
                ZDO zdo = znv.GetZDO();
                if (zdo != null)
                {
                    zdo.Persistent = false;
                    zdo.Set(FloodZdoKeys.RoundPiece, true);
                    zdo.Set(FloodZdoKeys.DockScaffold, true);
                    if (ownerTeamId >= 1 && ownerTeamId <= 4)
                    {
                        zdo.Set(FloodZdoKeys.OwnerTeam, ownerTeamId);
                        TrackedTeamScaffoldZdoIds[ownerTeamId].Add(zdo.m_uid);
                    }

                    TrackedScaffoldZdoIds.Add(zdo.m_uid);
                    return true;
                }
            }

            return false;
        }

        private static GameObject CreateCornerLanternVisual(
            GameObject lanternPrefab,
            GameObject stagingHolder,
            Vector3 cornerPos,
            Color teamColor,
            int bayIndex,
            int cornerIndex)
        {
            if (lanternPrefab != null && stagingHolder != null)
            {
                GameObject beacon = InstantiateZeroZdoDecorativeVisual(
                    lanternPrefab,
                    stagingHolder.transform,
                    cornerPos,
                    Quaternion.identity,
                    $"ValheimFlood_Bay{bayIndex}_Lantern_{cornerIndex}");

                if (beacon != null)
                {
                    ActivateCampfireFlameVisuals(beacon);
                    StripVisualLanternComponents(beacon);
                    TintLanternVisual(beacon, teamColor);
                    return beacon;
                }
            }

            var lightBeacon = new GameObject($"ValheimFlood_Bay{bayIndex}_Beacon_{cornerIndex}");
            lightBeacon.transform.position = cornerPos + Vector3.up * 0.85f;

            Light fallbackLight = lightBeacon.AddComponent<Light>();
            fallbackLight.type = LightType.Point;
            fallbackLight.color = teamColor;
            fallbackLight.range = 6.5f;
            fallbackLight.intensity = 1.6f;

            return lightBeacon;
        }

        private static void StripVisualLanternComponents(GameObject root)
        {
            StripZeroZdoDecorativeComponents(root);
        }

        private static void DestroyComponentsImmediate<T>(GameObject root) where T : Component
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

        private static void TintLanternVisual(GameObject root, Color teamColor)
        {
            Light[] lights = root.GetComponentsInChildren<Light>(true);
            if (lights != null && lights.Length > 0)
            {
                for (int i = 0; i < lights.Length; i++)
                {
                    if (lights[i] != null)
                    {
                        lights[i].color = teamColor;
                    }
                }
            }
            else
            {
                Light pointLight = root.AddComponent<Light>();
                pointLight.type = LightType.Point;
                pointLight.color = teamColor;
                pointLight.range = 6.5f;
                pointLight.intensity = 1.5f;
            }

            Renderer[] renderers = root.GetComponentsInChildren<Renderer>(true);
            if (renderers != null && renderers.Length > 0)
            {
                var mpb = new MaterialPropertyBlock();
                for (int i = 0; i < renderers.Length; i++)
                {
                    Renderer r = renderers[i];
                    if (r == null)
                    {
                        continue;
                    }

                    r.GetPropertyBlock(mpb);
                    mpb.SetColor("_EmissionColor", teamColor * 1.35f);
                    mpb.SetColor("_Color", Color.Lerp(Color.white, teamColor, 0.55f));
                    r.SetPropertyBlock(mpb);
                }
            }
        }

        private static void ConfigureStaticPieceWear(GameObject go)
        {
            WearNTear wnt = go.GetComponent<WearNTear>();
            if (wnt != null)
            {
                wnt.m_noSupportWear = true;
                wnt.m_noRoofWear = true;
            }
        }

        /// <summary>
        /// Pure C# case-sensitive Valheim 1.0 prefab alias helper for unit-testable mapping checks.
        /// </summary>
        internal static string ResolveStaticPrefabName(string blueprintPrefab)
        {
            return BasinBlueprintParser.ResolveStaticPrefabName(blueprintPrefab);
        }

        private static GameObject ResolveStaticPrefab(string prefabName)
        {
            if (string.IsNullOrWhiteSpace(prefabName) || ZNetScene.instance == null)
            {
                return null;
            }

            string canonicalName = ResolveStaticPrefabName(prefabName);
            GameObject prefab = ZNetScene.instance.GetPrefab(canonicalName);
            if (prefab != null)
            {
                return prefab;
            }

            if (!string.Equals(canonicalName, prefabName, StringComparison.Ordinal))
            {
                prefab = ZNetScene.instance.GetPrefab(prefabName);
                if (prefab != null)
                {
                    return prefab;
                }
            }

            // Safe runtime fallbacks for Valheim 1.0 architectural prefab aliases
            if (string.Equals(canonicalName, "Piece_grausten_floor_2x2", StringComparison.Ordinal))
            {
                return ZNetScene.instance.GetPrefab("stone_floor_2x2")
                    ?? ZNetScene.instance.GetPrefab("stone_floor")
                    ?? ZNetScene.instance.GetPrefab("wood_floor");
            }

            if (string.Equals(canonicalName, "Piece_grausten_wall_2x2", StringComparison.Ordinal))
            {
                return ZNetScene.instance.GetPrefab("stone_wall_4x2")
                    ?? ZNetScene.instance.GetPrefab("stone_wall_2x1");
            }

            if (string.Equals(canonicalName, "Piece_grausten_pillarbase_medium", StringComparison.Ordinal))
            {
                return ZNetScene.instance.GetPrefab("Piece_grausten_pillar_medium")
                    ?? ZNetScene.instance.GetPrefab("stone_pillar");
            }

            if (string.Equals(canonicalName, "woodwall", StringComparison.Ordinal))
            {
                return ZNetScene.instance.GetPrefab("wood_wall_half")
                    ?? ZNetScene.instance.GetPrefab("stone_wall_2x1");
            }

            if (string.Equals(canonicalName, "wood_pillar", StringComparison.Ordinal))
            {
                return ZNetScene.instance.GetPrefab("wood_pole2") ?? ZNetScene.instance.GetPrefab("wood_pole");
            }

            if (string.Equals(canonicalName, "stone_floor_2x2", StringComparison.Ordinal))
            {
                return ZNetScene.instance.GetPrefab("stone_floor");
            }

            if (string.Equals(canonicalName, "blackmarble_floor", StringComparison.Ordinal))
            {
                return ZNetScene.instance.GetPrefab("blackmarble_floor_large") ?? ZNetScene.instance.GetPrefab("blackmarble_2x2x1");
            }

            return null;
        }

        private static string LoadEmbeddedBlueprintText(string basinName)
        {
            Assembly asm = typeof(FloodBasinManager).Assembly;
            string expectedName = EmbeddedResourcePrefix + basinName + ".blueprint";
            using (Stream direct = asm.GetManifestResourceStream(expectedName))
            {
                if (direct != null)
                {
                    using (var reader = new StreamReader(direct))
                    {
                        return reader.ReadToEnd();
                    }
                }
            }

            string[] names = asm.GetManifestResourceNames();
            for (int i = 0; i < names.Length; i++)
            {
                if (string.Equals(names[i], expectedName, StringComparison.OrdinalIgnoreCase))
                {
                    using (Stream stream = asm.GetManifestResourceStream(names[i]))
                    {
                        if (stream != null)
                        {
                            using (var reader = new StreamReader(stream))
                            {
                                return reader.ReadToEnd();
                            }
                        }
                    }
                }
            }

            return string.Empty;
        }

        private static Quaternion NormalizeOrIdentity(float x, float y, float z, float w)
        {
            float lenSq = x * x + y * y + z * z + w * w;
            if (lenSq <= 0.00001f || float.IsNaN(lenSq) || float.IsInfinity(lenSq))
            {
                return Quaternion.identity;
            }

            float inv = 1f / Mathf.Sqrt(lenSq);
            return new Quaternion(x * inv, y * inv, z * inv, w * inv);
        }

        public static void TickBuildBayClutterSweep()
        {
            if (!IsSkyBasinActive || !IsCoastalOceanMode)
            {
                return;
            }

            float now = Time.unscaledTime;
            if (now < _nextBuildBayClutterSweepTime)
            {
                return;
            }

            _nextBuildBayClutterSweepTime = now + BuildBayClutterSweepIntervalSec;
            SweepBuildBayClutterNow();
        }

        public static void RestoreHiddenBuildBayClutter()
        {
            for (int i = 0; i < HiddenBuildBayClutter.Count; i++)
            {
                GameObject go = HiddenBuildBayClutter[i];
                if (go != null)
                {
                    go.SetActive(true);
                }
            }

            HiddenBuildBayClutter.Clear();
            HiddenBuildBayClutterIds.Clear();
            _nextBuildBayClutterSweepTime = 0f;
        }

        private static void SweepBuildBayClutterNow()
        {
            if (!IsSkyBasinActive || !IsCoastalOceanMode)
            {
                return;
            }

            Vector3 origin = ActiveBasinOrigin;
            HideBuildBayClutterComponents<TreeBase>(origin);
            HideBuildBayClutterComponents<TreeLog>(origin);
            HideBuildBayClutterComponents<MineRock>(origin);
            HideBuildBayClutterComponents<MineRock5>(origin);
        }

        private static void HideBuildBayClutterComponents<T>(Vector3 origin) where T : Component
        {
            T[] items = UnityEngine.Object.FindObjectsByType<T>(FindObjectsSortMode.None);
            if (items == null || items.Length == 0)
            {
                return;
            }

            float minY = origin.y - 12f;
            float maxY = origin.y + 45f;

            for (int i = 0; i < items.Length; i++)
            {
                T comp = items[i];
                if (comp == null)
                {
                    continue;
                }

                GameObject go = comp.gameObject;
                if (go == null || !go.activeSelf)
                {
                    continue;
                }

                Vector3 pos = go.transform.position;
                if (pos.y < minY || pos.y > maxY)
                {
                    continue;
                }

                if (!CoastalHarborMath.IsInsideAnyBuildBayClutterBounds(origin.x, origin.z, pos.x, pos.z))
                {
                    continue;
                }

                if (IsTaggedFloodObject(go))
                {
                    continue;
                }

                if (HiddenBuildBayClutterIds.Add(go.GetInstanceID()))
                {
                    go.SetActive(false);
                    HiddenBuildBayClutter.Add(go);
                }
            }
        }

        private static bool IsTaggedFloodObject(GameObject go)
        {
            if (go == null)
            {
                return false;
            }

            ZNetView nview = go.GetComponentInParent<ZNetView>();
            if (nview == null || !nview.IsValid())
            {
                return false;
            }

            ZDO zdo = nview.GetZDO();
            if (zdo == null || !zdo.IsValid())
            {
                return false;
            }

            return IsFloodProtectedZdo(zdo) || zdo.GetBool(FloodZdoKeys.ArmadaEnemyTag, false);
        }

        internal static void DestroyZdoAndDetachInstance(ZDO zdo, long sessionId)
        {
            if (zdo == null || !zdo.IsValid() || ZDOMan.instance == null)
            {
                return;
            }

            if (!zdo.IsOwner())
            {
                zdo.SetOwner(sessionId);
            }

            ZNetScene netScene = ZNetScene.instance;
            if (netScene != null && netScene.m_instances != null &&
                netScene.m_instances.TryGetValue(zdo, out ZNetView nv))
            {
                netScene.m_instances.Remove(zdo);
                if (nv != null)
                {
                    UnityEngine.Object.Destroy(nv.gameObject);
                }
            }

            ZDOMan.instance.DestroyZDO(zdo);
        }

        private static int DestroyZdosWithOwnershipClaim(List<ZDO> zdos)
        {
            if (zdos == null || zdos.Count == 0 || ZDOMan.instance == null)
            {
                return 0;
            }

            long sessionId = ZDOMan.GetSessionID();
            int count = 0;

            for (int i = 0; i < zdos.Count; i++)
            {
                ZDO zdo = zdos[i];
                if (zdo == null || !zdo.IsValid())
                {
                    continue;
                }

                DestroyZdoAndDetachInstance(zdo, sessionId);
                count++;
            }

            return count;
        }

        private static HashSet<ZDOID> CollectProtectedPlayerZdos()
        {
            var protectedIds = new HashSet<ZDOID>();

            List<Player> players = Player.GetAllPlayers();
            if (players != null)
            {
                for (int i = 0; i < players.Count; i++)
                {
                    Player p = players[i];
                    if (p != null)
                    {
                        ZDOID id = p.GetZDOID();
                        if (!id.IsNone())
                        {
                            protectedIds.Add(id);
                        }
                    }
                }
            }

            if (ZNet.instance != null)
            {
                List<ZNetPeer> peers = ZNet.instance.GetPeers();
                if (peers != null)
                {
                    for (int i = 0; i < peers.Count; i++)
                    {
                        ZNetPeer peer = peers[i];
                        if (peer != null && !peer.m_characterID.IsNone())
                        {
                            protectedIds.Add(peer.m_characterID);
                        }
                    }
                }
            }

            return protectedIds;
        }

        private static bool IsFloodProtectedZdo(ZDO zdo)
        {
            return zdo.GetBool(FloodZdoKeys.RoundPiece, false) ||
                   zdo.GetBool(FloodZdoKeys.BasinStatic, false) ||
                   zdo.GetBool(FloodZdoKeys.DockScaffold, false) ||
                   zdo.GetBool(FloodZdoKeys.RaftPiece, false) ||
                   zdo.GetBool(FloodZdoKeys.BasaltPad, false) ||
                   zdo.GetBool(FloodZdoKeys.ShipCatapult, false) ||
                   zdo.GetBool(FloodZdoKeys.PowderKeg, false) ||
                   zdo.GetBool(FloodZdoKeys.Leviathan, false) ||
                   zdo.GetBool(FloodZdoKeys.FlotsamCrate, false) ||
                   zdo.GetBool(FloodZdoKeys.OvertimeGjall, false) ||
                   zdo.GetBool(FloodZdoKeys.YardarmGrapple, false) ||
                   zdo.GetInt(FloodZdoKeys.ShipTeam, 0) != 0;
        }

        [HarmonyPatch(typeof(ZNetScene), nameof(ZNetScene.RemoveObjects), new[] { typeof(List<ZDO>), typeof(List<ZDO>) })]
        private static class FloodArenaZNetScenePinPatch
        {
            private const float ArenaProtectRadiusSq = 220f * 220f;
            private static readonly List<ZDO> StaleNullInstanceKeys = new List<ZDO>(32);

            [HarmonyPrefix]
            private static void Prefix(ZNetScene __instance, List<ZDO> currentNearObjects, List<ZDO> currentDistantObjects)
            {
                if (__instance == null || __instance.m_instances == null)
                {
                    return;
                }

                // Defensively purge any kv.Value == null entries before ZNetScene.RemoveObjects iterates m_instances.
                StaleNullInstanceKeys.Clear();
                foreach (KeyValuePair<ZDO, ZNetView> kvp in __instance.m_instances)
                {
                    if (kvp.Value == null && kvp.Key != null)
                    {
                        StaleNullInstanceKeys.Add(kvp.Key);
                    }
                }

                for (int i = 0; i < StaleNullInstanceKeys.Count; i++)
                {
                    __instance.m_instances.Remove(StaleNullInstanceKeys[i]);
                }

                StaleNullInstanceKeys.Clear();

                if (!FloodStateMachine.IsMatchActive ||
                    ZNet.instance == null ||
                    !ZNet.instance.IsServer())
                {
                    return;
                }

                Vector3 activeCenter = FloodStateMachine.GetActiveArenaCenter();
                bool hasCenter = activeCenter.sqrMagnitude > 1f;
                byte earmark = (byte)(Time.frameCount & 255);

                foreach (KeyValuePair<ZDO, ZNetView> kvp in __instance.m_instances)
                {
                    ZDO zdo = kvp.Key;
                    if (zdo == null || !zdo.IsValid())
                    {
                        continue;
                    }

                    bool isProtected = IsFloodProtectedZdo(zdo);
                    if (!isProtected && hasCenter)
                    {
                        Vector3 pos = zdo.GetPosition();
                        float dx = pos.x - activeCenter.x;
                        float dz = pos.z - activeCenter.z;
                        if ((dx * dx) + (dz * dz) <= ArenaProtectRadiusSq)
                        {
                            isProtected = true;
                        }
                    }

                    if (isProtected)
                    {
                        zdo.TempRemoveEarmark = earmark;
                    }
                }
            }
        }

        [HarmonyPatch(typeof(EnvMan), nameof(EnvMan.GetCurrentEnvironment))]
        private static class EnvManGetCurrentEnvironmentPatch
        {
            private static EnvMan _cachedEnvMan;
            private static EnvSetup _cachedClearEnv;

            private static void Postfix(EnvMan __instance, ref EnvSetup __result)
            {
                if (!IsSkyBasinActive || __instance == null)
                {
                    return;
                }

                Player local = Player.m_localPlayer;
                if (local == null || local.transform.position.y < SkyBasinMinAltitudeY)
                {
                    return;
                }

                if (_cachedEnvMan != __instance || _cachedClearEnv == null)
                {
                    _cachedEnvMan = __instance;
                    _cachedClearEnv = __instance.GetEnv("Clear");
                }

                if (_cachedClearEnv != null)
                {
                    __result = _cachedClearEnv;
                }
            }
        }
    }
}
