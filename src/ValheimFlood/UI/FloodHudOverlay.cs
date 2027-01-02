#nullable disable
using System;
using System.Collections.Generic;
using HarmonyLib;
using Jotunn.Managers;
using UnityEngine;
using UnityEngine.UI;
using ValheimFlood.Arena;
using ValheimFlood.Combat;
using ValheimFlood.Config;
using ValheimFlood.Core;
using ValheimFlood.Match;

namespace ValheimFlood.UI
{
    /// <summary>
    /// UI Skin B Ultra-Minimal Diegetic IMGUI HUD (90% pure screen) + [O] Scoreboard
    /// + Transient Remote Phase Banners + MatchOver Podium Superlatives
    /// + EnemyHud.UpdateHuds Harmony patch.
    /// Completely dormant when FloodStateMachine.IsMatchActive is false and strictly guarded
    /// behind !GUIManager.IsHeadless() so dedicated Linux servers allocate zero GUI resources.
    /// Uses dirty-checked cached strings and static GUILayoutOption arrays for near-zero per-frame GC.
    /// </summary>
    [HarmonyPatch]
    public static class FloodHudOverlay
    {
        private const int MaxPodiumAwards = 5;
        private const int MaxScoreboardRows = 12;
        private const string StateAfloatRich = "<color=#94E89B>Afloat</color>";
        private const string StateSunkRich = "<color=#FF7868>Sunk</color>";

        private struct CachedScoreboardRow
        {
            public bool Valid;
            public int TeamId;
            public int Gold;
            public int DamageRounded;
            public int RoundsWon;
            public string TeamStr;
            public string GoldStr;
            public string DamageStr;
            public string WinsStr;
        }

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
        private static readonly GUIContent ToastContent = new GUIContent();
        private static readonly GUIContent TopHeaderContent = new GUIContent();
        private static readonly GUIContent TopStatusContent = new GUIContent();
        private static readonly GUIContent UtilPromptContent = new GUIContent();
        private static readonly GUIContent BannerSingleLineContent = new GUIContent();
        private static KeyCode _lastSubmergedWarnKey = KeyCode.None;
        private static readonly GUIContent SubmergedWarnContent = new GUIContent();

        // Nautical top-right tactical radar styling (warm dark-oak / translucent fjord-slate + bronze compass border)
        private static RawImage _styledSmallMapImage;
        private static Color _originalSmallMapColor = Color.white;
        private static bool _radarStyleApplied;
        private static GameObject _radarBackdropGo;
        private static GameObject _radarCompassFrameGo;
        private static Texture2D _radarBackdropTex;
        private static Texture2D _radarCompassFrameTex;

        // Cached IMGUI textures & styles (Weathered Dark-Oak & Hammered Gold)
        private static bool _stylesReady;
        private static Texture2D _panelBgTex;
        private static Texture2D _topPillBgTex;
        private static Texture2D _topPillBorderTex;
        private static Texture2D _topPillHighlightTex;
        private static Texture2D _topPillInnerShadeTex;
        private static Texture2D _bannerBgTex;
        private static Texture2D _podiumCardTex;
        private static Texture2D _barBgTex;
        private static Texture2D _barGoldTex;
        private static Texture2D _hullBarBgTex;
        private static Texture2D _hullBarEmeraldTex;
        private static Texture2D _hullBarGoldTex;
        private static Texture2D _hullBarCrimsonTex;
        private static Texture2D _goldTrimTex;
        private static Texture2D _vignetteTex;

        private static GUIStyle _panelStyle;
        private static GUIStyle _topPillStyle;
        private static GUIStyle _bannerStyle;
        private static GUIStyle _podiumCardStyle;
        private static GUIStyle _hudHeaderStyle;
        private static GUIStyle _hudHeaderShadowStyle;
        private static GUIStyle _hudStatusStyle;
        private static GUIStyle _hudStatusShadowStyle;
        private static GUIStyle _hudObjectiveStyle;
        private static GUIStyle _hudPromptStyle;
        private static GUIStyle _hudPromptShadowStyle;
        private static GUIStyle _topTitleStyle;
        private static GUIStyle _bannerSingleLineStyle;
        private static GUIStyle _bannerTitleStyle;
        private static GUIStyle _bannerSubStyle;
        private static GUIStyle _podiumTitleStyle;
        private static GUIStyle _podiumChampStyle;
        private static GUIStyle _centerWarnStyle;
        private static GUIStyle _tableHeaderStyle;
        private static GUIStyle _tableCellStyle;

        // Dirty-checked string cache: Top-Center Gold Header
        private static FloodGameMode _lastHeaderMode = (FloodGameMode)(-1);
        private static FloodPhase _lastHeaderPhase = (FloodPhase)(-1);
        private static int _lastHeaderSec = -1;
        private static int _lastHeaderWave = -1;
        private static int _lastHeaderTotalWaves = -1;
        private static string _cachedTopHeader = string.Empty;

        // Dirty-checked string cache: Top-Center Parchment Status Line
        private static FloodGameMode _lastStatusMode = (FloodGameMode)(-1);
        private static FloodPhase _lastStatusPhase = (FloodPhase)(-1);
        private static int _lastStatusGold = int.MinValue;
        private static int _lastStatusTeamGold = int.MinValue;
        private static int _lastStatusBuoyPieces = int.MinValue;
        private static int _lastStatusBuoyNetDeci = int.MinValue;
        private static bool _lastStatusBuoyAfloat;
        private static int _lastStatusReady = -1;
        private static int _lastStatusLiving = -1;
        private static string _lastStatusShipwrightHull = string.Empty;
        private static int _lastStatusRedHp = int.MinValue;
        private static int _lastStatusRedMax = int.MinValue;
        private static int _lastStatusBlueHp = int.MinValue;
        private static int _lastStatusBlueMax = int.MinValue;
        private static int _lastStatusArmadaEnemies = int.MinValue;
        private static bool _lastStatusArmadaIntermission;
        private static int _lastStatusArmadaPct = int.MinValue;
        private static byte _lastStatusArmadaHazards;
        private static string _lastStatusShopKey = string.Empty;
        private static string _lastStatusKeySig = string.Empty;
        private static bool _statusCacheValid;
        private static string _cachedStatusLine = string.Empty;

        // Dirty-checked string cache: Bottom-Center Diegetic Utility Prompt
        private static KeyCode _lastUtilKey = KeyCode.None;
        private static KeyCode _lastUtilShopKey = KeyCode.None;
        private static KeyCode _lastUtilSbKey = KeyCode.None;
        private static FloodGameMode _lastUtilMode = (FloodGameMode)(-1);
        private static int _lastUtilCdDeci = int.MinValue;
        private static int _lastUtilBasaltCharges = -1;
        private static string _cachedUtilPrompt = string.Empty;

        private static int _lastRepairPct = -1;
        private static string _cachedRepairLine = string.Empty;

        // Dirty-checked string cache: Scoreboard Header & Rows
        private static FloodGameMode _lastSbMode = (FloodGameMode)(-1);
        private static int _lastSbRound = -1;
        private static int _lastSbMaxRounds = -1;
        private static KeyCode _lastSbKey = KeyCode.None;
        private static string _cachedSbHeader = string.Empty;
        private static readonly CachedScoreboardRow[] CachedSbRows = new CachedScoreboardRow[MaxScoreboardRows];

        // Dirty-checked cache: Remote Phase Banner
        private static FloodPhaseBannerData _lastBannerRef;
        private static string _lastBannerKeySig = string.Empty;
        private static string _cachedBannerTitle = string.Empty;
        private static string _cachedBannerSubtitle = string.Empty;
        private static string _cachedBannerSingleLine = string.Empty;
        private static Color _cachedBannerAccent = new Color(0.784f, 0.608f, 0.235f, 1f);

        // Dirty-checked cache: MatchOver Podium Superlatives
        private static FloodMatchAwardsData _lastAwardsRef;
        private static string _cachedPodiumChampionLine = string.Empty;
        private static int _cachedPodiumCount;
        private static readonly string[] CachedPodiumTitles = new string[MaxPodiumAwards];
        private static readonly string[] CachedPodiumWinners = new string[MaxPodiumAwards];
        private static readonly string[] CachedPodiumMetrics = new string[MaxPodiumAwards];

        // RagnarokArmada Co-op Wave HUD State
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

        public static bool IsScoreboardOpen => _scoreboardOpen;

        public static float ComputeUtilityBarY(float vh) => FloodHudObjectiveHelper.ComputeUtilityBarY(vh);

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
            ToastContent.text = string.Empty;
            TopHeaderContent.text = string.Empty;
            TopStatusContent.text = string.Empty;
            UtilPromptContent.text = string.Empty;
            BannerSingleLineContent.text = string.Empty;
            ResetStringCaches();
            ResetArmadaWaveState();
            DisposeNauticalRadarStyling();
            FloodIconAtlas.Dispose();
            DestroyTex(ref _panelBgTex);
            DestroyTex(ref _topPillBgTex);
            DestroyTex(ref _topPillBorderTex);
            DestroyTex(ref _topPillHighlightTex);
            DestroyTex(ref _topPillInnerShadeTex);
            DestroyTex(ref _bannerBgTex);
            DestroyTex(ref _podiumCardTex);
            DestroyTex(ref _barBgTex);
            DestroyTex(ref _barGoldTex);
            DestroyTex(ref _hullBarBgTex);
            DestroyTex(ref _hullBarEmeraldTex);
            DestroyTex(ref _hullBarGoldTex);
            DestroyTex(ref _hullBarCrimsonTex);
            DestroyTex(ref _goldTrimTex);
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

        public static void ShowToast(string message, float durationSec = 2.5f)
        {
            if (GUIManager.IsHeadless() || string.IsNullOrEmpty(message))
            {
                return;
            }

            string resolved = FloodConfig.ApplyDynamicKeycaps(message);
            _toastMessage = resolved;
            _cachedToastFormatted = "<color=#FFE082><b>" + resolved + "</b></color>";
            ToastContent.text = _cachedToastFormatted;
            // Keep transient phase/event callouts crisp (<= 2.5s) so coastal sky stays clean.
            _toastUntilTime = Time.unscaledTime + Mathf.Clamp(durationSec, 0.5f, 2.5f);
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

            UpdateNauticalRadarStyling();

            if (Player.m_localPlayer != null)
            {
                DrakkarShipEngine.TryClearSpuriousDeckWetStatus(Player.m_localPlayer);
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
            if (GUIManager.IsHeadless() ||
                !FloodStateMachine.IsMatchActive ||
                Player.m_localPlayer == null ||
                Menu.IsVisible())
            {
                return;
            }

            EnsureStyles();

            Matrix4x4 prevMatrix = BeginGuiScale(out float vw, out float vh);
            try
            {
                // 1. Icy water hazard vignette & warning when submerged (never while standing dry on a ship/raft)
                if (ShouldShowSubmergedHazardOverlay(Player.m_localPlayer))
                {
                    DrawSubmergedVignette(vw, vh);
                }

                // 2. Compact top-center dark-oak translucent pill (top margin = 6px, total height <= 64px)
                //    Integrates header + status + optional compact 1-line objective/toast strip with generous sky room.
                bool hasActiveToast = !string.IsNullOrEmpty(_toastMessage) && Time.unscaledTime <= _toastUntilTime;
                FloodGameMode activeMode = FloodStateMachine.CurrentMode;
                FloodPhase activePhase = FloodStateMachine.CurrentPhase;
                bool showPassiveObjectiveStrip = !hasActiveToast &&
                    (activePhase == FloodPhase.Build || activePhase == FloodPhase.FloodRise || activePhase == FloodPhase.Fight);
                if (showPassiveObjectiveStrip)
                {
                    string passiveCue = FormatActivePhaseOnboardingStrip(activeMode, activePhase);
                    if (!string.Equals(ToastContent.text, passiveCue, StringComparison.Ordinal))
                    {
                        ToastContent.text = passiveCue;
                    }
                }

                bool hasBottomStrip = hasActiveToast || showPassiveObjectiveStrip;
                float maxPillW = Mathf.Min(680f, vw - 48f);
                float toastLineH = 0f;
                if (hasBottomStrip)
                {
                    float measuredH = _hudObjectiveStyle.CalcHeight(ToastContent, maxPillW - 28f);
                    toastLineH = Mathf.Clamp(Mathf.Ceil(measuredH), 14f, 18f);
                }

                float topStackBottom = DrawDiegeticTopHud(vw, hasBottomStrip, toastLineH, maxPillW);

                // 3. Compact bottom-center Norse dark-oak & bronze action pill at ComputeUtilityBarY(vh)
                DrawDiegeticUtilityPrompt(vw, vh);

                // 4. Transient Remote Event Callout (<= 2.5s, compact single-line, deduplicated against top pill & Fight phase)
                if (FloodStateMachine.ActivePhaseBanner != null &&
                    FloodStateMachine.ActivePhaseBannerRemainingSec > 0f &&
                    !ShouldSuppressPhaseBanner(FloodStateMachine.ActivePhaseBanner, hasActiveToast))
                {
                    DrawRemotePhaseBanner(
                        FloodStateMachine.ActivePhaseBanner,
                        FloodStateMachine.ActivePhaseBannerRemainingSec,
                        vw,
                        topStackBottom + 6f);
                }

                // 6. MatchOver Podium Superlatives Card
                if (FloodStateMachine.CurrentPhase == FloodPhase.MatchOver &&
                    FloodStateMachine.LatestMatchAwards != null &&
                    !_scoreboardOpen)
                {
                    DrawMatchOverPodium(FloodStateMachine.LatestMatchAwards, vw, vh);
                }

                // 7. [O] Scoreboard Overlay (suppressed when Console/Chat/TextInput/Minimap/Menu active)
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
        // Ultra-Minimal Compact Top Pill HUD (Top Margin 6px, Height <= 64px)
        // -----------------------------------------------------------------

        private static float DrawDiegeticTopHud(float vw, bool hasActiveToast, float toastLineH, float maxPillW)
        {
            FloodGameMode mode = FloodStateMachine.CurrentMode;
            FloodPhase phase = FloodStateMachine.CurrentPhase;
            int wholeSec = mode == FloodGameMode.RagnarokArmada && ArmadaWaveTimerSec > 0.05f
                ? Mathf.Max(0, Mathf.CeilToInt(ArmadaWaveTimerSec))
                : Mathf.Max(0, Mathf.FloorToInt(FloodStateMachine.PhaseRemainingSec));
            int waveNum = Math.Max(1, ArmadaWaveNumber);
            int totalWaves = Math.Max(1, ArmadaTotalWaves);

            if (mode != _lastHeaderMode ||
                phase != _lastHeaderPhase ||
                wholeSec != _lastHeaderSec ||
                waveNum != _lastHeaderWave ||
                totalWaves != _lastHeaderTotalWaves)
            {
                _lastHeaderMode = mode;
                _lastHeaderPhase = phase;
                _lastHeaderSec = wholeSec;
                _lastHeaderWave = waveNum;
                _lastHeaderTotalWaves = totalWaves;

                int mins = wholeSec / 60;
                int secs = wholeSec % 60;
                string timeStr = $"{mins:00}:{secs:00}";

                if (mode == FloodGameMode.RagnarokArmada)
                {
                    _cachedTopHeader = $"RAGNAROK ARMADA • WAVE {waveNum}/{totalWaves} — {timeStr}";
                }
                else if (mode == FloodGameMode.DrakkarWars)
                {
                    _cachedTopHeader = phase == FloodPhase.Fight
                        ? $"DRAKKAR WARS — {timeStr}"
                        : $"DRAKKAR WARS • {FormatShortPhaseName(phase)} — {timeStr}";
                }
                else
                {
                    string modeLabel = FormatModeDisplayName(mode);
                    _cachedTopHeader = phase == FloodPhase.Fight && mode == FloodGameMode.ClassicFlood
                        ? $"{modeLabel} — {timeStr}"
                        : $"{modeLabel} • {FormatShortPhaseName(phase)} — {timeStr}";
                }

                TopHeaderContent.text = _cachedTopHeader;
            }

            UpdateDiegeticStatusLine(mode, phase);
            if (!string.Equals(TopStatusContent.text, _cachedStatusLine, StringComparison.Ordinal))
            {
                TopStatusContent.text = _cachedStatusLine ?? string.Empty;
            }

            const float pillY = 6f;
            bool hasStatus = !string.IsNullOrEmpty(_cachedStatusLine);
            bool showArmadaHullBar =
                mode == FloodGameMode.RagnarokArmada &&
                phase != FloodPhase.Idle &&
                phase != FloodPhase.RoundEnd &&
                phase != FloodPhase.MatchOver;

            float basePillH = showArmadaHullBar
                ? 59f
                : (hasStatus ? 49f : 28f);
            float pillH = hasActiveToast
                ? Mathf.Clamp(basePillH + toastLineH - (showArmadaHullBar ? 4f : 0f), 58f, 64f)
                : basePillH;

            float contentW = _hudHeaderStyle.CalcSize(TopHeaderContent).x;
            if (hasStatus)
            {
                contentW = Mathf.Max(contentW, _hudStatusStyle.CalcSize(TopStatusContent).x);
            }

            if (hasActiveToast)
            {
                contentW = Mathf.Max(contentW, _hudObjectiveStyle.CalcSize(ToastContent).x);
            }

            float pillW = Mathf.Clamp(Mathf.Ceil(contentW) + 34f, 340f, maxPillW);
            float pillX = (vw - pillW) * 0.5f;

            // Norse dark-oak translucent pill backdrop + crisp hammered-bronze frame + subtle top highlight
            DrawNorsePillFrame(new Rect(pillX, pillY, pillW, pillH));

            float innerX = pillX + 12f;
            float innerW = pillW - 24f;

            // 1. Clean Valheim Gold (#FFE294) drop-shadowed title
            DrawShadowedText(new Rect(innerX, pillY + 4f, innerW, 18f), _cachedTopHeader, _hudHeaderStyle, _hudHeaderShadowStyle);

            // 2. Single crisp warm parchment (#E8D8B8) drop-shadowed status line (22f tall so g/p/y/) descenders never clip)
            if (hasStatus)
            {
                DrawShadowedText(new Rect(innerX, pillY + 22f, innerW, 22f), _cachedStatusLine, _hudStatusStyle, _hudStatusShadowStyle);
            }

            // 3. Compact inline emerald/gold Flagship Hull Integrity bar cleanly inside RagnarokArmada top pill
            if (showArmadaHullBar)
            {
                ShipZoneState flagship = DrakkarShipEngine.RedShipState;
                float hullFrac = (flagship != null && flagship.HullMaxHp > 0.01f)
                    ? Mathf.Clamp01(flagship.HullHp / flagship.HullMaxHp)
                    : Mathf.Clamp01(ArmadaFlagshipHullPct);

                float barW = Mathf.Min(innerW - 12f, 360f);
                float barX = pillX + ((pillW - barW) * 0.5f);
                float barY = hasActiveToast ? (pillY + 43f) : (pillY + 45f);
                float barH = hasActiveToast ? 7f : 8f;
                DrawArmadaFlagshipHullBar(new Rect(barX, barY, barW, barH), hullFrac);
            }

            // 4. Integrated compact 1-line objective/toast strip (strictly inside <= 64px top pill)
            if (hasActiveToast)
            {
                float stripY = showArmadaHullBar ? (pillY + 51f) : (pillY + 44f);
                float stripH = Mathf.Max(12f, pillH - (stripY - pillY) - 2f);
                GUI.Label(new Rect(innerX, stripY, innerW, stripH), ToastContent, _hudObjectiveStyle);
            }

            return pillY + pillH;
        }

        private static string FormatActivePhaseOnboardingStrip(FloodGameMode mode, FloodPhase phase)
        {
            if (phase == FloodPhase.Build &&
                (mode == FloodGameMode.ClassicFlood ||
                 mode == FloodGameMode.TeamFlood ||
                 mode == FloodGameMode.PracticeDockyard))
            {
                return $"[Right-Click] 11 Raft Pieces  •  [Middle-Click] Refund Gold  •  [{FloodConfig.ShopKeyLabel}] Shipwright Shop";
            }

            return FloodConfig.ApplyDynamicKeycaps(
                NormalizeShopCueLabel(
                    FloodHudObjectiveHelper.FormatPhaseObjectiveCue(mode, phase),
                    mode));
        }

        private static void UpdateDiegeticStatusLine(FloodGameMode mode, FloodPhase phase)
        {
            int personalGold = FloodStateMachine.LocalPersonalGold;
            int teamGold = FloodStateMachine.LocalTeamGold;

            // RagnarokArmada live survival telemetry across Lobby / Build / FloodRise / Fight
            // (prevents duplicating "RAGNAROK ARMADA" from the phase objective cue on line 2).
            if (mode == FloodGameMode.RagnarokArmada &&
                phase != FloodPhase.Idle &&
                phase != FloodPhase.RoundEnd &&
                phase != FloodPhase.MatchOver)
            {
                ShipZoneState flagship = DrakkarShipEngine.RedShipState;
                int hullHp = flagship != null ? Mathf.RoundToInt(flagship.HullHp) : -1;
                int hullMax = flagship != null ? Mathf.RoundToInt(flagship.HullMaxHp) : -1;
                int hullPct = (flagship != null && flagship.HullMaxHp > 0.01f)
                    ? Mathf.RoundToInt(Mathf.Clamp01(flagship.HullHp / flagship.HullMaxHp) * 100f)
                    : Mathf.RoundToInt(Mathf.Clamp01(ArmadaFlagshipHullPct) * 100f);
                int enemies = ArmadaEnemiesRemaining;
                bool isIntermission = ArmadaIsIntermission;
                byte hazards = ArmadaActiveHazardsBitmask;

                if (!_statusCacheValid ||
                    mode != _lastStatusMode ||
                    phase != _lastStatusPhase ||
                    personalGold != _lastStatusGold ||
                    teamGold != _lastStatusTeamGold ||
                    hullHp != _lastStatusRedHp ||
                    hullMax != _lastStatusRedMax ||
                    hullPct != _lastStatusArmadaPct ||
                    enemies != _lastStatusArmadaEnemies ||
                    isIntermission != _lastStatusArmadaIntermission ||
                    hazards != _lastStatusArmadaHazards)
                {
                    _statusCacheValid = true;
                    _lastStatusMode = mode;
                    _lastStatusPhase = phase;
                    _lastStatusGold = personalGold;
                    _lastStatusTeamGold = teamGold;
                    _lastStatusRedHp = hullHp;
                    _lastStatusRedMax = hullMax;
                    _lastStatusArmadaPct = hullPct;
                    _lastStatusArmadaEnemies = enemies;
                    _lastStatusArmadaIntermission = isIntermission;
                    _lastStatusArmadaHazards = hazards;

                    string wavePart = isIntermission
                        ? "Prepare Defenses"
                        : (enemies > 0 ? $"Enemies {enemies}" : "Prepare Defenses");
                    string hazardPart = FormatCompactHazards(hazards);

                    string status = $"Flagship Hull {hullPct}%  •  {personalGold}g  •  {wavePart}";
                    if (!string.IsNullOrEmpty(hazardPart))
                    {
                        status += "  •  " + hazardPart;
                    }

                    _cachedStatusLine = status;
                }

                return;
            }

            // Lobby / RoundEnd / MatchOver / Idle: surface concise objective guidance cleanly
            string shopKeyLabel = FloodConfig.ShopKeyLabel;
            string keySig = $"{FloodConfig.MenuKeyLabel}|{shopKeyLabel}|{FloodConfig.ScoreboardKeyLabel}|{FloodConfig.UtilityKeyLabel}";
            if (phase == FloodPhase.Idle ||
                phase == FloodPhase.Lobby ||
                phase == FloodPhase.RoundEnd ||
                phase == FloodPhase.MatchOver)
            {
                if (!_statusCacheValid ||
                    mode != _lastStatusMode ||
                    phase != _lastStatusPhase ||
                    !string.Equals(keySig, _lastStatusKeySig, StringComparison.Ordinal))
                {
                    _statusCacheValid = true;
                    _lastStatusMode = mode;
                    _lastStatusPhase = phase;
                    _lastStatusKeySig = keySig;
                    _cachedStatusLine = FloodConfig.ApplyDynamicKeycaps(
                        NormalizeShopCueLabel(
                            FloodHudObjectiveHelper.FormatPhaseObjectiveCue(mode, phase),
                            mode));
                }

                return;
            }

            if (mode == FloodGameMode.DrakkarWars)
            {
                ShipZoneState red = DrakkarShipEngine.RedShipState;
                ShipZoneState blue = DrakkarShipEngine.BlueShipState;
                int redHp = red != null ? Mathf.RoundToInt(red.HullHp) : -1;
                int redMax = red != null ? Mathf.RoundToInt(red.HullMaxHp) : -1;
                int blueHp = blue != null ? Mathf.RoundToInt(blue.HullHp) : -1;
                int blueMax = blue != null ? Mathf.RoundToInt(blue.HullMaxHp) : -1;

                if (!_statusCacheValid ||
                    mode != _lastStatusMode ||
                    phase != _lastStatusPhase ||
                    personalGold != _lastStatusGold ||
                    redHp != _lastStatusRedHp ||
                    redMax != _lastStatusRedMax ||
                    blueHp != _lastStatusBlueHp ||
                    blueMax != _lastStatusBlueMax ||
                    !string.Equals(shopKeyLabel, _lastStatusShopKey, StringComparison.Ordinal))
                {
                    _statusCacheValid = true;
                    _lastStatusMode = mode;
                    _lastStatusPhase = phase;
                    _lastStatusGold = personalGold;
                    _lastStatusRedHp = redHp;
                    _lastStatusRedMax = redMax;
                    _lastStatusBlueHp = blueHp;
                    _lastStatusBlueMax = blueMax;
                    _lastStatusShopKey = shopKeyLabel;

                    string fleetPart = (red != null && blue != null)
                        ? $"Red {redHp}/{redMax} vs Blue {blueHp}/{blueMax}"
                        : "Fleets Deploying";
                    _cachedStatusLine = $"{fleetPart}  •  {personalGold}g  •  [{shopKeyLabel}] Haldor Armory";
                }

                return;
            }

            // Flood modes: ClassicFlood / TeamFlood / PracticeDockyard
            TeamBuoyancySummary buoy = FloodStateMachine.LocalBuoyancy;
            int pieces = buoy != null ? buoy.PieceCount : 0;
            int netDeci = buoy != null ? Mathf.RoundToInt(buoy.NetBuoyancy * 10f) : 0;
            bool afloat = buoy != null && buoy.IsAfloat;
            int ready = Math.Max(0, FloodStateMachine.LocalReadyCount);
            int living = Math.Max(0, FloodStateMachine.LocalLivingHumanCount);
            int localTeam = FloodStateMachine.LocalTeamId > 0
                ? FloodStateMachine.LocalTeamId
                : (FloodBuildAndShopService.LocalTeamId > 0 ? FloodBuildAndShopService.LocalTeamId : 1);
            bool hasShipwrightHull = DrakkarShipEngine.TryGetTeamShipwrightHullDisplayName(localTeam, out string shipwrightHullName);
            string hullCacheKey = hasShipwrightHull ? shipwrightHullName : string.Empty;

            if (!_statusCacheValid ||
                mode != _lastStatusMode ||
                phase != _lastStatusPhase ||
                personalGold != _lastStatusGold ||
                teamGold != _lastStatusTeamGold ||
                pieces != _lastStatusBuoyPieces ||
                netDeci != _lastStatusBuoyNetDeci ||
                afloat != _lastStatusBuoyAfloat ||
                ready != _lastStatusReady ||
                living != _lastStatusLiving ||
                !string.Equals(hullCacheKey, _lastStatusShipwrightHull, StringComparison.Ordinal) ||
                !string.Equals(shopKeyLabel, _lastStatusShopKey, StringComparison.Ordinal))
            {
                _statusCacheValid = true;
                _lastStatusMode = mode;
                _lastStatusPhase = phase;
                _lastStatusGold = personalGold;
                _lastStatusTeamGold = teamGold;
                _lastStatusBuoyPieces = pieces;
                _lastStatusBuoyNetDeci = netDeci;
                _lastStatusBuoyAfloat = afloat;
                _lastStatusReady = ready;
                _lastStatusLiving = living;
                _lastStatusShipwrightHull = hullCacheKey;
                _lastStatusShopKey = shopKeyLabel;

                string buoyPart = FloodHudObjectiveHelper.FormatFloodBuoyancyStatus(
                    pieces,
                    netDeci,
                    afloat,
                    hullCacheKey);

                string goldPart = mode == FloodGameMode.TeamFlood
                    ? $"{personalGold}g (Team {teamGold}g)"
                    : $"{personalGold}g";

                if (phase == FloodPhase.Build && (living > 1 || ready > 0))
                {
                    _cachedStatusLine = $"{buoyPart}  •  Ready {ready}/{living}  •  {goldPart}  •  [{shopKeyLabel}] Shipwright";
                }
                else
                {
                    _cachedStatusLine = $"{buoyPart}  •  {goldPart}  •  [{shopKeyLabel}] Shipwright";
                }
            }
        }

        private static void DrawDiegeticUtilityPrompt(float vw, float vh)
        {
            float y = ComputeUtilityBarY(vh);

            KeyCode keyCode = FloodConfig.UtilityKey != null ? FloodConfig.UtilityKey.Value : KeyCode.P;
            KeyCode shopCode = FloodConfig.ShopKey != null ? FloodConfig.ShopKey.Value : KeyCode.N;
            KeyCode sbCode = FloodConfig.ScoreboardKey != null ? FloodConfig.ScoreboardKey.Value : KeyCode.O;
            FloodGameMode mode = FloodStateMachine.CurrentMode;
            bool isWarshipUtility = mode == FloodGameMode.DrakkarWars || mode == FloodGameMode.RagnarokArmada;
            float cd = FloodStateMachine.LocalUtilityCooldownRemaining;
            int cdDeci = cd > 0.05f ? Mathf.RoundToInt(cd * 10f) : 0;
            int charges = FloodStateMachine.LocalBasaltCharges;

            if (keyCode != _lastUtilKey ||
                shopCode != _lastUtilShopKey ||
                sbCode != _lastUtilSbKey ||
                mode != _lastUtilMode ||
                cdDeci != _lastUtilCdDeci ||
                charges != _lastUtilBasaltCharges)
            {
                _lastUtilKey = keyCode;
                _lastUtilShopKey = shopCode;
                _lastUtilSbKey = sbCode;
                _lastUtilMode = mode;
                _lastUtilCdDeci = cdDeci;
                _lastUtilBasaltCharges = charges;

                string keyName = FormatKeyCode(keyCode);
                string shopName = FormatKeyCode(shopCode);
                string sbName = FormatKeyCode(sbCode);
                if (isWarshipUtility)
                {
                    string statusPart = cdDeci > 0 ? $"CD {cdDeci * 0.1f:F1}s" : "READY";
                    _cachedUtilPrompt = $"[{keyName}] Plank Repair ({statusPart})  •  [{shopName}] Haldor Armory  •  [{sbName}] Standings";
                }
                else
                {
                    string bombPart = cdDeci > 0
                        ? $"x{charges}, CD {cdDeci * 0.1f:F1}s"
                        : $"x{charges}";
                    _cachedUtilPrompt = $"[{keyName}] Basalt Bomb ({bombPart})  •  [{shopName}] Shipwright  •  [{sbName}] Standings";
                }

                UtilPromptContent.text = _cachedUtilPrompt;
            }

            if (!string.Equals(UtilPromptContent.text, _cachedUtilPrompt, StringComparison.Ordinal))
            {
                UtilPromptContent.text = _cachedUtilPrompt ?? string.Empty;
            }

            const float pillH = 26f;
            float pillY = y - 2f;

            // Slim gold channel progress bar ONLY while actively channeling Plank Repair
            float repairProgress = FloodStateMachine.PlankRepairChannelProgress;
            if (repairProgress > 0.001f)
            {
                int repairPct = Mathf.RoundToInt(Mathf.Clamp01(repairProgress) * 100f);
                if (repairPct != _lastRepairPct)
                {
                    _lastRepairPct = repairPct;
                    _cachedRepairLine = $"Repairing Planks... {repairPct}%";
                }

                float barW = 240f;
                float barX = (vw - barW) * 0.5f;
                float barY = pillY - 24f;
                DrawProgressBar(new Rect(barX, barY, barW, 14f), repairProgress, _barGoldTex);
                DrawShadowedText(new Rect(barX, barY - 2f, barW, 18f), _cachedRepairLine, _hudPromptStyle, _hudPromptShadowStyle);
            }

            float measuredW = _hudPromptStyle.CalcSize(UtilPromptContent).x;
            float pillW = Mathf.Clamp(Mathf.Ceil(measuredW) + 32f, 280f, Mathf.Min(680f, vw - 48f));
            float pillX = (vw - pillW) * 0.5f;

            DrawNorsePillFrame(new Rect(pillX, pillY, pillW, pillH));
            DrawShadowedText(new Rect(pillX + 12f, pillY + 2f, pillW - 24f, pillH - 4f), _cachedUtilPrompt, _hudPromptStyle, _hudPromptShadowStyle);
        }

        private static string NormalizeShopCueLabel(string cue, FloodGameMode mode)
        {
            if (string.IsNullOrEmpty(cue))
            {
                return string.Empty;
            }

            bool isWarshipMode = mode == FloodGameMode.RagnarokArmada || mode == FloodGameMode.DrakkarWars;
            if (isWarshipMode)
            {
                return cue
                    .Replace("[N] Haldor Shop", "[N] Haldor Armory")
                    .Replace("Haldor Shop", "Haldor Armory");
            }

            return cue
                .Replace("[N] for Haldor Shop", "[N] Shipwright")
                .Replace("[N] for the Armory Shop", "[N] Shipwright")
                .Replace("[N] Haldor Shop", "[N] Shipwright")
                .Replace("[N] Shop", "[N] Shipwright")
                .Replace("Haldor Shop", "Shipwright");
        }

        private static void DrawNorsePillFrame(Rect rect)
        {
            if (_topPillBgTex != null)
            {
                GUI.DrawTexture(rect, _topPillBgTex);
            }

            if (_topPillHighlightTex != null && rect.width > 4f && rect.height > 4f)
            {
                GUI.DrawTexture(new Rect(rect.x + 1f, rect.y + 1f, rect.width - 2f, 1f), _topPillHighlightTex);
            }

            if (_topPillInnerShadeTex != null && rect.width > 4f && rect.height > 4f)
            {
                GUI.DrawTexture(new Rect(rect.x + 1f, rect.y + rect.height - 2f, rect.width - 2f, 1f), _topPillInnerShadeTex);
            }

            if (_topPillBorderTex != null)
            {
                GUI.DrawTexture(new Rect(rect.x, rect.y, rect.width, 1f), _topPillBorderTex);
                GUI.DrawTexture(new Rect(rect.x, rect.y + rect.height - 1f, rect.width, 1f), _topPillBorderTex);
                GUI.DrawTexture(new Rect(rect.x, rect.y, 1f, rect.height), _topPillBorderTex);
                GUI.DrawTexture(new Rect(rect.x + rect.width - 1f, rect.y, 1f, rect.height), _topPillBorderTex);
            }
        }

        private static void DrawArmadaFlagshipHullBar(Rect rect, float hullFrac)
        {
            if (_hullBarBgTex == null)
            {
                return;
            }

            // Recessed charred-oak hull slot
            GUI.DrawTexture(rect, _hullBarBgTex);

            float clamped = Mathf.Clamp01(hullFrac);
            if (clamped > 0.001f)
            {
                float innerW = Mathf.Max(0f, (rect.width - 2f) * clamped);
                Texture2D fillTex = clamped >= 0.50f
                    ? _hullBarEmeraldTex
                    : (clamped >= 0.25f ? _hullBarGoldTex : _hullBarCrimsonTex);

                if (fillTex != null && innerW > 0.5f)
                {
                    Rect fillRect = new Rect(rect.x + 1f, rect.y + 1f, innerW, rect.height - 2f);
                    GUI.DrawTexture(fillRect, fillTex);

                    // Subtle golden-emerald top glint along the filled integrity bar
                    if (_topPillHighlightTex != null)
                    {
                        GUI.DrawTexture(new Rect(fillRect.x, fillRect.y, fillRect.width, 1.5f), _topPillHighlightTex);
                    }

                    // Crisp gold cap pip at the leading edge of the integrity bar
                    if (_goldTrimTex != null && innerW >= 3f)
                    {
                        GUI.DrawTexture(new Rect(fillRect.x + fillRect.width - 2f, fillRect.y, 2f, fillRect.height), _goldTrimTex);
                    }
                }
            }

            // Crisp 1px hammered-bronze border framing the hull bar
            if (_topPillBorderTex != null)
            {
                GUI.DrawTexture(new Rect(rect.x, rect.y, rect.width, 1f), _topPillBorderTex);
                GUI.DrawTexture(new Rect(rect.x, rect.y + rect.height - 1f, rect.width, 1f), _topPillBorderTex);
                GUI.DrawTexture(new Rect(rect.x, rect.y, 1f, rect.height), _topPillBorderTex);
                GUI.DrawTexture(new Rect(rect.x + rect.width - 1f, rect.y, 1f, rect.height), _topPillBorderTex);
            }
        }

        private static void DrawShadowedText(Rect rect, string text, GUIStyle fgStyle, GUIStyle shadowStyle)
        {
            if (string.IsNullOrEmpty(text))
            {
                return;
            }

            GUI.Label(new Rect(rect.x + 1.5f, rect.y + 1.5f, rect.width, rect.height), text, shadowStyle);
            GUI.Label(rect, text, fgStyle);
        }

        internal static string FormatKeyCode(KeyCode key)
        {
            return FloodConfig.FormatKeyCode(key);
        }

        internal static string FormatModeDisplayName(FloodGameMode mode)
        {
            switch (mode)
            {
                case FloodGameMode.TeamFlood:
                    return "TEAM FLOOD";
                case FloodGameMode.PracticeDockyard:
                    return "PRACTICE DOCKYARD";
                case FloodGameMode.DrakkarWars:
                    return "DRAKKAR WARS";
                case FloodGameMode.RagnarokArmada:
                    return "RAGNAROK ARMADA";
                default:
                    return "CLASSIC FLOOD";
            }
        }

        internal static string FormatShortPhaseName(FloodPhase phase)
        {
            switch (phase)
            {
                case FloodPhase.Build:
                    return "BUILD";
                case FloodPhase.FloodRise:
                    return "TIDE RISES";
                case FloodPhase.Fight:
                    return "FIGHT";
                case FloodPhase.RoundEnd:
                    return "ROUND END";
                case FloodPhase.MatchOver:
                    return "MATCH OVER";
                case FloodPhase.Lobby:
                    return "LOBBY";
                default:
                    return "STANDBY";
            }
        }

        private static string FormatCompactHazards(byte bitmask)
        {
            if (bitmask == 0)
            {
                return string.Empty;
            }

            string result = string.Empty;
            if ((bitmask & ArmadaHazardSquall) != 0)
            {
                result = "SQUALL";
            }

            if ((bitmask & ArmadaHazardMaelstrom) != 0)
            {
                result = string.IsNullOrEmpty(result) ? "MAELSTROM" : result + "/MAELSTROM";
            }

            if ((bitmask & ArmadaHazardLeviathan) != 0)
            {
                result = string.IsNullOrEmpty(result) ? "LEVIATHAN" : result + "/LEVIATHAN";
            }

            return result;
        }

        // -----------------------------------------------------------------
        // Transient & Modal Overlays (Weathered Dark-Oak & Hammered Gold)
        // -----------------------------------------------------------------

        private static bool ShouldSuppressPhaseBanner(FloodPhaseBannerData banner, bool hasActiveTopToast)
        {
            if (banner == null || string.IsNullOrWhiteSpace(banner.Title))
            {
                return true;
            }

            // Never render a second stacked top callout while the compact top pill already displays a toast strip.
            if (hasActiveTopToast)
            {
                return true;
            }

            string title = banner.Title;
            FloodPhase phase = FloodStateMachine.CurrentPhase;

            // Deduplicate Fight & standard phase-start announcements already communicated by the compact top header
            // so no giant center box ever slices across ship masts or billowing sails.
            if (phase == FloodPhase.Fight &&
                (title.IndexOf("FIGHT", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 title.IndexOf("DRAKKAR WARFARE", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                return true;
            }

            if (phase == FloodPhase.Build &&
                title.IndexOf("BUILD PHASE", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }

            if (phase == FloodPhase.FloodRise &&
                title.IndexOf("TIDE RISES", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }

            if (phase == FloodPhase.Lobby &&
                (title.IndexOf("MAN THE SAILS", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 title.IndexOf("PREPARE THE FLAGSHIP", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                return true;
            }

            return false;
        }

        private static void DrawRemotePhaseBanner(FloodPhaseBannerData banner, float remainingSec, float vw, float bannerY)
        {
            string bannerKeySig = $"{FloodConfig.MenuKeyLabel}|{FloodConfig.ShopKeyLabel}|{FloodConfig.ScoreboardKeyLabel}|{FloodConfig.UtilityKeyLabel}";
            if (!ReferenceEquals(banner, _lastBannerRef) ||
                !string.Equals(bannerKeySig, _lastBannerKeySig, StringComparison.Ordinal))
            {
                _lastBannerRef = banner;
                _lastBannerKeySig = bannerKeySig;
                string safeHex = string.IsNullOrWhiteSpace(banner.AccentHex) ? "#FFD97D" : banner.AccentHex.Trim();
                if (!ColorUtility.TryParseHtmlString(safeHex, out Color parsed))
                {
                    parsed = new Color(0.784f, 0.608f, 0.235f, 1f);
                    safeHex = "#FFD97D";
                }

                _cachedBannerAccent = parsed;
                string titleText = FloodConfig.ApplyDynamicKeycaps(banner.Title ?? string.Empty);
                string subText = FloodConfig.ApplyDynamicKeycaps(banner.Subtitle ?? string.Empty);
                _cachedBannerTitle = $"<color={safeHex}><b>{titleText}</b></color>";
                _cachedBannerSubtitle = $"<color=#F2E4C6>{subText}</color>";
                _cachedBannerSingleLine = string.IsNullOrWhiteSpace(subText)
                    ? _cachedBannerTitle
                    : $"<color={safeHex}><b>{titleText}</b></color>  <color=#F2E4C6>— {subText}</color>";
                BannerSingleLineContent.text = _cachedBannerSingleLine;
            }

            // Strictly cap transient callout visibility to <= 2.5s and render as a compact single-line strip
            // directly below the top header pill so ship masts/sails remain completely unobstructed.
            float rawDuration = banner.DurationSec > 0.25f ? banner.DurationSec : 2.5f;
            float elapsed = Mathf.Max(0f, rawDuration - remainingSec);
            float effectiveDuration = Mathf.Min(rawDuration, 2.5f);
            float effectiveRemaining = effectiveDuration - elapsed;
            if (effectiveRemaining <= 0.01f)
            {
                return;
            }

            float fadeIn = Mathf.Clamp01(elapsed / 0.18f);
            float fadeOut = Mathf.Clamp01(effectiveRemaining / 0.50f);
            float alpha = Mathf.Min(fadeIn, fadeOut);
            if (alpha <= 0.01f)
            {
                return;
            }

            float measuredW = _bannerSingleLineStyle.CalcSize(BannerSingleLineContent).x;
            float w = Mathf.Clamp(Mathf.Ceil(measuredW) + 32f, 300f, Mathf.Min(660f, vw - 48f));
            const float h = 32f;
            float x = (vw - w) * 0.5f;
            float y = bannerY;

            Color prevColor = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, alpha);
            DrawNorsePillFrame(new Rect(x, y, w, h));

            Color stripe = _cachedBannerAccent;
            stripe.a = alpha * 0.85f;
            GUI.color = stripe;
            GUI.DrawTexture(new Rect(x, y, w, 1.5f), _vignetteTex);
            GUI.DrawTexture(new Rect(x, y + h - 1.5f, w, 1.5f), _vignetteTex);

            GUI.color = new Color(1f, 1f, 1f, alpha);
            GUI.Label(new Rect(x + 12f, y + 4f, w - 24f, h - 8f), BannerSingleLineContent, _bannerSingleLineStyle);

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
                    $"<color=#FFD97D><b>CHAMPION: {champName}</b></color>  <color=#E8D8B8>({awards.ChampionWins} Round {winWord})</color>";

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

                        CachedPodiumTitles[count] = "<color=#FFD97D><b>" + (entry.AwardTitle ?? string.Empty) + "</b></color>";
                        CachedPodiumWinners[count] = "<color=#F2E4C6><b>" + (entry.WinnerName ?? "—") + "</b></color>";
                        CachedPodiumMetrics[count] = "<color=#E8C988>" + (entry.MetricText ?? string.Empty) + "</color>";
                        count++;
                    }
                }

                _cachedPodiumCount = count;
            }

            float w = Mathf.Min(640f, vw - 48f);
            float h = 122f + (_cachedPodiumCount * 36f);
            float x = (vw - w) * 0.5f;
            float y = Mathf.Max(110f, (vh - h) * 0.46f);

            GUI.Box(new Rect(x, y, w, h), GUIContent.none, _panelStyle);
            DrawGoldTrim(x, y, w, h);

            GUILayout.BeginArea(new Rect(x + 14f, y + 10f, w - 28f, h - 20f));
            GUILayout.Label("<color=#FFD97D><b>VALHEIM FLOOD — MATCH PODIUM &amp; SUPERLATIVES</b></color>", _podiumTitleStyle, OptLabelAuto);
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

        internal static bool ShouldShowSubmergedHazardOverlay(Player player)
        {
            if (!FloodStateMachine.IsLocalSubmerged || player == null || !DynamicWaterController.IsFloodActive)
            {
                return false;
            }

            FloodPhase phase = FloodStateMachine.CurrentPhase;
            if (phase != FloodPhase.FloodRise && phase != FloodPhase.Fight)
            {
                return false;
            }

            // Never render freezing-water vignette or banner when standing on a seaworthy ship deck,
            // steering the helm, attached to a vessel, or inside a ship hull volume.
            if (player.GetStandingOnShip() != null ||
                player.GetControlledShip() != null ||
                player.IsAttachedToShip() ||
                player.InNumShipVolumes > 0 ||
                DrakkarShipEngine.IsPlayerAboardSeaworthyShip(player))
            {
                return false;
            }

            // Only show freezing-water hazard border & banner when genuinely swimming/immersed in water.
            if (!player.IsSwimming() && !player.InLiquidSwimDepth())
            {
                return false;
            }

            if (player.transform.position.y >= DynamicWaterController.CurrentWaterY + 0.25f)
            {
                return false;
            }

            return true;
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

            KeyCode utilKey = FloodConfig.UtilityKey != null ? FloodConfig.UtilityKey.Value : KeyCode.P;
            if (utilKey != _lastSubmergedWarnKey || string.IsNullOrEmpty(SubmergedWarnContent.text))
            {
                _lastSubmergedWarnKey = utilKey;
                SubmergedWarnContent.text =
                    $"<color=#FF8872><b>FREEZING SERPENT WATER! Press [{FormatKeyCode(utilKey)}] to throw Basalt Bomb!</b></color>";
            }

            float warnW = Mathf.Min(540f, vw - 48f);
            float warnX = (vw - warnW) * 0.5f;
            float innerW = warnW - 24f;
            float textH = _centerWarnStyle.CalcHeight(SubmergedWarnContent, innerW);
            float warnH = Mathf.Max(48f, Mathf.Ceil(textH) + 18f);
            float warnY = ComputeUtilityBarY(vh) - warnH - 14f;
            GUI.Box(new Rect(warnX, warnY, warnW, warnH), GUIContent.none, _panelStyle);
            DrawGoldTrim(warnX, warnY, warnW, warnH);
            GUI.Label(
                new Rect(warnX + 12f, warnY + 9f, innerW, warnH - 18f),
                SubmergedWarnContent,
                _centerWarnStyle);
        }

        private static void DrawScoreboardOverlay(float vw, float vh)
        {
            float w = Mathf.Min(680f, vw - 48f);
            float h = Mathf.Min(420f, vh - 96f);
            float x = (vw - w) * 0.5f;
            float y = (vh - h) * 0.5f;

            GUI.Box(new Rect(x, y, w, h), GUIContent.none, _panelStyle);
            DrawGoldTrim(x, y, w, h);

            FloodGameMode mode = FloodStateMachine.CurrentMode;
            int round = FloodStateMachine.CurrentRound;
            int maxRounds = Math.Max(1, FloodStateMachine.MaxRounds);
            KeyCode sbKey = FloodConfig.ScoreboardKey != null ? FloodConfig.ScoreboardKey.Value : KeyCode.O;
            if (mode != _lastSbMode || round != _lastSbRound || maxRounds != _lastSbMaxRounds || sbKey != _lastSbKey)
            {
                _lastSbMode = mode;
                _lastSbRound = round;
                _lastSbMaxRounds = maxRounds;
                _lastSbKey = sbKey;
                string sbLabel = FormatKeyCode(sbKey);
                _cachedSbHeader =
                    $"<color=#FFD97D><b>VALHEIM FLOOD STANDINGS [{sbLabel}]</b></color>  —  <color=#F2E4C6>{FormatModeDisplayName(mode)} (Round {round}/{maxRounds})</color>";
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
                GUI.Label(new Rect(x + 14f, rowY + 8f, w - 28f, 24f), "<color=#D4C3A3>Waiting for scoreboard sync...</color>", _tableCellStyle);
                return;
            }

            int maxRows = Mathf.Min(rows.Count, MaxScoreboardRows);
            for (int i = 0; i < maxRows; i++)
            {
                ScoreboardRow r = rows[i];
                int damageRounded = Mathf.RoundToInt(r.DamageDealt);
                ref CachedScoreboardRow cached = ref CachedSbRows[i];

                if (!cached.Valid || cached.TeamId != r.TeamId)
                {
                    cached.TeamId = r.TeamId;
                    cached.TeamStr = $"#{r.TeamId}";
                }

                if (!cached.Valid || cached.Gold != r.Gold)
                {
                    cached.Gold = r.Gold;
                    cached.GoldStr = $"<color=#FFD97D>{r.Gold}g</color>";
                }

                if (!cached.Valid || cached.DamageRounded != damageRounded)
                {
                    cached.DamageRounded = damageRounded;
                    cached.DamageStr = damageRounded.ToString();
                }

                if (!cached.Valid || cached.RoundsWon != r.RoundsWon)
                {
                    cached.RoundsWon = r.RoundsWon;
                    cached.WinsStr = r.RoundsWon.ToString();
                }

                cached.Valid = true;

                GUI.Label(new Rect(x + 14f, rowY, 210f, 22f), r.DisplayName, _tableCellStyle);
                GUI.Label(new Rect(x + 228f, rowY, 70f, 22f), cached.TeamStr, _tableCellStyle);
                GUI.Label(new Rect(x + 302f, rowY, 90f, 22f), cached.GoldStr, _tableCellStyle);
                GUI.Label(new Rect(x + 396f, rowY, 100f, 22f), cached.DamageStr, _tableCellStyle);
                GUI.Label(new Rect(x + 500f, rowY, 70f, 22f), cached.WinsStr, _tableCellStyle);
                GUI.Label(new Rect(x + 574f, rowY, 90f, 22f), r.IsAlive ? StateAfloatRich : StateSunkRich, _tableCellStyle);
                rowY += 24f;
            }
        }

        private static void DrawGoldTrim(float x, float y, float w, float h)
        {
            if (_goldTrimTex == null)
            {
                return;
            }

            GUI.DrawTexture(new Rect(x, y, w, 2f), _goldTrimTex);
            GUI.DrawTexture(new Rect(x, y + h - 2f, w, 2f), _goldTrimTex);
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
            _lastHeaderMode = (FloodGameMode)(-1);
            _lastHeaderPhase = (FloodPhase)(-1);
            _lastHeaderSec = -1;
            _lastHeaderWave = -1;
            _lastHeaderTotalWaves = -1;
            _cachedTopHeader = string.Empty;

            _statusCacheValid = false;
            _lastStatusMode = (FloodGameMode)(-1);
            _lastStatusPhase = (FloodPhase)(-1);
            _lastStatusGold = int.MinValue;
            _lastStatusTeamGold = int.MinValue;
            _lastStatusBuoyPieces = int.MinValue;
            _lastStatusBuoyNetDeci = int.MinValue;
            _lastStatusBuoyAfloat = false;
            _lastStatusReady = -1;
            _lastStatusLiving = -1;
            _lastStatusShipwrightHull = string.Empty;
            _lastStatusRedHp = int.MinValue;
            _lastStatusRedMax = int.MinValue;
            _lastStatusBlueHp = int.MinValue;
            _lastStatusBlueMax = int.MinValue;
            _lastStatusArmadaEnemies = int.MinValue;
            _lastStatusArmadaIntermission = false;
            _lastStatusArmadaPct = int.MinValue;
            _lastStatusArmadaHazards = 0;
            _lastStatusShopKey = string.Empty;
            _lastStatusKeySig = string.Empty;
            _cachedStatusLine = string.Empty;

            _lastUtilKey = KeyCode.None;
            _lastUtilShopKey = KeyCode.None;
            _lastUtilSbKey = KeyCode.None;
            _lastUtilMode = (FloodGameMode)(-1);
            _lastUtilCdDeci = int.MinValue;
            _lastUtilBasaltCharges = -1;
            _cachedUtilPrompt = string.Empty;

            _lastRepairPct = -1;
            _cachedRepairLine = string.Empty;

            _lastSbMode = (FloodGameMode)(-1);
            _lastSbRound = -1;
            _lastSbMaxRounds = -1;
            _lastSbKey = KeyCode.None;
            _lastBannerKeySig = string.Empty;
            _cachedSbHeader = string.Empty;
            Array.Clear(CachedSbRows, 0, CachedSbRows.Length);

            _lastSubmergedWarnKey = KeyCode.None;
            SubmergedWarnContent.text = string.Empty;

            _lastBannerRef = null;
            _cachedBannerTitle = string.Empty;
            _cachedBannerSubtitle = string.Empty;
            _cachedBannerSingleLine = string.Empty;
            BannerSingleLineContent.text = string.Empty;
            TopHeaderContent.text = string.Empty;
            TopStatusContent.text = string.Empty;
            UtilPromptContent.text = string.Empty;

            _lastAwardsRef = null;
            _cachedPodiumChampionLine = string.Empty;
            _cachedPodiumCount = 0;
        }

        // -----------------------------------------------------------------
        // Top-Right Tactical Radar Nautical Styling (Warm Dark-Oak / Fjord-Slate + Bronze Compass Border)
        // -----------------------------------------------------------------

        private static void UpdateNauticalRadarStyling()
        {
            Minimap minimap = Minimap.instance;
            RawImage smallMap = minimap != null ? minimap.m_mapImageSmall : null;
            bool shouldStyle =
                FloodStateMachine.IsMatchActive &&
                FloodTacticalRadar.IsRadarActive &&
                smallMap != null &&
                !Minimap.IsOpen();

            if (!shouldStyle)
            {
                if (_radarStyleApplied)
                {
                    if (_styledSmallMapImage != null)
                    {
                        _styledSmallMapImage.color = _originalSmallMapColor;
                    }

                    if (_radarBackdropGo != null)
                    {
                        _radarBackdropGo.SetActive(false);
                    }

                    if (_radarCompassFrameGo != null)
                    {
                        _radarCompassFrameGo.SetActive(false);
                    }

                    _radarStyleApplied = false;
                }

                return;
            }

            if (_styledSmallMapImage != smallMap)
            {
                if (_styledSmallMapImage != null && _radarStyleApplied)
                {
                    _styledSmallMapImage.color = _originalSmallMapColor;
                }

                _styledSmallMapImage = smallMap;
                _originalSmallMapColor = smallMap.color;
                DestroyRadarStyleObjectsOnly();
            }

            EnsureNauticalRadarOverlays(smallMap);

            // Keep the floating circular Norse nautical compass medallion vibrant & crisp
            Color targetColor = new Color(1.0f, 1.0f, 1.0f, 0.96f);
            if (smallMap.color != targetColor)
            {
                smallMap.color = targetColor;
            }

            if (_radarBackdropGo != null && !_radarBackdropGo.activeSelf)
            {
                _radarBackdropGo.SetActive(true);
            }

            if (_radarCompassFrameGo != null && !_radarCompassFrameGo.activeSelf)
            {
                _radarCompassFrameGo.SetActive(true);
            }

            _radarStyleApplied = true;
        }

        private static void EnsureNauticalRadarOverlays(RawImage smallMap)
        {
            if (smallMap == null)
            {
                return;
            }

            if (_radarBackdropTex == null)
            {
                _radarBackdropTex = BuildNauticalRadarBackdropTexture();
            }

            if (_radarCompassFrameTex == null)
            {
                _radarCompassFrameTex = BuildNauticalCompassFrameTexture();
            }

            Transform parent = smallMap.transform.parent;
            if (_radarBackdropGo == null && parent != null)
            {
                _radarBackdropGo = new GameObject("ValheimFlood_NauticalRadarBackdrop")
                {
                    hideFlags = HideFlags.HideAndDontSave
                };
                RectTransform bgRt = _radarBackdropGo.AddComponent<RectTransform>();
                bgRt.SetParent(parent, false);
                CopyRectTransform(smallMap.rectTransform, bgRt);
                int mapIdx = smallMap.transform.GetSiblingIndex();
                bgRt.SetSiblingIndex(mapIdx);

                RawImage bgImg = _radarBackdropGo.AddComponent<RawImage>();
                bgImg.texture = _radarBackdropTex;
                bgImg.color = Color.white;
                bgImg.raycastTarget = false;
            }

            if (_radarCompassFrameGo == null)
            {
                _radarCompassFrameGo = new GameObject("ValheimFlood_NauticalRadarBezel")
                {
                    hideFlags = HideFlags.HideAndDontSave
                };
                RectTransform fgRt = _radarCompassFrameGo.AddComponent<RectTransform>();
                fgRt.SetParent(smallMap.transform, false);
                fgRt.anchorMin = Vector2.zero;
                fgRt.anchorMax = Vector2.one;
                fgRt.offsetMin = Vector2.zero;
                fgRt.offsetMax = Vector2.zero;
                fgRt.localScale = Vector3.one;

                RawImage fgImg = _radarCompassFrameGo.AddComponent<RawImage>();
                fgImg.texture = _radarCompassFrameTex;
                fgImg.color = Color.white;
                fgImg.raycastTarget = false;
            }
        }

        private static void CopyRectTransform(RectTransform src, RectTransform dst)
        {
            if (src == null || dst == null)
            {
                return;
            }

            dst.anchorMin = src.anchorMin;
            dst.anchorMax = src.anchorMax;
            dst.pivot = src.pivot;
            dst.anchoredPosition = src.anchoredPosition;
            dst.sizeDelta = src.sizeDelta;
            dst.localRotation = src.localRotation;
            dst.localScale = src.localScale;
        }

        private static Texture2D BuildNauticalRadarBackdropTexture()
        {
            const int size = 128;
            const float center = 63.5f;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = "ValheimFlood_NauticalRadarBackdropTex",
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };

            var pixels = new Color32[size * size];
            Color32 transparent = new Color32(0, 0, 0, 0);
            Color32 fjordBacking = new Color32(8, 20, 28, 180);

            for (int y = 0; y < size; y++)
            {
                float dy = y - center;
                for (int x = 0; x < size; x++)
                {
                    float dx = x - center;
                    float dist = Mathf.Sqrt((dx * dx) + (dy * dy));
                    if (dist > 63.6f)
                    {
                        pixels[(y * size) + x] = transparent;
                    }
                    else if (dist > 60.5f)
                    {
                        float shadowT = Mathf.Clamp01((63.6f - dist) / 3.1f);
                        pixels[(y * size) + x] = new Color32(6, 10, 14, (byte)Mathf.RoundToInt(shadowT * shadowT * 165f));
                    }
                    else
                    {
                        pixels[(y * size) + x] = fjordBacking;
                    }
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(false, true);
            return tex;
        }

        private static Texture2D BuildNauticalCompassFrameTexture()
        {
            const int size = 128;
            const float center = 63.5f;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = "ValheimFlood_NauticalRadarBezelTex",
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };

            // Purely circular subtle curved-glass specular highlight with 100% transparent corners
            // so ZERO square frame ever obscures FloodTacticalRadar's floating circular compass medallion.
            var pixels = new Color32[size * size];
            Color32 transparent = new Color32(0, 0, 0, 0);

            for (int y = 0; y < size; y++)
            {
                float dy = y - center;
                for (int x = 0; x < size; x++)
                {
                    float dx = x - center;
                    float dist = Mathf.Sqrt((dx * dx) + (dy * dy));
                    int idx = (y * size) + x;

                    if (dist > 57.5f)
                    {
                        pixels[idx] = transparent;
                    }
                    else
                    {
                        float sheen = Mathf.Clamp01(((-dx * 0.55f) + (dy * 0.83f)) / 57.5f);
                        byte alpha = (byte)Mathf.RoundToInt(sheen * sheen * 20f);
                        pixels[idx] = new Color32(210, 232, 240, alpha);
                    }
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(false, true);
            return tex;
        }

        private static void DestroyRadarStyleObjectsOnly()
        {
            if (_radarBackdropGo != null)
            {
                UnityEngine.Object.Destroy(_radarBackdropGo);
                _radarBackdropGo = null;
            }

            if (_radarCompassFrameGo != null)
            {
                UnityEngine.Object.Destroy(_radarCompassFrameGo);
                _radarCompassFrameGo = null;
            }
        }

        private static void DisposeNauticalRadarStyling()
        {
            if (_styledSmallMapImage != null && _radarStyleApplied)
            {
                _styledSmallMapImage.color = _originalSmallMapColor;
            }

            _styledSmallMapImage = null;
            _radarStyleApplied = false;
            DestroyRadarStyleObjectsOnly();
            DestroyTex(ref _radarBackdropTex);
            DestroyTex(ref _radarCompassFrameTex);
        }

        // -----------------------------------------------------------------
        // Harmony Patch — KeyHints.UpdateHints()
        // Suppresses vanilla bottom-right KeyHints (e.g. "Left System") while
        // Flood's diegetic bottom control hint strip is visible.
        // -----------------------------------------------------------------

        [HarmonyPatch(typeof(KeyHints), nameof(KeyHints.UpdateHints), new Type[0])]
        [HarmonyPrefix]
        private static bool KeyHints_UpdateHints_Prefix(KeyHints __instance)
        {
            if (GUIManager.IsHeadless() || !FloodStateMachine.IsMatchActive || Menu.IsVisible())
            {
                return true;
            }

            if (__instance != null)
            {
                __instance.DisableAll();
            }

            return false;
        }

        // -----------------------------------------------------------------
        // Harmony Patch — EnemyHud.UpdateHuds(Player, Sadle, float)
        // Exact Valheim 1.0 spelling: Sadle (single 'd').
        // -----------------------------------------------------------------

        /// <summary>
        /// Pure-C# EnemyHud visibility rule: preserves PvE combat monster health bars (Serpent,
        /// BonemawSerpent, Draugr, Charred, Gjall, FallenValkyrie, Skeleton) in RagnarokArmada,
        /// Overtime, and active naval battles instead of hiding non-Player creatures.
        /// </summary>
        public static bool ShouldShowEnemyHudForCreature(FloodGameMode mode, bool isOvertime, string creatureName)
            => FloodHudObjectiveHelper.ShouldShowEnemyHudForCreature(mode, isOvertime, creatureName);

        [HarmonyPatch(typeof(EnemyHud), nameof(EnemyHud.UpdateHuds), new[] { typeof(Player), typeof(Sadle), typeof(float) })]
        [HarmonyPostfix]
        private static void EnemyHud_UpdateHuds_Postfix(EnemyHud __instance, Player player, Sadle sadle, float dt)
        {
            if (GUIManager.IsHeadless() || !FloodStateMachine.IsMatchActive || __instance == null || __instance.m_huds == null)
            {
                return;
            }

            FloodGameMode mode = FloodStateMachine.CurrentMode;
            bool isOvertime = FloodStateMachine.IsSuddenTideOvertime;

            foreach (KeyValuePair<Character, EnemyHud.HudData> kvp in __instance.m_huds)
            {
                Character c = kvp.Key;
                EnemyHud.HudData hud = kvp.Value;
                if (c == null || hud == null || hud.m_gui == null)
                {
                    continue;
                }

                // Preserve PvE enemy health bars (Serpent, BonemawSerpent, Draugr, Charred, Gjall,
                // FallenValkyrie, Skeleton) in RagnarokArmada and Overtime; suppress only harmless ambient fauna.
                if (!(c is Player))
                {
                    string creatureName = c.gameObject != null ? c.gameObject.name : c.m_name;
                    if (!ShouldShowEnemyHudForCreature(mode, isOvertime, creatureName))
                    {
                        if (hud.m_gui.activeSelf)
                        {
                            hud.m_gui.SetActive(false);
                        }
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
        // Style Initialization (Weathered Dark-Oak & Hammered Gold)
        // -----------------------------------------------------------------

        private static void EnsureStyles()
        {
            if (_stylesReady)
            {
                return;
            }

            // Linear-corrected Norse Dark Charred-Oak Fill & Hammered-Bronze Trim (Valheim Party Suite visual language)
            _panelBgTex = MakeTex(new Color(0.026f, 0.018f, 0.012f, 0.96f));
            _topPillBgTex = MakeTex(new Color(0.032f, 0.022f, 0.014f, 0.90f));
            _topPillBorderTex = MakeTex(new Color(0.68f, 0.48f, 0.20f, 0.92f));
            _topPillHighlightTex = MakeTex(new Color(0.95f, 0.78f, 0.44f, 0.28f));
            _topPillInnerShadeTex = MakeTex(new Color(0.008f, 0.005f, 0.003f, 0.48f));
            _bannerBgTex = MakeTex(new Color(0.026f, 0.018f, 0.012f, 0.96f));
            _podiumCardTex = MakeTex(new Color(0.048f, 0.034f, 0.022f, 0.95f));
            _barBgTex = MakeTex(new Color(0.018f, 0.012f, 0.008f, 0.94f));
            _barGoldTex = MakeTex(new Color(0.76f, 0.46f, 0.10f, 0.98f));
            _hullBarBgTex = MakeTex(new Color(0.014f, 0.010f, 0.008f, 0.92f));
            _hullBarEmeraldTex = MakeTex(new Color(0.14f, 0.62f, 0.28f, 0.98f));
            _hullBarGoldTex = MakeTex(new Color(0.84f, 0.56f, 0.14f, 0.98f));
            _hullBarCrimsonTex = MakeTex(new Color(0.76f, 0.16f, 0.12f, 0.98f));
            _goldTrimTex = MakeTex(new Color(255f / 255f, 224f / 255f, 130f / 255f, 0.98f));
            _vignetteTex = MakeTex(Color.white);

            Color shadowColor = new Color(0.06f, 0.04f, 0.02f, 0.90f);
            Color goldTextColor = new Color(1.0f, 0.886f, 0.580f, 1f);       // #FFE294
            Color parchmentStatusColor = new Color(0.910f, 0.847f, 0.722f, 1f); // #E8D8B8
            Color warmParchmentColor = new Color(0.949f, 0.894f, 0.776f, 1f);   // #F2E4C6

            _panelStyle = new GUIStyle(GUI.skin.box)
            {
                normal = { background = _panelBgTex }
            };

            _topPillStyle = new GUIStyle(GUI.skin.box)
            {
                border = new RectOffset(0, 0, 0, 0),
                padding = new RectOffset(0, 0, 0, 0),
                normal = { background = _topPillBgTex }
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

            _hudHeaderStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 15,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
                richText = false,
                normal = { textColor = goldTextColor }
            };

            _hudHeaderShadowStyle = new GUIStyle(_hudHeaderStyle)
            {
                normal = { textColor = shadowColor }
            };

            _hudStatusStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 12,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
                richText = false,
                padding = new RectOffset(0, 0, 0, 3),
                normal = { textColor = parchmentStatusColor }
            };

            _hudStatusShadowStyle = new GUIStyle(_hudStatusStyle)
            {
                normal = { textColor = shadowColor }
            };

            _hudObjectiveStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 11,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
                richText = true,
                wordWrap = true,
                normal = { textColor = goldTextColor }
            };

            _hudPromptStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 12,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
                richText = false,
                normal = { textColor = parchmentStatusColor }
            };

            _hudPromptShadowStyle = new GUIStyle(_hudPromptStyle)
            {
                normal = { textColor = shadowColor }
            };

            _topTitleStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 14,
                alignment = TextAnchor.MiddleCenter,
                richText = true,
                normal = { textColor = warmParchmentColor }
            };

            _bannerSingleLineStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 13,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
                richText = true,
                normal = { textColor = goldTextColor }
            };

            _bannerTitleStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 22,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
                richText = true,
                normal = { textColor = goldTextColor }
            };

            _bannerSubStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 13,
                alignment = TextAnchor.MiddleCenter,
                richText = true,
                normal = { textColor = warmParchmentColor }
            };

            _podiumTitleStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 17,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
                richText = true,
                normal = { textColor = goldTextColor }
            };

            _podiumChampStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 15,
                alignment = TextAnchor.MiddleCenter,
                richText = true,
                normal = { textColor = warmParchmentColor }
            };

            _centerWarnStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 13,
                alignment = TextAnchor.MiddleCenter,
                richText = true,
                wordWrap = true,
                normal = { textColor = new Color(1f, 253f / 255f, 247f / 255f, 1f) }
            };

            _tableHeaderStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 12,
                richText = true,
                normal = { textColor = new Color(1.0f, 0.851f, 0.490f, 1f) } // #FFD97D
            };

            _tableCellStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 12,
                richText = true,
                normal = { textColor = warmParchmentColor }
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
