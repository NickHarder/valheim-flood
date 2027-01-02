#nullable disable
using System;
using System.Collections.Generic;

namespace ValheimFlood.Core
{
    public enum ArmadaPhase
    {
        Idle = 0,
        Prep = 1,
        WaveActive = 2,
        WaveIntermission = 3,
        Victory = 4,
        Defeat = 5
    }

    public enum ArmadaHazardKind
    {
        None = 0,
        FlotsamCrates = 1,
        WindSquall = 2,
        AshenEmbers = 3,
        Maelstrom = 4,
        LeviathanFinale = 5
    }

    public enum ArmadaEnemyKind
    {
        SeaMonster = 0,
        DeckBoarder = 1,
        Aerial = 2,
        Boss = 3
    }

    public sealed class ArmadaSpawnEntry
    {
        public string PrefabName { get; set; } = string.Empty;
        public int Count { get; set; }
        public ArmadaEnemyKind Kind { get; set; } = ArmadaEnemyKind.SeaMonster;
        public bool SpawnOnSkiff { get; set; }
    }

    public sealed class ArmadaWaveSpec
    {
        public int WaveNumber { get; set; }
        public string Title { get; set; } = string.Empty;
        public string Subtitle { get; set; } = string.Empty;
        public float WaveDurationSec { get; set; } = 75f;
        public int TeamGoldBounty { get; set; }
        public int PersonalGoldBounty { get; set; }
        public int FlotsamCrateCount { get; set; }
        public ArmadaHazardKind Hazard { get; set; } = ArmadaHazardKind.None;
        public byte HazardBitmask { get; set; }
        public List<ArmadaSpawnEntry> Spawns { get; set; } = new List<ArmadaSpawnEntry>();

        public int TotalEnemyCount
        {
            get
            {
                int total = 0;
                if (Spawns != null)
                {
                    for (int i = 0; i < Spawns.Count; i++)
                    {
                        if (Spawns[i] != null && Spawns[i].Count > 0)
                        {
                            total += Spawns[i].Count;
                        }
                    }
                }

                return total;
            }
        }
    }

    public sealed class ArmadaTickResult
    {
        public bool WaveStarted { get; set; }
        public ArmadaWaveSpec StartedWave { get; set; }
        public bool WaveCleared { get; set; }
        public int ClearedWaveNumber { get; set; }
        public int ClearedTeamBounty { get; set; }
        public int ClearedPersonalBounty { get; set; }
        public bool TriggeredVictory { get; set; }
        public bool TriggeredDefeat { get; set; }
        public string OutcomeBanner { get; set; } = string.Empty;
    }

    /// <summary>
    /// 100% pure-C# 5-wave co-op naval horde survival director for ValheimFlood's RagnarokArmada mode.
    /// Zero UnityEngine / BepInEx / Queue&lt;T&gt; dependencies so unit tests can exercise every wave transition,
    /// bounty payout, kill progression, victory, and flagship-sink defeat deterministically.
    /// </summary>
    public sealed class RagnarokArmadaDirector
    {
        public const int TotalWaves = 5;
        public const float DefaultPrepSec = 18.0f;
        public const float DefaultIntermissionSec = 10.0f;
        public const float DefaultWave1DurationSec = 70.0f;
        public const float DefaultWave2DurationSec = 75.0f;
        public const float DefaultWave3DurationSec = 80.0f;
        public const float DefaultWave4DurationSec = 85.0f;
        public const float DefaultWave5DurationSec = 90.0f;

        public ArmadaPhase Phase { get; private set; } = ArmadaPhase.Idle;
        public int CurrentWave { get; private set; }
        public int WavesCleared { get; private set; }
        public int CrewSize { get; private set; } = 1;
        public int ActiveEnemiesRemaining { get; private set; }
        public int TotalEnemiesSpawnedInWave { get; private set; }
        public int TotalKills { get; private set; }
        public int TotalRepairs { get; private set; }
        public float StateRemainingSec { get; private set; }
        public float PrepDurationSec { get; set; } = DefaultPrepSec;
        public float IntermissionDurationSec { get; set; } = DefaultIntermissionSec;
        public bool Wave5SurviveCountsAsWin { get; set; } = true;
        public ArmadaWaveSpec ActiveWaveSpec { get; private set; }
        public byte ActiveHazardsBitmask { get; private set; }

        public bool IsFinished => Phase == ArmadaPhase.Victory || Phase == ArmadaPhase.Defeat;

        public void Reset()
        {
            Phase = ArmadaPhase.Idle;
            CurrentWave = 0;
            WavesCleared = 0;
            CrewSize = 1;
            ActiveEnemiesRemaining = 0;
            TotalEnemiesSpawnedInWave = 0;
            TotalKills = 0;
            TotalRepairs = 0;
            StateRemainingSec = 0f;
            ActiveWaveSpec = null;
            ActiveHazardsBitmask = 0;
        }

        public void StartMatch(
            int crewSize,
            float prepDurationSec = DefaultPrepSec,
            float intermissionDurationSec = DefaultIntermissionSec,
            bool wave5SurviveCountsAsWin = true)
        {
            Reset();
            CrewSize = Math.Max(1, crewSize);
            PrepDurationSec = ClampFloat(prepDurationSec, 3f, 120f, DefaultPrepSec);
            IntermissionDurationSec = ClampFloat(intermissionDurationSec, 2f, 45f, DefaultIntermissionSec);
            Wave5SurviveCountsAsWin = wave5SurviveCountsAsWin;
            Phase = ArmadaPhase.Prep;
            StateRemainingSec = PrepDurationSec;
        }

        public ArmadaTickResult SkipPrep()
        {
            var result = new ArmadaTickResult();
            if (Phase != ArmadaPhase.Prep)
            {
                return result;
            }

            StartWaveInternal(1, result);
            return result;
        }

        public void ReportSpawnedEnemyCount(int spawnedCount)
        {
            if (Phase != ArmadaPhase.WaveActive)
            {
                return;
            }

            int safe = Math.Max(0, spawnedCount);
            TotalEnemiesSpawnedInWave = safe;
            ActiveEnemiesRemaining = safe;
        }

        public void RecordRepairCompleted()
        {
            TotalRepairs++;
        }

        public ArmadaTickResult RecordEnemyKilled(int killCount = 1)
        {
            var result = new ArmadaTickResult();
            if (Phase != ArmadaPhase.WaveActive || killCount <= 0)
            {
                return result;
            }

            int applied = Math.Min(ActiveEnemiesRemaining, killCount);
            if (applied > 0)
            {
                ActiveEnemiesRemaining -= applied;
                TotalKills += applied;
            }
            else
            {
                TotalKills += killCount;
            }

            if (ActiveEnemiesRemaining <= 0)
            {
                CompleteCurrentWaveInternal(survivedTimer: false, result);
            }

            return result;
        }

        public ArmadaTickResult SyncLiveEnemyCount(int liveCount)
        {
            var result = new ArmadaTickResult();
            if (Phase != ArmadaPhase.WaveActive)
            {
                return result;
            }

            int clamped = Math.Max(0, liveCount);
            if (clamped < ActiveEnemiesRemaining)
            {
                int delta = ActiveEnemiesRemaining - clamped;
                ActiveEnemiesRemaining = clamped;
                TotalKills += delta;
            }
            else
            {
                ActiveEnemiesRemaining = clamped;
            }

            if (ActiveEnemiesRemaining <= 0)
            {
                CompleteCurrentWaveInternal(survivedTimer: false, result);
            }

            return result;
        }

        public ArmadaTickResult ReportFlagshipSunk()
        {
            var result = new ArmadaTickResult();
            if (Phase == ArmadaPhase.Idle || IsFinished)
            {
                return result;
            }

            Phase = ArmadaPhase.Defeat;
            StateRemainingSec = 0f;
            ActiveHazardsBitmask = 0;
            result.TriggeredDefeat = true;
            result.OutcomeBanner = $"The Flagship sank on Wave {Math.Max(1, CurrentWave)}/{TotalWaves}!";
            return result;
        }

        public ArmadaTickResult ReportCrewWiped()
        {
            var result = new ArmadaTickResult();
            if (Phase == ArmadaPhase.Idle || IsFinished)
            {
                return result;
            }

            Phase = ArmadaPhase.Defeat;
            StateRemainingSec = 0f;
            ActiveHazardsBitmask = 0;
            result.TriggeredDefeat = true;
            result.OutcomeBanner = $"All Vikings fell to the Ragnarok Armada on Wave {Math.Max(1, CurrentWave)}/{TotalWaves}!";
            return result;
        }

        public ArmadaTickResult Tick(float dt, bool flagshipSunk, bool allHumansDead)
        {
            var result = new ArmadaTickResult();
            if (Phase == ArmadaPhase.Idle || IsFinished)
            {
                return result;
            }

            if (flagshipSunk)
            {
                return ReportFlagshipSunk();
            }

            if (allHumansDead)
            {
                return ReportCrewWiped();
            }

            if (dt <= 0f || float.IsNaN(dt) || float.IsInfinity(dt))
            {
                return result;
            }

            StateRemainingSec = Math.Max(0f, StateRemainingSec - dt);

            switch (Phase)
            {
                case ArmadaPhase.Prep:
                    if (StateRemainingSec <= 0f)
                    {
                        StartWaveInternal(1, result);
                    }
                    break;

                case ArmadaPhase.WaveIntermission:
                    if (StateRemainingSec <= 0f)
                    {
                        int nextWave = CurrentWave + 1;
                        if (nextWave <= TotalWaves)
                        {
                            StartWaveInternal(nextWave, result);
                        }
                        else
                        {
                            TriggerVictoryInternal(result);
                        }
                    }
                    break;

                case ArmadaPhase.WaveActive:
                    if (ActiveEnemiesRemaining <= 0)
                    {
                        CompleteCurrentWaveInternal(survivedTimer: false, result);
                    }
                    else if (StateRemainingSec <= 0f)
                    {
                        if (CurrentWave >= TotalWaves)
                        {
                            if (Wave5SurviveCountsAsWin)
                            {
                                CompleteCurrentWaveInternal(survivedTimer: true, result);
                            }
                        }
                        else
                        {
                            // Prevent soft-locks if a stray sea monster drifts away on Waves 1-4.
                            CompleteCurrentWaveInternal(survivedTimer: true, result);
                        }
                    }
                    break;
            }

            return result;
        }

        public ArmadaWaveSyncData BuildSyncData(float flagshipHullPct)
        {
            string title = Phase == ArmadaPhase.Prep
                ? "Prepare the Flagship!"
                : (Phase == ArmadaPhase.WaveIntermission
                    ? $"Intermission — Next: Wave {Math.Min(TotalWaves, CurrentWave + 1)}/{TotalWaves}"
                    : (ActiveWaveSpec != null ? ActiveWaveSpec.Title : "Ragnarok Armada"));

            return new ArmadaWaveSyncData
            {
                WaveNumber = Math.Max(0, CurrentWave),
                TotalWaves = TotalWaves,
                WaveTitle = title,
                EnemiesRemaining = Math.Max(0, ActiveEnemiesRemaining),
                WaveTimerSec = Math.Max(0f, StateRemainingSec),
                IsIntermission = Phase == ArmadaPhase.Prep || Phase == ArmadaPhase.WaveIntermission,
                ActiveHazardsBitmask = ActiveHazardsBitmask,
                FlagshipHullPct = ClampFloat(flagshipHullPct, 0f, 1f, 1f),
                TotalKills = TotalKills,
                TotalRepairs = TotalRepairs
            };
        }

        public static ArmadaWaveSpec BuildWaveSpec(int waveNumber, int crewSize)
        {
            int crew = Math.Max(1, crewSize);
            int clampedWave = waveNumber < 1 ? 1 : (waveNumber > TotalWaves ? TotalWaves : waveNumber);

            switch (clampedWave)
            {
                case 1:
                {
                    int serpents = Math.Min(5, 2 + (crew / 2));
                    int skelVanguard = Math.Min(4, 1 + (crew / 2));
                    return new ArmadaWaveSpec
                    {
                        WaveNumber = 1,
                        Title = "Wave 1: Jormungandr's Scouts",
                        Subtitle = "Sea Serpents & Skeleton raiders strike — salvage Supply Flotsam!",
                        WaveDurationSec = DefaultWave1DurationSec,
                        TeamGoldBounty = 150,
                        PersonalGoldBounty = 75,
                        FlotsamCrateCount = 2,
                        Hazard = ArmadaHazardKind.FlotsamCrates,
                        HazardBitmask = 0,
                        Spawns = new List<ArmadaSpawnEntry>
                        {
                            new ArmadaSpawnEntry
                            {
                                PrefabName = "Serpent",
                                Count = serpents,
                                Kind = ArmadaEnemyKind.SeaMonster,
                                SpawnOnSkiff = false
                            },
                            new ArmadaSpawnEntry
                            {
                                PrefabName = "Skeleton",
                                Count = skelVanguard,
                                Kind = ArmadaEnemyKind.DeckBoarder,
                                SpawnOnSkiff = false
                            }
                        }
                    };
                }

                case 2:
                {
                    int draugr = Math.Min(8, 3 + crew);
                    int draugrRanged = Math.Min(5, 2 + (crew / 2));
                    int skelRaiders = Math.Min(4, 2 + (crew / 2));
                    return new ArmadaWaveSpec
                    {
                        WaveNumber = 2,
                        Title = "Wave 2: Draugr Raider Flotilla",
                        Subtitle = "Repel Draugr & Skeleton deck boarders through Odin's Wind Squall!",
                        WaveDurationSec = DefaultWave2DurationSec,
                        TeamGoldBounty = 200,
                        PersonalGoldBounty = 100,
                        FlotsamCrateCount = 0,
                        Hazard = ArmadaHazardKind.WindSquall,
                        HazardBitmask = ArmadaWaveSyncData.HazardSquall,
                        Spawns = new List<ArmadaSpawnEntry>
                        {
                            new ArmadaSpawnEntry
                            {
                                PrefabName = "Draugr",
                                Count = draugr,
                                Kind = ArmadaEnemyKind.DeckBoarder,
                                SpawnOnSkiff = true
                            },
                            new ArmadaSpawnEntry
                            {
                                PrefabName = "Draugr_Ranged",
                                Count = draugrRanged,
                                Kind = ArmadaEnemyKind.DeckBoarder,
                                SpawnOnSkiff = true
                            },
                            new ArmadaSpawnEntry
                            {
                                PrefabName = "Skeleton",
                                Count = skelRaiders,
                                Kind = ArmadaEnemyKind.DeckBoarder,
                                SpawnOnSkiff = true
                            }
                        }
                    };
                }

                case 3:
                {
                    int archers = Math.Min(4, 2 + (crew / 2));
                    int melee = Math.Min(5, 2 + (crew / 2));
                    return new ArmadaWaveSpec
                    {
                        WaveNumber = 3,
                        Title = "Wave 3: Ashen Brood & Bonemaw",
                        Subtitle = "Bonemaw Serpent breaches with Charred Ashlands boarders!",
                        WaveDurationSec = DefaultWave3DurationSec,
                        TeamGoldBounty = 250,
                        PersonalGoldBounty = 125,
                        FlotsamCrateCount = 0,
                        Hazard = ArmadaHazardKind.AshenEmbers,
                        HazardBitmask = 0,
                        Spawns = new List<ArmadaSpawnEntry>
                        {
                            new ArmadaSpawnEntry
                            {
                                PrefabName = "BonemawSerpent",
                                Count = 1,
                                Kind = ArmadaEnemyKind.Boss,
                                SpawnOnSkiff = false
                            },
                            new ArmadaSpawnEntry
                            {
                                PrefabName = "Charred_Archer",
                                Count = archers,
                                Kind = ArmadaEnemyKind.DeckBoarder,
                                SpawnOnSkiff = false
                            },
                            new ArmadaSpawnEntry
                            {
                                PrefabName = "Charred_Melee",
                                Count = melee,
                                Kind = ArmadaEnemyKind.DeckBoarder,
                                SpawnOnSkiff = false
                            }
                        }
                    };
                }

                case 4:
                {
                    int gjalls = crew >= 6 ? 3 : 2;
                    return new ArmadaWaveSpec
                    {
                        WaveNumber = 4,
                        Title = "Wave 4: Skies of Muspelheim",
                        Subtitle = "Twin Gjall aerial bombardment over the Maelstrom Whirlpool!",
                        WaveDurationSec = DefaultWave4DurationSec,
                        TeamGoldBounty = 300,
                        PersonalGoldBounty = 150,
                        FlotsamCrateCount = 0,
                        Hazard = ArmadaHazardKind.Maelstrom,
                        HazardBitmask = ArmadaWaveSyncData.HazardMaelstrom,
                        Spawns = new List<ArmadaSpawnEntry>
                        {
                            new ArmadaSpawnEntry
                            {
                                PrefabName = "Gjall",
                                Count = gjalls,
                                Kind = ArmadaEnemyKind.Aerial,
                                SpawnOnSkiff = false
                            }
                        }
                    };
                }

                default:
                {
                    int valkyries = crew >= 6 ? 2 : 1;
                    return new ArmadaWaveSpec
                    {
                        WaveNumber = 5,
                        Title = "Wave 5: RAGNAROK FINALE!",
                        Subtitle = "Bonemaw, Fallen Valkyrie & Leviathan breach — hold the flagship!",
                        WaveDurationSec = DefaultWave5DurationSec,
                        TeamGoldBounty = 400,
                        PersonalGoldBounty = 200,
                        FlotsamCrateCount = 0,
                        Hazard = ArmadaHazardKind.LeviathanFinale,
                        HazardBitmask = (byte)(ArmadaWaveSyncData.HazardLeviathan | ArmadaWaveSyncData.HazardSquall),
                        Spawns = new List<ArmadaSpawnEntry>
                        {
                            new ArmadaSpawnEntry
                            {
                                PrefabName = "BonemawSerpent",
                                Count = 1,
                                Kind = ArmadaEnemyKind.Boss,
                                SpawnOnSkiff = false
                            },
                            new ArmadaSpawnEntry
                            {
                                PrefabName = "FallenValkyrie",
                                Count = valkyries,
                                Kind = ArmadaEnemyKind.Boss,
                                SpawnOnSkiff = false
                            }
                        }
                    };
                }
            }
        }

        private void StartWaveInternal(int waveNumber, ArmadaTickResult result)
        {
            ArmadaWaveSpec spec = BuildWaveSpec(waveNumber, CrewSize);
            CurrentWave = spec.WaveNumber;
            ActiveWaveSpec = spec;
            ActiveHazardsBitmask = spec.HazardBitmask;
            TotalEnemiesSpawnedInWave = spec.TotalEnemyCount;
            ActiveEnemiesRemaining = spec.TotalEnemyCount;
            StateRemainingSec = spec.WaveDurationSec;
            Phase = ArmadaPhase.WaveActive;

            result.WaveStarted = true;
            result.StartedWave = spec;
        }

        private void CompleteCurrentWaveInternal(bool survivedTimer, ArmadaTickResult result)
        {
            int clearedWave = CurrentWave;
            ArmadaWaveSpec clearedSpec = ActiveWaveSpec;
            WavesCleared = Math.Max(WavesCleared, clearedWave);

            result.WaveCleared = true;
            result.ClearedWaveNumber = clearedWave;
            result.ClearedTeamBounty = clearedSpec != null ? clearedSpec.TeamGoldBounty : 0;
            result.ClearedPersonalBounty = clearedSpec != null ? clearedSpec.PersonalGoldBounty : 0;

            if (clearedWave >= TotalWaves)
            {
                TriggerVictoryInternal(result, survivedTimer);
                return;
            }

            Phase = ArmadaPhase.WaveIntermission;
            StateRemainingSec = IntermissionDurationSec;
            ActiveEnemiesRemaining = 0;
            ActiveHazardsBitmask = 0;
        }

        private void TriggerVictoryInternal(ArmadaTickResult result, bool survivedTimer = false)
        {
            Phase = ArmadaPhase.Victory;
            StateRemainingSec = 0f;
            ActiveEnemiesRemaining = 0;
            ActiveHazardsBitmask = 0;
            WavesCleared = TotalWaves;
            result.TriggeredVictory = true;
            result.OutcomeBanner = survivedTimer
                ? "RAGNAROK SURVIVED! The Flagship weathered all 5 mythic waves!"
                : "RAGNAROK ARMADA VANQUISHED! All 5 mythic waves defeated!";
        }

        /// <summary>
        /// Pure-C# per-hull clamped walkable deck local coordinates for RagnarokArmada boarders.
        /// Guarantees boarders always land on upper open decks (never inside lower Drakkar hold or off Karve/Raft rails).
        /// </summary>
        public static void ClampArmadaDeckSpawnLocalOffset(
            FloodShipClass hullKind,
            float rawLocalX,
            float rawLocalZ,
            out float clampedX,
            out float deckY,
            out float clampedZ)
        {
            float halfX;
            float halfZ;

            switch (hullKind)
            {
                case FloodShipClass.Raft:
                    deckY = 0.95f;
                    halfX = 1.10f;
                    halfZ = 1.30f;
                    break;
                case FloodShipClass.Karve:
                    deckY = 1.35f;
                    halfX = 0.85f;
                    halfZ = 2.00f;
                    break;
                case FloodShipClass.Longship:
                    deckY = 1.75f;
                    halfX = 1.30f;
                    halfZ = 3.60f;
                    break;
                default:
                    deckY = 3.45f;
                    halfX = 1.70f;
                    halfZ = 4.20f;
                    break;
            }

            clampedX = ClampFloat(rawLocalX, -halfX, halfX, 0f);
            clampedZ = ClampFloat(rawLocalZ, -halfZ, halfZ, 0f);
        }

        /// <summary>
        /// Identifies non-swimming RagnarokArmada deck boarders (Draugr, Skeleton, Charred) that must
        /// be rescued back onto the flagship deck if knocked into open ocean water.
        /// </summary>
        public static bool IsNonSwimmingBoarderName(string prefabOrObjectName)
        {
            if (string.IsNullOrWhiteSpace(prefabOrObjectName))
            {
                return false;
            }

            return prefabOrObjectName.IndexOf("Draugr", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   prefabOrObjectName.IndexOf("Skeleton", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   prefabOrObjectName.IndexOf("Charred", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>
        /// Returns true when a non-swimming Armada boarder dropped below <paramref name="minRescueY"/> (28.5m)
        /// or has a non-finite Y position and must be rescued back onto the flagship rail.
        /// </summary>
        public static bool ShouldRescueArmadaBoarder(
            string prefabOrObjectName,
            float worldY,
            float minRescueY = 28.5f)
        {
            if (!IsNonSwimmingBoarderName(prefabOrObjectName))
            {
                return false;
            }

            float threshold = !float.IsNaN(minRescueY) && !float.IsInfinity(minRescueY) ? minRescueY : 28.5f;
            return float.IsNaN(worldY) || float.IsInfinity(worldY) || worldY < threshold;
        }

        /// <summary>
        /// Returns true when an Armada monster has drifted beyond <paramref name="maxTetherDistMeters"/> (240m)
        /// from the flagship OR holds any NaN/Infinity coordinate (eliminating wave soft-locks).
        /// </summary>
        public static bool ShouldTetherArmadaEnemy(
            float enemyX,
            float enemyY,
            float enemyZ,
            float shipX,
            float shipZ,
            float maxTetherDistMeters = 240f)
        {
            if (float.IsNaN(enemyX) || float.IsInfinity(enemyX) ||
                float.IsNaN(enemyY) || float.IsInfinity(enemyY) ||
                float.IsNaN(enemyZ) || float.IsInfinity(enemyZ))
            {
                return true;
            }

            if (float.IsNaN(shipX) || float.IsInfinity(shipX) ||
                float.IsNaN(shipZ) || float.IsInfinity(shipZ))
            {
                return false;
            }

            float safeMax = !float.IsNaN(maxTetherDistMeters) && !float.IsInfinity(maxTetherDistMeters) && maxTetherDistMeters > 10f
                ? maxTetherDistMeters
                : 240f;
            float dx = enemyX - shipX;
            float dz = enemyZ - shipZ;
            return ((dx * dx) + (dz * dz)) > (safeMax * safeMax);
        }

        /// <summary>
        /// Advances the Wave 3 <see cref="ArmadaHazardKind.AshenEmbers"/> volcanic cinder cadence timer.
        /// Returns true on ticks where a scorching ember burst strikes the flagship deck.
        /// </summary>
        public static bool ComputeAshenEmberTick(
            ref float timerSec,
            float dt,
            float intervalSec = 4.5f)
        {
            float safeInterval = !float.IsNaN(intervalSec) && !float.IsInfinity(intervalSec) && intervalSec > 0.25f
                ? intervalSec
                : 4.5f;
            if (float.IsNaN(timerSec) || float.IsInfinity(timerSec))
            {
                timerSec = safeInterval;
            }

            if (float.IsNaN(dt) || float.IsInfinity(dt) || dt <= 0f)
            {
                return false;
            }

            timerSec -= dt;
            if (timerSec <= 0f)
            {
                timerSec = safeInterval;
                return true;
            }

            return false;
        }

        private static float ClampFloat(float value, float min, float max, float fallback)
        {
            if (float.IsNaN(value) || float.IsInfinity(value))
            {
                return fallback;
            }

            if (value < min) return min;
            if (value > max) return max;
            return value;
        }
    }
}
