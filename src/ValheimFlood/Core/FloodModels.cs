#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;

namespace ValheimFlood.Core
{
    public sealed class RaftPieceSpec
    {
        public string PrefabName { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public int CostGold { get; set; }
        public float MaxHp { get; set; }
        public float BuoyancyScore { get; set; }
        public float WeightScore { get; set; }
        public bool IsHullFoundation { get; set; }
        public float TouchRadius { get; set; } = 1.35f;
        public int TeamCap { get; set; }
    }

    public sealed class ShopItemSpec
    {
        public string ItemId { get; set; } = string.Empty;
        public string PrefabName { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string Category { get; set; } = string.Empty;
        public int CostGold { get; set; }
        public bool AllowInFlood { get; set; }
        public bool AllowInDrakkar { get; set; }
        public string AmmoPrefab { get; set; } = string.Empty;
        public int AmmoCount { get; set; }
        public bool IsConsumable { get; set; }

        public bool IsAllowedInMode(FloodGameMode mode)
        {
            return (mode == FloodGameMode.DrakkarWars || mode == FloodGameMode.RagnarokArmada)
                ? AllowInDrakkar
                : AllowInFlood;
        }
    }

    public sealed class RaftNode
    {
        public int PieceId { get; set; }
        public int TeamId { get; set; }
        public string PrefabName { get; set; } = string.Empty;
        public float PosX { get; set; }
        public float PosY { get; set; }
        public float PosZ { get; set; }
        public float MaxHp { get; set; }
        public float CurrentHp { get; set; }
        public float BuoyancyScore { get; set; }
        public float WeightScore { get; set; }
        public bool IsHullFoundation { get; set; }
        public float TouchRadius { get; set; } = 1.35f;
    }

    public sealed class TeamBuoyancySummary
    {
        public int TeamId { get; set; }
        public int PieceCount { get; set; }
        public int HullCount { get; set; }
        public int ComponentCount { get; set; }
        public float TotalBuoyancy { get; set; }
        public float TotalWeight { get; set; }
        public float NetBuoyancy { get; set; }
        public bool IsAfloat { get; set; }
    }

    public sealed class RaftSinkBatch
    {
        public int TeamId { get; set; }
        public RaftSinkReason Reason { get; set; } = RaftSinkReason.None;
        public List<RaftNode> SunkNodes { get; set; } = new List<RaftNode>();

        public bool HasSunkNodes => SunkNodes != null && SunkNodes.Count > 0;
    }

    /// <summary>
    /// Pure-C# multi-zone ship integrity state for Drakkar Ship Wars (Hull, 2-stage Mast, Rudder, Powder Keg).
    /// </summary>
    public sealed class ShipZoneState
    {
        public int TeamId { get; set; }
        public FloodShipClass ShipClass { get; set; } = FloodShipClass.Drakkar;
        public float HullHp { get; set; } = 2500f;
        public float HullMaxHp { get; set; } = 2500f;
        public int MastStagesRemaining { get; set; } = 2;
        public float MastStageHp { get; set; } = 600f;
        public float MastStageMaxHp { get; set; } = 600f;
        public float RudderHp { get; set; } = 450f;
        public float RudderMaxHp { get; set; } = 450f;
        public float PowderKegHp { get; set; } = 200f;
        public float PowderKegMaxHp { get; set; } = 200f;
        public bool PowderKegIntact { get; set; } = true;
        public bool IsSunk { get; set; }
        public float PowderKegHullDamageFraction { get; set; } = 0.40f;
        public float OceanCenterX { get; set; }
        public float OceanCenterY { get; set; }
        public float OceanCenterZ { get; set; }
        public float ShipPosX { get; set; }
        public float ShipPosY { get; set; }
        public float ShipPosZ { get; set; }
        public bool MastSnapped { get; set; }

        public static ShipZoneState Create(
            int teamId,
            FloodShipClass shipClass,
            float hullHp,
            float mastStageHp,
            float rudderHp,
            float powderKegHp,
            float powderKegHullDamageFraction = 0.40f)
        {
            float safeHull = Math.Max(1f, hullHp);
            float safeMast = Math.Max(1f, mastStageHp);
            float safeRudder = Math.Max(1f, rudderHp);
            float safeKeg = Math.Max(1f, powderKegHp);
            float safeFrac = Math.Max(0f, Math.Min(1f, powderKegHullDamageFraction));

            return new ShipZoneState
            {
                TeamId = teamId,
                ShipClass = shipClass,
                HullHp = safeHull,
                HullMaxHp = safeHull,
                MastStagesRemaining = 2,
                MastStageHp = safeMast,
                MastStageMaxHp = safeMast,
                RudderHp = safeRudder,
                RudderMaxHp = safeRudder,
                PowderKegHp = safeKeg,
                PowderKegMaxHp = safeKeg,
                PowderKegIntact = true,
                IsSunk = false,
                PowderKegHullDamageFraction = safeFrac
            };
        }

        public static ShipZoneState CreateDefault(int teamId, FloodShipClass shipClass)
        {
            switch (shipClass)
            {
                case FloodShipClass.Raft:
                    return Create(teamId, FloodShipClass.Raft, 650f, 200f, 180f, 120f, 0.40f);
                case FloodShipClass.Karve:
                    return Create(teamId, FloodShipClass.Karve, 1200f, 350f, 250f, 150f, 0.40f);
                case FloodShipClass.Longship:
                    return Create(teamId, FloodShipClass.Longship, 2000f, 480f, 360f, 175f, 0.40f);
                default:
                    return Create(teamId, FloodShipClass.Drakkar, 2500f, 600f, 450f, 200f, 0.40f);
            }
        }

        /// <summary>
        /// Applies damage to a ship zone and returns total effective structural damage dealt.
        /// </summary>
        public float ApplyZoneDamage(FloodShipZone zone, float damage, out bool kegDetonated, out bool shipSunk)
        {
            kegDetonated = false;
            shipSunk = IsSunk;

            if (IsSunk || damage <= 0f || float.IsNaN(damage) || float.IsInfinity(damage))
            {
                return 0f;
            }

            float totalApplied = 0f;

            switch (zone)
            {
                case FloodShipZone.Hull:
                {
                    float dealt = Math.Min(HullHp, damage);
                    HullHp = Math.Max(0f, HullHp - damage);
                    totalApplied = dealt;
                    if (HullHp <= 0f)
                    {
                        IsSunk = true;
                        shipSunk = true;
                    }
                    break;
                }

                case FloodShipZone.Mast:
                {
                    float remaining = damage;
                    while (remaining > 0f && MastStagesRemaining > 0)
                    {
                        float dealt = Math.Min(MastStageHp, remaining);
                        MastStageHp -= dealt;
                        remaining -= dealt;
                        totalApplied += dealt;

                        if (MastStageHp <= 0.0001f)
                        {
                            MastStagesRemaining--;
                            MastStageHp = MastStagesRemaining > 0 ? MastStageMaxHp : 0f;
                        }
                    }
                    break;
                }

                case FloodShipZone.Rudder:
                {
                    float dealt = Math.Min(RudderHp, damage);
                    RudderHp = Math.Max(0f, RudderHp - damage);
                    totalApplied = dealt;
                    break;
                }

                case FloodShipZone.PowderKeg:
                {
                    if (!PowderKegIntact)
                    {
                        return 0f;
                    }

                    float kegDealt = Math.Min(PowderKegHp, damage);
                    PowderKegHp = Math.Max(0f, PowderKegHp - damage);
                    totalApplied = kegDealt;

                    if (PowderKegHp <= 0.0001f)
                    {
                        PowderKegHp = 0f;
                        PowderKegIntact = false;
                        kegDetonated = true;

                        float catastropheDamage = HullMaxHp * Math.Max(0f, Math.Min(1f, PowderKegHullDamageFraction));
                        float hullDealt = Math.Min(HullHp, catastropheDamage);
                        HullHp = Math.Max(0f, HullHp - catastropheDamage);
                        totalApplied += hullDealt;

                        if (HullHp <= 0f)
                        {
                            IsSunk = true;
                            shipSunk = true;
                        }
                    }
                    break;
                }
            }

            return totalApplied;
        }

        /// <summary>
        /// Applies [P] Deck Plank Repair: restores hull fraction, rudder fraction, and +1 mast stage if hull &gt; 30%.
        /// </summary>
        public void ApplyPlankRepair(float hullFrac, float rudderFrac)
        {
            if (IsSunk)
            {
                return;
            }

            float safeHullFrac = Math.Max(0f, Math.Min(1f, hullFrac));
            float safeRudderFrac = Math.Max(0f, Math.Min(1f, rudderFrac));

            HullHp = Math.Min(HullMaxHp, HullHp + (HullMaxHp * safeHullFrac));
            RudderHp = Math.Min(RudderMaxHp, RudderHp + (RudderMaxHp * safeRudderFrac));

            if (MastStagesRemaining < 2 && HullMaxHp > 0f && (HullHp / HullMaxHp) > 0.30f)
            {
                MastStagesRemaining = Math.Min(2, MastStagesRemaining + 1);
                MastStageHp = MastStageMaxHp;
            }
        }

        /// <summary>
        /// Returns max allowed speed stage: 2 = Full, 1 = Half, 0 = Slow.
        /// </summary>
        public int GetMaxAllowedSpeedStage()
        {
            if (MastStagesRemaining >= 2)
            {
                return 2;
            }

            if (MastStagesRemaining == 1)
            {
                return 1;
            }

            return 0;
        }

        /// <summary>
        /// Returns rudder turn-rate multiplier: 1.0f (&gt;= 50% HP), 0.5f (&lt; 50% HP), 0.25f (0% HP).
        /// </summary>
        public float GetRudderMultiplier()
        {
            if (RudderMaxHp <= 0f || RudderHp <= 0.0001f)
            {
                return 0.25f;
            }

            float ratio = RudderHp / RudderMaxHp;
            if (ratio < 0.50f)
            {
                return 0.50f;
            }

            return 1.0f;
        }
    }

    public sealed class PlayerMatchState
    {
        public string PeerId { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public int TeamId { get; set; }
        public bool IsAlive { get; set; } = true;
        public bool IsBot { get; set; }
        public int PersonalGold { get; set; }
        public float DamageRemainder { get; set; }
        public float DamageDealt { get; set; }
        public int RoundsWon { get; set; }
        public int BasaltBombCharges { get; set; } = 1;
        public float LastUtilityUseTime { get; set; } = -999f;
        public HashSet<string> UnlockedShopItems { get; set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }

    public sealed class ScoreboardRow
    {
        public string PeerId { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public int TeamId { get; set; }
        public int Gold { get; set; }
        public float DamageDealt { get; set; }
        public int RoundsWon { get; set; }
        public bool IsAlive { get; set; }
    }

    public sealed class FloodMatchStateSnapshot
    {
        public FloodGameMode Mode { get; set; } = FloodGameMode.ClassicFlood;
        public FloodPhase Phase { get; set; } = FloodPhase.Idle;
        public int RoundNum { get; set; }
        public int MaxRounds { get; set; } = 5;
        public float PhaseRemainingSec { get; set; }
        public string ArenaOrShipLabel { get; set; } = "MeadhallBasin";
        public int TeamCount { get; set; }
        public float OceanCenterX { get; set; }
        public float OceanCenterY { get; set; }
        public float OceanCenterZ { get; set; }
        public float RedDeckSpawnX { get; set; }
        public float RedDeckSpawnY { get; set; }
        public float RedDeckSpawnZ { get; set; }
        public float BlueDeckSpawnX { get; set; }
        public float BlueDeckSpawnY { get; set; }
        public float BlueDeckSpawnZ { get; set; }
        public int ReadyCount { get; set; }
        public int LivingHumanCount { get; set; }
        public float BasinOriginX { get; set; }
        public float BasinOriginY { get; set; }
        public float BasinOriginZ { get; set; }
        public bool HasBasinOrigin { get; set; }
    }

    public sealed class ShipZoneSync
    {
        public ShipZoneState State { get; set; }
        public float OceanCenterX { get; set; }
        public float OceanCenterY { get; set; }
        public float OceanCenterZ { get; set; }
        public float ShipPosX { get; set; }
        public float ShipPosY { get; set; }
        public float ShipPosZ { get; set; }
        public bool MastSnapped { get; set; }
    }

    public sealed class FloodBotSyncEntry
    {
        public const byte FlagInWater = 1 << 0;
        public const byte FlagFiring = 1 << 1;
        public const byte FlagSwimming = 1 << 2;
        public const byte FlagRepairing = 1 << 3;
        public const byte FlagBombLavaThrow = 1 << 4;
        public const byte FlagGrappling = 1 << 5;
        public const byte FlagStaggered = 1 << 6;
        public const byte FlagWaveRoar = 1 << 7;

        public int BotId { get; set; }
        public int TeamId { get; set; }
        public byte Role { get; set; }
        public string DisplayName { get; set; } = string.Empty;
        public float PosX { get; set; }
        public float PosY { get; set; }
        public float PosZ { get; set; }
        public float YawDeg { get; set; }
        public float Speed { get; set; }
        public byte ActionFlags { get; set; }
        public int WeaponHash { get; set; }
        public int ChestHash { get; set; }
        public int LegHash { get; set; }
        public int HelmetHash { get; set; }
        public int CapeHash { get; set; }
        public int ShieldHash { get; set; }
        public int HairHash { get; set; }
        public int BeardHash { get; set; }
        public float Hp { get; set; }
        public float MaxHp { get; set; }
        public bool IsAlive { get; set; } = true;
    }

    public sealed class FloodPhaseBannerData
    {
        public string Title { get; set; } = string.Empty;
        public string Subtitle { get; set; } = string.Empty;
        public string AccentHex { get; set; } = "#FFD700";
        public float DurationSec { get; set; } = 3.5f;
    }

    public sealed class FloodMatchAwardEntry
    {
        public string AwardTitle { get; set; } = string.Empty;
        public string WinnerName { get; set; } = string.Empty;
        public string MetricText { get; set; } = string.Empty;
    }

    public sealed class FloodMatchAwardsData
    {
        public string ChampionName { get; set; } = string.Empty;
        public int ChampionWins { get; set; }
        public List<FloodMatchAwardEntry> Awards { get; set; } = new List<FloodMatchAwardEntry>();
    }

    public sealed class FloodPlayerMatchTelemetry
    {
        public string PeerId { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public float TotalSurvivalSec { get; set; }
        public float TotalStructureDamageDealt { get; set; }
        public int TotalGoldEarned { get; set; }
        public int PowderKegsAndCatapultHits { get; set; }
        public int WaterDunkCount { get; set; }
        public int RoundWins { get; set; }
        public int RepairsCompleted { get; set; }
        public int ArmadaKills { get; set; }
        public bool IsBot { get; set; }
    }

    public sealed class ArmadaWaveSyncData
    {
        public const byte HazardSquall = 1 << 0;
        public const byte HazardMaelstrom = 1 << 1;
        public const byte HazardLeviathan = 1 << 2;

        public int WaveNumber { get; set; }
        public int TotalWaves { get; set; } = 5;
        public string WaveTitle { get; set; } = string.Empty;
        public int EnemiesRemaining { get; set; }
        public float WaveTimerSec { get; set; }
        public bool IsIntermission { get; set; }
        public byte ActiveHazardsBitmask { get; set; }
        public float FlagshipHullPct { get; set; } = 1f;
        public int TotalKills { get; set; }
        public int TotalRepairs { get; set; }
    }

    public sealed class FloodSunkPieceVisualInfo
    {
        public string PrefabName { get; set; } = string.Empty;
        public float PosX { get; set; }
        public float PosY { get; set; }
        public float PosZ { get; set; }
        public float RotX { get; set; }
        public float RotY { get; set; }
        public float RotZ { get; set; }
        public float RotW { get; set; } = 1f;
    }

    public sealed class FloodWindSquallData
    {
        public float AngleDeg { get; set; }
        public float Intensity { get; set; }
        public float DurationSec { get; set; }
        public bool ResetToVanilla { get; set; }
    }

    /// <summary>
    /// Static lookup catalog for all 11 buildable raft pieces and all 9 Haldor Shop items.
    /// </summary>
    public static class FloodCatalog
    {
        private static readonly RaftPieceSpec[] RaftPiecesList =
        {
            new RaftPieceSpec
            {
                PrefabName = "wood_floor",
                DisplayName = "Pine Float Deck (2x2)",
                CostGold = 40,
                MaxHp = 250f,
                BuoyancyScore = 3.0f,
                WeightScore = 1.0f,
                IsHullFoundation = true,
                TouchRadius = 1.35f,
                TeamCap = 0
            },
            new RaftPieceSpec
            {
                PrefabName = "wood_wall",
                DisplayName = "Pine Bulwark (2x2)",
                CostGold = 30,
                MaxHp = 220f,
                BuoyancyScore = 0.5f,
                WeightScore = 1.0f,
                IsHullFoundation = false,
                TouchRadius = 1.35f,
                TeamCap = 0
            },
            new RaftPieceSpec
            {
                PrefabName = "wood_logwall",
                DisplayName = "Corewood Hull Log (4m)",
                CostGold = 65,
                MaxHp = 450f,
                BuoyancyScore = 4.5f,
                WeightScore = 1.5f,
                IsHullFoundation = true,
                TouchRadius = 2.25f,
                TeamCap = 0
            },
            new RaftPieceSpec
            {
                PrefabName = "wood_beam",
                DisplayName = "Timber Crossbeam (2m)",
                CostGold = 20,
                MaxHp = 180f,
                BuoyancyScore = 1.0f,
                WeightScore = 0.5f,
                IsHullFoundation = false,
                TouchRadius = 1.35f,
                TeamCap = 0
            },
            new RaftPieceSpec
            {
                PrefabName = "darkwood_wall",
                DisplayName = "Tarred Darkwood Bulkhead",
                CostGold = 95,
                MaxHp = 650f,
                BuoyancyScore = 1.5f,
                WeightScore = 2.0f,
                IsHullFoundation = false,
                TouchRadius = 1.35f,
                TeamCap = 0
            },
            new RaftPieceSpec
            {
                PrefabName = "stone_wall_2x1",
                DisplayName = "Stone Citadel Bastion",
                CostGold = 140,
                MaxHp = 1100f,
                BuoyancyScore = 0.0f,
                WeightScore = 4.5f,
                IsHullFoundation = false,
                TouchRadius = 1.35f,
                TeamCap = 0
            },
            new RaftPieceSpec
            {
                PrefabName = "blackmarble_floor",
                DisplayName = "Black Marble Armored Deck",
                CostGold = 180,
                MaxHp = 1400f,
                BuoyancyScore = 1.0f,
                WeightScore = 4.0f,
                IsHullFoundation = true,
                TouchRadius = 1.35f,
                TeamCap = 0
            },
            new RaftPieceSpec
            {
                PrefabName = "piece_shieldgenerator",
                DisplayName = "Dvergr Ward Bubble",
                CostGold = 320,
                MaxHp = 600f,
                BuoyancyScore = 0.0f,
                WeightScore = 3.5f,
                IsHullFoundation = false,
                TouchRadius = 1.35f,
                TeamCap = 1
            },
            new RaftPieceSpec
            {
                PrefabName = "piece_turret",
                DisplayName = "Auto-Ballista Turret",
                CostGold = 360,
                MaxHp = 550f,
                BuoyancyScore = 0.0f,
                WeightScore = 3.5f,
                IsHullFoundation = false,
                TouchRadius = 1.35f,
                TeamCap = 1
            },
            new RaftPieceSpec
            {
                PrefabName = "fermenter",
                DisplayName = "Mead-Barrel Float Pontoon",
                CostGold = 35,
                MaxHp = 320f,
                BuoyancyScore = 5.0f,
                WeightScore = 0.8f,
                IsHullFoundation = true,
                TouchRadius = 1.45f,
                TeamCap = 0
            },
            new RaftPieceSpec
            {
                PrefabName = "piece_chest_wood",
                DisplayName = "Cargo Supply Crate Bulwark",
                CostGold = 25,
                MaxHp = 240f,
                BuoyancyScore = 1.5f,
                WeightScore = 0.7f,
                IsHullFoundation = false,
                TouchRadius = 1.20f,
                TeamCap = 0
            }
        };

        private static readonly ShopItemSpec[] ShopItemsList =
        {
            new ShopItemSpec
            {
                ItemId = "bow_crude",
                PrefabName = "Bow",
                DisplayName = "Crude Bow",
                Category = "Weapon",
                CostGold = 0,
                AllowInFlood = true,
                AllowInDrakkar = false,
                AmmoPrefab = "ArrowWood",
                AmmoCount = 100,
                IsConsumable = false
            },
            new ShopItemSpec
            {
                ItemId = "bow_huntsman",
                PrefabName = "BowHuntsman",
                DisplayName = "Huntsman Bow",
                Category = "Weapon",
                CostGold = 220,
                AllowInFlood = true,
                AllowInDrakkar = true,
                AmmoPrefab = "ArrowFire",
                AmmoCount = 60,
                IsConsumable = false
            },
            new ShopItemSpec
            {
                ItemId = "bow_draugr",
                PrefabName = "BowDraugrFang",
                DisplayName = "Draugr Fang",
                Category = "Weapon",
                CostGold = 420,
                AllowInFlood = true,
                AllowInDrakkar = false,
                AmmoPrefab = "ArrowObsidian",
                AmmoCount = 60,
                IsConsumable = false
            },
            new ShopItemSpec
            {
                ItemId = "crossbow_arbalest",
                PrefabName = "CrossbowArbalest",
                DisplayName = "Arbalest Crossbow",
                Category = "Weapon",
                CostGold = 520,
                AllowInFlood = true,
                AllowInDrakkar = true,
                AmmoPrefab = "BoltBlackmetal",
                AmmoCount = 40,
                IsConsumable = false
            },
            new ShopItemSpec
            {
                ItemId = "staff_fireball",
                PrefabName = "StaffFireball",
                DisplayName = "Staff of Embers",
                Category = "Siege",
                CostGold = 680,
                AllowInFlood = true,
                AllowInDrakkar = false,
                AmmoPrefab = string.Empty,
                AmmoCount = 0,
                IsConsumable = false
            },
            new ShopItemSpec
            {
                ItemId = "axe_bronze",
                PrefabName = "AxeBronze",
                DisplayName = "Bronze Boarding Axe",
                Category = "Weapon",
                CostGold = 150,
                AllowInFlood = true,
                AllowInDrakkar = true,
                AmmoPrefab = string.Empty,
                AmmoCount = 0,
                IsConsumable = false
            },
            new ShopItemSpec
            {
                ItemId = "spear_harpoon",
                PrefabName = "SpearChitin",
                DisplayName = "Abyssal Harpoon",
                Category = "Utility",
                CostGold = 260,
                AllowInFlood = true,
                AllowInDrakkar = true,
                AmmoPrefab = string.Empty,
                AmmoCount = 0,
                IsConsumable = false
            },
            new ShopItemSpec
            {
                ItemId = "bomb_lava_refill",
                PrefabName = "BombLava",
                DisplayName = "Basalt Bomb Refill",
                Category = "Utility",
                CostGold = 150,
                AllowInFlood = true,
                AllowInDrakkar = false,
                AmmoPrefab = string.Empty,
                AmmoCount = 1,
                IsConsumable = true
            },
            new ShopItemSpec
            {
                ItemId = "bomb_ooze",
                PrefabName = "BombOoze",
                DisplayName = "Ooze Bomb Pack",
                Category = "Siege",
                CostGold = 180,
                AllowInFlood = true,
                AllowInDrakkar = false,
                AmmoPrefab = string.Empty,
                AmmoCount = 4,
                IsConsumable = true
            }
        };

        private static readonly Dictionary<string, RaftPieceSpec> RaftPiecesByPrefab;
        private static readonly Dictionary<string, ShopItemSpec> ShopItemsById;
        private static readonly Dictionary<string, ShopItemSpec> ShopItemsByPrefab;

        static FloodCatalog()
        {
            RaftPiecesByPrefab = new Dictionary<string, RaftPieceSpec>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < RaftPiecesList.Length; i++)
            {
                RaftPiecesByPrefab[RaftPiecesList[i].PrefabName] = RaftPiecesList[i];
            }

            ShopItemsById = new Dictionary<string, ShopItemSpec>(StringComparer.OrdinalIgnoreCase);
            ShopItemsByPrefab = new Dictionary<string, ShopItemSpec>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < ShopItemsList.Length; i++)
            {
                ShopItemsById[ShopItemsList[i].ItemId] = ShopItemsList[i];
                ShopItemsByPrefab[ShopItemsList[i].PrefabName] = ShopItemsList[i];
            }
        }

        public static IReadOnlyList<RaftPieceSpec> AllRaftPieces => RaftPiecesList;
        public static IReadOnlyList<ShopItemSpec> AllShopItems => ShopItemsList;

        public static bool TryGetRaftPiece(string prefabName, out RaftPieceSpec spec)
        {
            spec = null;
            if (string.IsNullOrWhiteSpace(prefabName))
            {
                return false;
            }

            string clean = CleanPrefabName(prefabName);
            return RaftPiecesByPrefab.TryGetValue(clean, out spec);
        }

        public static bool TryGetShopItem(string itemId, out ShopItemSpec spec)
        {
            spec = null;
            if (string.IsNullOrWhiteSpace(itemId))
            {
                return false;
            }

            return ShopItemsById.TryGetValue(itemId.Trim(), out spec);
        }

        public static bool TryGetShopItemByPrefab(string prefabName, out ShopItemSpec spec)
        {
            spec = null;
            if (string.IsNullOrWhiteSpace(prefabName))
            {
                return false;
            }

            string clean = CleanPrefabName(prefabName);
            return ShopItemsByPrefab.TryGetValue(clean, out spec);
        }

        public static List<ShopItemSpec> GetShopItemsForMode(FloodGameMode mode)
        {
            var result = new List<ShopItemSpec>(ShopItemsList.Length);
            for (int i = 0; i < ShopItemsList.Length; i++)
            {
                if (ShopItemsList[i].IsAllowedInMode(mode))
                {
                    result.Add(ShopItemsList[i]);
                }
            }

            return result;
        }

        public static string CleanPrefabName(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return string.Empty;
            }

            string trimmed = raw.Trim();
            int cloneIdx = trimmed.IndexOf("(Clone)", StringComparison.OrdinalIgnoreCase);
            if (cloneIdx >= 0)
            {
                trimmed = trimmed.Substring(0, cloneIdx).Trim();
            }

            return trimmed;
        }
    }

    /// <summary>
    /// Normalizes Valheim 1.0 PlatformUserID strings ("Steam_&lt;id64&gt;") and bare Steam64 digits consistently.
    /// </summary>
    public static class FloodPeerIdHelper
    {
        private const string SteamPrefix = "Steam_";

        public static string NormalizePeerId(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return string.Empty;
            }

            string trimmed = raw.Trim();

            if (trimmed.StartsWith(SteamPrefix, StringComparison.OrdinalIgnoreCase))
            {
                string suffix = trimmed.Substring(SteamPrefix.Length).Trim();
                if (IsAllAsciiDigits(suffix))
                {
                    return SteamPrefix + suffix;
                }

                return SteamPrefix + suffix;
            }

            if (IsAllAsciiDigits(trimmed))
            {
                return SteamPrefix + trimmed;
            }

            return trimmed;
        }

        public static bool AreSamePeer(string a, string b)
        {
            string normA = NormalizePeerId(a);
            string normB = NormalizePeerId(b);
            if (string.IsNullOrEmpty(normA) || string.IsNullOrEmpty(normB))
            {
                return false;
            }

            return string.Equals(normA, normB, StringComparison.OrdinalIgnoreCase);
        }

        public static string ExtractNumericId(string raw)
        {
            string normalized = NormalizePeerId(raw);
            if (normalized.StartsWith(SteamPrefix, StringComparison.OrdinalIgnoreCase))
            {
                string suffix = normalized.Substring(SteamPrefix.Length);
                if (IsAllAsciiDigits(suffix))
                {
                    return suffix;
                }
            }

            return normalized;
        }

        private static bool IsAllAsciiDigits(string s)
        {
            if (string.IsNullOrEmpty(s))
            {
                return false;
            }

            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c < '0' || c > '9')
                {
                    return false;
                }
            }

            return true;
        }
    }

    [Flags]
    public enum CoastalBiomeKind
    {
        None = 0,
        Meadows = 1 << 0,
        Swamp = 1 << 1,
        Mountain = 1 << 2,
        BlackForest = 1 << 3,
        Plains = 1 << 4,
        AshLands = 1 << 5,
        DeepNorth = 1 << 6,
        Ocean = 1 << 7,
        Mistlands = 1 << 8
    }

    /// <summary>
    /// Pure-C# math, scoring, slipway launch curve, and wire-compatibility helpers shared between
    /// ValheimFlood runtime systems (OceanLocatorService, FloodBasinManager, DynamicWaterController,
    /// FloodRpcBus) and net8.0 xUnit tests.
    /// </summary>
    public static class CoastalHarborMath
    {
        public const float SkyBasinAltitudeThresholdY = 5400f;

        // Real-ocean coastal harbor vertical geometry (Y = 30.0m Valheim sea level)
        public const float CoastalBasinOriginY = FloodConstants.SeaLevelY - 4.5f; // 25.5f
        public const float CoastalBuildDeckWorldY = 32.2f;
        public const float CoastalRaftLaunchTargetWorldY = 30.65f;
        public const float CoastalSlipwayLaunchDropMeters = CoastalBuildDeckWorldY - CoastalRaftLaunchTargetWorldY; // 1.55f
        public const float CoastalSlipwayLaunchDurationSec = 2.2f;
        public const float CoastalDryWaterWorldY = 29.4f;
        public const float CoastalFloodTargetWorldY = FloodConstants.SeaLevelY + 0.78f; // 30.78f
        public const float CoastalOvertimeMaxSurgeMeters = 3.2f;
        public const float CoastalHarborSeabedY = 20.0f;
        public const float CoastalSubmergedStoneMaxY = 35.5f;

        /// <summary>
        /// Pure-C# CoastalOcean blueprint piece filter:
        /// skips stray open-water gates/doors, tents, and submerged sky-basin ruins
        /// (<c>stone_floor*</c>, <c>stone_pillar*</c>, <c>stone_wall*</c>, <c>stone_arch*</c>,
        /// <c>grausten_*</c>, <c>blackmarble_*</c> below 35.5m, plus underwater wood floors/beams below 30.5m)
        /// so the natural fjord cove water and seabed remain completely clean.
        /// </summary>
        public static bool ShouldSkipCoastalBlueprintPiece(string prefabName, float worldY)
        {
            if (string.IsNullOrWhiteSpace(prefabName))
            {
                return true;
            }

            string lower = prefabName.Trim().ToLowerInvariant();
            if (lower.Contains("gate") || lower.Contains("door") || lower.Contains("tent"))
            {
                return true;
            }

            if (worldY < CoastalSubmergedStoneMaxY &&
                (lower.StartsWith("stone_floor", StringComparison.Ordinal) ||
                 lower.StartsWith("stone_pillar", StringComparison.Ordinal) ||
                 lower.StartsWith("stone_wall", StringComparison.Ordinal) ||
                 lower.StartsWith("stone_arch", StringComparison.Ordinal) ||
                 lower.StartsWith("grausten_", StringComparison.Ordinal) ||
                 lower.StartsWith("blackmarble_", StringComparison.Ordinal) ||
                 lower.StartsWith("iron_grate", StringComparison.Ordinal) ||
                 lower.StartsWith("piece_icecube", StringComparison.Ordinal)))
            {
                return true;
            }

            if (worldY < FloodConstants.SeaLevelY + 0.5f &&
                (lower.StartsWith("wood_floor", StringComparison.Ordinal) ||
                 lower.StartsWith("wood_pillar", StringComparison.Ordinal) ||
                 lower.StartsWith("wood_beam", StringComparison.Ordinal)))
            {
                return true;
            }

            return false;
        }

        // Coastal harbor candidate thresholds (NW quadrant X in [-5800, -2200], Z in [2200, 5800])
        public const float HarborScanMinX = -5800f;
        public const float HarborScanMaxX = -2200f;
        public const float HarborScanMinZ = 2200f;
        public const float HarborScanMaxZ = 5800f;
        public const float HarborBayWaterMaxHeight = 25.2f;
        public const float HarborBayWaterFallbackMaxHeight = 27.0f;
        public const float HarborShorelineMinHeight = 31.5f;
        public const float HarborShorelineMinRadius = 45f;
        public const float HarborShorelineMaxRadius = 130f;
        public const int HarborMinShorelineSectors = 3;
        public const float OpenWorldCoastMaxRadius = 160f;
        public const float BuildBayCenterOffsetXZ = 22.0f;
        public const float BuildBayClutterHalfExtentMeters = 5.0f;
        public const float MinRivalBoatWaterDepthMeters = 3.0f;
        public const float DeepBayHullCheckRadiusMeters = 6.0f;

        // Shoreline Viking Campfire Spectator Overlook geometry
        public const int ShorelineOverlookAzimuthCount = 24;
        public const float ShorelineOverlookMinGroundY = 31.4f;
        public const float ShorelineOverlookMaxGroundY = 44.0f;
        public const float ShorelineOverlookIdealGroundY = 35.0f;
        public const float ShorelineOverlookMinPropDryGroundY = FloodConstants.SeaLevelY + 0.5f;
        public static readonly float[] ShorelineOverlookRadii = { 48f, 62f, 78f };

        /// <summary>
        /// Dry-land guard for Shoreline Spectator Overlook props: rejects underwater or
        /// wave-washed coordinates below <see cref="ShorelineOverlookMinPropDryGroundY"/> (30.5m).
        /// </summary>
        public static bool IsDryLandOverlookPropPosition(float groundY)
        {
            return IsFinite(groundY) && groundY >= ShorelineOverlookMinPropDryGroundY;
        }

        /// <summary>
        /// Resolves biome-matched Shoreline Overlook dressing prefabs and beacon light tint
        /// for each of the 6 built-in ValheimFlood coastal basins so IceFjord, Ashlands,
        /// Swamp, Dvergr, and Plains harbors never spawn mismatched Meadows props.
        /// </summary>
        public static CoastalOverlookTheme GetOverlookThemeForBasin(string basinName)
        {
            string clean = string.IsNullOrWhiteSpace(basinName) ? string.Empty : basinName.Trim();

            if (string.Equals(clean, "DeepNorthIceFjord", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(clean, "DeepNorth", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(clean, "IceFjord", StringComparison.OrdinalIgnoreCase))
            {
                return new CoastalOverlookTheme(
                    "DeepNorthIceFjord",
                    new[] { "piece_groundtorch_blue", "piece_brazierfloor01", "piece_dvergr_lantern" },
                    new[] { "stone_floor_2x2", "piece_bench01", "wood_beam" },
                    new[] { "piece_banner04", "piece_banner01", "piece_groundtorch_blue" },
                    new[] { "stone_pillar", "wood_pole_log_4", "wood_pole2" },
                    0.42f, 0.78f, 1.00f);
            }

            if (string.Equals(clean, "AshlandsCaldera", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(clean, "Ashlands", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(clean, "Caldera", StringComparison.OrdinalIgnoreCase))
            {
                return new CoastalOverlookTheme(
                    "AshlandsCaldera",
                    new[] { "piece_brazierfloor01", "bonfire", "piece_groundtorch_wood" },
                    new[] { "Piece_grausten_floor_2x2", "stone_floor_2x2", "piece_bench01" },
                    new[] { "piece_banner02", "piece_banner01", "piece_brazierfloor01" },
                    new[] { "Piece_grausten_pillarbase_medium", "stone_pillar", "wood_pole_log_4" },
                    1.00f, 0.38f, 0.14f);
            }

            if (string.Equals(clean, "SunkenSwampCrypts", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(clean, "SwampCrypts", StringComparison.OrdinalIgnoreCase))
            {
                return new CoastalOverlookTheme(
                    "SunkenSwampCrypts",
                    new[] { "piece_groundtorch_green", "piece_brazierfloor01", "fire_pit" },
                    new[] { "piece_logbench", "piece_bench01", "wood_beam" },
                    new[] { "piece_banner03", "piece_banner01", "piece_groundtorch_green" },
                    new[] { "stone_pillar", "wood_pole_log_4", "wood_pole2" },
                    0.36f, 0.96f, 0.44f);
            }

            if (string.Equals(clean, "DvergrAtoll", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(clean, "BlackForestFjord", StringComparison.OrdinalIgnoreCase))
            {
                return new CoastalOverlookTheme(
                    "DvergrAtoll",
                    new[] { "piece_dvergr_lantern", "piece_brazierfloor01", "fire_pit" },
                    new[] { "blackmarble_2x2x1", "piece_bench01", "wood_beam" },
                    new[] { "piece_banner04", "piece_banner01", "piece_dvergr_lantern" },
                    new[] { "blackmarble_column_2", "stone_pillar", "wood_pole_log_4" },
                    0.62f, 0.86f, 1.00f);
            }

            if (string.Equals(clean, "PlainsFulingLagoon", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(clean, "FulingLagoon", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(clean, "PlainsLagoon", StringComparison.OrdinalIgnoreCase))
            {
                return new CoastalOverlookTheme(
                    "PlainsFulingLagoon",
                    new[] { "bonfire", "piece_brazierfloor01", "fire_pit" },
                    new[] { "piece_logbench", "piece_bench01", "wood_bench" },
                    new[] { "piece_banner02", "piece_banner01", "piece_brazierfloor01" },
                    new[] { "wood_pole_log_4", "wood_pole2", "wood_pole" },
                    1.00f, 0.62f, 0.18f);
            }

            return new CoastalOverlookTheme(
                "MeadhallBasin",
                new[] { "fire_pit", "bonfire", "piece_brazierfloor01", "piece_groundtorch_wood" },
                new[] { "piece_bench01", "wood_bench", "piece_logbench", "wood_beam" },
                new[] { "piece_banner01", "piece_banner02", "piece_banner03", "piece_banner04", "piece_brazierfloor01" },
                new[] { "wood_pole_log_4", "wood_pole2", "wood_pole" },
                1.00f, 0.58f, 0.20f);
        }

        // Scenic fjord / archipelago sound thresholds for DrakkarWars & RagnarokArmada
        public const float ScenicFjordNavigableRadius = 125f;
        public const float ScenicFjordInnerMaxHeight = 15.0f;
        public const float ScenicFjordOuterMinRadius = 160f;
        public const float ScenicFjordOuterMaxRadius = 320f;
        public const float ScenicFjordLandMinHeight = 33.0f;
        public const int ScenicFjordMinLandSectors = 3;

        public const float MaxValidWorldCoordAbs = 15000f;
        public const float MinValidOriginY = -200f;
        public const float MaxValidOriginY = 12000f;

        public static CoastalBiomeKind GetPreferredBiomesForBasin(string basinName)
        {
            if (string.IsNullOrWhiteSpace(basinName))
            {
                return CoastalBiomeKind.Meadows;
            }

            string clean = basinName.Trim();
            if (string.Equals(clean, "MeadhallBasin", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(clean, "MeadowsBay", StringComparison.OrdinalIgnoreCase))
            {
                return CoastalBiomeKind.Meadows;
            }

            if (string.Equals(clean, "DvergrAtoll", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(clean, "BlackForestFjord", StringComparison.OrdinalIgnoreCase))
            {
                return CoastalBiomeKind.BlackForest | CoastalBiomeKind.Mistlands;
            }

            if (string.Equals(clean, "PlainsFulingLagoon", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(clean, "FulingLagoon", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(clean, "PlainsLagoon", StringComparison.OrdinalIgnoreCase))
            {
                return CoastalBiomeKind.Plains;
            }

            if (string.Equals(clean, "SunkenSwampCrypts", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(clean, "SwampCrypts", StringComparison.OrdinalIgnoreCase))
            {
                return CoastalBiomeKind.Swamp;
            }

            if (string.Equals(clean, "DeepNorthIceFjord", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(clean, "DeepNorth", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(clean, "IceFjord", StringComparison.OrdinalIgnoreCase))
            {
                return CoastalBiomeKind.Mountain | CoastalBiomeKind.DeepNorth;
            }

            if (string.Equals(clean, "AshlandsCaldera", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(clean, "Ashlands", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(clean, "Caldera", StringComparison.OrdinalIgnoreCase))
            {
                return CoastalBiomeKind.AshLands | CoastalBiomeKind.Plains;
            }

            return CoastalBiomeKind.Meadows | CoastalBiomeKind.BlackForest | CoastalBiomeKind.Plains;
        }

        /// <summary>
        /// Scores a Coastal Harbor candidate in Flood's NW quadrant.
        /// Returns float.NegativeInfinity if center or any of the 4 build-bay centers (±22, ±22)
        /// fail the deep-water clearance check (&lt; HarborBayWaterMaxHeight = 25.2m, >= 4.8m water depth).
        /// </summary>
        public static float EvaluateCoastalHarborCandidate(
            float centerHeight,
            IReadOnlyList<float> bayHeights,
            IReadOnlyList<float> sectorMaxHeights,
            IReadOnlyList<CoastalBiomeKind> sectorBiomes,
            string basinName,
            out bool isPrimaryCove,
            out int landSectorCount,
            out int matchingBiomeSectors)
        {
            return EvaluateCoastalHarborCandidate(
                centerHeight,
                bayHeights,
                sectorMaxHeights,
                sectorBiomes,
                basinName,
                HarborBayWaterMaxHeight,
                out isPrimaryCove,
                out landSectorCount,
                out matchingBiomeSectors);
        }

        public static float EvaluateCoastalHarborCandidate(
            float centerHeight,
            IReadOnlyList<float> bayHeights,
            IReadOnlyList<float> sectorMaxHeights,
            IReadOnlyList<CoastalBiomeKind> sectorBiomes,
            string basinName,
            float maxBayWaterHeight,
            out bool isPrimaryCove,
            out int landSectorCount,
            out int matchingBiomeSectors)
        {
            isPrimaryCove = false;
            landSectorCount = 0;
            matchingBiomeSectors = 0;

            float waterCap = IsFinite(maxBayWaterHeight) ? maxBayWaterHeight : HarborBayWaterMaxHeight;

            if (!IsFinite(centerHeight) || centerHeight >= waterCap)
            {
                return float.NegativeInfinity;
            }

            if (bayHeights == null || bayHeights.Count < 4)
            {
                return float.NegativeInfinity;
            }

            float bayHeightSum = 0f;
            for (int i = 0; i < 4; i++)
            {
                float bh = bayHeights[i];
                if (!IsFinite(bh) || bh >= waterCap)
                {
                    return float.NegativeInfinity;
                }

                bayHeightSum += bh;
            }

            CoastalBiomeKind preferred = GetPreferredBiomesForBasin(basinName);
            int totalSectors = sectorMaxHeights != null ? sectorMaxHeights.Count : 0;
            float scenicHillBonus = 0f;

            for (int i = 0; i < totalSectors; i++)
            {
                float h = sectorMaxHeights[i];
                if (!IsFinite(h) || h < HarborShorelineMinHeight)
                {
                    continue;
                }

                landSectorCount++;
                if (h >= 34.0f)
                {
                    scenicHillBonus += Math.Min(45f, (h - 31.5f) * 4.5f);
                }

                if (sectorBiomes != null && i < sectorBiomes.Count)
                {
                    CoastalBiomeKind b = sectorBiomes[i];
                    if (b != CoastalBiomeKind.None && (preferred & b) != 0)
                    {
                        matchingBiomeSectors++;
                    }
                }
            }

            // Ideal sheltered harbor depth: bays ~3m..12m below sea level (height ~18..27m)
            float avgBayHeight = bayHeightSum * 0.25f;
            float depthBelowSea = FloodConstants.SeaLevelY - avgBayHeight;
            float depthScore = depthBelowSea >= 2.0f && depthBelowSea <= 14.0f
                ? 60f - Math.Abs(depthBelowSea - 6.0f) * 4f
                : Math.Max(0f, 30f - Math.Abs(depthBelowSea - 6.0f) * 2f);

            if (landSectorCount >= HarborMinShorelineSectors)
            {
                isPrimaryCove = true;
                // Sweet-spot cove enclosure: 3..6 land sectors out of 8..12 gives scenic shoreline + open ocean vista
                int cappedEnclosure = Math.Min(landSectorCount, 6);
                float enclosureScore = 1000f + (cappedEnclosure * 120f) - Math.Max(0, landSectorCount - 6) * 25f;
                float biomeScore = matchingBiomeSectors * 260f;
                return enclosureScore + biomeScore + Math.Min(220f, scenicHillBonus) + depthScore;
            }

            // Smooth fallback when no 3-sector cove exists in a seed: still prefer partial coast over featureless sea
            return (landSectorCount * 220f) + (matchingBiomeSectors * 140f) + depthScore;
        }

        /// <summary>
        /// Scores an OpenWorldCoast candidate within 0..160m of the host player's beach or dock.
        /// Prefers the closest valid deep-water pocket where all 4 build bays clear &lt; 25.2m while staying hugged to land.
        /// </summary>
        public static float EvaluateOpenWorldCoastCandidate(
            float distToAnchorMeters,
            float centerHeight,
            IReadOnlyList<float> bayHeights,
            IReadOnlyList<float> sectorMaxHeights,
            out int landSectorCount)
        {
            return EvaluateOpenWorldCoastCandidate(
                distToAnchorMeters,
                centerHeight,
                bayHeights,
                sectorMaxHeights,
                HarborBayWaterMaxHeight,
                out landSectorCount);
        }

        public static float EvaluateOpenWorldCoastCandidate(
            float distToAnchorMeters,
            float centerHeight,
            IReadOnlyList<float> bayHeights,
            IReadOnlyList<float> sectorMaxHeights,
            float maxBayWaterHeight,
            out int landSectorCount)
        {
            landSectorCount = 0;
            float waterCap = IsFinite(maxBayWaterHeight) ? maxBayWaterHeight : HarborBayWaterMaxHeight;

            if (!IsFinite(distToAnchorMeters) || distToAnchorMeters < 0f || distToAnchorMeters > OpenWorldCoastMaxRadius + 0.01f)
            {
                return float.NegativeInfinity;
            }

            if (!IsFinite(centerHeight) || centerHeight >= waterCap || bayHeights == null || bayHeights.Count < 4)
            {
                return float.NegativeInfinity;
            }

            for (int i = 0; i < 4; i++)
            {
                float bh = bayHeights[i];
                if (!IsFinite(bh) || bh >= waterCap)
                {
                    return float.NegativeInfinity;
                }
            }

            if (sectorMaxHeights != null)
            {
                for (int i = 0; i < sectorMaxHeights.Count; i++)
                {
                    float h = sectorMaxHeights[i];
                    if (IsFinite(h) && h >= HarborShorelineMinHeight)
                    {
                        landSectorCount++;
                    }
                }
            }

            float proximityScore = (OpenWorldCoastMaxRadius - distToAnchorMeters) * 4.0f;
            float coastHugScore = Math.Min(landSectorCount, 6) * 65f;
            return proximityScore + coastHugScore;
        }

        /// <summary>
        /// Scores a scenic coastal fjord / archipelago sound candidate for DrakkarWars &amp; RagnarokArmada.
        /// Requires a 125m-radius navigable deep center (&lt; 15m) so Drakkar &amp; Karve never run aground,
        /// and rewards dramatic islands/cliffs (&gt;= 33m) visible across &gt;= 3 azimuth sectors in the 160m-320m ring.
        /// </summary>
        public static float EvaluateScenicFjordCandidate(
            float maxInnerNavigableHeight,
            IReadOnlyList<float> outerSectorMaxHeights,
            IReadOnlyList<CoastalBiomeKind> outerSectorBiomes,
            out bool isScenicFjord,
            out int outerLandSectorCount)
        {
            isScenicFjord = false;
            outerLandSectorCount = 0;

            if (!IsFinite(maxInnerNavigableHeight) || maxInnerNavigableHeight >= ScenicFjordInnerMaxHeight)
            {
                return float.NegativeInfinity;
            }

            int totalSectors = outerSectorMaxHeights != null ? outerSectorMaxHeights.Count : 0;
            float cliffBonus = 0f;
            int scenicBiomeCount = 0;

            for (int i = 0; i < totalSectors; i++)
            {
                float h = outerSectorMaxHeights[i];
                if (!IsFinite(h) || h < ScenicFjordLandMinHeight)
                {
                    continue;
                }

                outerLandSectorCount++;
                cliffBonus += Math.Min(60f, (h - ScenicFjordLandMinHeight) * 2.5f);

                if (outerSectorBiomes != null && i < outerSectorBiomes.Count)
                {
                    CoastalBiomeKind b = outerSectorBiomes[i];
                    if ((b & (CoastalBiomeKind.Meadows | CoastalBiomeKind.BlackForest | CoastalBiomeKind.Mountain | CoastalBiomeKind.Plains | CoastalBiomeKind.DeepNorth)) != 0)
                    {
                        scenicBiomeCount++;
                    }
                }
            }

            if (outerLandSectorCount < ScenicFjordMinLandSectors)
            {
                return float.NegativeInfinity;
            }

            isScenicFjord = true;
            // Peak score around 5-8 surrounding island/fjord sectors so cliffs frame the horizon without closing off sailing
            int idealCount = Math.Min(outerLandSectorCount, 8);
            float sectorScore = 1000f + (idealCount * 140f) - Math.Max(0, outerLandSectorCount - 9) * 35f;
            float depthClearanceBonus = Math.Max(0f, (ScenicFjordInnerMaxHeight - maxInnerNavigableHeight) * 5f);
            return sectorScore + Math.Min(280f, cliffBonus) + (scenicBiomeCount * 40f) + depthClearanceBonus;
        }

        /// <summary>
        /// Computes the smooth vertical offset (0.0m -&gt; -1.55m) for coastal slipway raft launch
        /// over 2.2s so rafts built at Y = 32.2m settle smoothly onto real Y = 30.0m ocean waves at Y = 30.65m.
        /// </summary>
        public static float EvaluateSlipwayLaunchOffset(float elapsedSec, float durationSec = CoastalSlipwayLaunchDurationSec)
        {
            if (durationSec <= 0.0001f)
            {
                return -CoastalSlipwayLaunchDropMeters;
            }

            float u = elapsedSec / durationSec;
            if (u <= 0f || float.IsNaN(u))
            {
                return 0f;
            }

            if (u >= 1f)
            {
                return -CoastalSlipwayLaunchDropMeters;
            }

            float smooth = u * u * (3f - (2f * u));
            return -CoastalSlipwayLaunchDropMeters * smooth;
        }

        public static float EvaluateSlipwayLaunchY(
            float initialWorldY,
            float elapsedSec,
            float durationSec = CoastalSlipwayLaunchDurationSec)
        {
            return initialWorldY + EvaluateSlipwayLaunchOffset(elapsedSec, durationSec);
        }

        public static bool IsValidBasinOrigin(float x, float y, float z)
        {
            return IsFinite(x) &&
                   IsFinite(y) &&
                   IsFinite(z) &&
                   Math.Abs(x) <= MaxValidWorldCoordAbs &&
                   Math.Abs(z) <= MaxValidWorldCoordAbs &&
                   y >= MinValidOriginY &&
                   y <= MaxValidOriginY;
        }

        /// <summary>
        /// Returns true when none of the 9 zones in the 3x3 grid around
        /// (<paramref name="centerZoneX"/>, <paramref name="centerZoneZ"/>) contain a
        /// protected Valheim location.
        /// </summary>
        public static bool IsZoneGridClearOfLocations(
            int centerZoneX,
            int centerZoneZ,
            Func<int, int, bool> zoneHasLocation)
        {
            if (zoneHasLocation == null)
            {
                return true;
            }

            for (int dx = -1; dx <= 1; dx++)
            {
                for (int dz = -1; dz <= 1; dz++)
                {
                    if (zoneHasLocation(centerZoneX + dx, centerZoneZ + dz))
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        /// <summary>
        /// Returns true if world position (<paramref name="worldX"/>, <paramref name="worldZ"/>)
        /// falls strictly inside any of the 4 (±22, ±22) 10m x 10m dry-dock build bays
        /// centered around (<paramref name="basinOriginX"/>, <paramref name="basinOriginZ"/>).
        /// </summary>
        public static bool IsInsideAnyBuildBayClutterBounds(
            float basinOriginX,
            float basinOriginZ,
            float worldX,
            float worldZ)
        {
            if (!IsFinite(basinOriginX) || !IsFinite(basinOriginZ) ||
                !IsFinite(worldX) || !IsFinite(worldZ))
            {
                return false;
            }

            float relX = Math.Abs(worldX - basinOriginX);
            float relZ = Math.Abs(worldZ - basinOriginZ);
            return Math.Abs(relX - BuildBayCenterOffsetXZ) <= BuildBayClutterHalfExtentMeters &&
                   Math.Abs(relZ - BuildBayCenterOffsetXZ) <= BuildBayClutterHalfExtentMeters;
        }

        /// <summary>
        /// Backward-compatible binary decoder for trailing (float originX, float originY, float originZ)
        /// appended to VF_WaterState and VF_MatchState, mirroring pkg.GetPos() + 12 &lt;= pkg.Size().
        /// </summary>
        public static bool TryDecodeTrailingBasinOrigin(
            byte[] packetBytes,
            int basePayloadByteOffset,
            out float originX,
            out float originY,
            out float originZ)
        {
            originX = 0f;
            originY = 0f;
            originZ = 0f;

            if (packetBytes == null || basePayloadByteOffset < 0 || basePayloadByteOffset + 12 > packetBytes.Length)
            {
                return false;
            }

            float x = BitConverter.ToSingle(packetBytes, basePayloadByteOffset);
            float y = BitConverter.ToSingle(packetBytes, basePayloadByteOffset + 4);
            float z = BitConverter.ToSingle(packetBytes, basePayloadByteOffset + 8);
            if (!IsValidBasinOrigin(x, y, z))
            {
                return false;
            }

            originX = x;
            originY = y;
            originZ = z;
            return true;
        }

        /// <summary>
        /// Scans 24 azimuths at 48m, 62m, and 78m around a CoastalOcean / OpenWorldCoast harbor center,
        /// selecting the best dry-land coastal bluff (31.4m &lt;= groundY &lt;= 44.0m) facing back toward
        /// the water basin. Returns false when only deep ocean or cliffs &gt; 44m surround the harbor.
        /// </summary>
        public static bool TrySelectShorelineOverlookPoint(
            float basinOriginX,
            float basinOriginZ,
            Func<float, float, float> sampleHeight,
            out float overlookX,
            out float overlookY,
            out float overlookZ,
            out float lookYawDeg)
        {
            overlookX = 0f;
            overlookY = 0f;
            overlookZ = 0f;
            lookYawDeg = 0f;

            if (sampleHeight == null || !IsFinite(basinOriginX) || !IsFinite(basinOriginZ))
            {
                return false;
            }

            float bestScore = float.NegativeInfinity;
            float bestX = 0f;
            float bestY = 0f;
            float bestZ = 0f;
            double angleStep = (Math.PI * 2.0) / ShorelineOverlookAzimuthCount;

            for (int rIdx = 0; rIdx < ShorelineOverlookRadii.Length; rIdx++)
            {
                float radius = ShorelineOverlookRadii[rIdx];
                float proximityScore = (90f - radius) * 2.5f;

                for (int a = 0; a < ShorelineOverlookAzimuthCount; a++)
                {
                    double angle = a * angleStep;
                    float px = basinOriginX + ((float)Math.Cos(angle) * radius);
                    float pz = basinOriginZ + ((float)Math.Sin(angle) * radius);
                    float groundY = sampleHeight(px, pz);

                    if (!IsFinite(groundY) ||
                        groundY < ShorelineOverlookMinGroundY ||
                        groundY > ShorelineOverlookMaxGroundY)
                    {
                        continue;
                    }

                    float elevationScore = 100f - (Math.Abs(groundY - ShorelineOverlookIdealGroundY) * 6.0f);
                    float score = proximityScore + elevationScore;
                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestX = px;
                        bestY = groundY;
                        bestZ = pz;
                    }
                }
            }

            if (float.IsNegativeInfinity(bestScore))
            {
                return false;
            }

            overlookX = bestX;
            overlookY = bestY;
            overlookZ = bestZ;

            float toBasinX = basinOriginX - bestX;
            float toBasinZ = basinOriginZ - bestZ;
            float yaw = (float)(Math.Atan2(toBasinX, toBasinZ) * (180.0 / Math.PI));
            if (yaw < 0f)
            {
                yaw += 360f;
            }

            lookYawDeg = yaw;
            return true;
        }

        /// <summary>
        /// Formats a crisp 1-line live biome, elevation, and nearest harbor coast readiness readout
        /// for the [F7] Host Control Panel (Section 2).
        /// </summary>
        public static string FormatLiveCoastReadinessLine(
            string biomeName,
            float elevationY,
            bool hasNearbyCoast,
            float nearestCoastDistMeters,
            string placementMode)
        {
            string safeBiome = string.IsNullOrWhiteSpace(biomeName) ? "Unknown" : biomeName.Trim();
            float safeElev = IsFinite(elevationY) ? elevationY : 0f;
            string safePlacement = string.IsNullOrWhiteSpace(placementMode) ? "CoastalOcean" : placementMode.Trim();

            string coastStatus;
            if (hasNearbyCoast)
            {
                float safeDist = IsFinite(nearestCoastDistMeters) && nearestCoastDistMeters > 0f
                    ? nearestCoastDistMeters
                    : 0f;
                coastStatus = string.Format(
                    CultureInfo.InvariantCulture,
                    "Nearest Coast: {0:F0}m (Play Here Ready)",
                    safeDist);
            }
            else
            {
                coastStatus = "Inland (>160m — Play Here uses NW Harbor)";
            }

            return string.Format(
                CultureInfo.InvariantCulture,
                "Live Shore: {0} (Y={1:F1}m) | {2} | Placement: {3}",
                safeBiome,
                safeElev,
                coastStatus,
                safePlacement);
        }

        /// <summary>
        /// Ensures a coastal boat/raft spawn coordinate sits in deep offshore bay water
        /// (<c>terrainHeight &lt;= SeaLevelY - minWaterDepthMeters</c>, default &gt;= 3.0m depth)
        /// across both its center and a 6.0m vessel hull clearance ring, sliding smoothly toward
        /// deeper offshore bay water whenever a candidate bay overlaps shallow beach sand.
        /// </summary>
        public static bool ResolveDeepOffshorePosition(
            float candidateX,
            float candidateZ,
            float harborCenterX,
            float harborCenterZ,
            Func<float, float, float> sampleTerrainHeight,
            float minWaterDepthMeters,
            out float resolvedX,
            out float resolvedZ)
        {
            resolvedX = candidateX;
            resolvedZ = candidateZ;

            if (sampleTerrainHeight == null ||
                !IsFinite(candidateX) || !IsFinite(candidateZ) ||
                !IsFinite(harborCenterX) || !IsFinite(harborCenterZ))
            {
                return false;
            }

            float safeMinDepth = IsFinite(minWaterDepthMeters) && minWaterDepthMeters > 0.25f
                ? minWaterDepthMeters
                : MinRivalBoatWaterDepthMeters;
            float maxAllowedTerrainY = FloodConstants.SeaLevelY - safeMinDepth; // 27.0m for 3.0m depth

            float initialWorstY = SampleHullFootprintMaxTerrainY(candidateX, candidateZ, sampleTerrainHeight);
            if (initialWorstY <= maxAllowedTerrainY)
            {
                return false;
            }

            float bestDeepX = candidateX;
            float bestDeepZ = candidateZ;
            float bestDeepDistSq = float.PositiveInfinity;
            bool foundDeep = false;

            float deepestFallbackX = candidateX;
            float deepestFallbackZ = candidateZ;
            float deepestFallbackWorstY = initialWorstY;

            // 1. Sample along the vector from the shallow bay inward toward the verified deep harbor center.
            float toCenterX = harborCenterX - candidateX;
            float toCenterZ = harborCenterZ - candidateZ;
            for (int step = 1; step <= 8; step++)
            {
                float t = step * 0.125f;
                float px = candidateX + (toCenterX * t);
                float pz = candidateZ + (toCenterZ * t);
                float worstY = SampleHullFootprintMaxTerrainY(px, pz, sampleTerrainHeight);
                float distSq = ((px - candidateX) * (px - candidateX)) + ((pz - candidateZ) * (pz - candidateZ));

                if (worstY < deepestFallbackWorstY)
                {
                    deepestFallbackWorstY = worstY;
                    deepestFallbackX = px;
                    deepestFallbackZ = pz;
                }

                if (worstY <= maxAllowedTerrainY && distSq < bestDeepDistSq)
                {
                    foundDeep = true;
                    bestDeepDistSq = distSq;
                    bestDeepX = px;
                    bestDeepZ = pz;
                }
            }

            // 2. Also scan concentric 8-direction offshore rings (6m, 12m, 18m, 24m) around the bay.
            const int dirCount = 8;
            float[] radii = { 6f, 12f, 18f, 24f };
            for (int rIdx = 0; rIdx < radii.Length; rIdx++)
            {
                float radius = radii[rIdx];
                for (int d = 0; d < dirCount; d++)
                {
                    double angle = (d * Math.PI * 2.0) / dirCount;
                    float px = candidateX + ((float)Math.Cos(angle) * radius);
                    float pz = candidateZ + ((float)Math.Sin(angle) * radius);
                    float worstY = SampleHullFootprintMaxTerrainY(px, pz, sampleTerrainHeight);
                    float distSq = radius * radius;

                    if (worstY < deepestFallbackWorstY)
                    {
                        deepestFallbackWorstY = worstY;
                        deepestFallbackX = px;
                        deepestFallbackZ = pz;
                    }

                    if (worstY <= maxAllowedTerrainY && distSq < bestDeepDistSq)
                    {
                        foundDeep = true;
                        bestDeepDistSq = distSq;
                        bestDeepX = px;
                        bestDeepZ = pz;
                    }
                }
            }

            if (foundDeep)
            {
                resolvedX = bestDeepX;
                resolvedZ = bestDeepZ;
                return true;
            }

            if (deepestFallbackWorstY < initialWorstY)
            {
                resolvedX = deepestFallbackX;
                resolvedZ = deepestFallbackZ;
                return true;
            }

            return false;
        }

        private static float SampleHullFootprintMaxTerrainY(
            float x,
            float z,
            Func<float, float, float> sampleTerrainHeight)
        {
            float worst = SafeTerrainSample(sampleTerrainHeight, x, z);
            const float r = DeepBayHullCheckRadiusMeters;
            float n = SafeTerrainSample(sampleTerrainHeight, x, z + r);
            if (n > worst) worst = n;
            float s = SafeTerrainSample(sampleTerrainHeight, x, z - r);
            if (s > worst) worst = s;
            float e = SafeTerrainSample(sampleTerrainHeight, x + r, z);
            if (e > worst) worst = e;
            float w = SafeTerrainSample(sampleTerrainHeight, x - r, z);
            if (w > worst) worst = w;
            return worst;
        }

        private static float SafeTerrainSample(Func<float, float, float> sampleTerrainHeight, float x, float z)
        {
            float h = sampleTerrainHeight(x, z);
            return IsFinite(h) ? h : FloodConstants.SeaLevelY;
        }

        private static bool IsFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }
    }

    /// <summary>
    /// Pure-C# Shipwright pricing, request parsing, and custom Hammer raft anchor offset helpers
    /// shared between DrakkarShipEngine, FloodStateMachine, FloodShopModal, FloodBotController,
    /// and net8.0 xUnit tests.
    /// </summary>
    public static class FloodShipwrightMath
    {
        // Raised +0.34m from 0.35f -> 0.69f so custom wood_floor planks sit cleanly above
        // the underlying vanilla Raft log pontoons with zero Z-fighting.
        public const float CustomRaftBaseLiftY = 0.69f;

        public const string HullPrefix = "shipwright_hull:";
        public const string MountPrefix = "shipwright_mount:";

        public static bool TryGetShipwrightHullDisplayName(FloodShipClass shipClass, out string displayName)
        {
            switch (shipClass)
            {
                case FloodShipClass.Karve:
                    displayName = "Karve";
                    return true;
                case FloodShipClass.Longship:
                    displayName = "War Longship";
                    return true;
                case FloodShipClass.Drakkar:
                    displayName = "Ashlands Drakkar";
                    return true;
                default:
                    displayName = string.Empty;
                    return false;
            }
        }

        public static int GetShipwrightHullCost(FloodShipClass shipClass)
        {
            switch (shipClass)
            {
                case FloodShipClass.Karve:
                    return 180;
                case FloodShipClass.Longship:
                    return 340;
                case FloodShipClass.Drakkar:
                    return 520;
                case FloodShipClass.Raft:
                default:
                    return 0;
            }
        }

        public static int GetShipwrightMountCost(string mountId)
        {
            string normalized = NormalizeMountId(mountId);
            switch (normalized)
            {
                case "bulwark":
                    return 120;
                case "turret":
                    return 220;
                case "ward":
                    return 240;
                case "catapult":
                    return 280;
                default:
                    return 0;
            }
        }

        public static string NormalizeMountId(string rawMountId)
        {
            if (string.IsNullOrWhiteSpace(rawMountId))
            {
                return string.Empty;
            }

            string clean = rawMountId.Trim();
            if (clean.StartsWith(MountPrefix, StringComparison.OrdinalIgnoreCase))
            {
                clean = clean.Substring(MountPrefix.Length).Trim();
            }

            return clean.ToLowerInvariant();
        }

        public static bool TryParseShipwrightRequest(
            string rawTemplateId,
            out bool isHullUpgrade,
            out FloodShipClass hullClass,
            out string mountId)
        {
            isHullUpgrade = false;
            hullClass = FloodShipClass.Raft;
            mountId = string.Empty;

            if (string.IsNullOrWhiteSpace(rawTemplateId))
            {
                return false;
            }

            string trimmed = rawTemplateId.Trim();
            if (trimmed.StartsWith(HullPrefix, StringComparison.OrdinalIgnoreCase))
            {
                string key = trimmed.Substring(HullPrefix.Length).Trim().ToLowerInvariant();
                switch (key)
                {
                    case "raft":
                        isHullUpgrade = true;
                        hullClass = FloodShipClass.Raft;
                        return true;
                    case "karve":
                        isHullUpgrade = true;
                        hullClass = FloodShipClass.Karve;
                        return true;
                    case "longship":
                        isHullUpgrade = true;
                        hullClass = FloodShipClass.Longship;
                        return true;
                    case "drakkar":
                        isHullUpgrade = true;
                        hullClass = FloodShipClass.Drakkar;
                        return true;
                    default:
                        return false;
                }
            }

            if (trimmed.StartsWith(MountPrefix, StringComparison.OrdinalIgnoreCase))
            {
                string key = trimmed.Substring(MountPrefix.Length).Trim().ToLowerInvariant();
                if (GetShipwrightMountCost(key) > 0)
                {
                    isHullUpgrade = false;
                    mountId = key;
                    return true;
                }
            }

            return false;
        }

        public static void ComputeCustomRaftLocalAnchorOffset(
            float pieceX,
            float pieceY,
            float pieceZ,
            float centroidX,
            float centroidZ,
            float minPieceY,
            out float localX,
            out float localY,
            out float localZ)
        {
            localX = pieceX - centroidX;
            localY = (pieceY - minPieceY) + CustomRaftBaseLiftY;
            localZ = pieceZ - centroidZ;
        }

        /// <summary>
        /// Computes the effective gold cost to commission a Shipwright hull after applying
        /// 100% trade-in salvage credit for a team's surviving custom raft pieces.
        /// Clamps to 0 when surviving trade-in value meets or exceeds the hull price.
        /// </summary>
        public static int ComputeEffectiveHullUpgradeCost(FloodShipClass shipClass, int survivingRaftTradeInGold)
        {
            int baseCost = GetShipwrightHullCost(shipClass);
            if (baseCost <= 0)
            {
                return 0;
            }

            int safeTradeIn = survivingRaftTradeInGold > 0 ? survivingRaftTradeInGold : 0;
            int effective = baseCost - safeTradeIn;
            return effective > 0 ? effective : 0;
        }

        /// <summary>
        /// Sums the 100% gold trade-in value of all surviving custom raft pieces (<c>CurrentHp &gt; 0</c>).
        /// </summary>
        public static int ComputeTeamRaftTradeInGold(IReadOnlyList<RaftNode> teamNodes)
        {
            if (teamNodes == null || teamNodes.Count == 0)
            {
                return 0;
            }

            int total = 0;
            for (int i = 0; i < teamNodes.Count; i++)
            {
                RaftNode node = teamNodes[i];
                if (node == null || node.CurrentHp <= 0f)
                {
                    continue;
                }

                if (FloodCatalog.TryGetRaftPiece(node.PrefabName, out RaftPieceSpec spec) && spec != null && spec.CostGold > 0)
                {
                    total += spec.CostGold;
                }
            }

            return total;
        }

        private static readonly float[] LongshipShieldZ = { -4.00f, -2.48f, -0.96f, 0.56f, 2.08f, 3.60f };
        private static readonly float[] LongshipShieldXMag = { 1.72f, 2.06f, 2.20f, 2.20f, 2.06f, 1.74f };
        private static readonly float[] KarveShieldZ = { -1.95f, -0.65f, 0.65f, 1.95f };
        private static readonly float[] KarveShieldXMag = { 1.36f, 1.60f, 1.60f, 1.36f };

        /// <summary>
        /// Returns canonical exterior gunwale shield placement coordinates for <see cref="FloodShipClass.Longship"/>
        /// (12 shields: 6 starboard + 6 port tracing the outer sheer strake at <c>localY = 1.32m</c> with
        /// <c>|localX| in [1.72m, 2.20m]</c>) and <see cref="FloodShipClass.Karve"/> (8 shields: 4 starboard + 4 port).
        /// </summary>
        public static ExteriorGunwaleShieldPlacement[] GetExteriorGunwaleShieldPlacements(FloodShipClass shipClass)
        {
            if (shipClass == FloodShipClass.Longship)
            {
                return BuildSymmetricGunwaleShieldPlacements(LongshipShieldZ, LongshipShieldXMag, 1.32f);
            }

            if (shipClass == FloodShipClass.Karve)
            {
                return BuildSymmetricGunwaleShieldPlacements(KarveShieldZ, KarveShieldXMag, 1.04f);
            }

            return Array.Empty<ExteriorGunwaleShieldPlacement>();
        }

        private static ExteriorGunwaleShieldPlacement[] BuildSymmetricGunwaleShieldPlacements(
            float[] zPositions,
            float[] xMagnitudes,
            float localY)
        {
            int perSide = Math.Min(zPositions.Length, xMagnitudes.Length);
            var result = new ExteriorGunwaleShieldPlacement[perSide * 2];
            int idx = 0;

            for (int side = 0; side < 2; side++)
            {
                bool starboard = side == 0;
                float sign = starboard ? 1f : -1f;
                for (int i = 0; i < perSide; i++)
                {
                    float rollDeg = (((i + side) % 4) * 90f);
                    result[idx++] = new ExteriorGunwaleShieldPlacement(
                        xMagnitudes[i] * sign,
                        localY,
                        zPositions[i],
                        starboard,
                        rollDeg);
                }
            }

            return result;
        }

        /// <summary>
        /// Returns true ONLY for overlapping flat starter deck planks (<c>localY &lt;= 0.48f</c> floor prefabs
        /// like <c>wood_floor</c>) so wooden foundation corners never poke through the barge hull planks while
        /// elevated/structural player-built walls, stairs, railings, chests, bunkers, and turrets remain 100% visible.
        /// </summary>
        public static bool ShouldHideOverlappingStarterDeckPlank(string prefabName, float localY)
        {
            if (localY > 0.48f || string.IsNullOrWhiteSpace(prefabName))
            {
                return false;
            }

            string clean = FloodCatalog.CleanPrefabName(prefabName);
            if (string.IsNullOrEmpty(clean))
            {
                return false;
            }

            return string.Equals(clean, "wood_floor", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(clean, "wood_floor_1x1", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(clean, "raft_floor", StringComparison.OrdinalIgnoreCase);
        }

        public const float SailUnfurledScaleY = 1.0f;
        public const float SailDemastedReefedScaleY = 0.42f;
        public const float SailIdleBillowAmplitude = 0.020f;
        public const float SailSailingBillowAmplitude = 0.18f;
        public const float SailDemastedBillowAmplitude = 0.006f;
        public const float SailMaxYardarmTrimDeg = 22.0f;

        public const float BallistaRecoilKickbackMeters = 0.24f;
        public const float BallistaRecoilKickbackSec = 0.05f;
        public const float BallistaRecoilHoldSec = 0.08f;
        public const float BallistaRecoilReturnSec = 0.42f;
        public const float BallistaRecoilTotalDurationSec = 0.55f;
        public const float BallistaRecoilMuzzlePitchKickDeg = 6.5f;
        public const float BallistaRecoilBowLimbScaleX = 0.90f;

        /// <summary>
        /// Computes vertical sail scale for <c>ValheimFlood_VikingSquareSail</c>.
        /// Anchored/stopped vessels keep full tall <c>1.0f</c> unfurled height with gentle idle
        /// breeze billow; the sail ONLY reefs down to <c>0.42f</c> when <paramref name="mastStagesRemaining"/> == 0.
        /// </summary>
        public static float ComputeSailTargetScaleY(bool isShipStopped, int mastStagesRemaining)
        {
            _ = isShipStopped;
            return mastStagesRemaining <= 0 ? SailDemastedReefedScaleY : SailUnfurledScaleY;
        }

        /// <summary>
        /// Computes gentle idle breeze vs full sailing Z-billow amplitude for <c>ValheimFlood_VikingSquareSail</c>.
        /// </summary>
        public static float ComputeSailBillowAmplitude(bool isShipStopped, int mastStagesRemaining)
        {
            if (mastStagesRemaining <= 0)
            {
                return SailDemastedBillowAmplitude;
            }

            return isShipStopped ? SailIdleBillowAmplitude : SailSailingBillowAmplitude;
        }

        /// <summary>
        /// Computes dynamic yardarm wind-and-tack trim yaw (±18°–22° under full sail, relaxed near square when stopped)
        /// for <c>ValheimFlood_VikingSquareSail</c>.
        /// </summary>
        public static float ComputeSailYardarmTrimDeg(
            bool isShipStopped,
            bool isFullSpeed,
            int mastStagesRemaining,
            float windSignedDeg,
            float rudderValue)
        {
            if (mastStagesRemaining <= 0)
            {
                return 0f;
            }

            float windTrim = windSignedDeg * 0.58f;
            if (windTrim < -SailMaxYardarmTrimDeg) windTrim = -SailMaxYardarmTrimDeg;
            else if (windTrim > SailMaxYardarmTrimDeg) windTrim = SailMaxYardarmTrimDeg;

            if (isShipStopped)
            {
                return windTrim * 0.22f;
            }

            float speedScale = isFullSpeed ? 1.0f : 0.68f;
            float clampedRudder = rudderValue < -1f ? -1f : (rudderValue > 1f ? 1f : rudderValue);
            float rudderMag = Math.Abs(clampedRudder);

            float straightTrim = windTrim * speedScale;
            if (Math.Abs(straightTrim) < 12.0f * speedScale)
            {
                float tackSign = windTrim < -0.5f ? -1f : 1f;
                straightTrim = tackSign * (14.0f * speedScale);
            }

            if (rudderMag > 0.10f)
            {
                float blend = (rudderMag - 0.10f) / 0.45f;
                if (blend > 1f) blend = 1f;

                float windBias = windTrim * 0.14f;
                if (windBias < -2.0f) windBias = -2.0f;
                else if (windBias > 2.0f) windBias = 2.0f;

                float helmTrim = (clampedRudder * 20.5f * speedScale) + windBias;
                float blended = straightTrim + ((helmTrim - straightTrim) * blend);
                if (blended < -SailMaxYardarmTrimDeg) return -SailMaxYardarmTrimDeg;
                if (blended > SailMaxYardarmTrimDeg) return SailMaxYardarmTrimDeg;
                return blended;
            }

            if (straightTrim < -SailMaxYardarmTrimDeg) return -SailMaxYardarmTrimDeg;
            if (straightTrim > SailMaxYardarmTrimDeg) return SailMaxYardarmTrimDeg;
            return straightTrim;
        }

        /// <summary>
        /// Computes the 3-phase deck ballista recoil profile:
        /// fast 0.05s kickback to -0.24m slide / +6.5° upward muzzle pitch / 0.90x bow-limb X-snap,
        /// 0.08s hold near peak, and smooth 0.42s return to rest (0.55s total).
        /// </summary>
        public static void ComputeBallistaRecoilProfile(
            float elapsedSec,
            out float recoilSlideMeters,
            out float muzzlePitchKickDeg,
            out float bowLimbScaleX)
        {
            if (elapsedSec <= 0f || elapsedSec >= BallistaRecoilTotalDurationSec)
            {
                recoilSlideMeters = 0f;
                muzzlePitchKickDeg = 0f;
                bowLimbScaleX = 1.0f;
                return;
            }

            float holdEnd = BallistaRecoilKickbackSec + BallistaRecoilHoldSec;
            float env;
            if (elapsedSec < BallistaRecoilKickbackSec)
            {
                float u = elapsedSec / BallistaRecoilKickbackSec;
                float inv = 1f - u;
                env = 1f - (inv * inv);
            }
            else if (elapsedSec <= holdEnd)
            {
                float u = (elapsedSec - BallistaRecoilKickbackSec) / BallistaRecoilHoldSec;
                env = 1.0f - (0.04f * u);
            }
            else
            {
                float u = (elapsedSec - holdEnd) / BallistaRecoilReturnSec;
                if (u < 0f) u = 0f;
                else if (u > 1f) u = 1f;
                float smooth = u * u * (3f - (2f * u));
                env = 0.96f * (1f - smooth);
            }

            recoilSlideMeters = BallistaRecoilKickbackMeters * env;
            muzzlePitchKickDeg = BallistaRecoilMuzzlePitchKickDeg * env;
            bowLimbScaleX = 1.0f + ((BallistaRecoilBowLimbScaleX - 1.0f) * env);
        }

        /// <summary>
        /// Ship-local displacement check for [P] Deck Plank Repair so standing still on a moving
        /// sailing ship never aborts the channel.
        /// </summary>
        public static bool IsLocalRepairWithinMoveLimit(
            float startLocalX,
            float startLocalY,
            float startLocalZ,
            float currentLocalX,
            float currentLocalY,
            float currentLocalZ,
            float maxMoveMeters = 2.0f)
        {
            float dx = currentLocalX - startLocalX;
            float dy = currentLocalY - startLocalY;
            float dz = currentLocalZ - startLocalZ;
            float limit = maxMoveMeters > 0.05f ? maxMoveMeters : 2.0f;
            return ((dx * dx) + (dy * dy) + (dz * dz)) <= (limit * limit);
        }
    }

    public readonly struct ExteriorGunwaleShieldPlacement
    {
        public float LocalX { get; }
        public float LocalY { get; }
        public float LocalZ { get; }
        public bool IsStarboard { get; }
        public float RollDeg { get; }

        public ExteriorGunwaleShieldPlacement(
            float localX,
            float localY,
            float localZ,
            bool isStarboard,
            float rollDeg)
        {
            LocalX = localX;
            LocalY = localY;
            LocalZ = localZ;
            IsStarboard = isStarboard;
            RollDeg = rollDeg;
        }
    }

    public sealed class RaftCarryoverPieceEntry
    {
        public string PrefabName { get; set; } = string.Empty;
        public float LocalOffsetX { get; set; }
        public float LocalOffsetY { get; set; }
        public float LocalOffsetZ { get; set; }
        public float RotX { get; set; }
        public float RotY { get; set; }
        public float RotZ { get; set; }
        public float RotW { get; set; } = 1f;
        public int CostGold { get; set; }
    }

    /// <summary>
    /// Pure-C# multi-round carryover snapshot storing a team's surviving custom raft pieces
    /// (local offsets relative to bay center + 100% salvage trade-in gold) and any commissioned
    /// Shipwright hull class (Karve / Longship / Drakkar) for automatic restoration on Round N+1.
    /// </summary>
    public sealed class RaftCarryoverSnapshot
    {
        public int TeamId { get; set; }
        public bool HasShipwrightHull { get; set; }
        public FloodShipClass SurvivingHullClass { get; set; } = FloodShipClass.Raft;
        public List<RaftCarryoverPieceEntry> SurvivingPieces { get; set; } = new List<RaftCarryoverPieceEntry>();
        public int SurvivingRaftTradeInGold { get; set; }

        public int ComputeTotalTradeInGold()
        {
            int sum = 0;
            if (SurvivingPieces != null)
            {
                for (int i = 0; i < SurvivingPieces.Count; i++)
                {
                    RaftCarryoverPieceEntry entry = SurvivingPieces[i];
                    if (entry != null && entry.CostGold > 0)
                    {
                        sum += entry.CostGold;
                    }
                }
            }

            return sum;
        }

        public static RaftCarryoverSnapshot Capture(
            int teamId,
            IReadOnlyList<RaftNode> survivingNodes,
            float anchorX,
            float anchorY,
            float anchorZ,
            bool hasShipwrightHull,
            FloodShipClass survivingHullClass)
        {
            var snapshot = new RaftCarryoverSnapshot
            {
                TeamId = teamId,
                HasShipwrightHull = hasShipwrightHull && survivingHullClass != FloodShipClass.Raft,
                SurvivingHullClass = hasShipwrightHull ? survivingHullClass : FloodShipClass.Raft
            };

            if (!snapshot.HasShipwrightHull && survivingNodes != null && survivingNodes.Count > 0)
            {
                int totalGold = 0;
                for (int i = 0; i < survivingNodes.Count; i++)
                {
                    RaftNode node = survivingNodes[i];
                    if (node == null || node.CurrentHp <= 0f || string.IsNullOrWhiteSpace(node.PrefabName))
                    {
                        continue;
                    }

                    int pieceCost = FloodCatalog.TryGetRaftPiece(node.PrefabName, out RaftPieceSpec spec) && spec != null
                        ? spec.CostGold
                        : 0;
                    totalGold += pieceCost;

                    snapshot.SurvivingPieces.Add(new RaftCarryoverPieceEntry
                    {
                        PrefabName = node.PrefabName,
                        LocalOffsetX = node.PosX - anchorX,
                        LocalOffsetY = Math.Max(0f, node.PosY - anchorY),
                        LocalOffsetZ = node.PosZ - anchorZ,
                        RotW = 1f,
                        CostGold = pieceCost
                    });
                }

                snapshot.SurvivingRaftTradeInGold = totalGold;
            }

            return snapshot;
        }
    }

    /// <summary>
    /// Pure-C# newcomer mode &amp; phase objective clarity formatter for the HUD overlay.
    /// Returns a crisp 1-line role, objective, and primary-key cue for every FloodGameMode &amp; FloodPhase.
    /// </summary>
    public static class FloodHudObjectiveHelper
    {
        public static float ComputeUtilityBarY(float viewportHeight) => viewportHeight - 92f;

        /// <summary>
        /// Pure-C# EnemyHud visibility rule: preserves PvE combat monster health bars (Serpent,
        /// BonemawSerpent, Draugr, Charred, Gjall, FallenValkyrie, Skeleton) in RagnarokArmada,
        /// Overtime, and active naval battles instead of hiding non-Player creatures.
        /// </summary>
        public static bool ShouldShowEnemyHudForCreature(FloodGameMode mode, bool isOvertime, string creatureName)
        {
            if (mode == FloodGameMode.RagnarokArmada || isOvertime)
            {
                return true;
            }

            if (string.IsNullOrWhiteSpace(creatureName))
            {
                return true;
            }

            return creatureName.IndexOf("Deer", StringComparison.OrdinalIgnoreCase) < 0 &&
                   creatureName.IndexOf("Boar", StringComparison.OrdinalIgnoreCase) < 0 &&
                   creatureName.IndexOf("Neck", StringComparison.OrdinalIgnoreCase) < 0 &&
                   creatureName.IndexOf("Seagull", StringComparison.OrdinalIgnoreCase) < 0 &&
                   creatureName.IndexOf("Crow", StringComparison.OrdinalIgnoreCase) < 0 &&
                   creatureName.IndexOf("Hare", StringComparison.OrdinalIgnoreCase) < 0 &&
                   creatureName.IndexOf("Hen", StringComparison.OrdinalIgnoreCase) < 0;
        }

        public static string FormatFloodBuoyancyStatus(
            int pieceCount,
            int netBuoyancyDeci,
            bool isAfloat,
            string shipwrightHullDisplayName)
        {
            if (pieceCount <= 0)
            {
                if (!string.IsNullOrWhiteSpace(shipwrightHullDisplayName))
                {
                    return $"{shipwrightHullDisplayName.Trim()} (Seaworthy)";
                }

                return "No Raft Yet";
            }

            int netRounded = (int)Math.Round(netBuoyancyDeci * 0.1, MidpointRounding.AwayFromZero);
            return isAfloat
                ? string.Format(CultureInfo.InvariantCulture, "Seaworthy ({0:+0;-0;0})", netRounded)
                : string.Format(CultureInfo.InvariantCulture, "Sinking ({0:+0;-0;0})", netRounded);
        }

        public static string FormatPhaseObjectiveCue(
            FloodGameMode mode,
            FloodPhase phase,
            string menuKeyLabel,
            string shopKeyLabel,
            string scoreboardKeyLabel,
            string utilityKeyLabel)
        {
            return FloodKeycapFormatter.ApplyDynamicKeycaps(
                FormatPhaseObjectiveCue(mode, phase),
                menuKeyLabel,
                shopKeyLabel,
                scoreboardKeyLabel,
                utilityKeyLabel);
        }

        public static string FormatPhaseObjectiveCue(FloodGameMode mode, FloodPhase phase)
        {
            switch (mode)
            {
                case FloodGameMode.RagnarokArmada:
                    switch (phase)
                    {
                        case FloodPhase.Lobby:
                            return "RAGNAROK ARMADA — Co-op 5-Wave Survival! Board the Flagship & gear up in [N] Haldor Shop!";
                        case FloodPhase.Build:
                            return "ARMADA PREP — Gear up in [N] Haldor Shop, load broadside Catapults, & ready [P] Plank Repair!";
                        case FloodPhase.FloodRise:
                            return "STORM FRONT — Enemy warbands incoming! Man broadside Catapults & watch the horizon!";
                        case FloodPhase.Fight:
                            return "RAGNAROK ARMADA — Co-op 5-Wave Survival! Man broadside Catapults, repair hull [P], & defend the Flagship!";
                        case FloodPhase.RoundEnd:
                            return "WAVE COMPLETE — Repair the Flagship with [P] & spend wave Gold in [N] Haldor Shop!";
                        case FloodPhase.MatchOver:
                            return "ARMADA COMPLETE — Check the Podium & [O] Scoreboard, or press [F7] for another voyage!";
                        default:
                            return "RAGNAROK ARMADA — Press [F7] Host Menu to launch a 5-Wave Co-op Flagship defense!";
                    }

                case FloodGameMode.DrakkarWars:
                    switch (phase)
                    {
                        case FloodPhase.Lobby:
                            return "DRAKKAR WARS — Board your team's warship & unlock boarding gear in [N] Haldor Shop!";
                        case FloodPhase.Build:
                            return "FLEET PREP — Gear up in [N] Haldor Shop, take the helm or Catapults, & ready [P] Plank Repair!";
                        case FloodPhase.FloodRise:
                            return "SET SAIL — Winds rising! Align your broadside & target enemy Mast, Rudder, or Powder Keg!";
                        case FloodPhase.Fight:
                            return "DRAKKAR WARS — Sink the rival warship! Fire Catapults, detonate their Powder Keg, & repair with [P]!";
                        case FloodPhase.RoundEnd:
                            return "ROUND OVER — Tallying naval damage! Press [O] Scoreboard & upgrade weapons in [N] Haldor Shop!";
                        case FloodPhase.MatchOver:
                            return "FLEET VICTORY — Review Match Superlatives & [O] Scoreboard, or press [F7] to sail again!";
                        default:
                            return "DRAKKAR WARS — Press [F7] Host Menu to launch a warship duel across scenic coastal fjords!";
                    }

                case FloodGameMode.TeamFlood:
                    switch (phase)
                    {
                        case FloodPhase.Lobby:
                            return "TEAM FLOOD — Co-op raft teams! Coordinate hull & walls, or open [N] for Starter Raft blueprints!";
                        case FloodPhase.Build:
                            return "TEAM BUILD — Hammer [Right-Click] 11 Raft Pieces • [Middle-Click] Refund Gold • [N] Shipwright";
                        case FloodPhase.FloodRise:
                            return "FLOODING — Board your team's raft before the harbor surges! Ready [P] Basalt Bomb!";
                        case FloodPhase.Fight:
                            return "TEAM NAVAL BATTLE — Smash rival rafts into the rising tide! Use [P] Basalt Bomb & grab Flotsam crates!";
                        case FloodPhase.RoundEnd:
                            return "ROUND OVER — Team Gold carries over! Press [O] Scoreboard & upgrade in [N] Haldor Shop!";
                        case FloodPhase.MatchOver:
                            return "MATCH COMPLETE — Review the Podium & [O] Scoreboard, or press [F7] for a rematch!";
                        default:
                            return "TEAM FLOOD — Press [F7] Host Menu to start a coastal team raft survival match!";
                    }

                case FloodGameMode.PracticeDockyard:
                    switch (phase)
                    {
                        case FloodPhase.Lobby:
                            return "PRACTICE DOCKYARD — Solo / Bot raft drill! Open [N] for 1-click Starter Rafts & test designs!";
                        case FloodPhase.Build:
                            return "PRACTICE BUILD — Hammer [Right-Click] 11 Raft Pieces • [Middle-Click] Refund • [N] Shipwright";
                        case FloodPhase.FloodRise:
                            return "PRACTICE FLOODING — Watch your Buoyancy Monitor! Board your raft & ready [P] Basalt Bomb!";
                        case FloodPhase.Fight:
                            return "PRACTICE BATTLE — Test your raft vs AI rival bots! Use [P] Basalt Bomb & open [N] to try weapons!";
                        case FloodPhase.RoundEnd:
                            return "PRACTICE ROUND OVER — Adjust bots or balance anytime in [F7] Host Menu!";
                        case FloodPhase.MatchOver:
                            return "PRACTICE COMPLETE — Press [F7] Host Menu to tune balance or start another drill!";
                        default:
                            return "PRACTICE DOCKYARD — Press [F7] Host Menu to launch a solo AI-bot raft practice drill!";
                    }

                default:
                    switch (phase)
                    {
                        case FloodPhase.Lobby:
                            return "CLASSIC FLOOD — Free-for-all raft survival! Press [N] for Haldor Shop & ready your Hammer!";
                        case FloodPhase.Build:
                            return "BUILD — Hammer [Right-Click] 11 Raft Pieces • [Middle-Click] Refund Gold • [N] Shipwright Shop";
                        case FloodPhase.FloodRise:
                            return "FLOODING — Get aboard your raft now! Keep Net Buoyancy green & ready [P] Basalt Bomb!";
                        case FloodPhase.Fight:
                            return "NAVAL BATTLE — Smash enemy rafts into the rising tide! Use [P] Basalt Bomb & grab Flotsam crates!";
                        case FloodPhase.RoundEnd:
                            return "ROUND OVER — Surviving Vikings earn bonus Gold! Press [O] Scoreboard & [N] Shop between rounds!";
                        case FloodPhase.MatchOver:
                            return "MATCH COMPLETE — Check the Podium & [O] Scoreboard, or press [F7] to start a new match!";
                        default:
                            return "CLASSIC FLOOD — Press [F7] Host Menu to start a coastal harbor raft survival match!";
                    }
            }
        }
    }

    public enum BotBuildActionKind
    {
        None = 0,
        RepairPlank = 1,
        BuildHull = 2,
        BuildDefense = 3
    }

    /// <summary>
    /// Pure-C# Grounded &amp; Naval Bot Navigation 3.0 helpers shared between
    /// <c>FloodBotController</c> and net8.0 xUnit tests (zero <c>UnityEngine</c> dependency,
    /// zero <c>Queue&lt;T&gt;</c>):
    /// 1) Dual-layer raft/dock/ship vertical snapping (<see cref="ComputeSmoothedVerticalSnap"/>)
    /// 2) 3-ray whisker obstacle avoidance (<see cref="ComputeWhiskerSteerDirection"/>)
    /// 3) Stuck-unwedge rotation (<see cref="ComputeUnwedgeHeading"/>)
    /// 4) Ocean water swim &amp; re-board recovery (<see cref="ComputeWaterRecoverySteer"/>)
    /// </summary>
    public static class FloodBotNavMath
    {
        public const float MaxStepUpMeters = 1.4f;
        public const float OverheadIgnoreAboveMeters = 1.8f;
        public const float DefaultVerticalTrackSpeed = 12.0f;

        public const float WhiskerForwardDistanceMeters = 1.5f;
        public const float WhiskerSideAngleDeg = 35.0f;

        public const float StuckProgressThresholdMeters = 0.35f;
        public const float StuckWindowSeconds = 1.1f;
        public const float UnwedgeMinTurnDeg = 80.0f;
        public const float UnwedgeMaxTurnDeg = 115.0f;

        public const float OceanSwimThresholdY = FloodConstants.SeaLevelY; // 30.0m
        public const float SwimSurfaceDepthOffsetMeters = 0.35f;

        /// <summary>
        /// Rotates an XZ horizontal direction vector clockwise around +Y by <paramref name="yawDeltaDeg"/>
        /// (matching Unity/Valheim yaw convention: +90 deg turns +Z toward +X).
        /// </summary>
        public static void RotateXZ(
            float x,
            float z,
            float yawDeltaDeg,
            out float outX,
            out float outZ)
        {
            if (!IsFinite(x) || !IsFinite(z) || !IsFinite(yawDeltaDeg))
            {
                outX = 0f;
                outZ = 1f;
                return;
            }

            double rad = yawDeltaDeg * (Math.PI / 180.0);
            float cos = (float)Math.Cos(rad);
            float sin = (float)Math.Sin(rad);
            outX = (x * cos) + (z * sin);
            outZ = (-x * sin) + (z * cos);
        }

        /// <summary>
        /// Dual-Layer Raft/Dock/Ship Snapping:
        /// Prefers downward collider hits (raft planks, coastal pier timbers, ship deck) while
        /// ignoring overhead masts/roofs (&gt; <paramref name="overheadIgnoreMeters"/>, default 1.8m)
        /// and enforcing step-up &lt;= <paramref name="maxStepUpMeters"/> (default 1.4m).
        /// Falls back to terrain / anchor height or water swim surface (<c>waterSurfaceY - 0.35f</c>)
        /// with smooth frame-rate-independent vertical tracking.
        /// </summary>
        public static float ComputeSmoothedVerticalSnap(
            float currentY,
            bool hasColliderSurface,
            float colliderSurfaceY,
            bool hasTerrainFallback,
            float terrainFallbackY,
            float waterSurfaceY,
            bool isSwimming,
            float dt,
            float maxStepUpMeters = MaxStepUpMeters,
            float overheadIgnoreMeters = OverheadIgnoreAboveMeters,
            float verticalTrackSpeed = DefaultVerticalTrackSpeed)
        {
            if (!IsFinite(currentY))
            {
                return IsFinite(waterSurfaceY) ? waterSurfaceY - SwimSurfaceDepthOffsetMeters : 0f;
            }

            float safeMaxStepUp = IsFinite(maxStepUpMeters) && maxStepUpMeters > 0f ? maxStepUpMeters : MaxStepUpMeters;
            float safeOverheadIgnore = IsFinite(overheadIgnoreMeters) && overheadIgnoreMeters > 0f
                ? overheadIgnoreMeters
                : OverheadIgnoreAboveMeters;
            float swimY = IsFinite(waterSurfaceY)
                ? waterSurfaceY - SwimSurfaceDepthOffsetMeters
                : OceanSwimThresholdY - SwimSurfaceDepthOffsetMeters;

            bool colliderUsable = hasColliderSurface &&
                                  IsFinite(colliderSurfaceY) &&
                                  colliderSurfaceY <= (currentY + safeOverheadIgnore) &&
                                  colliderSurfaceY <= (currentY + safeMaxStepUp);

            bool terrainUsable = hasTerrainFallback &&
                                 IsFinite(terrainFallbackY) &&
                                 terrainFallbackY <= (currentY + safeOverheadIgnore) &&
                                 terrainFallbackY <= (currentY + safeMaxStepUp);

            float targetY;
            if (colliderUsable)
            {
                targetY = isSwimming && colliderSurfaceY < swimY ? swimY : colliderSurfaceY;
            }
            else if (terrainUsable)
            {
                targetY = isSwimming && terrainFallbackY < swimY ? swimY : terrainFallbackY;
            }
            else if (isSwimming)
            {
                targetY = swimY;
            }
            else
            {
                targetY = currentY;
            }

            if (!IsFinite(dt) || dt <= 0f)
            {
                return currentY;
            }

            float safeDt = Math.Min(dt, 0.25f);
            float safeSpeed = IsFinite(verticalTrackSpeed) && verticalTrackSpeed > 0.1f
                ? verticalTrackSpeed
                : DefaultVerticalTrackSpeed;
            float alpha = 1f - (float)Math.Exp(-safeSpeed * safeDt);
            if (alpha < 0f) alpha = 0f;
            if (alpha > 1f) alpha = 1f;

            return currentY + ((targetY - currentY) * alpha);
        }

        /// <summary>
        /// 3-Ray Whisker Obstacle Avoidance:
        /// Evaluates forward (1.5m) and ±35° left/right horizontal obstacle checks so AI Jarls and
        /// Drakkar/Armada crewmen steer smoothly around raft walls, masts, and catapults.
        /// Returns <c>true</c> if steering deviated from the desired heading to avoid an obstacle.
        /// </summary>
        public static bool ComputeWhiskerSteerDirection(
            float desiredDirX,
            float desiredDirZ,
            bool centerBlocked,
            float centerHitDist,
            bool leftBlocked,
            float leftHitDist,
            bool rightBlocked,
            float rightHitDist,
            out float steerX,
            out float steerZ,
            float whiskerRange = WhiskerForwardDistanceMeters,
            float whiskerAngleDeg = WhiskerSideAngleDeg,
            int preferTurnSign = 1)
        {
            if (!TryNormalizeXZ(desiredDirX, desiredDirZ, out float fx, out float fz))
            {
                steerX = 0f;
                steerZ = 0f;
                return false;
            }

            if (!centerBlocked && !leftBlocked && !rightBlocked)
            {
                steerX = fx;
                steerZ = fz;
                return false;
            }

            float safeRange = IsFinite(whiskerRange) && whiskerRange > 0.05f
                ? whiskerRange
                : WhiskerForwardDistanceMeters;
            float safeAngle = IsFinite(whiskerAngleDeg) && whiskerAngleDeg > 1f
                ? whiskerAngleDeg
                : WhiskerSideAngleDeg;
            int tieSign = preferTurnSign >= 0 ? 1 : -1;

            float cDist = centerBlocked && IsFinite(centerHitDist) ? Clamp(centerHitDist, 0f, safeRange) : safeRange;
            float lDist = leftBlocked && IsFinite(leftHitDist) ? Clamp(leftHitDist, 0f, safeRange) : safeRange;
            float rDist = rightBlocked && IsFinite(rightHitDist) ? Clamp(rightHitDist, 0f, safeRange) : safeRange;

            float turnDeg;
            if (!centerBlocked)
            {
                if (leftBlocked && !rightBlocked)
                {
                    float urgency = 0.55f + (0.45f * (1f - (lDist / safeRange)));
                    turnDeg = safeAngle * urgency;
                }
                else if (rightBlocked && !leftBlocked)
                {
                    float urgency = 0.55f + (0.45f * (1f - (rDist / safeRange)));
                    turnDeg = -safeAngle * urgency;
                }
                else
                {
                    // Narrow corridor: center is open while both sides graze walls.
                    float diff = rDist - lDist;
                    if (Math.Abs(diff) <= 0.10f)
                    {
                        steerX = fx;
                        steerZ = fz;
                        return false;
                    }

                    turnDeg = (diff > 0f ? 1f : -1f) * (safeAngle * 0.35f);
                }
            }
            else
            {
                float urgency = 1.0f + (0.55f * (1f - (cDist / safeRange)));
                if (!leftBlocked && rightBlocked)
                {
                    turnDeg = -(safeAngle * 1.25f * urgency);
                }
                else if (leftBlocked && !rightBlocked)
                {
                    turnDeg = safeAngle * 1.25f * urgency;
                }
                else if (!leftBlocked && !rightBlocked)
                {
                    turnDeg = tieSign * (safeAngle * 1.25f * urgency);
                }
                else
                {
                    // All 3 rays blocked (wall or corner straight ahead): pick clearer side with sharp turn.
                    int sign;
                    if (rDist > lDist + 0.05f)
                    {
                        sign = 1;
                    }
                    else if (lDist > rDist + 0.05f)
                    {
                        sign = -1;
                    }
                    else
                    {
                        sign = tieSign;
                    }

                    turnDeg = sign * 95.0f;
                }
            }

            RotateXZ(fx, fz, turnDeg, out float rx, out float rz);
            if (!TryNormalizeXZ(rx, rz, out steerX, out steerZ))
            {
                steerX = fx;
                steerZ = fz;
                return false;
            }

            return true;
        }

        /// <summary>
        /// Stuck-Unwedge Rotation:
        /// Detects horizontal progress &lt; <paramref name="progressThresholdMeters"/> (0.35m) over
        /// &gt;= <paramref name="windowSeconds"/> (1.1s) and rotates the heading cleanly by 80°–115°
        /// (alternating left/right per attempt) to escape raft/ship obstructions.
        /// </summary>
        public static bool ComputeUnwedgeHeading(
            float currentHeadingX,
            float currentHeadingZ,
            float progressMeters,
            float elapsedWindowSec,
            int attemptIndex,
            out float newHeadingX,
            out float newHeadingZ,
            out float appliedTurnDeg,
            float progressThresholdMeters = StuckProgressThresholdMeters,
            float windowSeconds = StuckWindowSeconds)
        {
            if (!TryNormalizeXZ(currentHeadingX, currentHeadingZ, out float hx, out float hz))
            {
                hx = 0f;
                hz = 1f;
            }

            float safeThreshold = IsFinite(progressThresholdMeters) && progressThresholdMeters > 0f
                ? progressThresholdMeters
                : StuckProgressThresholdMeters;
            float safeWindow = IsFinite(windowSeconds) && windowSeconds > 0f
                ? windowSeconds
                : StuckWindowSeconds;

            bool isStuck = IsFinite(elapsedWindowSec) &&
                           IsFinite(progressMeters) &&
                           elapsedWindowSec >= safeWindow &&
                           progressMeters < safeThreshold;

            if (!isStuck)
            {
                newHeadingX = hx;
                newHeadingZ = hz;
                appliedTurnDeg = 0f;
                return false;
            }

            int absAttempt = attemptIndex < 0 ? -attemptIndex : attemptIndex;
            int sign = (absAttempt & 1) == 0 ? 1 : -1;
            float t = (absAttempt % 4) / 3.0f;
            float magnitude = UnwedgeMinTurnDeg + ((UnwedgeMaxTurnDeg - UnwedgeMinTurnDeg) * t);
            appliedTurnDeg = sign * magnitude;

            RotateXZ(hx, hz, appliedTurnDeg, out float rx, out float rz);
            if (!TryNormalizeXZ(rx, rz, out newHeadingX, out newHeadingZ))
            {
                newHeadingX = hx;
                newHeadingZ = hz;
            }

            return true;
        }

        /// <summary>
        /// Ocean Water Swim &amp; Re-Board Recovery:
        /// When an alive AI Jarl or Drakkar/Armada crewman drops into ocean water (<c>Y &lt;= 30.0m</c>
        /// or below the active flood surface), clamps vertical position to <c>waterY - 0.35f</c>,
        /// flags <paramref name="triggerInWaterAnim"/> for the <c>"inWater"</c> swim animation state,
        /// and steers horizontally toward the team's highest surviving raft piece or ship deck.
        /// </summary>
        public static bool ComputeWaterRecoverySteer(
            float botX,
            float botY,
            float botZ,
            bool isAlive,
            float waterSurfaceY,
            bool hasRecoveryTarget,
            float targetX,
            float targetY,
            float targetZ,
            out float clampedY,
            out float steerX,
            out float steerZ,
            out bool triggerInWaterAnim,
            float oceanWaterThresholdY = OceanSwimThresholdY,
            float swimSurfaceOffset = SwimSurfaceDepthOffsetMeters)
        {
            clampedY = botY;
            steerX = 0f;
            steerZ = 0f;
            triggerInWaterAnim = false;

            if (!isAlive || !IsFinite(botX) || !IsFinite(botY) || !IsFinite(botZ))
            {
                return false;
            }

            float safeOceanThreshold = IsFinite(oceanWaterThresholdY) ? oceanWaterThresholdY : OceanSwimThresholdY;
            float effectiveWaterY = IsFinite(waterSurfaceY) ? waterSurfaceY : safeOceanThreshold;
            float safeOffset = IsFinite(swimSurfaceOffset) && swimSurfaceOffset >= 0f
                ? swimSurfaceOffset
                : SwimSurfaceDepthOffsetMeters;

            bool inWater = botY <= safeOceanThreshold || botY <= (effectiveWaterY - 0.05f);
            if (!inWater)
            {
                return false;
            }

            clampedY = effectiveWaterY - safeOffset;
            triggerInWaterAnim = true;

            if (hasRecoveryTarget && IsFinite(targetX) && IsFinite(targetY) && IsFinite(targetZ))
            {
                TryNormalizeXZ(targetX - botX, targetZ - botZ, out steerX, out steerZ);
            }

            return true;
        }

        /// <summary>
        /// Selects the highest surviving raft piece (<c>CurrentHp &gt; 0</c>) for a team so an
        /// overboard AI Jarl steers directly toward the safest dry deck to re-board.
        /// </summary>
        public static bool TrySelectHighestSurvivingRaftPiece(
            IReadOnlyList<RaftNode> teamNodes,
            out float targetX,
            out float targetY,
            out float targetZ)
        {
            targetX = 0f;
            targetY = 0f;
            targetZ = 0f;

            if (teamNodes == null || teamNodes.Count == 0)
            {
                return false;
            }

            RaftNode best = null;
            float bestScore = float.NegativeInfinity;

            for (int i = 0; i < teamNodes.Count; i++)
            {
                RaftNode node = teamNodes[i];
                if (node == null || node.CurrentHp <= 0f)
                {
                    continue;
                }

                if (!IsFinite(node.PosX) || !IsFinite(node.PosY) || !IsFinite(node.PosZ))
                {
                    continue;
                }

                float score = node.PosY + (node.IsHullFoundation ? 0.05f : 0f);
                if (best == null || score > bestScore)
                {
                    best = node;
                    bestScore = score;
                }
            }

            if (best == null)
            {
                return false;
            }

            targetX = best.PosX;
            targetY = best.PosY + 0.35f;
            targetZ = best.PosZ;
            return true;
        }

        /// <summary>
        /// Computes horizontal crew movement speed strictly in ship-local coordinates with deadzone
        /// clamping so standing Helmsmen, Gunners, and anchored Jarls report exactly <c>0f</c> speed
        /// (zero moving-hull moonwalk) even aboard a fast-sailing Drakkar or Longship.
        /// </summary>
        public static float ComputeShipLocalDeckSpeed(
            float prevLocalX,
            float prevLocalZ,
            float currLocalX,
            float currLocalZ,
            float dt,
            float deadzoneMps = 0.15f,
            float maxSpeedMps = 5.0f)
        {
            if (!IsFinite(prevLocalX) || !IsFinite(prevLocalZ) ||
                !IsFinite(currLocalX) || !IsFinite(currLocalZ) ||
                !IsFinite(dt) || dt <= 0.0001f)
            {
                return 0f;
            }

            float safeDeadzone = IsFinite(deadzoneMps) && deadzoneMps >= 0f ? deadzoneMps : 0.15f;
            float safeMax = IsFinite(maxSpeedMps) && maxSpeedMps > 0.1f ? maxSpeedMps : 5.0f;

            float dx = currLocalX - prevLocalX;
            float dz = currLocalZ - prevLocalZ;
            float speed = (float)Math.Sqrt((dx * dx) + (dz * dz)) / dt;
            if (!IsFinite(speed) || speed < safeDeadzone)
            {
                return 0f;
            }

            return speed > safeMax ? safeMax : speed;
        }

        /// <summary>
        /// Clamps a sailing bot's ship-local XZ position strictly inside the hull's walkable deck
        /// envelope so 3-ray whisker obstacle avoidance or unwedge turns never walk a bot off the rail.
        /// </summary>
        public static void ClampBotShipLocalPosition(
            FloodShipClass shipClass,
            float localX,
            float localZ,
            out float clampedX,
            out float deckY,
            out float clampedZ)
        {
            RagnarokArmadaDirector.ClampArmadaDeckSpawnLocalOffset(
                shipClass,
                localX,
                localZ,
                out clampedX,
                out deckY,
                out clampedZ);
        }

        /// <summary>
        /// Pure-C# Build-Phase Hammer Jarl planner:
        /// 1) Repairs the lowest-HP-ratio damaged raft piece (0g cost, never overspends).
        /// 2) Restores buoyancy/hull foundation if sinking or missing hull (strictly within spendable gold).
        /// 3) Reinforces with an affordable bulwark/hull piece up to <paramref name="maxPiecesForTier"/>
        ///    while preserving an 80g safety reserve and positive net buoyancy.
        /// </summary>
        public static BotBuildActionKind PlanBuildPhaseJarlAction(
            RaftStructuralGraph graph,
            FloodEconomyEngine economy,
            string peerId,
            int teamId,
            int tier,
            int maxPiecesForTier,
            out int repairPieceId,
            out string buildPrefabName,
            out int buildCostGold)
        {
            repairPieceId = 0;
            buildPrefabName = string.Empty;
            buildCostGold = 0;

            if (graph == null || teamId <= 0)
            {
                return BotBuildActionKind.None;
            }

            List<RaftNode> teamNodes = graph.GetTeamNodes(teamId);

            // Priority 1: Free Hammer repair of the most-damaged surviving plank on this team's raft.
            RaftNode mostDamaged = null;
            float worstRatio = 0.999f;
            for (int i = 0; i < teamNodes.Count; i++)
            {
                RaftNode node = teamNodes[i];
                if (node == null || node.MaxHp <= 0f || node.CurrentHp <= 0f)
                {
                    continue;
                }

                float ratio = node.CurrentHp / node.MaxHp;
                if (ratio < worstRatio)
                {
                    worstRatio = ratio;
                    mostDamaged = node;
                }
            }

            if (mostDamaged != null)
            {
                repairPieceId = mostDamaged.PieceId;
                return BotBuildActionKind.RepairPlank;
            }

            if (economy == null || string.IsNullOrWhiteSpace(peerId))
            {
                return BotBuildActionKind.None;
            }

            int spendable = economy.GetSpendableBuildGold(peerId, teamId);
            if (spendable <= 0)
            {
                return BotBuildActionKind.None;
            }

            TeamBuoyancySummary summary = graph.GetTeamSummary(teamId);

            // Priority 2: Emergency hull/buoyancy restoration if missing a hull or net buoyancy < 0.
            if (!summary.IsAfloat || summary.HullCount <= 0 || summary.NetBuoyancy < 0f)
            {
                if (FloodCatalog.TryGetRaftPiece("fermenter", out RaftPieceSpec barrelSpec) &&
                    spendable >= barrelSpec.CostGold)
                {
                    buildPrefabName = barrelSpec.PrefabName;
                    buildCostGold = barrelSpec.CostGold;
                    return BotBuildActionKind.BuildHull;
                }

                if (FloodCatalog.TryGetRaftPiece("wood_floor", out RaftPieceSpec floorSpec) &&
                    spendable >= floorSpec.CostGold)
                {
                    buildPrefabName = floorSpec.PrefabName;
                    buildCostGold = floorSpec.CostGold;
                    return BotBuildActionKind.BuildHull;
                }

                return BotBuildActionKind.None;
            }

            int cap = Math.Max(4, maxPiecesForTier);
            if (summary.PieceCount >= cap)
            {
                return BotBuildActionKind.None;
            }

            // Priority 3: Reinforce with a bulwark/hull piece while retaining an 80g safety reserve
            // and strictly preserving positive net buoyancy.
            const int goldReserve = 80;
            int budget = spendable - goldReserve;
            if (budget <= 0)
            {
                return BotBuildActionKind.None;
            }

            string preferredPrefab = tier >= 3 ? "darkwood_wall" : (tier >= 2 ? "wood_logwall" : "wood_wall");
            string[] candidates = { preferredPrefab, "wood_logwall", "wood_wall", "wood_floor" };

            for (int i = 0; i < candidates.Length; i++)
            {
                if (!FloodCatalog.TryGetRaftPiece(candidates[i], out RaftPieceSpec spec) || spec == null)
                {
                    continue;
                }

                if (spec.CostGold <= 0 || spec.CostGold > budget)
                {
                    continue;
                }

                float projectedNet = summary.NetBuoyancy + (spec.BuoyancyScore - spec.WeightScore);
                if (projectedNet < 1.0f)
                {
                    continue;
                }

                buildPrefabName = spec.PrefabName;
                buildCostGold = spec.CostGold;
                return spec.IsHullFoundation ? BotBuildActionKind.BuildHull : BotBuildActionKind.BuildDefense;
            }

            return BotBuildActionKind.None;
        }

        private static bool TryNormalizeXZ(float x, float z, out float nx, out float nz)
        {
            if (!IsFinite(x) || !IsFinite(z))
            {
                nx = 0f;
                nz = 0f;
                return false;
            }

            float lenSq = (x * x) + (z * z);
            if (lenSq < 1e-8f)
            {
                nx = 0f;
                nz = 0f;
                return false;
            }

            float invLen = 1f / (float)Math.Sqrt(lenSq);
            nx = x * invLen;
            nz = z * invLen;
            return true;
        }

        private static float Clamp(float value, float min, float max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }

        private static bool IsFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }
    }

    /// <summary>
    /// Pure-C# biome-matched Shoreline Campfire Overlook theme specification.
    /// </summary>
    public sealed class CoastalOverlookTheme
    {
        public string ThemeKey { get; }
        public string[] FirePrefabs { get; }
        public string[] BenchPrefabs { get; }
        public string[] BannerPrefabs { get; }
        public string[] PostPrefabs { get; }
        public float LightR { get; }
        public float LightG { get; }
        public float LightB { get; }

        public CoastalOverlookTheme(
            string themeKey,
            string[] firePrefabs,
            string[] benchPrefabs,
            string[] bannerPrefabs,
            string[] postPrefabs,
            float lightR,
            float lightG,
            float lightB)
        {
            ThemeKey = themeKey ?? "MeadhallBasin";
            FirePrefabs = firePrefabs ?? Array.Empty<string>();
            BenchPrefabs = benchPrefabs ?? Array.Empty<string>();
            BannerPrefabs = bannerPrefabs ?? Array.Empty<string>();
            PostPrefabs = postPrefabs ?? Array.Empty<string>();
            LightR = lightR;
            LightG = lightG;
            LightB = lightB;
        }
    }

    /// <summary>
    /// Pure-C# dynamic keycap formatter shared between <c>FloodConfig.FormatKeyCode</c>,
    /// HUD cues, banners, modals, and net8.0 xUnit tests.
    /// </summary>
    public static class FloodKeycapFormatter
    {
        public static string FormatKeyCodeName(string rawKeyName)
        {
            if (string.IsNullOrWhiteSpace(rawKeyName))
            {
                return "Unbound";
            }

            string trimmed = rawKeyName.Trim();
            switch (trimmed)
            {
                case "None": return "Unbound";
                case "Escape": return "Esc";
                case "Return": return "Enter";
                case "KeypadEnter": return "Num Enter";
                case "Space": return "Space";
                case "Backspace": return "Backspace";
                case "Tab": return "Tab";
                case "LeftShift":
                case "RightShift": return "Shift";
                case "LeftControl":
                case "RightControl": return "Ctrl";
                case "LeftAlt":
                case "RightAlt": return "Alt";
                case "LeftCommand":
                case "RightCommand":
                case "LeftWindows":
                case "RightWindows": return "Cmd";
                case "Mouse0": return "LMB";
                case "Mouse1": return "RMB";
                case "Mouse2": return "MMB";
                case "BackQuote": return "`";
                case "Minus": return "-";
                case "Equals": return "=";
                case "LeftBracket": return "[";
                case "RightBracket": return "]";
                case "Semicolon": return ";";
                case "Quote": return "'";
                case "Comma": return ",";
                case "Period": return ".";
                case "Slash": return "/";
                case "Backslash": return "\\";
                case "Alpha0": return "0";
                case "Alpha1": return "1";
                case "Alpha2": return "2";
                case "Alpha3": return "3";
                case "Alpha4": return "4";
                case "Alpha5": return "5";
                case "Alpha6": return "6";
                case "Alpha7": return "7";
                case "Alpha8": return "8";
                case "Alpha9": return "9";
                case "Keypad0": return "Num 0";
                case "Keypad1": return "Num 1";
                case "Keypad2": return "Num 2";
                case "Keypad3": return "Num 3";
                case "Keypad4": return "Num 4";
                case "Keypad5": return "Num 5";
                case "Keypad6": return "Num 6";
                case "Keypad7": return "Num 7";
                case "Keypad8": return "Num 8";
                case "Keypad9": return "Num 9";
                default: return trimmed;
            }
        }

        public static string FormatKeyBracket(string rawKeyName)
        {
            return "[" + FormatKeyCodeName(rawKeyName) + "]";
        }

        /// <summary>
        /// Substitutes canonical default key tokens (<c>[F7]</c>, <c>[N]</c>, <c>[O]</c>, <c>[P]</c>)
        /// with the live configured keycap labels in a single safe pass (handles key swaps without collisions).
        /// </summary>
        public static string ApplyDynamicKeycaps(
            string text,
            string menuKeyLabel,
            string shopKeyLabel,
            string scoreboardKeyLabel,
            string utilityKeyLabel)
        {
            if (string.IsNullOrEmpty(text))
            {
                return text ?? string.Empty;
            }

            string menu = string.IsNullOrWhiteSpace(menuKeyLabel) ? "F7" : FormatKeyCodeName(menuKeyLabel);
            string shop = string.IsNullOrWhiteSpace(shopKeyLabel) ? "N" : FormatKeyCodeName(shopKeyLabel);
            string sb = string.IsNullOrWhiteSpace(scoreboardKeyLabel) ? "O" : FormatKeyCodeName(scoreboardKeyLabel);
            string util = string.IsNullOrWhiteSpace(utilityKeyLabel) ? "P" : FormatKeyCodeName(utilityKeyLabel);

            if (string.Equals(menu, "F7", StringComparison.Ordinal) &&
                string.Equals(shop, "N", StringComparison.Ordinal) &&
                string.Equals(sb, "O", StringComparison.Ordinal) &&
                string.Equals(util, "P", StringComparison.Ordinal))
            {
                return text;
            }

            // Use unique placeholder sentinels first so swapping keys (e.g. N <-> P) never collides.
            const string sMenu = "\u0001VF_K_MENU\u0001";
            const string sShop = "\u0001VF_K_SHOP\u0001";
            const string sSb = "\u0001VF_K_SB\u0001";
            const string sUtil = "\u0001VF_K_UTIL\u0001";

            string result = text
                .Replace("[F7]", sMenu)
                .Replace("[N]", sShop)
                .Replace("[O]", sSb)
                .Replace("[P]", sUtil);

            return result
                .Replace(sMenu, "[" + menu + "]")
                .Replace(sShop, "[" + shop + "]")
                .Replace(sSb, "[" + sb + "]")
                .Replace(sUtil, "[" + util + "]");
        }
    }
}
