using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using BepInEx;
using UnityEngine;
using ValheimFlood.Core;

namespace ValheimFlood.Arena
{
    /// <summary>
    /// Live survival-world ZDO scanner for `/flood capture <name> [radius] [--clear-bays]`
    /// and the [F7] "Capture Nearby Harbor" button. Also provides GZip compression/decompression
    /// helpers for `VF_CustomBasinSync` with strict 256 KB decompressed-size limits.
    /// </summary>
    public static class FloodBasinCaptureService
    {
        public const float DefaultCaptureRadius = 42f;
        public const float MinCaptureRadius = 20f;
        public const float MaxCaptureRadius = 46f;
        public const float MinVerticalOffset = -10f;
        public const float MaxVerticalOffset = 32f;
        public const float SkyArenaAltitudeThresholdY = 5400f;
        public const int MaxDecompressedBytes = 262144;

        private static readonly int[] CrossModExcludedZdoHashes =
        {
            // ValheimFlood (vf_*)
            FloodZdoKeys.RoundPiece.GetStableHashCode(),
            FloodZdoKeys.BasinStatic.GetStableHashCode(),
            FloodZdoKeys.DockScaffold.GetStableHashCode(),
            FloodZdoKeys.RaftPiece.GetStableHashCode(),
            FloodZdoKeys.OwnerTeam.GetStableHashCode(),
            FloodZdoKeys.PieceId.GetStableHashCode(),
            FloodZdoKeys.BasaltPad.GetStableHashCode(),
            FloodZdoKeys.ShipTeam.GetStableHashCode(),
            FloodZdoKeys.ShipCatapult.GetStableHashCode(),
            FloodZdoKeys.PowderKeg.GetStableHashCode(),
            // ValheimPropHunt (ph_*)
            "ph_arena_tag".GetStableHashCode(),
            "ph_arena_piece".GetStableHashCode(),
            "ph_prop_piece".GetStableHashCode(),
            "ph_role".GetStableHashCode(),
            "ph_disguiseHash".GetStableHashCode(),
            // ValheimTTT (ttt_*)
            "ttt_arena".GetStableHashCode(),
            "ttt_arena_piece".GetStableHashCode(),
            "ttt_round_piece".GetStableHashCode(),
            "ttt_role".GetStableHashCode(),
            "ttt_corpse".GetStableHashCode(),
            // ValheimDeathrun (dr_*)
            "dr_course_piece".GetStableHashCode(),
            "dr_barricade_piece".GetStableHashCode(),
            "dr_catapult_duel".GetStableHashCode(),
            "dr_round_piece".GetStableHashCode(),
            "dr_trap_piece".GetStableHashCode()
        };

        public static bool TryCaptureNearbyHarbor(
            string rawName,
            float radius,
            bool autoClearBays,
            out BasinCaptureResult result,
            out string savedFilePath,
            out string statusMessage)
        {
            result = null;
            savedFilePath = string.Empty;
            statusMessage = string.Empty;

            Player local = Player.m_localPlayer;
            if (local == null)
            {
                statusMessage = "Cannot capture harbor: no local player is spawned.";
                return false;
            }

            Vector3 center = local.transform.position;
            if (center.y >= SkyArenaAltitudeThresholdY)
            {
                statusMessage = "Cannot capture harbor while inside a Sky Arena (Y >= 5400m). Return to the main world first.";
                return false;
            }

            if (FloodCrossModMutex.IsOwnedByFlood())
            {
                statusMessage = "Cannot capture harbor while a ValheimFlood match is active.";
                return false;
            }

            if (ZDOMan.instance == null || ZNetScene.instance == null)
            {
                statusMessage = "Cannot capture harbor: world ZDOMan or ZNetScene is not ready.";
                return false;
            }

            float effectiveRadius = radius <= 0f
                ? DefaultCaptureRadius
                : Mathf.Clamp(radius, MinCaptureRadius, MaxCaptureRadius);
            float radiusSq = effectiveRadius * effectiveRadius;
            float minY = center.y + MinVerticalOffset;
            float maxY = center.y + MaxVerticalOffset;

            var scannedPieces = new List<CapturedBasinPieceInput>(128);
            var prefabCanonicalCache = new Dictionary<int, string>();
            int skippedDisallowedDuringScan = 0;

            foreach (ZDO zdo in ZDOMan.instance.m_objectsByID.Values)
            {
                if (zdo == null || !zdo.IsValid())
                {
                    continue;
                }

                Vector3 pos = zdo.GetPosition();
                if (pos.y < minY || pos.y > maxY)
                {
                    continue;
                }

                float dx = pos.x - center.x;
                float dz = pos.z - center.z;
                if ((dx * dx + dz * dz) > radiusSq)
                {
                    continue;
                }

                if (HasExcludedCrossModTag(zdo))
                {
                    skippedDisallowedDuringScan++;
                    continue;
                }

                int prefabHash = zdo.GetPrefab();
                if (prefabHash == 0)
                {
                    continue;
                }

                if (!prefabCanonicalCache.TryGetValue(prefabHash, out string canonicalName))
                {
                    canonicalName = ResolveAllowedPrefabName(prefabHash);
                    prefabCanonicalCache[prefabHash] = canonicalName;
                }

                if (string.IsNullOrEmpty(canonicalName))
                {
                    skippedDisallowedDuringScan++;
                    continue;
                }

                Quaternion rot = zdo.GetRotation();
                scannedPieces.Add(new CapturedBasinPieceInput(
                    canonicalName,
                    pos.x,
                    pos.y,
                    pos.z,
                    rot.x,
                    rot.y,
                    rot.z,
                    rot.w));
            }

            result = BasinCaptureSerializer.BuildAndValidateBlueprint(
                rawName,
                center.x,
                center.y,
                center.z,
                scannedPieces,
                autoClearBays);
            result.SkippedDisallowedCount += skippedDisallowedDuringScan;

            if (!result.Success)
            {
                var errSb = new StringBuilder();
                errSb.Append($"Capture '{result.SanitizedName}' failed validation");
                if (result.Errors != null && result.Errors.Count > 0)
                {
                    int shown = Math.Min(3, result.Errors.Count);
                    errSb.Append(": ");
                    for (int i = 0; i < shown; i++)
                    {
                        if (i > 0)
                        {
                            errSb.Append(" | ");
                        }

                        errSb.Append(result.Errors[i]);
                    }
                }

                statusMessage = errSb.ToString();
                Jotunn.Logger.LogWarning("[FloodBasinCaptureService] " + statusMessage);
                return false;
            }

            try
            {
                string basinsDir = Path.Combine(Paths.ConfigPath, "ValheimFlood", "Basins");
                Directory.CreateDirectory(basinsDir);
                savedFilePath = Path.Combine(basinsDir, result.SanitizedName + ".blueprint");
                File.WriteAllText(savedFilePath, result.BlueprintText, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }
            catch (Exception ex)
            {
                statusMessage = $"Failed to write captured basin '{result.SanitizedName}': {ex.Message}";
                Jotunn.Logger.LogError("[FloodBasinCaptureService] " + statusMessage);
                return false;
            }

            string bayNote = result.ClearedBayPieceCount > 0
                ? $", cleared {result.ClearedBayPieceCount} bay piece(s)"
                : string.Empty;
            statusMessage =
                $"Captured custom basin '{result.SanitizedName}' ({result.IncludedPieceCount} pieces, radius {effectiveRadius:F0}m{bayNote}).";
            Jotunn.Logger.LogInfo($"[FloodBasinCaptureService] {statusMessage} -> {savedFilePath}");
            return true;
        }

        public static byte[] CompressBlueprintGzip(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return Array.Empty<byte>();
            }

            byte[] utf8 = Encoding.UTF8.GetBytes(text);
            using (var outStream = new MemoryStream())
            {
                using (var gzip = new GZipStream(outStream, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
                {
                    gzip.Write(utf8, 0, utf8.Length);
                }

                return outStream.ToArray();
            }
        }

        public static bool TryDecompressBlueprintGzip(byte[] gzipBytes, out string text)
        {
            text = string.Empty;
            if (gzipBytes == null || gzipBytes.Length == 0)
            {
                return false;
            }

            try
            {
                using (var inStream = new MemoryStream(gzipBytes, writable: false))
                using (var gzip = new GZipStream(inStream, CompressionMode.Decompress))
                using (var outStream = new MemoryStream())
                {
                    var buffer = new byte[4096];
                    int totalRead = 0;
                    int read;
                    while ((read = gzip.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        totalRead += read;
                        if (totalRead > MaxDecompressedBytes)
                        {
                            Jotunn.Logger.LogWarning(
                                $"[FloodBasinCaptureService] Rejected custom basin payload exceeding {MaxDecompressedBytes} bytes decompressed.");
                            return false;
                        }

                        outStream.Write(buffer, 0, read);
                    }

                    text = Encoding.UTF8.GetString(outStream.GetBuffer(), 0, (int)outStream.Length);
                    return !string.IsNullOrWhiteSpace(text);
                }
            }
            catch (Exception ex)
            {
                Jotunn.Logger.LogWarning($"[FloodBasinCaptureService] Failed to decompress custom basin payload: {ex.Message}");
                text = string.Empty;
                return false;
            }
        }

        private static bool HasExcludedCrossModTag(ZDO zdo)
        {
            for (int i = 0; i < CrossModExcludedZdoHashes.Length; i++)
            {
                int hash = CrossModExcludedZdoHashes[i];
                if (zdo.GetBool(hash, false) || zdo.GetInt(hash, 0) != 0)
                {
                    return true;
                }
            }

            return false;
        }

        private static string ResolveAllowedPrefabName(int prefabHash)
        {
            GameObject prefab = ZNetScene.instance.GetPrefab(prefabHash);
            if (prefab == null || string.IsNullOrWhiteSpace(prefab.name))
            {
                return string.Empty;
            }

            if (HasExcludedGameplayComponent(prefab))
            {
                return string.Empty;
            }

            string canonical = BasinCaptureSerializer.CanonicalizePrefabName(prefab.name);
            return BasinCaptureSerializer.IsAllowedCapturePrefab(canonical)
                ? canonical
                : string.Empty;
        }

        private static bool HasExcludedGameplayComponent(GameObject prefab)
        {
            return prefab.GetComponentInChildren<Player>(true) != null ||
                   prefab.GetComponentInChildren<Character>(true) != null ||
                   prefab.GetComponentInChildren<BaseAI>(true) != null ||
                   prefab.GetComponentInChildren<TeleportWorld>(true) != null ||
                   prefab.GetComponentInChildren<PrivateArea>(true) != null ||
                   prefab.GetComponentInChildren<TombStone>(true) != null ||
                   prefab.GetComponentInChildren<ItemDrop>(true) != null ||
                   prefab.GetComponentInChildren<CreatureSpawner>(true) != null ||
                   prefab.GetComponentInChildren<SpawnArea>(true) != null ||
                   prefab.GetComponentInChildren<Ship>(true) != null;
        }
    }
}
