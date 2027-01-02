using System;
using System.Collections.Generic;
using HarmonyLib;
using Jotunn.Managers;
using Splatform;
using UnityEngine;
using ValheimFlood.Core;
using ValheimFlood.Match;

namespace ValheimFlood.Combat
{
    /// <summary>
    /// Handles Build Phase piece placement/dismantling rules, build-bay bounds,
    /// zero-encumbrance Hammer placement (m_noPlacementCost), strict 9-piece catalog whitelisting,
    /// multiplayer server-authoritative piece registration/dismantle RPC dispatch,
    /// temporary kit granting, remote consumable delivery, and Haldor Shop item delivery.
    /// </summary>
    [HarmonyPatch]
    public static class FloodBuildAndShopService
    {
        public const string TempItemCustomDataKey = "vf_temp_item";

        private static bool _isFloodBuildActive;
        private static bool _buildNoPlacementCostActive;

        public static bool IsFloodBuildActive
        {
            get => _isFloodBuildActive;
            set
            {
                bool wasActive = _isFloodBuildActive;
                _isFloodBuildActive = value;
                if (wasActive && !value)
                {
                    ClearBuildNoPlacementCost(!GUIManager.IsHeadless() ? Player.m_localPlayer : null);
                }
            }
        }

        public static bool IsBuildNoPlacementCostActive => _buildNoPlacementCostActive;
        public static int LocalTeamId { get; set; }

        public static Func<int, Vector3, bool> BuildBayCheck;
        public static Func<string, int, int, bool> TryChargePieceBuild;
        public static Action<string, int, int> OnPieceDismantledRefund;
        public static Func<int, string, Vector3, int> OnRaftPieceRegistered;
        public static Action<int> OnRaftPieceDismantled;

        /// <summary>
        /// Optional cost override wired by match config; falls back to DefaultPieceCosts.
        /// </summary>
        public static Func<string, int> PieceCostResolver;

        /// <summary>
        /// Optional shop catalog lookup wired by match config; falls back to DefaultShopCatalog.
        /// </summary>
        public static Func<string, ShopItemSpec> ShopItemResolver;

        /// <summary>
        /// Optional canonical peer ID resolver; falls back to Valheim 1.0 PlatformUserID.
        /// </summary>
        public static Func<string> LocalPeerIdResolver;

        private static readonly Dictionary<string, int> DefaultPieceCosts =
            new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                { "wood_floor", 40 },
                { "wood_floor_1x1", 25 },
                { "wood_wall", 30 },
                { "wood_wall_half", 20 },
                { "wood_logwall", 65 },
                { "wood_beam", 20 },
                { "wood_beam_45", 20 },
                { "wood_pole", 20 },
                { "wood_pole2", 20 },
                { "wood_stair", 35 },
                { "darkwood_wall", 95 },
                { "darkwood_floor", 90 },
                { "stone_wall_2x1", 140 },
                { "stone_wall_4x2", 200 },
                { "stone_floor_2x2", 140 },
                { "blackmarble_floor", 180 },
                { "blackmarble_2x2x2", 180 },
                { "piece_shieldgenerator", 320 },
                { "piece_turret", 360 }
            };

        private static readonly Dictionary<string, string> DefaultShopIdToPrefab =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "bow_crude", "Bow" },
                { "bow_huntsman", "BowHuntsman" },
                { "bow_draugr", "BowDraugrFang" },
                { "crossbow_arbalest", "CrossbowArbalest" },
                { "staff_fireball", "StaffFireball" },
                { "axe_bronze", "AxeBronze" },
                { "spear_harpoon", "SpearChitin" },
                { "bomb_lava_refill", "BombLava" },
                { "bomb_ooze", "BombOoze" }
            };

        private struct PlacePieceState
        {
            public bool Tracked;
            public string PrefabName;
            public Vector3 Position;
            public int TeamId;
            public int CostGold;
            public int PriorPieceCount;
        }

        private struct RemovePieceState
        {
            public bool Tracked;
            public int PieceId;
            public ZDOID ZdoId;
            public string PrefabName;
            public int OwnerTeam;
            public int CostGold;
        }

        public static void Reset()
        {
            _isFloodBuildActive = false;
            ClearBuildNoPlacementCost(!GUIManager.IsHeadless() ? Player.m_localPlayer : null);
            LocalTeamId = 0;
        }

        public static void ClearBuildNoPlacementCost(Player player)
        {
            _buildNoPlacementCostActive = false;

            if (player != null)
            {
                player.m_noPlacementCost = false;
                return;
            }

            if (!GUIManager.IsHeadless() && Player.m_localPlayer != null)
            {
                Player.m_localPlayer.m_noPlacementCost = false;
            }
        }

        public static int GetPieceCostGold(string prefabName)
        {
            string clean = CleanPrefabName(prefabName);
            if (string.IsNullOrEmpty(clean))
            {
                return 30;
            }

            if (PieceCostResolver != null)
            {
                int resolved = PieceCostResolver(clean);
                if (resolved >= 0)
                {
                    return resolved;
                }
            }

            if (FloodCatalog.TryGetRaftPiece(clean, out RaftPieceSpec catalogSpec))
            {
                return catalogSpec.CostGold;
            }

            if (DefaultPieceCosts.TryGetValue(clean, out int cost))
            {
                return cost;
            }

            return 30;
        }

        public static bool IsTemporaryMatchItem(ItemDrop.ItemData item)
        {
            return item != null &&
                   item.m_customData != null &&
                   item.m_customData.ContainsKey(TempItemCustomDataKey);
        }

        /// <summary>
        /// Verifies that <paramref name="prefabName"/> resolves to a real prefab in
        /// <see cref="ObjectDB.instance"/> before creating or equipping starter kits and armor.
        /// </summary>
        public static bool TryValidateItemPrefab(string prefabName, out GameObject prefab)
        {
            prefab = null;
            if (string.IsNullOrWhiteSpace(prefabName) || ObjectDB.instance == null)
            {
                return false;
            }

            string clean = CleanPrefabName(prefabName);
            if (string.IsNullOrEmpty(clean))
            {
                return false;
            }

            prefab = ObjectDB.instance.GetItemPrefab(clean);
            return prefab != null;
        }

        private static bool TryEquipVerifiedTempItem(Player player, ItemDrop.ItemData item, string prefabName)
        {
            if (player == null || item == null || !TryValidateItemPrefab(prefabName, out _))
            {
                return false;
            }

            return player.EquipItem(item, false);
        }

        public static void GrantBuildStarterKit(Player player)
        {
            if (player == null || ObjectDB.instance == null)
            {
                return;
            }

            Inventory inv = player.GetInventory();
            if (inv == null)
            {
                return;
            }

            StripTemporaryMatchItems(player);

            // FL-3: Zero-encumbrance Build Phase — grant ONLY Hammer and enable m_noPlacementCost.
            ItemDrop.ItemData hammer = CreateAndAddTempItem(inv, "Hammer", 1, new Vector2i(0, 0));
            if (hammer != null)
            {
                TryEquipVerifiedTempItem(player, hammer, "Hammer");
            }

            player.m_noPlacementCost = true;
            _buildNoPlacementCostActive = true;

            player.m_visEquipment?.UpdateEquipmentVisuals();
        }

        public static void GrantFightStarterKit(Player player, FloodGameMode mode, HashSet<string> unlockedShopIds)
        {
            if (player == null || ObjectDB.instance == null)
            {
                return;
            }

            ClearBuildNoPlacementCost(player);

            Inventory inv = player.GetInventory();
            if (inv == null)
            {
                return;
            }

            StripTemporaryMatchItems(player);

            var grantedPrefabs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (mode == FloodGameMode.DrakkarWars)
            {
                ItemDrop.ItemData bow = CreateAndAddTempItem(inv, "BowHuntsman", 1, new Vector2i(0, 0));
                if (bow != null)
                {
                    grantedPrefabs.Add("BowHuntsman");
                }

                ItemDrop.ItemData harpoon = CreateAndAddTempItem(inv, "SpearChitin", 1, new Vector2i(1, 0));
                if (harpoon != null)
                {
                    grantedPrefabs.Add("SpearChitin");
                }

                ItemDrop.ItemData sword = CreateAndAddTempItem(inv, "SwordSilver", 1, new Vector2i(2, 0));
                if (sword != null)
                {
                    grantedPrefabs.Add("SwordSilver");
                    TryEquipVerifiedTempItem(player, sword, "SwordSilver");
                }

                ItemDrop.ItemData shield = CreateAndAddTempItem(inv, "ShieldBanded", 1, new Vector2i(3, 0));
                if (shield != null)
                {
                    grantedPrefabs.Add("ShieldBanded");
                    TryEquipVerifiedTempItem(player, shield, "ShieldBanded");
                }

                CreateAndAddTempItem(inv, "ArrowIron", 100);
                CreateAndAddTempItem(inv, "ArrowIron", 100);
                CreateAndAddTempItem(inv, "BombSiege", 10);
            }
            else
            {
                ItemDrop.ItemData bow = CreateAndAddTempItem(inv, "Bow", 1, new Vector2i(0, 0));
                if (bow != null)
                {
                    grantedPrefabs.Add("Bow");
                    TryEquipVerifiedTempItem(player, bow, "Bow");
                }

                CreateAndAddTempItem(inv, "ArrowWood", 100);
                CreateAndAddTempItem(inv, "ArrowWood", 100);
            }

            if (unlockedShopIds != null)
            {
                foreach (string shopId in unlockedShopIds)
                {
                    if (string.IsNullOrEmpty(shopId))
                    {
                        continue;
                    }

                    ShopItemSpec spec = ShopItemResolver != null ? ShopItemResolver(shopId) : null;
                    if (spec == null)
                    {
                        FloodCatalog.TryGetShopItem(shopId, out spec);
                    }

                    string prefabName = spec != null && !string.IsNullOrEmpty(spec.PrefabName)
                        ? spec.PrefabName
                        : ResolveDefaultShopPrefab(shopId);

                    if (string.IsNullOrEmpty(prefabName) || !TryValidateItemPrefab(prefabName, out _))
                    {
                        continue;
                    }

                    bool isConsumable = spec != null ? spec.IsConsumable : IsConsumablePrefab(prefabName);
                    if (!isConsumable && grantedPrefabs.Contains(prefabName))
                    {
                        continue;
                    }

                    int stack = isConsumable && spec != null && spec.AmmoCount > 0
                        ? spec.AmmoCount
                        : GetDefaultGrantStack(prefabName);
                    ItemDrop.ItemData granted = CreateAndAddTempItem(inv, prefabName, stack);
                    if (granted != null)
                    {
                        grantedPrefabs.Add(prefabName);
                        if (spec != null && !string.IsNullOrEmpty(spec.AmmoPrefab))
                        {
                            CreateAndAddTempItem(inv, spec.AmmoPrefab, spec.AmmoCount > 0 ? spec.AmmoCount : 100);
                        }
                        else
                        {
                            GrantMatchingAmmo(inv, prefabName);
                        }
                    }
                }
            }

            player.m_visEquipment?.UpdateEquipmentVisuals();
        }

        public static bool GrantSingleShopItem(Player player, ShopItemSpec spec)
        {
            if (player == null || spec == null || ObjectDB.instance == null)
            {
                return false;
            }

            Inventory inv = player.GetInventory();
            if (inv == null)
            {
                return false;
            }

            string prefabName = !string.IsNullOrEmpty(spec.PrefabName)
                ? spec.PrefabName
                : ResolveDefaultShopPrefab(spec.ItemId);

            if (string.IsNullOrEmpty(prefabName) || !TryValidateItemPrefab(prefabName, out _))
            {
                return false;
            }

            int stack = spec.IsConsumable && spec.AmmoCount > 0
                ? spec.AmmoCount
                : GetDefaultGrantStack(prefabName);
            ItemDrop.ItemData granted = CreateAndAddTempItem(inv, prefabName, stack);
            if (granted == null)
            {
                return false;
            }

            if (!string.IsNullOrEmpty(spec.AmmoPrefab))
            {
                CreateAndAddTempItem(inv, spec.AmmoPrefab, spec.AmmoCount > 0 ? spec.AmmoCount : 100);
            }
            else
            {
                GrantMatchingAmmo(inv, prefabName);
            }

            player.m_visEquipment?.UpdateEquipmentVisuals();
            return true;
        }

        /// <summary>
        /// FL-5: Delivers server-approved temporary consumables (e.g., BombOoze, BombLava) into
        /// Player.m_localPlayer's inventory cleanly on both listen-host and remote clients.
        /// </summary>
        public static void GrantConsumableLocal(string prefabName, int quantity)
        {
            if (GUIManager.IsHeadless() || string.IsNullOrWhiteSpace(prefabName) || quantity <= 0)
            {
                return;
            }

            Player local = Player.m_localPlayer;
            if (local == null || ObjectDB.instance == null)
            {
                return;
            }

            Inventory inv = local.GetInventory();
            if (inv == null)
            {
                return;
            }

            string clean = CleanPrefabName(prefabName);
            if (!TryValidateItemPrefab(clean, out GameObject prefab))
            {
                return;
            }

            ItemDrop drop = prefab.GetComponent<ItemDrop>();
            if (drop == null || drop.m_itemData == null)
            {
                return;
            }

            int maxStack = drop.m_itemData.m_shared != null && drop.m_itemData.m_shared.m_maxStackSize > 0
                ? drop.m_itemData.m_shared.m_maxStackSize
                : 1;

            int remaining = Math.Min(quantity, 100);
            bool anyGranted = false;
            while (remaining > 0)
            {
                int chunk = Math.Min(remaining, maxStack);
                ItemDrop.ItemData added = CreateAndAddTempItem(inv, clean, chunk);
                if (added == null)
                {
                    break;
                }

                anyGranted = true;
                remaining -= chunk;
            }

            if (anyGranted)
            {
                local.m_visEquipment?.UpdateEquipmentVisuals();
            }
        }

        public static void StripTemporaryMatchItems(Player player)
        {
            ClearBuildNoPlacementCost(player);

            if (player == null)
            {
                return;
            }

            Inventory inv = player.GetInventory();
            if (inv == null)
            {
                return;
            }

            List<ItemDrop.ItemData> allItems = inv.GetAllItems();
            if (allItems == null || allItems.Count == 0)
            {
                return;
            }

            List<ItemDrop.ItemData> toRemove = null;
            for (int i = 0; i < allItems.Count; i++)
            {
                ItemDrop.ItemData item = allItems[i];
                if (IsTemporaryMatchItem(item))
                {
                    if (toRemove == null)
                    {
                        toRemove = new List<ItemDrop.ItemData>(8);
                    }

                    toRemove.Add(item);
                }
            }

            if (toRemove == null)
            {
                return;
            }

            for (int i = 0; i < toRemove.Count; i++)
            {
                ItemDrop.ItemData item = toRemove[i];
                if (player.IsItemEquiped(item))
                {
                    player.UnequipItem(item, false);
                }

                inv.RemoveItem(item);
            }

            player.m_visEquipment?.UpdateEquipmentVisuals();
        }

        // -----------------------------------------------------------------
        // Harmony Patches — Build Phase Placement & Dismantle Governance
        // -----------------------------------------------------------------

        [HarmonyPatch(
            typeof(Player),
            nameof(Player.PlacePiece),
            new[] { typeof(Piece), typeof(Vector3), typeof(Quaternion), typeof(bool), typeof(bool) })]
        [HarmonyPrefix]
        private static bool Player_PlacePiece_Prefix(
            Player __instance,
            Piece piece,
            Vector3 pos,
            Quaternion rot,
            bool doAttack,
            bool cheated,
            ref PlacePieceState __state)
        {
            __state = default;

            if (!IsFloodBuildActive && !FloodDamageFirewall.IsMatchActive)
            {
                return true;
            }

            if (__instance == null || piece == null)
            {
                return true;
            }

            if (!IsFloodBuildActive)
            {
                __instance.Message(
                    MessageHud.MessageType.Center,
                    "Raft building is only allowed during Build Phase!",
                    0,
                    null,
                    false);
                return false;
            }

            // FL-3: Strict 11-piece FloodCatalog whitelist so m_noPlacementCost cannot place arbitrary prefabs.
            string prefabName = CleanPrefabName(piece.gameObject != null ? piece.gameObject.name : piece.m_name);
            if (!FloodCatalog.TryGetRaftPiece(prefabName, out RaftPieceSpec catalogSpec))
            {
                __instance.Message(
                    MessageHud.MessageType.Center,
                    "Only the 11 Flood Raft pieces can be built in this bay!",
                    0,
                    null,
                    false);
                return false;
            }

            int teamId = LocalTeamId;
            if (BuildBayCheck != null && !BuildBayCheck(teamId, pos))
            {
                __instance.Message(
                    MessageHud.MessageType.Center,
                    "Place pieces inside your team's dry-dock build bay!",
                    0,
                    null,
                    false);
                return false;
            }

            int costGold = GetPieceCostGold(catalogSpec.PrefabName);

            // Offline/unit fallback when ZNet is unavailable; networked matches validate & charge authoritatively
            // inside FloodRpcBus.SendRegisterPieceReq -> server registration handler so host & clients share one path.
            if (ZNet.instance == null && TryChargePieceBuild != null)
            {
                string peerId = ResolveLocalPeerId();
                if (!TryChargePieceBuild(peerId, teamId, costGold))
                {
                    __instance.Message(
                        MessageHud.MessageType.Center,
                        $"Cannot place {catalogSpec.PrefabName}: insufficient Gold ({costGold}g) or piece limit reached!",
                        0,
                        null,
                        false);
                    return false;
                }
            }

            __state = new PlacePieceState
            {
                Tracked = true,
                PrefabName = catalogSpec.PrefabName,
                Position = pos,
                TeamId = teamId,
                CostGold = costGold,
                PriorPieceCount = Piece.s_allPieces != null ? Piece.s_allPieces.Count : 0
            };

            return true;
        }

        [HarmonyPatch(
            typeof(Player),
            nameof(Player.PlacePiece),
            new[] { typeof(Piece), typeof(Vector3), typeof(Quaternion), typeof(bool), typeof(bool) })]
        [HarmonyPostfix]
        private static void Player_PlacePiece_Postfix(
            Player __instance,
            Piece piece,
            Vector3 pos,
            Quaternion rot,
            bool doAttack,
            bool cheated,
            PlacePieceState __state)
        {
            if (!__state.Tracked)
            {
                return;
            }

            Piece spawned = FindRecentlyPlacedPiece(__state.PrefabName, __state.Position, __state.PriorPieceCount);
            if (spawned == null)
            {
                return;
            }

            // Optimistic WearNTear protection on both server and remote clients.
            WearNTear wnt = spawned.GetComponent<WearNTear>();
            if (wnt != null)
            {
                wnt.m_noSupportWear = true;
                wnt.m_noRoofWear = true;
                wnt.m_support = 100f;
            }

            ZNetView nview = spawned.m_nview != null ? spawned.m_nview : spawned.GetComponent<ZNetView>();
            ZDO zdo = nview != null && nview.IsValid() ? nview.GetZDO() : null;

            if (zdo != null)
            {
                zdo.Persistent = false;
                zdo.Set(FloodZdoKeys.RoundPiece, true);
                zdo.Set(FloodZdoKeys.RaftPiece, true);
                zdo.Set(FloodZdoKeys.OwnerTeam, __state.TeamId);

                if (ZNet.instance != null)
                {
                    // FL-1: Unified server-authoritative registration path for BOTH remote clients and listen-host.
                    // On remote clients this sends VF_RegisterPieceReq; on listen-host it invokes the exact same
                    // server registration handler directly.
                    FloodRpcBus.SendRegisterPieceReq(zdo.m_uid, __state.PrefabName, spawned.transform.position);
                    return;
                }
            }

            // Offline fallback when ZNet is not initialized.
            int pieceId = OnRaftPieceRegistered != null
                ? OnRaftPieceRegistered(__state.TeamId, __state.PrefabName, spawned.transform.position)
                : 0;

            if (zdo != null)
            {
                zdo.Set(FloodZdoKeys.PieceId, pieceId);
            }
        }

        [HarmonyPatch(typeof(Player), nameof(Player.RemovePiece), new Type[0])]
        [HarmonyPrefix]
        private static bool Player_RemovePiece_Prefix(
            Player __instance,
            ref bool __result,
            ref RemovePieceState __state)
        {
            __state = default;

            if (!IsFloodBuildActive && !FloodDamageFirewall.IsMatchActive)
            {
                return true;
            }

            if (__instance == null)
            {
                return true;
            }

            Piece hovered = __instance.GetHoveringPiece();
            if (hovered == null)
            {
                return true;
            }

            ZNetView nview = hovered.m_nview != null ? hovered.m_nview : hovered.GetComponent<ZNetView>();
            ZDO zdo = nview != null && nview.IsValid() ? nview.GetZDO() : null;

            if (zdo != null)
            {
                if (zdo.GetBool(FloodZdoKeys.BasinStatic, false) ||
                    zdo.GetBool(FloodZdoKeys.DockScaffold, false) ||
                    zdo.GetInt(FloodZdoKeys.ShipTeam, 0) != 0 ||
                    zdo.GetBool(FloodZdoKeys.ShipCatapult, false) ||
                    zdo.GetBool(FloodZdoKeys.PowderKeg, false) ||
                    zdo.GetBool(FloodZdoKeys.FlotsamCrate, false))
                {
                    __result = false;
                    return false;
                }
            }

            if (!IsFloodBuildActive)
            {
                __instance.Message(
                    MessageHud.MessageType.Center,
                    "Dismantling is disabled after Build Phase!",
                    0,
                    null,
                    false);
                __result = false;
                return false;
            }

            if (zdo == null || !zdo.GetBool(FloodZdoKeys.RaftPiece, false))
            {
                __result = false;
                return false;
            }

            int ownerTeam = zdo.GetInt(FloodZdoKeys.OwnerTeam, 0);
            if (LocalTeamId > 0 && ownerTeam > 0 && ownerTeam != LocalTeamId)
            {
                __instance.Message(
                    MessageHud.MessageType.Center,
                    "You can only dismantle your own team's raft pieces!",
                    0,
                    null,
                    false);
                __result = false;
                return false;
            }

            string prefabName = CleanPrefabName(hovered.gameObject != null ? hovered.gameObject.name : hovered.m_name);
            __state = new RemovePieceState
            {
                Tracked = true,
                PieceId = zdo.GetInt(FloodZdoKeys.PieceId, 0),
                ZdoId = zdo.m_uid,
                PrefabName = prefabName,
                OwnerTeam = ownerTeam > 0 ? ownerTeam : LocalTeamId,
                CostGold = GetPieceCostGold(prefabName)
            };

            return true;
        }

        [HarmonyPatch(typeof(Player), nameof(Player.RemovePiece), new Type[0])]
        [HarmonyPostfix]
        private static void Player_RemovePiece_Postfix(
            Player __instance,
            bool __result,
            RemovePieceState __state)
        {
            if (!__result || !__state.Tracked)
            {
                return;
            }

            if (ZNet.instance != null)
            {
                // FL-1: Unified server-authoritative dismantle & refund dispatch for remote clients and listen-host.
                FloodRpcBus.SendDismantlePieceReq(__state.PieceId, __state.ZdoId, __state.PrefabName);
                return;
            }

            string peerId = ResolveLocalPeerId();
            OnPieceDismantledRefund?.Invoke(peerId, __state.OwnerTeam, __state.CostGold);

            if (__state.PieceId > 0)
            {
                OnRaftPieceDismantled?.Invoke(__state.PieceId);
            }
        }

        [HarmonyPatch(
            typeof(Humanoid),
            nameof(Humanoid.DropItem),
            new[] { typeof(Inventory), typeof(ItemDrop.ItemData), typeof(int) })]
        [HarmonyPrefix]
        private static bool Humanoid_DropItem_Prefix(
            Humanoid __instance,
            ItemDrop.ItemData item,
            ref bool __result)
        {
            if ((IsFloodBuildActive || FloodDamageFirewall.IsMatchActive) &&
                __instance is Player &&
                IsTemporaryMatchItem(item))
            {
                __result = false;
                return false;
            }

            return true;
        }

        // -----------------------------------------------------------------
        // Internal Helpers
        // -----------------------------------------------------------------

        private static Piece FindRecentlyPlacedPiece(string prefabName, Vector3 pos, int priorCount)
        {
            List<Piece> pieces = Piece.s_allPieces;
            if (pieces == null || pieces.Count == 0)
            {
                return null;
            }

            Piece best = null;
            float bestDistSq = 1.0f;
            int minIndex = Math.Max(0, priorCount - 4);

            for (int i = pieces.Count - 1; i >= minIndex; i--)
            {
                Piece candidate = pieces[i];
                if (candidate == null || candidate.gameObject == null)
                {
                    continue;
                }

                float distSq = (candidate.transform.position - pos).sqrMagnitude;
                if (distSq > bestDistSq)
                {
                    continue;
                }

                string candidateName = CleanPrefabName(candidate.gameObject.name);
                if (!string.IsNullOrEmpty(prefabName) &&
                    !string.Equals(candidateName, prefabName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                bestDistSq = distSq;
                best = candidate;
            }

            if (best != null)
            {
                return best;
            }

            // Fallback scan near target position if priorCount shifted.
            for (int i = pieces.Count - 1; i >= 0; i--)
            {
                Piece candidate = pieces[i];
                if (candidate == null)
                {
                    continue;
                }

                float distSq = (candidate.transform.position - pos).sqrMagnitude;
                if (distSq <= 0.25f)
                {
                    return candidate;
                }
            }

            return null;
        }

        private static ItemDrop.ItemData CreateAndAddTempItem(
            Inventory inv,
            string prefabName,
            int stack,
            Vector2i? preferredSlot = null)
        {
            if (inv == null || !TryValidateItemPrefab(prefabName, out GameObject prefab))
            {
                return null;
            }

            ItemDrop drop = prefab.GetComponent<ItemDrop>();
            if (drop == null || drop.m_itemData == null)
            {
                return null;
            }

            ItemDrop.ItemData clone = drop.m_itemData.Clone();
            clone.m_dropPrefab = prefab;
            clone.m_quality = 1;

            int maxStack = clone.m_shared != null && clone.m_shared.m_maxStackSize > 0
                ? clone.m_shared.m_maxStackSize
                : 1;
            clone.m_stack = Mathf.Clamp(stack, 1, maxStack);

            if (clone.m_shared != null && clone.m_shared.m_maxDurability > 0f)
            {
                clone.m_durability = clone.m_shared.m_maxDurability;
            }

            if (clone.m_customData == null)
            {
                clone.m_customData = new Dictionary<string, string>();
            }

            clone.m_customData[TempItemCustomDataKey] = "1";

            bool added;
            if (preferredSlot.HasValue)
            {
                added = inv.AddItem(clone, preferredSlot.Value);
                if (!added)
                {
                    added = inv.AddItem(clone);
                }
            }
            else
            {
                added = inv.AddItem(clone);
            }

            return added ? clone : null;
        }

        private static void GrantMatchingAmmo(Inventory inv, string weaponPrefabName)
        {
            if (inv == null || string.IsNullOrEmpty(weaponPrefabName))
            {
                return;
            }

            if (string.Equals(weaponPrefabName, "Bow", StringComparison.OrdinalIgnoreCase))
            {
                CreateAndAddTempItem(inv, "ArrowWood", 100);
            }
            else if (string.Equals(weaponPrefabName, "BowHuntsman", StringComparison.OrdinalIgnoreCase))
            {
                CreateAndAddTempItem(inv, "ArrowFire", 100);
            }
            else if (string.Equals(weaponPrefabName, "BowDraugrFang", StringComparison.OrdinalIgnoreCase))
            {
                CreateAndAddTempItem(inv, "ArrowObsidian", 100);
            }
            else if (string.Equals(weaponPrefabName, "CrossbowArbalest", StringComparison.OrdinalIgnoreCase))
            {
                CreateAndAddTempItem(inv, "BoltBlackmetal", 100);
            }
        }

        private static string ResolveDefaultShopPrefab(string shopId)
        {
            if (string.IsNullOrEmpty(shopId))
            {
                return string.Empty;
            }

            if (DefaultShopIdToPrefab.TryGetValue(shopId, out string prefab))
            {
                return prefab;
            }

            return shopId;
        }

        private static bool IsConsumablePrefab(string prefabName)
        {
            return string.Equals(prefabName, "BombLava", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(prefabName, "BombOoze", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(prefabName, "BombSiege", StringComparison.OrdinalIgnoreCase);
        }

        private static int GetDefaultGrantStack(string prefabName)
        {
            if (string.Equals(prefabName, "BombOoze", StringComparison.OrdinalIgnoreCase))
            {
                return 5;
            }

            if (string.Equals(prefabName, "BombSiege", StringComparison.OrdinalIgnoreCase))
            {
                return 10;
            }

            return 1;
        }

        private static string CleanPrefabName(string rawName)
        {
            return FloodCatalog.CleanPrefabName(rawName);
        }

        private static string ResolveLocalPeerId()
        {
            if (LocalPeerIdResolver != null)
            {
                string resolved = LocalPeerIdResolver();
                if (!string.IsNullOrEmpty(resolved))
                {
                    return resolved;
                }
            }

            try
            {
                IDistributionPlatform platform = PlatformManager.DistributionPlatform;
                if (platform != null && platform.LocalUser != null)
                {
                    string platformId = platform.LocalUser.PlatformUserID.ToString();
                    if (!string.IsNullOrEmpty(platformId))
                    {
                        return FloodPeerIdHelper.NormalizePeerId(platformId);
                    }
                }
            }
            catch (Exception)
            {
                // Fallback below when platform manager is unavailable in headless/offline contexts.
            }

            if (ZNet.instance != null)
            {
                return "Peer_" + ZNet.GetUID();
            }

            return "Local";
        }
    }
}
