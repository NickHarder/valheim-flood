#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace ValheimFlood.Config
{
    /// <summary>
    /// Pure-C# named balance profile manager supporting built-in presets
    /// (classic_default, turbo_chaos, ironclad_siege) and custom saved profiles under
    /// BepInEx/config/ValheimFlood/profiles/&lt;name&gt;.json.
    /// </summary>
    public static class FloodProfileManager
    {
        public const int MaxProfileNameLength = 32;

        public static readonly string[] BuiltInPresetNames =
        {
            "classic_default",
            "turbo_chaos",
            "ironclad_siege"
        };

        public static string SanitizeProfileName(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return string.Empty;
            }

            var sb = new StringBuilder(MaxProfileNameLength);
            string trimmed = raw.Trim();
            for (int i = 0; i < trimmed.Length && sb.Length < MaxProfileNameLength; i++)
            {
                char c = trimmed[i];
                if ((c >= 'a' && c <= 'z') ||
                    (c >= 'A' && c <= 'Z') ||
                    (c >= '0' && c <= '9') ||
                    c == '_' ||
                    c == '-')
                {
                    sb.Append(c);
                }
            }

            return sb.ToString();
        }

        public static string GetProfilesDirectory(string configRoot = null)
        {
            return Path.Combine(FloodBalanceConfig.ResolveConfigRoot(configRoot), "ValheimFlood", "profiles");
        }

        public static bool IsBuiltInPreset(string name)
        {
            return GetBuiltInPreset(name) != null;
        }

        public static FloodBalanceData GetBuiltInPreset(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return null;
            }

            string clean = SanitizeProfileName(name).ToLowerInvariant();
            switch (clean)
            {
                case "classic_default":
                    return FloodBalanceConfig.Sanitize(new FloodBalanceData());

                case "turbo_chaos":
                    return FloodBalanceConfig.Sanitize(new FloodBalanceData
                    {
                        BuildDurationSec = 45f,
                        TeamBuildDurationSec = 55f,
                        FloodRiseDurationSec = 8f,
                        FightDurationSec = 120f,
                        DrakkarPrepDurationSec = 12f,
                        DrakkarFightDurationSec = 210f,
                        RoundEndDurationSec = 10f,
                        WaterHazardDps = 40f,
                        BasaltPadLifetimeSec = 6f,
                        BasaltBombCooldownSec = 12f,
                        PlankRepairDurationSec = 1.8f,
                        PlankRepairCooldownSec = 10f,
                        PlankRepairHullFraction = 0.15f,
                        PlankRepairRudderFraction = 0.25f,
                        PowderKegHullDamageFraction = 0.45f,
                        DrakkarHullHp = 1800f,
                        DrakkarMastStageHp = 450f,
                        DrakkarRudderHp = 320f,
                        DrakkarKegHp = 150f,
                        KarveHullHp = 950f,
                        KarveMastStageHp = 260f,
                        KarveRudderHp = 200f,
                        KarveKegHp = 120f,
                        StartingGold = 800,
                        DamagePerGold = 2,
                        SurvivalGoldAmount = 25,
                        SurvivalGoldIntervalSec = 8f,
                        RoundWinBonus = 300,
                        ParticipationFloorThreshold = 300,
                        ParticipationFloorBonus = 125,
                        MaxPiecesPerTeam = 60,
                        RoundsPerMatch = 3,
                        CatapultReloadSec = 3.5f,
                        BotFireIntervalSec = 2.0f
                    });

                case "ironclad_siege":
                    return FloodBalanceConfig.Sanitize(new FloodBalanceData
                    {
                        BuildDurationSec = 135f,
                        TeamBuildDurationSec = 150f,
                        FloodRiseDurationSec = 18f,
                        FightDurationSec = 240f,
                        DrakkarPrepDurationSec = 25f,
                        DrakkarFightDurationSec = 360f,
                        RoundEndDurationSec = 15f,
                        WaterHazardDps = 22f,
                        BasaltPadLifetimeSec = 10f,
                        BasaltBombCooldownSec = 18f,
                        PlankRepairDurationSec = 3.0f,
                        PlankRepairCooldownSec = 14f,
                        PlankRepairHullFraction = 0.14f,
                        PlankRepairRudderFraction = 0.25f,
                        PowderKegHullDamageFraction = 0.50f,
                        DrakkarHullHp = 3800f,
                        DrakkarMastStageHp = 900f,
                        DrakkarRudderHp = 650f,
                        DrakkarKegHp = 280f,
                        KarveHullHp = 1900f,
                        KarveMastStageHp = 520f,
                        KarveRudderHp = 380f,
                        KarveKegHp = 200f,
                        StartingGold = 1000,
                        DamagePerGold = 3,
                        SurvivalGoldAmount = 20,
                        SurvivalGoldIntervalSec = 10f,
                        RoundWinBonus = 250,
                        ParticipationFloorThreshold = 350,
                        ParticipationFloorBonus = 125,
                        MaxPiecesPerTeam = 90,
                        RoundsPerMatch = 5,
                        CatapultReloadSec = 5.0f,
                        BotFireIntervalSec = 2.8f
                    });

                default:
                    return null;
            }
        }

        public static List<string> ListProfiles(string configRoot = null)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var result = new List<string>();

            for (int i = 0; i < BuiltInPresetNames.Length; i++)
            {
                if (seen.Add(BuiltInPresetNames[i]))
                {
                    result.Add(BuiltInPresetNames[i]);
                }
            }

            string dir = GetProfilesDirectory(configRoot);
            if (Directory.Exists(dir))
            {
                try
                {
                    string[] files = Directory.GetFiles(dir, "*.json", SearchOption.TopDirectoryOnly);
                    for (int i = 0; i < files.Length; i++)
                    {
                        string baseName = Path.GetFileNameWithoutExtension(files[i]);
                        if (!string.IsNullOrWhiteSpace(baseName) && seen.Add(baseName))
                        {
                            result.Add(baseName);
                        }
                    }
                }
                catch
                {
                    // Ignore directory enumeration failures.
                }
            }

            result.Sort(StringComparer.OrdinalIgnoreCase);
            return result;
        }

        public static bool SaveProfile(
            string rawName,
            FloodBalanceData balance,
            out string feedback,
            string configRoot = null)
        {
            string name = SanitizeProfileName(rawName);
            if (string.IsNullOrEmpty(name))
            {
                feedback = "Invalid profile name. Use 1-32 characters from [a-zA-Z0-9_-].";
                return false;
            }

            string dir = GetProfilesDirectory(configRoot);
            string filePath = Path.Combine(dir, name + ".json");

            try
            {
                Directory.CreateDirectory(dir);
                string json = SerializeProfile(name, FloodBalanceConfig.Sanitize(balance ?? new FloodBalanceData()));
                File.WriteAllText(filePath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                feedback = $"Saved profile '{name}'.";
                return true;
            }
            catch (Exception ex)
            {
                feedback = $"Failed to save profile '{name}': {ex.Message}";
                return false;
            }
        }

        public static bool TryLoadProfile(
            string rawName,
            out FloodBalanceData balance,
            out string feedback,
            string configRoot = null)
        {
            balance = new FloodBalanceData();

            string name = SanitizeProfileName(rawName);
            if (string.IsNullOrEmpty(name))
            {
                feedback = "Invalid profile name. Use 1-32 characters from [a-zA-Z0-9_-].";
                return false;
            }

            string filePath = Path.Combine(GetProfilesDirectory(configRoot), name + ".json");
            if (File.Exists(filePath))
            {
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
                    feedback = $"Failed to read profile '{name}': {ex.Message}";
                    return false;
                }

                if (!FloodBalanceConfig.MiniJson.TryParse(json, out object parsed, out string parseError))
                {
                    feedback = $"Invalid JSON in profile '{name}': {parseError}";
                    return false;
                }

                if (!(parsed is Dictionary<string, object> root))
                {
                    feedback = $"Profile '{name}' root must be a JSON object.";
                    return false;
                }

                if (root.TryGetValue("Balance", out object balanceObj) &&
                    balanceObj is Dictionary<string, object> balanceDict)
                {
                    balance = FloodBalanceConfig.Sanitize(
                        FloodBalanceConfig.PopulateBalanceDataFromJsonObject(balanceDict));
                }
                else
                {
                    balance = FloodBalanceConfig.Sanitize(
                        FloodBalanceConfig.PopulateBalanceDataFromJsonObject(root));
                }

                feedback = $"Loaded profile '{name}'.";
                return true;
            }

            FloodBalanceData preset = GetBuiltInPreset(name);
            if (preset != null)
            {
                balance = preset;
                feedback = $"Loaded built-in preset '{name.ToLowerInvariant()}'.";
                return true;
            }

            feedback = $"Profile '{name}' does not exist.";
            return false;
        }

        public static bool DeleteProfile(string rawName, out string feedback, string configRoot = null)
        {
            string name = SanitizeProfileName(rawName);
            if (string.IsNullOrEmpty(name))
            {
                feedback = "Invalid profile name. Use 1-32 characters from [a-zA-Z0-9_-].";
                return false;
            }

            string filePath = Path.Combine(GetProfilesDirectory(configRoot), name + ".json");
            if (!File.Exists(filePath))
            {
                feedback = $"Saved profile '{name}' does not exist.";
                return false;
            }

            try
            {
                File.Delete(filePath);
                feedback = $"Deleted profile '{name}'.";
                return true;
            }
            catch (Exception ex)
            {
                feedback = $"Failed to delete profile '{name}': {ex.Message}";
                return false;
            }
        }

        private static string SerializeProfile(string name, FloodBalanceData balance)
        {
            var sb = new StringBuilder(2048);
            sb.Append("{\n");
            sb.Append("  \"SchemaVersion\": 1,\n");
            sb.Append("  \"Name\": ");
            FloodBalanceConfig.MiniJson.WriteEscapedString(sb, name);
            sb.Append(",\n");
            sb.Append("  \"SavedUtc\": ");
            FloodBalanceConfig.MiniJson.WriteEscapedString(sb, DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            sb.Append(",\n");
            sb.Append("  \"Balance\": ");
            FloodBalanceConfig.WriteBalanceObject(sb, balance, indentLevel: 1);
            sb.Append("\n}\n");
            return sb.ToString();
        }
    }
}
