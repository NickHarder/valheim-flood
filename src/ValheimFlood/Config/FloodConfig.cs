#nullable disable
using System;
using BepInEx.Configuration;
using UnityEngine;
using ValheimFlood.Core;

namespace ValheimFlood.Config
{
    /// <summary>
    /// BepInEx configuration entries for ValheimFlood v1.0.0.
    /// Hotkeys (F7, N, O, P) and NW sector (-4096, 5600, 4096) are strictly isolated from sibling suite mods.
    /// </summary>
    public static class FloodConfig
    {
        public static ConfigEntry<KeyCode> MenuKey { get; private set; }
        public static ConfigEntry<KeyCode> ShopKey { get; private set; }
        public static ConfigEntry<KeyCode> ScoreboardKey { get; private set; }
        public static ConfigEntry<KeyCode> UtilityKey { get; private set; }

        public static ConfigEntry<float> BasinCenterX { get; private set; }
        public static ConfigEntry<float> BasinFloorY { get; private set; }
        public static ConfigEntry<float> BasinCenterZ { get; private set; }
        public static ConfigEntry<string> BasinPlacementMode { get; private set; }

        public static ConfigEntry<FloodGameMode> DefaultMode { get; private set; }
        public static ConfigEntry<string> DefaultBasinName { get; private set; }
        public static ConfigEntry<FloodShipClass> DefaultShipClass { get; private set; }
        public static ConfigEntry<int> DefaultRoundCount { get; private set; }
        public static ConfigEntry<int> DefaultBotCount { get; private set; }
        public static ConfigEntry<bool> DebugLogging { get; private set; }
        public static ConfigEntry<string> AdminSteamIds { get; private set; }
        public static ConfigEntry<bool> AutoCleanupOrphansOnBoot { get; private set; }
        public static ConfigEntry<float> UiScale { get; private set; }

        public static void Bind(ConfigFile config)
        {
            if (config == null)
            {
                throw new ArgumentNullException(nameof(config));
            }

            MenuKey = config.Bind(
                "Hotkeys",
                "MenuKey",
                KeyCode.F7,
                "Toggle the ValheimFlood Host Menu modal (default: F7; zero overlap with PropHunt/TTT/Deathrun).");

            ShopKey = config.Bind(
                "Hotkeys",
                "ShopKey",
                KeyCode.N,
                "Toggle the Haldor Gold Build & Weapon Shop modal (default: N).");

            ScoreboardKey = config.Bind(
                "Hotkeys",
                "ScoreboardKey",
                KeyCode.O,
                "Toggle the ValheimFlood match scoreboard overlay (default: O).");

            UtilityKey = config.Bind(
                "Hotkeys",
                "UtilityKey",
                KeyCode.P,
                "Trigger active utility: Basalt Bomb (Flood modes) or Deck Plank Repair (Drakkar Ship Wars) (default: P).");

            BasinCenterX = config.Bind(
                "WorldSector",
                "BasinCenterX",
                FloodConstants.BasinCenterX,
                "Sky Basin center X coordinate in NW coexistence quadrant (default: -4096).");

            BasinFloorY = config.Bind(
                "WorldSector",
                "BasinFloorY",
                FloodConstants.BasinFloorY,
                "Sky Basin floor Y elevation clearing dungeons and terrain (default: 5600).");

            BasinCenterZ = config.Bind(
                "WorldSector",
                "BasinCenterZ",
                FloodConstants.BasinCenterZ,
                "Sky Basin center Z coordinate in NW coexistence quadrant (default: 4096).");

            BasinPlacementMode = config.Bind(
                "WorldSector",
                "BasinPlacementMode",
                "CoastalOcean",
                new ConfigDescription(
                    "Placement mode for Raft Survival basins: CoastalOcean (default real Y=30m Valheim coastal harbor with rolling waves), OpenWorldCoast (near host shoreline / /flood here), or SkyBasinFallback (legacy Y=5600m sky basin).",
                    new AcceptableValueList<string>("CoastalOcean", "OpenWorldCoast", "SkyBasinFallback")));

            DefaultMode = config.Bind(
                "MatchDefaults",
                "DefaultMode",
                FloodGameMode.ClassicFlood,
                "Default ValheimFlood game mode selected in the Host Menu.");

            DefaultBasinName = config.Bind(
                "MatchDefaults",
                "DefaultBasinName",
                "MeadhallBasin",
                "Default Sky Basin blueprint name (MeadhallBasin, DvergrAtoll, AshlandsCaldera).");

            DefaultShipClass = config.Bind(
                "MatchDefaults",
                "DefaultShipClass",
                FloodShipClass.Drakkar,
                "Default warship class for Drakkar Ship Wars (Drakkar or Karve).");

            DefaultRoundCount = config.Bind(
                "MatchDefaults",
                "DefaultRoundCount",
                5,
                new ConfigDescription(
                    "Default number of rounds per match.",
                    new AcceptableValueRange<int>(1, 20)));

            DefaultBotCount = config.Bind(
                "MatchDefaults",
                "DefaultBotCount",
                2,
                new ConfigDescription(
                    "Default number of AI rival rafts/crews in Practice Dockyard mode.",
                    new AcceptableValueRange<int>(1, 3)));

            DebugLogging = config.Bind(
                "Server",
                "DebugLogging",
                false,
                "Enable verbose ValheimFlood diagnostic logging.");

            AdminSteamIds = config.Bind(
                "Server",
                "AdminSteamIds",
                string.Empty,
                "Comma-separated Steam64 or Steam_<id64> peer IDs allowed to invoke host match commands on dedicated servers.");

            AutoCleanupOrphansOnBoot = config.Bind(
                "Server",
                "AutoCleanupOrphansOnBoot",
                true,
                "Automatically sweep orphaned vf_round_piece ZDOs in the NW sky sector after an unexpected crash.");

            UiScale = config.Bind(
                "UI",
                "UiScale",
                1.0f,
                new ConfigDescription(
                    "Multiplier for 1440p/4K HUD and modal scaling (0.75 - 2.0, default: 1.0).",
                    new AcceptableValueRange<float>(0.75f, 2.0f)));
        }

        public static string FormatKeyCode(KeyCode key)
        {
            return FloodKeycapFormatter.FormatKeyCodeName(key.ToString());
        }

        public static string MenuKeyLabel =>
            FormatKeyCode(MenuKey != null ? MenuKey.Value : KeyCode.F7);

        public static string ShopKeyLabel =>
            FormatKeyCode(ShopKey != null ? ShopKey.Value : KeyCode.N);

        public static string ScoreboardKeyLabel =>
            FormatKeyCode(ScoreboardKey != null ? ScoreboardKey.Value : KeyCode.O);

        public static string UtilityKeyLabel =>
            FormatKeyCode(UtilityKey != null ? UtilityKey.Value : KeyCode.P);

        public static string ApplyDynamicKeycaps(string text)
        {
            return FloodKeycapFormatter.ApplyDynamicKeycaps(
                text,
                MenuKeyLabel,
                ShopKeyLabel,
                ScoreboardKeyLabel,
                UtilityKeyLabel);
        }

        public static string GetEffectiveBasinPlacementMode()
        {
            string raw = BasinPlacementMode != null ? BasinPlacementMode.Value : "CoastalOcean";
            if (string.Equals(raw, "OpenWorldCoast", StringComparison.OrdinalIgnoreCase))
            {
                return "OpenWorldCoast";
            }

            if (string.Equals(raw, "SkyBasinFallback", StringComparison.OrdinalIgnoreCase))
            {
                return "SkyBasinFallback";
            }

            return "CoastalOcean";
        }

        public static bool IsAdminPeer(string rawPeerId)
        {
            string normalizedTarget = FloodPeerIdHelper.NormalizePeerId(rawPeerId);
            if (string.IsNullOrEmpty(normalizedTarget))
            {
                return false;
            }

            string allowlist = AdminSteamIds != null ? AdminSteamIds.Value : string.Empty;
            if (string.IsNullOrWhiteSpace(allowlist))
            {
                return false;
            }

            string[] parts = allowlist.Split(new[] { ',', ';', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                if (FloodPeerIdHelper.AreSamePeer(parts[i], normalizedTarget))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
