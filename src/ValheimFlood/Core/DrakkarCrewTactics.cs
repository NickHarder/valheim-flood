#nullable disable
using System;

namespace ValheimFlood.Core
{
    /// <summary>
    /// Pure-C# tactical decision helpers for the 3-Role Drakkar AI Warship Crew:
    /// Role 1 = Helmsman (broadside orbit + boundary guard),
    /// Role 2 = Broadside Gunner (bearing arc + velocity-lead catapult fire),
    /// Role 3 = Bosun (below-deck repair vs boarder defense).
    /// </summary>
    public static class DrakkarCrewTactics
    {
        public const float BroadsideMinRangeMeters = 65f;
        public const float BroadsideMaxRangeMeters = 85f;
        public const float GunnerMaxRangeMeters = 120f;
        public const float GunnerHalfArcDegrees = 35f;
        public const float ArenaDriftGuardRatio = 0.85f;
        public const float BosunHullRepairThreshold = 0.65f;

        private const float CatapultProjectileSpeedMps = 38f;
        private const float MaxLeadTimeSec = 3.5f;
        private const float CosGunnerHalfArc = 0.81915204f; // cos(35 deg)

        public static (float steerInput, int sailStage) ComputeHelmsmanControl(
            float shipX,
            float shipZ,
            float shipForwardX,
            float shipForwardZ,
            float enemyX,
            float enemyZ,
            float oceanCenterX,
            float oceanCenterZ,
            float maxDriftRadius,
            int mastStages,
            float rudderHp)
        {
            Normalize2D(shipForwardX, shipForwardZ, 0f, 1f, out float fwdX, out float fwdZ);
            // Unity left-handed Y-up starboard normal: Cross(Up, Forward) = (fwdZ, -fwdX).
            float rightX = fwdZ;
            float rightZ = -fwdX;

            int maxSail = mastStages >= 2 ? 2 : (mastStages == 1 ? 1 : 0);

            if (!IsFinite(shipX) || !IsFinite(shipZ))
            {
                return (0f, Math.Min(maxSail, 1));
            }

            float safeRadius = IsFinite(maxDriftRadius) ? Math.Max(30f, maxDriftRadius) : 220f;
            float safeDriftLimit = safeRadius * ArenaDriftGuardRatio;
            float safeRudderHp = IsFinite(rudderHp) ? rudderHp : 0f;

            // Priority 1: Arena boundary inward turn-back if exceeding 85% of max drift radius.
            if (IsFinite(oceanCenterX) && IsFinite(oceanCenterZ))
            {
                float fromCenterX = shipX - oceanCenterX;
                float fromCenterZ = shipZ - oceanCenterZ;
                float centerDist = (float)Math.Sqrt((fromCenterX * fromCenterX) + (fromCenterZ * fromCenterZ));

                if (IsFinite(centerDist) && centerDist > safeDriftLimit && centerDist > 0.001f)
                {
                    float inwardX = -fromCenterX / centerDist;
                    float inwardZ = -fromCenterZ / centerDist;
                    float inwardSteer = ComputeSteerTowardHeading(fwdX, fwdZ, rightX, rightZ, inwardX, inwardZ);
                    float inwardAlign = (inwardX * fwdX) + (inwardZ * fwdZ);
                    int inwardSail = Math.Min(maxSail, inwardAlign > 0.35f ? 2 : 1);
                    return (inwardSteer, inwardSail);
                }
            }

            if (!IsFinite(enemyX) || !IsFinite(enemyZ))
            {
                return (0f, Math.Min(maxSail, 1));
            }

            // Priority 2: Maintain 65-85m broadside orbit around enemy ship.
            float toEnemyX = enemyX - shipX;
            float toEnemyZ = enemyZ - shipZ;
            float enemyDist = (float)Math.Sqrt((toEnemyX * toEnemyX) + (toEnemyZ * toEnemyZ));

            if (!IsFinite(enemyDist) || enemyDist < 0.01f)
            {
                return (0f, Math.Min(maxSail, 1));
            }

            float ux = toEnemyX / enemyDist;
            float uz = toEnemyZ / enemyDist;

            // Two perpendicular broadside orbit tangents: CW (-uz, ux) and CCW (uz, -ux).
            float cwX = -uz;
            float cwZ = ux;
            float ccwX = uz;
            float ccwZ = -ux;

            float cwAlign = (cwX * fwdX) + (cwZ * fwdZ);
            float ccwAlign = (ccwX * fwdX) + (ccwZ * fwdZ);

            float tanX = cwAlign >= ccwAlign ? cwX : ccwX;
            float tanZ = cwAlign >= ccwAlign ? cwZ : ccwZ;

            // Radial blend to pull into 65-85m band without overshooting.
            float radialWeight = 0f;
            if (enemyDist > BroadsideMaxRangeMeters)
            {
                float excess = enemyDist - BroadsideMaxRangeMeters;
                radialWeight = ClampFloat(0.25f + (excess / 45f), 0.25f, 0.85f, 0.25f);
            }
            else if (enemyDist < BroadsideMinRangeMeters)
            {
                float deficit = BroadsideMinRangeMeters - enemyDist;
                radialWeight = -ClampFloat(0.25f + (deficit / 35f), 0.25f, 0.80f, 0.25f);
            }

            float desRawX = tanX + (ux * radialWeight);
            float desRawZ = tanZ + (uz * radialWeight);
            Normalize2D(desRawX, desRawZ, tanX, tanZ, out float desX, out float desZ);

            float steer = ComputeSteerTowardHeading(fwdX, fwdZ, rightX, rightZ, desX, desZ);

            int desiredSail;
            if (enemyDist > BroadsideMaxRangeMeters + 15f)
            {
                desiredSail = 2;
            }
            else if (safeRudderHp <= 0.001f && Math.Abs(steer) > 0.65f)
            {
                // Slow slightly while executing a hard turn on a crippled rudder.
                desiredSail = 1;
            }
            else
            {
                desiredSail = 1;
            }

            return (steer, Math.Min(maxSail, desiredSail));
        }

        public static bool ShouldGunnerFireBroadside(
            float shipX,
            float shipZ,
            float shipForwardX,
            float shipForwardZ,
            float enemyX,
            float enemyZ,
            bool isStarboard,
            float reloadTimer,
            out float leadAimX,
            out float leadAimZ,
            float enemyVelX = 0f,
            float enemyVelZ = 0f)
        {
            if (!IsFinite(shipX) || !IsFinite(shipZ) || !IsFinite(enemyX) || !IsFinite(enemyZ))
            {
                leadAimX = 0f;
                leadAimZ = 0f;
                return false;
            }

            float safeVelX = IsFinite(enemyVelX) ? enemyVelX : 0f;
            float safeVelZ = IsFinite(enemyVelZ) ? enemyVelZ : 0f;

            float rawDx = enemyX - shipX;
            float rawDz = enemyZ - shipZ;
            float rawDist = (float)Math.Sqrt((rawDx * rawDx) + (rawDz * rawDz));

            float flightTime = ClampFloat(rawDist / CatapultProjectileSpeedMps, 0f, MaxLeadTimeSec, 0f);
            leadAimX = enemyX + (safeVelX * flightTime);
            leadAimZ = enemyZ + (safeVelZ * flightTime);

            if (!IsFinite(leadAimX) || !IsFinite(leadAimZ))
            {
                leadAimX = enemyX;
                leadAimZ = enemyZ;
                return false;
            }

            if (!IsFinite(reloadTimer) || reloadTimer > 0f)
            {
                return false;
            }

            float aimDx = leadAimX - shipX;
            float aimDz = leadAimZ - shipZ;
            float aimDist = (float)Math.Sqrt((aimDx * aimDx) + (aimDz * aimDz));

            if (!IsFinite(aimDist) || aimDist < 1.0f || aimDist > GunnerMaxRangeMeters)
            {
                return false;
            }

            Normalize2D(shipForwardX, shipForwardZ, 0f, 1f, out float fwdX, out float fwdZ);

            // Starboard normal = (fwdZ, -fwdX), Port normal = (-fwdZ, fwdX).
            float normX = isStarboard ? fwdZ : -fwdZ;
            float normZ = isStarboard ? -fwdX : fwdX;

            float cosAngle = ((aimDx * normX) + (aimDz * normZ)) / aimDist;
            return IsFinite(cosAngle) && cosAngle >= CosGunnerHalfArc;
        }

        public static bool ShouldBosunRepair(
            float hullRatio,
            int mastStage,
            float repairCooldownSec,
            bool boarderWithin12m)
        {
            if (boarderWithin12m || !IsFinite(repairCooldownSec) || repairCooldownSec > 0f)
            {
                return false;
            }

            return (IsFinite(hullRatio) && hullRatio < BosunHullRepairThreshold) || mastStage < 2;
        }

        private static float ComputeSteerTowardHeading(
            float fwdX,
            float fwdZ,
            float rightX,
            float rightZ,
            float desX,
            float desZ)
        {
            float rightDot = (desX * rightX) + (desZ * rightZ);
            float fwdDot = (desX * fwdX) + (desZ * fwdZ);

            if (!IsFinite(rightDot) || !IsFinite(fwdDot))
            {
                return 0f;
            }

            if (fwdDot < 0f)
            {
                return rightDot >= 0f ? 1f : -1f;
            }

            if (Math.Abs(rightDot) < 0.05f)
            {
                return 0f;
            }

            return ClampFloat(rightDot * 1.5f, -1f, 1f, 0f);
        }

        private static void Normalize2D(
            float x,
            float z,
            float fallbackX,
            float fallbackZ,
            out float outX,
            out float outZ)
        {
            if (IsFinite(x) && IsFinite(z))
            {
                float lenSq = (x * x) + (z * z);
                if (lenSq > 0.000001f && IsFinite(lenSq))
                {
                    float inv = 1f / (float)Math.Sqrt(lenSq);
                    outX = x * inv;
                    outZ = z * inv;
                    return;
                }
            }

            outX = IsFinite(fallbackX) ? fallbackX : 0f;
            outZ = IsFinite(fallbackZ) ? fallbackZ : 1f;
        }

        private static float ClampFloat(float value, float min, float max, float fallback = 0f)
        {
            if (!IsFinite(value))
            {
                return fallback;
            }

            if (value < min) return min;
            if (value > max) return max;
            return value;
        }

        private static bool IsFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }
    }
}
