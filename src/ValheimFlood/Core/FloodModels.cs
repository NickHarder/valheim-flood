#nullable disable
using System;
using System.Collections.Generic;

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
            if (shipClass == FloodShipClass.Karve)
            {
                return Create(teamId, shipClass, 1200f, 350f, 250f, 150f, 0.40f);
            }

            return Create(teamId, FloodShipClass.Drakkar, 2500f, 600f, 450f, 200f, 0.40f);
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
    /// Static lookup catalog for all 9 buildable raft pieces and all 9 Haldor Shop items.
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

        // Coastal harbor candidate thresholds (NW quadrant X in [-5800, -2200], Z in [2200, 5800])
        public const float HarborScanMinX = -5800f;
        public const float HarborScanMaxX = -2200f;
        public const float HarborScanMinZ = 2200f;
        public const float HarborScanMaxZ = 5800f;
        public const float HarborBayWaterMaxHeight = 28.8f;
        public const float HarborShorelineMinHeight = 31.5f;
        public const float HarborShorelineMinRadius = 45f;
        public const float HarborShorelineMaxRadius = 130f;
        public const int HarborMinShorelineSectors = 3;
        public const float OpenWorldCoastMaxRadius = 160f;
        public const float BuildBayCenterOffsetXZ = 22.0f;
        public const float BuildBayClutterHalfExtentMeters = 5.0f;

        // Shoreline Viking Campfire Spectator Overlook geometry
        public const int ShorelineOverlookAzimuthCount = 24;
        public const float ShorelineOverlookMinGroundY = 31.4f;
        public const float ShorelineOverlookMaxGroundY = 44.0f;
        public const float ShorelineOverlookIdealGroundY = 35.0f;
        public static readonly float[] ShorelineOverlookRadii = { 48f, 62f, 78f };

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
        /// fail the real-ocean water clearance check (&lt; 28.8m).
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
            isPrimaryCove = false;
            landSectorCount = 0;
            matchingBiomeSectors = 0;

            if (!IsFinite(centerHeight) || centerHeight >= HarborBayWaterMaxHeight)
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
                if (!IsFinite(bh) || bh >= HarborBayWaterMaxHeight)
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
        /// Prefers the closest valid water pocket where all 4 build bays clear &lt; 28.8m while staying hugged to land.
        /// </summary>
        public static float EvaluateOpenWorldCoastCandidate(
            float distToAnchorMeters,
            float centerHeight,
            IReadOnlyList<float> bayHeights,
            IReadOnlyList<float> sectorMaxHeights,
            out int landSectorCount)
        {
            landSectorCount = 0;

            if (!IsFinite(distToAnchorMeters) || distToAnchorMeters < 0f || distToAnchorMeters > OpenWorldCoastMaxRadius + 0.01f)
            {
                return float.NegativeInfinity;
            }

            if (!IsFinite(centerHeight) || centerHeight >= HarborBayWaterMaxHeight || bayHeights == null || bayHeights.Count < 4)
            {
                return float.NegativeInfinity;
            }

            for (int i = 0; i < 4; i++)
            {
                float bh = bayHeights[i];
                if (!IsFinite(bh) || bh >= HarborBayWaterMaxHeight)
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

        private static bool IsFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }
    }
}
