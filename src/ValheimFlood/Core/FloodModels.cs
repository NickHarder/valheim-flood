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
}
