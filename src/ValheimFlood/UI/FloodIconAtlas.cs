#nullable disable
using System;
using System.Collections.Generic;
using Jotunn.Managers;
using UnityEngine;
using ValheimFlood.Core;

namespace ValheimFlood.UI
{
    public enum FloodIconCategory
    {
        ShopTab = 0,
        HaldorWeapon = 1,
        RaftPiece = 2,
        StarterBlueprint = 3,
        GameMode = 4,
        NavalTwist = 5,
        HudBadge = 6
    }

    public readonly struct FloodIconDescriptor
    {
        public string Key { get; }
        public int CellIndex { get; }
        public FloodIconCategory Category { get; }
        public string DisplayName { get; }

        public FloodIconDescriptor(
            string key,
            int cellIndex,
            FloodIconCategory category,
            string displayName)
        {
            Key = key;
            CellIndex = cellIndex;
            Category = category;
            DisplayName = displayName;
        }
    }

    /// <summary>
    /// Procedural 4x-SSAA 64x64 SDF/vector IMGUI icon atlas (single 512x512 RGBA32 texture, 8x8 grid)
    /// for ValheimFlood v1.2.0: shop tabs, Haldor weapons, raft build pieces, starter blueprints,
    /// all 5 game modes (including RagnarokArmada), 10 naval twists, and HUD integrity/wave badges.
    /// Strictly gated behind <see cref="GUIManager.IsHeadless"/> so dedicated servers allocate zero GPU resources,
    /// renders via <see cref="GUI.DrawTextureWithTexCoords"/> with zero per-frame GC,
    /// and never mutates vanilla <c>ItemData.m_shared.m_icons</c>.
    /// </summary>
    public static class FloodIconAtlas
    {
        public const int IconSizePx = 64;
        public const int SsaaFactor = 4;
        public const int AtlasGridColumns = 8;
        public const int AtlasGridRows = 8;
        public const int AtlasTextureSizePx = IconSizePx * AtlasGridColumns; // 512x512

        // Shop tabs & section headers (6)
        public const string KeyTabAll = "tab_all";
        public const string KeyTabWeapons = "tab_weapons";
        public const string KeyTabSiege = "tab_siege";
        public const string KeyTabUtility = "tab_utility";
        public const string KeyTabRaftPieces = "tab_raft_pieces";
        public const string KeyTabStarterBlueprints = "tab_starter_blueprints";

        // 9 Haldor Weapons / Shop Items (mapped 1:1 to FloodCatalog.AllShopItems)
        public const string KeyShopBowCrude = "shop_bow_crude";
        public const string KeyShopBowHuntsman = "shop_bow_huntsman";
        public const string KeyShopBowDraugr = "shop_bow_draugr";
        public const string KeyShopCrossbowArbalest = "shop_crossbow_arbalest";
        public const string KeyShopStaffFireball = "shop_staff_fireball";
        public const string KeyShopAxeBronze = "shop_axe_bronze";
        public const string KeyShopSpearHarpoon = "shop_spear_harpoon";
        public const string KeyShopBombLava = "shop_bomb_lava_refill";
        public const string KeyShopBombOoze = "shop_bomb_ooze";

        // 9 Raft Build Pieces (mapped 1:1 to FloodCatalog.AllRaftPieces)
        public const string KeyRaftWoodFloor = "raft_wood_floor";
        public const string KeyRaftWoodWall = "raft_wood_wall";
        public const string KeyRaftWoodLogwall = "raft_wood_logwall";
        public const string KeyRaftWoodBeam = "raft_wood_beam";
        public const string KeyRaftDarkwoodWall = "raft_darkwood_wall";
        public const string KeyRaftStoneWall = "raft_stone_wall_2x1";
        public const string KeyRaftBlackmarbleFloor = "raft_blackmarble_floor";
        public const string KeyRaftShieldGenerator = "raft_piece_shieldgenerator";
        public const string KeyRaftTurret = "raft_piece_turret";

        // 4 Starter Raft Blueprints (mapped 1:1 to StarterRaftCatalog.AllTemplates)
        public const string KeyStarterPineSkiff = "starter_pine_skiff";
        public const string KeyStarterCorewoodBarge = "starter_corewood_barge";
        public const string KeyStarterMarbleCitadel = "starter_marble_citadel";
        public const string KeyStarterEmergencyLifeRaft = "starter_emergency_liferaft";

        // 5 Game Modes (including RagnarokArmada)
        public const string KeyModeClassicFlood = "mode_classic_flood";
        public const string KeyModeTeamFlood = "mode_team_flood";
        public const string KeyModeDrakkarWars = "mode_drakkar_wars";
        public const string KeyModePracticeDockyard = "mode_practice_dockyard";
        public const string KeyModeRagnarokArmada = "mode_ragnarok_armada";

        // 10 Naval Twists & Polish Toggles
        public const string KeyTwistDynamicAudio = "twist_dynamic_audio";
        public const string KeyTwistTacticalRadar = "twist_tactical_radar";
        public const string KeyTwistStarterBlueprints = "twist_starter_blueprints";
        public const string KeyTwistAutoLifeRaft = "twist_auto_liferaft";
        public const string KeyTwistLeviathan = "twist_leviathan";
        public const string KeyTwistYardarmWinch = "twist_yardarm_winch";
        public const string KeyTwistMaelstrom = "twist_maelstrom";
        public const string KeyTwistBoilingTide = "twist_boiling_tide";
        public const string KeyTwistFlotsamGjall = "twist_flotsam_gjall";
        public const string KeyTwistWindSqualls = "twist_wind_squalls";

        // 8 HUD Indicators (Gold, Buoyancy, Plank Repair, 4-Zone Drakkar, Armada Wave)
        public const string KeyHudGold = "hud_gold";
        public const string KeyHudBuoyancy = "hud_buoyancy";
        public const string KeyHudPlankRepair = "hud_plank_repair";
        public const string KeyHudDrakkarHull = "hud_drakkar_hull";
        public const string KeyHudDrakkarMast = "hud_drakkar_mast";
        public const string KeyHudDrakkarRudder = "hud_drakkar_rudder";
        public const string KeyHudDrakkarKeg = "hud_drakkar_keg";
        public const string KeyHudArmadaWave = "hud_armada_wave";

        private static readonly FloodIconDescriptor[] CatalogEntries =
        {
            // Shop Tabs & Section Headers (0..5)
            new FloodIconDescriptor(KeyTabAll, 0, FloodIconCategory.ShopTab, "All Items"),
            new FloodIconDescriptor(KeyTabWeapons, 1, FloodIconCategory.ShopTab, "Weapons"),
            new FloodIconDescriptor(KeyTabSiege, 2, FloodIconCategory.ShopTab, "Siege"),
            new FloodIconDescriptor(KeyTabUtility, 3, FloodIconCategory.ShopTab, "Utility"),
            new FloodIconDescriptor(KeyTabRaftPieces, 4, FloodIconCategory.ShopTab, "Raft Build Pieces"),
            new FloodIconDescriptor(KeyTabStarterBlueprints, 5, FloodIconCategory.ShopTab, "Starter Blueprints"),

            // 9 Haldor Weapons (6..14)
            new FloodIconDescriptor(KeyShopBowCrude, 6, FloodIconCategory.HaldorWeapon, "Crude Bow"),
            new FloodIconDescriptor(KeyShopBowHuntsman, 7, FloodIconCategory.HaldorWeapon, "Huntsman Bow"),
            new FloodIconDescriptor(KeyShopBowDraugr, 8, FloodIconCategory.HaldorWeapon, "Draugr Fang"),
            new FloodIconDescriptor(KeyShopCrossbowArbalest, 9, FloodIconCategory.HaldorWeapon, "Arbalest Crossbow"),
            new FloodIconDescriptor(KeyShopStaffFireball, 10, FloodIconCategory.HaldorWeapon, "Staff of Embers"),
            new FloodIconDescriptor(KeyShopAxeBronze, 11, FloodIconCategory.HaldorWeapon, "Bronze Boarding Axe"),
            new FloodIconDescriptor(KeyShopSpearHarpoon, 12, FloodIconCategory.HaldorWeapon, "Abyssal Harpoon"),
            new FloodIconDescriptor(KeyShopBombLava, 13, FloodIconCategory.HaldorWeapon, "Basalt Bomb Refill"),
            new FloodIconDescriptor(KeyShopBombOoze, 14, FloodIconCategory.HaldorWeapon, "Ooze Bomb Pack"),

            // 9 Raft Build Pieces (15..23)
            new FloodIconDescriptor(KeyRaftWoodFloor, 15, FloodIconCategory.RaftPiece, "Pine Float Deck"),
            new FloodIconDescriptor(KeyRaftWoodWall, 16, FloodIconCategory.RaftPiece, "Pine Bulwark"),
            new FloodIconDescriptor(KeyRaftWoodLogwall, 17, FloodIconCategory.RaftPiece, "Corewood Hull Log"),
            new FloodIconDescriptor(KeyRaftWoodBeam, 18, FloodIconCategory.RaftPiece, "Timber Crossbeam"),
            new FloodIconDescriptor(KeyRaftDarkwoodWall, 19, FloodIconCategory.RaftPiece, "Tarred Darkwood Bulkhead"),
            new FloodIconDescriptor(KeyRaftStoneWall, 20, FloodIconCategory.RaftPiece, "Stone Citadel Bastion"),
            new FloodIconDescriptor(KeyRaftBlackmarbleFloor, 21, FloodIconCategory.RaftPiece, "Black Marble Deck"),
            new FloodIconDescriptor(KeyRaftShieldGenerator, 22, FloodIconCategory.RaftPiece, "Dvergr Ward Bubble"),
            new FloodIconDescriptor(KeyRaftTurret, 23, FloodIconCategory.RaftPiece, "Auto-Ballista Turret"),

            // 4 Starter Raft Blueprints (24..27)
            new FloodIconDescriptor(KeyStarterPineSkiff, 24, FloodIconCategory.StarterBlueprint, "Pine Skiff"),
            new FloodIconDescriptor(KeyStarterCorewoodBarge, 25, FloodIconCategory.StarterBlueprint, "Corewood Barge"),
            new FloodIconDescriptor(KeyStarterMarbleCitadel, 26, FloodIconCategory.StarterBlueprint, "Marble Citadel"),
            new FloodIconDescriptor(KeyStarterEmergencyLifeRaft, 27, FloodIconCategory.StarterBlueprint, "Emergency Life-Raft"),

            // 5 Game Modes (28..32)
            new FloodIconDescriptor(KeyModeClassicFlood, 28, FloodIconCategory.GameMode, "Classic Flood"),
            new FloodIconDescriptor(KeyModeTeamFlood, 29, FloodIconCategory.GameMode, "Team Flood"),
            new FloodIconDescriptor(KeyModeDrakkarWars, 30, FloodIconCategory.GameMode, "Drakkar Wars"),
            new FloodIconDescriptor(KeyModePracticeDockyard, 31, FloodIconCategory.GameMode, "Practice Dockyard"),
            new FloodIconDescriptor(KeyModeRagnarokArmada, 32, FloodIconCategory.GameMode, "Ragnarok Armada"),

            // 10 Naval Twists (33..42)
            new FloodIconDescriptor(KeyTwistDynamicAudio, 33, FloodIconCategory.NavalTwist, "Dynamic Audio"),
            new FloodIconDescriptor(KeyTwistTacticalRadar, 34, FloodIconCategory.NavalTwist, "Tactical Radar"),
            new FloodIconDescriptor(KeyTwistStarterBlueprints, 35, FloodIconCategory.NavalTwist, "Starter Blueprints"),
            new FloodIconDescriptor(KeyTwistAutoLifeRaft, 36, FloodIconCategory.NavalTwist, "Auto Life-Raft"),
            new FloodIconDescriptor(KeyTwistLeviathan, 37, FloodIconCategory.NavalTwist, "Leviathan Breach"),
            new FloodIconDescriptor(KeyTwistYardarmWinch, 38, FloodIconCategory.NavalTwist, "Yardarm & Winch"),
            new FloodIconDescriptor(KeyTwistMaelstrom, 39, FloodIconCategory.NavalTwist, "Maelstrom Whirlpool"),
            new FloodIconDescriptor(KeyTwistBoilingTide, 40, FloodIconCategory.NavalTwist, "Boiling Scald Tide"),
            new FloodIconDescriptor(KeyTwistFlotsamGjall, 41, FloodIconCategory.NavalTwist, "Flotsam & Gjall"),
            new FloodIconDescriptor(KeyTwistWindSqualls, 42, FloodIconCategory.NavalTwist, "Odin's Wind Squalls"),

            // 8 HUD Badges (43..50)
            new FloodIconDescriptor(KeyHudGold, 43, FloodIconCategory.HudBadge, "Haldor Gold"),
            new FloodIconDescriptor(KeyHudBuoyancy, 44, FloodIconCategory.HudBadge, "Buoyancy Gauge"),
            new FloodIconDescriptor(KeyHudPlankRepair, 45, FloodIconCategory.HudBadge, "Plank Repair"),
            new FloodIconDescriptor(KeyHudDrakkarHull, 46, FloodIconCategory.HudBadge, "Drakkar Hull"),
            new FloodIconDescriptor(KeyHudDrakkarMast, 47, FloodIconCategory.HudBadge, "Drakkar Mast"),
            new FloodIconDescriptor(KeyHudDrakkarRudder, 48, FloodIconCategory.HudBadge, "Drakkar Rudder"),
            new FloodIconDescriptor(KeyHudDrakkarKeg, 49, FloodIconCategory.HudBadge, "Powder Keg"),
            new FloodIconDescriptor(KeyHudArmadaWave, 50, FloodIconCategory.HudBadge, "Armada Wave")
        };

        private static readonly Dictionary<string, int> KeyToCellIndex = BuildKeyLookup();
        private static readonly Rect[] CellUvRects = BuildCellUvRects();
        private static readonly IReadOnlyList<FloodIconDescriptor> ReadOnlyCatalog = Array.AsReadOnly(CatalogEntries);
        private static readonly IReadOnlyList<string> ReadOnlyKeys = BuildKeyList();

        private static Texture2D _atlasTexture;
        private static bool _initialized;

        public static IReadOnlyList<FloodIconDescriptor> Catalog => ReadOnlyCatalog;
        public static IReadOnlyList<string> AllIconKeys => ReadOnlyKeys;
        public static bool IsInitialized => _initialized && _atlasTexture != null;

        public static bool HasIconKey(string key)
        {
            return !string.IsNullOrEmpty(key) && KeyToCellIndex.ContainsKey(key);
        }

        public static string GetShopItemKey(string itemIdOrPrefab)
        {
            if (string.IsNullOrWhiteSpace(itemIdOrPrefab))
            {
                return KeyTabWeapons;
            }

            string k = itemIdOrPrefab.Trim();
            if (KeyToCellIndex.ContainsKey(k))
            {
                return k;
            }

            string prefixed = "shop_" + k.ToLowerInvariant();
            if (KeyToCellIndex.ContainsKey(prefixed))
            {
                return prefixed;
            }

            switch (k.ToLowerInvariant())
            {
                case "bow":
                case "bow_crude":
                    return KeyShopBowCrude;
                case "bowhuntsman":
                case "bow_huntsman":
                    return KeyShopBowHuntsman;
                case "bowdraugrfang":
                case "bow_draugr":
                    return KeyShopBowDraugr;
                case "crossbowarbalest":
                case "crossbow_arbalest":
                    return KeyShopCrossbowArbalest;
                case "stafffireball":
                case "staff_fireball":
                    return KeyShopStaffFireball;
                case "axebronze":
                case "axe_bronze":
                    return KeyShopAxeBronze;
                case "spearchitin":
                case "spear_harpoon":
                    return KeyShopSpearHarpoon;
                case "bomblava":
                case "bomb_lava_refill":
                    return KeyShopBombLava;
                case "bombooze":
                case "bomb_ooze":
                    return KeyShopBombOoze;
                default:
                    return KeyTabWeapons;
            }
        }

        public static string GetRaftPieceKey(string prefabName)
        {
            if (string.IsNullOrWhiteSpace(prefabName))
            {
                return KeyTabRaftPieces;
            }

            string clean = FloodCatalog.CleanPrefabName(prefabName).ToLowerInvariant();
            switch (clean)
            {
                case "wood_floor":
                    return KeyRaftWoodFloor;
                case "wood_wall":
                case "woodwall":
                    return KeyRaftWoodWall;
                case "wood_logwall":
                    return KeyRaftWoodLogwall;
                case "wood_beam":
                    return KeyRaftWoodBeam;
                case "darkwood_wall":
                    return KeyRaftDarkwoodWall;
                case "stone_wall_2x1":
                    return KeyRaftStoneWall;
                case "blackmarble_floor":
                    return KeyRaftBlackmarbleFloor;
                case "piece_shieldgenerator":
                    return KeyRaftShieldGenerator;
                case "piece_turret":
                    return KeyRaftTurret;
                default:
                    return KeyTabRaftPieces;
            }
        }

        public static string GetStarterRaftKey(string templateId)
        {
            if (string.IsNullOrWhiteSpace(templateId))
            {
                return KeyTabStarterBlueprints;
            }

            switch (templateId.Trim().ToLowerInvariant())
            {
                case "pine_skiff":
                    return KeyStarterPineSkiff;
                case "corewood_barge":
                    return KeyStarterCorewoodBarge;
                case "marble_citadel":
                    return KeyStarterMarbleCitadel;
                case "emergency_liferaft":
                    return KeyStarterEmergencyLifeRaft;
                default:
                    return KeyTabStarterBlueprints;
            }
        }

        public static string GetModeKey(FloodGameMode mode)
        {
            switch (mode)
            {
                case FloodGameMode.ClassicFlood:
                    return KeyModeClassicFlood;
                case FloodGameMode.TeamFlood:
                    return KeyModeTeamFlood;
                case FloodGameMode.DrakkarWars:
                    return KeyModeDrakkarWars;
                case FloodGameMode.PracticeDockyard:
                    return KeyModePracticeDockyard;
                case FloodGameMode.RagnarokArmada:
                    return KeyModeRagnarokArmada;
                default:
                    return KeyModeClassicFlood;
            }
        }

        public static void EnsureInitialized()
        {
            if (GUIManager.IsHeadless())
            {
                return;
            }

            if (_initialized && _atlasTexture != null)
            {
                return;
            }

            BuildAtlas();
        }

        /// <summary>
        /// Draws the requested icon inside <paramref name="rect"/> using zero-GC <see cref="GUI.DrawTextureWithTexCoords"/>.
        /// </summary>
        public static bool DrawIcon(Rect rect, string key)
        {
            if (GUIManager.IsHeadless())
            {
                return false;
            }

            if (string.IsNullOrEmpty(key) || !KeyToCellIndex.TryGetValue(key, out int cellIndex))
            {
                return false;
            }

            EnsureInitialized();
            if (_atlasTexture == null || cellIndex < 0 || cellIndex >= CellUvRects.Length)
            {
                return false;
            }

            GUI.DrawTextureWithTexCoords(rect, _atlasTexture, CellUvRects[cellIndex], true);
            return true;
        }

        /// <summary>
        /// Draws the requested icon tinted by <paramref name="tint"/> using zero-GC <see cref="GUI.DrawTextureWithTexCoords"/>.
        /// </summary>
        public static bool DrawIcon(Rect rect, string key, Color tint)
        {
            if (GUIManager.IsHeadless())
            {
                return false;
            }

            Color prev = GUI.color;
            GUI.color = tint;
            bool drawn = DrawIcon(rect, key);
            GUI.color = prev;
            return drawn;
        }

        public static void Dispose()
        {
            if (_atlasTexture != null)
            {
                UnityEngine.Object.Destroy(_atlasTexture);
                _atlasTexture = null;
            }

            _initialized = false;
        }

        private static void BuildAtlas()
        {
            if (GUIManager.IsHeadless())
            {
                return;
            }

            Dispose();

            var pixels = new Color32[AtlasTextureSizePx * AtlasTextureSizePx];
            for (int i = 0; i < CatalogEntries.Length; i++)
            {
                int cell = CatalogEntries[i].CellIndex;
                int col = cell % AtlasGridColumns;
                int row = cell / AtlasGridColumns;
                int originX = col * IconSizePx;
                int originY = row * IconSizePx;
                RasterizeCellSsaa4x(pixels, originX, originY, cell);
            }

            _atlasTexture = new Texture2D(AtlasTextureSizePx, AtlasTextureSizePx, TextureFormat.RGBA32, false)
            {
                name = "ValheimFlood_IconAtlas",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave
            };
            _atlasTexture.SetPixels32(pixels);
            _atlasTexture.Apply(updateMipmaps: false, makeNoLongerReadable: true);
            _initialized = true;
        }

        private static Dictionary<string, int> BuildKeyLookup()
        {
            var dict = new Dictionary<string, int>(CatalogEntries.Length, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < CatalogEntries.Length; i++)
            {
                dict[CatalogEntries[i].Key] = CatalogEntries[i].CellIndex;
            }

            return dict;
        }

        private static Rect[] BuildCellUvRects()
        {
            int totalCells = AtlasGridColumns * AtlasGridRows;
            var rects = new Rect[totalCells];
            float cellW = 1f / AtlasGridColumns;
            float cellH = 1f / AtlasGridRows;
            float halfPixel = 0.5f / AtlasTextureSizePx;

            for (int cell = 0; cell < totalCells; cell++)
            {
                int col = cell % AtlasGridColumns;
                int row = cell / AtlasGridColumns;
                rects[cell] = new Rect(
                    (col * cellW) + halfPixel,
                    (row * cellH) + halfPixel,
                    cellW - (halfPixel * 2f),
                    cellH - (halfPixel * 2f));
            }

            return rects;
        }

        private static IReadOnlyList<string> BuildKeyList()
        {
            var keys = new string[CatalogEntries.Length];
            for (int i = 0; i < CatalogEntries.Length; i++)
            {
                keys[i] = CatalogEntries[i].Key;
            }

            return Array.AsReadOnly(keys);
        }

        // =================================================================
        // 4x-SSAA Analytical SDF Rasterizer (16 samples/pixel -> 64x64)
        // =================================================================

        private static void RasterizeCellSsaa4x(Color32[] atlasPixels, int originX, int originY, int cellIndex)
        {
            const float invSamples = 1f / (SsaaFactor * SsaaFactor);
            const float invSize = 1f / IconSizePx;

            for (int py = 0; py < IconSizePx; py++)
            {
                int atlasRowOffset = (originY + py) * AtlasTextureSizePx + originX;
                for (int px = 0; px < IconSizePx; px++)
                {
                    float accR = 0f;
                    float accG = 0f;
                    float accB = 0f;
                    float accA = 0f;

                    for (int sy = 0; sy < SsaaFactor; sy++)
                    {
                        float fy = ((py + (sy + 0.5f) * 0.25f) * invSize) * 2f - 1f;
                        for (int sx = 0; sx < SsaaFactor; sx++)
                        {
                            float fx = ((px + (sx + 0.5f) * 0.25f) * invSize) * 2f - 1f;
                            SampleIcon(cellIndex, fx, fy, out float sr, out float sg, out float sb, out float sa);
                            accR += sr * sa;
                            accG += sg * sa;
                            accB += sb * sa;
                            accA += sa;
                        }
                    }

                    float outA = accA * invSamples;
                    if (outA <= 0.0005f)
                    {
                        atlasPixels[atlasRowOffset + px] = new Color32(0, 0, 0, 0);
                    }
                    else
                    {
                        float invA = 1f / (accA > 1e-5f ? accA : 1f);
                        atlasPixels[atlasRowOffset + px] = new Color32(
                            ToByte(accR * invA),
                            ToByte(accG * invA),
                            ToByte(accB * invA),
                            ToByte(outA));
                    }
                }
            }
        }

        private static void SampleIcon(
            int cellIndex,
            float x,
            float y,
            out float r,
            out float g,
            out float b,
            out float a)
        {
            r = 0f;
            g = 0f;
            b = 0f;
            a = 0f;

            bool isHudBadge = cellIndex >= 43;
            GetRimColor(cellIndex, out float rimR, out float rimG, out float rimB);

            float badgeSd = isHudBadge
                ? SdCircle(x, y, 0f, 0f, 0.90f)
                : SdRoundedBox(x, y, 0f, 0f, 0.88f, 0.88f, 0.22f);

            float outerCov = Cov(badgeSd);
            if (outerCov <= 0f)
            {
                return;
            }

            // Deep Fjord slate backdrop with vertical sheen and subtle accent center glow
            float grad = Clamp01(0.54f + (y * 0.34f) - ((x * x + y * y) * 0.16f));
            float bgR = 0.06f + (grad * 0.07f);
            float bgG = 0.10f + (grad * 0.09f);
            float bgB = 0.15f + (grad * 0.13f);

            float centerGlow = Clamp01(1f - Mathf.Sqrt((x * x) + (y * y)) * 0.92f) * 0.20f;
            bgR += rimR * centerGlow;
            bgG += rimG * centerGlow;
            bgB += rimB * centerGlow;

            BlendOver(ref r, ref g, ref b, ref a, bgR, bgG, bgB, outerCov * 0.96f);

            // Metallic Nordic rim
            float rimBand = isHudBadge
                ? Cov(Mathf.Abs(SdCircle(x, y, 0f, 0f, 0.84f)) - 0.055f)
                : Cov(Mathf.Abs(SdRoundedBox(x, y, 0f, 0f, 0.83f, 0.83f, 0.19f)) - 0.050f);
            BlendOver(ref r, ref g, ref b, ref a, rimR, rimG, rimB, rimBand * 0.95f);

            // Corner rune rivets on rounded square badges
            if (!isHudBadge)
            {
                float rivet = Mathf.Min(
                    Mathf.Min(SdCircle(x, y, -0.68f, -0.68f, 0.045f), SdCircle(x, y, 0.68f, -0.68f, 0.045f)),
                    Mathf.Min(SdCircle(x, y, -0.68f, 0.68f, 0.045f), SdCircle(x, y, 0.68f, 0.68f, 0.045f)));
                BlendOver(ref r, ref g, ref b, ref a, 1.0f, 0.88f, 0.52f, Cov(rivet) * 0.72f);
            }

            DrawMotif(cellIndex, x, y, ref r, ref g, ref b, ref a);
        }

        private static void GetRimColor(int cellIndex, out float r, out float g, out float b)
        {
            if (cellIndex <= 5) // Shop tabs: Bifrost gold
            {
                r = 0.95f; g = 0.76f; b = 0.28f;
                return;
            }

            if (cellIndex <= 14) // Haldor Weapons: Ember gold / crimson steel
            {
                r = 0.92f; g = 0.48f; b = 0.24f;
                return;
            }

            if (cellIndex <= 23) // Raft Pieces: Timber amber / seafoam
            {
                r = 0.36f; g = 0.82f; b = 0.62f;
                return;
            }

            if (cellIndex <= 27) // Starter Raft Blueprints: Blueprint cyan
            {
                r = 0.28f; g = 0.78f; b = 0.98f;
                return;
            }

            if (cellIndex <= 32) // Game Modes: Royal gold / crimson for Armada
            {
                if (cellIndex == 32)
                {
                    r = 0.98f; g = 0.32f; b = 0.26f;
                }
                else
                {
                    r = 0.98f; g = 0.82f; b = 0.30f;
                }
                return;
            }

            if (cellIndex <= 42) // Naval Twists: Storm teal / magma orange
            {
                r = 0.40f; g = 0.76f; b = 0.96f;
                return;
            }

            // HUD Badges
            switch (cellIndex)
            {
                case 43: r = 1.00f; g = 0.84f; b = 0.26f; break; // Gold
                case 44: r = 0.24f; g = 0.78f; b = 0.98f; break; // Buoyancy
                case 45: r = 0.94f; g = 0.68f; b = 0.26f; break; // Plank repair
                case 46: r = 0.42f; g = 0.88f; b = 0.52f; break; // Hull
                case 47: r = 0.92f; g = 0.88f; b = 0.76f; break; // Mast
                case 48: r = 0.55f; g = 0.82f; b = 0.98f; break; // Rudder
                case 49: r = 0.98f; g = 0.34f; b = 0.24f; break; // Keg
                default: r = 0.98f; g = 0.38f; b = 0.22f; break; // Armada Wave
            }
        }

        private static void DrawMotif(int cell, float x, float y, ref float r, ref float g, ref float b, ref float a)
        {
            switch (cell)
            {
                // --- Shop Tabs (0..5) ---
                case 0: // All: 4-quadrant Nordic chest grid
                    PaintBox(x, y, -0.26f, 0.26f, 0.20f, 0.20f, 0.05f, 0.96f, 0.80f, 0.32f, ref r, ref g, ref b, ref a);
                    PaintBox(x, y, 0.26f, 0.26f, 0.20f, 0.20f, 0.05f, 0.38f, 0.82f, 0.98f, ref r, ref g, ref b, ref a);
                    PaintBox(x, y, -0.26f, -0.26f, 0.20f, 0.20f, 0.05f, 0.94f, 0.44f, 0.28f, ref r, ref g, ref b, ref a);
                    PaintBox(x, y, 0.26f, -0.26f, 0.20f, 0.20f, 0.05f, 0.44f, 0.88f, 0.54f, ref r, ref g, ref b, ref a);
                    break;

                case 1: // Weapons: crossed sword + axe
                    PaintSeg(x, y, -0.48f, -0.48f, 0.48f, 0.48f, 0.07f, 0.88f, 0.92f, 0.98f, ref r, ref g, ref b, ref a);
                    PaintSeg(x, y, -0.34f, -0.10f, -0.10f, -0.34f, 0.06f, 0.96f, 0.78f, 0.28f, ref r, ref g, ref b, ref a);
                    PaintSeg(x, y, 0.48f, -0.48f, -0.44f, 0.44f, 0.065f, 0.78f, 0.54f, 0.30f, ref r, ref g, ref b, ref a);
                    PaintCircle(x, y, -0.36f, 0.36f, 0.20f, 0.85f, 0.90f, 0.96f, ref r, ref g, ref b, ref a);
                    break;

                case 2: // Siege: flaming catapult boulder
                    PaintCircle(x, y, 0.0f, -0.08f, 0.34f, 0.34f, 0.34f, 0.38f, ref r, ref g, ref b, ref a);
                    PaintCircle(x, y, 0.0f, 0.14f, 0.28f, 0.98f, 0.46f, 0.16f, ref r, ref g, ref b, ref a);
                    PaintCircle(x, y, 0.0f, 0.26f, 0.16f, 1.00f, 0.86f, 0.34f, ref r, ref g, ref b, ref a);
                    break;

                case 3: // Utility: anchor + wrench spark
                    PaintSeg(x, y, 0.0f, 0.42f, 0.0f, -0.42f, 0.07f, 0.74f, 0.90f, 1.00f, ref r, ref g, ref b, ref a);
                    PaintSeg(x, y, -0.32f, 0.18f, 0.32f, 0.18f, 0.06f, 0.74f, 0.90f, 1.00f, ref r, ref g, ref b, ref a);
                    PaintRing(x, y, 0.0f, 0.46f, 0.12f, 0.045f, 0.98f, 0.82f, 0.32f, ref r, ref g, ref b, ref a);
                    PaintSeg(x, y, -0.40f, -0.22f, 0.0f, -0.48f, 0.07f, 0.74f, 0.90f, 1.00f, ref r, ref g, ref b, ref a);
                    PaintSeg(x, y, 0.40f, -0.22f, 0.0f, -0.48f, 0.07f, 0.74f, 0.90f, 1.00f, ref r, ref g, ref b, ref a);
                    break;

                case 4: // Raft Pieces: Viking build hammer
                    PaintSeg(x, y, -0.42f, -0.46f, 0.22f, 0.22f, 0.08f, 0.76f, 0.50f, 0.24f, ref r, ref g, ref b, ref a);
                    PaintBox(x, y, 0.22f, 0.30f, 0.34f, 0.18f, 0.06f, 0.80f, 0.86f, 0.92f, ref r, ref g, ref b, ref a);
                    break;

                case 5: // Starter Blueprints: rolled cyan blueprint scroll
                    PaintBox(x, y, 0.0f, 0.0f, 0.46f, 0.36f, 0.08f, 0.16f, 0.48f, 0.74f, ref r, ref g, ref b, ref a);
                    PaintSeg(x, y, -0.32f, 0.14f, 0.32f, 0.14f, 0.035f, 0.84f, 0.96f, 1.00f, ref r, ref g, ref b, ref a);
                    PaintSeg(x, y, -0.32f, -0.02f, 0.32f, -0.02f, 0.035f, 0.84f, 0.96f, 1.00f, ref r, ref g, ref b, ref a);
                    PaintSeg(x, y, -0.32f, -0.18f, 0.18f, -0.18f, 0.035f, 0.84f, 0.96f, 1.00f, ref r, ref g, ref b, ref a);
                    break;

                // --- 9 Haldor Weapons (6..14) ---
                case 6: // Crude Bow
                    DrawBowMotif(x, y, 0.74f, 0.52f, 0.28f, 0.92f, 0.88f, 0.78f, false, ref r, ref g, ref b, ref a);
                    break;
                case 7: // Huntsman Bow (iron + fire arrow)
                    DrawBowMotif(x, y, 0.66f, 0.74f, 0.82f, 1.00f, 0.56f, 0.18f, true, ref r, ref g, ref b, ref a);
                    break;
                case 8: // Draugr Fang (glowing emerald venom bow)
                    DrawBowMotif(x, y, 0.24f, 0.92f, 0.58f, 0.70f, 1.00f, 0.82f, true, ref r, ref g, ref b, ref a);
                    break;
                case 9: // Crossbow Arbalest
                    PaintSeg(x, y, -0.44f, -0.42f, 0.44f, 0.42f, 0.075f, 0.66f, 0.46f, 0.26f, ref r, ref g, ref b, ref a);
                    PaintSeg(x, y, -0.26f, 0.42f, 0.42f, -0.26f, 0.075f, 0.82f, 0.88f, 0.94f, ref r, ref g, ref b, ref a);
                    PaintSeg(x, y, -0.18f, 0.34f, -0.32f, -0.28f, 0.03f, 0.95f, 0.86f, 0.55f, ref r, ref g, ref b, ref a);
                    PaintSeg(x, y, 0.34f, -0.18f, -0.32f, -0.28f, 0.03f, 0.95f, 0.86f, 0.55f, ref r, ref g, ref b, ref a);
                    PaintCircle(x, y, 0.46f, 0.44f, 0.10f, 1.00f, 0.82f, 0.30f, ref r, ref g, ref b, ref a);
                    break;
                case 10: // Staff of Embers
                    PaintSeg(x, y, -0.44f, -0.50f, 0.26f, 0.24f, 0.075f, 0.58f, 0.34f, 0.18f, ref r, ref g, ref b, ref a);
                    PaintCircle(x, y, 0.28f, 0.30f, 0.26f, 0.98f, 0.36f, 0.14f, ref r, ref g, ref b, ref a);
                    PaintCircle(x, y, 0.28f, 0.30f, 0.14f, 1.00f, 0.88f, 0.34f, ref r, ref g, ref b, ref a);
                    break;
                case 11: // Bronze Boarding Axe
                    PaintSeg(x, y, -0.40f, -0.50f, 0.30f, 0.36f, 0.075f, 0.68f, 0.44f, 0.22f, ref r, ref g, ref b, ref a);
                    PaintBox(x, y, 0.26f, 0.26f, 0.28f, 0.22f, 0.09f, 0.88f, 0.64f, 0.30f, ref r, ref g, ref b, ref a);
                    PaintCircle(x, y, 0.46f, 0.20f, 0.12f, 1.00f, 0.86f, 0.54f, ref r, ref g, ref b, ref a);
                    break;
                case 12: // Abyssal Harpoon
                    PaintSeg(x, y, -0.48f, -0.48f, 0.46f, 0.46f, 0.065f, 0.62f, 0.82f, 0.94f, ref r, ref g, ref b, ref a);
                    PaintSeg(x, y, 0.46f, 0.46f, 0.18f, 0.44f, 0.06f, 0.82f, 0.94f, 1.00f, ref r, ref g, ref b, ref a);
                    PaintSeg(x, y, 0.46f, 0.46f, 0.44f, 0.18f, 0.06f, 0.82f, 0.94f, 1.00f, ref r, ref g, ref b, ref a);
                    PaintRing(x, y, -0.26f, -0.34f, 0.18f, 0.045f, 0.86f, 0.72f, 0.42f, ref r, ref g, ref b, ref a);
                    break;
                case 13: // Basalt Bomb Refill
                    PaintCircle(x, y, 0.0f, -0.06f, 0.38f, 0.26f, 0.24f, 0.28f, ref r, ref g, ref b, ref a);
                    PaintSeg(x, y, -0.20f, -0.14f, 0.22f, 0.08f, 0.055f, 1.00f, 0.46f, 0.14f, ref r, ref g, ref b, ref a);
                    PaintSeg(x, y, -0.10f, 0.16f, 0.16f, -0.22f, 0.045f, 1.00f, 0.78f, 0.22f, ref r, ref g, ref b, ref a);
                    PaintCircle(x, y, 0.18f, 0.42f, 0.12f, 1.00f, 0.72f, 0.20f, ref r, ref g, ref b, ref a);
                    break;
                case 14: // Ooze Bomb Pack
                    PaintCircle(x, y, 0.0f, -0.10f, 0.36f, 0.32f, 0.78f, 0.26f, ref r, ref g, ref b, ref a);
                    PaintCircle(x, y, -0.12f, -0.02f, 0.10f, 0.72f, 1.00f, 0.44f, ref r, ref g, ref b, ref a);
                    PaintBox(x, y, 0.0f, 0.32f, 0.12f, 0.10f, 0.04f, 0.70f, 0.56f, 0.36f, ref r, ref g, ref b, ref a);
                    break;

                // --- 9 Raft Build Pieces (15..23) ---
                case 15: // wood_floor (pine float deck)
                    PaintBox(x, y, 0.0f, -0.04f, 0.54f, 0.24f, 0.06f, 0.78f, 0.54f, 0.28f, ref r, ref g, ref b, ref a);
                    PaintSeg(x, y, -0.46f, -0.04f, 0.46f, -0.04f, 0.03f, 0.48f, 0.30f, 0.14f, ref r, ref g, ref b, ref a);
                    PaintWave(x, y, -0.36f, 0.28f, 0.74f, 0.96f, ref r, ref g, ref b, ref a);
                    break;
                case 16: // wood_wall (pine bulwark)
                    PaintBox(x, y, 0.0f, 0.0f, 0.46f, 0.46f, 0.06f, 0.74f, 0.50f, 0.24f, ref r, ref g, ref b, ref a);
                    PaintSeg(x, y, -0.42f, 0.18f, 0.42f, 0.18f, 0.035f, 0.46f, 0.28f, 0.12f, ref r, ref g, ref b, ref a);
                    PaintSeg(x, y, -0.42f, -0.18f, 0.42f, -0.18f, 0.035f, 0.46f, 0.28f, 0.12f, ref r, ref g, ref b, ref a);
                    break;
                case 17: // wood_logwall (corewood hull log)
                    PaintBox(x, y, 0.0f, 0.20f, 0.54f, 0.14f, 0.08f, 0.64f, 0.38f, 0.18f, ref r, ref g, ref b, ref a);
                    PaintBox(x, y, 0.0f, -0.14f, 0.54f, 0.14f, 0.08f, 0.74f, 0.46f, 0.22f, ref r, ref g, ref b, ref a);
                    PaintCircle(x, y, 0.46f, -0.14f, 0.12f, 0.90f, 0.72f, 0.46f, ref r, ref g, ref b, ref a);
                    break;
                case 18: // wood_beam (crossbeam)
                    PaintSeg(x, y, -0.50f, -0.40f, 0.50f, 0.40f, 0.11f, 0.78f, 0.54f, 0.26f, ref r, ref g, ref b, ref a);
                    PaintSeg(x, y, -0.50f, 0.40f, 0.50f, -0.40f, 0.11f, 0.66f, 0.42f, 0.18f, ref r, ref g, ref b, ref a);
                    break;
                case 19: // darkwood_wall (tarred darkwood bulkhead)
                    PaintBox(x, y, 0.0f, 0.0f, 0.46f, 0.48f, 0.06f, 0.30f, 0.22f, 0.18f, ref r, ref g, ref b, ref a);
                    PaintSeg(x, y, -0.36f, 0.36f, 0.36f, -0.36f, 0.055f, 0.88f, 0.72f, 0.36f, ref r, ref g, ref b, ref a);
                    PaintRing(x, y, 0.0f, 0.0f, 0.20f, 0.045f, 0.88f, 0.72f, 0.36f, ref r, ref g, ref b, ref a);
                    break;
                case 20: // stone_wall_2x1 (stone bastion)
                    PaintBox(x, y, -0.24f, 0.22f, 0.22f, 0.16f, 0.04f, 0.64f, 0.68f, 0.72f, ref r, ref g, ref b, ref a);
                    PaintBox(x, y, 0.24f, 0.22f, 0.22f, 0.16f, 0.04f, 0.56f, 0.60f, 0.66f, ref r, ref g, ref b, ref a);
                    PaintBox(x, y, 0.0f, -0.16f, 0.48f, 0.18f, 0.04f, 0.52f, 0.56f, 0.62f, ref r, ref g, ref b, ref a);
                    break;
                case 21: // blackmarble_floor (black marble armored deck)
                    PaintBox(x, y, 0.0f, 0.0f, 0.50f, 0.42f, 0.07f, 0.22f, 0.24f, 0.30f, ref r, ref g, ref b, ref a);
                    PaintSeg(x, y, -0.36f, 0.20f, 0.34f, -0.22f, 0.045f, 0.86f, 0.68f, 0.30f, ref r, ref g, ref b, ref a);
                    PaintRing(x, y, 0.0f, 0.0f, 0.26f, 0.04f, 0.56f, 0.86f, 0.98f, ref r, ref g, ref b, ref a);
                    break;
                case 22: // piece_shieldgenerator (Dvergr Ward Bubble)
                    PaintRing(x, y, 0.0f, 0.04f, 0.48f, 0.065f, 0.34f, 0.84f, 1.00f, ref r, ref g, ref b, ref a);
                    PaintCircle(x, y, 0.0f, 0.04f, 0.38f, 0.18f, 0.58f, 0.88f, ref r, ref g, ref b, ref a);
                    PaintBox(x, y, 0.0f, -0.24f, 0.20f, 0.16f, 0.04f, 0.84f, 0.68f, 0.30f, ref r, ref g, ref b, ref a);
                    break;
                case 23: // piece_turret (Auto-Ballista)
                    PaintBox(x, y, 0.0f, -0.24f, 0.28f, 0.18f, 0.04f, 0.58f, 0.44f, 0.26f, ref r, ref g, ref b, ref a);
                    PaintSeg(x, y, -0.44f, 0.14f, 0.44f, 0.14f, 0.075f, 0.82f, 0.86f, 0.92f, ref r, ref g, ref b, ref a);
                    PaintSeg(x, y, 0.0f, -0.10f, 0.0f, 0.52f, 0.07f, 1.00f, 0.78f, 0.28f, ref r, ref g, ref b, ref a);
                    break;

                // --- 4 Starter Raft Blueprints (24..27) ---
                case 24: // Pine Skiff
                    PaintBox(x, y, 0.0f, -0.12f, 0.52f, 0.16f, 0.06f, 0.82f, 0.58f, 0.28f, ref r, ref g, ref b, ref a);
                    PaintSeg(x, y, 0.0f, -0.02f, 0.0f, 0.46f, 0.055f, 0.88f, 0.78f, 0.56f, ref r, ref g, ref b, ref a);
                    PaintBox(x, y, 0.16f, 0.24f, 0.18f, 0.18f, 0.04f, 0.95f, 0.92f, 0.84f, ref r, ref g, ref b, ref a);
                    PaintWave(x, y, -0.42f, 0.28f, 0.74f, 0.98f, ref r, ref g, ref b, ref a);
                    break;
                case 25: // Corewood Bulwark Barge
                    PaintBox(x, y, 0.0f, -0.12f, 0.58f, 0.22f, 0.07f, 0.68f, 0.42f, 0.20f, ref r, ref g, ref b, ref a);
                    PaintBox(x, y, -0.34f, 0.12f, 0.14f, 0.16f, 0.04f, 0.80f, 0.54f, 0.26f, ref r, ref g, ref b, ref a);
                    PaintBox(x, y, 0.34f, 0.12f, 0.14f, 0.16f, 0.04f, 0.80f, 0.54f, 0.26f, ref r, ref g, ref b, ref a);
                    PaintWave(x, y, -0.44f, 0.28f, 0.74f, 0.98f, ref r, ref g, ref b, ref a);
                    break;
                case 26: // Marble Citadel
                    PaintBox(x, y, 0.0f, -0.14f, 0.56f, 0.20f, 0.06f, 0.26f, 0.28f, 0.36f, ref r, ref g, ref b, ref a);
                    PaintBox(x, y, 0.0f, 0.16f, 0.36f, 0.22f, 0.05f, 0.66f, 0.70f, 0.78f, ref r, ref g, ref b, ref a);
                    PaintCircle(x, y, 0.0f, 0.44f, 0.10f, 0.98f, 0.82f, 0.30f, ref r, ref g, ref b, ref a);
                    break;
                case 27: // Emergency Life-Raft
                    PaintRing(x, y, 0.0f, 0.0f, 0.42f, 0.14f, 0.96f, 0.40f, 0.22f, ref r, ref g, ref b, ref a);
                    PaintSeg(x, y, -0.44f, 0.0f, 0.44f, 0.0f, 0.06f, 0.96f, 0.94f, 0.90f, ref r, ref g, ref b, ref a);
                    PaintSeg(x, y, 0.0f, -0.44f, 0.0f, 0.44f, 0.06f, 0.96f, 0.94f, 0.90f, ref r, ref g, ref b, ref a);
                    break;

                // --- 5 Game Modes (28..32) ---
                case 28: // Classic Flood (rising wave + single raft)
                    PaintBox(x, y, 0.0f, 0.14f, 0.46f, 0.16f, 0.05f, 0.82f, 0.56f, 0.26f, ref r, ref g, ref b, ref a);
                    PaintWave(x, y, -0.14f, 0.24f, 0.76f, 0.98f, ref r, ref g, ref b, ref a);
                    PaintWave(x, y, -0.42f, 0.14f, 0.56f, 0.86f, ref r, ref g, ref b, ref a);
                    break;
                case 29: // Team Flood (twin colored shields over waves)
                    PaintCircle(x, y, -0.24f, 0.14f, 0.26f, 0.96f, 0.36f, 0.32f, ref r, ref g, ref b, ref a);
                    PaintCircle(x, y, 0.24f, 0.14f, 0.26f, 0.30f, 0.72f, 0.98f, ref r, ref g, ref b, ref a);
                    PaintWave(x, y, -0.34f, 0.24f, 0.76f, 0.98f, ref r, ref g, ref b, ref a);
                    break;
                case 30: // Drakkar Wars (dragonship + striped sail)
                    DrawDrakkarSilhouette(x, y, 0.94f, 0.32f, 0.26f, 0.98f, 0.90f, 0.72f, ref r, ref g, ref b, ref a);
                    break;
                case 31: // Practice Dockyard (compass target)
                    PaintRing(x, y, 0.0f, 0.0f, 0.44f, 0.06f, 0.44f, 0.90f, 0.62f, ref r, ref g, ref b, ref a);
                    PaintRing(x, y, 0.0f, 0.0f, 0.20f, 0.055f, 0.98f, 0.82f, 0.30f, ref r, ref g, ref b, ref a);
                    PaintSeg(x, y, -0.52f, 0.0f, 0.52f, 0.0f, 0.035f, 0.90f, 0.95f, 1.00f, ref r, ref g, ref b, ref a);
                    PaintSeg(x, y, 0.0f, -0.52f, 0.0f, 0.52f, 0.035f, 0.90f, 0.95f, 1.00f, ref r, ref g, ref b, ref a);
                    break;
                case 32: // Ragnarok Armada (crimson dragon prow + lightning crown)
                    DrawDrakkarSilhouette(x, y, 1.00f, 0.36f, 0.16f, 1.00f, 0.80f, 0.28f, ref r, ref g, ref b, ref a);
                    PaintSeg(x, y, -0.44f, 0.52f, -0.18f, 0.24f, 0.055f, 1.00f, 0.92f, 0.36f, ref r, ref g, ref b, ref a);
                    PaintSeg(x, y, 0.44f, 0.52f, 0.18f, 0.24f, 0.055f, 1.00f, 0.92f, 0.36f, ref r, ref g, ref b, ref a);
                    break;

                // --- 10 Naval Twists (33..42) ---
                case 33: // Dynamic Audio (warhorn waves)
                    PaintSeg(x, y, -0.42f, -0.16f, 0.04f, 0.14f, 0.10f, 0.94f, 0.78f, 0.36f, ref r, ref g, ref b, ref a);
                    PaintRing(x, y, 0.18f, 0.14f, 0.20f, 0.05f, 0.48f, 0.88f, 1.00f, ref r, ref g, ref b, ref a);
                    PaintRing(x, y, 0.18f, 0.14f, 0.36f, 0.045f, 0.48f, 0.88f, 1.00f, ref r, ref g, ref b, ref a);
                    break;
                case 34: // Tactical Radar
                    PaintRing(x, y, 0.0f, 0.0f, 0.46f, 0.05f, 0.30f, 0.92f, 0.58f, ref r, ref g, ref b, ref a);
                    PaintRing(x, y, 0.0f, 0.0f, 0.24f, 0.04f, 0.30f, 0.92f, 0.58f, ref r, ref g, ref b, ref a);
                    PaintSeg(x, y, 0.0f, 0.0f, 0.36f, 0.28f, 0.055f, 0.72f, 1.00f, 0.78f, ref r, ref g, ref b, ref a);
                    PaintCircle(x, y, -0.20f, 0.22f, 0.08f, 1.00f, 0.38f, 0.32f, ref r, ref g, ref b, ref a);
                    break;
                case 35: // Starter Blueprints twist
                    PaintBox(x, y, 0.0f, 0.0f, 0.46f, 0.36f, 0.07f, 0.20f, 0.56f, 0.84f, ref r, ref g, ref b, ref a);
                    PaintSeg(x, y, -0.28f, 0.0f, 0.28f, 0.0f, 0.055f, 0.96f, 0.98f, 1.00f, ref r, ref g, ref b, ref a);
                    PaintSeg(x, y, 0.0f, -0.22f, 0.0f, 0.22f, 0.055f, 0.96f, 0.98f, 1.00f, ref r, ref g, ref b, ref a);
                    break;
                case 36: // Auto Life-Raft Safety Net
                    PaintRing(x, y, 0.0f, 0.0f, 0.40f, 0.12f, 0.98f, 0.52f, 0.22f, ref r, ref g, ref b, ref a);
                    PaintCircle(x, y, 0.0f, 0.0f, 0.16f, 0.44f, 0.92f, 0.62f, ref r, ref g, ref b, ref a);
                    break;
                case 37: // Leviathan Breach (dome shell + gold barnacles)
                    PaintCircle(x, y, 0.0f, -0.18f, 0.46f, 0.28f, 0.52f, 0.50f, ref r, ref g, ref b, ref a);
                    PaintCircle(x, y, -0.18f, 0.04f, 0.10f, 1.00f, 0.84f, 0.28f, ref r, ref g, ref b, ref a);
                    PaintCircle(x, y, 0.08f, 0.14f, 0.11f, 1.00f, 0.84f, 0.28f, ref r, ref g, ref b, ref a);
                    PaintCircle(x, y, 0.24f, -0.02f, 0.09f, 1.00f, 0.84f, 0.28f, ref r, ref g, ref b, ref a);
                    PaintWave(x, y, -0.40f, 0.24f, 0.72f, 0.96f, ref r, ref g, ref b, ref a);
                    break;
                case 38: // Yardarm Grapple & Harpoon Winch
                    PaintSeg(x, y, -0.46f, -0.40f, 0.44f, 0.44f, 0.06f, 0.90f, 0.78f, 0.48f, ref r, ref g, ref b, ref a);
                    PaintRing(x, y, 0.36f, 0.36f, 0.16f, 0.055f, 0.64f, 0.90f, 1.00f, ref r, ref g, ref b, ref a);
                    PaintCircle(x, y, -0.38f, -0.36f, 0.14f, 0.86f, 0.52f, 0.24f, ref r, ref g, ref b, ref a);
                    break;
                case 39: // Maelstrom Whirlpool
                    PaintRing(x, y, 0.0f, 0.0f, 0.48f, 0.06f, 0.24f, 0.68f, 0.98f, ref r, ref g, ref b, ref a);
                    PaintRing(x, y, 0.04f, -0.02f, 0.31f, 0.055f, 0.44f, 0.84f, 1.00f, ref r, ref g, ref b, ref a);
                    PaintRing(x, y, -0.03f, 0.03f, 0.16f, 0.05f, 0.82f, 0.96f, 1.00f, ref r, ref g, ref b, ref a);
                    break;
                case 40: // Ashlands Boiling Scald Tide
                    PaintWave(x, y, -0.30f, 0.98f, 0.42f, 0.14f, ref r, ref g, ref b, ref a);
                    PaintWave(x, y, -0.08f, 1.00f, 0.68f, 0.20f, ref r, ref g, ref b, ref a);
                    PaintCircle(x, y, -0.22f, 0.26f, 0.11f, 1.00f, 0.84f, 0.36f, ref r, ref g, ref b, ref a);
                    PaintCircle(x, y, 0.18f, 0.34f, 0.13f, 1.00f, 0.54f, 0.18f, ref r, ref g, ref b, ref a);
                    break;
                case 41: // Flotsam Crates & Gjall Overtime
                    PaintBox(x, y, -0.18f, -0.22f, 0.24f, 0.20f, 0.04f, 0.82f, 0.56f, 0.26f, ref r, ref g, ref b, ref a);
                    PaintCircle(x, y, 0.18f, 0.22f, 0.24f, 0.78f, 0.34f, 0.24f, ref r, ref g, ref b, ref a);
                    PaintCircle(x, y, 0.18f, 0.20f, 0.11f, 1.00f, 0.74f, 0.24f, ref r, ref g, ref b, ref a);
                    break;
                case 42: // Odin's Wind Squalls
                    PaintSeg(x, y, -0.46f, 0.24f, 0.34f, 0.24f, 0.065f, 0.76f, 0.92f, 1.00f, ref r, ref g, ref b, ref a);
                    PaintSeg(x, y, -0.36f, 0.0f, 0.46f, 0.0f, 0.065f, 0.56f, 0.84f, 1.00f, ref r, ref g, ref b, ref a);
                    PaintSeg(x, y, -0.44f, -0.24f, 0.26f, -0.24f, 0.065f, 0.76f, 0.92f, 1.00f, ref r, ref g, ref b, ref a);
                    PaintRing(x, y, 0.34f, 0.24f, 0.10f, 0.04f, 0.94f, 0.98f, 1.00f, ref r, ref g, ref b, ref a);
                    break;

                // --- 8 HUD Badges (43..50) ---
                case 43: // Haldor Gold Coin
                    PaintCircle(x, y, 0.0f, 0.0f, 0.48f, 0.98f, 0.78f, 0.20f, ref r, ref g, ref b, ref a);
                    PaintRing(x, y, 0.0f, 0.0f, 0.34f, 0.05f, 1.00f, 0.94f, 0.58f, ref r, ref g, ref b, ref a);
                    PaintBox(x, y, 0.0f, 0.0f, 0.10f, 0.22f, 0.03f, 0.74f, 0.48f, 0.10f, ref r, ref g, ref b, ref a);
                    break;
                case 44: // Buoyancy Gauge (Anchor + Wave)
                    PaintSeg(x, y, 0.0f, 0.42f, 0.0f, -0.36f, 0.075f, 0.86f, 0.94f, 1.00f, ref r, ref g, ref b, ref a);
                    PaintSeg(x, y, -0.28f, 0.16f, 0.28f, 0.16f, 0.065f, 0.86f, 0.94f, 1.00f, ref r, ref g, ref b, ref a);
                    PaintWave(x, y, -0.38f, 0.26f, 0.82f, 1.00f, ref r, ref g, ref b, ref a);
                    break;
                case 45: // Plank Repair Hammer
                    PaintSeg(x, y, -0.40f, -0.44f, 0.18f, 0.18f, 0.085f, 0.82f, 0.54f, 0.26f, ref r, ref g, ref b, ref a);
                    PaintBox(x, y, 0.20f, 0.28f, 0.34f, 0.16f, 0.05f, 0.96f, 0.86f, 0.52f, ref r, ref g, ref b, ref a);
                    break;
                case 46: // Drakkar Hull
                    PaintBox(x, y, 0.0f, -0.10f, 0.52f, 0.22f, 0.10f, 0.44f, 0.88f, 0.52f, ref r, ref g, ref b, ref a);
                    PaintSeg(x, y, -0.42f, -0.10f, 0.42f, -0.10f, 0.04f, 0.14f, 0.34f, 0.20f, ref r, ref g, ref b, ref a);
                    PaintWave(x, y, -0.38f, 0.24f, 0.72f, 0.96f, ref r, ref g, ref b, ref a);
                    break;
                case 47: // Drakkar Mast
                    PaintSeg(x, y, 0.0f, -0.46f, 0.0f, 0.48f, 0.07f, 0.78f, 0.54f, 0.28f, ref r, ref g, ref b, ref a);
                    PaintBox(x, y, 0.0f, 0.10f, 0.42f, 0.26f, 0.05f, 0.96f, 0.92f, 0.82f, ref r, ref g, ref b, ref a);
                    PaintSeg(x, y, -0.40f, 0.10f, 0.40f, 0.10f, 0.05f, 0.92f, 0.32f, 0.26f, ref r, ref g, ref b, ref a);
                    break;
                case 48: // Drakkar Rudder (helm wheel)
                    PaintRing(x, y, 0.0f, 0.0f, 0.36f, 0.07f, 0.76f, 0.54f, 0.28f, ref r, ref g, ref b, ref a);
                    PaintSeg(x, y, -0.50f, 0.0f, 0.50f, 0.0f, 0.055f, 0.88f, 0.70f, 0.38f, ref r, ref g, ref b, ref a);
                    PaintSeg(x, y, 0.0f, -0.50f, 0.0f, 0.50f, 0.055f, 0.88f, 0.70f, 0.38f, ref r, ref g, ref b, ref a);
                    PaintCircle(x, y, 0.0f, 0.0f, 0.12f, 0.96f, 0.84f, 0.44f, ref r, ref g, ref b, ref a);
                    break;
                case 49: // Powder Keg
                    PaintBox(x, y, 0.0f, -0.06f, 0.34f, 0.40f, 0.12f, 0.76f, 0.24f, 0.18f, ref r, ref g, ref b, ref a);
                    PaintSeg(x, y, -0.32f, 0.10f, 0.32f, 0.10f, 0.045f, 0.26f, 0.26f, 0.30f, ref r, ref g, ref b, ref a);
                    PaintSeg(x, y, -0.32f, -0.20f, 0.32f, -0.20f, 0.045f, 0.26f, 0.26f, 0.30f, ref r, ref g, ref b, ref a);
                    PaintCircle(x, y, 0.14f, 0.44f, 0.11f, 1.00f, 0.82f, 0.24f, ref r, ref g, ref b, ref a);
                    break;
                case 50: // Armada Wave Horn / Dragon Crest
                    PaintCircle(x, y, 0.0f, 0.0f, 0.42f, 0.84f, 0.22f, 0.18f, ref r, ref g, ref b, ref a);
                    PaintSeg(x, y, -0.34f, -0.24f, 0.34f, 0.24f, 0.09f, 1.00f, 0.82f, 0.32f, ref r, ref g, ref b, ref a);
                    PaintSeg(x, y, -0.34f, 0.24f, 0.34f, -0.24f, 0.09f, 1.00f, 0.82f, 0.32f, ref r, ref g, ref b, ref a);
                    PaintCircle(x, y, 0.0f, 0.0f, 0.16f, 1.00f, 0.94f, 0.62f, ref r, ref g, ref b, ref a);
                    break;
            }
        }

        private static void DrawBowMotif(
            float x,
            float y,
            float bowR,
            float bowG,
            float bowB,
            float tipR,
            float tipG,
            float tipB,
            bool enchantedTip,
            ref float r,
            ref float g,
            ref float b,
            ref float a)
        {
            // Curved bow arc (left-side semi-ring)
            float ring = Mathf.Abs(SdCircle(x, y, 0.22f, 0.0f, 0.56f)) - 0.065f;
            float bowSd = Mathf.Max(ring, x - 0.16f);
            BlendOver(ref r, ref g, ref b, ref a, bowR, bowG, bowB, Cov(bowSd));

            // Bowstring
            PaintSeg(x, y, 0.14f, -0.52f, 0.14f, 0.52f, 0.028f, 0.88f, 0.88f, 0.92f, ref r, ref g, ref b, ref a);

            // Arrow shaft + tip
            PaintSeg(x, y, -0.44f, 0.0f, 0.44f, 0.0f, 0.055f, 0.86f, 0.78f, 0.58f, ref r, ref g, ref b, ref a);
            PaintCircle(x, y, 0.46f, 0.0f, enchantedTip ? 0.12f : 0.09f, tipR, tipG, tipB, ref r, ref g, ref b, ref a);
        }

        private static void DrawDrakkarSilhouette(
            float x,
            float y,
            float hullR,
            float hullG,
            float hullB,
            float sailR,
            float sailG,
            float sailB,
            ref float r,
            ref float g,
            ref float b,
            ref float a)
        {
            PaintBox(x, y, 0.0f, -0.22f, 0.52f, 0.14f, 0.08f, hullR, hullG, hullB, ref r, ref g, ref b, ref a);
            PaintSeg(x, y, 0.44f, -0.18f, 0.56f, 0.10f, 0.07f, hullR, hullG, hullB, ref r, ref g, ref b, ref a);
            PaintSeg(x, y, -0.44f, -0.18f, -0.54f, 0.04f, 0.065f, hullR, hullG, hullB, ref r, ref g, ref b, ref a);
            PaintSeg(x, y, 0.0f, -0.14f, 0.0f, 0.48f, 0.055f, 0.82f, 0.66f, 0.36f, ref r, ref g, ref b, ref a);
            PaintBox(x, y, 0.02f, 0.18f, 0.30f, 0.20f, 0.04f, sailR, sailG, sailB, ref r, ref g, ref b, ref a);
            PaintWave(x, y, -0.46f, 0.24f, 0.74f, 0.98f, ref r, ref g, ref b, ref a);
        }

        private static void PaintWave(
            float x,
            float y,
            float baseY,
            float cr,
            float cg,
            float cb,
            ref float r,
            ref float g,
            ref float b,
            ref float a)
        {
            float waveY = baseY + Mathf.Sin(x * 6.0f) * 0.075f;
            float sd = Mathf.Abs(y - waveY) - 0.065f;
            float clipped = Mathf.Max(sd, Mathf.Abs(x) - 0.64f);
            BlendOver(ref r, ref g, ref b, ref a, cr, cg, cb, Cov(clipped));
        }

        private static void PaintCircle(
            float x,
            float y,
            float cx,
            float cy,
            float radius,
            float cr,
            float cg,
            float cb,
            ref float r,
            ref float g,
            ref float b,
            ref float a)
        {
            BlendOver(ref r, ref g, ref b, ref a, cr, cg, cb, Cov(SdCircle(x, y, cx, cy, radius)));
        }

        private static void PaintRing(
            float x,
            float y,
            float cx,
            float cy,
            float radius,
            float halfThick,
            float cr,
            float cg,
            float cb,
            ref float r,
            ref float g,
            ref float b,
            ref float a)
        {
            float sd = Mathf.Abs(SdCircle(x, y, cx, cy, radius)) - halfThick;
            BlendOver(ref r, ref g, ref b, ref a, cr, cg, cb, Cov(sd));
        }

        private static void PaintBox(
            float x,
            float y,
            float cx,
            float cy,
            float hx,
            float hy,
            float radius,
            float cr,
            float cg,
            float cb,
            ref float r,
            ref float g,
            ref float b,
            ref float a)
        {
            BlendOver(ref r, ref g, ref b, ref a, cr, cg, cb, Cov(SdRoundedBox(x, y, cx, cy, hx, hy, radius)));
        }

        private static void PaintSeg(
            float x,
            float y,
            float ax,
            float ay,
            float bx,
            float by,
            float radius,
            float cr,
            float cg,
            float cb,
            ref float r,
            ref float g,
            ref float b,
            ref float a)
        {
            BlendOver(ref r, ref g, ref b, ref a, cr, cg, cb, Cov(SdSegment(x, y, ax, ay, bx, by) - radius));
        }

        private static float SdCircle(float x, float y, float cx, float cy, float r)
        {
            float dx = x - cx;
            float dy = y - cy;
            return Mathf.Sqrt((dx * dx) + (dy * dy)) - r;
        }

        private static float SdRoundedBox(float x, float y, float cx, float cy, float hx, float hy, float r)
        {
            float qx = Mathf.Abs(x - cx) - (hx - r);
            float qy = Mathf.Abs(y - cy) - (hy - r);
            float ox = Mathf.Max(qx, 0f);
            float oy = Mathf.Max(qy, 0f);
            return Mathf.Sqrt((ox * ox) + (oy * oy)) + Mathf.Min(Mathf.Max(qx, qy), 0f) - r;
        }

        private static float SdSegment(float px, float py, float ax, float ay, float bx, float by)
        {
            float pax = px - ax;
            float pay = py - ay;
            float bax = bx - ax;
            float bay = by - ay;
            float denom = (bax * bax) + (bay * bay);
            float h = denom > 1e-6f ? Clamp01(((pax * bax) + (pay * bay)) / denom) : 0f;
            float dx = pax - (bax * h);
            float dy = pay - (bay * h);
            return Mathf.Sqrt((dx * dx) + (dy * dy));
        }

        private static float Cov(float sd)
        {
            // Analytical anti-alias ramp over ~1 subpixel width
            return Clamp01(0.5f - (sd * 24f));
        }

        private static void BlendOver(
            ref float dstR,
            ref float dstG,
            ref float dstB,
            ref float dstA,
            float srcR,
            float srcG,
            float srcB,
            float srcA)
        {
            if (srcA <= 0.0001f)
            {
                return;
            }

            float invSrc = 1f - srcA;
            float outA = srcA + (dstA * invSrc);
            if (outA <= 0.0001f)
            {
                return;
            }

            dstR = ((srcR * srcA) + (dstR * dstA * invSrc)) / outA;
            dstG = ((srcG * srcA) + (dstG * dstA * invSrc)) / outA;
            dstB = ((srcB * srcA) + (dstB * dstA * invSrc)) / outA;
            dstA = outA;
        }

        private static float Clamp01(float v)
        {
            return v < 0f ? 0f : (v > 1f ? 1f : v);
        }

        private static byte ToByte(float v)
        {
            int iv = (int)(Clamp01(v) * 255f + 0.5f);
            return (byte)(iv < 0 ? 0 : (iv > 255 ? 255 : iv));
        }
    }
}
