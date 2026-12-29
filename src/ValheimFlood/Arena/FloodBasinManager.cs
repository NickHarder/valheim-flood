using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using ValheimFlood.Config;
using ValheimFlood.Core;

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
        private const string EmbeddedResourcePrefix = "ValheimFlood.Arena.DefaultArenas.";
        private const float SkyBasinMinAltitudeY = 5400f;
        private const float BuildDeckRelativeY = FloodConstants.BuildDeckY - FloodConstants.BasinFloorY;
        private const float DryWaterRelativeY = FloodConstants.DryWaterY - FloodConstants.BasinFloorY;
        private const float FloodWaterRelativeY = FloodConstants.FloodTargetWaterY - FloodConstants.BasinFloorY;

        private static readonly int PlayerPrefabHash = "Player".GetStableHashCode();

        public static readonly string[] BuiltInBasinNames =
        {
            "MeadhallBasin",
            "DvergrAtoll",
            "AshlandsCaldera"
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

        public static Vector3 BasinOrigin => new Vector3(
            FloodConfig.BasinCenterX != null ? FloodConfig.BasinCenterX.Value : FloodConstants.BasinCenterX,
            FloodConfig.BasinFloorY != null ? FloodConfig.BasinFloorY.Value : FloodConstants.BasinFloorY,
            FloodConfig.BasinCenterZ != null ? FloodConfig.BasinCenterZ.Value : FloodConstants.BasinCenterZ);

        public static float DryWaterWorldY => BasinOrigin.y + DryWaterRelativeY;

        public static float FloodTargetWorldY => BasinOrigin.y + FloodWaterRelativeY;

        public static bool IsSkyBasinActive { get; private set; }

        public static string ActiveBasinName { get; private set; } = string.Empty;

        public static float BuildBayHalfExtent => BasinBlueprintParser.BuildBayClearHalfExtentMeters;

        public static Vector3 GetBuildBayCenter(int teamIndex)
        {
            int slot = ((teamIndex - 1) % 4 + 4) % 4;
            Vector2 offset = BuildBayOffsetsXZ[slot];
            return BasinOrigin + new Vector3(offset.x, BuildDeckRelativeY, offset.y);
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
        /// Allows client-side RPC handlers to mirror whether the Sky Basin is active
        /// so the EnvMan daylight override applies consistently on remote peers.
        /// </summary>
        public static void SetSkyBasinActiveClient(bool active, string basinName = "")
        {
            IsSkyBasinActive = active;
            ActiveBasinName = active ? (basinName ?? string.Empty) : string.Empty;
        }

        public static string ResolveBasinName(string requestedName)
        {
            if (string.IsNullOrWhiteSpace(requestedName))
            {
                return BuiltInBasinNames[0];
            }

            string trimmed = requestedName.Trim();
            for (int i = 0; i < BuiltInBasinNames.Length; i++)
            {
                if (string.Equals(BuiltInBasinNames[i], trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    return BuiltInBasinNames[i];
                }
            }

            return BuiltInBasinNames[0];
        }

        public static bool SpawnBasinServer(string basinName)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer() || ZNetScene.instance == null)
            {
                return false;
            }

            string resolvedName = ResolveBasinName(basinName);
            string blueprintText = LoadEmbeddedBlueprintText(resolvedName);
            if (string.IsNullOrWhiteSpace(blueprintText))
            {
                Jotunn.Logger.LogError($"[FloodBasinManager] Embedded blueprint resource not found for '{resolvedName}'.");
                return false;
            }

            BasinBlueprintData blueprint = BasinBlueprintParser.Parse(blueprintText, resolvedName);
            if (!BasinBlueprintParser.ValidateBlueprint(blueprint, out List<string> errors))
            {
                Jotunn.Logger.LogError(
                    $"[FloodBasinManager] Blueprint '{resolvedName}' failed validation ({errors.Count} error(s)): " +
                    (errors.Count > 0 ? errors[0] : "Unknown"));
                return false;
            }

            CleanupAllRoundZdosServer();

            Vector3 origin = BasinOrigin;
            int spawnedStatic = 0;

            for (int i = 0; i < blueprint.Pieces.Count; i++)
            {
                BlueprintPieceEntry entry = blueprint.Pieces[i];
                if (entry == null || string.IsNullOrWhiteSpace(entry.PrefabName))
                {
                    continue;
                }

                GameObject prefab = ResolveStaticPrefab(entry.PrefabName);
                if (prefab == null)
                {
                    continue;
                }

                Vector3 worldPos = origin + new Vector3(entry.PosX, entry.PosY, entry.PosZ);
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

                spawnedStatic++;
            }

            int spawnedScaffolds = SpawnDryDockScaffoldsServer();

            IsSkyBasinActive = true;
            ActiveBasinName = resolvedName;

            Jotunn.Logger.LogInfo(
                $"[FloodBasinManager] Spawned Sky Basin '{resolvedName}' at {origin} " +
                $"({spawnedStatic} static pieces, {spawnedScaffolds} dry-dock scaffold pieces).");
            return spawnedStatic > 0;
        }

        public static int DropDockScaffoldsServer()
        {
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
            IsSkyBasinActive = false;
            ActiveBasinName = string.Empty;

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
            GameObject floorPrefab = ZNetScene.instance.GetPrefab("wood_floor");
            GameObject pierPrefab = ZNetScene.instance.GetPrefab("wood_pole2")
                ?? ZNetScene.instance.GetPrefab("stone_pillar")
                ?? floorPrefab;

            if (floorPrefab == null)
            {
                return 0;
            }

            int spawned = 0;

            for (int bay = 1; bay <= 4; bay++)
            {
                Vector3 bayCenter = GetBuildBayCenter(bay);
                float deckY = bayCenter.y - 0.1f;

                // 10m x 10m dry-dock deck (5x5 of 2m wood_floor tiles) centered inside the 17m build bay
                for (int dx = -4; dx <= 4; dx += 2)
                {
                    for (int dz = -4; dz <= 4; dz += 2)
                    {
                        Vector3 tilePos = new Vector3(bayCenter.x + dx, deckY, bayCenter.z + dz);
                        if (SpawnScaffoldPiece(floorPrefab, tilePos, Quaternion.identity))
                        {
                            spawned++;
                        }
                    }
                }

                // 4 corner vertical cradle legs beneath the dry-dock deck
                if (pierPrefab != null)
                {
                    float[] legOffsets = { -4f, 4f };
                    for (int ix = 0; ix < legOffsets.Length; ix++)
                    {
                        for (int iz = 0; iz < legOffsets.Length; iz++)
                        {
                            Vector3 legPos = new Vector3(
                                bayCenter.x + legOffsets[ix],
                                bayCenter.y - 2.6f,
                                bayCenter.z + legOffsets[iz]);
                            if (SpawnScaffoldPiece(pierPrefab, legPos, Quaternion.identity))
                            {
                                spawned++;
                            }
                        }
                    }
                }
            }

            return spawned;
        }

        private static bool SpawnScaffoldPiece(GameObject prefab, Vector3 pos, Quaternion rot)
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
                    TrackedScaffoldZdoIds.Add(zdo.m_uid);
                    return true;
                }
            }

            return false;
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

        private static GameObject ResolveStaticPrefab(string prefabName)
        {
            GameObject prefab = ZNetScene.instance.GetPrefab(prefabName);
            if (prefab != null)
            {
                return prefab;
            }

            // Safe runtime fallbacks for Valheim architectural prefab aliases
            if (string.Equals(prefabName, "wood_pillar", StringComparison.Ordinal))
            {
                return ZNetScene.instance.GetPrefab("wood_pole2") ?? ZNetScene.instance.GetPrefab("wood_pole");
            }

            if (string.Equals(prefabName, "stone_floor", StringComparison.Ordinal))
            {
                return ZNetScene.instance.GetPrefab("stone_floor_2x2");
            }

            if (string.Equals(prefabName, "blackmarble_floor", StringComparison.Ordinal))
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

                if (!zdo.IsOwner())
                {
                    zdo.SetOwner(sessionId);
                }

                ZDOMan.instance.DestroyZDO(zdo);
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
