using UnityEngine;
using ValheimFlood.Core;

namespace ValheimFlood.Arena
{
    /// <summary>
    /// Scans the NW coexistence quadrant via WorldGenerator.GetHeight to locate a verified
    /// 220m-radius deep-ocean pocket for Drakkar Ship Wars, caches the result per world seed,
    /// and manages deterministic EnvMan sailing wind locking/restoration.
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
        private const float DeepOceanMaxHeight = FloodConstants.OceanDeepHeightThreshold;
        private const float OceanSurfaceY = FloodConstants.SeaLevelY;
        private const int AzimuthSamplesPerRing = 16;

        private static readonly float[] ClearanceRingRadii =
        {
            40f,
            80f,
            120f,
            160f,
            200f,
            FloodConstants.OceanClearanceRadius
        };

        private static readonly float[] CosTable = BuildCosTable();
        private static readonly float[] SinTable = BuildSinTable();

        private static bool _hasCachedCenter;
        private static int _cachedWorldSeed;
        private static Vector3 _cachedOceanCenter;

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

            if (TryScanWindow(wg, PrimaryMinX, PrimaryMaxX, PrimaryMinZ, PrimaryMaxZ, out oceanCenter) ||
                TryScanWindow(wg, FallbackMinX, FallbackMaxX, FallbackMinZ, FallbackMaxZ, out oceanCenter))
            {
                _cachedWorldSeed = seed;
                _cachedOceanCenter = oceanCenter;
                _hasCachedCenter = true;
                Jotunn.Logger.LogInfo(
                    $"[OceanLocatorService] Located verified 220m deep-ocean arena at {oceanCenter} (seed {seed}).");
                return true;
            }

            oceanCenter = Vector3.zero;
            Jotunn.Logger.LogWarning("[OceanLocatorService] Failed to locate a 220m deep-ocean pocket in NW quadrant.");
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
                    float px = cx + CosTable[a] * radius;
                    float pz = cz + SinTable[a] * radius;
                    if (wg.GetHeight(px, pz) >= DeepOceanMaxHeight)
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        private static float[] BuildCosTable()
        {
            var table = new float[AzimuthSamplesPerRing];
            float step = Mathf.PI * 2f / AzimuthSamplesPerRing;
            for (int i = 0; i < AzimuthSamplesPerRing; i++)
            {
                table[i] = Mathf.Cos(i * step);
            }

            return table;
        }

        private static float[] BuildSinTable()
        {
            var table = new float[AzimuthSamplesPerRing];
            float step = Mathf.PI * 2f / AzimuthSamplesPerRing;
            for (int i = 0; i < AzimuthSamplesPerRing; i++)
            {
                table[i] = Mathf.Sin(i * step);
            }

            return table;
        }
    }
}
