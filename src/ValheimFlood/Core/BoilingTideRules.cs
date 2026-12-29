#nullable disable
using System;

namespace ValheimFlood.Core
{
    /// <summary>
    /// Pure-C# rules for the Ashlands Boiling Scald Tide twist:
    /// active on AshlandsCaldera or during Sudden Tide Overtime when enabled;
    /// black marble and stone fortification pieces are 100% immune while wooden/darkwood hulls scald at the waterline.
    /// </summary>
    public static class BoilingTideRules
    {
        public const float WaterlineMarginMeters = 1.2f;

        private static readonly string[] ImmunePrefabs =
        {
            "blackmarble_floor",
            "blackmarble_2x2x2",
            "stone_floor_2x2",
            "stone_wall_4x2",
            "stone_wall_2x1"
        };

        public static bool IsBoilingTideActive(
            bool twistEnabled,
            string activeBasinName,
            bool isSuddenTideOvertime)
        {
            if (!twistEnabled)
            {
                return false;
            }

            if (isSuddenTideOvertime)
            {
                return true;
            }

            string cleanBasin = string.IsNullOrWhiteSpace(activeBasinName)
                ? string.Empty
                : activeBasinName.Trim();

            return string.Equals(cleanBasin, "AshlandsCaldera", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsBoilingScaldImmune(string prefabName)
        {
            string clean = FloodCatalog.CleanPrefabName(prefabName);
            if (string.IsNullOrEmpty(clean))
            {
                return false;
            }

            for (int i = 0; i < ImmunePrefabs.Length; i++)
            {
                if (string.Equals(clean, ImmunePrefabs[i], StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        public static float ComputeWaterlineScaldDamage(
            string prefabName,
            float pieceY,
            float currentWaterY,
            float scaldDps,
            float dt)
        {
            if (scaldDps <= 0f || dt <= 0f ||
                float.IsNaN(scaldDps) || float.IsInfinity(scaldDps) ||
                float.IsNaN(dt) || float.IsInfinity(dt) ||
                float.IsNaN(pieceY) || float.IsNaN(currentWaterY))
            {
                return 0f;
            }

            if (IsBoilingScaldImmune(prefabName))
            {
                return 0f;
            }

            if (pieceY > currentWaterY + WaterlineMarginMeters)
            {
                return 0f;
            }

            return scaldDps * dt;
        }
    }
}
