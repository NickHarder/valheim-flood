using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace ValheimFlood.Arena
{
    /// <summary>
    /// Pure-C# captured world piece input DTO for ValheimFlood Sky Basin authoring.
    /// Zero UnityEngine or BepInEx dependencies so it links directly into ValheimFlood.Tests.
    /// </summary>
    public sealed class CapturedBasinPieceInput
    {
        public string Prefab { get; set; } = string.Empty;
        public float WorldX { get; set; }
        public float WorldY { get; set; }
        public float WorldZ { get; set; }
        public float RotX { get; set; }
        public float RotY { get; set; }
        public float RotZ { get; set; }
        public float RotW { get; set; } = 1f;

        public CapturedBasinPieceInput()
        {
        }

        public CapturedBasinPieceInput(
            string prefab,
            float worldX,
            float worldY,
            float worldZ,
            float rotX = 0f,
            float rotY = 0f,
            float rotZ = 0f,
            float rotW = 1f)
        {
            Prefab = prefab ?? string.Empty;
            WorldX = worldX;
            WorldY = worldY;
            WorldZ = worldZ;
            RotX = rotX;
            RotY = rotY;
            RotZ = rotZ;
            RotW = rotW;
        }
    }

    /// <summary>
    /// Pure-C# validation and serialization outcome for a captured custom Sky Basin blueprint.
    /// </summary>
    public sealed class BasinCaptureResult
    {
        public bool Success { get; set; }
        public string SanitizedName { get; set; } = string.Empty;
        public string BlueprintText { get; set; } = string.Empty;
        public int IncludedPieceCount { get; set; }
        public int SkippedDisallowedCount { get; set; }
        public int ClearedBayPieceCount { get; set; }
        public List<string> Errors { get; set; } = new List<string>();
    }

    /// <summary>
    /// Pure-C# PlanBuild-compatible Sky Basin blueprint serializer and validator.
    /// Filters scanned world pieces against BasinBlueprintParser.AllowedStaticPrefabs,
    /// computes baseFloorY from the median of the lowest floor pieces, optionally clears
    /// intrusions inside the 4 dry-dock build bays (+/-22, +/-22) half-extent 8.5m,
    /// formats invariant PlanBuild output, and runs BasinBlueprintParser validation.
    /// </summary>
    public static class BasinCaptureSerializer
    {
        public const int MaxBasinNameLength = 40;
        public const float LowestFloorBandMeters = 2.0f;

        private static readonly float[] BuildBayCenterX =
        {
            -BasinBlueprintParser.BuildBayOffsetMeters,
            BasinBlueprintParser.BuildBayOffsetMeters,
            -BasinBlueprintParser.BuildBayOffsetMeters,
            BasinBlueprintParser.BuildBayOffsetMeters
        };

        private static readonly float[] BuildBayCenterZ =
        {
            -BasinBlueprintParser.BuildBayOffsetMeters,
            -BasinBlueprintParser.BuildBayOffsetMeters,
            BasinBlueprintParser.BuildBayOffsetMeters,
            BasinBlueprintParser.BuildBayOffsetMeters
        };

        public static string SanitizeBasinName(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return "CustomBasin";
            }

            string trimmed = raw.Trim();
            var sb = new StringBuilder(Math.Min(trimmed.Length, MaxBasinNameLength));
            bool lastWasUnderscore = false;

            for (int i = 0; i < trimmed.Length && sb.Length < MaxBasinNameLength; i++)
            {
                char c = trimmed[i];
                if ((c >= 'a' && c <= 'z') ||
                    (c >= 'A' && c <= 'Z') ||
                    (c >= '0' && c <= '9') ||
                    c == '-')
                {
                    sb.Append(c);
                    lastWasUnderscore = false;
                }
                else if (c == '_' || char.IsWhiteSpace(c))
                {
                    if (sb.Length > 0 && !lastWasUnderscore)
                    {
                        sb.Append('_');
                        lastWasUnderscore = true;
                    }
                }
            }

            string sanitized = sb.ToString().Trim('_', '-');
            return string.IsNullOrEmpty(sanitized) ? "CustomBasin" : sanitized;
        }

        public static string CanonicalizePrefabName(string rawPrefab)
        {
            if (string.IsNullOrWhiteSpace(rawPrefab))
            {
                return string.Empty;
            }

            string name = rawPrefab.Trim();
            const string cloneSuffix = "(Clone)";
            if (name.EndsWith(cloneSuffix, StringComparison.OrdinalIgnoreCase))
            {
                name = name.Substring(0, name.Length - cloneSuffix.Length).Trim();
            }

            if (string.Equals(name, "stone_floor_2x2", StringComparison.Ordinal))
            {
                return "stone_floor";
            }

            if (string.Equals(name, "wood_pole2", StringComparison.Ordinal))
            {
                return "wood_pillar";
            }

            if (string.Equals(name, "blackmarble_floor_large", StringComparison.Ordinal))
            {
                return "blackmarble_floor";
            }

            return name;
        }

        public static BasinCaptureResult BuildAndValidateBlueprint(
            string rawName,
            float centerX,
            float centerY,
            float centerZ,
            IReadOnlyList<CapturedBasinPieceInput> scannedPieces,
            bool autoClearBays)
        {
            string sanitizedName = SanitizeBasinName(rawName);
            var result = new BasinCaptureResult
            {
                SanitizedName = sanitizedName
            };

            if (!IsFinite(centerX) || !IsFinite(centerY) || !IsFinite(centerZ))
            {
                result.Errors.Add("Capture center coordinates must be finite.");
                return result;
            }

            if (scannedPieces == null || scannedPieces.Count == 0)
            {
                result.Errors.Add("No pieces were scanned within capture range.");
                return result;
            }

            var allowedEntries = new List<CapturedBasinPieceInput>(scannedPieces.Count);
            var floorYs = new List<float>();

            for (int i = 0; i < scannedPieces.Count; i++)
            {
                CapturedBasinPieceInput input = scannedPieces[i];
                if (input == null)
                {
                    result.SkippedDisallowedCount++;
                    continue;
                }

                string canonicalPrefab = CanonicalizePrefabName(input.Prefab);
                if (!IsAllowedCapturePrefab(canonicalPrefab) ||
                    !IsFinite(input.WorldX) ||
                    !IsFinite(input.WorldY) ||
                    !IsFinite(input.WorldZ))
                {
                    result.SkippedDisallowedCount++;
                    continue;
                }

                var normalized = new CapturedBasinPieceInput(
                    canonicalPrefab,
                    input.WorldX,
                    input.WorldY,
                    input.WorldZ,
                    input.RotX,
                    input.RotY,
                    input.RotZ,
                    input.RotW);

                allowedEntries.Add(normalized);

                if (IsFloorLikePrefab(canonicalPrefab))
                {
                    floorYs.Add(input.WorldY);
                }
            }

            float baseFloorY = ComputeBaseFloorY(floorYs, centerY);
            var includedLines = new List<string>(allowedEntries.Count);

            for (int i = 0; i < allowedEntries.Count; i++)
            {
                CapturedBasinPieceInput piece = allowedEntries[i];
                float relX = piece.WorldX - centerX;
                float relY = piece.WorldY - baseFloorY;
                float relZ = piece.WorldZ - centerZ;

                if (autoClearBays && IsInsideBuildBayFootprint(relX, relZ))
                {
                    result.ClearedBayPieceCount++;
                    continue;
                }

                NormalizeQuaternion(
                    piece.RotX,
                    piece.RotY,
                    piece.RotZ,
                    piece.RotW,
                    out float qx,
                    out float qy,
                    out float qz,
                    out float qw);

                string row = string.Format(
                    CultureInfo.InvariantCulture,
                    "{0};Building;{1:0.###};{2:0.###};{3:0.###};{4:0.#####};{5:0.#####};{6:0.#####};{7:0.#####}",
                    piece.Prefab,
                    relX,
                    relY,
                    relZ,
                    qx,
                    qy,
                    qz,
                    qw);

                includedLines.Add(row);
            }

            result.IncludedPieceCount = includedLines.Count;

            var sb = new StringBuilder(512 + includedLines.Count * 64);
            sb.Append("#Name:").Append(sanitizedName).Append('\n');
            sb.Append("#Creator:ValheimFlood\n");
            sb.Append("#Description:Captured custom Sky Basin (")
              .Append(includedLines.Count.ToString(CultureInfo.InvariantCulture))
              .Append(" pieces)\n");
            sb.Append("#Category:FloodBasin\n");
            sb.Append("#SNAP\n");
            sb.Append("0;11.5;-36;0;0;0;1;SpectatorSpawn\n");
            sb.Append("-22;5.5;-22;0;0;0;1;BuildBay1\n");
            sb.Append("22;5.5;-22;0;0;0;1;BuildBay2\n");
            sb.Append("-22;5.5;22;0;0;0;1;BuildBay3\n");
            sb.Append("22;5.5;22;0;0;0;1;BuildBay4\n");
            sb.Append("#Pieces\n");

            for (int i = 0; i < includedLines.Count; i++)
            {
                sb.Append(includedLines[i]).Append('\n');
            }

            string blueprintText = sb.ToString();
            result.BlueprintText = blueprintText;

            BasinBlueprintData parsed = BasinBlueprintParser.Parse(blueprintText, sanitizedName);
            bool valid = BasinBlueprintParser.ValidateBlueprint(parsed, out List<string> errors);
            result.Success = valid;
            result.Errors = errors ?? new List<string>();
            return result;
        }

        public static bool IsAllowedCapturePrefab(string prefabName)
        {
            if (string.IsNullOrWhiteSpace(prefabName))
            {
                return false;
            }

            for (int i = 0; i < BasinBlueprintParser.DisallowedPrefabSubstrings.Length; i++)
            {
                if (prefabName.IndexOf(BasinBlueprintParser.DisallowedPrefabSubstrings[i], StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return false;
                }
            }

            return BasinBlueprintParser.AllowedStaticPrefabs.Contains(prefabName);
        }

        private static bool IsFloorLikePrefab(string prefabName)
        {
            if (string.IsNullOrEmpty(prefabName))
            {
                return false;
            }

            return prefabName.IndexOf("floor", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   string.Equals(prefabName, "blackmarble_2x2x1", StringComparison.Ordinal);
        }

        private static float ComputeBaseFloorY(List<float> floorYs, float fallbackCenterY)
        {
            if (floorYs == null || floorYs.Count == 0)
            {
                return fallbackCenterY;
            }

            floorYs.Sort();
            float minY = floorYs[0];
            float bandCeiling = minY + LowestFloorBandMeters;

            int lowestCount = 0;
            for (int i = 0; i < floorYs.Count; i++)
            {
                if (floorYs[i] <= bandCeiling)
                {
                    lowestCount++;
                }
                else
                {
                    break;
                }
            }

            if (lowestCount <= 0)
            {
                return fallbackCenterY;
            }

            int mid = lowestCount / 2;
            if ((lowestCount & 1) == 1)
            {
                return floorYs[mid];
            }

            return (floorYs[mid - 1] + floorYs[mid]) * 0.5f;
        }

        private static bool IsInsideBuildBayFootprint(float relX, float relZ)
        {
            float halfExtent = BasinBlueprintParser.BuildBayClearHalfExtentMeters;
            for (int b = 0; b < 4; b++)
            {
                float dx = Math.Abs(relX - BuildBayCenterX[b]);
                float dz = Math.Abs(relZ - BuildBayCenterZ[b]);
                if (dx < halfExtent && dz < halfExtent)
                {
                    return true;
                }
            }

            return false;
        }

        private static void NormalizeQuaternion(
            float x,
            float y,
            float z,
            float w,
            out float nx,
            out float ny,
            out float nz,
            out float nw)
        {
            if (!IsFinite(x) || !IsFinite(y) || !IsFinite(z) || !IsFinite(w))
            {
                nx = 0f;
                ny = 0f;
                nz = 0f;
                nw = 1f;
                return;
            }

            double lenSq = (double)x * x + (double)y * y + (double)z * z + (double)w * w;
            if (lenSq <= 0.000001)
            {
                nx = 0f;
                ny = 0f;
                nz = 0f;
                nw = 1f;
                return;
            }

            double inv = 1.0 / Math.Sqrt(lenSq);
            nx = (float)(x * inv);
            ny = (float)(y * inv);
            nz = (float)(z * inv);
            nw = (float)(w * inv);
        }

        private static bool IsFinite(float v)
        {
            return !float.IsNaN(v) && !float.IsInfinity(v);
        }
    }
}
