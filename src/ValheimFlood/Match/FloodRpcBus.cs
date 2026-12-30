#nullable disable
using System;
using System.Collections.Generic;
using Jotunn.Managers;
using Splatform;
using UnityEngine;
using ValheimFlood.Arena;
using ValheimFlood.Combat;
using ValheimFlood.Config;
using ValheimFlood.Core;
using ValheimFlood.UI;

namespace ValheimFlood.Match
{
    /// <summary>
    /// Centralized ZRoutedRpc transport for all 21 ValheimFlood (VF_*) RPC channels.
    /// Enforces ZRoutedRpc.Everybody broadcasts, authoritative server-sender validation on every
    /// client-facing RPC handler, Valheim 1.0 PlatformUserID ("Steam_&lt;id64&gt;") normalization via
    /// FloodPeerIdHelper, and server-side host/admin validation without ZNet.IsDedicated().
    /// </summary>
    public static class FloodRpcBus
    {
        private const int MaxCustomBasinBytes = 262144;
        private const float PowderKegKnockbackRadiusMeters = 10f;
        private const float PowderKegHorizontalImpulse = 10f;
        private const float PowderKegUpwardImpulse = 16f;

        private static bool _registered;

        // -----------------------------------------------------------------
        // Typed Server Inbound Events
        // -----------------------------------------------------------------

        public static event Action<long, ZDOID, string, Vector3> OnRegisterPieceReqServer;
        public static event Action<long, int, ZDOID, string> OnDismantlePieceReqServer;
        public static event Action<long, string, bool> OnStarterRaftReqServer;
        public static event Action<long, ZDOID, Vector3> OnHarpoonWinchReqServer;

        // -----------------------------------------------------------------
        // Typed Client Inbound Events
        // -----------------------------------------------------------------

        public static event Action<FloodMatchStateSnapshot> OnMatchStateSnapshotClient;
        public static event Action<ShipZoneSync> OnShipZoneSyncClient;
        public static event Action<int, Vector3, List<FloodSunkPieceVisualInfo>> OnRaftSinkVisualsClient;
        public static event Action<int, string, Vector3> OnPowderKegBoomClient;
        public static event Action<string, int> OnGrantConsumableClient;
        public static event Action<List<FloodBotSyncEntry>> OnBotSyncClient;
        public static event Action<FloodMatchAwardsData> OnMatchAwardsClient;
        public static event Action<string, byte[]> OnCustomBasinClient;
        public static event Action<FloodWindSquallData> OnWindSquallClient;
        public static event Action<FloodPhaseBannerData> OnPhaseBannerClient;
        public static event Action<ArmadaWaveSyncData> OnArmadaWaveSyncClient;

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

            // v1.1.0 channels
            rpc.Register<ZPackage>(FloodRpcNames.RegisterPieceReq, RPC_RegisterPieceReq);
            rpc.Register<ZPackage>(FloodRpcNames.DismantlePieceReq, RPC_DismantlePieceReq);
            rpc.Register<ZPackage>(FloodRpcNames.GrantConsumable, RPC_GrantConsumable);
            rpc.Register<ZPackage>(FloodRpcNames.BotSync, RPC_BotSync);
            rpc.Register<ZPackage>(FloodRpcNames.StarterRaftReq, RPC_StarterRaftReq);
            rpc.Register<ZPackage>(FloodRpcNames.MatchAwardsSync, RPC_MatchAwardsSync);
            rpc.Register<ZPackage>(FloodRpcNames.CustomBasinSync, RPC_CustomBasinSync);
            rpc.Register<ZPackage>(FloodRpcNames.WindSquallSync, RPC_WindSquallSync);
            rpc.Register<ZPackage>(FloodRpcNames.PhaseBanner, RPC_PhaseBanner);
            rpc.Register<ZPackage>(FloodRpcNames.HarpoonWinchReq, RPC_HarpoonWinchReq);
            rpc.Register<ZPackage>(FloodRpcNames.ArmadaWaveSync, RPC_ArmadaWaveSync);
        }

        public static void ResetRegistration()
        {
            _registered = false;
        }

        // -----------------------------------------------------------------
        // Peer Identity, Sender Validation & Host/Admin Authorization Helpers
        // -----------------------------------------------------------------

        /// <summary>
        /// Anti-spoofing guard for all client-facing RPC handlers.
        /// Accepts only messages originating from the authoritative server peer.
        /// </summary>
        public static bool IsFromAuthoritativeServer(long senderPeerId)
        {
            ZNet znet = ZNet.instance;
            if (znet == null)
            {
                return false;
            }

            if (znet.IsServer())
            {
                return senderPeerId == 0L ||
                       senderPeerId == ZNet.GetUID() ||
                       (ZRoutedRpc.instance != null && senderPeerId == ZRoutedRpc.instance.GetServerPeerID());
            }

            return ZRoutedRpc.instance != null && senderPeerId == ZRoutedRpc.instance.GetServerPeerID();
        }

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
        // Server -> Everybody Broadcast & Unicast Helpers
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
            BroadcastMatchState(
                mode,
                phase,
                roundNum,
                maxRounds,
                phaseRemainingSec,
                arenaOrShipLabel,
                teamCount,
                Vector3.zero,
                Vector3.zero,
                Vector3.zero,
                0,
                0);
        }

        public static void BroadcastMatchState(
            FloodGameMode mode,
            FloodPhase phase,
            int roundNum,
            int maxRounds,
            float phaseRemainingSec,
            string arenaOrShipLabel,
            int teamCount,
            Vector3 oceanCenter,
            Vector3 redDeckSpawn,
            Vector3 blueDeckSpawn,
            int readyCount = 0,
            int livingHumanCount = 0)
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

            // v1.1.0 backward-safe extended fields
            pkg.Write(oceanCenter.x);
            pkg.Write(oceanCenter.y);
            pkg.Write(oceanCenter.z);
            pkg.Write(redDeckSpawn.x);
            pkg.Write(redDeckSpawn.y);
            pkg.Write(redDeckSpawn.z);
            pkg.Write(blueDeckSpawn.x);
            pkg.Write(blueDeckSpawn.y);
            pkg.Write(blueDeckSpawn.z);
            pkg.Write(readyCount);
            pkg.Write(livingHumanCount);

            // v1.2.0 backward-safe dynamic Coastal Harbor / ActiveBasinOrigin trailing fields
            Vector3 basinOrigin = FloodBasinManager.ActiveBasinOrigin;
            pkg.Write(basinOrigin.x);
            pkg.Write(basinOrigin.y);
            pkg.Write(basinOrigin.z);

            InvokeBroadcast(FloodRpcNames.MatchState, pkg);
        }

        public static void BroadcastMatchState(FloodMatchStateSnapshot snapshot)
        {
            if (snapshot == null)
            {
                return;
            }

            BroadcastMatchState(
                snapshot.Mode,
                snapshot.Phase,
                snapshot.RoundNum,
                snapshot.MaxRounds,
                snapshot.PhaseRemainingSec,
                snapshot.ArenaOrShipLabel,
                snapshot.TeamCount,
                new Vector3(snapshot.OceanCenterX, snapshot.OceanCenterY, snapshot.OceanCenterZ),
                new Vector3(snapshot.RedDeckSpawnX, snapshot.RedDeckSpawnY, snapshot.RedDeckSpawnZ),
                new Vector3(snapshot.BlueDeckSpawnX, snapshot.BlueDeckSpawnY, snapshot.BlueDeckSpawnZ),
                snapshot.ReadyCount,
                snapshot.LivingHumanCount);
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

            // v1.2.0 backward-safe dynamic Coastal Harbor / ActiveBasinOrigin trailing fields
            Vector3 basinOrigin = FloodBasinManager.ActiveBasinOrigin;
            pkg.Write(basinOrigin.x);
            pkg.Write(basinOrigin.y);
            pkg.Write(basinOrigin.z);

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
            BroadcastRaftSink(teamId, reason, sunkPositions, sunkVisuals: null);
        }

        public static void BroadcastRaftSink(
            int teamId,
            RaftSinkReason reason,
            List<Vector3> sunkPositions,
            IReadOnlyList<FloodSunkPieceVisualInfo> sunkVisuals)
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

            // v1.1.0 backward-safe sinking piece visual payloads (capped at 24)
            int visualCount = sunkVisuals != null ? Math.Min(sunkVisuals.Count, 24) : 0;
            pkg.Write(visualCount);
            for (int i = 0; i < visualCount; i++)
            {
                FloodSunkPieceVisualInfo v = sunkVisuals[i];
                pkg.Write(v != null ? (v.PrefabName ?? string.Empty) : string.Empty);
                pkg.Write(v != null ? v.PosX : 0f);
                pkg.Write(v != null ? v.PosY : 0f);
                pkg.Write(v != null ? v.PosZ : 0f);
                pkg.Write(v != null ? v.RotX : 0f);
                pkg.Write(v != null ? v.RotY : 0f);
                pkg.Write(v != null ? v.RotZ : 0f);
                pkg.Write(v != null ? v.RotW : 1f);
            }

            InvokeBroadcast(FloodRpcNames.RaftSinkEvent, pkg);
        }

        public static void BroadcastShipZone(ShipZoneState state)
        {
            if (state == null)
            {
                return;
            }

            BroadcastShipZoneSync(
                state,
                new Vector3(state.OceanCenterX, state.OceanCenterY, state.OceanCenterZ),
                new Vector3(state.ShipPosX, state.ShipPosY, state.ShipPosZ),
                state.MastSnapped);
        }

        public static void BroadcastShipZoneSync(
            ShipZoneState state,
            Vector3 oceanCenter,
            Vector3 shipPos,
            bool mastSnapped = false)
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

            // v1.1.0 backward-safe extended fields
            pkg.Write(oceanCenter.x);
            pkg.Write(oceanCenter.y);
            pkg.Write(oceanCenter.z);
            pkg.Write(shipPos.x);
            pkg.Write(shipPos.y);
            pkg.Write(shipPos.z);
            pkg.Write(mastSnapped);

            // v1.1.2 backward-safe Maelstrom & Harpoon Winch hazard sync fields
            DrakkarShipEngine.GetSyncedHazardParams(
                out bool maelstromActive,
                out float maelstromRadius,
                out bool winchActive,
                out int winchTeamA,
                out int winchTeamB,
                out float winchRemainingSec,
                out float winchForce);
            pkg.Write(maelstromActive);
            pkg.Write(maelstromRadius);
            pkg.Write(winchActive);
            pkg.Write(winchTeamA);
            pkg.Write(winchTeamB);
            pkg.Write(winchRemainingSec);
            pkg.Write(winchForce);

            InvokeBroadcast(FloodRpcNames.ShipZoneSync, pkg);
        }

        public static void BroadcastShipZoneSync(ShipZoneSync sync)
        {
            if (sync == null || sync.State == null)
            {
                return;
            }

            BroadcastShipZoneSync(
                sync.State,
                new Vector3(sync.OceanCenterX, sync.OceanCenterY, sync.OceanCenterZ),
                new Vector3(sync.ShipPosX, sync.ShipPosY, sync.ShipPosZ),
                sync.MastSnapped);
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

        public static void SendGrantConsumableToPeer(long targetPeerId, string prefabName, int quantity)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer() || string.IsNullOrWhiteSpace(prefabName) || quantity <= 0)
            {
                return;
            }

            string cleanPrefab = FloodCatalog.CleanPrefabName(prefabName);
            int safeQty = Math.Max(1, Math.Min(quantity, 50));

            ZRoutedRpc rpc = ZRoutedRpc.instance;
            if (targetPeerId == 0L ||
                targetPeerId == ZNet.GetUID() ||
                (rpc != null && targetPeerId == rpc.GetServerPeerID()))
            {
                OnGrantConsumableClient?.Invoke(cleanPrefab, safeQty);
                return;
            }

            if (rpc == null)
            {
                return;
            }

            var pkg = new ZPackage();
            pkg.Write(cleanPrefab);
            pkg.Write(safeQty);
            rpc.InvokeRoutedRPC(targetPeerId, FloodRpcNames.GrantConsumable, pkg);
        }

        public static void BroadcastBotSync(IReadOnlyList<FloodBotSyncEntry> bots)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return;
            }

            int count = bots != null ? Math.Min(bots.Count, 64) : 0;
            var pkg = new ZPackage();
            pkg.Write(count);

            for (int i = 0; i < count; i++)
            {
                FloodBotSyncEntry b = bots[i];
                pkg.Write(b != null ? b.BotId : 0);
                pkg.Write(b != null ? b.TeamId : 0);
                pkg.Write(b != null ? b.Role : (byte)0);
                pkg.Write(b != null ? (b.DisplayName ?? string.Empty) : string.Empty);
                pkg.Write(b != null ? b.PosX : 0f);
                pkg.Write(b != null ? b.PosY : 0f);
                pkg.Write(b != null ? b.PosZ : 0f);
                pkg.Write(b != null ? b.YawDeg : 0f);
                pkg.Write(b != null ? b.Speed : 0f);
                pkg.Write(b != null ? b.ActionFlags : (byte)0);
                pkg.Write(b != null ? b.WeaponHash : 0);
                pkg.Write(b != null ? b.ChestHash : 0);
                pkg.Write(b != null ? b.LegHash : 0);
                pkg.Write(b != null ? b.HelmetHash : 0);
                pkg.Write(b != null ? b.CapeHash : 0);
                pkg.Write(b != null ? b.ShieldHash : 0);
                pkg.Write(b != null ? b.HairHash : 0);
                pkg.Write(b != null ? b.BeardHash : 0);
                pkg.Write(b != null ? b.Hp : 0f);
                pkg.Write(b != null ? b.MaxHp : 0f);
                pkg.Write(b != null && b.IsAlive);
            }

            InvokeBroadcast(FloodRpcNames.BotSync, pkg);
        }

        public static void BroadcastMatchAwards(FloodMatchAwardsData awards)
        {
            if (awards == null || ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return;
            }

            var pkg = new ZPackage();
            pkg.Write(awards.ChampionName ?? string.Empty);
            pkg.Write(awards.ChampionWins);

            int count = awards.Awards != null ? Math.Min(awards.Awards.Count, 16) : 0;
            pkg.Write(count);
            for (int i = 0; i < count; i++)
            {
                FloodMatchAwardEntry entry = awards.Awards[i];
                pkg.Write(entry != null ? (entry.AwardTitle ?? string.Empty) : string.Empty);
                pkg.Write(entry != null ? (entry.WinnerName ?? string.Empty) : string.Empty);
                pkg.Write(entry != null ? (entry.MetricText ?? string.Empty) : string.Empty);
            }

            InvokeBroadcast(FloodRpcNames.MatchAwardsSync, pkg);
        }

        public static void BroadcastCustomBasin(string basinName, byte[] gzipBytes)
        {
            if (string.IsNullOrWhiteSpace(basinName) || ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return;
            }

            byte[] payload = gzipBytes ?? Array.Empty<byte>();
            if (payload.Length > MaxCustomBasinBytes)
            {
                Jotunn.Logger.LogWarning($"[FloodRpcBus] Refusing to broadcast custom basin '{basinName}': payload {payload.Length} bytes exceeds {MaxCustomBasinBytes} byte limit.");
                return;
            }

            var pkg = new ZPackage();
            pkg.Write(basinName.Trim());
            pkg.Write(payload);

            InvokeBroadcast(FloodRpcNames.CustomBasinSync, pkg);
        }

        public static void BroadcastWindSquall(FloodWindSquallData squall)
        {
            if (squall == null || ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return;
            }

            var pkg = new ZPackage();
            pkg.Write(squall.AngleDeg);
            pkg.Write(squall.Intensity);
            pkg.Write(squall.DurationSec);
            pkg.Write(squall.ResetToVanilla);

            InvokeBroadcast(FloodRpcNames.WindSquallSync, pkg);
        }

        public static void BroadcastPhaseBanner(FloodPhaseBannerData banner)
        {
            if (banner == null || ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return;
            }

            var pkg = new ZPackage();
            pkg.Write(banner.Title ?? string.Empty);
            pkg.Write(banner.Subtitle ?? string.Empty);
            pkg.Write(string.IsNullOrWhiteSpace(banner.AccentHex) ? "#FFD700" : banner.AccentHex.Trim());
            pkg.Write(banner.DurationSec > 0f ? banner.DurationSec : 3.5f);

            InvokeBroadcast(FloodRpcNames.PhaseBanner, pkg);
        }

        public static void BroadcastArmadaWaveSync(ArmadaWaveSyncData data)
        {
            if (data == null || ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return;
            }

            var pkg = new ZPackage();
            pkg.Write(data.WaveNumber);
            pkg.Write(data.TotalWaves);
            pkg.Write(data.WaveTitle ?? string.Empty);
            pkg.Write(data.EnemiesRemaining);
            pkg.Write(data.WaveTimerSec);
            pkg.Write(data.IsIntermission);
            pkg.Write(data.ActiveHazardsBitmask);
            pkg.Write(data.FlagshipHullPct);
            pkg.Write(data.TotalKills);
            pkg.Write(data.TotalRepairs);

            InvokeBroadcast(FloodRpcNames.ArmadaWaveSync, pkg);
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

        public static void SendRegisterPieceReq(ZDOID zdoId, string prefabName, Vector3 worldPos)
        {
            string cleanPrefab = FloodCatalog.CleanPrefabName(prefabName);
            if (string.IsNullOrEmpty(cleanPrefab))
            {
                return;
            }

            if (cleanPrefab.Length > 64)
            {
                cleanPrefab = cleanPrefab.Substring(0, 64);
            }

            if (ZNet.instance != null && ZNet.instance.IsServer())
            {
                OnRegisterPieceReqServer?.Invoke(0L, zdoId, cleanPrefab, worldPos);
                return;
            }

            ZRoutedRpc rpc = ZRoutedRpc.instance;
            if (rpc == null)
            {
                return;
            }

            var pkg = new ZPackage();
            pkg.Write(zdoId);
            pkg.Write(cleanPrefab);
            pkg.Write(worldPos.x);
            pkg.Write(worldPos.y);
            pkg.Write(worldPos.z);
            rpc.InvokeRoutedRPC(rpc.GetServerPeerID(), FloodRpcNames.RegisterPieceReq, pkg);
        }

        public static void SendDismantlePieceReq(int pieceId, ZDOID zdoId, string prefabName)
        {
            string cleanPrefab = FloodCatalog.CleanPrefabName(prefabName);
            if (cleanPrefab.Length > 64)
            {
                cleanPrefab = cleanPrefab.Substring(0, 64);
            }

            if (ZNet.instance != null && ZNet.instance.IsServer())
            {
                OnDismantlePieceReqServer?.Invoke(0L, pieceId, zdoId, cleanPrefab);
                return;
            }

            ZRoutedRpc rpc = ZRoutedRpc.instance;
            if (rpc == null)
            {
                return;
            }

            var pkg = new ZPackage();
            pkg.Write(pieceId);
            pkg.Write(zdoId);
            pkg.Write(cleanPrefab);
            rpc.InvokeRoutedRPC(rpc.GetServerPeerID(), FloodRpcNames.DismantlePieceReq, pkg);
        }

        public static void SendStarterRaftReq(string templateId, bool clearExisting)
        {
            if (string.IsNullOrWhiteSpace(templateId))
            {
                return;
            }

            string cleanId = templateId.Trim();
            if (ZNet.instance != null && ZNet.instance.IsServer())
            {
                OnStarterRaftReqServer?.Invoke(0L, cleanId, clearExisting);
                return;
            }

            ZRoutedRpc rpc = ZRoutedRpc.instance;
            if (rpc == null)
            {
                return;
            }

            var pkg = new ZPackage();
            pkg.Write(cleanId);
            pkg.Write(clearExisting);
            rpc.InvokeRoutedRPC(rpc.GetServerPeerID(), FloodRpcNames.StarterRaftReq, pkg);
        }

        public static void SendHarpoonWinchReq(ZDOID hitShipZdoId, Vector3 hitPoint)
        {
            if (hitShipZdoId.IsNone())
            {
                return;
            }

            if (ZNet.instance != null && ZNet.instance.IsServer())
            {
                OnHarpoonWinchReqServer?.Invoke(0L, hitShipZdoId, hitPoint);
                return;
            }

            ZRoutedRpc rpc = ZRoutedRpc.instance;
            if (rpc == null)
            {
                return;
            }

            var pkg = new ZPackage();
            pkg.Write(hitShipZdoId);
            pkg.Write(hitPoint.x);
            pkg.Write(hitPoint.y);
            pkg.Write(hitPoint.z);
            rpc.InvokeRoutedRPC(rpc.GetServerPeerID(), FloodRpcNames.HarpoonWinchReq, pkg);
        }

        // -----------------------------------------------------------------
        // Local Client Powder Keg Blast VFX & Knockback Impulse
        // -----------------------------------------------------------------

        public static void ApplyPowderKegBoomVisuals(int victimTeamId, string saboteurName, Vector3 worldPos)
        {
            if (GUIManager.IsHeadless())
            {
                return;
            }

            if (ZNetScene.instance != null)
            {
                GameObject vfx = ZNetScene.instance.GetPrefab("vfx_siege_explosion")
                    ?? ZNetScene.instance.GetPrefab("vfx_firework_explosion")
                    ?? ZNetScene.instance.GetPrefab("vfx_HitSparks");

                if (vfx != null)
                {
                    ZNetView.m_forceDisableInit = true;
                    try
                    {
                        GameObject spawned = UnityEngine.Object.Instantiate(vfx, worldPos, Quaternion.identity);
                        if (spawned != null)
                        {
                            UnityEngine.Object.Destroy(spawned, 4.0f);
                        }
                    }
                    finally
                    {
                        ZNetView.m_forceDisableInit = false;
                    }
                }
            }

            Player local = Player.m_localPlayer;
            if (local != null && !local.IsDead())
            {
                Vector3 offset = local.transform.position - worldPos;
                float dist = offset.magnitude;
                if (dist <= PowderKegKnockbackRadiusMeters)
                {
                    Vector3 horizontal = new Vector3(offset.x, 0f, offset.z);
                    Vector3 dir = horizontal.sqrMagnitude > 0.001f ? horizontal.normalized : Vector3.forward;
                    float falloff = Mathf.Clamp01(1f - ((dist / PowderKegKnockbackRadiusMeters) * 0.4f));
                    Vector3 impulse = (dir * (PowderKegHorizontalImpulse * falloff)) + (Vector3.up * (PowderKegUpwardImpulse * falloff));

                    Rigidbody rb = local.GetComponent<Rigidbody>();
                    if (rb != null)
                    {
                        rb.AddForce(impulse, ForceMode.VelocityChange);
                    }
                }

                string victimFleet = victimTeamId == 1 ? "Red Ravens" : "Blue Wolves";
                string msg = $"POWDER KEG DETONATED! {saboteurName} crippled {victimFleet} (-40% Hull HP)!";
                local.Message(MessageHud.MessageType.Center, msg, 0, null, false);
                FloodHudOverlay.ShowToast(msg, 3.5f);
            }

            OnPowderKegBoomClient?.Invoke(victimTeamId, saboteurName, worldPos);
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
            if (!IsFromAuthoritativeServer(sender)) return;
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

                var snapshot = new FloodMatchStateSnapshot
                {
                    Mode = mode,
                    Phase = phase,
                    RoundNum = roundNum,
                    MaxRounds = maxRounds,
                    PhaseRemainingSec = phaseRemainingSec,
                    ArenaOrShipLabel = arenaOrShipLabel,
                    TeamCount = teamCount
                };

                if (pkg.GetPos() < pkg.Size())
                {
                    snapshot.OceanCenterX = pkg.ReadSingle();
                    snapshot.OceanCenterY = pkg.ReadSingle();
                    snapshot.OceanCenterZ = pkg.ReadSingle();
                }

                if (pkg.GetPos() < pkg.Size())
                {
                    snapshot.RedDeckSpawnX = pkg.ReadSingle();
                    snapshot.RedDeckSpawnY = pkg.ReadSingle();
                    snapshot.RedDeckSpawnZ = pkg.ReadSingle();
                }

                if (pkg.GetPos() < pkg.Size())
                {
                    snapshot.BlueDeckSpawnX = pkg.ReadSingle();
                    snapshot.BlueDeckSpawnY = pkg.ReadSingle();
                    snapshot.BlueDeckSpawnZ = pkg.ReadSingle();
                }

                if (pkg.GetPos() < pkg.Size())
                {
                    snapshot.ReadyCount = pkg.ReadInt();
                }

                if (pkg.GetPos() < pkg.Size())
                {
                    snapshot.LivingHumanCount = pkg.ReadInt();
                }

                if (pkg.GetPos() + 12 <= pkg.Size())
                {
                    float ox = pkg.ReadSingle();
                    float oy = pkg.ReadSingle();
                    float oz = pkg.ReadSingle();
                    if (CoastalHarborMath.IsValidBasinOrigin(ox, oy, oz))
                    {
                        snapshot.BasinOriginX = ox;
                        snapshot.BasinOriginY = oy;
                        snapshot.BasinOriginZ = oz;
                        snapshot.HasBasinOrigin = true;
                    }
                }

                OnMatchStateSnapshotClient?.Invoke(snapshot);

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
            if (!IsFromAuthoritativeServer(sender)) return;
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

                if (pkg.GetPos() + 12 <= pkg.Size())
                {
                    float originX = pkg.ReadSingle();
                    float originY = pkg.ReadSingle();
                    float originZ = pkg.ReadSingle();
                    if (CoastalHarborMath.IsValidBasinOrigin(originX, originY, originZ))
                    {
                        FloodBasinManager.ApplySyncedBasinOriginClient(new Vector3(originX, originY, originZ));
                    }
                }

                DynamicWaterController.ApplySyncedWaterState(currentY, targetY, riseRate, isFloodActive);
            }
            catch (Exception ex)
            {
                Jotunn.Logger.LogWarning($"[FloodRpcBus] Failed to read VF_WaterState: {ex.Message}");
            }
        }

        private static void RPC_EconomySync(long sender, ZPackage pkg)
        {
            if (!IsFromAuthoritativeServer(sender)) return;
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
            if (!IsFromAuthoritativeServer(sender)) return;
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
            if (!IsFromAuthoritativeServer(sender)) return;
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
                Vector3 centroid = Vector3.zero;
                for (int i = 0; i < count; i++)
                {
                    float x = pkg.ReadSingle();
                    float y = pkg.ReadSingle();
                    float z = pkg.ReadSingle();
                    var p = new Vector3(x, y, z);
                    positions.Add(p);
                    centroid += p;
                }

                if (count > 0)
                {
                    centroid /= count;
                }

                var visuals = new List<FloodSunkPieceVisualInfo>();
                if (pkg.GetPos() < pkg.Size())
                {
                    int visualCount = Mathf.Clamp(pkg.ReadInt(), 0, 24);
                    for (int i = 0; i < visualCount; i++)
                    {
                        var info = new FloodSunkPieceVisualInfo
                        {
                            PrefabName = pkg.ReadString(),
                            PosX = pkg.ReadSingle(),
                            PosY = pkg.ReadSingle(),
                            PosZ = pkg.ReadSingle(),
                            RotX = pkg.ReadSingle(),
                            RotY = pkg.ReadSingle(),
                            RotZ = pkg.ReadSingle(),
                            RotW = pkg.ReadSingle()
                        };
                        visuals.Add(info);
                    }

                    if (count == 0 && visuals.Count > 0)
                    {
                        for (int i = 0; i < visuals.Count; i++)
                        {
                            centroid += new Vector3(visuals[i].PosX, visuals[i].PosY, visuals[i].PosZ);
                        }

                        centroid /= visuals.Count;
                    }
                }

                FloodStateMachine.ApplyRaftSinkVisuals(teamId, reason, positions);
                OnRaftSinkVisualsClient?.Invoke(teamId, centroid, visuals);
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
            if (!IsFromAuthoritativeServer(sender)) return;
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

                var sync = new ShipZoneSync
                {
                    State = state
                };

                if (pkg.GetPos() < pkg.Size())
                {
                    sync.OceanCenterX = pkg.ReadSingle();
                    sync.OceanCenterY = pkg.ReadSingle();
                    sync.OceanCenterZ = pkg.ReadSingle();
                    state.OceanCenterX = sync.OceanCenterX;
                    state.OceanCenterY = sync.OceanCenterY;
                    state.OceanCenterZ = sync.OceanCenterZ;
                }

                if (pkg.GetPos() < pkg.Size())
                {
                    sync.ShipPosX = pkg.ReadSingle();
                    sync.ShipPosY = pkg.ReadSingle();
                    sync.ShipPosZ = pkg.ReadSingle();
                    state.ShipPosX = sync.ShipPosX;
                    state.ShipPosY = sync.ShipPosY;
                    state.ShipPosZ = sync.ShipPosZ;
                }

                if (pkg.GetPos() < pkg.Size())
                {
                    sync.MastSnapped = pkg.ReadBool();
                    state.MastSnapped = sync.MastSnapped;
                }

                if (pkg.GetPos() < pkg.Size())
                {
                    bool maelstromActive = pkg.ReadBool();
                    float maelstromRadius = pkg.ReadSingle();
                    bool winchActive = pkg.ReadBool();
                    int winchTeamA = pkg.ReadInt();
                    int winchTeamB = pkg.ReadInt();
                    float winchRemainingSec = pkg.ReadSingle();
                    float winchForce = pkg.ReadSingle();

                    DrakkarShipEngine.ApplySyncedHazardState(
                        maelstromActive,
                        maelstromRadius,
                        winchActive,
                        winchTeamA,
                        winchTeamB,
                        winchRemainingSec,
                        winchForce);
                }

                OnShipZoneSyncClient?.Invoke(sync);
                DrakkarShipEngine.ApplySyncedZoneState(state);
            }
            catch (Exception ex)
            {
                Jotunn.Logger.LogWarning($"[FloodRpcBus] Failed to read VF_ShipZoneSync: {ex.Message}");
            }
        }

        private static void RPC_PowderKegBoom(long sender, ZPackage pkg)
        {
            if (!IsFromAuthoritativeServer(sender)) return;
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

                ApplyPowderKegBoomVisuals(victimTeamId, saboteurName, new Vector3(x, y, z));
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
            if (!IsFromAuthoritativeServer(sender)) return;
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
            if (ZNet.instance != null && ZNet.instance.IsServer()) return;
            if (!IsFromAuthoritativeServer(sender)) return;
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

        private static void RPC_RegisterPieceReq(long sender, ZPackage pkg)
        {
            if (pkg == null || ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return;
            }

            try
            {
                ZDOID zdoId = pkg.ReadZDOID();
                string prefabName = pkg.ReadString();
                float x = pkg.ReadSingle();
                float y = pkg.ReadSingle();
                float z = pkg.ReadSingle();

                if (!string.IsNullOrEmpty(prefabName) && prefabName.Length > 64)
                {
                    prefabName = prefabName.Substring(0, 64);
                }

                OnRegisterPieceReqServer?.Invoke(sender, zdoId, prefabName, new Vector3(x, y, z));
            }
            catch (Exception ex)
            {
                Jotunn.Logger.LogWarning($"[FloodRpcBus] Failed to read VF_RegisterPieceReq: {ex.Message}");
            }
        }

        private static void RPC_DismantlePieceReq(long sender, ZPackage pkg)
        {
            if (pkg == null || ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return;
            }

            try
            {
                int pieceId = pkg.ReadInt();
                ZDOID zdoId = pkg.ReadZDOID();
                string prefabName = pkg.ReadString();

                if (!string.IsNullOrEmpty(prefabName) && prefabName.Length > 64)
                {
                    prefabName = prefabName.Substring(0, 64);
                }

                OnDismantlePieceReqServer?.Invoke(sender, pieceId, zdoId, prefabName);
            }
            catch (Exception ex)
            {
                Jotunn.Logger.LogWarning($"[FloodRpcBus] Failed to read VF_DismantlePieceReq: {ex.Message}");
            }
        }

        private static void RPC_GrantConsumable(long sender, ZPackage pkg)
        {
            if (!IsFromAuthoritativeServer(sender)) return;
            if (pkg == null)
            {
                return;
            }

            try
            {
                string prefabName = pkg.ReadString();
                int quantity = Mathf.Clamp(pkg.ReadInt(), 0, 50);
                if (!string.IsNullOrWhiteSpace(prefabName) && quantity > 0)
                {
                    OnGrantConsumableClient?.Invoke(FloodCatalog.CleanPrefabName(prefabName), quantity);
                }
            }
            catch (Exception ex)
            {
                Jotunn.Logger.LogWarning($"[FloodRpcBus] Failed to read VF_GrantConsumable: {ex.Message}");
            }
        }

        private static void RPC_BotSync(long sender, ZPackage pkg)
        {
            if (!IsFromAuthoritativeServer(sender)) return;
            if (pkg == null)
            {
                return;
            }

            try
            {
                int count = Mathf.Clamp(pkg.ReadInt(), 0, 64);
                var bots = new List<FloodBotSyncEntry>(count);
                for (int i = 0; i < count; i++)
                {
                    bots.Add(new FloodBotSyncEntry
                    {
                        BotId = pkg.ReadInt(),
                        TeamId = pkg.ReadInt(),
                        Role = pkg.ReadByte(),
                        DisplayName = pkg.ReadString(),
                        PosX = pkg.ReadSingle(),
                        PosY = pkg.ReadSingle(),
                        PosZ = pkg.ReadSingle(),
                        YawDeg = pkg.ReadSingle(),
                        Speed = pkg.ReadSingle(),
                        ActionFlags = pkg.ReadByte(),
                        WeaponHash = pkg.ReadInt(),
                        ChestHash = pkg.ReadInt(),
                        LegHash = pkg.ReadInt(),
                        HelmetHash = pkg.ReadInt(),
                        CapeHash = pkg.ReadInt(),
                        ShieldHash = pkg.ReadInt(),
                        HairHash = pkg.ReadInt(),
                        BeardHash = pkg.ReadInt(),
                        Hp = pkg.ReadSingle(),
                        MaxHp = pkg.ReadSingle(),
                        IsAlive = pkg.ReadBool()
                    });
                }

                OnBotSyncClient?.Invoke(bots);
            }
            catch (Exception ex)
            {
                Jotunn.Logger.LogWarning($"[FloodRpcBus] Failed to read VF_BotSync: {ex.Message}");
            }
        }

        private static void RPC_StarterRaftReq(long sender, ZPackage pkg)
        {
            if (pkg == null || ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return;
            }

            try
            {
                string templateId = pkg.ReadString();
                bool clearExisting = pkg.ReadBool();
                OnStarterRaftReqServer?.Invoke(sender, templateId, clearExisting);
            }
            catch (Exception ex)
            {
                Jotunn.Logger.LogWarning($"[FloodRpcBus] Failed to read VF_StarterRaftReq: {ex.Message}");
            }
        }

        private static void RPC_MatchAwardsSync(long sender, ZPackage pkg)
        {
            if (!IsFromAuthoritativeServer(sender)) return;
            if (pkg == null)
            {
                return;
            }

            try
            {
                var awards = new FloodMatchAwardsData
                {
                    ChampionName = pkg.ReadString(),
                    ChampionWins = pkg.ReadInt()
                };

                int count = Mathf.Clamp(pkg.ReadInt(), 0, 16);
                for (int i = 0; i < count; i++)
                {
                    awards.Awards.Add(new FloodMatchAwardEntry
                    {
                        AwardTitle = pkg.ReadString(),
                        WinnerName = pkg.ReadString(),
                        MetricText = pkg.ReadString()
                    });
                }

                OnMatchAwardsClient?.Invoke(awards);
            }
            catch (Exception ex)
            {
                Jotunn.Logger.LogWarning($"[FloodRpcBus] Failed to read VF_MatchAwardsSync: {ex.Message}");
            }
        }

        private static void RPC_CustomBasinSync(long sender, ZPackage pkg)
        {
            if (!IsFromAuthoritativeServer(sender)) return;
            if (pkg == null)
            {
                return;
            }

            try
            {
                string basinName = pkg.ReadString();
                byte[] gzipBytes = pkg.ReadByteArray();
                if (!string.IsNullOrWhiteSpace(basinName) &&
                    gzipBytes != null &&
                    gzipBytes.Length <= MaxCustomBasinBytes)
                {
                    OnCustomBasinClient?.Invoke(basinName.Trim(), gzipBytes);
                }
            }
            catch (Exception ex)
            {
                Jotunn.Logger.LogWarning($"[FloodRpcBus] Failed to read VF_CustomBasinSync: {ex.Message}");
            }
        }

        private static void RPC_WindSquallSync(long sender, ZPackage pkg)
        {
            if (!IsFromAuthoritativeServer(sender)) return;
            if (pkg == null)
            {
                return;
            }

            try
            {
                var squall = new FloodWindSquallData
                {
                    AngleDeg = pkg.ReadSingle(),
                    Intensity = pkg.ReadSingle(),
                    DurationSec = pkg.ReadSingle(),
                    ResetToVanilla = pkg.ReadBool()
                };

                OnWindSquallClient?.Invoke(squall);
            }
            catch (Exception ex)
            {
                Jotunn.Logger.LogWarning($"[FloodRpcBus] Failed to read VF_WindSquallSync: {ex.Message}");
            }
        }

        private static void RPC_PhaseBanner(long sender, ZPackage pkg)
        {
            if (!IsFromAuthoritativeServer(sender)) return;
            if (pkg == null)
            {
                return;
            }

            try
            {
                var banner = new FloodPhaseBannerData
                {
                    Title = pkg.ReadString(),
                    Subtitle = pkg.ReadString(),
                    AccentHex = pkg.ReadString(),
                    DurationSec = pkg.ReadSingle()
                };

                OnPhaseBannerClient?.Invoke(banner);
            }
            catch (Exception ex)
            {
                Jotunn.Logger.LogWarning($"[FloodRpcBus] Failed to read VF_PhaseBanner: {ex.Message}");
            }
        }

        private static void RPC_HarpoonWinchReq(long sender, ZPackage pkg)
        {
            if (pkg == null || ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return;
            }

            try
            {
                ZDOID hitShipZdoId = pkg.ReadZDOID();
                float x = pkg.ReadSingle();
                float y = pkg.ReadSingle();
                float z = pkg.ReadSingle();
                OnHarpoonWinchReqServer?.Invoke(sender, hitShipZdoId, new Vector3(x, y, z));
            }
            catch (Exception ex)
            {
                Jotunn.Logger.LogWarning($"[FloodRpcBus] Failed to read VF_HarpoonWinchReq: {ex.Message}");
            }
        }

        private static void RPC_ArmadaWaveSync(long sender, ZPackage pkg)
        {
            if (!IsFromAuthoritativeServer(sender)) return;
            if (pkg == null)
            {
                return;
            }

            try
            {
                var data = new ArmadaWaveSyncData
                {
                    WaveNumber = pkg.ReadInt(),
                    TotalWaves = pkg.ReadInt(),
                    WaveTitle = pkg.ReadString(),
                    EnemiesRemaining = pkg.ReadInt(),
                    WaveTimerSec = pkg.ReadSingle(),
                    IsIntermission = pkg.ReadBool(),
                    ActiveHazardsBitmask = pkg.ReadByte(),
                    FlagshipHullPct = pkg.ReadSingle(),
                    TotalKills = pkg.ReadInt(),
                    TotalRepairs = pkg.ReadInt()
                };

                OnArmadaWaveSyncClient?.Invoke(data);
                FloodStateMachine.ApplySyncedArmadaWave(data);
            }
            catch (Exception ex)
            {
                Jotunn.Logger.LogWarning($"[FloodRpcBus] Failed to read VF_ArmadaWaveSync: {ex.Message}");
            }
        }
    }
}
