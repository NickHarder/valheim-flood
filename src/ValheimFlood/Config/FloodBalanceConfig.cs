#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
#if !UNIT_TESTS
using System.Runtime.CompilerServices;
using BepInEx;
#endif

namespace ValheimFlood.Config
{
    /// <summary>
    /// Live-editable, JSON-serializable gameplay balance configuration for ValheimFlood v1.1.0.
    /// Pure C# (zero UnityEngine/BepInEx dependency under UNIT_TESTS).
    /// </summary>
    public sealed class FloodBalanceData
    {
        public int SchemaVersion { get; set; } = 2;

        // Phase Timers
        public float BuildDurationSec { get; set; } = 90f;
        public float TeamBuildDurationSec { get; set; } = 105f;
        public float FloodRiseDurationSec { get; set; } = 15f;
        public float FightDurationSec { get; set; } = 180f;
        public float DrakkarPrepDurationSec { get; set; } = 20f;
        public float DrakkarFightDurationSec { get; set; } = 300f;
        public float RoundEndDurationSec { get; set; } = 15f;

        // Water Hazard & Utilities
        public float WaterHazardDps { get; set; } = 25f;
        public float BasaltPadLifetimeSec { get; set; } = 8f;
        public float BasaltBombCooldownSec { get; set; } = 20f;
        public float PlankRepairDurationSec { get; set; } = 2.5f;
        public float PlankRepairCooldownSec { get; set; } = 15f;
        public float PlankRepairHullFraction { get; set; } = 0.12f;
        public float PlankRepairRudderFraction { get; set; } = 0.20f;
        public float PowderKegHullDamageFraction { get; set; } = 0.40f;

        // Drakkar & Karve Zone HP
        public float DrakkarHullHp { get; set; } = 2500f;
        public float DrakkarMastStageHp { get; set; } = 600f;
        public float DrakkarRudderHp { get; set; } = 450f;
        public float DrakkarKegHp { get; set; } = 200f;
        public float KarveHullHp { get; set; } = 1200f;
        public float KarveMastStageHp { get; set; } = 350f;
        public float KarveRudderHp { get; set; } = 250f;
        public float KarveKegHp { get; set; } = 150f;

        // Economy & Match Limits
        public int StartingGold { get; set; } = 500;
        public int DamagePerGold { get; set; } = 3;
        public int SurvivalGoldAmount { get; set; } = 15;
        public float SurvivalGoldIntervalSec { get; set; } = 10f;
        public int RoundWinBonus { get; set; } = 200;
        public int ParticipationFloorThreshold { get; set; } = 200;
        public int ParticipationFloorBonus { get; set; } = 75;
        public int MaxPiecesPerTeam { get; set; } = 60;
        public int RoundsPerMatch { get; set; } = 5;
        public float CatapultReloadSec { get; set; } = 6.0f;
        public float BotFireIntervalSec { get; set; } = 3.2f;

        // Track 3 & 4 Toggles & Tunables (SchemaVersion = 2)
        public bool EnableDynamicMusicAndIndoorAudio { get; set; } = true;
        public bool EnableTacticalMinimapRadar { get; set; } = true;
        public bool EnableStarterRaftBlueprints { get; set; } = true;
        public bool EnableAutoLifeRaftSafetyNet { get; set; } = true;

        public bool EnableLeviathanIslandTwist { get; set; } = true;
        public float LeviathanBreachTimeSec { get; set; } = 90f;
        public int LeviathanBarnacleGoldBonus { get; set; } = 125;
        public float LeviathanDiveDelaySec { get; set; } = 12f;

        public bool EnableYardarmGrappleAndHarpoonWinch { get; set; } = true;
        public float YardarmGrappleMaxLength { get; set; } = 32f;
        public float HarpoonWinchDurationSec { get; set; } = 10f;
        public float HarpoonWinchForce { get; set; } = 18500f;

        public bool EnableMaelstromWhirlpool { get; set; } = true;
        public float MaelstromRadiusMeters { get; set; } = 55f;
        public float MaelstromEyeRadiusMeters { get; set; } = 14f;
        public float MaelstromEyeCrushDps { get; set; } = 60f;

        public bool EnableBoilingScaldTide { get; set; } = true;
        public float BoilingScaldHullDps { get; set; } = 5f;

        public bool EnableFlotsamAndGjallOvertime { get; set; } = true;
        public float FlotsamSpawnIntervalSec { get; set; } = 45f;
        public int OvertimeGjallCount { get; set; } = 2;

        public bool EnableOdinWindSqualls { get; set; } = true;
        public float WindSquallIntervalSec { get; set; } = 50f;
        public float WindSquallDurationSec { get; set; } = 20f;
        public float WindSquallGaleIntensity { get; set; } = 0.95f;

        public FloodBalanceData Clone()
        {
            return new FloodBalanceData
            {
                SchemaVersion = SchemaVersion,
                BuildDurationSec = BuildDurationSec,
                TeamBuildDurationSec = TeamBuildDurationSec,
                FloodRiseDurationSec = FloodRiseDurationSec,
                FightDurationSec = FightDurationSec,
                DrakkarPrepDurationSec = DrakkarPrepDurationSec,
                DrakkarFightDurationSec = DrakkarFightDurationSec,
                RoundEndDurationSec = RoundEndDurationSec,
                WaterHazardDps = WaterHazardDps,
                BasaltPadLifetimeSec = BasaltPadLifetimeSec,
                BasaltBombCooldownSec = BasaltBombCooldownSec,
                PlankRepairDurationSec = PlankRepairDurationSec,
                PlankRepairCooldownSec = PlankRepairCooldownSec,
                PlankRepairHullFraction = PlankRepairHullFraction,
                PlankRepairRudderFraction = PlankRepairRudderFraction,
                PowderKegHullDamageFraction = PowderKegHullDamageFraction,
                DrakkarHullHp = DrakkarHullHp,
                DrakkarMastStageHp = DrakkarMastStageHp,
                DrakkarRudderHp = DrakkarRudderHp,
                DrakkarKegHp = DrakkarKegHp,
                KarveHullHp = KarveHullHp,
                KarveMastStageHp = KarveMastStageHp,
                KarveRudderHp = KarveRudderHp,
                KarveKegHp = KarveKegHp,
                StartingGold = StartingGold,
                DamagePerGold = DamagePerGold,
                SurvivalGoldAmount = SurvivalGoldAmount,
                SurvivalGoldIntervalSec = SurvivalGoldIntervalSec,
                RoundWinBonus = RoundWinBonus,
                ParticipationFloorThreshold = ParticipationFloorThreshold,
                ParticipationFloorBonus = ParticipationFloorBonus,
                MaxPiecesPerTeam = MaxPiecesPerTeam,
                RoundsPerMatch = RoundsPerMatch,
                CatapultReloadSec = CatapultReloadSec,
                BotFireIntervalSec = BotFireIntervalSec,
                EnableDynamicMusicAndIndoorAudio = EnableDynamicMusicAndIndoorAudio,
                EnableTacticalMinimapRadar = EnableTacticalMinimapRadar,
                EnableStarterRaftBlueprints = EnableStarterRaftBlueprints,
                EnableAutoLifeRaftSafetyNet = EnableAutoLifeRaftSafetyNet,
                EnableLeviathanIslandTwist = EnableLeviathanIslandTwist,
                LeviathanBreachTimeSec = LeviathanBreachTimeSec,
                LeviathanBarnacleGoldBonus = LeviathanBarnacleGoldBonus,
                LeviathanDiveDelaySec = LeviathanDiveDelaySec,
                EnableYardarmGrappleAndHarpoonWinch = EnableYardarmGrappleAndHarpoonWinch,
                YardarmGrappleMaxLength = YardarmGrappleMaxLength,
                HarpoonWinchDurationSec = HarpoonWinchDurationSec,
                HarpoonWinchForce = HarpoonWinchForce,
                EnableMaelstromWhirlpool = EnableMaelstromWhirlpool,
                MaelstromRadiusMeters = MaelstromRadiusMeters,
                MaelstromEyeRadiusMeters = MaelstromEyeRadiusMeters,
                MaelstromEyeCrushDps = MaelstromEyeCrushDps,
                EnableBoilingScaldTide = EnableBoilingScaldTide,
                BoilingScaldHullDps = BoilingScaldHullDps,
                EnableFlotsamAndGjallOvertime = EnableFlotsamAndGjallOvertime,
                FlotsamSpawnIntervalSec = FlotsamSpawnIntervalSec,
                OvertimeGjallCount = OvertimeGjallCount,
                EnableOdinWindSqualls = EnableOdinWindSqualls,
                WindSquallIntervalSec = WindSquallIntervalSec,
                WindSquallDurationSec = WindSquallDurationSec,
                WindSquallGaleIntensity = WindSquallGaleIntensity
            };
        }
    }

    /// <summary>
    /// Zero-dependency pure-C# JSON balance configuration loader, hot-reloader, and serializer for ValheimFlood.
    /// </summary>
    public static class FloodBalanceConfig
    {
        public const string BalanceFileName = "FloodBalance.json";
        private const int MaxJsonDepth = 32;
        private const long ReloadDebounceTicks = 350L * TimeSpan.TicksPerMillisecond;
        private const long SelfWriteSuppressTicks = 600L * TimeSpan.TicksPerMillisecond;

        private static readonly object SyncLock = new object();
        private static FloodBalanceData _current = Sanitize(new FloodBalanceData());
        private static FileSystemWatcher _watcher;
        private static string _watchedConfigRoot;
        private static bool _reloadPending;
        private static long _lastChangeUtcTicks;
        private static long _ignoreWatcherUntilUtcTicks;

        public static FloodBalanceData Current
        {
            get
            {
                lock (SyncLock)
                {
                    return _current;
                }
            }
        }

        public static event Action<FloodBalanceData> OnBalanceChanged;

        internal static string ResolveConfigRoot(string configRoot)
        {
            if (!string.IsNullOrWhiteSpace(configRoot))
            {
                return configRoot.Trim();
            }

#if !UNIT_TESTS
            try
            {
                string bepPath = ReadBepInExConfigPathSafe();
                if (!string.IsNullOrWhiteSpace(bepPath))
                {
                    return bepPath;
                }
            }
            catch
            {
                // Headless or test host without BepInEx initialized.
            }
#endif

            return Path.Combine("BepInEx", "config");
        }

#if !UNIT_TESTS
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string ReadBepInExConfigPathSafe()
        {
            return Paths.ConfigPath ?? string.Empty;
        }
#endif

        public static string GetBalanceFilePath(string configRoot = null)
        {
            return Path.Combine(ResolveConfigRoot(configRoot), "ValheimFlood", BalanceFileName);
        }

        public static FloodBalanceData Sanitize(FloodBalanceData raw)
        {
            FloodBalanceData d = raw != null ? raw.Clone() : new FloodBalanceData();

            d.SchemaVersion = Math.Max(1, d.SchemaVersion);

            d.BuildDurationSec = ClampFloat(d.BuildDurationSec, 10f, 600f, 90f);
            d.TeamBuildDurationSec = ClampFloat(d.TeamBuildDurationSec, 10f, 600f, 105f);
            d.FloodRiseDurationSec = ClampFloat(d.FloodRiseDurationSec, 2f, 120f, 15f);
            d.FightDurationSec = ClampFloat(d.FightDurationSec, 20f, 1200f, 180f);
            d.DrakkarPrepDurationSec = ClampFloat(d.DrakkarPrepDurationSec, 5f, 180f, 20f);
            d.DrakkarFightDurationSec = ClampFloat(d.DrakkarFightDurationSec, 30f, 1800f, 300f);
            d.RoundEndDurationSec = ClampFloat(d.RoundEndDurationSec, 3f, 60f, 15f);

            d.WaterHazardDps = ClampFloat(d.WaterHazardDps, 1f, 250f, 25f);
            d.BasaltPadLifetimeSec = ClampFloat(d.BasaltPadLifetimeSec, 2f, 60f, 8f);
            d.BasaltBombCooldownSec = ClampFloat(d.BasaltBombCooldownSec, 2f, 120f, 20f);
            d.PlankRepairDurationSec = ClampFloat(d.PlankRepairDurationSec, 0.5f, 15f, 2.5f);
            d.PlankRepairCooldownSec = ClampFloat(d.PlankRepairCooldownSec, 2f, 120f, 15f);
            d.PlankRepairHullFraction = ClampFloat(d.PlankRepairHullFraction, 0.01f, 0.50f, 0.12f);
            d.PlankRepairRudderFraction = ClampFloat(d.PlankRepairRudderFraction, 0.01f, 1.0f, 0.20f);
            d.PowderKegHullDamageFraction = ClampFloat(d.PowderKegHullDamageFraction, 0.05f, 1.0f, 0.40f);

            d.DrakkarHullHp = ClampFloat(d.DrakkarHullHp, 200f, 20000f, 2500f);
            d.DrakkarMastStageHp = ClampFloat(d.DrakkarMastStageHp, 50f, 5000f, 600f);
            d.DrakkarRudderHp = ClampFloat(d.DrakkarRudderHp, 50f, 5000f, 450f);
            d.DrakkarKegHp = ClampFloat(d.DrakkarKegHp, 25f, 2000f, 200f);
            d.KarveHullHp = ClampFloat(d.KarveHullHp, 100f, 10000f, 1200f);
            d.KarveMastStageHp = ClampFloat(d.KarveMastStageHp, 50f, 3000f, 350f);
            d.KarveRudderHp = ClampFloat(d.KarveRudderHp, 50f, 3000f, 250f);
            d.KarveKegHp = ClampFloat(d.KarveKegHp, 25f, 1500f, 150f);

            d.StartingGold = ClampInt(d.StartingGold, 0, 50000);
            d.DamagePerGold = ClampInt(d.DamagePerGold, 1, 100);
            d.SurvivalGoldAmount = ClampInt(d.SurvivalGoldAmount, 0, 1000);
            d.SurvivalGoldIntervalSec = ClampFloat(d.SurvivalGoldIntervalSec, 1f, 120f, 10f);
            d.RoundWinBonus = ClampInt(d.RoundWinBonus, 0, 10000);
            d.ParticipationFloorThreshold = ClampInt(d.ParticipationFloorThreshold, 0, 10000);
            d.ParticipationFloorBonus = ClampInt(d.ParticipationFloorBonus, 0, 5000);
            d.MaxPiecesPerTeam = ClampInt(d.MaxPiecesPerTeam, 5, 250);
            d.RoundsPerMatch = ClampInt(d.RoundsPerMatch, 1, 25);
            d.CatapultReloadSec = ClampFloat(d.CatapultReloadSec, 1.0f, 30.0f, 6.0f);
            d.BotFireIntervalSec = ClampFloat(d.BotFireIntervalSec, 0.5f, 20.0f, 3.2f);

            d.LeviathanBreachTimeSec = ClampFloat(d.LeviathanBreachTimeSec, 10f, 600f, 90f);
            d.LeviathanBarnacleGoldBonus = ClampInt(d.LeviathanBarnacleGoldBonus, 0, 5000);
            d.LeviathanDiveDelaySec = ClampFloat(d.LeviathanDiveDelaySec, 3f, 60f, 12f);

            d.YardarmGrappleMaxLength = ClampFloat(d.YardarmGrappleMaxLength, 8f, 80f, 32f);
            d.HarpoonWinchDurationSec = ClampFloat(d.HarpoonWinchDurationSec, 2f, 30f, 10f);
            d.HarpoonWinchForce = ClampFloat(d.HarpoonWinchForce, 1000f, 100000f, 18500f);

            d.MaelstromRadiusMeters = ClampFloat(d.MaelstromRadiusMeters, 15f, 150f, 55f);
            d.MaelstromEyeRadiusMeters = ClampFloat(d.MaelstromEyeRadiusMeters, 4f, Math.Max(5f, d.MaelstromRadiusMeters - 5f), 14f);
            d.MaelstromEyeCrushDps = ClampFloat(d.MaelstromEyeCrushDps, 5f, 300f, 60f);

            d.BoilingScaldHullDps = ClampFloat(d.BoilingScaldHullDps, 0.5f, 100f, 5f);

            d.FlotsamSpawnIntervalSec = ClampFloat(d.FlotsamSpawnIntervalSec, 10f, 300f, 45f);
            d.OvertimeGjallCount = ClampInt(d.OvertimeGjallCount, 0, 6);

            d.WindSquallIntervalSec = ClampFloat(d.WindSquallIntervalSec, 15f, 300f, 50f);
            d.WindSquallDurationSec = ClampFloat(d.WindSquallDurationSec, 5f, 120f, 20f);
            d.WindSquallGaleIntensity = ClampFloat(d.WindSquallGaleIntensity, 0.1f, 1.0f, 0.95f);

            return d;
        }

        public static void Initialize(string configRoot = null)
        {
            DisposeWatcher();

            string filePath = GetBalanceFilePath(configRoot);
            string directory = Path.GetDirectoryName(filePath);

            try
            {
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                if (!File.Exists(filePath))
                {
                    SaveToDisk(new FloodBalanceData(), out _, configRoot);
                }
                else
                {
                    ReloadFromDisk(out _, configRoot);
                }

                StartWatcher(directory, configRoot);
            }
            catch
            {
                lock (SyncLock)
                {
                    _current = Sanitize(new FloodBalanceData());
                }
            }
        }

        public static bool SaveToDisk(FloodBalanceData data, out string error, string configRoot = null)
        {
            error = string.Empty;
            FloodBalanceData sanitized = Sanitize(data);
            string filePath = GetBalanceFilePath(configRoot);
            string directory = Path.GetDirectoryName(filePath);

            try
            {
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                string json = SerializeJson(sanitized);

                lock (SyncLock)
                {
                    _ignoreWatcherUntilUtcTicks = DateTime.UtcNow.Ticks + SelfWriteSuppressTicks;
                }

                File.WriteAllText(filePath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

                ApplySanitized(sanitized);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public static bool ReloadFromDisk(out string error, string configRoot = null)
        {
            error = string.Empty;
            string filePath = GetBalanceFilePath(configRoot);
            if (!File.Exists(filePath))
            {
                error = $"Balance file not found at '{filePath}'.";
                return false;
            }

            string json;
            try
            {
                using (var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    json = reader.ReadToEnd();
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }

            return ApplyRemoteJson(json, out error);
        }

        public static bool ApplyRemoteJson(string json, out string error)
        {
            if (!TryDeserializeJson(json, out FloodBalanceData parsed, out error))
            {
                return false;
            }

            ApplySanitized(Sanitize(parsed));
            return true;
        }

        public static void ApplyBalance(FloodBalanceData data)
        {
            ApplySanitized(Sanitize(data));
        }

        public static void PollPendingReload()
        {
            string rootToReload = null;
            lock (SyncLock)
            {
                if (!_reloadPending)
                {
                    return;
                }

                long now = DateTime.UtcNow.Ticks;
                if (now - _lastChangeUtcTicks < ReloadDebounceTicks)
                {
                    return;
                }

                _reloadPending = false;
                rootToReload = _watchedConfigRoot;
            }

            ReloadFromDisk(out _, rootToReload);
        }

        public static void DisposeWatcher()
        {
            lock (SyncLock)
            {
                if (_watcher != null)
                {
                    try
                    {
                        _watcher.EnableRaisingEvents = false;
                        _watcher.Dispose();
                    }
                    catch
                    {
                        // Ignore dispose failures.
                    }

                    _watcher = null;
                }

                _reloadPending = false;
                _watchedConfigRoot = null;
            }
        }

        public static string SerializeJson(FloodBalanceData data)
        {
            FloodBalanceData d = Sanitize(data);
            var sb = new StringBuilder(2048);
            WriteBalanceObject(sb, d, indentLevel: 0);
            sb.Append('\n');
            return sb.ToString();
        }

        public static bool TryDeserializeJson(string json, out FloodBalanceData data, out string error)
        {
            data = null;
            if (string.IsNullOrWhiteSpace(json))
            {
                error = "Balance JSON is empty.";
                return false;
            }

            if (!MiniJson.TryParse(json, out object parsed, out error))
            {
                return false;
            }

            if (!(parsed is Dictionary<string, object> dict))
            {
                error = "Balance JSON root must be an object.";
                return false;
            }

            data = Sanitize(PopulateBalanceDataFromJsonObject(dict));
            error = string.Empty;
            return true;
        }

        internal static void WriteBalanceObject(StringBuilder sb, FloodBalanceData d, int indentLevel)
        {
            string outer = new string(' ', indentLevel * 2);
            string inner = new string(' ', (indentLevel + 1) * 2);

            sb.Append("{\n");
            WriteIntField(sb, inner, "SchemaVersion", d.SchemaVersion, trailingComma: true);

            WriteFloatField(sb, inner, "BuildDurationSec", d.BuildDurationSec, true);
            WriteFloatField(sb, inner, "TeamBuildDurationSec", d.TeamBuildDurationSec, true);
            WriteFloatField(sb, inner, "FloodRiseDurationSec", d.FloodRiseDurationSec, true);
            WriteFloatField(sb, inner, "FightDurationSec", d.FightDurationSec, true);
            WriteFloatField(sb, inner, "DrakkarPrepDurationSec", d.DrakkarPrepDurationSec, true);
            WriteFloatField(sb, inner, "DrakkarFightDurationSec", d.DrakkarFightDurationSec, true);
            WriteFloatField(sb, inner, "RoundEndDurationSec", d.RoundEndDurationSec, true);

            WriteFloatField(sb, inner, "WaterHazardDps", d.WaterHazardDps, true);
            WriteFloatField(sb, inner, "BasaltPadLifetimeSec", d.BasaltPadLifetimeSec, true);
            WriteFloatField(sb, inner, "BasaltBombCooldownSec", d.BasaltBombCooldownSec, true);
            WriteFloatField(sb, inner, "PlankRepairDurationSec", d.PlankRepairDurationSec, true);
            WriteFloatField(sb, inner, "PlankRepairCooldownSec", d.PlankRepairCooldownSec, true);
            WriteFloatField(sb, inner, "PlankRepairHullFraction", d.PlankRepairHullFraction, true);
            WriteFloatField(sb, inner, "PlankRepairRudderFraction", d.PlankRepairRudderFraction, true);
            WriteFloatField(sb, inner, "PowderKegHullDamageFraction", d.PowderKegHullDamageFraction, true);

            WriteFloatField(sb, inner, "DrakkarHullHp", d.DrakkarHullHp, true);
            WriteFloatField(sb, inner, "DrakkarMastStageHp", d.DrakkarMastStageHp, true);
            WriteFloatField(sb, inner, "DrakkarRudderHp", d.DrakkarRudderHp, true);
            WriteFloatField(sb, inner, "DrakkarKegHp", d.DrakkarKegHp, true);
            WriteFloatField(sb, inner, "KarveHullHp", d.KarveHullHp, true);
            WriteFloatField(sb, inner, "KarveMastStageHp", d.KarveMastStageHp, true);
            WriteFloatField(sb, inner, "KarveRudderHp", d.KarveRudderHp, true);
            WriteFloatField(sb, inner, "KarveKegHp", d.KarveKegHp, true);

            WriteIntField(sb, inner, "StartingGold", d.StartingGold, true);
            WriteIntField(sb, inner, "DamagePerGold", d.DamagePerGold, true);
            WriteIntField(sb, inner, "SurvivalGoldAmount", d.SurvivalGoldAmount, true);
            WriteFloatField(sb, inner, "SurvivalGoldIntervalSec", d.SurvivalGoldIntervalSec, true);
            WriteIntField(sb, inner, "RoundWinBonus", d.RoundWinBonus, true);
            WriteIntField(sb, inner, "ParticipationFloorThreshold", d.ParticipationFloorThreshold, true);
            WriteIntField(sb, inner, "ParticipationFloorBonus", d.ParticipationFloorBonus, true);
            WriteIntField(sb, inner, "MaxPiecesPerTeam", d.MaxPiecesPerTeam, true);
            WriteIntField(sb, inner, "RoundsPerMatch", d.RoundsPerMatch, true);
            WriteFloatField(sb, inner, "CatapultReloadSec", d.CatapultReloadSec, true);
            WriteFloatField(sb, inner, "BotFireIntervalSec", d.BotFireIntervalSec, true);

            WriteBoolField(sb, inner, "EnableDynamicMusicAndIndoorAudio", d.EnableDynamicMusicAndIndoorAudio, true);
            WriteBoolField(sb, inner, "EnableTacticalMinimapRadar", d.EnableTacticalMinimapRadar, true);
            WriteBoolField(sb, inner, "EnableStarterRaftBlueprints", d.EnableStarterRaftBlueprints, true);
            WriteBoolField(sb, inner, "EnableAutoLifeRaftSafetyNet", d.EnableAutoLifeRaftSafetyNet, true);

            WriteBoolField(sb, inner, "EnableLeviathanIslandTwist", d.EnableLeviathanIslandTwist, true);
            WriteFloatField(sb, inner, "LeviathanBreachTimeSec", d.LeviathanBreachTimeSec, true);
            WriteIntField(sb, inner, "LeviathanBarnacleGoldBonus", d.LeviathanBarnacleGoldBonus, true);
            WriteFloatField(sb, inner, "LeviathanDiveDelaySec", d.LeviathanDiveDelaySec, true);

            WriteBoolField(sb, inner, "EnableYardarmGrappleAndHarpoonWinch", d.EnableYardarmGrappleAndHarpoonWinch, true);
            WriteFloatField(sb, inner, "YardarmGrappleMaxLength", d.YardarmGrappleMaxLength, true);
            WriteFloatField(sb, inner, "HarpoonWinchDurationSec", d.HarpoonWinchDurationSec, true);
            WriteFloatField(sb, inner, "HarpoonWinchForce", d.HarpoonWinchForce, true);

            WriteBoolField(sb, inner, "EnableMaelstromWhirlpool", d.EnableMaelstromWhirlpool, true);
            WriteFloatField(sb, inner, "MaelstromRadiusMeters", d.MaelstromRadiusMeters, true);
            WriteFloatField(sb, inner, "MaelstromEyeRadiusMeters", d.MaelstromEyeRadiusMeters, true);
            WriteFloatField(sb, inner, "MaelstromEyeCrushDps", d.MaelstromEyeCrushDps, true);

            WriteBoolField(sb, inner, "EnableBoilingScaldTide", d.EnableBoilingScaldTide, true);
            WriteFloatField(sb, inner, "BoilingScaldHullDps", d.BoilingScaldHullDps, true);

            WriteBoolField(sb, inner, "EnableFlotsamAndGjallOvertime", d.EnableFlotsamAndGjallOvertime, true);
            WriteFloatField(sb, inner, "FlotsamSpawnIntervalSec", d.FlotsamSpawnIntervalSec, true);
            WriteIntField(sb, inner, "OvertimeGjallCount", d.OvertimeGjallCount, true);

            WriteBoolField(sb, inner, "EnableOdinWindSqualls", d.EnableOdinWindSqualls, true);
            WriteFloatField(sb, inner, "WindSquallIntervalSec", d.WindSquallIntervalSec, true);
            WriteFloatField(sb, inner, "WindSquallDurationSec", d.WindSquallDurationSec, true);
            WriteFloatField(sb, inner, "WindSquallGaleIntensity", d.WindSquallGaleIntensity, false);

            sb.Append(outer);
            sb.Append('}');
        }

        internal static FloodBalanceData PopulateBalanceDataFromJsonObject(Dictionary<string, object> dict)
        {
            var d = new FloodBalanceData();
            if (dict == null)
            {
                return d;
            }

            d.SchemaVersion = ReadInt(dict, "SchemaVersion", d.SchemaVersion);

            d.BuildDurationSec = ReadFloat(dict, "BuildDurationSec", d.BuildDurationSec);
            d.TeamBuildDurationSec = ReadFloat(dict, "TeamBuildDurationSec", d.TeamBuildDurationSec);
            d.FloodRiseDurationSec = ReadFloat(dict, "FloodRiseDurationSec", d.FloodRiseDurationSec);
            d.FightDurationSec = ReadFloat(dict, "FightDurationSec", d.FightDurationSec);
            d.DrakkarPrepDurationSec = ReadFloat(dict, "DrakkarPrepDurationSec", d.DrakkarPrepDurationSec);
            d.DrakkarFightDurationSec = ReadFloat(dict, "DrakkarFightDurationSec", d.DrakkarFightDurationSec);
            d.RoundEndDurationSec = ReadFloat(dict, "RoundEndDurationSec", d.RoundEndDurationSec);

            d.WaterHazardDps = ReadFloat(dict, "WaterHazardDps", d.WaterHazardDps);
            d.BasaltPadLifetimeSec = ReadFloat(dict, "BasaltPadLifetimeSec", d.BasaltPadLifetimeSec);
            d.BasaltBombCooldownSec = ReadFloat(dict, "BasaltBombCooldownSec", d.BasaltBombCooldownSec);
            d.PlankRepairDurationSec = ReadFloat(dict, "PlankRepairDurationSec", d.PlankRepairDurationSec);
            d.PlankRepairCooldownSec = ReadFloat(dict, "PlankRepairCooldownSec", d.PlankRepairCooldownSec);
            d.PlankRepairHullFraction = ReadFloat(dict, "PlankRepairHullFraction", d.PlankRepairHullFraction);
            d.PlankRepairRudderFraction = ReadFloat(dict, "PlankRepairRudderFraction", d.PlankRepairRudderFraction);
            d.PowderKegHullDamageFraction = ReadFloat(dict, "PowderKegHullDamageFraction", d.PowderKegHullDamageFraction);

            d.DrakkarHullHp = ReadFloat(dict, "DrakkarHullHp", d.DrakkarHullHp);
            d.DrakkarMastStageHp = ReadFloat(dict, "DrakkarMastStageHp", d.DrakkarMastStageHp);
            d.DrakkarRudderHp = ReadFloat(dict, "DrakkarRudderHp", d.DrakkarRudderHp);
            d.DrakkarKegHp = ReadFloat(dict, "DrakkarKegHp", d.DrakkarKegHp);
            d.KarveHullHp = ReadFloat(dict, "KarveHullHp", d.KarveHullHp);
            d.KarveMastStageHp = ReadFloat(dict, "KarveMastStageHp", d.KarveMastStageHp);
            d.KarveRudderHp = ReadFloat(dict, "KarveRudderHp", d.KarveRudderHp);
            d.KarveKegHp = ReadFloat(dict, "KarveKegHp", d.KarveKegHp);

            d.StartingGold = ReadInt(dict, "StartingGold", d.StartingGold);
            d.DamagePerGold = ReadInt(dict, "DamagePerGold", d.DamagePerGold);
            d.SurvivalGoldAmount = ReadInt(dict, "SurvivalGoldAmount", d.SurvivalGoldAmount);
            d.SurvivalGoldIntervalSec = ReadFloat(dict, "SurvivalGoldIntervalSec", d.SurvivalGoldIntervalSec);
            d.RoundWinBonus = ReadInt(dict, "RoundWinBonus", d.RoundWinBonus);
            d.ParticipationFloorThreshold = ReadInt(dict, "ParticipationFloorThreshold", d.ParticipationFloorThreshold);
            d.ParticipationFloorBonus = ReadInt(dict, "ParticipationFloorBonus", d.ParticipationFloorBonus);
            d.MaxPiecesPerTeam = ReadInt(dict, "MaxPiecesPerTeam", d.MaxPiecesPerTeam);
            d.RoundsPerMatch = ReadInt(dict, "RoundsPerMatch", d.RoundsPerMatch);
            d.CatapultReloadSec = ReadFloat(dict, "CatapultReloadSec", d.CatapultReloadSec);
            d.BotFireIntervalSec = ReadFloat(dict, "BotFireIntervalSec", d.BotFireIntervalSec);

            d.EnableDynamicMusicAndIndoorAudio = ReadBool(dict, "EnableDynamicMusicAndIndoorAudio", d.EnableDynamicMusicAndIndoorAudio);
            d.EnableTacticalMinimapRadar = ReadBool(dict, "EnableTacticalMinimapRadar", d.EnableTacticalMinimapRadar);
            d.EnableStarterRaftBlueprints = ReadBool(dict, "EnableStarterRaftBlueprints", d.EnableStarterRaftBlueprints);
            d.EnableAutoLifeRaftSafetyNet = ReadBool(dict, "EnableAutoLifeRaftSafetyNet", d.EnableAutoLifeRaftSafetyNet);

            d.EnableLeviathanIslandTwist = ReadBool(dict, "EnableLeviathanIslandTwist", d.EnableLeviathanIslandTwist);
            d.LeviathanBreachTimeSec = ReadFloat(dict, "LeviathanBreachTimeSec", d.LeviathanBreachTimeSec);
            d.LeviathanBarnacleGoldBonus = ReadInt(dict, "LeviathanBarnacleGoldBonus", d.LeviathanBarnacleGoldBonus);
            d.LeviathanDiveDelaySec = ReadFloat(dict, "LeviathanDiveDelaySec", d.LeviathanDiveDelaySec);

            d.EnableYardarmGrappleAndHarpoonWinch = ReadBool(dict, "EnableYardarmGrappleAndHarpoonWinch", d.EnableYardarmGrappleAndHarpoonWinch);
            d.YardarmGrappleMaxLength = ReadFloat(dict, "YardarmGrappleMaxLength", d.YardarmGrappleMaxLength);
            d.HarpoonWinchDurationSec = ReadFloat(dict, "HarpoonWinchDurationSec", d.HarpoonWinchDurationSec);
            d.HarpoonWinchForce = ReadFloat(dict, "HarpoonWinchForce", d.HarpoonWinchForce);

            d.EnableMaelstromWhirlpool = ReadBool(dict, "EnableMaelstromWhirlpool", d.EnableMaelstromWhirlpool);
            d.MaelstromRadiusMeters = ReadFloat(dict, "MaelstromRadiusMeters", d.MaelstromRadiusMeters);
            d.MaelstromEyeRadiusMeters = ReadFloat(dict, "MaelstromEyeRadiusMeters", d.MaelstromEyeRadiusMeters);
            d.MaelstromEyeCrushDps = ReadFloat(dict, "MaelstromEyeCrushDps", d.MaelstromEyeCrushDps);

            d.EnableBoilingScaldTide = ReadBool(dict, "EnableBoilingScaldTide", d.EnableBoilingScaldTide);
            d.BoilingScaldHullDps = ReadFloat(dict, "BoilingScaldHullDps", d.BoilingScaldHullDps);

            d.EnableFlotsamAndGjallOvertime = ReadBool(dict, "EnableFlotsamAndGjallOvertime", d.EnableFlotsamAndGjallOvertime);
            d.FlotsamSpawnIntervalSec = ReadFloat(dict, "FlotsamSpawnIntervalSec", d.FlotsamSpawnIntervalSec);
            d.OvertimeGjallCount = ReadInt(dict, "OvertimeGjallCount", d.OvertimeGjallCount);

            d.EnableOdinWindSqualls = ReadBool(dict, "EnableOdinWindSqualls", d.EnableOdinWindSqualls);
            d.WindSquallIntervalSec = ReadFloat(dict, "WindSquallIntervalSec", d.WindSquallIntervalSec);
            d.WindSquallDurationSec = ReadFloat(dict, "WindSquallDurationSec", d.WindSquallDurationSec);
            d.WindSquallGaleIntensity = ReadFloat(dict, "WindSquallGaleIntensity", d.WindSquallGaleIntensity);

            return d;
        }

        private static void ApplySanitized(FloodBalanceData sanitized)
        {
            Action<FloodBalanceData> handlers;
            lock (SyncLock)
            {
                _current = sanitized;
                handlers = OnBalanceChanged;
            }

            if (handlers != null)
            {
                handlers(sanitized);
            }
        }

        private static void StartWatcher(string directory, string configRoot)
        {
            if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
            {
                return;
            }

            try
            {
                var watcher = new FileSystemWatcher(directory, BalanceFileName)
                {
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime | NotifyFilters.FileName
                };

                watcher.Changed += OnWatcherEvent;
                watcher.Created += OnWatcherEvent;
                watcher.Renamed += OnWatcherRenamed;
                watcher.EnableRaisingEvents = true;

                lock (SyncLock)
                {
                    _watcher = watcher;
                    _watchedConfigRoot = configRoot;
                }
            }
            catch
            {
                // Ignore watcher setup failures on restricted filesystems.
            }
        }

        private static void OnWatcherEvent(object sender, FileSystemEventArgs e)
        {
            ScheduleReload();
        }

        private static void OnWatcherRenamed(object sender, RenamedEventArgs e)
        {
            ScheduleReload();
        }

        private static void ScheduleReload()
        {
            lock (SyncLock)
            {
                long now = DateTime.UtcNow.Ticks;
                if (now < _ignoreWatcherUntilUtcTicks)
                {
                    return;
                }

                _reloadPending = true;
                _lastChangeUtcTicks = now;
            }
        }

        private static void WriteIntField(StringBuilder sb, string indent, string name, int value, bool trailingComma)
        {
            sb.Append(indent);
            MiniJson.WriteEscapedString(sb, name);
            sb.Append(": ");
            sb.Append(value.ToString(CultureInfo.InvariantCulture));
            if (trailingComma)
            {
                sb.Append(',');
            }

            sb.Append('\n');
        }

        private static void WriteFloatField(StringBuilder sb, string indent, string name, float value, bool trailingComma)
        {
            sb.Append(indent);
            MiniJson.WriteEscapedString(sb, name);
            sb.Append(": ");
            sb.Append(value.ToString("0.###", CultureInfo.InvariantCulture));
            if (trailingComma)
            {
                sb.Append(',');
            }

            sb.Append('\n');
        }

        private static void WriteBoolField(StringBuilder sb, string indent, string name, bool value, bool trailingComma)
        {
            sb.Append(indent);
            MiniJson.WriteEscapedString(sb, name);
            sb.Append(": ");
            sb.Append(value ? "true" : "false");
            if (trailingComma)
            {
                sb.Append(',');
            }

            sb.Append('\n');
        }

        private static bool ReadBool(Dictionary<string, object> dict, string key, bool fallback)
        {
            if (!TryGetCaseInsensitive(dict, key, out object raw) || raw == null)
            {
                return fallback;
            }

            if (raw is bool b) return b;
            if (raw is long l) return l != 0L;
            if (raw is int i) return i != 0;
            if (raw is double d) return Math.Abs(d) > 0.0001;
            if (raw is string s && bool.TryParse(s.Trim(), out bool parsed))
            {
                return parsed;
            }

            return fallback;
        }

        private static float ReadFloat(Dictionary<string, object> dict, string key, float fallback)
        {
            if (!TryGetCaseInsensitive(dict, key, out object raw) || raw == null)
            {
                return fallback;
            }

            if (raw is double d) return (float)d;
            if (raw is long l) return l;
            if (raw is int i) return i;
            if (raw is float f) return f;
            if (raw is string s && float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed))
            {
                return parsed;
            }

            return fallback;
        }

        private static int ReadInt(Dictionary<string, object> dict, string key, int fallback)
        {
            if (!TryGetCaseInsensitive(dict, key, out object raw) || raw == null)
            {
                return fallback;
            }

            if (raw is long l) return (int)Math.Max(int.MinValue, Math.Min(int.MaxValue, l));
            if (raw is int i) return i;
            if (raw is double d) return (int)Math.Round(d);
            if (raw is string s && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
            {
                return parsed;
            }

            return fallback;
        }

        private static bool TryGetCaseInsensitive(Dictionary<string, object> dict, string key, out object value)
        {
            if (dict.TryGetValue(key, out value))
            {
                return true;
            }

            foreach (KeyValuePair<string, object> kv in dict)
            {
                if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase))
                {
                    value = kv.Value;
                    return true;
                }
            }

            value = null;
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

        private static int ClampInt(int value, int min, int max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }

        /// <summary>
        /// Minimal, pure-C#, zero-dependency JSON parser and string escaper.
        /// </summary>
        internal static class MiniJson
        {
            public static bool TryParse(string json, out object result, out string error)
            {
                result = null;
                error = string.Empty;
                if (string.IsNullOrWhiteSpace(json))
                {
                    error = "JSON input is empty.";
                    return false;
                }

                var parser = new Parser(json);
                if (!parser.TryParseRoot(out result, out error))
                {
                    result = null;
                    return false;
                }

                return true;
            }

            public static void WriteEscapedString(StringBuilder sb, string value)
            {
                sb.Append('"');
                if (!string.IsNullOrEmpty(value))
                {
                    for (int i = 0; i < value.Length; i++)
                    {
                        char c = value[i];
                        switch (c)
                        {
                            case '"': sb.Append("\\\""); break;
                            case '\\': sb.Append("\\\\"); break;
                            case '\b': sb.Append("\\b"); break;
                            case '\f': sb.Append("\\f"); break;
                            case '\n': sb.Append("\\n"); break;
                            case '\r': sb.Append("\\r"); break;
                            case '\t': sb.Append("\\t"); break;
                            default:
                                if (c < 0x20)
                                {
                                    sb.Append("\\u");
                                    sb.Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                                }
                                else
                                {
                                    sb.Append(c);
                                }
                                break;
                        }
                    }
                }

                sb.Append('"');
            }

            private sealed class Parser
            {
                private readonly string _src;
                private int _pos;

                public Parser(string src)
                {
                    _src = src;
                    _pos = 0;
                    if (_src.Length > 0 && _src[0] == '\uFEFF')
                    {
                        _pos = 1;
                    }
                }

                public bool TryParseRoot(out object result, out string error)
                {
                    if (!TryParseValue(0, out result, out error))
                    {
                        return false;
                    }

                    if (!SkipWhitespaceAndComments(out error))
                    {
                        return false;
                    }

                    if (_pos < _src.Length)
                    {
                        error = $"Unexpected trailing token at index {_pos}.";
                        return false;
                    }

                    return true;
                }

                private bool TryParseValue(int depth, out object result, out string error)
                {
                    result = null;
                    if (depth > MaxJsonDepth)
                    {
                        error = "JSON nesting depth exceeded.";
                        return false;
                    }

                    if (!SkipWhitespaceAndComments(out error))
                    {
                        return false;
                    }

                    if (_pos >= _src.Length)
                    {
                        error = "Unexpected end of JSON input.";
                        return false;
                    }

                    char c = _src[_pos];
                    if (c == '{') return TryParseObject(depth + 1, out result, out error);
                    if (c == '[') return TryParseArray(depth + 1, out result, out error);
                    if (c == '"')
                    {
                        if (!TryParseString(out string s, out error)) return false;
                        result = s;
                        return true;
                    }

                    if (c == '-' || (c >= '0' && c <= '9'))
                    {
                        return TryParseNumber(out result, out error);
                    }

                    if (MatchLiteral("true"))
                    {
                        result = true;
                        return true;
                    }

                    if (MatchLiteral("false"))
                    {
                        result = false;
                        return true;
                    }

                    if (MatchLiteral("null"))
                    {
                        result = null;
                        return true;
                    }

                    error = $"Unexpected character '{c}' at index {_pos}.";
                    return false;
                }

                private bool TryParseObject(int depth, out object result, out string error)
                {
                    result = null;
                    _pos++; // '{'
                    var dict = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

                    if (!SkipWhitespaceAndComments(out error)) return false;

                    if (_pos < _src.Length && _src[_pos] == '}')
                    {
                        _pos++;
                        result = dict;
                        return true;
                    }

                    while (true)
                    {
                        if (!SkipWhitespaceAndComments(out error)) return false;

                        if (_pos >= _src.Length)
                        {
                            error = "Unterminated JSON object.";
                            return false;
                        }

                        if (_src[_pos] == '}')
                        {
                            _pos++;
                            result = dict;
                            return true;
                        }

                        if (_src[_pos] != '"')
                        {
                            error = $"Expected string key at index {_pos}.";
                            return false;
                        }

                        if (!TryParseString(out string key, out error)) return false;
                        if (!SkipWhitespaceAndComments(out error)) return false;

                        if (_pos >= _src.Length || _src[_pos] != ':')
                        {
                            error = $"Expected ':' after key '{key}' at index {_pos}.";
                            return false;
                        }

                        _pos++; // ':'
                        if (!TryParseValue(depth, out object val, out error)) return false;

                        if (!key.StartsWith("_comment", StringComparison.OrdinalIgnoreCase))
                        {
                            dict[key] = val;
                        }

                        if (!SkipWhitespaceAndComments(out error)) return false;

                        if (_pos >= _src.Length)
                        {
                            error = "Unterminated JSON object.";
                            return false;
                        }

                        if (_src[_pos] == ',')
                        {
                            _pos++;
                            continue;
                        }

                        if (_src[_pos] == '}')
                        {
                            _pos++;
                            result = dict;
                            return true;
                        }

                        error = $"Expected ',' or '}}' at index {_pos}.";
                        return false;
                    }
                }

                private bool TryParseArray(int depth, out object result, out string error)
                {
                    result = null;
                    _pos++; // '['
                    var list = new List<object>();

                    if (!SkipWhitespaceAndComments(out error)) return false;

                    if (_pos < _src.Length && _src[_pos] == ']')
                    {
                        _pos++;
                        result = list;
                        return true;
                    }

                    while (true)
                    {
                        if (!SkipWhitespaceAndComments(out error)) return false;

                        if (_pos >= _src.Length)
                        {
                            error = "Unterminated JSON array.";
                            return false;
                        }

                        if (_src[_pos] == ']')
                        {
                            _pos++;
                            result = list;
                            return true;
                        }

                        if (!TryParseValue(depth, out object elem, out error)) return false;
                        list.Add(elem);

                        if (!SkipWhitespaceAndComments(out error)) return false;

                        if (_pos >= _src.Length)
                        {
                            error = "Unterminated JSON array.";
                            return false;
                        }

                        if (_src[_pos] == ',')
                        {
                            _pos++;
                            continue;
                        }

                        if (_src[_pos] == ']')
                        {
                            _pos++;
                            result = list;
                            return true;
                        }

                        error = $"Expected ',' or ']' at index {_pos}.";
                        return false;
                    }
                }

                private bool TryParseString(out string result, out string error)
                {
                    result = string.Empty;
                    error = string.Empty;
                    _pos++; // '"'
                    var sb = new StringBuilder();

                    while (_pos < _src.Length)
                    {
                        char c = _src[_pos++];
                        if (c == '"')
                        {
                            result = sb.ToString();
                            return true;
                        }

                        if (c == '\\')
                        {
                            if (_pos >= _src.Length)
                            {
                                error = "Unterminated escape sequence in string.";
                                return false;
                            }

                            char esc = _src[_pos++];
                            switch (esc)
                            {
                                case '"': sb.Append('"'); break;
                                case '\\': sb.Append('\\'); break;
                                case '/': sb.Append('/'); break;
                                case 'b': sb.Append('\b'); break;
                                case 'f': sb.Append('\f'); break;
                                case 'n': sb.Append('\n'); break;
                                case 'r': sb.Append('\r'); break;
                                case 't': sb.Append('\t'); break;
                                case 'u':
                                    if (_pos + 4 > _src.Length)
                                    {
                                        error = "Incomplete \\uXXXX escape.";
                                        return false;
                                    }

                                    string hex = _src.Substring(_pos, 4);
                                    if (!int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int codeUnit))
                                    {
                                        error = $"Invalid \\u escape '\\u{hex}'.";
                                        return false;
                                    }

                                    sb.Append((char)codeUnit);
                                    _pos += 4;
                                    break;
                                default:
                                    error = $"Invalid escape character '\\{esc}'.";
                                    return false;
                            }
                        }
                        else if (c < 0x20)
                        {
                            error = $"Unescaped control character at index {_pos - 1}.";
                            return false;
                        }
                        else
                        {
                            sb.Append(c);
                        }
                    }

                    error = "Unterminated string literal.";
                    return false;
                }

                private bool TryParseNumber(out object result, out string error)
                {
                    result = null;
                    error = string.Empty;
                    int start = _pos;

                    if (_src[_pos] == '-')
                    {
                        _pos++;
                    }

                    if (_pos >= _src.Length || _src[_pos] < '0' || _src[_pos] > '9')
                    {
                        error = $"Invalid number at index {start}.";
                        return false;
                    }

                    while (_pos < _src.Length && _src[_pos] >= '0' && _src[_pos] <= '9')
                    {
                        _pos++;
                    }

                    bool isFloat = false;
                    if (_pos < _src.Length && _src[_pos] == '.')
                    {
                        isFloat = true;
                        _pos++;
                        if (_pos >= _src.Length || _src[_pos] < '0' || _src[_pos] > '9')
                        {
                            error = $"Invalid fractional number at index {start}.";
                            return false;
                        }

                        while (_pos < _src.Length && _src[_pos] >= '0' && _src[_pos] <= '9')
                        {
                            _pos++;
                        }
                    }

                    if (_pos < _src.Length && (_src[_pos] == 'e' || _src[_pos] == 'E'))
                    {
                        isFloat = true;
                        _pos++;
                        if (_pos < _src.Length && (_src[_pos] == '+' || _src[_pos] == '-'))
                        {
                            _pos++;
                        }

                        if (_pos >= _src.Length || _src[_pos] < '0' || _src[_pos] > '9')
                        {
                            error = $"Invalid exponent in number at index {start}.";
                            return false;
                        }

                        while (_pos < _src.Length && _src[_pos] >= '0' && _src[_pos] <= '9')
                        {
                            _pos++;
                        }
                    }

                    string token = _src.Substring(start, _pos - start);
                    if (!isFloat && long.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out long longVal))
                    {
                        result = longVal;
                        return true;
                    }

                    if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out double doubleVal))
                    {
                        result = doubleVal;
                        return true;
                    }

                    error = $"Malformed number '{token}' at index {start}.";
                    return false;
                }

                private bool MatchLiteral(string literal)
                {
                    if (_pos + literal.Length > _src.Length)
                    {
                        return false;
                    }

                    for (int i = 0; i < literal.Length; i++)
                    {
                        if (_src[_pos + i] != literal[i])
                        {
                            return false;
                        }
                    }

                    int next = _pos + literal.Length;
                    if (next < _src.Length && (char.IsLetterOrDigit(_src[next]) || _src[next] == '_'))
                    {
                        return false;
                    }

                    _pos = next;
                    return true;
                }

                private bool SkipWhitespaceAndComments(out string error)
                {
                    error = string.Empty;
                    while (_pos < _src.Length)
                    {
                        char c = _src[_pos];
                        if (c == ' ' || c == '\t' || c == '\r' || c == '\n')
                        {
                            _pos++;
                            continue;
                        }

                        if (c == '/' && _pos + 1 < _src.Length)
                        {
                            char next = _src[_pos + 1];
                            if (next == '/')
                            {
                                _pos += 2;
                                while (_pos < _src.Length && _src[_pos] != '\n' && _src[_pos] != '\r')
                                {
                                    _pos++;
                                }

                                continue;
                            }

                            if (next == '*')
                            {
                                _pos += 2;
                                bool closed = false;
                                while (_pos + 1 < _src.Length)
                                {
                                    if (_src[_pos] == '*' && _src[_pos + 1] == '/')
                                    {
                                        _pos += 2;
                                        closed = true;
                                        break;
                                    }

                                    _pos++;
                                }

                                if (!closed)
                                {
                                    error = "Unterminated /* block comment.";
                                    return false;
                                }

                                continue;
                            }
                        }

                        break;
                    }

                    return true;
                }
            }
        }
    }
}
