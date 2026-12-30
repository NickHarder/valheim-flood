using System;
using System.Collections.Generic;
using HarmonyLib;
using Jotunn.Managers;
using Splatform;
using UnityEngine;
using ValheimFlood.Arena;
using ValheimFlood.Config;
using ValheimFlood.Core;
using ValheimFlood.Match;

namespace ValheimFlood.Combat
{
    /// <summary>
    /// Server- and client-side damage arbitration firewall for ValheimFlood.
    /// - Protects indestructible sky-basin architecture (vf_basin_static) and build scaffolds.
    /// - Prevents vanilla WearNTear structural collapse on vf_raft_piece ZDOs.
    /// - Routes enemy raft, Drakkar/Karve ship, Powder Keg (WearNTear &amp; Destructible), and
    ///   Supply Flotsam hits to authoritative server callbacks.
    /// - Blocks deck-mounted Catapult self-hull damage via FloodCatapultProjectileTag.
    /// - Detects SpearChitin Abyssal Harpoon hits on enemy ships for Track 4 ship-to-ship winching.
    /// - Blocks survival Minimap.UpdateExplore fog-of-war pollution for the entire active match.
    /// - Zeros all player-vs-player weapon damage in Classic/Team/Practice Flood while allowing
    ///   server water hazard ticks (AllowWaterHazardDamage), self fall, and drown damage.
    /// - Allows enemy boarding PvP and blocks friendly fire in Drakkar Ship Wars.
    /// </summary>
    [HarmonyPatch]
    public static class FloodDamageFirewall
    {
        private const float HarpoonWinchMaxRangeMeters = 38f;
        private const float CatapultBlastTtlSec = 0.45f;
        private const float CatapultBlastMatchRadiusSq = 100f; // 10m AoE radius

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

        private struct RecentCatapultBlast
        {
            public int SourceShipTeam;
            public Vector3 Point;
            public float ExpireTime;
        }

        private static readonly List<RecentCatapultBlast> RecentCatapultBlasts = new List<RecentCatapultBlast>(8);
        private static int _activeCatapultHitTeam;

        public static void Reset()
        {
            IsMatchActive = false;
            ActiveMode = FloodGameMode.ClassicFlood;
            AllowWaterHazardDamage = false;
            _activeCatapultHitTeam = 0;
            RecentCatapultBlasts.Clear();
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

            // Track 4 Supply Flotsam crate salvage via weapon hit or remote [E] proxy strike.
            if (zdo.GetBool(FloodZdoKeys.FlotsamCrate, false))
            {
                if (isServer)
                {
                    FloodNavalTwistsController.HandleFlotsamCrateDamagedServer(zdo, sender, attackerPeerId, hit.m_point);
                }

                PlayHitVisual(__instance.m_hitEffect, __instance.transform.position, hit.m_point);
                return false;
            }

            // Powder Keg weakpoint sabotage objective (Drakkar Ship Wars).
            if (zdo.GetBool(FloodZdoKeys.PowderKeg, false))
            {
                int kegShipTeam = zdo.GetInt(FloodZdoKeys.ShipTeam, 0);
                if (IsCatapultSelfHit(kegShipTeam, hit.m_point))
                {
                    return false;
                }

                if (attackerTeam > 0 && kegShipTeam > 0 && attackerTeam == kegShipTeam)
                {
                    return false;
                }

                if (isServer && totalDamage > 0f)
                {
                    OnPowderKegHitServer?.Invoke(kegShipTeam, hit.m_point, attackerPeerId);
                }

                PlayHitVisual(__instance.m_hitEffect, __instance.transform.position, hit.m_point);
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
                if (IsCatapultSelfHit(shipTeam, hit.m_point))
                {
                    return false;
                }

                if (attackerTeam > 0 && attackerTeam == shipTeam)
                {
                    return false;
                }

                if (isServer && totalDamage > 0f)
                {
                    OnShipDamagedServer?.Invoke(shipTeam, hit.m_point, totalDamage, attackerPeerId);
                }

                PlayHitVisual(__instance.m_hitEffect, __instance.transform.position, hit.m_point);
                return false;
            }

            // Player / AI raft piece damage routing to RaftStructuralGraph & FloodEconomyEngine.
            if (isRaftPiece)
            {
                // Protect coastal harbor rafts from wild terrestrial shoreline creatures.
                if (IsCoastalFloodActive() && IsWildShorelineCreature(hit.GetAttacker()))
                {
                    return false;
                }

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

                PlayHitVisual(__instance.m_hitEffect, __instance.transform.position, hit.m_point);
                return false;
            }

            // Protect untagged vanilla survival Vagon (carts), TombStone, and non-match Ships
            // near Coastal Harbor / Open-World Coast / naval venues from Flood weapons & catapults.
            if (IsProtectedSurvivalVehicleOrTombstone(__instance, zdo))
            {
                hit.m_damage.Modify(0f);
                return false;
            }

            return true;
        }

        // -----------------------------------------------------------------
        // 2. Destructible.RPC_Damage(long sender, HitData hit)
        // FL-4: Handles Destructible-backed Powder Kegs, Flotsam Crates, & ship hulls.
        // -----------------------------------------------------------------

        [HarmonyPatch(typeof(Destructible), nameof(Destructible.RPC_Damage), new[] { typeof(long), typeof(HitData) })]
        [HarmonyPrefix]
        private static bool Destructible_RPC_Damage_Prefix(Destructible __instance, long sender, HitData hit)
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

            if (zdo.GetBool(FloodZdoKeys.BasinStatic, false) ||
                zdo.GetBool(FloodZdoKeys.DockScaffold, false) ||
                zdo.GetBool(FloodZdoKeys.BasaltPad, false) ||
                zdo.GetBool(FloodZdoKeys.ShipCatapult, false))
            {
                return false;
            }

            bool isServer = ZNet.instance != null && ZNet.instance.IsServer();
            string attackerPeerId = ResolveAttackerPeerId(sender, hit);
            int attackerTeam = ResolveTeamForPeer(attackerPeerId);
            float totalDamage = hit.GetTotalDamage();

            // Track 4 Supply Flotsam crate salvage via weapon hit or remote [E] proxy strike.
            if (zdo.GetBool(FloodZdoKeys.FlotsamCrate, false))
            {
                if (isServer)
                {
                    FloodNavalTwistsController.HandleFlotsamCrateDamagedServer(zdo, sender, attackerPeerId, hit.m_point);
                }

                PlayHitVisual(__instance.m_hitEffect, __instance.transform.position, hit.m_point);
                return false;
            }

            // FL-4: Powder Keg Destructible routing identical to WearNTear.
            if (zdo.GetBool(FloodZdoKeys.PowderKeg, false))
            {
                int kegShipTeam = zdo.GetInt(FloodZdoKeys.ShipTeam, 0);
                if (IsCatapultSelfHit(kegShipTeam, hit.m_point))
                {
                    return false;
                }

                if (attackerTeam > 0 && kegShipTeam > 0 && attackerTeam == kegShipTeam)
                {
                    return false;
                }

                if (isServer && totalDamage > 0f)
                {
                    OnPowderKegHitServer?.Invoke(kegShipTeam, hit.m_point, attackerPeerId);
                }

                PlayHitVisual(__instance.m_hitEffect, __instance.transform.position, hit.m_point);
                return false;
            }

            // Ship hull parts using Destructible.
            int shipTeam = zdo.GetInt(FloodZdoKeys.ShipTeam, 0);
            if (shipTeam != 0 && !zdo.GetBool(FloodZdoKeys.RaftPiece, false))
            {
                if (IsCatapultSelfHit(shipTeam, hit.m_point))
                {
                    return false;
                }

                if (attackerTeam > 0 && attackerTeam == shipTeam)
                {
                    return false;
                }

                if (isServer && totalDamage > 0f)
                {
                    OnShipDamagedServer?.Invoke(shipTeam, hit.m_point, totalDamage, attackerPeerId);
                }

                PlayHitVisual(__instance.m_hitEffect, __instance.transform.position, hit.m_point);
                return false;
            }

            // Protect untagged vanilla survival Vagon (carts), TombStone, and non-match Ships
            // from Destructible damage during active Flood matches.
            if (IsProtectedSurvivalVehicleOrTombstone(__instance, zdo))
            {
                hit.m_damage.Modify(0f);
                return false;
            }

            return true;
        }

        // -----------------------------------------------------------------
        // 3. Projectile.OnHit(Collider, Vector3, bool, Vector3)
        // FL-4: Catapult self-hull immunity guard.
        // Track 4: SpearChitin Abyssal Harpoon ship-to-ship winch registration.
        // -----------------------------------------------------------------

        [HarmonyPatch(
            typeof(Projectile),
            nameof(Projectile.OnHit),
            new[] { typeof(Collider), typeof(Vector3), typeof(bool), typeof(Vector3) })]
        [HarmonyPrefix]
        private static bool Projectile_OnHit_Prefix(
            Projectile __instance,
            Collider collider,
            Vector3 hitPoint,
            bool water,
            Vector3 normal)
        {
            _activeCatapultHitTeam = 0;

            if (!IsMatchActive || __instance == null)
            {
                return true;
            }

            FloodCatapultProjectileTag catTag = __instance.GetComponent<FloodCatapultProjectileTag>();
            if (catTag != null && catTag.SourceShipTeam > 0)
            {
                _activeCatapultHitTeam = catTag.SourceShipTeam;
                RecordRecentCatapultBlast(catTag.SourceShipTeam, hitPoint);

                // Immediately ignore direct collision against the firing ship's own hull or figurehead.
                if (!water && collider != null)
                {
                    int hitShipTeam = ResolveShipTeamFromCollider(collider);
                    if (hitShipTeam > 0 && hitShipTeam == catTag.SourceShipTeam)
                    {
                        _activeCatapultHitTeam = 0;
                        return false;
                    }
                }
            }

            return true;
        }

        [HarmonyPatch(
            typeof(Projectile),
            nameof(Projectile.OnHit),
            new[] { typeof(Collider), typeof(Vector3), typeof(bool), typeof(Vector3) })]
        [HarmonyPostfix]
        private static void Projectile_OnHit_Postfix(
            Projectile __instance,
            Collider collider,
            Vector3 hitPoint,
            bool water,
            Vector3 normal)
        {
            _activeCatapultHitTeam = 0;

            if (!IsMatchActive ||
                ActiveMode != FloodGameMode.DrakkarWars ||
                FloodStateMachine.CurrentPhase != FloodPhase.Fight ||
                __instance == null ||
                water ||
                collider == null ||
                ZNet.instance == null)
            {
                return;
            }

            FloodBalanceData balance = FloodBalanceConfig.Current;
            if (balance != null && !balance.EnableYardarmGrappleAndHarpoonWinch)
            {
                return;
            }

            if (!IsAbyssalHarpoonProjectile(__instance))
            {
                return;
            }

            if (!(__instance.m_owner is Player shooter) || shooter.IsDead())
            {
                return;
            }

            int teamB = ResolveShipTeamAndZdoFromCollider(collider, out ZDOID hitShipZdoId);
            if (teamB <= 0)
            {
                return;
            }

            int teamA = ResolveTeamForPlayer(shooter);
            if (teamA <= 0)
            {
                teamA = ResolveBoardedShipTeam(shooter);
            }

            if (teamA <= 0 || teamA == teamB)
            {
                return;
            }

            float distSq = (shooter.transform.position - hitPoint).sqrMagnitude;
            if (distSq > HarpoonWinchMaxRangeMeters * HarpoonWinchMaxRangeMeters)
            {
                return;
            }

            if (ZNet.instance.IsServer())
            {
                DrakkarShipEngine.RegisterHarpoonWinchServer(teamA, teamB, hitPoint);
            }
            else if (shooter == Player.m_localPlayer && !hitShipZdoId.IsNone())
            {
                FloodRpcBus.SendHarpoonWinchReq(hitShipZdoId, hitPoint);
            }
        }

        // -----------------------------------------------------------------
        // 4. WearNTear.UpdateSupport()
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
        // 5. Character.Damage(HitData hit) & Character.RPC_Damage(long, HitData)
        // -----------------------------------------------------------------

        [HarmonyPatch(typeof(Character), nameof(Character.Damage), new[] { typeof(HitData) })]
        [HarmonyPrefix]
        private static bool Character_Damage_Prefix(Character __instance, HitData hit)
        {
            if (!IsMatchActive || __instance == null || hit == null)
            {
                return true;
            }

            // Protect tamed survival animals (wolves, boars, lox, asksvin, hens) from all match combat.
            if (IsProtectedTamedAnimal(__instance))
            {
                hit.m_damage.Modify(0f);
                return false;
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

            // Block ship-deck ImpactEffect collisions so moving Drakkar/Karve hulls never crush boarded players.
            if (hit.m_hitType == HitData.HitType.Boat)
            {
                hit.m_damage.Modify(0f);
                return false;
            }

            // Block non-water damage to players during Lobby and Build preparation phases.
            FloodPhase currentPhase = FloodStateMachine.CurrentPhase;
            if (currentPhase == FloodPhase.Lobby || currentPhase == FloodPhase.Build)
            {
                hit.m_damage.Modify(0f);
                return false;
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

            // Protect active Coastal Ocean Flood participants from wild terrestrial shoreline MonsterAI.
            if (IsCoastalFloodActive() && IsWildShorelineCreature(attacker))
            {
                hit.m_damage.Modify(0f);
                return false;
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

        [HarmonyPatch(typeof(Character), nameof(Character.RPC_Damage), new[] { typeof(long), typeof(HitData) })]
        [HarmonyPrefix]
        private static bool Character_RPC_Damage_Prefix(Character __instance, long sender, HitData hit)
        {
            if (!IsMatchActive || __instance == null || hit == null)
            {
                return true;
            }

            if (IsProtectedTamedAnimal(__instance))
            {
                hit.m_damage.Modify(0f);
                return false;
            }

            return true;
        }

        // -----------------------------------------------------------------
        // 6. Minimap.UpdateExplore(float dt, Player player)
        // FL-5: Guarantees survival fog-of-war is never polluted during a match
        // even when Tactical Radar is disabled in config.
        // -----------------------------------------------------------------

        [HarmonyPatch(typeof(Minimap), nameof(Minimap.UpdateExplore), new[] { typeof(float), typeof(Player) })]
        [HarmonyPrefix]
        private static bool Minimap_UpdateExplore_Prefix()
        {
            return !IsMatchActive;
        }

        // -----------------------------------------------------------------
        // 6b. RandEventSystem.UpdateRandomEvent(float dt)
        // Suppresses vanilla server raids during active Coastal Harbor,
        // Open-World Coast, Drakkar Wars, and Ragnarok Armada matches.
        // -----------------------------------------------------------------

        [HarmonyPatch(typeof(RandEventSystem), nameof(RandEventSystem.UpdateRandomEvent), new[] { typeof(float) })]
        [HarmonyPrefix]
        private static bool RandEventSystem_UpdateRandomEvent_Prefix(float dt)
        {
            if ((IsMatchActive || FloodStateMachine.IsMatchActive) &&
                ZNet.instance != null &&
                ZNet.instance.IsServer())
            {
                return false;
            }

            return true;
        }

        // -----------------------------------------------------------------
        // 7. Wild Shoreline MonsterAI Protection (Coastal Ocean Flood Modes)
        // Prevents wild coastal mobs from aggroing or harassing active Flood
        // participants while allowing Overtime Gjalls & Armada enemies intact.
        // -----------------------------------------------------------------

        [HarmonyPatch(typeof(MonsterAI), nameof(MonsterAI.SetTarget), new[] { typeof(Character) })]
        [HarmonyPrefix]
        private static bool MonsterAI_SetTarget_Prefix(MonsterAI __instance, Character attacker)
        {
            if (!IsCoastalFloodActive() || __instance == null || !(attacker is Player))
            {
                return true;
            }

            if (IsWildShorelineMonsterAI(__instance) && IsNearActiveCoastalBasin(__instance.transform.position))
            {
                return false;
            }

            return true;
        }

        [HarmonyPatch(typeof(MonsterAI), nameof(MonsterAI.UpdateAI), new[] { typeof(float) })]
        [HarmonyPrefix]
        private static void MonsterAI_UpdateAI_Prefix(MonsterAI __instance)
        {
            if (!IsCoastalFloodActive() || __instance == null)
            {
                return;
            }

            if (!IsWildShorelineMonsterAI(__instance) || !IsNearActiveCoastalBasin(__instance.transform.position))
            {
                return;
            }

            if (__instance.m_targetCreature is Player)
            {
                __instance.m_targetCreature = null;
                __instance.SetAlerted(false);
                __instance.SetHuntPlayer(false);
            }

            if (__instance.m_targetStatic != null)
            {
                __instance.m_targetStatic = null;
            }
        }

        private static bool IsCoastalFloodActive()
        {
            return IsMatchActive &&
                   !FloodStateMachine.IsOceanShipMode(ActiveMode) &&
                   FloodBasinManager.IsCoastalOceanMode;
        }

        private static bool IsNearActiveCoastalBasin(Vector3 worldPos)
        {
            Vector3 origin = FloodBasinManager.BasinOrigin;
            float dx = worldPos.x - origin.x;
            float dz = worldPos.z - origin.z;
            return ((dx * dx) + (dz * dz)) <= (165f * 165f);
        }

        private static bool IsWildShorelineCreature(Character character)
        {
            if (character == null || character is Player)
            {
                return false;
            }

            ZNetView nview = character.m_nview;
            if (nview != null && nview.IsValid())
            {
                ZDO zdo = nview.GetZDO();
                if (zdo != null &&
                    (zdo.GetBool(FloodZdoKeys.RoundPiece, false) ||
                     zdo.GetBool(FloodZdoKeys.OvertimeGjall, false) ||
                     zdo.GetBool(FloodZdoKeys.ArmadaEnemyTag, false)))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool IsWildShorelineMonsterAI(MonsterAI ai)
        {
            if (ai == null)
            {
                return false;
            }

            return IsWildShorelineCreature(ai.m_character);
        }

        private static bool IsProtectedTamedAnimal(Character character)
        {
            if (character == null || character is Player || !character.IsTamed())
            {
                return false;
            }

            ZNetView nview = character.m_nview;
            if (nview != null && nview.IsValid())
            {
                ZDO zdo = nview.GetZDO();
                if (zdo != null &&
                    (zdo.GetBool(FloodZdoKeys.RoundPiece, false) ||
                     zdo.GetBool(FloodZdoKeys.OvertimeGjall, false) ||
                     zdo.GetBool(FloodZdoKeys.ArmadaEnemyTag, false)))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool IsProtectedSurvivalVehicleOrTombstone(Component target, ZDO zdo)
        {
            if (target == null)
            {
                return false;
            }

            // Match-spawned ships (vf_ship_team) and match round pieces (vf_round_piece) follow match rules.
            if (zdo != null &&
                (zdo.GetInt(FloodZdoKeys.ShipTeam, 0) != 0 ||
                 zdo.GetBool(FloodZdoKeys.RoundPiece, false)))
            {
                return false;
            }

            return target.GetComponentInParent<Vagon>() != null ||
                   target.GetComponentInParent<TombStone>() != null ||
                   target.GetComponentInParent<Ship>() != null;
        }

        // -----------------------------------------------------------------
        // Helpers
        // -----------------------------------------------------------------

        private static void RecordRecentCatapultBlast(int sourceShipTeam, Vector3 point)
        {
            float now = Time.time;
            for (int i = RecentCatapultBlasts.Count - 1; i >= 0; i--)
            {
                if (RecentCatapultBlasts[i].ExpireTime <= now)
                {
                    RecentCatapultBlasts.RemoveAt(i);
                }
            }

            RecentCatapultBlasts.Add(new RecentCatapultBlast
            {
                SourceShipTeam = sourceShipTeam,
                Point = point,
                ExpireTime = now + CatapultBlastTtlSec
            });
        }

        private static bool IsCatapultSelfHit(int targetShipTeam, Vector3 hitPoint)
        {
            if (targetShipTeam <= 0)
            {
                return false;
            }

            if (_activeCatapultHitTeam > 0 && _activeCatapultHitTeam == targetShipTeam)
            {
                return true;
            }

            float now = Time.time;
            for (int i = RecentCatapultBlasts.Count - 1; i >= 0; i--)
            {
                RecentCatapultBlast blast = RecentCatapultBlasts[i];
                if (blast.ExpireTime <= now)
                {
                    RecentCatapultBlasts.RemoveAt(i);
                    continue;
                }

                if (blast.SourceShipTeam == targetShipTeam &&
                    (blast.Point - hitPoint).sqrMagnitude <= CatapultBlastMatchRadiusSq)
                {
                    return true;
                }
            }

            return false;
        }

        private static int ResolveShipTeamFromCollider(Collider collider)
        {
            return ResolveShipTeamAndZdoFromCollider(collider, out _);
        }

        private static int ResolveShipTeamAndZdoFromCollider(Collider collider, out ZDOID shipZdoId)
        {
            shipZdoId = ZDOID.None;
            if (collider == null)
            {
                return 0;
            }

            Ship ship = collider.GetComponentInParent<Ship>();
            if (ship != null && ship.m_nview != null && ship.m_nview.IsValid())
            {
                ZDO zdo = ship.m_nview.GetZDO();
                if (zdo != null)
                {
                    int team = zdo.GetInt(FloodZdoKeys.ShipTeam, 0);
                    if (team > 0)
                    {
                        shipZdoId = zdo.m_uid;
                        return team;
                    }
                }
            }

            ZNetView nview = collider.GetComponentInParent<ZNetView>();
            if (nview != null && nview.IsValid())
            {
                ZDO zdo = nview.GetZDO();
                if (zdo != null)
                {
                    int team = zdo.GetInt(FloodZdoKeys.ShipTeam, 0);
                    if (team > 0)
                    {
                        shipZdoId = zdo.m_uid;
                        return team;
                    }
                }
            }

            return 0;
        }

        private static int ResolveBoardedShipTeam(Player player)
        {
            if (player == null || Ship.s_currentShips == null)
            {
                return 0;
            }

            for (int i = 0; i < Ship.s_currentShips.Count; i++)
            {
                Ship ship = Ship.s_currentShips[i];
                if (ship == null || !ship.IsPlayerInBoat(player))
                {
                    continue;
                }

                if (ship.m_nview != null && ship.m_nview.IsValid())
                {
                    ZDO zdo = ship.m_nview.GetZDO();
                    if (zdo != null)
                    {
                        int team = zdo.GetInt(FloodZdoKeys.ShipTeam, 0);
                        if (team > 0)
                        {
                            return team;
                        }
                    }
                }
            }

            return 0;
        }

        private static bool IsAbyssalHarpoonProjectile(Projectile proj)
        {
            if (proj == null)
            {
                return false;
            }

            if (proj.m_weapon != null)
            {
                if (proj.m_weapon.m_dropPrefab != null &&
                    string.Equals(proj.m_weapon.m_dropPrefab.name, "SpearChitin", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                if (proj.m_weapon.m_shared != null &&
                    !string.IsNullOrEmpty(proj.m_weapon.m_shared.m_name) &&
                    proj.m_weapon.m_shared.m_name.IndexOf("chitin", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }

            string projName = proj.gameObject != null ? proj.gameObject.name : string.Empty;
            return !string.IsNullOrEmpty(projName) &&
                   (projName.IndexOf("chitin", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    projName.IndexOf("harpoon", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private static void PlayHitVisual(EffectList hitEffect, Vector3 fallbackPos, Vector3 hitPoint)
        {
            if (GUIManager.IsHeadless() || hitEffect == null || !hitEffect.HasEffects())
            {
                return;
            }

            Vector3 pos = hitPoint.sqrMagnitude > 0.001f ? hitPoint : fallbackPos;
            hitEffect.Create(pos, Quaternion.identity);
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
