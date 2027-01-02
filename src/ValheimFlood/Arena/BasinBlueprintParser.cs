using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using ValheimFlood.Core;

namespace ValheimFlood.Arena
{
    /// <summary>
    /// Pure C# representation of a single architectural piece in a Sky Basin blueprint.
    /// Zero Unity runtime dependencies so unit tests can load and validate blueprints on net8.0.
    /// </summary>
    public sealed class BlueprintPieceEntry
    {
        public string PrefabName = string.Empty;
        public float PosX;
        public float PosY;
        public float PosZ;
        public float RotX;
        public float RotY;
        public float RotZ;
        public float RotW = 1f;
        public float ScaleX = 1f;
        public float ScaleY = 1f;
        public float ScaleZ = 1f;
    }

    /// <summary>
    /// Pure C# parsed representation of an embedded or custom Sky Basin blueprint.
    /// </summary>
    public sealed class BasinBlueprintData
    {
        public string Name = string.Empty;
        public string Creator = string.Empty;
        public string Description = string.Empty;
        public List<BlueprintPieceEntry> Pieces = new List<BlueprintPieceEntry>();
    }

    /// <summary>
    /// Pure C# PlanBuild-compatible blueprint parser and structural validator for ValheimFlood Sky Basins.
    /// </summary>
    public static class BasinBlueprintParser
    {
        public const int MinimumPieceCount = 20;
        public const float MaxHalfExtentMeters = 46f;
        public const float BuildBayOffsetMeters = 22f;
        public const float BuildBayClearHalfExtentMeters = 8.5f;

        public static readonly HashSet<string> AllowedStaticPrefabs = new HashSet<string>(StringComparer.Ordinal)
        {
            "wood_floor",
            "wood_wall",
            "woodwall",
            "wood_beam",
            "wood_pillar",
            "stone_wall_4x2",
            "stone_floor",
            "stone_floor_2x2",
            "stone_pillar",
            "blackmarble_floor",
            "blackmarble_2x2x1",
            "blackmarble_column_2",
            "grausten_floor_2x2",
            "Piece_grausten_floor_2x2",
            "grausten_wall_2x2",
            "Piece_grausten_wall_2x2",
            "grausten_pillar_medium",
            "Piece_grausten_pillarbase_medium",
            "piece_icecube",
            "iron_grate",
            "piece_walltorch",
            "piece_groundtorch_blue",
            "piece_groundtorch_green",
            "piece_brazierfloor01",
            "piece_dvergr_lantern",
            "darkwood_beam",
            "darkwood_gate"
        };

        /// <summary>
        /// Pure C# case-sensitive Valheim 1.0 prefab alias normalizer for Sky Basin blueprints.
        /// Translates legacy lowercase/underscored blueprint tokens to canonical ZNetScene IDs.
        /// </summary>
        public static string ResolveStaticPrefabName(string blueprintPrefab)
        {
            if (string.IsNullOrWhiteSpace(blueprintPrefab))
            {
                return string.Empty;
            }

            string trimmed = blueprintPrefab.Trim();
            switch (trimmed)
            {
                case "grausten_floor_2x2":
                    return "Piece_grausten_floor_2x2";
                case "grausten_wall_2x2":
                    return "Piece_grausten_wall_2x2";
                case "grausten_pillar_medium":
                    return "Piece_grausten_pillarbase_medium";
                case "wood_wall":
                    return "woodwall";
                case "stone_floor":
                    return "stone_floor_2x2";
                default:
                    return trimmed;
            }
        }

        public static readonly string[] DisallowedPrefabSubstrings =
        {
            "Player",
            "Spawner",
            "Portal",
            "Ward",
            "BossStone",
            "TombStone",
            "ItemDrop",
            "guard_stone"
        };

        private static readonly float[] BuildBayCenterX = { -BuildBayOffsetMeters, BuildBayOffsetMeters, -BuildBayOffsetMeters, BuildBayOffsetMeters };
        private static readonly float[] BuildBayCenterZ = { -BuildBayOffsetMeters, -BuildBayOffsetMeters, BuildBayOffsetMeters, BuildBayOffsetMeters };

        private enum Section
        {
            None,
            SnapPoints,
            Pieces,
            Ignored
        }

        public static BasinBlueprintData Parse(string text, string fallbackName = "Unknown")
        {
            var data = new BasinBlueprintData
            {
                Name = string.IsNullOrWhiteSpace(fallbackName) ? "Unknown" : fallbackName.Trim(),
                Creator = string.Empty,
                Description = string.Empty,
                Pieces = new List<BlueprintPieceEntry>()
            };

            if (string.IsNullOrWhiteSpace(text))
            {
                return data;
            }

            var section = Section.None;
            bool hasExplicitName = false;

            using (var reader = new StringReader(text))
            {
                string rawLine;
                int lineNumber = 0;
                while ((rawLine = reader.ReadLine()) != null)
                {
                    lineNumber++;
                    string line = rawLine.Trim();
                    if (line.Length == 0 || line.StartsWith("//", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (line.StartsWith("#", StringComparison.Ordinal))
                    {
                        if (TryParseHeader(line, data, ref section, ref hasExplicitName))
                        {
                            continue;
                        }

                        if (line.Length > 1 && char.IsLetter(line[1]))
                        {
                            section = Section.Ignored;
                        }

                        continue;
                    }

                    if (section == Section.Ignored || section == Section.SnapPoints)
                    {
                        continue;
                    }

                    if (section == Section.Pieces || (section == Section.None && line.IndexOf(';') >= 0))
                    {
                        if (TryParsePieceRow(line, out BlueprintPieceEntry entry))
                        {
                            data.Pieces.Add(entry);
                        }
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(data.Name))
            {
                data.Name = string.IsNullOrWhiteSpace(fallbackName) ? "Unknown" : fallbackName.Trim();
            }

            return data;
        }

        public static bool ValidateBlueprint(BasinBlueprintData data, out List<string> errors)
        {
            errors = new List<string>();

            if (data == null)
            {
                errors.Add("Blueprint data is null.");
                return false;
            }

            if (string.IsNullOrWhiteSpace(data.Name))
            {
                errors.Add("Blueprint name is missing.");
            }

            if (data.Pieces == null || data.Pieces.Count == 0)
            {
                errors.Add("Blueprint contains no pieces.");
                return false;
            }

            if (data.Pieces.Count < MinimumPieceCount)
            {
                errors.Add($"Blueprint '{data.Name}' has only {data.Pieces.Count} pieces; minimum is {MinimumPieceCount}.");
            }

            for (int i = 0; i < data.Pieces.Count; i++)
            {
                BlueprintPieceEntry piece = data.Pieces[i];
                if (piece == null)
                {
                    errors.Add($"Piece #{i} is null.");
                    continue;
                }

                if (string.IsNullOrWhiteSpace(piece.PrefabName))
                {
                    errors.Add($"Piece #{i} has an empty prefab name.");
                    continue;
                }

                if (!IsFinite(piece.PosX) || !IsFinite(piece.PosY) || !IsFinite(piece.PosZ))
                {
                    errors.Add($"Piece #{i} ('{piece.PrefabName}') has non-finite position.");
                    continue;
                }

                if (!IsFinite(piece.RotX) || !IsFinite(piece.RotY) || !IsFinite(piece.RotZ) || !IsFinite(piece.RotW))
                {
                    errors.Add($"Piece #{i} ('{piece.PrefabName}') has non-finite rotation.");
                }

                if (!IsFinite(piece.ScaleX) || !IsFinite(piece.ScaleY) || !IsFinite(piece.ScaleZ) ||
                    piece.ScaleX <= 0f || piece.ScaleY <= 0f || piece.ScaleZ <= 0f)
                {
                    errors.Add($"Piece #{i} ('{piece.PrefabName}') has invalid scale.");
                }

                if (Math.Abs(piece.PosX) > MaxHalfExtentMeters || Math.Abs(piece.PosZ) > MaxHalfExtentMeters)
                {
                    errors.Add(
                        $"Piece #{i} ('{piece.PrefabName}') at ({piece.PosX:F1}, {piece.PosY:F1}, {piece.PosZ:F1}) exceeds +/-{MaxHalfExtentMeters:F0}m basin footprint.");
                }

                bool hasDisallowed = false;
                for (int d = 0; d < DisallowedPrefabSubstrings.Length; d++)
                {
                    string forbidden = DisallowedPrefabSubstrings[d];
                    if (piece.PrefabName.IndexOf(forbidden, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        errors.Add($"Piece #{i} ('{piece.PrefabName}') matches disallowed prefab pattern '{forbidden}'.");
                        hasDisallowed = true;
                        break;
                    }
                }

                if (!hasDisallowed && !AllowedStaticPrefabs.Contains(piece.PrefabName))
                {
                    errors.Add($"Piece #{i} ('{piece.PrefabName}') is not in AllowedStaticPrefabs.");
                }

                for (int b = 0; b < 4; b++)
                {
                    float dx = Math.Abs(piece.PosX - BuildBayCenterX[b]);
                    float dz = Math.Abs(piece.PosZ - BuildBayCenterZ[b]);
                    if (dx < BuildBayClearHalfExtentMeters && dz < BuildBayClearHalfExtentMeters)
                    {
                        errors.Add(
                            $"Piece #{i} ('{piece.PrefabName}') at ({piece.PosX:F1}, {piece.PosY:F1}, {piece.PosZ:F1}) intrudes on dry-dock build bay #{b + 1} centered at ({BuildBayCenterX[b]:F0}, {BuildBayCenterZ[b]:F0}).");
                        break;
                    }
                }
            }

            return errors.Count == 0;
        }

        private static bool TryParseHeader(string line, BasinBlueprintData data, ref Section section, ref bool hasExplicitName)
        {
            if (TryExtractHeaderValue(line, "#Name", out string name))
            {
                if (!string.IsNullOrWhiteSpace(name))
                {
                    data.Name = name;
                    hasExplicitName = true;
                }

                section = Section.None;
                return true;
            }

            if (TryExtractHeaderValue(line, "#Creator", out string creator))
            {
                data.Creator = creator;
                section = Section.None;
                return true;
            }

            if (TryExtractHeaderValue(line, "#Description", out string description))
            {
                data.Description = description;
                section = Section.None;
                return true;
            }

            if (TryExtractHeaderValue(line, "#Category", out _) ||
                TryExtractHeaderValue(line, "#CenterPiece", out _) ||
                TryExtractHeaderValue(line, "#Center", out _))
            {
                section = Section.None;
                return true;
            }

            if (line.Equals("#SNAP", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("#SNAP:", StringComparison.OrdinalIgnoreCase) ||
                line.Equals("#SnapPoints", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("#SnapPoints:", StringComparison.OrdinalIgnoreCase))
            {
                section = Section.SnapPoints;
                return true;
            }

            if (line.Equals("#PIECES", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("#PIECES:", StringComparison.OrdinalIgnoreCase) ||
                line.Equals("#Pieces", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("#Pieces:", StringComparison.OrdinalIgnoreCase))
            {
                section = Section.Pieces;
                return true;
            }

            return false;
        }

        private static bool TryExtractHeaderValue(string line, string prefix, out string value)
        {
            if (line.Equals(prefix, StringComparison.OrdinalIgnoreCase))
            {
                value = string.Empty;
                return true;
            }

            if (line.StartsWith(prefix + ":", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith(prefix + " ", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith(prefix + "\t", StringComparison.OrdinalIgnoreCase))
            {
                value = line.Substring(prefix.Length + 1).Trim();
                return true;
            }

            value = string.Empty;
            return false;
        }

        private static bool TryParsePieceRow(string line, out BlueprintPieceEntry entry)
        {
            entry = null;
            string[] cols = line.Split(';');
            if (cols.Length < 8)
            {
                return false;
            }

            string prefab = cols[0].Trim();
            if (string.IsNullOrEmpty(prefab))
            {
                return false;
            }

            // Standard PlanBuild format has Category at cols[1]:
            // prefab;category;x;y;z;qx;qy;qz;qw[;info[;sx;sy;sz[;...]]]
            // Also support compact 8-column rows without category: prefab;x;y;z;qx;qy;qz;qw
            int offset = cols.Length >= 9 ? 2 : 1;

            if (!TryParseFloat(cols[offset], out float px) ||
                !TryParseFloat(cols[offset + 1], out float py) ||
                !TryParseFloat(cols[offset + 2], out float pz) ||
                !TryParseFloat(cols[offset + 3], out float rx) ||
                !TryParseFloat(cols[offset + 4], out float ry) ||
                !TryParseFloat(cols[offset + 5], out float rz) ||
                !TryParseFloat(cols[offset + 6], out float rw))
            {
                return false;
            }

            if (rx == 0f && ry == 0f && rz == 0f && rw == 0f)
            {
                rw = 1f;
            }

            float sx = 1f;
            float sy = 1f;
            float sz = 1f;

            if (offset == 2 && cols.Length >= 13)
            {
                if (!string.IsNullOrWhiteSpace(cols[10]) && TryParseFloat(cols[10], out float parsedSx) && parsedSx > 0f)
                {
                    sx = parsedSx;
                }

                if (!string.IsNullOrWhiteSpace(cols[11]) && TryParseFloat(cols[11], out float parsedSy) && parsedSy > 0f)
                {
                    sy = parsedSy;
                }

                if (!string.IsNullOrWhiteSpace(cols[12]) && TryParseFloat(cols[12], out float parsedSz) && parsedSz > 0f)
                {
                    sz = parsedSz;
                }
            }

            entry = new BlueprintPieceEntry
            {
                PrefabName = prefab,
                PosX = px,
                PosY = py,
                PosZ = pz,
                RotX = rx,
                RotY = ry,
                RotZ = rz,
                RotW = rw,
                ScaleX = sx,
                ScaleY = sy,
                ScaleZ = sz
            };
            return true;
        }

        private static bool TryParseFloat(string raw, out float value)
        {
            if (float.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
                IsFinite(value))
            {
                return true;
            }

            value = 0f;
            return false;
        }

        private static bool IsFinite(float v)
        {
            return !float.IsNaN(v) && !float.IsInfinity(v);
        }

        /// <summary>
        /// Returns true if a coastal blueprint piece is a perimeter deck/wall supported down to
        /// the seabed by coastal pilings (e.g. South spectator observation balcony deck).
        /// </summary>
        public static bool IsCoastalPilingSupportedPiece(BlueprintPieceEntry entry)
        {
            if (entry == null || string.IsNullOrWhiteSpace(entry.PrefabName))
            {
                return false;
            }

            string lower = entry.PrefabName.ToLowerInvariant();
            if (lower.Contains("torch") || lower.Contains("brazier") || lower.Contains("lantern") ||
                lower.Contains("banner") || lower.Contains("gate") || lower.Contains("icecube") ||
                lower.Contains("iron_grate"))
            {
                return false;
            }

            bool isPerimeter = Math.Abs(entry.PosX) >= 28f || Math.Abs(entry.PosZ) >= 28f;
            bool isDeckOrWall = lower.Contains("wall") || lower.Contains("floor");
            return isDeckOrWall && (isPerimeter || entry.PosY >= 4.0f);
        }

        /// <summary>
        /// Filters a basin blueprint for CoastalOcean / OpenWorldCoast mode while strictly preserving
        /// <see cref="CoastalHarborMath.ShouldSkipCoastalBlueprintPiece"/> semantics:
        /// Pass 1 applies <see cref="CoastalHarborMath.ShouldSkipCoastalBlueprintPiece"/> plus open-water
        /// seabed clearance below 35.5m; Pass 2 prunes any remaining orphaned mid-air debris
        /// (such as DeepNorthIceFjord upper icecubes/beacons or AshlandsCaldera central darkwood beams)
        /// whose lower structural supports were removed.
        /// </summary>
        public static List<BlueprintPieceEntry> FilterCoastalBlueprintPieces(
            BasinBlueprintData blueprint,
            float originX,
            float originY,
            float originZ,
            Func<float, float, float> sampleSeabedHeight = null)
        {
            var result = new List<BlueprintPieceEntry>();
            if (blueprint == null || blueprint.Pieces == null || blueprint.Pieces.Count == 0)
            {
                return result;
            }

            var pass1 = new List<BlueprintPieceEntry>(blueprint.Pieces.Count);
            var pass1Seabed = new List<float>(blueprint.Pieces.Count);

            for (int i = 0; i < blueprint.Pieces.Count; i++)
            {
                BlueprintPieceEntry entry = blueprint.Pieces[i];
                if (entry == null || string.IsNullOrWhiteSpace(entry.PrefabName))
                {
                    continue;
                }

                float worldX = originX + entry.PosX;
                float worldY = originY + entry.PosY;
                float worldZ = originZ + entry.PosZ;

                if (CoastalHarborMath.ShouldSkipCoastalBlueprintPiece(entry.PrefabName, worldY))
                {
                    continue;
                }

                float seabedY = float.NaN;
                if (sampleSeabedHeight != null)
                {
                    seabedY = sampleSeabedHeight(worldX, worldZ);
                    if (IsFinite(seabedY) &&
                        worldY < CoastalHarborMath.CoastalSubmergedStoneMaxY &&
                        seabedY < FloodConstants.SeaLevelY)
                    {
                        continue;
                    }
                }

                pass1.Add(entry);
                pass1Seabed.Add(seabedY);
            }

            if (pass1.Count == 0)
            {
                return result;
            }

            bool[] grounded = new bool[pass1.Count];
            for (int i = 0; i < pass1.Count; i++)
            {
                BlueprintPieceEntry entry = pass1[i];
                float worldY = originY + entry.PosY;
                float seabedY = pass1Seabed[i];

                if (IsCoastalPilingSupportedPiece(entry))
                {
                    grounded[i] = true;
                    continue;
                }

                if (IsFinite(seabedY) &&
                    seabedY >= FloodConstants.SeaLevelY &&
                    worldY <= seabedY + 2.5f)
                {
                    grounded[i] = true;
                }
            }

            bool changed = true;
            while (changed)
            {
                changed = false;
                for (int i = 0; i < pass1.Count; i++)
                {
                    if (grounded[i])
                    {
                        continue;
                    }

                    BlueprintPieceEntry candidate = pass1[i];
                    for (int j = 0; j < pass1.Count; j++)
                    {
                        if (!grounded[j] || i == j)
                        {
                            continue;
                        }

                        BlueprintPieceEntry support = pass1[j];
                        float dy = candidate.PosY - support.PosY;
                        if (dy < -0.15f || dy > 1.75f)
                        {
                            continue;
                        }

                        float dx = Math.Abs(candidate.PosX - support.PosX);
                        float dz = Math.Abs(candidate.PosZ - support.PosZ);
                        if (dx <= 1.25f && dz <= 1.25f)
                        {
                            grounded[i] = true;
                            changed = true;
                            break;
                        }
                    }
                }
            }

            for (int i = 0; i < pass1.Count; i++)
            {
                if (grounded[i])
                {
                    result.Add(pass1[i]);
                }
            }

            return result;
        }
    }
}
