#nullable disable
using System;
using System.Collections.Generic;
using HarmonyLib;
using Jotunn.Managers;
using UnityEngine;
using ValheimFlood.Arena;
using ValheimFlood.Combat;
using ValheimFlood.Config;
using ValheimFlood.Core;
using ValheimFlood.Match;

namespace ValheimFlood.UI
{
    /// <summary>
    /// IMGUI match HUD overlay + [O] Scoreboard + Remote Phase Banners + MatchOver Podium Superlatives
    /// + EnemyHud.UpdateHuds Harmony patch.
    /// Completely dormant when FloodStateMachine.IsMatchActive is false and strictly guarded
    /// behind !GUIManager.IsHeadless() so dedicated Linux servers allocate zero GUI resources.
    /// Uses dirty-checked cached strings and static GUILayoutOption arrays for near-zero per-frame GC.
    /// </summary>
    [HarmonyPatch]
    public static class FloodHudOverlay
    {
        private const int MaxPodiumAwards = 5;

        // Cached static GUILayoutOption instances for near-zero-GC IMGUI calls
        private static readonly GUILayoutOption[] OptLabelAuto = Array.Empty<GUILayoutOption>();
        private static readonly GUILayoutOption[] OptWidth200 = { GUILayout.Width(200f) };
        private static readonly GUILayoutOption[] OptWidth160 = { GUILayout.Width(160f) };
        private static readonly GUILayoutOption[] OptHeight24 = { GUILayout.Height(24f) };

        private static bool _initialized;
        private static bool _scoreboardOpen;

        private static string _toastMessage = string.Empty;
        private static string _cachedToastFormatted = string.Empty;
        private static float _toastUntilTime;

        // Cached IMGUI textures & styles
        private static bool _stylesReady;
        private static Texture2D _panelBgTex;
        private static Texture2D _bannerBgTex;
        private static Texture2D _podiumCardTex;
        private static Texture2D _barBgTex;
        private static Texture2D _barWaterTex;
        private static Texture2D _barGreenTex;
        private static Texture2D _barRedTex;
        private static Texture2D _barGoldTex;
        private static Texture2D _vignetteTex;

        private static GUIStyle _panelStyle;
        private static GUIStyle _bannerStyle;
        private static GUIStyle _podiumCardStyle;
        private static GUIStyle _topTitleStyle;
        private static GUIStyle _bannerTitleStyle;
        private static GUIStyle _bannerSubStyle;
        private static GUIStyle _podiumTitleStyle;
        private static GUIStyle _podiumChampStyle;
        private static GUIStyle _labelStyle;
        private static GUIStyle _subLabelStyle;
        private static GUIStyle _centerWarnStyle;
        private static GUIStyle _tableHeaderStyle;
        private static GUIStyle _tableCellStyle;

        // FL-5 Dirty-checked string cache: Top Phase / Timer / Water / Ready bar
        private static FloodGameMode _lastTopMode = (FloodGameMode)(-1);
        private static int _lastTopRound = -1;
        private static int _lastTopMaxRounds = -1;
        private static FloodPhase _lastTopPhase = (FloodPhase)(-1);
        private static int _lastTimerWholeSec = -1;
        private static string _cachedTopHeader = string.Empty;

        private static string _lastArenaLabel;
        private static int _lastLocalTeamId = -1;
        private static string _cachedArenaSubLine = string.Empty;

        private static int _lastWaterDeci = int.MinValue;
        private static int _lastFloodTargetDeci = int.MinValue;
        private static string _cachedWaterLevelLine = string.Empty;

        private static int _lastReadyCount = -1;
        private static int _lastLivingHumanCount = -1;
        private static string _cachedReadyLine = string.Empty;

        // FL-5 Dirty-checked string cache: 3-Second Newcomer Objective Strip
        private static FloodGameMode _lastObjectiveMode = (FloodGameMode)(-1);
        private static FloodPhase _lastObjectivePhase = (FloodPhase)(-1);
        private static string _cachedObjectiveCueLine = string.Empty;

        // FL-5 Dirty-checked string cache: Raft Buoyancy Panel
        private static int _lastBuoyPieces = -1;
        private static int _lastBuoyHulls = -1;
        private static int _lastBuoyComponents = -1;
        private static int _lastBuoyDeci = int.MinValue;
        private static int _lastWeightDeci = int.MinValue;
        private static int _lastNetDeci = int.MinValue;
        private static int _lastBuoyPct = -1;
        private static bool _lastBuoyAfloat;
        private static bool _buoyCacheValid;
        private static string _cachedBuoyStatusLine = string.Empty;
        private static string _cachedBuoyStatsLine = string.Empty;
        private static string _cachedBuoyPctLine = string.Empty;

        // FL-5 Dirty-checked string cache: Drakkar Fleet Panel (Red = 0, Blue = 1)
        private static readonly int[] LastShipHull = { int.MinValue, int.MinValue };
        private static readonly int[] LastShipHullMax = { int.MinValue, int.MinValue };
        private static readonly int[] LastShipMast = { int.MinValue, int.MinValue };
        private static readonly int[] LastShipRudderPct = { int.MinValue, int.MinValue };
        private static readonly bool[] LastShipKeg = { true, true };
        private static readonly bool[] ShipCacheValid = { false, false };
        private static readonly string[] CachedShipHeader = { string.Empty, string.Empty };
        private static readonly string[] CachedShipSub = { string.Empty, string.Empty };

        // FL-5 Dirty-checked string cache: Utility Bar
        private static KeyCode _lastUtilKey = KeyCode.None;
        private static FloodGameMode _lastUtilMode = (FloodGameMode)(-1);
        private static int _lastUtilCdDeci = int.MinValue;
        private static int _lastUtilBasaltCharges = -1;
        private static string _cachedUtilLine = string.Empty;

        private static int _lastRepairPct = -1;
        private static string _cachedRepairLine = string.Empty;

        // FL-5 Dirty-checked string cache: Gold Card
        private static FloodGameMode _lastGoldMode = (FloodGameMode)(-1);
        private static int _lastPersonalGold = int.MinValue;
        private static int _lastTeamGold = int.MinValue;
        private static string _cachedGoldLine = string.Empty;

        // FL-5 Dirty-checked string cache: Scoreboard Header
        private static FloodGameMode _lastSbMode = (FloodGameMode)(-1);
        private static int _lastSbRound = -1;
        private static int _lastSbMaxRounds = -1;
        private static string _cachedSbHeader = string.Empty;

        // FL-5 Dirty-checked cache: Remote Phase Banner
        private static FloodPhaseBannerData _lastBannerRef;
        private static string _cachedBannerTitle = string.Empty;
        private static string _cachedBannerSubtitle = string.Empty;
        private static Color _cachedBannerAccent = new Color(1.0f, 0.84f, 0.30f, 1f);

        // FL-5 Dirty-checked cache: MatchOver Podium Superlatives
        private static FloodMatchAwardsData _lastAwardsRef;
        private static string _cachedPodiumChampionLine = string.Empty;
        private static int _cachedPodiumCount;
        private static readonly string[] CachedPodiumTitles = new string[MaxPodiumAwards];
        private static readonly string[] CachedPodiumWinners = new string[MaxPodiumAwards];
        private static readonly string[] CachedPodiumMetrics = new string[MaxPodiumAwards];

        // RagnarokArmada Co-op Wave HUD State (dirty-checked zero-GC strings)
        public const byte ArmadaHazardSquall = 1 << 0;
        public const byte ArmadaHazardMaelstrom = 1 << 1;
        public const byte ArmadaHazardLeviathan = 1 << 2;

        public static int ArmadaWaveNumber { get; private set; }
        public static int ArmadaTotalWaves { get; private set; } = 5;
        public static string ArmadaWaveTitle { get; private set; } = string.Empty;
        public static int ArmadaEnemiesRemaining { get; private set; }
        public static float ArmadaWaveTimerSec { get; private set; }
        public static bool ArmadaIsIntermission { get; private set; }
        public static byte ArmadaActiveHazardsBitmask { get; private set; }
        public static float ArmadaFlagshipHullPct { get; private set; } = 1.0f;
        public static int ArmadaTotalKills { get; private set; }
        public static int ArmadaTotalRepairs { get; private set; }

        private static string _cachedArmadaBannerHeader = string.Empty;
        private static string _cachedArmadaBannerSub = string.Empty;
        private static string _cachedArmadaFlagshipHull = string.Empty;
        private static int _lastArmadaFlagshipHullPct = -1;

        public static bool IsScoreboardOpen => _scoreboardOpen;

        public static void UpdateArmadaWaveState(ArmadaWaveSyncData data)
        {
            if (data == null)
            {
                ResetArmadaWaveState();
                return;
            }

            UpdateArmadaWaveState(
                data.WaveNumber,
                data.TotalWaves,
                data.WaveTitle,
                data.EnemiesRemaining,
                data.WaveTimerSec,
                data.IsIntermission,
                data.ActiveHazardsBitmask,
                data.FlagshipHullPct,
                data.TotalKills,
                data.TotalRepairs);
        }

        public static void UpdateArmadaWaveState(
            int waveNumber,
            int totalWaves,
            string waveTitle,
            int enemiesRemaining,
            float waveTimerSec,
            bool isIntermission,
            byte activeHazardsBitmask,
            float flagshipHullPct,
            int totalKills,
            int totalRepairs)
        {
            ArmadaWaveNumber = Math.Max(0, waveNumber);
            ArmadaTotalWaves = Math.Max(1, totalWaves);
            ArmadaWaveTitle = waveTitle ?? string.Empty;
            ArmadaEnemiesRemaining = Math.Max(0, enemiesRemaining);
            ArmadaWaveTimerSec = Mathf.Max(0f, waveTimerSec);
            ArmadaIsIntermission = isIntermission;
            ArmadaActiveHazardsBitmask = activeHazardsBitmask;
            ArmadaFlagshipHullPct = Mathf.Clamp01(flagshipHullPct);
            ArmadaTotalKills = Math.Max(0, totalKills);
            ArmadaTotalRepairs = Math.Max(0, totalRepairs);

            string titlePart = string.IsNullOrWhiteSpace(ArmadaWaveTitle)
                ? $"WAVE {Math.Max(1, ArmadaWaveNumber)}/{ArmadaTotalWaves}"
                : ArmadaWaveTitle.ToUpperInvariant();
            string statusTag = ArmadaIsIntermission
                ? $"<color=#72FF8C>INTERMISSION ({Mathf.CeilToInt(ArmadaWaveTimerSec)}s)</color>"
                : $"<color=#FF7866>ENEMIES: {ArmadaEnemiesRemaining}</color>";

            _cachedArmadaBannerHeader =
                $"<color=#FFD466><b>RAGNAROK ARMADA — WAVE {Math.Max(1, ArmadaWaveNumber)}/{ArmadaTotalWaves}: {titlePart}</b></color>";
            _cachedArmadaBannerSub =
                $"{statusTag}  |  <color=#FFE066>Kills: {ArmadaTotalKills}</color>  |  <color=#8AE6FF>Repairs: {ArmadaTotalRepairs}</color>";
        }

        public static void ResetArmadaWaveState()
        {
            ArmadaWaveNumber = 0;
            ArmadaTotalWaves = 5;
            ArmadaWaveTitle = string.Empty;
            ArmadaEnemiesRemaining = 0;
            ArmadaWaveTimerSec = 0f;
            ArmadaIsIntermission = false;
            ArmadaActiveHazardsBitmask = 0;
            ArmadaFlagshipHullPct = 1.0f;
            ArmadaTotalKills = 0;
            ArmadaTotalRepairs = 0;
            _cachedArmadaBannerHeader = string.Empty;
            _cachedArmadaBannerSub = string.Empty;
            _cachedArmadaFlagshipHull = string.Empty;
            _lastArmadaFlagshipHullPct = -1;
        }

        public static void Initialize()
        {
            if (GUIManager.IsHeadless() || _initialized)
            {
                return;
            }

            _initialized = true;
            FloodRpcBus.OnArmadaWaveSyncClient += UpdateArmadaWaveState;
        }

        public static void Dispose()
        {
            FloodRpcBus.OnArmadaWaveSyncClient -= UpdateArmadaWaveState;
            _initialized = false;
            _scoreboardOpen = false;
            _toastMessage = string.Empty;
            _cachedToastFormatted = string.Empty;
            ResetStringCaches();
            ResetArmadaWaveState();
            FloodIconAtlas.Dispose();
            DestroyTex(ref _panelBgTex);
            DestroyTex(ref _bannerBgTex);
            DestroyTex(ref _podiumCardTex);
            DestroyTex(ref _barBgTex);
            DestroyTex(ref _barWaterTex);
            DestroyTex(ref _barGreenTex);
            DestroyTex(ref _barRedTex);
            DestroyTex(ref _barGoldTex);
            DestroyTex(ref _vignetteTex);
            _stylesReady = false;
        }

        public static void ToggleScoreboard()
        {
            if (GUIManager.IsHeadless())
            {
                return;
            }

            _scoreboardOpen = !_scoreboardOpen;
        }

        public static void ShowToast(string message, float durationSec = 3.5f)
        {
            if (GUIManager.IsHeadless() || string.IsNullOrEmpty(message))
            {
                return;
            }

            _toastMessage = message;
            _cachedToastFormatted = "<color=#FFE080><b>" + message + "</b></color>";
            _toastUntilTime = Time.unscaledTime + Mathf.Max(0.5f, durationSec);
        }

        public static bool IsExternalUiCapturingInput()
        {
            if (Chat.instance != null && Chat.instance.HasFocus())
            {
                return true;
            }

            if (global::Console.IsVisible() ||
                TextInput.IsVisible() ||
                Minimap.IsOpen() ||
                Menu.IsVisible())
            {
                return true;
            }

            return false;
        }

        public static void UpdateInput()
        {
            if (GUIManager.IsHeadless())
            {
                return;
            }

            // Input & cursor hygiene: release modal input locks cleanly on disconnect or when Pause Menu / Minimap opens
            if (ZNet.instance == null || Player.m_localPlayer == null || Menu.IsVisible() || Minimap.IsOpen())
            {
                if (FloodHostMenuModal.IsOpen)
                {
                    FloodHostMenuModal.Close();
                }

                if (FloodShopModal.IsOpen)
                {
                    FloodShopModal.Close();
                }

                if (_scoreboardOpen && (ZNet.instance == null || Player.m_localPlayer == null || Menu.IsVisible()))
                {
                    _scoreboardOpen = false;
                }

                return;
            }

            if (IsExternalUiCapturingInput())
            {
                return;
            }

            if (_scoreboardOpen && Input.GetKeyDown(KeyCode.Escape))
            {
                _scoreboardOpen = false;
            }
        }

        internal static Matrix4x4 BeginGuiScale(out float vw, out float vh)
        {
            float uiScale = FloodConfig.UiScale != null ? FloodConfig.UiScale.Value : 1.0f;
            float scale = Mathf.Clamp((Screen.height / 1080f) * uiScale, 0.80f, 2.25f);
            vw = Screen.width / scale;
            vh = Screen.height / scale;
            Matrix4x4 prev = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(scale, scale, 1f));
            return prev;
        }

        internal static void EndGuiScale(Matrix4x4 prev)
        {
            GUI.matrix = prev;
        }

        public static void OnGuiDraw()
        {
            if (GUIManager.IsHeadless() || !FloodStateMachine.IsMatchActive || Player.m_localPlayer == null)
            {
                return;
            }

            EnsureStyles();

            Matrix4x4 prevMatrix = BeginGuiScale(out float vw, out float vh);
            try
            {
                // 1. Icy water hazard vignette when submerged
                if (FloodStateMachine.IsLocalSubmerged)
                {
                    DrawSubmergedVignette(vw, vh);
                }

                // 2. Top Phase / Timer / WaterY / Ready Bar (+ RagnarokArmada Wave Banner + Newcomer Objective Cue)
                float topStackBottom = DrawTopPhaseAndWaterBar(vw);
                if (FloodStateMachine.CurrentMode == FloodGameMode.RagnarokArmada)
                {
                    topStackBottom = DrawRagnarokArmadaWaveBanner(vw, topStackBottom);
                }

                float objectiveBottom = DrawPhaseObjectiveCueStrip(vw, topStackBottom);

                // 3. Tactical Status Panel (Drakkar Fleet / Armada Flagship / Raft Buoyancy)
                if (FloodStateMachine.CurrentMode == FloodGameMode.DrakkarWars)
                {
                    DrawDrakkarFleetPanel();
                }
                else if (FloodStateMachine.CurrentMode == FloodGameMode.RagnarokArmada)
                {
                    DrawArmadaFlagshipPanel();
                }
                else
                {
                    DrawRaftBuoyancyPanel();
                }

                // 4. Bottom-Center [P] Utility Bar & Repair Channel Progress
                DrawUtilityBar(vw, vh);

                // 5. Bottom-Right Gold & Quick Hotkey Card
                DrawGoldAndHotkeysCard(vw, vh);

                // 6. Event Toast Banner
                if (!string.IsNullOrEmpty(_toastMessage) && Time.unscaledTime <= _toastUntilTime)
                {
                    float toastW = 540f;
                    float toastX = (vw - toastW) * 0.5f;
                    float toastY = objectiveBottom + 6f;
                    GUI.Box(new Rect(toastX, toastY, toastW, 34f), GUIContent.none, _panelStyle);
                    GUI.Label(new Rect(toastX + 8f, toastY + 6f, toastW - 16f, 24f), _cachedToastFormatted, _centerWarnStyle);
                }

                // 7. 3.5s Remote Phase Banner (with fade-out)
                if (FloodStateMachine.ActivePhaseBanner != null && FloodStateMachine.ActivePhaseBannerRemainingSec > 0f)
                {
                    DrawRemotePhaseBanner(
                        FloodStateMachine.ActivePhaseBanner,
                        FloodStateMachine.ActivePhaseBannerRemainingSec,
                        vw,
                        vh,
                        objectiveBottom + 12f);
                }

                // 8. MatchOver Podium Superlatives Card
                if (FloodStateMachine.CurrentPhase == FloodPhase.MatchOver &&
                    FloodStateMachine.LatestMatchAwards != null &&
                    !_scoreboardOpen)
                {
                    DrawMatchOverPodium(FloodStateMachine.LatestMatchAwards, vw, vh);
                }

                // 9. [O] Scoreboard Overlay (suppressed when Console/Chat/TextInput/Minimap/Menu active)
                if (_scoreboardOpen && !IsExternalUiCapturingInput())
                {
                    DrawScoreboardOverlay(vw, vh);
                }
            }
            finally
            {
                EndGuiScale(prevMatrix);
            }
        }

        // -----------------------------------------------------------------
        // HUD Sections (FL-5 Dirty-Checked Zero-GC String Caching)
        // -----------------------------------------------------------------

        private static float DrawTopPhaseAndWaterBar(float vw)
        {
            FloodGameMode mode = FloodStateMachine.CurrentMode;
            FloodPhase phase = FloodStateMachine.CurrentPhase;
            bool isBuild = phase == FloodPhase.Build;
            bool isWarship = mode == FloodGameMode.DrakkarWars || mode == FloodGameMode.RagnarokArmada;

            float w = 510f;
            float h = isWarship ? 58f : 76f;
            if (isBuild)
            {
                h += 22f;
            }

            float x = (vw - w) * 0.5f;
            float y = 12f;

            GUI.Box(new Rect(x, y, w, h), GUIContent.none, _panelStyle);
            FloodIconAtlas.DrawIcon(new Rect(x + 10f, y + 7f, 22f, 22f), FloodIconAtlas.GetModeKey(mode));

            int round = FloodStateMachine.CurrentRound;
            int maxRounds = Math.Max(1, FloodStateMachine.MaxRounds);
            int wholeSec = Mathf.Max(0, Mathf.FloorToInt(FloodStateMachine.PhaseRemainingSec));

            if (mode != _lastTopMode ||
                round != _lastTopRound ||
                maxRounds != _lastTopMaxRounds ||
                phase != _lastTopPhase ||
                wholeSec != _lastTimerWholeSec)
            {
                _lastTopMode = mode;
                _lastTopRound = round;
                _lastTopMaxRounds = maxRounds;
                _lastTopPhase = phase;
                _lastTimerWholeSec = wholeSec;

                int mins = wholeSec / 60;
                int secs = wholeSec % 60;
                _cachedTopHeader =
                    $"<color=#FFD466><b>{mode}</b></color>  |  " +
                    $"Round {round}/{maxRounds}  |  " +
                    $"<color=#8AE6FF><b>{phase}</b></color>  —  <b>{mins:00}:{secs:00}</b>";
            }

            GUI.Label(new Rect(x + 36f, y + 6f, w - 46f, 24f), _cachedTopHeader, _topTitleStyle);

            string arenaLabel = FloodStateMachine.ActiveArenaOrShipLabel ?? string.Empty;
            int teamId = Math.Max(1, FloodStateMachine.LocalTeamId);
            if (!string.Equals(arenaLabel, _lastArenaLabel, StringComparison.Ordinal) || teamId != _lastLocalTeamId)
            {
                _lastArenaLabel = arenaLabel;
                _lastLocalTeamId = teamId;
                _cachedArenaSubLine = mode == FloodGameMode.RagnarokArmada
                    ? $"<color=#C6CFD8>Co-op Flagship: <b>{arenaLabel}</b>  |  Allied Crew (Team #1)</color>"
                    : $"<color=#C6CFD8>Arena / Fleet: <b>{arenaLabel}</b>  |  Team #{teamId}</color>";
            }

            GUI.Label(new Rect(x + 10f, y + 30f, w - 20f, 20f), _cachedArenaSubLine, _subLabelStyle);

            float nextY = y + 52f;
            if (!isWarship)
            {
                float dryY = FloodBasinManager.DryWaterWorldY;
                float floodY = FloodBasinManager.FloodTargetWorldY;
                float currentY = DynamicWaterController.CurrentWaterY;
                float span = Mathf.Max(0.1f, floodY - dryY);
                float fill = Mathf.Clamp01((currentY - dryY) / span);

                int currentDeci = Mathf.RoundToInt(currentY * 10f);
                int floodDeci = Mathf.RoundToInt(floodY * 10f);
                if (currentDeci != _lastWaterDeci || floodDeci != _lastFloodTargetDeci)
                {
                    _lastWaterDeci = currentDeci;
                    _lastFloodTargetDeci = floodDeci;
                    _cachedWaterLevelLine =
                        $"<b>Water Level: {currentDeci * 0.1f:F1}m</b>  (Target: {floodDeci * 0.1f:F1}m)";
                }

                Rect barRect = new Rect(x + 12f, nextY, w - 24f, 16f);
                DrawProgressBar(barRect, fill, _barWaterTex);
                GUI.Label(
                    new Rect(barRect.x + 6f, barRect.y - 1f, barRect.width - 12f, 18f),
                    _cachedWaterLevelLine,
                    _subLabelStyle);

                nextY += 20f;
            }

            if (isBuild)
            {
                int ready = Math.Max(0, FloodStateMachine.LocalReadyCount);
                int living = Math.Max(0, FloodStateMachine.LocalLivingHumanCount);
                if (ready != _lastReadyCount || living != _lastLivingHumanCount)
                {
                    _lastReadyCount = ready;
                    _lastLivingHumanCount = living;
                    _cachedReadyLine =
                        $"<color=#9CFFAE><b>Ready: {ready}/{living}</b></color> <color=#C6CFD8>(/flood ready to skip Build)</color>";
                }

                GUI.Label(new Rect(x + 10f, nextY, w - 20f, 20f), _cachedReadyLine, _centerWarnStyle);
            }

            return y + h;
        }

        private static float DrawPhaseObjectiveCueStrip(float vw, float topStackBottom)
        {
            FloodGameMode mode = FloodStateMachine.CurrentMode;
            FloodPhase phase = FloodStateMachine.CurrentPhase;
            if (mode != _lastObjectiveMode || phase != _lastObjectivePhase)
            {
                _lastObjectiveMode = mode;
                _lastObjectivePhase = phase;
                string cue = FloodHudObjectiveHelper.FormatPhaseObjectiveCue(mode, phase);
                _cachedObjectiveCueLine = $"<color=#E6F4FF><b>{cue}</b></color>";
            }

            if (string.IsNullOrEmpty(_cachedObjectiveCueLine))
            {
                return topStackBottom;
            }

            float w = Mathf.Clamp(vw - 700f, 510f, 760f);
            float h = 24f;
            float x = (vw - w) * 0.5f;
            float y = topStackBottom + 4f;

            GUI.Box(new Rect(x, y, w, h), GUIContent.none, _panelStyle);
            GUI.Label(new Rect(x + 10f, y + 2f, w - 20f, 20f), _cachedObjectiveCueLine, _centerWarnStyle);
            return y + h;
        }

        private static void DrawRaftBuoyancyPanel()
        {
            float w = 276f;
            float h = 116f;
            float x = 16f;
            float y = 108f;

            GUI.Box(new Rect(x, y, w, h), GUIContent.none, _panelStyle);
            FloodIconAtlas.DrawIcon(new Rect(x + 10f, y + 7f, 20f, 20f), FloodIconAtlas.KeyHudBuoyancy);
            GUI.Label(new Rect(x + 34f, y + 8f, w - 44f, 20f), "<color=#FFD466><b>RAFT BUOYANCY MONITOR</b></color>", _labelStyle);

            TeamBuoyancySummary s = FloodStateMachine.LocalBuoyancy;
            if (s == null || s.PieceCount == 0)
            {
                GUI.Label(
                    new Rect(x + 10f, y + 34f, w - 20f, 64f),
                    "<color=#FFA94D><b>No raft pieces placed yet!</b></color>\nEquip Hammer and build Pine Decks / Corewood Pontoons inside your bay, or open <b>[N]</b> for Starter Rafts.",
                    _subLabelStyle);
                return;
            }

            float ratio = (s.TotalBuoyancy + s.TotalWeight) > 0.01f
                ? Mathf.Clamp01(s.TotalBuoyancy / (s.TotalBuoyancy + s.TotalWeight))
                : 0.5f;

            int buoyDeci = Mathf.RoundToInt(s.TotalBuoyancy * 10f);
            int weightDeci = Mathf.RoundToInt(s.TotalWeight * 10f);
            int netDeci = Mathf.RoundToInt(s.NetBuoyancy * 10f);
            int pct = Mathf.RoundToInt(ratio * 100f);

            if (!_buoyCacheValid ||
                s.PieceCount != _lastBuoyPieces ||
                s.HullCount != _lastBuoyHulls ||
                s.ComponentCount != _lastBuoyComponents ||
                buoyDeci != _lastBuoyDeci ||
                weightDeci != _lastWeightDeci ||
                netDeci != _lastNetDeci ||
                pct != _lastBuoyPct ||
                s.IsAfloat != _lastBuoyAfloat)
            {
                _buoyCacheValid = true;
                _lastBuoyPieces = s.PieceCount;
                _lastBuoyHulls = s.HullCount;
                _lastBuoyComponents = s.ComponentCount;
                _lastBuoyDeci = buoyDeci;
                _lastWeightDeci = weightDeci;
                _lastNetDeci = netDeci;
                _lastBuoyPct = pct;
                _lastBuoyAfloat = s.IsAfloat;

                string statusHex = s.IsAfloat ? "#72FF8C" : "#FF6458";
                string statusLabel = s.IsAfloat
                    ? "SEAWORTHY (AFLOAT)"
                    : (s.HullCount == 0 ? "WARNING: NO HULL!" : "WARNING: WILL SINK!");

                _cachedBuoyPctLine = $"<b>Buoyancy Ratio: {pct}%</b>";
                _cachedBuoyStatusLine = $"<color={statusHex}><b>{statusLabel}</b></color>";
                _cachedBuoyStatsLine =
                    $"Pieces: <b>{s.PieceCount}</b>  |  Hulls: <b>{s.HullCount}</b>  |  Islands: <b>{s.ComponentCount}</b>\n" +
                    $"Buoyancy: <b>+{buoyDeci * 0.1f:F1}</b>  |  Weight: <b>-{weightDeci * 0.1f:F1}</b>  (Net: <b>{netDeci * 0.1f:+0.0;-0.0;0.0}</b>)";
            }

            Texture2D fillTex = s.IsAfloat ? _barGreenTex : _barRedTex;
            Rect barRect = new Rect(x + 10f, y + 32f, w - 20f, 16f);
            DrawProgressBar(barRect, ratio, fillTex);
            GUI.Label(new Rect(barRect.x + 6f, barRect.y - 1f, barRect.width - 12f, 18f), _cachedBuoyPctLine, _subLabelStyle);

            GUI.Label(new Rect(x + 10f, y + 52f, w - 20f, 20f), _cachedBuoyStatusLine, _labelStyle);
            GUI.Label(new Rect(x + 10f, y + 74f, w - 20f, 34f), _cachedBuoyStatsLine, _subLabelStyle);
        }

        private static void DrawDrakkarFleetPanel()
        {
            float w = 324f;
            float h = 196f;
            float x = 16f;
            float y = 108f;

            GUI.Box(new Rect(x, y, w, h), GUIContent.none, _panelStyle);
            FloodIconAtlas.DrawIcon(new Rect(x + 10f, y + 7f, 20f, 20f), FloodIconAtlas.KeyModeDrakkarWars);
            GUI.Label(new Rect(x + 34f, y + 8f, w - 44f, 20f), "<color=#FFD466><b>DRAKKAR FLEET INTEGRITY (4-ZONE)</b></color>", _labelStyle);

            // Compact 4-zone badge strip (Hull, Mast, Rudder, Keg)
            DrawZoneLegendStrip(x + 10f, y + 30f);

            DrawSingleShipZoneBlock(0, new Rect(x + 10f, y + 52f, w - 20f, 66f), "RED RAVENS", "#FF6E64", DrakkarShipEngine.RedShipState);
            DrawSingleShipZoneBlock(1, new Rect(x + 10f, y + 124f, w - 20f, 66f), "BLUE WOLVES", "#6EC4FF", DrakkarShipEngine.BlueShipState);
        }

        private static float DrawRagnarokArmadaWaveBanner(float vw, float topBarBottom)
        {
            float w = 510f;
            bool hasHazards = ArmadaActiveHazardsBitmask != 0;
            float h = hasHazards ? 72f : 50f;
            float x = (vw - w) * 0.5f;
            float y = Mathf.Max(76f, topBarBottom + 4f);

            GUI.Box(new Rect(x, y, w, h), GUIContent.none, _panelStyle);
            FloodIconAtlas.DrawIcon(new Rect(x + 10f, y + 10f, 28f, 28f), FloodIconAtlas.KeyHudArmadaWave);

            string hdr = string.IsNullOrEmpty(_cachedArmadaBannerHeader)
                ? "<color=#FFD466><b>RAGNAROK ARMADA — PREPARING CO-OP WAVE 1/5</b></color>"
                : _cachedArmadaBannerHeader;
            string sub = string.IsNullOrEmpty(_cachedArmadaBannerSub)
                ? "<color=#C6CFD8>Station broadside catapults &amp; gear up via [N] Haldor Shop</color>"
                : _cachedArmadaBannerSub;

            GUI.Label(new Rect(x + 44f, y + 6f, w - 54f, 22f), hdr, _topTitleStyle);
            GUI.Label(new Rect(x + 44f, y + 27f, w - 54f, 20f), sub, _centerWarnStyle);

            if (hasHazards)
            {
                float px = x + 44f;
                float py = y + 49f;
                if ((ArmadaActiveHazardsBitmask & ArmadaHazardSquall) != 0)
                {
                    FloodIconAtlas.DrawIcon(new Rect(px, py, 16f, 16f), FloodIconAtlas.KeyTwistWindSqualls);
                    GUI.Label(new Rect(px + 20f, py - 1f, 84f, 18f), "<color=#8AE6FF><b>SQUALL</b></color>", _subLabelStyle);
                    px += 110f;
                }

                if ((ArmadaActiveHazardsBitmask & ArmadaHazardMaelstrom) != 0)
                {
                    FloodIconAtlas.DrawIcon(new Rect(px, py, 16f, 16f), FloodIconAtlas.KeyTwistMaelstrom);
                    GUI.Label(new Rect(px + 20f, py - 1f, 96f, 18f), "<color=#54C6FF><b>MAELSTROM</b></color>", _subLabelStyle);
                    px += 122f;
                }

                if ((ArmadaActiveHazardsBitmask & ArmadaHazardLeviathan) != 0)
                {
                    FloodIconAtlas.DrawIcon(new Rect(px, py, 16f, 16f), FloodIconAtlas.KeyTwistLeviathan);
                    GUI.Label(new Rect(px + 20f, py - 1f, 96f, 18f), "<color=#FFE066><b>LEVIATHAN</b></color>", _subLabelStyle);
                }
            }

            return y + h;
        }

        private static void DrawArmadaFlagshipPanel()
        {
            float w = 324f;
            float h = 132f;
            float x = 16f;
            float y = 108f;

            GUI.Box(new Rect(x, y, w, h), GUIContent.none, _panelStyle);
            FloodIconAtlas.DrawIcon(new Rect(x + 10f, y + 7f, 20f, 20f), FloodIconAtlas.KeyModeRagnarokArmada);
            GUI.Label(new Rect(x + 34f, y + 8f, w - 44f, 20f), "<color=#FFD466><b>CO-OP FLAGSHIP INTEGRITY</b></color>", _labelStyle);

            DrawZoneLegendStrip(x + 10f, y + 30f);

            ShipZoneState flagship = DrakkarShipEngine.RedShipState;
            if (flagship != null)
            {
                DrawSingleShipZoneBlock(0, new Rect(x + 10f, y + 52f, w - 20f, 68f), "ALLIED FLAGSHIP", "#72FF8C", flagship);
            }
            else
            {
                int pct = Mathf.RoundToInt(ArmadaFlagshipHullPct * 100f);
                if (pct != _lastArmadaFlagshipHullPct)
                {
                    _lastArmadaFlagshipHullPct = pct;
                    _cachedArmadaFlagshipHull = $"<color=#72FF8C><b>ALLIED FLAGSHIP</b></color>  —  Hull Integrity: <b>{pct}%</b>";
                }

                GUI.Label(new Rect(x + 10f, y + 54f, w - 20f, 20f), _cachedArmadaFlagshipHull, _subLabelStyle);
                DrawProgressBar(
                    new Rect(x + 10f, y + 76f, w - 20f, 16f),
                    ArmadaFlagshipHullPct,
                    ArmadaFlagshipHullPct > 0.35f ? _barGreenTex : _barRedTex);
                GUI.Label(
                    new Rect(x + 10f, y + 98f, w - 20f, 22f),
                    "<color=#C6CFD8>Press [P] to repair hull/mast/rudder</color>",
                    _subLabelStyle);
            }
        }

        private static void DrawZoneLegendStrip(float x, float y)
        {
            FloodIconAtlas.DrawIcon(new Rect(x, y, 16f, 16f), FloodIconAtlas.KeyHudDrakkarHull);
            GUI.Label(new Rect(x + 18f, y - 1f, 52f, 18f), "<color=#AEE8BA>Hull</color>", _subLabelStyle);

            FloodIconAtlas.DrawIcon(new Rect(x + 70f, y, 16f, 16f), FloodIconAtlas.KeyHudDrakkarMast);
            GUI.Label(new Rect(x + 88f, y - 1f, 54f, 18f), "<color=#F0E6C8>Mast</color>", _subLabelStyle);

            FloodIconAtlas.DrawIcon(new Rect(x + 142f, y, 16f, 16f), FloodIconAtlas.KeyHudDrakkarRudder);
            GUI.Label(new Rect(x + 160f, y - 1f, 66f, 18f), "<color=#9CE0FF>Rudder</color>", _subLabelStyle);

            FloodIconAtlas.DrawIcon(new Rect(x + 228f, y, 16f, 16f), FloodIconAtlas.KeyHudDrakkarKeg);
            GUI.Label(new Rect(x + 246f, y - 1f, 54f, 18f), "<color=#FF9E8A>Keg</color>", _subLabelStyle);
        }

        private static void DrawSingleShipZoneBlock(int slot, Rect rect, string fleetName, string hex, ShipZoneState state)
        {
            if (state == null)
            {
                GUI.Label(rect, slot == 0
                    ? "<color=#FF6E64><b>RED RAVENS</b></color>: Waiting for fleet sync..."
                    : "<color=#6EC4FF><b>BLUE WOLVES</b></color>: Waiting for fleet sync...", _subLabelStyle);
                return;
            }

            float hullFrac = state.HullMaxHp > 0f ? Mathf.Clamp01(state.HullHp / state.HullMaxHp) : 0f;
            int hullInt = Mathf.RoundToInt(state.HullHp);
            int hullMaxInt = Mathf.RoundToInt(state.HullMaxHp);
            int rudderPctInt = state.RudderMaxHp > 0f ? Mathf.RoundToInt((state.RudderHp / state.RudderMaxHp) * 100f) : 0;

            if (!ShipCacheValid[slot] ||
                hullInt != LastShipHull[slot] ||
                hullMaxInt != LastShipHullMax[slot] ||
                state.MastStagesRemaining != LastShipMast[slot] ||
                rudderPctInt != LastShipRudderPct[slot] ||
                state.PowderKegIntact != LastShipKeg[slot])
            {
                ShipCacheValid[slot] = true;
                LastShipHull[slot] = hullInt;
                LastShipHullMax[slot] = hullMaxInt;
                LastShipMast[slot] = state.MastStagesRemaining;
                LastShipRudderPct[slot] = rudderPctInt;
                LastShipKeg[slot] = state.PowderKegIntact;

                string kegTag = state.PowderKegIntact
                    ? "<color=#FFE066>KEG: INTACT</color>"
                    : "<color=#FF5850>KEG: DETONATED</color>";

                CachedShipHeader[slot] = $"<color={hex}><b>{fleetName}</b></color>  —  Hull: <b>{hullInt}/{hullMaxInt}</b>";
                CachedShipSub[slot] = $"Mast: <b>{state.MastStagesRemaining}/2</b>  |  Rudder: <b>{rudderPctInt}%</b>  |  {kegTag}";
            }

            GUI.Label(new Rect(rect.x, rect.y, rect.width, 18f), CachedShipHeader[slot], _subLabelStyle);

            DrawProgressBar(
                new Rect(rect.x, rect.y + 19f, rect.width, 14f),
                hullFrac,
                hullFrac > 0.35f ? _barGreenTex : _barRedTex);

            GUI.Label(new Rect(rect.x, rect.y + 36f, rect.width, 24f), CachedShipSub[slot], _subLabelStyle);
        }

        private static void DrawUtilityBar(float vw, float vh)
        {
            float repairProgress = FloodStateMachine.PlankRepairChannelProgress;
            float w = 290f;
            float h = repairProgress > 0.001f ? 70f : 48f;
            float x = (vw - w) * 0.5f;
            float y = vh - h - 18f;

            GUI.Box(new Rect(x, y, w, h), GUIContent.none, _panelStyle);

            KeyCode keyCode = FloodConfig.UtilityKey != null ? FloodConfig.UtilityKey.Value : KeyCode.P;
            FloodGameMode mode = FloodStateMachine.CurrentMode;
            bool isWarshipUtility = mode == FloodGameMode.DrakkarWars || mode == FloodGameMode.RagnarokArmada;
            float cd = FloodStateMachine.LocalUtilityCooldownRemaining;
            int cdDeci = cd > 0.05f ? Mathf.RoundToInt(cd * 10f) : 0;
            int charges = FloodStateMachine.LocalBasaltCharges;

            if (keyCode != _lastUtilKey ||
                mode != _lastUtilMode ||
                cdDeci != _lastUtilCdDeci ||
                charges != _lastUtilBasaltCharges)
            {
                _lastUtilKey = keyCode;
                _lastUtilMode = mode;
                _lastUtilCdDeci = cdDeci;
                _lastUtilBasaltCharges = charges;

                string keyName = keyCode.ToString();
                string cdStr = cdDeci > 0
                    ? $"<color=#FF8866>CD {cdDeci * 0.1f:F1}s</color>"
                    : "<color=#72FF8C>READY</color>";

                _cachedUtilLine = isWarshipUtility
                    ? $"<color=#FFD466><b>[{keyName}] Deck Plank Repair</b></color>  •  {cdStr}"
                    : $"<color=#FFD466><b>[{keyName}] Basalt Bomb</b></color>  (x{charges})  •  {cdStr}";
            }

            string utilIconKey = isWarshipUtility ? FloodIconAtlas.KeyHudPlankRepair : FloodIconAtlas.KeyShopBombLava;
            FloodIconAtlas.DrawIcon(new Rect(x + 10f, y + 10f, 24f, 24f), utilIconKey);

            if (isWarshipUtility)
            {
                GUI.Label(new Rect(x + 40f, y + 8f, w - 50f, 28f), _cachedUtilLine, _labelStyle);

                if (repairProgress > 0.001f)
                {
                    int repairPct = Mathf.RoundToInt(Mathf.Clamp01(repairProgress) * 100f);
                    if (repairPct != _lastRepairPct)
                    {
                        _lastRepairPct = repairPct;
                        _cachedRepairLine = $"<b>Repairing Planks... {repairPct}%</b>";
                    }

                    DrawProgressBar(new Rect(x + 12f, y + 40f, w - 24f, 18f), repairProgress, _barGoldTex);
                    GUI.Label(new Rect(x + 16f, y + 40f, w - 32f, 18f), _cachedRepairLine, _subLabelStyle);
                }
            }
            else
            {
                GUI.Label(new Rect(x + 40f, y + 10f, w - 50f, 28f), _cachedUtilLine, _labelStyle);
            }
        }

        private static void DrawGoldAndHotkeysCard(float vw, float vh)
        {
            float w = 246f;
            float h = 84f;
            float x = vw - w - 16f;
            float y = vh - h - 18f;

            GUI.Box(new Rect(x, y, w, h), GUIContent.none, _panelStyle);

            FloodGameMode mode = FloodStateMachine.CurrentMode;
            int personal = FloodStateMachine.LocalPersonalGold;
            int team = FloodStateMachine.LocalTeamGold;

            if (mode != _lastGoldMode || personal != _lastPersonalGold || team != _lastTeamGold)
            {
                _lastGoldMode = mode;
                _lastPersonalGold = personal;
                _lastTeamGold = team;

                _cachedGoldLine = (mode == FloodGameMode.TeamFlood || mode == FloodGameMode.RagnarokArmada)
                    ? $"<color=#FFE066><b>Gold: {personal}g</b></color>  <color=#66D9FF>(Team: {team}g)</color>"
                    : $"<color=#FFE066><b>Haldor Gold: {personal}g</b></color>";
            }

            FloodIconAtlas.DrawIcon(new Rect(x + 10f, y + 10f, 20f, 20f), FloodIconAtlas.KeyHudGold);
            GUI.Label(new Rect(x + 34f, y + 10f, w - 44f, 22f), _cachedGoldLine, _labelStyle);
            GUI.Label(
                new Rect(x + 10f, y + 36f, w - 20f, 40f),
                "<color=#C6CFD8>[N] Haldor Shop   |   [O] Scoreboard\n[F7] Host Menu   |   [P] Utility</color>",
                _subLabelStyle);
        }

        private static void DrawRemotePhaseBanner(FloodPhaseBannerData banner, float remainingSec, float vw, float vh, float minBannerY)
        {
            if (!ReferenceEquals(banner, _lastBannerRef))
            {
                _lastBannerRef = banner;
                string safeHex = string.IsNullOrWhiteSpace(banner.AccentHex) ? "#FFD700" : banner.AccentHex.Trim();
                if (!ColorUtility.TryParseHtmlString(safeHex, out Color parsed))
                {
                    parsed = new Color(1.0f, 0.84f, 0.30f, 1f);
                    safeHex = "#FFD700";
                }

                _cachedBannerAccent = parsed;
                _cachedBannerTitle = $"<color={safeHex}><b>{banner.Title ?? string.Empty}</b></color>";
                _cachedBannerSubtitle = $"<color=#E6EDF5>{banner.Subtitle ?? string.Empty}</color>";
            }

            float duration = banner.DurationSec > 0.25f ? banner.DurationSec : 3.5f;
            float elapsed = Mathf.Max(0f, duration - remainingSec);
            float fadeIn = Mathf.Clamp01(elapsed / 0.22f);
            float fadeOut = Mathf.Clamp01(remainingSec / 0.75f);
            float alpha = Mathf.Min(fadeIn, fadeOut);
            if (alpha <= 0.01f)
            {
                return;
            }

            float w = Mathf.Min(600f, vw - 48f);
            float h = string.IsNullOrEmpty(banner.Subtitle) ? 58f : 86f;
            float x = (vw - w) * 0.5f;
            float y = Mathf.Max(minBannerY, Mathf.Max(128f, vh * 0.21f));

            Color prevColor = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, alpha);
            GUI.Box(new Rect(x, y, w, h), GUIContent.none, _bannerStyle);

            Color stripe = _cachedBannerAccent;
            stripe.a = alpha * 0.95f;
            GUI.color = stripe;
            GUI.DrawTexture(new Rect(x, y, w, 3f), _vignetteTex);
            GUI.DrawTexture(new Rect(x, y + h - 3f, w, 3f), _vignetteTex);

            GUI.color = new Color(1f, 1f, 1f, alpha);
            GUI.Label(new Rect(x + 14f, y + 12f, w - 28f, 34f), _cachedBannerTitle, _bannerTitleStyle);
            if (!string.IsNullOrEmpty(banner.Subtitle))
            {
                GUI.Label(new Rect(x + 14f, y + 48f, w - 28f, 26f), _cachedBannerSubtitle, _bannerSubStyle);
            }

            GUI.color = prevColor;
        }

        private static void DrawMatchOverPodium(FloodMatchAwardsData awards, float vw, float vh)
        {
            if (!ReferenceEquals(awards, _lastAwardsRef))
            {
                _lastAwardsRef = awards;
                string champName = string.IsNullOrWhiteSpace(awards.ChampionName) ? "Champion" : awards.ChampionName;
                string winWord = awards.ChampionWins == 1 ? "Win" : "Wins";
                _cachedPodiumChampionLine =
                    $"<color=#FFE066><b>CHAMPION: {champName}</b></color>  <color=#C6CFD8>({awards.ChampionWins} Round {winWord})</color>";

                int count = 0;
                if (awards.Awards != null)
                {
                    int limit = Math.Min(awards.Awards.Count, MaxPodiumAwards);
                    for (int i = 0; i < limit; i++)
                    {
                        FloodMatchAwardEntry entry = awards.Awards[i];
                        if (entry == null)
                        {
                            continue;
                        }

                        CachedPodiumTitles[count] = "<color=#FFD466><b>" + (entry.AwardTitle ?? string.Empty) + "</b></color>";
                        CachedPodiumWinners[count] = "<b>" + (entry.WinnerName ?? "—") + "</b>";
                        CachedPodiumMetrics[count] = "<color=#9CE0FF>" + (entry.MetricText ?? string.Empty) + "</color>";
                        count++;
                    }
                }

                _cachedPodiumCount = count;
            }

            float w = Mathf.Min(640f, vw - 48f);
            float h = 122f + (_cachedPodiumCount * 36f);
            float x = (vw - w) * 0.5f;
            float y = Mathf.Max(128f, (vh - h) * 0.46f);

            GUI.Box(new Rect(x, y, w, h), GUIContent.none, _panelStyle);

            Color prev = GUI.color;
            GUI.color = new Color(1.0f, 0.82f, 0.28f, 0.95f);
            GUI.DrawTexture(new Rect(x, y, w, 3f), _vignetteTex);
            GUI.DrawTexture(new Rect(x, y + h - 3f, w, 3f), _vignetteTex);
            GUI.color = prev;

            GUILayout.BeginArea(new Rect(x + 14f, y + 10f, w - 28f, h - 20f));
            GUILayout.Label("<color=#FFD466><b>VALHEIM FLOOD — MATCH PODIUM &amp; SUPERLATIVES</b></color>", _podiumTitleStyle, OptLabelAuto);
            GUILayout.Space(4f);
            GUILayout.Label(_cachedPodiumChampionLine, _podiumChampStyle, OptLabelAuto);
            GUILayout.Space(8f);

            for (int i = 0; i < _cachedPodiumCount; i++)
            {
                GUILayout.BeginHorizontal(_podiumCardStyle, OptHeight24);
                GUILayout.Label(CachedPodiumTitles[i], _tableCellStyle, OptWidth200);
                GUILayout.Label(CachedPodiumWinners[i], _tableCellStyle, OptWidth160);
                GUILayout.FlexibleSpace();
                GUILayout.Label(CachedPodiumMetrics[i], _tableCellStyle, OptLabelAuto);
                GUILayout.EndHorizontal();
                GUILayout.Space(3f);
            }

            GUILayout.EndArea();
        }

        private static void DrawSubmergedVignette(float vw, float vh)
        {
            float pulse = 0.22f + (0.14f * Mathf.Abs(Mathf.Sin(Time.unscaledTime * 4.5f)));
            Color prev = GUI.color;
            GUI.color = new Color(0.25f, 0.72f, 1.0f, pulse);

            float border = 26f;
            GUI.DrawTexture(new Rect(0f, 0f, vw, border), _vignetteTex);
            GUI.DrawTexture(new Rect(0f, vh - border, vw, border), _vignetteTex);
            GUI.DrawTexture(new Rect(0f, border, border, vh - (border * 2f)), _vignetteTex);
            GUI.DrawTexture(new Rect(vw - border, border, border, vh - (border * 2f)), _vignetteTex);
            GUI.color = prev;

            float warnW = 420f;
            float warnX = (vw - warnW) * 0.5f;
            float warnY = vh - 120f;
            GUI.Box(new Rect(warnX, warnY, warnW, 34f), GUIContent.none, _panelStyle);
            GUI.Label(
                new Rect(warnX + 8f, warnY + 6f, warnW - 16f, 24f),
                "<color=#FF7868><b>FREEZING SERPENT WATER! Press [P] to throw Basalt Bomb!</b></color>",
                _centerWarnStyle);
        }

        private static void DrawScoreboardOverlay(float vw, float vh)
        {
            float w = Mathf.Min(680f, vw - 48f);
            float h = Mathf.Min(420f, vh - 96f);
            float x = (vw - w) * 0.5f;
            float y = (vh - h) * 0.5f;

            GUI.Box(new Rect(x, y, w, h), GUIContent.none, _panelStyle);

            FloodGameMode mode = FloodStateMachine.CurrentMode;
            int round = FloodStateMachine.CurrentRound;
            int maxRounds = Math.Max(1, FloodStateMachine.MaxRounds);
            if (mode != _lastSbMode || round != _lastSbRound || maxRounds != _lastSbMaxRounds)
            {
                _lastSbMode = mode;
                _lastSbRound = round;
                _lastSbMaxRounds = maxRounds;
                _cachedSbHeader =
                    $"<color=#FFD466><b>VALHEIM FLOOD SCOREBOARD [O]</b></color>  —  {mode} (Round {round}/{maxRounds})";
            }

            GUI.Label(new Rect(x + 14f, y + 10f, w - 28f, 26f), _cachedSbHeader, _topTitleStyle);

            float rowY = y + 46f;
            GUI.Label(new Rect(x + 14f, rowY, 210f, 22f), "<b>Viking</b>", _tableHeaderStyle);
            GUI.Label(new Rect(x + 228f, rowY, 70f, 22f), "<b>Team</b>", _tableHeaderStyle);
            GUI.Label(new Rect(x + 302f, rowY, 90f, 22f), "<b>Gold</b>", _tableHeaderStyle);
            GUI.Label(new Rect(x + 396f, rowY, 100f, 22f), "<b>Damage</b>", _tableHeaderStyle);
            GUI.Label(new Rect(x + 500f, rowY, 70f, 22f), "<b>Wins</b>", _tableHeaderStyle);
            GUI.Label(new Rect(x + 574f, rowY, 90f, 22f), "<b>State</b>", _tableHeaderStyle);

            rowY += 26f;
            List<ScoreboardRow> rows = FloodStateMachine.CachedScoreboard;
            if (rows.Count == 0)
            {
                GUI.Label(new Rect(x + 14f, rowY + 8f, w - 28f, 24f), "<color=#C0C8D0>Waiting for scoreboard sync...</color>", _tableCellStyle);
                return;
            }

            int maxRows = Mathf.Min(rows.Count, 12);
            for (int i = 0; i < maxRows; i++)
            {
                ScoreboardRow r = rows[i];
                GUI.Label(new Rect(x + 14f, rowY, 210f, 22f), r.DisplayName, _tableCellStyle);
                GUI.Label(new Rect(x + 228f, rowY, 70f, 22f), $"#{r.TeamId}", _tableCellStyle);
                GUI.Label(new Rect(x + 302f, rowY, 90f, 22f), $"<color=#FFE066>{r.Gold}g</color>", _tableCellStyle);
                GUI.Label(new Rect(x + 396f, rowY, 100f, 22f), $"{r.DamageDealt:F0}", _tableCellStyle);
                GUI.Label(new Rect(x + 500f, rowY, 70f, 22f), r.RoundsWon.ToString(), _tableCellStyle);
                GUI.Label(new Rect(x + 574f, rowY, 90f, 22f), r.IsAlive ? "<color=#72FF8C>Afloat</color>" : "<color=#FF7066>Sunk</color>", _tableCellStyle);
                rowY += 24f;
            }
        }

        private static void DrawProgressBar(Rect rect, float fill, Texture2D fillTex)
        {
            GUI.DrawTexture(rect, _barBgTex);
            float clamped = Mathf.Clamp01(fill);
            if (clamped > 0.001f)
            {
                GUI.DrawTexture(new Rect(rect.x, rect.y, rect.width * clamped, rect.height), fillTex);
            }
        }

        private static void ResetStringCaches()
        {
            _lastTopMode = (FloodGameMode)(-1);
            _lastTopRound = -1;
            _lastTopMaxRounds = -1;
            _lastTopPhase = (FloodPhase)(-1);
            _lastTimerWholeSec = -1;
            _cachedTopHeader = string.Empty;

            _lastArenaLabel = null;
            _lastLocalTeamId = -1;
            _cachedArenaSubLine = string.Empty;

            _lastWaterDeci = int.MinValue;
            _lastFloodTargetDeci = int.MinValue;
            _cachedWaterLevelLine = string.Empty;

            _lastReadyCount = -1;
            _lastLivingHumanCount = -1;
            _cachedReadyLine = string.Empty;

            _lastObjectiveMode = (FloodGameMode)(-1);
            _lastObjectivePhase = (FloodPhase)(-1);
            _cachedObjectiveCueLine = string.Empty;

            _buoyCacheValid = false;
            _lastBuoyPieces = -1;
            _lastBuoyHulls = -1;
            _lastBuoyComponents = -1;
            _lastBuoyDeci = int.MinValue;
            _lastWeightDeci = int.MinValue;
            _lastNetDeci = int.MinValue;
            _lastBuoyPct = -1;
            _cachedBuoyStatusLine = string.Empty;
            _cachedBuoyStatsLine = string.Empty;
            _cachedBuoyPctLine = string.Empty;

            for (int i = 0; i < 2; i++)
            {
                ShipCacheValid[i] = false;
                LastShipHull[i] = int.MinValue;
                LastShipHullMax[i] = int.MinValue;
                LastShipMast[i] = int.MinValue;
                LastShipRudderPct[i] = int.MinValue;
                CachedShipHeader[i] = string.Empty;
                CachedShipSub[i] = string.Empty;
            }

            _lastUtilKey = KeyCode.None;
            _lastUtilMode = (FloodGameMode)(-1);
            _lastUtilCdDeci = int.MinValue;
            _lastUtilBasaltCharges = -1;
            _cachedUtilLine = string.Empty;

            _lastRepairPct = -1;
            _cachedRepairLine = string.Empty;

            _lastGoldMode = (FloodGameMode)(-1);
            _lastPersonalGold = int.MinValue;
            _lastTeamGold = int.MinValue;
            _cachedGoldLine = string.Empty;

            _lastSbMode = (FloodGameMode)(-1);
            _lastSbRound = -1;
            _lastSbMaxRounds = -1;
            _cachedSbHeader = string.Empty;

            _lastBannerRef = null;
            _cachedBannerTitle = string.Empty;
            _cachedBannerSubtitle = string.Empty;

            _lastAwardsRef = null;
            _cachedPodiumChampionLine = string.Empty;
            _cachedPodiumCount = 0;
        }

        // -----------------------------------------------------------------
        // Harmony Patch — EnemyHud.UpdateHuds(Player, Sadle, float)
        // Exact Valheim 1.0 spelling: Sadle (single 'd').
        // -----------------------------------------------------------------

        [HarmonyPatch(typeof(EnemyHud), nameof(EnemyHud.UpdateHuds), new[] { typeof(Player), typeof(Sadle), typeof(float) })]
        [HarmonyPostfix]
        private static void EnemyHud_UpdateHuds_Postfix(EnemyHud __instance, Player player, Sadle sadle, float dt)
        {
            if (GUIManager.IsHeadless() || !FloodStateMachine.IsMatchActive || __instance == null || __instance.m_huds == null)
            {
                return;
            }

            foreach (KeyValuePair<Character, EnemyHud.HudData> kvp in __instance.m_huds)
            {
                Character c = kvp.Key;
                EnemyHud.HudData hud = kvp.Value;
                if (c == null || hud == null || hud.m_gui == null)
                {
                    continue;
                }

                // Suppress stray ambient wildlife health bars during party matches.
                if (!(c is Player))
                {
                    if (hud.m_gui.activeSelf)
                    {
                        hud.m_gui.SetActive(false);
                    }

                    continue;
                }

                // Tint active Viking player nameplates with crisp team colors.
                if (hud.m_name != null)
                {
                    int teamId = 0;
                    if (FloodDamageFirewall.ResolvePlayerTeam != null &&
                        FloodDamageFirewall.ResolvePeerIdByPlayer != null)
                    {
                        string pid = FloodDamageFirewall.ResolvePeerIdByPlayer(c as Player);
                        teamId = FloodDamageFirewall.ResolvePlayerTeam(pid);
                    }

                    hud.m_name.color = GetTeamHudColor(teamId);
                }
            }
        }

        private static Color GetTeamHudColor(int teamId)
        {
            switch (teamId)
            {
                case 1:
                    return new Color(1.0f, 0.45f, 0.40f, 1f);
                case 2:
                    return new Color(0.45f, 0.78f, 1.0f, 1f);
                case 3:
                    return new Color(1.0f, 0.85f, 0.35f, 1f);
                case 4:
                    return new Color(0.48f, 0.96f, 0.65f, 1f);
                default:
                    return Color.white;
            }
        }

        // -----------------------------------------------------------------
        // Style Initialization
        // -----------------------------------------------------------------

        private static void EnsureStyles()
        {
            if (_stylesReady)
            {
                return;
            }

            _panelBgTex = MakeTex(new Color(0.05f, 0.08f, 0.12f, 0.86f));
            _bannerBgTex = MakeTex(new Color(0.04f, 0.07f, 0.11f, 0.92f));
            _podiumCardTex = MakeTex(new Color(0.11f, 0.15f, 0.21f, 0.88f));
            _barBgTex = MakeTex(new Color(0.14f, 0.17f, 0.22f, 0.92f));
            _barWaterTex = MakeTex(new Color(0.14f, 0.56f, 0.84f, 0.95f));
            _barGreenTex = MakeTex(new Color(0.20f, 0.74f, 0.38f, 0.95f));
            _barRedTex = MakeTex(new Color(0.84f, 0.24f, 0.22f, 0.95f));
            _barGoldTex = MakeTex(new Color(0.92f, 0.72f, 0.22f, 0.95f));
            _vignetteTex = MakeTex(Color.white);

            _panelStyle = new GUIStyle(GUI.skin.box)
            {
                normal = { background = _panelBgTex }
            };

            _bannerStyle = new GUIStyle(GUI.skin.box)
            {
                normal = { background = _bannerBgTex }
            };

            _podiumCardStyle = new GUIStyle(GUI.skin.box)
            {
                padding = new RectOffset(10, 10, 4, 4),
                normal = { background = _podiumCardTex }
            };

            _topTitleStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 14,
                alignment = TextAnchor.MiddleCenter,
                richText = true,
                normal = { textColor = Color.white }
            };

            _bannerTitleStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 22,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
                richText = true,
                normal = { textColor = Color.white }
            };

            _bannerSubStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 13,
                alignment = TextAnchor.MiddleCenter,
                richText = true,
                normal = { textColor = new Color(0.90f, 0.93f, 0.97f, 1f) }
            };

            _podiumTitleStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 17,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
                richText = true,
                normal = { textColor = Color.white }
            };

            _podiumChampStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 15,
                alignment = TextAnchor.MiddleCenter,
                richText = true,
                normal = { textColor = Color.white }
            };

            _labelStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 13,
                richText = true,
                normal = { textColor = Color.white }
            };

            _subLabelStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 11,
                richText = true,
                wordWrap = true,
                normal = { textColor = new Color(0.86f, 0.90f, 0.94f, 1f) }
            };

            _centerWarnStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 13,
                alignment = TextAnchor.MiddleCenter,
                richText = true,
                normal = { textColor = Color.white }
            };

            _tableHeaderStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 12,
                richText = true,
                normal = { textColor = new Color(1.0f, 0.86f, 0.45f, 1f) }
            };

            _tableCellStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 12,
                richText = true,
                normal = { textColor = Color.white }
            };

            _stylesReady = true;
        }

        private static Texture2D MakeTex(Color color)
        {
            var tex = new Texture2D(1, 1, TextureFormat.RGBA32, false)
            {
                hideFlags = HideFlags.HideAndDontSave
            };
            tex.SetPixel(0, 0, color);
            tex.Apply();
            return tex;
        }

        private static void DestroyTex(ref Texture2D tex)
        {
            if (tex != null)
            {
                UnityEngine.Object.Destroy(tex);
                tex = null;
            }
        }
    }
}
