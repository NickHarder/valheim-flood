using HarmonyLib;
using UnityEngine;
using ValheimFlood.Config;
using ValheimFlood.Core;

namespace ValheimFlood.Arena
{
    /// <summary>
    /// Unlocks Valheim 1.0 Recast NavMesh baking for the Y = 5600m ValheimFlood Sky Basin.
    /// Vanilla Pathfinding.GetTilePos centers tiles at Y = 2500m (baking [-500m, +5500m]),
    /// missing Y = 5600m by 100m. Shifting tile center Y to 3000m exclusively within +/-128m
    /// of the active Flood sky basin center while Flood owns the cross-mod mutex expands the
    /// bake window to [0m, +6000m] with zero impact on survival-world, Drakkar ocean, or
    /// sibling-mod quadrants.
    /// </summary>
    [HarmonyPatch(typeof(Pathfinding))]
    public static class SkyArenaPathfindingPatches
    {
        public const float SkyArenaTileCenterY = 3000f;
        public const float SkyArenaAltitudeFloorY = 5400f;
        public const float ActiveArenaHalfExtentXZ = 128f;

        public static Vector3 GetActiveArenaCenter()
        {
            if (FloodBasinManager.IsSkyBasinActive)
            {
                return FloodBasinManager.BasinOrigin;
            }

            if (FloodConfig.BasinCenterX != null &&
                FloodConfig.BasinFloorY != null &&
                FloodConfig.BasinCenterZ != null)
            {
                return new Vector3(
                    FloodConfig.BasinCenterX.Value,
                    FloodConfig.BasinFloorY.Value,
                    FloodConfig.BasinCenterZ.Value);
            }

            return new Vector3(
                FloodConstants.BasinCenterX,
                FloodConstants.BasinFloorY,
                FloodConstants.BasinCenterZ);
        }

        public static void PokeArenaNavMesh(Vector3 center)
        {
            Pathfinding pf = Pathfinding.instance;
            if (pf == null)
            {
                return;
            }

            pf.PokeArea(center, Pathfinding.AgentType.Humanoid);
            pf.PokeArea(center + new Vector3(24f, 0f, 24f), Pathfinding.AgentType.Humanoid);
            pf.PokeArea(center + new Vector3(-24f, 0f, 24f), Pathfinding.AgentType.Humanoid);
            pf.PokeArea(center + new Vector3(24f, 0f, -24f), Pathfinding.AgentType.Humanoid);
            pf.PokeArea(center + new Vector3(-24f, 0f, -24f), Pathfinding.AgentType.Humanoid);
        }

        private static bool IsSkyBasinNavUnlocked()
        {
            return FloodCrossModMutex.IsOwnedByFlood() && FloodBasinManager.IsSkyBasinActive;
        }

        [HarmonyPatch(nameof(Pathfinding.GetTilePos), new[] { typeof(Vector3Int) })]
        [HarmonyPostfix]
        private static void GetTilePos_Postfix(ref Vector3 __result)
        {
            if (!IsSkyBasinNavUnlocked())
            {
                return;
            }

            Vector3 origin = GetActiveArenaCenter();
            if (origin.y < SkyArenaAltitudeFloorY)
            {
                return;
            }

            if (Mathf.Abs(__result.x - origin.x) <= ActiveArenaHalfExtentXZ &&
                Mathf.Abs(__result.z - origin.z) <= ActiveArenaHalfExtentXZ)
            {
                __result.y = SkyArenaTileCenterY;
            }
        }

        [HarmonyPatch(nameof(Pathfinding.IsUnderTerrain), new[] { typeof(Vector3) })]
        [HarmonyPostfix]
#pragma warning disable Harmony003
        private static void IsUnderTerrain_Postfix([HarmonyArgument(0)] Vector3 p, ref bool __result)
        {
            if (!__result || !IsSkyBasinNavUnlocked() || p.y < SkyArenaAltitudeFloorY)
            {
                return;
            }

            Vector3 origin = GetActiveArenaCenter();
            if (Mathf.Abs(p.x - origin.x) <= ActiveArenaHalfExtentXZ &&
                Mathf.Abs(p.z - origin.z) <= ActiveArenaHalfExtentXZ)
            {
                __result = false;
            }
        }
#pragma warning restore Harmony003
    }
}
