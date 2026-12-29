using System;
using System.Collections.Generic;
using HarmonyLib;
using Jotunn.Managers;
using Splatform;
using UnityEngine;
using ValheimFlood.Core;

namespace ValheimFlood.Combat
{
    /// <summary>
    /// Server- and client-side damage arbitration firewall for ValheimFlood.
    /// - Protects indestructible sky-basin architecture (vf_basin_static) and build scaffolds.
    /// - Prevents vanilla WearNTear structural collapse on vf_raft_piece ZDOs.
    /// - Routes enemy raft, Drakkar/Karve ship, and Powder Keg hits to authoritative server callbacks.
    /// - Zeros all player-vs-player weapon damage in Classic/Team/Practice Flood while allowing
    ///   server water hazard ticks (AllowWaterHazardDamage), self fall, and drown damage.
    /// - Allows enemy boarding PvP and blocks friendly fire in Drakkar Ship Wars.
    /// </summary>
    [HarmonyPatch]
    public static class FloodDamageFirewall
    {
        public static bool IsMatchActive { get; set; }
        public static FloodGameMode ActiveMode { get; set; }
        public static bool AllowWaterHazardDamage { get; set; }

        public static Func<string, int> ResolvePlayerTeam;
        public static Action<string, int, float> OnRaftPieceDamagedServer;
        public static Action<int, Vector3, float, string> OnShipDamagedServer;
        public static Action<int, Vector3, string> OnPowderKegHitServer;

        /// <summary>
        /// Optional canonical peer-ID lookup hooks wired by FloodRpcBus / FloodStateMachine.
        /// </summary>
        public static Func<long, string> ResolvePeerIdByUid;
        public static Func<Player, string> ResolvePeerIdByPlayer;

        public static void Reset()
        {
            IsMatchActive = false;
            ActiveMode = FloodGameMode.ClassicFlood;
            AllowWaterHazardDamage = false;
        }

        // -----------------------------------------------------------------
        // 1. WearNTear.RPC_Damage(long sender, HitData hit)
        // -----------------------------------------------------------------

        [HarmonyPatch(typeof(WearNTear), nameof(WearNTear.RPC_Damage), new[] { typeof(long), typeof(HitData) })]
        [HarmonyPrefix]
        private static bool WearNTear_RPC_Damage_Prefix(WearNTear __instance, long sender, HitData hit)
        {
            if (!IsMatchActive || __instance == null || hit == null)
            {
                return true;
            }

            ZNetView nview = __instance.m_nview;
            if (nview == null || !nview.IsValid())
            {
                return true;
            }

            ZDO zdo = nview.GetZDO();
            if (zdo == null)
            {
                return true;
            }

            // Indestructible arena architecture, build dock cradles, and temporary basalt pads.
            if (zdo.GetBool(FloodZdoKeys.BasinStatic, false) ||
                zdo.GetBool(FloodZdoKeys.DockScaffold, false) ||
                zdo.GetBool(FloodZdoKeys.BasaltPad, false))
            {
                return false;
            }

            bool isServer = ZNet.instance != null && ZNet.instance.IsServer();
            string attackerPeerId = ResolveAttackerPeerId(sender, hit);
            int attackerTeam = ResolveTeamForPeer(attackerPeerId);
            float totalDamage = hit.GetTotalDamage();

            // Powder Keg weakpoint sabotage objective (Drakkar Ship Wars).
            if (zdo.GetBool(FloodZdoKeys.PowderKeg, false))
            {
                int kegShipTeam = zdo.GetInt(FloodZdoKeys.ShipTeam, 0);
                if (attackerTeam > 0 && kegShipTeam > 0 && attackerTeam == kegShipTeam)
                {
                    return false;
                }

                if (isServer && totalDamage > 0f)
                {
                    OnPowderKegHitServer?.Invoke(kegShipTeam, hit.m_point, attackerPeerId);
                }

                PlayHitVisual(__instance, hit.m_point);
                return false;
            }

            // Deck-mounted kinematic broadside catapults are indestructible; damage the ship hull/zones.
            if (zdo.GetBool(FloodZdoKeys.ShipCatapult, false))
            {
                return false;
            }

            // Drakkar / Karve ship hull & multi-zone damage routing.
            int shipTeam = zdo.GetInt(FloodZdoKeys.ShipTeam, 0);
            bool isRaftPiece = zdo.GetBool(FloodZdoKeys.RaftPiece, false);
            if (shipTeam != 0 && !isRaftPiece)
            {
                if (attackerTeam > 0 && attackerTeam == shipTeam)
                {
                    return false;
                }

                if (isServer && totalDamage > 0f)
                {
                    OnShipDamagedServer?.Invoke(shipTeam, hit.m_point, totalDamage, attackerPeerId);
                }

                PlayHitVisual(__instance, hit.m_point);
                return false;
            }

            // Player / AI raft piece damage routing to RaftStructuralGraph & FloodEconomyEngine.
            if (isRaftPiece)
            {
                // No combat damage allowed while teams are building.
                if (FloodBuildAndShopService.IsFloodBuildActive)
                {
                    return false;
                }

                int ownerTeam = zdo.GetInt(FloodZdoKeys.OwnerTeam, 0);
                if (attackerTeam > 0 && ownerTeam > 0 && attackerTeam == ownerTeam)
                {
                    return false;
                }

                if (isServer && totalDamage > 0f)
                {
                    int pieceId = zdo.GetInt(FloodZdoKeys.PieceId, 0);
                    OnRaftPieceDamagedServer?.Invoke(attackerPeerId, pieceId, totalDamage);
                }

                PlayHitVisual(__instance, hit.m_point);
                return false;
            }

            return true;
        }

        // -----------------------------------------------------------------
        // 2. WearNTear.UpdateSupport()
        // -----------------------------------------------------------------

        [HarmonyPatch(typeof(WearNTear), nameof(WearNTear.UpdateSupport), new Type[0])]
        [HarmonyPrefix]
        private static bool WearNTear_UpdateSupport_Prefix(WearNTear __instance)
        {
            if (!IsMatchActive || __instance == null)
            {
                return true;
            }

            ZNetView nview = __instance.m_nview;
            if (nview == null || !nview.IsValid())
            {
                return true;
            }

            ZDO zdo = nview.GetZDO();
            if (zdo == null)
            {
                return true;
            }

            if (zdo.GetBool(FloodZdoKeys.RaftPiece, false) ||
                zdo.GetBool(FloodZdoKeys.BasinStatic, false) ||
                zdo.GetBool(FloodZdoKeys.DockScaffold, false))
            {
                __instance.m_noSupportWear = true;
                __instance.m_noRoofWear = true;
                __instance.m_support = 100f;
                return false;
            }

            return true;
        }

        // -----------------------------------------------------------------
        // 3. Character.Damage(HitData hit)
        // -----------------------------------------------------------------

        [HarmonyPatch(typeof(Character), nameof(Character.Damage), new[] { typeof(HitData) })]
        [HarmonyPrefix]
        private static bool Character_Damage_Prefix(Character __instance, HitData hit)
        {
            if (!IsMatchActive || __instance == null || hit == null)
            {
                return true;
            }

            if (!(__instance is Player victim))
            {
                return true;
            }

            // Always allow authoritative server water-hazard ticks (25 HP/s).
            if (AllowWaterHazardDamage)
            {
                return true;
            }

            // Always allow environmental fall, drowning, or self-inflicted hazards.
            if (hit.m_hitType == HitData.HitType.Fall ||
                hit.m_hitType == HitData.HitType.Drowning ||
                hit.m_hitType == HitData.HitType.Self)
            {
                return true;
            }

            Character attacker = hit.GetAttacker();
            if (attacker == null || attacker == victim)
            {
                return true;
            }

            if (attacker is Player attackerPlayer)
            {
                // ClassicFlood, TeamFlood, PracticeDockyard: strictly zero all PvP weapon damage.
                if (ActiveMode != FloodGameMode.DrakkarWars)
                {
                    hit.m_damage.Modify(0f);
                    return false;
                }

                // DrakkarWars: allow enemy boarding PvP, block same-team friendly fire.
                int attackerTeam = ResolveTeamForPlayer(attackerPlayer);
                int victimTeam = ResolveTeamForPlayer(victim);
                if (attackerTeam > 0 && victimTeam > 0 && attackerTeam == victimTeam)
                {
                    hit.m_damage.Modify(0f);
                    return false;
                }

                return true;
            }

            return true;
        }

        // -----------------------------------------------------------------
        // Helpers
        // -----------------------------------------------------------------

        private static void PlayHitVisual(WearNTear wnt, Vector3 hitPoint)
        {
            if (wnt == null || GUIManager.IsHeadless())
            {
                return;
            }

            if (wnt.m_hitEffect != null && wnt.m_hitEffect.HasEffects())
            {
                Vector3 pos = hitPoint.sqrMagnitude > 0.001f ? hitPoint : wnt.transform.position;
                wnt.m_hitEffect.Create(pos, Quaternion.identity);
            }
        }

        private static int ResolveTeamForPeer(string peerId)
        {
            if (string.IsNullOrEmpty(peerId) || ResolvePlayerTeam == null)
            {
                return 0;
            }

            return ResolvePlayerTeam(peerId);
        }

        private static int ResolveTeamForPlayer(Player player)
        {
            if (player == null || ResolvePlayerTeam == null)
            {
                return 0;
            }

            string peerId = ResolvePeerIdFromPlayer(player);
            return string.IsNullOrEmpty(peerId) ? 0 : ResolvePlayerTeam(peerId);
        }

        private static string ResolveAttackerPeerId(long senderUid, HitData hit)
        {
            if (hit != null)
            {
                Character attacker = hit.GetAttacker();
                if (attacker is Player attackerPlayer)
                {
                    string byPlayer = ResolvePeerIdFromPlayer(attackerPlayer);
                    if (!string.IsNullOrEmpty(byPlayer))
                    {
                        return byPlayer;
                    }
                }
            }

            return ResolvePeerIdFromUid(senderUid);
        }

        private static string ResolvePeerIdFromPlayer(Player player)
        {
            if (player == null)
            {
                return string.Empty;
            }

            if (ResolvePeerIdByPlayer != null)
            {
                string mapped = ResolvePeerIdByPlayer(player);
                if (!string.IsNullOrEmpty(mapped))
                {
                    return mapped;
                }
            }

            ZNet znet = ZNet.instance;
            if (znet != null)
            {
                ZDOID charId = player.GetZDOID();
                List<ZNetPeer> peers = znet.GetPeers();
                if (peers != null)
                {
                    for (int i = 0; i < peers.Count; i++)
                    {
                        ZNetPeer peer = peers[i];
                        if (peer != null && peer.m_characterID == charId)
                        {
                            string host = peer.m_socket != null ? peer.m_socket.GetHostName() : string.Empty;
                            if (!string.IsNullOrEmpty(host))
                            {
                                return FloodPeerIdHelper.NormalizePeerId(host);
                            }

                            return "Peer_" + peer.m_uid;
                        }
                    }
                }

                if (player == Player.m_localPlayer)
                {
                    return ResolveLocalPlatformPeerId();
                }
            }

            return string.Empty;
        }

        private static string ResolvePeerIdFromUid(long uid)
        {
            if (ResolvePeerIdByUid != null)
            {
                string mapped = ResolvePeerIdByUid(uid);
                if (!string.IsNullOrEmpty(mapped))
                {
                    return mapped;
                }
            }

            ZNet znet = ZNet.instance;
            if (znet != null)
            {
                ZNetPeer peer = znet.GetPeer(uid);
                if (peer != null)
                {
                    string host = peer.m_socket != null ? peer.m_socket.GetHostName() : string.Empty;
                    if (!string.IsNullOrEmpty(host))
                    {
                        return FloodPeerIdHelper.NormalizePeerId(host);
                    }

                    return "Peer_" + peer.m_uid;
                }

                if (uid == ZNet.GetUID() || uid == 0L)
                {
                    return ResolveLocalPlatformPeerId();
                }
            }

            return uid != 0L ? "Peer_" + uid : string.Empty;
        }

        private static string ResolveLocalPlatformPeerId()
        {
            try
            {
                IDistributionPlatform platform = PlatformManager.DistributionPlatform;
                if (platform != null && platform.LocalUser != null)
                {
                    string id = platform.LocalUser.PlatformUserID.ToString();
                    if (!string.IsNullOrEmpty(id))
                    {
                        return FloodPeerIdHelper.NormalizePeerId(id);
                    }
                }
            }
            catch (Exception)
            {
                // Fallback below when platform manager is unavailable.
            }

            return ZNet.instance != null ? "Peer_" + ZNet.GetUID() : "Local";
        }
    }
}
