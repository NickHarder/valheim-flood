using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using HarmonyLib;
using Splatform;
using UnityEngine;

namespace ValheimFlood.Combat
{
    /// <summary>
    /// Crash-safe pre-match character snapshot and profile-save sandbox for ValheimFlood.
    /// Captures position, rotation, inventory, health, stamina, eitr, foods, and status effects;
    /// persists a crash-recovery JSON to BepInEx/config/ValheimFlood/Snapshots/;
    /// and blocks Game.SavePlayerProfile(bool, bool), Minimap.AddPin (Death),
    /// PlayerProfile.SetDeathPoint(Vector3), Skills.OnDeath(), Skills.Clear(), and
    /// Player.CreateTombStone() while a match or snapshot sandbox is active.
    /// </summary>
    [HarmonyPatch]
    public static class CharacterSnapshotService
    {
        private const float SkyArenaFallbackAltitudeY = 5400f;
        private static readonly long MaxRecoverySnapshotAgeTicks = TimeSpan.FromHours(24).Ticks;
        private static readonly int WetStatusHash = "Wet".GetStableHashCode();
        private static readonly int ColdStatusHash = "Cold".GetStableHashCode();
        private static readonly int FreezingStatusHash = "Freezing".GetStableHashCode();

        public struct SavedStatusEffect
        {
            public int NameHash;
            public float RemainingTime;
        }

        public struct SavedFoodEntry
        {
            public string PrefabName;
            public float RemainingTime;
            public float Health;
            public float Stamina;
            public float Eitr;
        }

        public sealed class PlayerSnapshot
        {
            public long SavedUtcTicks { get; set; }
            public long WorldUid { get; set; }
            public long PlayerId;
            public string PlayerName = string.Empty;
            public Vector3 Position;
            public Quaternion Rotation = Quaternion.identity;
            public float Health;
            public float MaxHealth;
            public float Stamina;
            public float MaxStamina;
            public float Eitr;
            public float MaxEitr;
            public bool WasPvpEnabled { get; set; }
            public bool PvpEnabled
            {
                get => WasPvpEnabled;
                set => WasPvpEnabled = value;
            }
            public bool PublicRefPosition;
            public byte[] InventoryData;
            public List<Vector2i> EquippedGridPositions = new List<Vector2i>();
            public Dictionary<ItemDrop.ItemData, float> ItemDurabilitiesByRef = new Dictionary<ItemDrop.ItemData, float>();
            public Dictionary<string, float> ItemDurabilitiesBySlotAndName = new Dictionary<string, float>(StringComparer.Ordinal);
            public List<SavedFoodEntry> Foods = new List<SavedFoodEntry>();
            public List<SavedStatusEffect> StatusEffects = new List<SavedStatusEffect>();
        }

        private static PlayerSnapshot _localSnapshot;
        private static string _activeRecoveryCachePath;
        private static bool _bypassSaveBlock;

        public static bool HasActiveSnapshot { get; private set; }
        public static bool SuppressProfileSave { get; set; }

        private static bool IsSurvivalShieldActive =>
            FloodDamageFirewall.IsMatchActive || HasActiveSnapshot || SuppressProfileSave;

        /// <summary>
        /// Clears lingering survival weather debuffs ("Wet", "Cold", "Freezing") on round
        /// build/prep spawn while pre-match status effects remain preserved in the snapshot.
        /// </summary>
        public static void ClearSurvivalWeatherDebuffs(Player player)
        {
            if (player == null)
            {
                return;
            }

            SEMan seman = player.GetSEMan();
            if (seman == null)
            {
                return;
            }

            seman.RemoveStatusEffect(WetStatusHash, true);
            seman.RemoveStatusEffect(ColdStatusHash, true);
            seman.RemoveStatusEffect(FreezingStatusHash, true);
        }

        private static string SnapshotsDirectory =>
            Path.Combine(BepInEx.Paths.ConfigPath, "ValheimFlood", "Snapshots");

        public static void CaptureLocalSnapshot(Player player)
        {
            if (player == null || HasActiveSnapshot)
            {
                return;
            }

            bool publicRefPos = ZNet.instance != null && ZNet.instance.IsReferencePositionPublic();

            var snap = new PlayerSnapshot
            {
                SavedUtcTicks = DateTime.UtcNow.Ticks,
                WorldUid = ZNet.instance != null ? ZNet.instance.GetWorldUID() : 0L,
                PlayerId = player.GetPlayerID(),
                PlayerName = player.GetPlayerName() ?? string.Empty,
                Position = player.transform.position,
                Rotation = player.transform.rotation,
                Health = player.GetHealth(),
                MaxHealth = player.GetMaxHealth(),
                Stamina = player.GetStamina(),
                MaxStamina = player.GetMaxStamina(),
                Eitr = player.GetEitr(),
                MaxEitr = player.GetMaxEitr(),
                WasPvpEnabled = player.IsPVPEnabled(),
                PublicRefPosition = publicRefPos
            };

            if (ZNet.instance != null)
            {
                ZNet.instance.SetPublicReferencePosition(false);
            }

            Inventory inv = player.GetInventory();
            if (inv != null)
            {
                var invPkg = new ZPackage();
                inv.Save(invPkg);
                snap.InventoryData = invPkg.GetArray();

                List<ItemDrop.ItemData> items = inv.GetAllItems();
                if (items != null)
                {
                    for (int i = 0; i < items.Count; i++)
                    {
                        ItemDrop.ItemData item = items[i];
                        if (item == null)
                        {
                            continue;
                        }

                        snap.ItemDurabilitiesByRef[item] = item.m_durability;
                        snap.ItemDurabilitiesBySlotAndName[BuildItemFallbackKey(item)] = item.m_durability;
                        if (item.m_equipped || player.IsItemEquiped(item))
                        {
                            snap.EquippedGridPositions.Add(item.m_gridPos);
                        }
                    }
                }
            }

            List<Player.Food> foods = player.GetFoods();
            if (foods != null)
            {
                for (int i = 0; i < foods.Count; i++)
                {
                    Player.Food food = foods[i];
                    if (food == null || food.m_time <= 0.1f)
                    {
                        continue;
                    }

                    string foodPrefabName = food.m_item != null && food.m_item.m_dropPrefab != null
                        ? food.m_item.m_dropPrefab.name
                        : food.m_name;

                    if (string.IsNullOrEmpty(foodPrefabName))
                    {
                        continue;
                    }

                    snap.Foods.Add(new SavedFoodEntry
                    {
                        PrefabName = foodPrefabName,
                        RemainingTime = food.m_time,
                        Health = food.m_health,
                        Stamina = food.m_stamina,
                        Eitr = food.m_eitr
                    });
                }
            }

            SEMan seman = player.GetSEMan();
            if (seman != null)
            {
                List<StatusEffect> effects = seman.GetStatusEffects();
                if (effects != null)
                {
                    for (int i = 0; i < effects.Count; i++)
                    {
                        StatusEffect se = effects[i];
                        if (se == null)
                        {
                            continue;
                        }

                        int nameHash = se.NameHash();
                        if (nameHash == 0 || se.m_ttl <= 0f)
                        {
                            continue;
                        }

                        float remaining = se.m_ttl - se.m_time;
                        if (remaining > 0.1f)
                        {
                            snap.StatusEffects.Add(new SavedStatusEffect
                            {
                                NameHash = nameHash,
                                RemainingTime = remaining
                            });
                        }
                    }
                }

                seman.RemoveAllStatusEffects(true);
            }

            _localSnapshot = snap;
            HasActiveSnapshot = true;
            SuppressProfileSave = true;
            TryWriteRecoveryCache(snap);

            // Sandbox survival gear out of the inventory only after snapshot is persisted.
            player.UnequipAllItems();
            if (inv != null)
            {
                inv.RemoveAll();
            }

            if (seman != null)
            {
                seman.RemoveAllStatusEffects(true);
            }

            player.UpdateEquipmentStatusEffects();
        }

        public static void RestoreLocalSnapshot(Player player, bool saveAfterRestore = false)
        {
            if (player != null)
            {
                player.m_noPlacementCost = false;
            }

            if (player == null || _localSnapshot == null)
            {
                SuppressProfileSave = false;
                HasActiveSnapshot = false;
                return;
            }

            PlayerSnapshot snap = _localSnapshot;
            RestoreSnapshotOntoPlayer(player, snap);

            ClearSnapshotFileAndState();
            SuppressProfileSave = false;

            if (saveAfterRestore && Game.instance != null)
            {
                _bypassSaveBlock = true;
                try
                {
                    Game.instance.SavePlayerProfile(false, false);
                }
                finally
                {
                    _bypassSaveBlock = false;
                }
            }
        }

        public static void RestoreAndSaveOnDisconnect(Player player)
        {
            if (!HasActiveSnapshot || player == null)
            {
                return;
            }

            RestoreLocalSnapshot(player, saveAfterRestore: true);
        }

        public static void TryRecoverCrashSnapshot(Player player)
        {
            if (player == null ||
                player != Player.m_localPlayer ||
                HasActiveSnapshot ||
                FloodDamageFirewall.IsMatchActive)
            {
                return;
            }

            long currentWorldUid = ZNet.instance != null ? ZNet.instance.GetWorldUID() : 0L;

            try
            {
                string cachePath = GetRecoveryCachePath(player.GetPlayerName(), player.GetPlayerID());
                if (File.Exists(cachePath))
                {
                    string raw = File.ReadAllText(cachePath);
                    if (TryDeserializeRecoverySnapshotFromJson(raw, out PlayerSnapshot recovered))
                    {
                        bool isStale = IsSnapshotStale(recovered.SavedUtcTicks, DateTime.UtcNow.Ticks);
                        if (isStale)
                        {
                            TryArchiveOrDeleteStaleSnapshotFile(cachePath);
                            Jotunn.Logger.LogWarning(
                                $"[ValheimFlood.CharacterSnapshotService] Ignored and archived stale (>24h) crash snapshot '{cachePath}' to protect survival gear.");
                        }
                        else if (recovered.PlayerId == player.GetPlayerID())
                        {
                            bool worldMatches =
                                currentWorldUid == 0L ||
                                recovered.WorldUid == 0L ||
                                recovered.WorldUid == currentWorldUid;

                            if (worldMatches)
                            {
                                RestoreSnapshotOntoPlayer(player, recovered);
                                TryDeleteRecoveryCacheFile(cachePath);
                                Jotunn.Logger.LogInfo(
                                    $"[ValheimFlood.CharacterSnapshotService] Recovered crash snapshot at {recovered.Position}.");
                                return;
                            }

                            Jotunn.Logger.LogWarning(
                                $"[ValheimFlood.CharacterSnapshotService] Skipped crash snapshot for WorldUid={recovered.WorldUid} (current WorldUid={currentWorldUid}).");
                        }
                    }
                    else
                    {
                        TryArchiveOrDeleteStaleSnapshotFile(cachePath);
                    }
                }
            }
            catch (Exception ex)
            {
                Jotunn.Logger.LogWarning(
                    $"[ValheimFlood.CharacterSnapshotService] Error inspecting snapshot recovery cache: {ex.Message}");
            }

            // Safety net: if player somehow spawned at sky-basin altitude outside a match, return them home.
            if (player.transform.position.y >= SkyArenaFallbackAltitudeY)
            {
                Vector3 safePos = ResolveSafeFallbackPosition();
                WarpPlayerImmediate(player, safePos, Quaternion.identity);
                Jotunn.Logger.LogWarning(
                    $"[ValheimFlood.CharacterSnapshotService] Player spawned above Y={SkyArenaFallbackAltitudeY} outside a match; returned to {safePos}.");
            }
        }

        // -----------------------------------------------------------------
        // Harmony Patches — Save Lock, Death Protection & Crash/Logout Hooks
        // -----------------------------------------------------------------

        [HarmonyPatch(typeof(Game), nameof(Game.SavePlayerProfile), new[] { typeof(bool), typeof(bool) })]
        [HarmonyPrefix]
        private static bool Game_SavePlayerProfile_Prefix(bool setLogoutPoint, bool isFromRpc)
        {
            if (!_bypassSaveBlock && (SuppressProfileSave || HasActiveSnapshot))
            {
                return false;
            }

            return true;
        }

        [HarmonyPatch(
            typeof(Minimap),
            nameof(Minimap.AddPin),
            new[]
            {
                typeof(Vector3),
                typeof(Minimap.PinType),
                typeof(string),
                typeof(bool),
                typeof(bool),
                typeof(long),
                typeof(PlatformUserID)
            })]
        [HarmonyPrefix]
        private static bool Minimap_AddPin_Prefix(Minimap.PinType type, ref Minimap.PinData __result)
        {
            if (type == Minimap.PinType.Death && IsSurvivalShieldActive)
            {
                __result = null;
                return false;
            }

            return true;
        }

        [HarmonyPatch(typeof(PlayerProfile), nameof(PlayerProfile.SetDeathPoint), new[] { typeof(Vector3) })]
        [HarmonyPrefix]
        private static bool PlayerProfile_SetDeathPoint_Prefix(Vector3 point)
        {
            if (IsSurvivalShieldActive)
            {
                return false;
            }

            return true;
        }

        [HarmonyPatch(typeof(Skills), nameof(Skills.OnDeath), new Type[0])]
        [HarmonyPrefix]
        private static bool Skills_OnDeath_Prefix()
        {
            if (IsSurvivalShieldActive)
            {
                return false;
            }

            return true;
        }

        [HarmonyPatch(typeof(Skills), nameof(Skills.Clear), new Type[0])]
        [HarmonyPrefix]
        private static bool Skills_Clear_Prefix()
        {
            if (IsSurvivalShieldActive)
            {
                return false;
            }

            return true;
        }

        [HarmonyPatch(typeof(Player), nameof(Player.CreateTombStone), new Type[0])]
        [HarmonyPrefix]
        private static bool Player_CreateTombStone_Prefix()
        {
            if (IsSurvivalShieldActive)
            {
                return false;
            }

            return true;
        }

        [HarmonyPatch(typeof(Player), nameof(Player.OnSpawned), new[] { typeof(bool) })]
        [HarmonyPostfix]
        private static void Player_OnSpawned_Postfix(Player __instance, bool spawnValkyrie)
        {
            TryRecoverCrashSnapshot(__instance);
        }

        [HarmonyPatch(typeof(Game), nameof(Game.Logout), new[] { typeof(bool), typeof(bool) })]
        [HarmonyPrefix]
        private static void Game_Logout_Prefix(bool save, bool changeToStartScene)
        {
            Player local = Player.m_localPlayer;
            if (local != null && HasActiveSnapshot)
            {
                RestoreAndSaveOnDisconnect(local);
            }
        }

        [HarmonyPatch(typeof(Game), nameof(Game.Shutdown), new[] { typeof(bool) })]
        [HarmonyPrefix]
        private static void Game_Shutdown_Prefix(bool saveWorld)
        {
            Player local = Player.m_localPlayer;
            if (local != null && HasActiveSnapshot)
            {
                RestoreAndSaveOnDisconnect(local);
            }
        }

        // -----------------------------------------------------------------
        // Restore & Serialization Internals
        // -----------------------------------------------------------------

        private static void RestoreSnapshotOntoPlayer(Player player, PlayerSnapshot snap)
        {
            if (player == null || snap == null)
            {
                return;
            }

            FloodBuildAndShopService.StripTemporaryMatchItems(player);

            player.m_noPlacementCost = false;
            player.SetPVP(snap.WasPvpEnabled);

            if (ZNet.instance != null)
            {
                ZNet.instance.SetPublicReferencePosition(snap.PublicRefPosition);
            }

            SEMan seman = player.GetSEMan();
            if (seman != null)
            {
                seman.RemoveAllStatusEffects(true);
            }

            RestoreFoods(player, snap.Foods);

            if (snap.MaxHealth > 0f)
            {
                player.SetMaxHealth(snap.MaxHealth);
            }

            if (snap.Health > 0f)
            {
                player.SetHealth(Mathf.Clamp(snap.Health, 1f, Mathf.Max(1f, player.GetMaxHealth())));
            }

            if (snap.MaxStamina > 0f)
            {
                player.SetMaxStamina(snap.MaxStamina, false);
            }

            player.m_stamina = Mathf.Clamp(snap.Stamina, 0f, Mathf.Max(0f, player.GetMaxStamina()));
            player.SetMaxEitr(Mathf.Max(0f, snap.MaxEitr), false);
            player.m_eitr = Mathf.Clamp(snap.Eitr, 0f, Mathf.Max(0f, player.GetMaxEitr()));

            RestoreInventory(player, snap);

            if (seman != null && snap.StatusEffects != null)
            {
                for (int i = 0; i < snap.StatusEffects.Count; i++)
                {
                    SavedStatusEffect saved = snap.StatusEffects[i];
                    if (saved.NameHash == 0 || saved.RemainingTime <= 0f)
                    {
                        continue;
                    }

                    StatusEffect restored = seman.AddStatusEffect(
                        saved.NameHash,
                        resetTime: false,
                        itemLevel: 0,
                        skillLevel: 0f,
                        variant: 0);
                    if (restored != null && restored.m_ttl > 0f)
                    {
                        restored.m_time = Mathf.Clamp(restored.m_ttl - saved.RemainingTime, 0f, restored.m_ttl);
                    }
                }
            }

            player.UpdateEquipmentStatusEffects();
            WarpPlayerImmediate(player, snap.Position, snap.Rotation);
        }

        private static void RestoreFoods(Player player, List<SavedFoodEntry> savedFoods)
        {
            if (player == null)
            {
                return;
            }

            player.ClearFood();
            if (savedFoods == null || savedFoods.Count == 0 || ObjectDB.instance == null)
            {
                return;
            }

            List<Player.Food> foodList = player.m_foods;
            if (foodList == null)
            {
                return;
            }

            for (int i = 0; i < savedFoods.Count; i++)
            {
                SavedFoodEntry entry = savedFoods[i];
                if (string.IsNullOrEmpty(entry.PrefabName) || entry.RemainingTime <= 0.1f)
                {
                    continue;
                }

                GameObject prefab = ObjectDB.instance.GetItemPrefab(entry.PrefabName);
                ItemDrop drop = prefab != null ? prefab.GetComponent<ItemDrop>() : null;
                if (drop == null || drop.m_itemData == null)
                {
                    continue;
                }

                ItemDrop.ItemData itemClone = drop.m_itemData.Clone();
                itemClone.m_dropPrefab = prefab;

                var restoredFood = new Player.Food
                {
                    m_name = entry.PrefabName,
                    m_item = itemClone,
                    m_time = entry.RemainingTime,
                    m_health = entry.Health,
                    m_stamina = entry.Stamina,
                    m_eitr = entry.Eitr
                };

                foodList.Add(restoredFood);
            }
        }

        private static void RestoreInventory(Player player, PlayerSnapshot snap)
        {
            Inventory inv = player.GetInventory();
            if (inv == null)
            {
                return;
            }

            if (snap.InventoryData != null && snap.InventoryData.Length > 0)
            {
                player.UnequipAllItems();
                inv.Load(new ZPackage(snap.InventoryData));

                if (snap.EquippedGridPositions != null && snap.EquippedGridPositions.Count > 0)
                {
                    for (int i = 0; i < snap.EquippedGridPositions.Count; i++)
                    {
                        Vector2i pos = snap.EquippedGridPositions[i];
                        ItemDrop.ItemData item = inv.GetItemAt(pos.x, pos.y);
                        if (item != null && !player.IsItemEquiped(item))
                        {
                            player.EquipItem(item, false);
                        }
                    }
                }
                else
                {
                    player.EquipInventoryItems();
                }
            }

            if ((snap.ItemDurabilitiesByRef != null && snap.ItemDurabilitiesByRef.Count > 0) ||
                (snap.ItemDurabilitiesBySlotAndName != null && snap.ItemDurabilitiesBySlotAndName.Count > 0))
            {
                List<ItemDrop.ItemData> items = inv.GetAllItems();
                if (items != null)
                {
                    for (int i = 0; i < items.Count; i++)
                    {
                        ItemDrop.ItemData item = items[i];
                        if (item == null)
                        {
                            continue;
                        }

                        if (snap.ItemDurabilitiesByRef != null &&
                            snap.ItemDurabilitiesByRef.TryGetValue(item, out float origDurability))
                        {
                            item.m_durability = origDurability;
                        }
                        else if (snap.ItemDurabilitiesBySlotAndName != null &&
                                 snap.ItemDurabilitiesBySlotAndName.TryGetValue(BuildItemFallbackKey(item), out float fallbackDurability))
                        {
                            item.m_durability = fallbackDurability;
                        }
                    }
                }
            }

            FloodBuildAndShopService.StripTemporaryMatchItems(player);
        }

        private static void WarpPlayerImmediate(Player player, Vector3 pos, Quaternion rot)
        {
            if (player == null)
            {
                return;
            }

            player.InvalidateCachedLiquidDepth();

            if (player.IsAttached())
            {
                player.AttachStop();
            }

            player.StopDoodadControl();

            player.m_teleporting = false;
            player.m_teleportTimer = 0f;
            player.m_teleportCooldown = 10f;
            player.m_maxAirAltitude = pos.y;

            player.transform.SetPositionAndRotation(pos, rot);
            if (player.m_body != null)
            {
                player.m_body.position = pos;
                player.m_body.rotation = rot;
                if (!player.m_body.isKinematic)
                {
                    player.m_body.linearVelocity = Vector3.zero;
                    player.m_body.angularVelocity = Vector3.zero;
                }
            }

            Physics.SyncTransforms();

            ZDO playerZdo = player.m_nview != null ? player.m_nview.GetZDO() : null;
            if (playerZdo != null)
            {
                playerZdo.SetPosition(pos);
            }

            if (player == Player.m_localPlayer && ZNet.instance != null)
            {
                ZNet.instance.SetReferencePosition(pos);
            }
        }

        private static Vector3 ResolveSafeFallbackPosition()
        {
            PlayerProfile profile = Game.instance != null ? Game.instance.GetPlayerProfile() : null;
            if (profile != null)
            {
                Vector3 homePoint = profile.GetHomePoint();
                if (homePoint.sqrMagnitude > 0.01f &&
                    homePoint.y < SkyArenaFallbackAltitudeY &&
                    !float.IsNaN(homePoint.x) &&
                    !float.IsNaN(homePoint.y) &&
                    !float.IsNaN(homePoint.z))
                {
                    return homePoint + Vector3.up * 0.5f;
                }
            }

            float groundY = 35f;
            if (ZoneSystem.instance != null)
            {
                if (ZoneSystem.instance.GetGroundHeight(Vector3.zero, out float sampledY))
                {
                    groundY = sampledY;
                }
                else
                {
                    groundY = ZoneSystem.instance.GetGroundHeight(Vector3.zero);
                }
            }

            return new Vector3(0f, groundY + 1.5f, 0f);
        }

        private static void ClearSnapshotFileAndState()
        {
            string cachedPath = _activeRecoveryCachePath;
            PlayerSnapshot prev = _localSnapshot;
            _localSnapshot = null;
            _activeRecoveryCachePath = null;
            HasActiveSnapshot = false;

            if (!string.IsNullOrEmpty(cachedPath))
            {
                TryDeleteRecoveryCacheFile(cachedPath);
            }
            else if (prev != null)
            {
                TryDeleteRecoveryCacheFile(GetRecoveryCachePath(prev.PlayerName, prev.PlayerId));
            }
        }

        internal static string BuildSafeSnapshotKey(string playerName, long playerId)
        {
            string raw = playerName ?? string.Empty;
            var chars = new char[Math.Min(raw.Length, 32)];
            int len = 0;
            for (int i = 0; i < raw.Length && len < chars.Length; i++)
            {
                char c = raw[i];
                if ((c >= 'a' && c <= 'z') ||
                    (c >= 'A' && c <= 'Z') ||
                    (c >= '0' && c <= '9') ||
                    c == '-' ||
                    c == '_')
                {
                    chars[len++] = c;
                }
                else
                {
                    chars[len++] = '_';
                }
            }

            string sanitized = new string(chars, 0, len).Trim('_');
            if (string.IsNullOrEmpty(sanitized))
            {
                sanitized = "viking";
            }

            return playerId != 0L
                ? sanitized + "_" + playerId.ToString(CultureInfo.InvariantCulture)
                : sanitized;
        }

        private static string GetRecoveryCachePath(string playerName, long playerId)
        {
            string safeKey = BuildSafeSnapshotKey(playerName, playerId);
            return Path.Combine(SnapshotsDirectory, $"snapshot_{safeKey}.json");
        }

        private static string BuildItemFallbackKey(ItemDrop.ItemData item)
        {
            int slotKey = (item.m_gridPos.y << 16) | (item.m_gridPos.x & 0xFFFF);
            string sharedName = item.m_shared != null ? (item.m_shared.m_name ?? string.Empty) : string.Empty;
            return slotKey.ToString(CultureInfo.InvariantCulture) + "|" + sharedName;
        }

        internal static string SerializeRecoverySnapshotToJson(PlayerSnapshot snap)
        {
            if (snap == null)
            {
                return string.Empty;
            }

            string invBase64 = snap.InventoryData != null && snap.InventoryData.Length > 0
                ? Convert.ToBase64String(snap.InventoryData)
                : string.Empty;
            string escapedName = EscapeJsonString(snap.PlayerName ?? string.Empty);

            var foodSb = new StringBuilder();
            if (snap.Foods != null && snap.Foods.Count > 0)
            {
                for (int i = 0; i < snap.Foods.Count; i++)
                {
                    SavedFoodEntry f = snap.Foods[i];
                    if (i > 0)
                    {
                        foodSb.Append(';');
                    }

                    foodSb.Append(EscapeJsonString(f.PrefabName ?? string.Empty).Replace(";", string.Empty).Replace("|", string.Empty));
                    foodSb.Append('|');
                    foodSb.Append(f.RemainingTime.ToString("F2", CultureInfo.InvariantCulture));
                    foodSb.Append('|');
                    foodSb.Append(f.Health.ToString("F2", CultureInfo.InvariantCulture));
                    foodSb.Append('|');
                    foodSb.Append(f.Stamina.ToString("F2", CultureInfo.InvariantCulture));
                    foodSb.Append('|');
                    foodSb.Append(f.Eitr.ToString("F2", CultureInfo.InvariantCulture));
                }
            }

            return string.Format(
                CultureInfo.InvariantCulture,
                "{{\"savedUtcTicks\":{0},\"worldUid\":{1},\"playerId\":{2},\"playerName\":\"{3}\",\"x\":{4:F3},\"y\":{5:F3},\"z\":{6:F3},\"qx\":{7:F5},\"qy\":{8:F5},\"qz\":{9:F5},\"qw\":{10:F5},\"hp\":{11:F2},\"maxHp\":{12:F2},\"stam\":{13:F2},\"maxStam\":{14:F2},\"eitr\":{15:F2},\"maxEitr\":{16:F2},\"wasPvpEnabled\":{17},\"pvp\":{17},\"publicRefPos\":{18},\"foodsCsv\":\"{19}\",\"inventoryBase64\":\"{20}\"}}",
                snap.SavedUtcTicks,
                snap.WorldUid,
                snap.PlayerId,
                escapedName,
                snap.Position.x,
                snap.Position.y,
                snap.Position.z,
                snap.Rotation.x,
                snap.Rotation.y,
                snap.Rotation.z,
                snap.Rotation.w,
                snap.Health,
                snap.MaxHealth,
                snap.Stamina,
                snap.MaxStamina,
                snap.Eitr,
                snap.MaxEitr,
                snap.WasPvpEnabled ? "true" : "false",
                snap.PublicRefPosition ? "true" : "false",
                foodSb.ToString(),
                invBase64);
        }

        internal static bool IsSnapshotStale(long savedUtcTicks, long nowUtcTicks)
        {
            return savedUtcTicks > 0L && (nowUtcTicks - savedUtcTicks) > MaxRecoverySnapshotAgeTicks;
        }

        internal static bool TryDeserializeRecoverySnapshotFromJson(string json, out PlayerSnapshot snap)
        {
            snap = null;
            if (string.IsNullOrWhiteSpace(json))
            {
                return false;
            }

            if (!TryExtractJsonLong(json, "playerId", out long playerId) ||
                !TryExtractJsonFloat(json, "x", out float x) ||
                !TryExtractJsonFloat(json, "y", out float y) ||
                !TryExtractJsonFloat(json, "z", out float z))
            {
                return false;
            }

            TryExtractJsonLong(json, "savedUtcTicks", out long savedUtcTicks);
            TryExtractJsonLong(json, "worldUid", out long worldUid);
            TryExtractJsonString(json, "playerName", out string rawName);
            TryExtractJsonFloat(json, "qx", out float qx);
            TryExtractJsonFloat(json, "qy", out float qy);
            TryExtractJsonFloat(json, "qz", out float qz);
            if (!TryExtractJsonFloat(json, "qw", out float qw))
            {
                qw = 1f;
            }

            Quaternion rot = new Quaternion(qx, qy, qz, qw);
            if (rot.x == 0f && rot.y == 0f && rot.z == 0f && rot.w == 0f)
            {
                rot = Quaternion.identity;
            }

            TryExtractJsonFloat(json, "hp", out float hp);
            TryExtractJsonFloat(json, "maxHp", out float maxHp);
            TryExtractJsonFloat(json, "stam", out float stam);
            TryExtractJsonFloat(json, "maxStam", out float maxStam);
            TryExtractJsonFloat(json, "eitr", out float eitr);
            TryExtractJsonFloat(json, "maxEitr", out float maxEitr);
            bool wasPvpEnabled;
            if (!TryExtractJsonBool(json, "wasPvpEnabled", out wasPvpEnabled))
            {
                TryExtractJsonBool(json, "pvp", out wasPvpEnabled);
            }

            TryExtractJsonBool(json, "publicRefPos", out bool publicRefPos);

            byte[] inventoryData = null;
            if (TryExtractJsonString(json, "inventoryBase64", out string invBase64) &&
                !string.IsNullOrEmpty(invBase64))
            {
                try
                {
                    inventoryData = Convert.FromBase64String(invBase64);
                }
                catch (FormatException)
                {
                    inventoryData = null;
                }
            }

            var foods = new List<SavedFoodEntry>();
            if (TryExtractJsonString(json, "foodsCsv", out string foodsCsv) &&
                !string.IsNullOrEmpty(foodsCsv))
            {
                string[] entries = foodsCsv.Split(';');
                for (int i = 0; i < entries.Length; i++)
                {
                    string[] parts = entries[i].Split('|');
                    if (parts.Length < 5)
                    {
                        continue;
                    }

                    if (float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float time) &&
                        float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float fHp) &&
                        float.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float fStam) &&
                        float.TryParse(parts[4], NumberStyles.Float, CultureInfo.InvariantCulture, out float fEitr))
                    {
                        foods.Add(new SavedFoodEntry
                        {
                            PrefabName = UnescapeJsonString(parts[0]),
                            RemainingTime = time,
                            Health = fHp,
                            Stamina = fStam,
                            Eitr = fEitr
                        });
                    }
                }
            }

            snap = new PlayerSnapshot
            {
                SavedUtcTicks = savedUtcTicks,
                WorldUid = worldUid,
                PlayerId = playerId,
                PlayerName = UnescapeJsonString(rawName ?? string.Empty),
                Position = new Vector3(x, y, z),
                Rotation = rot,
                Health = hp,
                MaxHealth = maxHp,
                Stamina = stam,
                MaxStamina = maxStam,
                Eitr = eitr,
                MaxEitr = maxEitr,
                WasPvpEnabled = wasPvpEnabled,
                PublicRefPosition = publicRefPos,
                Foods = foods,
                InventoryData = inventoryData
            };

            return true;
        }

        private static void TryArchiveOrDeleteStaleSnapshotFile(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                {
                    return;
                }

                string archivedPath = path + ".stale";
                if (File.Exists(archivedPath))
                {
                    File.Delete(archivedPath);
                }

                File.Move(path, archivedPath);
            }
            catch (Exception)
            {
                TryDeleteRecoveryCacheFile(path);
            }
        }

        private static void TryWriteRecoveryCache(PlayerSnapshot snap)
        {
            try
            {
                string path = GetRecoveryCachePath(snap.PlayerName, snap.PlayerId);
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                string json = SerializeRecoverySnapshotToJson(snap);
                string tmpPath = path + ".tmp";
                File.WriteAllText(tmpPath, json);

                if (File.Exists(path))
                {
                    File.Delete(path);
                }

                File.Move(tmpPath, path);
                _activeRecoveryCachePath = path;
            }
            catch (Exception ex)
            {
                Jotunn.Logger.LogWarning(
                    $"[ValheimFlood.CharacterSnapshotService] Unable to write snapshot recovery cache: {ex.Message}");
            }
        }

        private static void TryDeleteRecoveryCacheFile(string path)
        {
            try
            {
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                {
                    File.Delete(path);
                }

                string tmpPath = !string.IsNullOrEmpty(path) ? path + ".tmp" : null;
                if (!string.IsNullOrEmpty(tmpPath) && File.Exists(tmpPath))
                {
                    File.Delete(tmpPath);
                }
            }
            catch (Exception ex)
            {
                Jotunn.Logger.LogWarning(
                    $"[ValheimFlood.CharacterSnapshotService] Unable to remove snapshot recovery cache: {ex.Message}");
            }
        }

        private static string EscapeJsonString(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            return value
                .Replace("\\", "\\\\")
                .Replace("\"", "\\\"")
                .Replace("\r", " ")
                .Replace("\n", " ");
        }

        private static string UnescapeJsonString(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            return value
                .Replace("\\\"", "\"")
                .Replace("\\\\", "\\");
        }

        private static bool TryExtractJsonString(string json, string key, out string value)
        {
            value = string.Empty;
            System.Text.RegularExpressions.Match m = Regex.Match(json, $"\"{key}\"\\s*:\\s*\"((?:\\\\.|[^\"\\\\])*)\"");
            if (!m.Success)
            {
                return false;
            }

            value = m.Groups[1].Value;
            return true;
        }

        private static bool TryExtractJsonLong(string json, string key, out long value)
        {
            value = 0L;
            System.Text.RegularExpressions.Match m = Regex.Match(json, $"\"{key}\"\\s*:\\s*(-?\\d+)");
            return m.Success && long.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }

        private static bool TryExtractJsonFloat(string json, string key, out float value)
        {
            value = 0f;
            System.Text.RegularExpressions.Match m = Regex.Match(json, $"\"{key}\"\\s*:\\s*(-?\\d+(?:\\.\\d+)?(?:[eE][+-]?\\d+)?)");
            return m.Success &&
                   float.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
                   !float.IsNaN(value) &&
                   !float.IsInfinity(value);
        }

        private static bool TryExtractJsonBool(string json, string key, out bool value)
        {
            value = false;
            System.Text.RegularExpressions.Match m = Regex.Match(json, $"\"{key}\"\\s*:\\s*(true|false)", RegexOptions.IgnoreCase);
            return m.Success && bool.TryParse(m.Groups[1].Value, out value);
        }
    }
}
