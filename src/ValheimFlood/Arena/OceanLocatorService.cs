using System;
using System.Collections.Generic;
using UnityEngine;
using ValheimFlood.Core;

namespace ValheimFlood.Arena
{
    /// <summary>
    /// Scans Valheim's procedural world via WorldGenerator.GetHeight + GetBiome to locate:
    /// 1. Real Y = 30m Coastal Harbors &amp; Lagoons in Flood's NW quadrant for Raft Survival.
    /// 2. OpenWorldCoast pockets within 0..160m of the host player's beach/dock (/flood here).
    /// 3. Scenic coastal fjords / archipelago sounds (with 125m navigable deep water framed by
    ///    dramatic islands/cliffs at 160m-320m) for DrakkarWars &amp; RagnarokArmada, with clean
    ///    fallback to 220m open deep ocean.
    /// Also manages deterministic EnvMan sailing wind locking/restoration.
    /// </summary>
    public static class OceanLocatorService
    {
        private const float PrimaryMinX = FloodConstants.OceanScanMinX;
        private const float PrimaryMaxX = FloodConstants.OceanScanMaxX;
        private const float PrimaryMinZ = FloodConstants.OceanScanMinZ;
        private const float PrimaryMaxZ = FloodConstants.OceanScanMaxZ;

        private const float FallbackMinX = -6500f;
        private const float FallbackMaxX = -2200f;
        private const float FallbackMinZ = 2200f;
        private const float FallbackMaxZ = 6500f;

        private const float CoarseGridStepMeters = 128f;
        private const float HarborGridStepMeters = 80f;
        private const float OpenWorldCoastGridStepMeters = 16f;
        private const float DeepOceanMaxHeight = FloodConstants.OceanDeepHeightThreshold;
        private const float OceanSurfaceY = FloodConstants.SeaLevelY;
        private const int AzimuthSamplesPerRing = 16;
        private const int HarborShorelineSectors = 12;

        private static readonly float[] ClearanceRingRadii =
        {
            40f,
            80f,
            120f,
            160f,
            200f,
            FloodConstants.OceanClearanceRadius
        };

        private static readonly float[] ScenicFjordInnerRadii =
        {
            35f,
            70f,
            100f,
            CoastalHarborMath.ScenicFjordNavigableRadius
        };

        private static readonly float[] ScenicFjordOuterRadii =
        {
            170f,
            220f,
            270f,
            315f
        };

        private static readonly float[] HarborShorelineSampleRadii =
        {
            50f,
            75f,
            100f,
            125f
        };

        private static readonly Vector2[] HarborBayOffsetsXZ =
        {
            new Vector2(-22f, -22f),
            new Vector2(22f, -22f),
            new Vector2(-22f, 22f),
            new Vector2(22f, 22f)
        };

        private static readonly float[] CosTable16 = BuildCosTable(AzimuthSamplesPerRing);
        private static readonly float[] SinTable16 = BuildSinTable(AzimuthSamplesPerRing);
        private static readonly float[] CosTable12 = BuildCosTable(HarborShorelineSectors);
        private static readonly float[] SinTable12 = BuildSinTable(HarborShorelineSectors);

        private static bool _hasCachedCenter;
        private static int _cachedWorldSeed;
        private static Vector3 _cachedOceanCenter;

        private static int _cachedHarborWorldSeed;
        private static readonly Dictionary<string, Vector3> CachedHarborOrigins =
            new Dictionary<string, Vector3>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Scans Flood's NW quadrant (X in [-5800, -2200], Z in [2200, 5800]) for a real coastal bay /
        /// island cove where all 4 build-bay centers (±22, ±22) sit over real water (&lt; 28.8m) and
        /// shoreline beaches/forested hills (&gt;= 31.5m) frame the cove within 45m-130m across &gt;= 3
        /// azimuth directions with biome preference matching the requested basin.
        /// Returns Y = SeaLevelY - 4.5f (25.5f).
        /// </summary>
        public static bool TryLocateCoastalHarborBasin(string basinName, out Vector3 harborOrigin)
        {
            WorldGenerator wg = WorldGenerator.instance;
            if (wg == null)
            {
                harborOrigin = Vector3.zero;
                return false;
            }

            string cacheKey = string.IsNullOrWhiteSpace(basinName) ? "MeadhallBasin" : basinName.Trim();
            int seed = wg.GetSeed();
            if (_cachedHarborWorldSeed != seed)
            {
                CachedHarborOrigins.Clear();
                _cachedHarborWorldSeed = seed;
            }

            if (CachedHarborOrigins.TryGetValue(cacheKey, out Vector3 cached))
            {
                harborOrigin = cached;
                return true;
            }

            string locationTier = "3x3-clear";
            float usedWaterMax = CoastalHarborMath.HarborBayWaterMaxHeight;
            bool located = TryScanCoastalHarborGrid(
                wg,
                cacheKey,
                CoastalHarborMath.HarborBayWaterMaxHeight,
                HasAnyZoneLocationIn3x3Grid,
                out Vector3 bestOrigin,
                out bool bestIsPrimaryCove,
                out int bestLandSectors,
                out int bestBiomeMatches);

            if (!located)
            {
                locationTier = "1x1-clear";
                located = TryScanCoastalHarborGrid(
                    wg,
                    cacheKey,
                    CoastalHarborMath.HarborBayWaterMaxHeight,
                    HasZoneLocationAtCenter,
                    out bestOrigin,
                    out bestIsPrimaryCove,
                    out bestLandSectors,
                    out bestBiomeMatches);
            }

            if (!located)
            {
                locationTier = "unfiltered";
                located = TryScanCoastalHarborGrid(
                    wg,
                    cacheKey,
                    CoastalHarborMath.HarborBayWaterMaxHeight,
                    locationBlocked: null,
                    out bestOrigin,
                    out bestIsPrimaryCove,
                    out bestLandSectors,
                    out bestBiomeMatches);
            }

            // Fallback depth tier (27.0m) ONLY if no deep 25.2m harbor exists in this seed
            if (!located)
            {
                locationTier = "fallback-27m-3x3";
                usedWaterMax = CoastalHarborMath.HarborBayWaterFallbackMaxHeight;
                located = TryScanCoastalHarborGrid(
                    wg,
                    cacheKey,
                    CoastalHarborMath.HarborBayWaterFallbackMaxHeight,
                    HasAnyZoneLocationIn3x3Grid,
                    out bestOrigin,
                    out bestIsPrimaryCove,
                    out bestLandSectors,
                    out bestBiomeMatches);
            }

            if (!located)
            {
                locationTier = "fallback-27m-unfiltered";
                usedWaterMax = CoastalHarborMath.HarborBayWaterFallbackMaxHeight;
                located = TryScanCoastalHarborGrid(
                    wg,
                    cacheKey,
                    CoastalHarborMath.HarborBayWaterFallbackMaxHeight,
                    locationBlocked: null,
                    out bestOrigin,
                    out bestIsPrimaryCove,
                    out bestLandSectors,
                    out bestBiomeMatches);
            }

            if (!located)
            {
                harborOrigin = Vector3.zero;
                Jotunn.Logger.LogWarning($"[OceanLocatorService] Failed to locate coastal harbor cove in NW quadrant for '{cacheKey}'.");
                return false;
            }

            CachedHarborOrigins[cacheKey] = bestOrigin;
            harborOrigin = bestOrigin;
            Jotunn.Logger.LogInfo(
                $"[OceanLocatorService] Located coastal harbor for '{cacheKey}' at {harborOrigin} " +
                $"(tier={locationTier}, maxBayH={usedWaterMax:F1}m, cove={bestIsPrimaryCove}, landSectors={bestLandSectors}/{HarborShorelineSectors}, biomeMatches={bestBiomeMatches}, seed={seed}).");
            return true;
        }

        private static bool TryScanCoastalHarborGrid(
            WorldGenerator wg,
            string cacheKey,
            float maxBayWaterHeight,
            Func<float, float, bool> locationBlocked,
            out Vector3 bestOrigin,
            out bool bestIsPrimaryCove,
            out int bestLandSectors,
            out int bestBiomeMatches)
        {
            float bestScore = float.NegativeInfinity;
            bestOrigin = Vector3.zero;
            bestIsPrimaryCove = false;
            bestLandSectors = 0;
            bestBiomeMatches = 0;

            var bayHeights = new float[4];
            var sectorMaxHeights = new float[HarborShorelineSectors];
            var sectorBiomes = new CoastalBiomeKind[HarborShorelineSectors];

            for (float cx = CoastalHarborMath.HarborScanMinX; cx <= CoastalHarborMath.HarborScanMaxX; cx += HarborGridStepMeters)
            {
                for (float cz = CoastalHarborMath.HarborScanMinZ; cz <= CoastalHarborMath.HarborScanMaxZ; cz += HarborGridStepMeters)
                {
                    float centerH = wg.GetHeight(cx, cz);
                    if (centerH >= maxBayWaterHeight)
                    {
                        continue;
                    }

                    bool baysClear = true;
                    float ringCap = Mathf.Max(maxBayWaterHeight, CoastalHarborMath.HarborBayWaterFallbackMaxHeight);
                    const float hullRing = CoastalHarborMath.DeepBayHullCheckRadiusMeters;
                    for (int b = 0; b < 4; b++)
                    {
                        float bx = cx + HarborBayOffsetsXZ[b].x;
                        float bz = cz + HarborBayOffsetsXZ[b].y;
                        float bh = wg.GetHeight(bx, bz);
                        if (bh >= maxBayWaterHeight ||
                            wg.GetHeight(bx + hullRing, bz) >= ringCap ||
                            wg.GetHeight(bx - hullRing, bz) >= ringCap ||
                            wg.GetHeight(bx, bz + hullRing) >= ringCap ||
                            wg.GetHeight(bx, bz - hullRing) >= ringCap)
                        {
                            baysClear = false;
                            break;
                        }

                        bayHeights[b] = bh;
                    }

                    if (!baysClear)
                    {
                        continue;
                    }

                    if (locationBlocked != null && locationBlocked(cx, cz))
                    {
                        continue;
                    }

                    SampleHarborShorelineRing(wg, cx, cz, sectorMaxHeights, sectorBiomes, includeBiomes: true);
                    float score = CoastalHarborMath.EvaluateCoastalHarborCandidate(
                        centerH,
                        bayHeights,
                        sectorMaxHeights,
                        sectorBiomes,
                        cacheKey,
                        maxBayWaterHeight,
                        out bool isPrimaryCove,
                        out int landSectors,
                        out int biomeMatches);

                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestOrigin = new Vector3(cx, CoastalHarborMath.CoastalBasinOriginY, cz);
                        bestIsPrimaryCove = isPrimaryCove;
                        bestLandSectors = landSectors;
                        bestBiomeMatches = biomeMatches;
                    }
                }
            }

            return !float.IsNegativeInfinity(bestScore);
        }

        /// <summary>
        /// Scans 0..160m around <paramref name="anchorPos"/> for a real Y = 30m water pocket where
        /// all 4 build bays (±22, ±22) fit over water right off the host's beach/dock.
        /// Falls back smoothly to <see cref="TryLocateCoastalHarborBasin"/> if the anchor is inland.
        /// </summary>
        public static bool TryLocateOpenWorldCoastNear(Vector3 anchorPos, out Vector3 harborOrigin)
        {
            WorldGenerator wg = WorldGenerator.instance;
            if (wg == null)
            {
                harborOrigin = Vector3.zero;
                return false;
            }

            if (TryScanOpenWorldCoastWithWaterCap(
                    wg,
                    anchorPos,
                    CoastalHarborMath.HarborBayWaterMaxHeight,
                    out harborOrigin,
                    out int primaryLandSectors))
            {
                Jotunn.Logger.LogInfo(
                    $"[OceanLocatorService] Located OpenWorldCoast deep harbor at {harborOrigin} " +
                    $"(dist={Vector2.Distance(new Vector2(anchorPos.x, anchorPos.z), new Vector2(harborOrigin.x, harborOrigin.z)):F1}m, landSectors={primaryLandSectors}).");
                return true;
            }

            if (TryScanOpenWorldCoastWithWaterCap(
                    wg,
                    anchorPos,
                    CoastalHarborMath.HarborBayWaterFallbackMaxHeight,
                    out harborOrigin,
                    out int fallbackLandSectors))
            {
                Jotunn.Logger.LogInfo(
                    $"[OceanLocatorService] Located OpenWorldCoast fallback-27m harbor at {harborOrigin} " +
                    $"(dist={Vector2.Distance(new Vector2(anchorPos.x, anchorPos.z), new Vector2(harborOrigin.x, harborOrigin.z)):F1}m, landSectors={fallbackLandSectors}).");
                return true;
            }

            Jotunn.Logger.LogInfo("[OceanLocatorService] Host position is inland — falling back to NW Coastal Harbor locator.");
            return TryLocateCoastalHarborBasin("MeadhallBasin", out harborOrigin);
        }

        private static bool TryScanOpenWorldCoastWithWaterCap(
            WorldGenerator wg,
            Vector3 anchorPos,
            float maxBayWaterHeight,
            out Vector3 harborOrigin,
            out int bestLandSectors)
        {
            float maxR = CoastalHarborMath.OpenWorldCoastMaxRadius;
            float maxRSq = maxR * maxR;
            float bestScore = float.NegativeInfinity;
            Vector3 bestOrigin = Vector3.zero;
            bestLandSectors = 0;

            var bayHeights = new float[4];
            var sectorMaxHeights = new float[HarborShorelineSectors];
            var unusedBiomes = new CoastalBiomeKind[HarborShorelineSectors];

            for (float dx = -maxR; dx <= maxR; dx += OpenWorldCoastGridStepMeters)
            {
                for (float dz = -maxR; dz <= maxR; dz += OpenWorldCoastGridStepMeters)
                {
                    float distSq = (dx * dx) + (dz * dz);
                    if (distSq > maxRSq)
                    {
                        continue;
                    }

                    float cx = anchorPos.x + dx;
                    float cz = anchorPos.z + dz;
                    float centerH = wg.GetHeight(cx, cz);
                    if (centerH >= maxBayWaterHeight)
                    {
                        continue;
                    }

                    bool baysClear = true;
                    float ringCap = Mathf.Max(maxBayWaterHeight, CoastalHarborMath.HarborBayWaterFallbackMaxHeight);
                    const float hullRing = CoastalHarborMath.DeepBayHullCheckRadiusMeters;
                    for (int b = 0; b < 4; b++)
                    {
                        float bx = cx + HarborBayOffsetsXZ[b].x;
                        float bz = cz + HarborBayOffsetsXZ[b].y;
                        float bh = wg.GetHeight(bx, bz);
                        if (bh >= maxBayWaterHeight ||
                            wg.GetHeight(bx + hullRing, bz) >= ringCap ||
                            wg.GetHeight(bx - hullRing, bz) >= ringCap ||
                            wg.GetHeight(bx, bz + hullRing) >= ringCap ||
                            wg.GetHeight(bx, bz - hullRing) >= ringCap)
                        {
                            baysClear = false;
                            break;
                        }

                        bayHeights[b] = bh;
                    }

                    if (!baysClear)
                    {
                        continue;
                    }

                    SampleHarborShorelineRing(wg, cx, cz, sectorMaxHeights, unusedBiomes, includeBiomes: false);
                    float dist = Mathf.Sqrt(distSq);
                    float score = CoastalHarborMath.EvaluateOpenWorldCoastCandidate(
                        dist,
                        centerH,
                        bayHeights,
                        sectorMaxHeights,
                        maxBayWaterHeight,
                        out int landSectors);

                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestOrigin = new Vector3(cx, CoastalHarborMath.CoastalBasinOriginY, cz);
                        bestLandSectors = landSectors;
                    }
                }
            }

            if (!float.IsNegativeInfinity(bestScore))
            {
                harborOrigin = bestOrigin;
                return true;
            }

            harborOrigin = Vector3.zero;
            return false;
        }

        /// <summary>
        /// Resolves a real dry-land coastal bluff overlooking a CoastalOcean / OpenWorldCoast harbor
        /// (scanning 24 azimuths at 48m, 62m, and 78m for 31.4m &lt;= groundY &lt;= 44.0m) with rotation
        /// facing back toward the water basin. Returns false for SkyBasinFallback or deep open ocean.
        /// </summary>
        public static bool TryResolveShorelineSpectatorPerch(
            Vector3 basinOrigin,
            out Vector3 perchPos,
            out Quaternion lookRot)
        {
            perchPos = Vector3.zero;
            lookRot = Quaternion.identity;

            WorldGenerator wg = WorldGenerator.instance;
            if (wg == null || basinOrigin.y >= CoastalHarborMath.SkyBasinAltitudeThresholdY)
            {
                return false;
            }

            if (!CoastalHarborMath.TrySelectShorelineOverlookPoint(
                    basinOrigin.x,
                    basinOrigin.z,
                    wg.GetHeight,
                    out float ox,
                    out float oy,
                    out float oz,
                    out float lookYawDeg))
            {
                return false;
            }

            float resolvedY = oy;
            if (ZoneSystem.instance != null &&
                ZoneSystem.instance.GetGroundHeight(new Vector3(ox, oy, oz), out float loadedGroundY) &&
                !float.IsNaN(loadedGroundY) &&
                !float.IsInfinity(loadedGroundY) &&
                loadedGroundY >= CoastalHarborMath.ShorelineOverlookMinGroundY &&
                loadedGroundY <= CoastalHarborMath.ShorelineOverlookMaxGroundY)
            {
                resolvedY = loadedGroundY;
            }

            perchPos = new Vector3(ox, resolvedY, oz);
            Vector3 toBasin = new Vector3(basinOrigin.x - ox, 0f, basinOrigin.z - oz);
            lookRot = toBasin.sqrMagnitude > 0.001f
                ? Quaternion.LookRotation(toBasin.normalized, Vector3.up)
                : Quaternion.Euler(0f, lookYawDeg, 0f);
            return true;
        }

        /// <summary>
        /// Locates the naval battleground for DrakkarWars &amp; RagnarokArmada in the NW quadrant.
        /// Prefers a scenic coastal fjord / archipelago sound (125m deep navigable center &lt; 15m framed
        /// by islands/cliffs &gt;= 33m across &gt;= 3 azimuth sectors at 160m-320m), falling back to a
        /// 220m open deep-ocean pocket only if the seed has no coastal sound in the NW window.
        /// </summary>
        public static bool TryLocateDeepOceanArena(out Vector3 oceanCenter)
        {
            WorldGenerator wg = WorldGenerator.instance;
            if (wg == null)
            {
                oceanCenter = Vector3.zero;
                return false;
            }

            int seed = wg.GetSeed();
            if (_hasCachedCenter && _cachedWorldSeed == seed)
            {
                oceanCenter = _cachedOceanCenter;
                return true;
            }

            if (TryScanScenicFjordWindow(wg, PrimaryMinX, PrimaryMaxX, PrimaryMinZ, PrimaryMaxZ, out oceanCenter, out int landSectors) ||
                TryScanScenicFjordWindow(wg, FallbackMinX, FallbackMaxX, FallbackMinZ, FallbackMaxZ, out oceanCenter, out landSectors))
            {
                _cachedWorldSeed = seed;
                _cachedOceanCenter = oceanCenter;
                _hasCachedCenter = true;
                Jotunn.Logger.LogInfo(
                    $"[OceanLocatorService] Located scenic coastal fjord / archipelago arena at {oceanCenter} " +
                    $"(125m deep center, {landSectors}/{HarborShorelineSectors} scenic cliff sectors, seed {seed}).");
                return true;
            }

            if (TryScanWindow(wg, PrimaryMinX, PrimaryMaxX, PrimaryMinZ, PrimaryMaxZ, out oceanCenter) ||
                TryScanWindow(wg, FallbackMinX, FallbackMaxX, FallbackMinZ, FallbackMaxZ, out oceanCenter))
            {
                _cachedWorldSeed = seed;
                _cachedOceanCenter = oceanCenter;
                _hasCachedCenter = true;
                Jotunn.Logger.LogInfo(
                    $"[OceanLocatorService] Located fallback 220m open deep-ocean arena at {oceanCenter} (seed {seed}).");
                return true;
            }

            oceanCenter = Vector3.zero;
            Jotunn.Logger.LogWarning("[OceanLocatorService] Failed to locate a navigable naval arena in NW quadrant.");
            return false;
        }

        public static void ApplyDeterministicWind(float angleDeg = 90f, float intensity = 0.65f)
        {
            EnvMan.instance?.SetDebugWind(angleDeg, intensity);
        }

        public static void RestoreVanillaWind()
        {
            EnvMan.instance?.ResetDebugWind();
        }

        public static void ClearCache()
        {
            _hasCachedCenter = false;
            _cachedWorldSeed = 0;
            _cachedOceanCenter = Vector3.zero;
            _cachedHarborWorldSeed = 0;
            CachedHarborOrigins.Clear();
        }

        private static bool HasZoneLocationAtCenter(float cx, float cz)
        {
            ZoneSystem zs = ZoneSystem.instance;
            if (zs == null)
            {
                return false;
            }

            Vector2s centerZone = ZoneSystem.GetZone(new Vector3(cx, 0f, cz));
            return zs.ZoneHasLocation(centerZone);
        }

        private static bool HasAnyZoneLocationIn3x3Grid(float cx, float cz)
        {
            ZoneSystem zs = ZoneSystem.instance;
            if (zs == null)
            {
                return false;
            }

            Vector2s centerZone = ZoneSystem.GetZone(new Vector3(cx, 0f, cz));
            for (int dx = -1; dx <= 1; dx++)
            {
                for (int dz = -1; dz <= 1; dz++)
                {
                    Vector2s zone = new Vector2s((short)(centerZone.x + dx), (short)(centerZone.y + dz));
                    if (zs.ZoneHasLocation(zone))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool TryScanScenicFjordWindow(
            WorldGenerator wg,
            float minX,
            float maxX,
            float minZ,
            float maxZ,
            out Vector3 foundCenter,
            out int foundLandSectors)
        {
            float bestScore = float.NegativeInfinity;
            Vector3 bestPos = Vector3.zero;
            int bestLandSectors = 0;

            var outerSectorMaxHeights = new float[HarborShorelineSectors];
            var outerSectorBiomes = new CoastalBiomeKind[HarborShorelineSectors];

            for (float cx = minX; cx <= maxX; cx += CoarseGridStepMeters)
            {
                for (float cz = minZ; cz <= maxZ; cz += CoarseGridStepMeters)
                {
                    if (!TryComputeMaxInnerNavigableHeight(wg, cx, cz, out float maxInnerHeight))
                    {
                        continue;
                    }

                    SampleScenicFjordOuterRing(wg, cx, cz, outerSectorMaxHeights, outerSectorBiomes);
                    float score = CoastalHarborMath.EvaluateScenicFjordCandidate(
                        maxInnerHeight,
                        outerSectorMaxHeights,
                        outerSectorBiomes,
                        out bool isScenicFjord,
                        out int landSectors);

                    if (isScenicFjord && score > bestScore)
                    {
                        bestScore = score;
                        bestPos = new Vector3(cx, OceanSurfaceY, cz);
                        bestLandSectors = landSectors;
                    }
                }
            }

            if (!float.IsNegativeInfinity(bestScore))
            {
                foundCenter = bestPos;
                foundLandSectors = bestLandSectors;
                return true;
            }

            foundCenter = Vector3.zero;
            foundLandSectors = 0;
            return false;
        }

        private static bool TryComputeMaxInnerNavigableHeight(
            WorldGenerator wg,
            float cx,
            float cz,
            out float maxInnerHeight)
        {
            float centerH = wg.GetHeight(cx, cz);
            if (centerH >= CoastalHarborMath.ScenicFjordInnerMaxHeight)
            {
                maxInnerHeight = centerH;
                return false;
            }

            maxInnerHeight = centerH;
            for (int r = 0; r < ScenicFjordInnerRadii.Length; r++)
            {
                float radius = ScenicFjordInnerRadii[r];
                for (int a = 0; a < AzimuthSamplesPerRing; a++)
                {
                    float px = cx + CosTable16[a] * radius;
                    float pz = cz + SinTable16[a] * radius;
                    float h = wg.GetHeight(px, pz);
                    if (h >= CoastalHarborMath.ScenicFjordInnerMaxHeight)
                    {
                        maxInnerHeight = h;
                        return false;
                    }

                    if (h > maxInnerHeight)
                    {
                        maxInnerHeight = h;
                    }
                }
            }

            return true;
        }

        private static void SampleHarborShorelineRing(
            WorldGenerator wg,
            float cx,
            float cz,
            float[] outSectorMaxHeights,
            CoastalBiomeKind[] outSectorBiomes,
            bool includeBiomes)
        {
            for (int s = 0; s < HarborShorelineSectors; s++)
            {
                float cos = CosTable12[s];
                float sin = SinTable12[s];
                float maxH = float.NegativeInfinity;
                float bestLandX = cx;
                float bestLandZ = cz;

                for (int r = 0; r < HarborShorelineSampleRadii.Length; r++)
                {
                    float radius = HarborShorelineSampleRadii[r];
                    float px = cx + cos * radius;
                    float pz = cz + sin * radius;
                    float h = wg.GetHeight(px, pz);
                    if (h > maxH)
                    {
                        maxH = h;
                        bestLandX = px;
                        bestLandZ = pz;
                    }
                }

                outSectorMaxHeights[s] = maxH;
                if (includeBiomes && maxH >= CoastalHarborMath.HarborShorelineMinHeight)
                {
                    outSectorBiomes[s] = MapValheimBiome(wg.GetBiome(new Vector3(bestLandX, 0f, bestLandZ)));
                }
                else
                {
                    outSectorBiomes[s] = CoastalBiomeKind.None;
                }
            }
        }

        private static void SampleScenicFjordOuterRing(
            WorldGenerator wg,
            float cx,
            float cz,
            float[] outSectorMaxHeights,
            CoastalBiomeKind[] outSectorBiomes)
        {
            for (int s = 0; s < HarborShorelineSectors; s++)
            {
                float cos = CosTable12[s];
                float sin = SinTable12[s];
                float maxH = float.NegativeInfinity;
                float bestLandX = cx;
                float bestLandZ = cz;

                for (int r = 0; r < ScenicFjordOuterRadii.Length; r++)
                {
                    float radius = ScenicFjordOuterRadii[r];
                    float px = cx + cos * radius;
                    float pz = cz + sin * radius;
                    float h = wg.GetHeight(px, pz);
                    if (h > maxH)
                    {
                        maxH = h;
                        bestLandX = px;
                        bestLandZ = pz;
                    }
                }

                outSectorMaxHeights[s] = maxH;
                outSectorBiomes[s] = maxH >= CoastalHarborMath.ScenicFjordLandMinHeight
                    ? MapValheimBiome(wg.GetBiome(new Vector3(bestLandX, 0f, bestLandZ)))
                    : CoastalBiomeKind.None;
            }
        }

        private static CoastalBiomeKind MapValheimBiome(Heightmap.Biome biome)
        {
            switch (biome)
            {
                case Heightmap.Biome.Meadows: return CoastalBiomeKind.Meadows;
                case Heightmap.Biome.Swamp: return CoastalBiomeKind.Swamp;
                case Heightmap.Biome.Mountain: return CoastalBiomeKind.Mountain;
                case Heightmap.Biome.BlackForest: return CoastalBiomeKind.BlackForest;
                case Heightmap.Biome.Plains: return CoastalBiomeKind.Plains;
                case Heightmap.Biome.AshLands: return CoastalBiomeKind.AshLands;
                case Heightmap.Biome.DeepNorth: return CoastalBiomeKind.DeepNorth;
                case Heightmap.Biome.Ocean: return CoastalBiomeKind.Ocean;
                case Heightmap.Biome.Mistlands: return CoastalBiomeKind.Mistlands;
                default: return CoastalBiomeKind.None;
            }
        }

        private static bool TryScanWindow(
            WorldGenerator wg,
            float minX,
            float maxX,
            float minZ,
            float maxZ,
            out Vector3 foundCenter)
        {
            for (float cx = minX; cx <= maxX; cx += CoarseGridStepMeters)
            {
                for (float cz = minZ; cz <= maxZ; cz += CoarseGridStepMeters)
                {
                    if (wg.GetHeight(cx, cz) >= DeepOceanMaxHeight)
                    {
                        continue;
                    }

                    if (HasClearDeepOceanRadius(wg, cx, cz))
                    {
                        foundCenter = new Vector3(cx, OceanSurfaceY, cz);
                        return true;
                    }
                }
            }

            foundCenter = Vector3.zero;
            return false;
        }

        private static bool HasClearDeepOceanRadius(WorldGenerator wg, float cx, float cz)
        {
            // 6 concentric rings x 16 azimuth samples = 96 ring points up to 220m radius
            for (int r = 0; r < ClearanceRingRadii.Length; r++)
            {
                float radius = ClearanceRingRadii[r];
                for (int a = 0; a < AzimuthSamplesPerRing; a++)
                {
                    float px = cx + CosTable16[a] * radius;
                    float pz = cz + SinTable16[a] * radius;
                    if (wg.GetHeight(px, pz) >= DeepOceanMaxHeight)
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        private static float[] BuildCosTable(int count)
        {
            var table = new float[count];
            float step = Mathf.PI * 2f / count;
            for (int i = 0; i < count; i++)
            {
                table[i] = Mathf.Cos(i * step);
            }

            return table;
        }

        private static float[] BuildSinTable(int count)
        {
            var table = new float[count];
            float step = Mathf.PI * 2f / count;
            for (int i = 0; i < count; i++)
            {
                table[i] = Mathf.Sin(i * step);
            }

            return table;
        }
    }
}
