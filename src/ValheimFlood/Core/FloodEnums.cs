#nullable disable
using System;

namespace ValheimFlood.Core
{
    public enum FloodGameMode
    {
        ClassicFlood = 0,
        TeamFlood = 1,
        DrakkarWars = 2,
        PracticeDockyard = 3,
        RagnarokArmada = 4
    }

    public enum FloodPhase
    {
        Idle = 0,
        Lobby = 1,
        Build = 2,
        FloodRise = 3,
        Fight = 4,
        RoundEnd = 5,
        MatchOver = 6
    }

    public enum FloodShipClass
    {
        Drakkar = 0,
        Karve = 1,
        Raft = 2,
        Longship = 3
    }

    public enum FloodShipZone
    {
        Hull = 0,
        Mast = 1,
        Rudder = 2,
        PowderKeg = 3
    }

    public enum RaftSinkReason
    {
        None = 0,
        NoHullFoundation = 1,
        NegativeBuoyancy = 2,
        DisconnectedCluster = 3,
        ManualClear = 4
    }

    public enum FloodUtilityKind
    {
        BasaltBomb = 0,
        PlankRepair = 1
    }

    public static class FloodConstants
    {
        public const string PluginGuid = "com.nharder.valheimflood";
        public const string PluginName = "ValheimFlood";
        public const string PluginVersion = "1.2.0";

        public const string CrossModMutexKey = "ValheimPartyMods.ActiveGamemode";
        public const string CrossModMutexToken = "Flood";

        // NW Quadrant Sky Basin coordinates (>= 8,192m from sibling party mod arenas)
        public const float BasinCenterX = -4096f;
        public const float BasinFloorY = 5600f;
        public const float BasinCenterZ = 4096f;

        public const float BuildDeckY = 5605.5f;
        public const float DryWaterY = 5598.0f;
        public const float FloodTargetWaterY = 5606.5f;

        // NW Quadrant Deep Ocean scanner bounds for Drakkar Ship Wars
        public const float OceanScanMinX = -5200f;
        public const float OceanScanMaxX = -3000f;
        public const float OceanScanMinZ = 3000f;
        public const float OceanScanMaxZ = 5200f;
        public const float OceanClearanceRadius = 220f;
        public const float OceanDeepHeightThreshold = 10f;
        public const float SeaLevelY = 30.0f;
    }

    public static class FloodZdoKeys
    {
        public const string RoundPiece = "vf_round_piece";
        public const string BasinStatic = "vf_basin_static";
        public const string DockScaffold = "vf_dock_scaffold";
        public const string RaftPiece = "vf_raft_piece";
        public const string OwnerTeam = "vf_owner_team";
        public const string PieceId = "vf_piece_id";
        public const string BasaltPad = "vf_basalt_pad";
        public const string ShipTeam = "vf_ship_team";
        public const string ShipCatapult = "vf_ship_catapult";
        public const string PowderKeg = "vf_powder_keg";
        public const string Leviathan = "vf_leviathan";
        public const string FlotsamCrate = "vf_flotsam_crate";
        public const string OvertimeGjall = "vf_overtime_gjall";
        public const string YardarmGrapple = "vf_yardarm_grapple";
        public const string ArmadaEnemyTag = "vf_armada_enemy";

        public static readonly string[] AllAllowedKeys =
        {
            RoundPiece,
            BasinStatic,
            DockScaffold,
            RaftPiece,
            OwnerTeam,
            PieceId,
            BasaltPad,
            ShipTeam,
            ShipCatapult,
            PowderKeg,
            Leviathan,
            FlotsamCrate,
            OvertimeGjall,
            YardarmGrapple,
            ArmadaEnemyTag
        };

        public static bool IsAllowedKey(string key)
        {
            if (string.IsNullOrEmpty(key))
            {
                return false;
            }

            for (int i = 0; i < AllAllowedKeys.Length; i++)
            {
                if (string.Equals(AllAllowedKeys[i], key, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }
    }

    public static class FloodRpcNames
    {
        public const string MatchState = "VF_MatchState";
        public const string WaterState = "VF_WaterState";
        public const string EconomySync = "VF_EconomySync";
        public const string BuoyancySync = "VF_BuoyancySync";
        public const string RaftSinkEvent = "VF_RaftSinkEvent";
        public const string ShopPurchaseReq = "VF_ShopPurchaseReq";
        public const string UtilityTriggerReq = "VF_UtilityTriggerReq";
        public const string ShipZoneSync = "VF_ShipZoneSync";
        public const string PowderKegBoom = "VF_PowderKegBoom";
        public const string HostCommandReq = "VF_HostCommandReq";
        public const string ScoreboardSync = "VF_ScoreboardSync";
        public const string BalanceSync = "VF_BalanceSync";
        public const string RegisterPieceReq = "VF_RegisterPieceReq";
        public const string DismantlePieceReq = "VF_DismantlePieceReq";
        public const string GrantConsumable = "VF_GrantConsumable";
        public const string BotSync = "VF_BotSync";
        public const string StarterRaftReq = "VF_StarterRaftReq";
        public const string MatchAwardsSync = "VF_MatchAwardsSync";
        public const string CustomBasinSync = "VF_CustomBasinSync";
        public const string WindSquallSync = "VF_WindSquallSync";
        public const string PhaseBanner = "VF_PhaseBanner";
        public const string HarpoonWinchReq = "VF_HarpoonWinchReq";
        public const string ArmadaWaveSync = "VF_ArmadaWaveSync";
    }

    /// <summary>
    /// Shared AppDomain mutex ensuring ValheimFlood never runs concurrently with sibling
    /// Valheim party gamemodes (ValheimPropHunt, ValheimTTT, ValheimDeathrun, etc.).
    /// </summary>
    public static class FloodCrossModMutex
    {
        private static readonly object MutexLock = new object();

        public static bool TryAcquire(out string blockingMod)
        {
            lock (MutexLock)
            {
                string current = AppDomain.CurrentDomain.GetData(FloodConstants.CrossModMutexKey) as string;
                if (!string.IsNullOrWhiteSpace(current) &&
                    !string.Equals(current, FloodConstants.CrossModMutexToken, StringComparison.OrdinalIgnoreCase))
                {
                    blockingMod = current.Trim();
                    return false;
                }

                AppDomain.CurrentDomain.SetData(FloodConstants.CrossModMutexKey, FloodConstants.CrossModMutexToken);
                blockingMod = string.Empty;
                return true;
            }
        }

        public static void ReleaseIfOwned()
        {
            lock (MutexLock)
            {
                string current = AppDomain.CurrentDomain.GetData(FloodConstants.CrossModMutexKey) as string;
                if (string.Equals(current, FloodConstants.CrossModMutexToken, StringComparison.OrdinalIgnoreCase))
                {
                    AppDomain.CurrentDomain.SetData(FloodConstants.CrossModMutexKey, null);
                }
            }
        }

        public static bool IsOwnedByFlood()
        {
            lock (MutexLock)
            {
                string current = AppDomain.CurrentDomain.GetData(FloodConstants.CrossModMutexKey) as string;
                return string.Equals(current, FloodConstants.CrossModMutexToken, StringComparison.OrdinalIgnoreCase);
            }
        }

        public static bool IsOtherModActive(out string otherMod)
        {
            lock (MutexLock)
            {
                string current = AppDomain.CurrentDomain.GetData(FloodConstants.CrossModMutexKey) as string;
                if (!string.IsNullOrWhiteSpace(current) &&
                    !string.Equals(current, FloodConstants.CrossModMutexToken, StringComparison.OrdinalIgnoreCase))
                {
                    otherMod = current.Trim();
                    return true;
                }

                otherMod = string.Empty;
                return false;
            }
        }
    }
}
