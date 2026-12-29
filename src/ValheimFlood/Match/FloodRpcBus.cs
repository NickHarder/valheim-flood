#nullable disable
using System;
using System.Collections.Generic;
using Splatform;
using UnityEngine;
using ValheimFlood.Arena;
using ValheimFlood.Combat;
using ValheimFlood.Config;
using ValheimFlood.Core;

namespace ValheimFlood.Match
{
    /// <summary>
    /// Centralized ZRoutedRpc transport for all 12 ValheimFlood (VF_*) RPC channels.
    /// Enforces ZRoutedRpc.Everybody broadcasts, Valheim 1.0 PlatformUserID ("Steam_&lt;id64&gt;")
    /// normalization via FloodPeerIdHelper, and server-side host/admin validation without ZNet.IsDedicated().
    /// </summary>
    public static class FloodRpcBus
    {
        private static bool _registered;

        public static void RegisterRpcs()
        {
            ZRoutedRpc rpc = ZRoutedRpc.instance;
            if (rpc == null || _registered)
            {
                return;
            }

            _registered = true;

            rpc.Register<ZPackage>(FloodRpcNames.MatchState, RPC_MatchState);
            rpc.Register<ZPackage>(FloodRpcNames.WaterState, RPC_WaterState);
            rpc.Register<ZPackage>(FloodRpcNames.EconomySync, RPC_EconomySync);
            rpc.Register<ZPackage>(FloodRpcNames.BuoyancySync, RPC_BuoyancySync);
            rpc.Register<ZPackage>(FloodRpcNames.RaftSinkEvent, RPC_RaftSinkEvent);
            rpc.Register<ZPackage>(FloodRpcNames.ShopPurchaseReq, RPC_ShopPurchaseReq);
            rpc.Register<ZPackage>(FloodRpcNames.UtilityTriggerReq, RPC_UtilityTriggerReq);
            rpc.Register<ZPackage>(FloodRpcNames.ShipZoneSync, RPC_ShipZoneSync);
            rpc.Register<ZPackage>(FloodRpcNames.PowderKegBoom, RPC_PowderKegBoom);
            rpc.Register<ZPackage>(FloodRpcNames.HostCommandReq, RPC_HostCommandReq);
            rpc.Register<ZPackage>(FloodRpcNames.ScoreboardSync, RPC_ScoreboardSync);
            rpc.Register<ZPackage>(FloodRpcNames.BalanceSync, RPC_BalanceSync);
        }

        public static void ResetRegistration()
        {
            _registered = false;
        }

        // -----------------------------------------------------------------
        // Peer Identity & Host/Admin Authorization Helpers
        // -----------------------------------------------------------------

        public static string ResolveLocalPeerId()
        {
            try
            {
                IDistributionPlatform platform = PlatformManager.DistributionPlatform;
                if (platform != null && platform.LocalUser != null)
                {
                    string raw = platform.LocalUser.PlatformUserID.ToString();
                    if (!string.IsNullOrWhiteSpace(raw))
                    {
                        return FloodPeerIdHelper.NormalizePeerId(raw);
                    }
                }
            }
            catch (Exception)
            {
                // Fallback below when platform manager is unavailable.
            }

            if (ZNet.instance != null)
            {
                return "Peer_" + ZNet.GetUID();
            }

            return "LocalHost";
        }

        public static string ResolvePeerIdFromSender(long senderPeerId)
        {
            ZNet znet = ZNet.instance;
            if (znet == null)
            {
                return senderPeerId == 0L ? ResolveLocalPeerId() : "Peer_" + senderPeerId;
            }

            if (senderPeerId == 0L || senderPeerId == ZNet.GetUID())
            {
                return ResolveLocalPeerId();
            }

            ZNetPeer peer = znet.GetPeer(senderPeerId);
            if (peer != null)
            {
                string hostName = peer.m_socket != null ? peer.m_socket.GetHostName() : string.Empty;
                if (!string.IsNullOrWhiteSpace(hostName))
                {
                    return FloodPeerIdHelper.NormalizePeerId(hostName);
                }

                return "Peer_" + peer.m_uid;
            }

            return "Peer_" + senderPeerId;
        }

        /// <summary>
        /// Server-authoritative host/admin permission check using ZNet.GetPeer + FloodPeerIdHelper.NormalizePeerId.
        /// Never calls ZNet.IsDedicated().
        /// </summary>
        public static bool IsPeerHostOrAdmin(long senderPeerId)
        {
            ZNet znet = ZNet.instance;
            if (znet == null || !znet.IsServer())
            {
                return false;
            }

            // Local listen-host or server-originated invocation.
            if (senderPeerId == 0L || senderPeerId == ZNet.GetUID())
            {
                return true;
            }

            ZRoutedRpc rpc = ZRoutedRpc.instance;
            if (rpc != null && senderPeerId == rpc.GetServerPeerID())
            {
                return true;
            }

            ZNetPeer peer = znet.GetPeer(senderPeerId);
            if (peer == null)
            {
                return false;
            }

            string rawHost = peer.m_socket != null ? peer.m_socket.GetHostName() : string.Empty;
            string normalized = FloodPeerIdHelper.NormalizePeerId(rawHost);
            if (string.IsNullOrEmpty(normalized))
            {
                return false;
            }

            if (FloodConfig.IsAdminPeer(normalized))
            {
                return true;
            }

            if (znet.IsAdmin(normalized) || znet.IsAdmin(rawHost))
            {
                return true;
            }

            if (znet.m_adminList != null)
            {
                string numeric = FloodPeerIdHelper.ExtractNumericId(normalized);
                if (znet.ListContainsId(znet.m_adminList, normalized) ||
                    (!string.IsNullOrEmpty(numeric) && znet.ListContainsId(znet.m_adminList, numeric)))
                {
                    return true;
                }
            }

            return false;
        }

        // -----------------------------------------------------------------
        // Server -> Everybody Broadcast Helpers
        // -----------------------------------------------------------------

        public static void BroadcastMatchState(
            FloodGameMode mode,
            FloodPhase phase,
            int roundNum,
            int maxRounds,
            float phaseRemainingSec,
            string arenaOrShipLabel,
            int teamCount)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return;
            }

            var pkg = new ZPackage();
            pkg.Write((int)mode);
            pkg.Write((int)phase);
            pkg.Write(roundNum);
            pkg.Write(maxRounds);
            pkg.Write(phaseRemainingSec);
            pkg.Write(arenaOrShipLabel ?? string.Empty);
            pkg.Write(teamCount);

            InvokeBroadcast(FloodRpcNames.MatchState, pkg);
        }

        public static void BroadcastWaterState(
            float currentWaterY,
            float targetWaterY,
            float riseRate,
            bool isFloodActive)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return;
            }

            var pkg = new ZPackage();
            pkg.Write(currentWaterY);
            pkg.Write(targetWaterY);
            pkg.Write(riseRate);
            pkg.Write(isFloodActive);

            InvokeBroadcast(FloodRpcNames.WaterState, pkg);
        }

        public static void BroadcastEconomy(
            string peerId,
            int teamId,
            int personalGold,
            int teamGold,
            string unlockedItemCsv,
            int basaltCharges)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return;
            }

            var pkg = new ZPackage();
            pkg.Write(FloodPeerIdHelper.NormalizePeerId(peerId));
            pkg.Write(teamId);
            pkg.Write(personalGold);
            pkg.Write(teamGold);
            pkg.Write(unlockedItemCsv ?? string.Empty);
            pkg.Write(basaltCharges);

            InvokeBroadcast(FloodRpcNames.EconomySync, pkg);
        }

        public static void BroadcastBuoyancy(TeamBuoyancySummary summary)
        {
            if (summary == null || ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return;
            }

            var pkg = new ZPackage();
            pkg.Write(summary.TeamId);
            pkg.Write(summary.PieceCount);
            pkg.Write(summary.HullCount);
            pkg.Write(summary.ComponentCount);
            pkg.Write(summary.TotalBuoyancy);
            pkg.Write(summary.TotalWeight);
            pkg.Write(summary.NetBuoyancy);
            pkg.Write(summary.IsAfloat);

            InvokeBroadcast(FloodRpcNames.BuoyancySync, pkg);
        }

        public static void BroadcastRaftSink(int teamId, RaftSinkReason reason, List<Vector3> sunkPositions)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return;
            }

            int count = sunkPositions != null ? Math.Min(sunkPositions.Count, 64) : 0;
            var pkg = new ZPackage();
            pkg.Write(teamId);
            pkg.Write((int)reason);
            pkg.Write(count);
            for (int i = 0; i < count; i++)
            {
                Vector3 p = sunkPositions[i];
                pkg.Write(p.x);
                pkg.Write(p.y);
                pkg.Write(p.z);
            }

            InvokeBroadcast(FloodRpcNames.RaftSinkEvent, pkg);
        }

        public static void BroadcastShipZone(ShipZoneState state)
        {
            if (state == null || ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return;
            }

            var pkg = new ZPackage();
            pkg.Write(state.TeamId);
            pkg.Write((int)state.ShipClass);
            pkg.Write(state.HullHp);
            pkg.Write(state.HullMaxHp);
            pkg.Write(state.MastStagesRemaining);
            pkg.Write(state.MastStageHp);
            pkg.Write(state.MastStageMaxHp);
            pkg.Write(state.RudderHp);
            pkg.Write(state.RudderMaxHp);
            pkg.Write(state.PowderKegHp);
            pkg.Write(state.PowderKegMaxHp);
            pkg.Write(state.PowderKegIntact);
            pkg.Write(state.IsSunk);

            InvokeBroadcast(FloodRpcNames.ShipZoneSync, pkg);
        }

        public static void BroadcastPowderKegBoom(int victimTeamId, string saboteurName, Vector3 worldPos)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return;
            }

            var pkg = new ZPackage();
            pkg.Write(victimTeamId);
            pkg.Write(saboteurName ?? "Unknown Raider");
            pkg.Write(worldPos.x);
            pkg.Write(worldPos.y);
            pkg.Write(worldPos.z);

            InvokeBroadcast(FloodRpcNames.PowderKegBoom, pkg);
        }

        public static void BroadcastScoreboard(List<ScoreboardRow> rows)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return;
            }

            int count = rows != null ? Math.Min(rows.Count, 32) : 0;
            var pkg = new ZPackage();
            pkg.Write(count);
            for (int i = 0; i < count; i++)
            {
                ScoreboardRow r = rows[i];
                pkg.Write(r.PeerId ?? string.Empty);
                pkg.Write(r.DisplayName ?? string.Empty);
                pkg.Write(r.TeamId);
                pkg.Write(r.Gold);
                pkg.Write(r.DamageDealt);
                pkg.Write(r.RoundsWon);
                pkg.Write(r.IsAlive);
            }

            InvokeBroadcast(FloodRpcNames.ScoreboardSync, pkg);
        }

        public static void BroadcastBalanceJson(string balanceJson)
        {
            if (string.IsNullOrWhiteSpace(balanceJson) || ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return;
            }

            var pkg = new ZPackage();
            pkg.Write(balanceJson);
            InvokeBroadcast(FloodRpcNames.BalanceSync, pkg);
        }

        // -----------------------------------------------------------------
        // Client -> Server Request Helpers
        // -----------------------------------------------------------------

        public static void SendShopPurchaseRequest(string itemId)
        {
            if (string.IsNullOrWhiteSpace(itemId))
            {
                return;
            }

            if (ZNet.instance != null && ZNet.instance.IsServer())
            {
                FloodStateMachine.HandleShopPurchaseFromRpc(0L, itemId.Trim());
                return;
            }

            ZRoutedRpc rpc = ZRoutedRpc.instance;
            if (rpc == null)
            {
                return;
            }

            var pkg = new ZPackage();
            pkg.Write(itemId.Trim());
            rpc.InvokeRoutedRPC(rpc.GetServerPeerID(), FloodRpcNames.ShopPurchaseReq, pkg);
        }

        public static void SendUtilityTriggerRequest(FloodUtilityKind kind, Vector3 aimPos)
        {
            if (ZNet.instance != null && ZNet.instance.IsServer())
            {
                FloodStateMachine.HandleUtilityTriggerFromRpc(0L, kind, aimPos);
                return;
            }

            ZRoutedRpc rpc = ZRoutedRpc.instance;
            if (rpc == null)
            {
                return;
            }

            var pkg = new ZPackage();
            pkg.Write((int)kind);
            pkg.Write(aimPos.x);
            pkg.Write(aimPos.y);
            pkg.Write(aimPos.z);
            rpc.InvokeRoutedRPC(rpc.GetServerPeerID(), FloodRpcNames.UtilityTriggerReq, pkg);
        }

        public static void SendHostCommand(string cmd, string arg1 = "", string arg2 = "")
        {
            if (string.IsNullOrWhiteSpace(cmd))
            {
                return;
            }

            if (ZNet.instance != null && ZNet.instance.IsServer())
            {
                FloodStateMachine.HandleHostCommandFromRpc(0L, cmd.Trim(), arg1 ?? string.Empty, arg2 ?? string.Empty);
                return;
            }

            ZRoutedRpc rpc = ZRoutedRpc.instance;
            if (rpc == null)
            {
                return;
            }

            var pkg = new ZPackage();
            pkg.Write(cmd.Trim());
            pkg.Write(arg1 ?? string.Empty);
            pkg.Write(arg2 ?? string.Empty);
            rpc.InvokeRoutedRPC(rpc.GetServerPeerID(), FloodRpcNames.HostCommandReq, pkg);
        }

        private static void InvokeBroadcast(string rpcName, ZPackage pkg)
        {
            ZRoutedRpc rpc = ZRoutedRpc.instance;
            if (rpc == null)
            {
                return;
            }

            rpc.InvokeRoutedRPC(ZRoutedRpc.Everybody, rpcName, pkg);
        }

        // -----------------------------------------------------------------
        // Inbound RPC Receivers
        // -----------------------------------------------------------------

        private static void RPC_MatchState(long sender, ZPackage pkg)
        {
            if (pkg == null)
            {
                return;
            }

            try
            {
                FloodGameMode mode = (FloodGameMode)pkg.ReadInt();
                FloodPhase phase = (FloodPhase)pkg.ReadInt();
                int roundNum = pkg.ReadInt();
                int maxRounds = pkg.ReadInt();
                float phaseRemainingSec = pkg.ReadSingle();
                string arenaOrShipLabel = pkg.ReadString();
                int teamCount = pkg.ReadInt();

                FloodStateMachine.ApplySyncedMatchState(
                    mode,
                    phase,
                    roundNum,
                    maxRounds,
                    phaseRemainingSec,
                    arenaOrShipLabel,
                    teamCount);
            }
            catch (Exception ex)
            {
                Jotunn.Logger.LogWarning($"[FloodRpcBus] Failed to read VF_MatchState: {ex.Message}");
            }
        }

        private static void RPC_WaterState(long sender, ZPackage pkg)
        {
            if (pkg == null)
            {
                return;
            }

            try
            {
                float currentY = pkg.ReadSingle();
                float targetY = pkg.ReadSingle();
                float riseRate = pkg.ReadSingle();
                bool isFloodActive = pkg.ReadBool();

                DynamicWaterController.ApplySyncedWaterState(currentY, targetY, riseRate, isFloodActive);
            }
            catch (Exception ex)
            {
                Jotunn.Logger.LogWarning($"[FloodRpcBus] Failed to read VF_WaterState: {ex.Message}");
            }
        }

        private static void RPC_EconomySync(long sender, ZPackage pkg)
        {
            if (pkg == null)
            {
                return;
            }

            try
            {
                string peerId = pkg.ReadString();
                int teamId = pkg.ReadInt();
                int personalGold = pkg.ReadInt();
                int teamGold = pkg.ReadInt();
                string unlockedCsv = pkg.ReadString();
                int basaltCharges = pkg.ReadInt();

                FloodStateMachine.ApplySyncedEconomy(peerId, teamId, personalGold, teamGold, unlockedCsv, basaltCharges);
            }
            catch (Exception ex)
            {
                Jotunn.Logger.LogWarning($"[FloodRpcBus] Failed to read VF_EconomySync: {ex.Message}");
            }
        }

        private static void RPC_BuoyancySync(long sender, ZPackage pkg)
        {
            if (pkg == null)
            {
                return;
            }

            try
            {
                var summary = new TeamBuoyancySummary
                {
                    TeamId = pkg.ReadInt(),
                    PieceCount = pkg.ReadInt(),
                    HullCount = pkg.ReadInt(),
                    ComponentCount = pkg.ReadInt(),
                    TotalBuoyancy = pkg.ReadSingle(),
                    TotalWeight = pkg.ReadSingle(),
                    NetBuoyancy = pkg.ReadSingle(),
                    IsAfloat = pkg.ReadBool()
                };

                FloodStateMachine.ApplySyncedBuoyancy(summary);
            }
            catch (Exception ex)
            {
                Jotunn.Logger.LogWarning($"[FloodRpcBus] Failed to read VF_BuoyancySync: {ex.Message}");
            }
        }

        private static void RPC_RaftSinkEvent(long sender, ZPackage pkg)
        {
            if (pkg == null)
            {
                return;
            }

            try
            {
                int teamId = pkg.ReadInt();
                RaftSinkReason reason = (RaftSinkReason)pkg.ReadInt();
                int count = Mathf.Clamp(pkg.ReadInt(), 0, 64);
                var positions = new List<Vector3>(count);
                for (int i = 0; i < count; i++)
                {
                    float x = pkg.ReadSingle();
                    float y = pkg.ReadSingle();
                    float z = pkg.ReadSingle();
                    positions.Add(new Vector3(x, y, z));
                }

                FloodStateMachine.ApplyRaftSinkVisuals(teamId, reason, positions);
            }
            catch (Exception ex)
            {
                Jotunn.Logger.LogWarning($"[FloodRpcBus] Failed to read VF_RaftSinkEvent: {ex.Message}");
            }
        }

        private static void RPC_ShopPurchaseReq(long sender, ZPackage pkg)
        {
            if (pkg == null || ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return;
            }

            try
            {
                string itemId = pkg.ReadString();
                FloodStateMachine.HandleShopPurchaseFromRpc(sender, itemId);
            }
            catch (Exception ex)
            {
                Jotunn.Logger.LogWarning($"[FloodRpcBus] Failed to read VF_ShopPurchaseReq: {ex.Message}");
            }
        }

        private static void RPC_UtilityTriggerReq(long sender, ZPackage pkg)
        {
            if (pkg == null || ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return;
            }

            try
            {
                FloodUtilityKind kind = (FloodUtilityKind)pkg.ReadInt();
                float x = pkg.ReadSingle();
                float y = pkg.ReadSingle();
                float z = pkg.ReadSingle();
                FloodStateMachine.HandleUtilityTriggerFromRpc(sender, kind, new Vector3(x, y, z));
            }
            catch (Exception ex)
            {
                Jotunn.Logger.LogWarning($"[FloodRpcBus] Failed to read VF_UtilityTriggerReq: {ex.Message}");
            }
        }

        private static void RPC_ShipZoneSync(long sender, ZPackage pkg)
        {
            if (pkg == null)
            {
                return;
            }

            try
            {
                var state = new ShipZoneState
                {
                    TeamId = pkg.ReadInt(),
                    ShipClass = (FloodShipClass)pkg.ReadInt(),
                    HullHp = pkg.ReadSingle(),
                    HullMaxHp = pkg.ReadSingle(),
                    MastStagesRemaining = pkg.ReadInt(),
                    MastStageHp = pkg.ReadSingle(),
                    MastStageMaxHp = pkg.ReadSingle(),
                    RudderHp = pkg.ReadSingle(),
                    RudderMaxHp = pkg.ReadSingle(),
                    PowderKegHp = pkg.ReadSingle(),
                    PowderKegMaxHp = pkg.ReadSingle(),
                    PowderKegIntact = pkg.ReadBool(),
                    IsSunk = pkg.ReadBool()
                };

                DrakkarShipEngine.ApplySyncedZoneState(state);
            }
            catch (Exception ex)
            {
                Jotunn.Logger.LogWarning($"[FloodRpcBus] Failed to read VF_ShipZoneSync: {ex.Message}");
            }
        }

        private static void RPC_PowderKegBoom(long sender, ZPackage pkg)
        {
            if (pkg == null)
            {
                return;
            }

            try
            {
                int victimTeamId = pkg.ReadInt();
                string saboteurName = pkg.ReadString();
                float x = pkg.ReadSingle();
                float y = pkg.ReadSingle();
                float z = pkg.ReadSingle();

                FloodStateMachine.ApplyPowderKegBoomVisuals(victimTeamId, saboteurName, new Vector3(x, y, z));
            }
            catch (Exception ex)
            {
                Jotunn.Logger.LogWarning($"[FloodRpcBus] Failed to read VF_PowderKegBoom: {ex.Message}");
            }
        }

        private static void RPC_HostCommandReq(long sender, ZPackage pkg)
        {
            if (pkg == null || ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return;
            }

            if (!IsPeerHostOrAdmin(sender))
            {
                Jotunn.Logger.LogWarning($"[FloodRpcBus] Rejected unauthorized host command from peer {sender}.");
                return;
            }

            try
            {
                string cmd = pkg.ReadString();
                string arg1 = pkg.ReadString();
                string arg2 = pkg.ReadString();
                FloodStateMachine.HandleHostCommandFromRpc(sender, cmd, arg1, arg2);
            }
            catch (Exception ex)
            {
                Jotunn.Logger.LogWarning($"[FloodRpcBus] Failed to read VF_HostCommandReq: {ex.Message}");
            }
        }

        private static void RPC_ScoreboardSync(long sender, ZPackage pkg)
        {
            if (pkg == null)
            {
                return;
            }

            try
            {
                int count = Mathf.Clamp(pkg.ReadInt(), 0, 32);
                var rows = new List<ScoreboardRow>(count);
                for (int i = 0; i < count; i++)
                {
                    rows.Add(new ScoreboardRow
                    {
                        PeerId = pkg.ReadString(),
                        DisplayName = pkg.ReadString(),
                        TeamId = pkg.ReadInt(),
                        Gold = pkg.ReadInt(),
                        DamageDealt = pkg.ReadSingle(),
                        RoundsWon = pkg.ReadInt(),
                        IsAlive = pkg.ReadBool()
                    });
                }

                FloodStateMachine.ApplySyncedScoreboard(rows);
            }
            catch (Exception ex)
            {
                Jotunn.Logger.LogWarning($"[FloodRpcBus] Failed to read VF_ScoreboardSync: {ex.Message}");
            }
        }

        private static void RPC_BalanceSync(long sender, ZPackage pkg)
        {
            if (pkg == null)
            {
                return;
            }

            try
            {
                string json = pkg.ReadString();
                if (!string.IsNullOrWhiteSpace(json))
                {
                    FloodBalanceConfig.ApplyRemoteJson(json, out _);
                }
            }
            catch (Exception ex)
            {
                Jotunn.Logger.LogWarning($"[FloodRpcBus] Failed to read VF_BalanceSync: {ex.Message}");
            }
        }
    }
}
