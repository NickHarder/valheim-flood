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
        private static readonly GUIContent SubmergedWarnContent =
            new GUIContent("<color=#FF8872><b>FREEZING SERPENT WATER! Press [P] to throw Basalt Bomb!</b></color>");

        // Cached IMGUI textures & styles (Weathered Dark-Oak & Hammered Gold)
        private static bool _stylesReady;
        private static Texture2D _panelBgTex;
        private static Texture2D _bannerBgTex;
        private static Texture2D _podiumCardTex;
        private static Texture2D _barBgTex;
        private static Texture2D _barGoldTex;
        private static Texture2D _goldTrimTex;
        private static Texture2D _vignetteTex;

        private static GUIStyle _panelStyle;
        private static GUIStyle _bannerStyle;
        private static GUIStyle _podiumCardStyle;
        private static GUIStyle _hudHeaderStyle;
        private static GUIStyle _hudHeaderShadowStyle;
        private static GUIStyle _hudStatusStyle;
        private static GUIStyle _hudStatusShadowStyle;
        private static GUIStyle _hudPromptStyle;
        private static GUIStyle _hudPromptShadowStyle;
        private static GUIStyle _topTitleStyle;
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
        private static int _lastStatusArmadaSec = int.MinValue;
        private static int _lastStatusArmadaPct = int.MinValue;
        private static byte _lastStatusArmadaHazards;
        private static bool _statusCacheValid;
        private static string _cachedStatusLine = string.Empty;

        // Dirty-checked string cache: Bottom-Center Diegetic Utility Prompt
        private static KeyCode _lastUtilKey = KeyCode.None;
        private static FloodGameMode _lastUtilMode = (FloodGameMode)(-1);
        private static int _lastUtilCdDeci = int.MinValue;
        private static int _lastUtilBasaltCharges = -1;
        private static string _cachedUtilPrompt = string.Empty;

        private static int _lastRepairPct = -1;
        private static string _cachedRepairLine = string.Empty;

        // Dirty-checked string cache: Scoreboard Header
        private static FloodGameMode _lastSbMode = (FloodGameMode)(-1);
        private static int _lastSbRound = -1;
        private static int _lastSbMaxRounds = -1;
        private static string _cachedSbHeader = string.Empty;

        // Dirty-checked cache: Remote Phase Banner
        private static FloodPhaseBannerData _lastBannerRef;
        private static string _cachedBannerTitle = string.Empty;
        private static string _cachedBannerSubtitle = string.Empty;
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
            ResetStringCaches();
            ResetArmadaWaveState();
            FloodIconAtlas.Dispose();
            DestroyTex(ref _panelBgTex);
            DestroyTex(ref _bannerBgTex);
            DestroyTex(ref _podiumCardTex);
            DestroyTex(ref _barBgTex);
            DestroyTex(ref _barGoldTex);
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

        public static void ShowToast(string message, float durationSec = 3.5f)
        {
            if (GUIManager.IsHeadless() || string.IsNullOrEmpty(message))
            {
                return;
            }

            _toastMessage = message;
            _cachedToastFormatted = "<color=#FFE082><b>" + message + "</b></color>";
            ToastContent.text = _cachedToastFormatted;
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

                // 2. Ultra-minimal transparent top-center Gold header + Parchment status line (0 boxes!)
                DrawDiegeticTopHud(vw);

                // 3. Subtle compact bottom-center drop-shadowed prompt at ComputeUtilityBarY(vh) (0 box!)
                DrawDiegeticUtilityPrompt(vw, vh);

                // 4. Transient Event Toast Banner (dynamic word-wrapped height, min 48f, cleanly at Y = 66f below top header)
                float topStackBottom = 66f;
                if (!string.IsNullOrEmpty(_toastMessage) && Time.unscaledTime <= _toastUntilTime)
                {
                    float toastW = Mathf.Min(560f, vw - 48f);
                    float toastX = (vw - toastW) * 0.5f;
                    float toastY = 66f;
                    float innerW = toastW - 24f;
                    float textH = _centerWarnStyle.CalcHeight(ToastContent, innerW);
                    float toastH = Mathf.Max(48f, Mathf.Ceil(textH) + 18f);
                    GUI.Box(new Rect(toastX, toastY, toastW, toastH), GUIContent.none, _panelStyle);
                    DrawGoldTrim(toastX, toastY, toastW, toastH);
                    GUI.Label(new Rect(toastX + 12f, toastY + 9f, innerW, toastH - 18f), ToastContent, _centerWarnStyle);
                    topStackBottom = toastY + toastH;
                }

                // 5. Transient 3s Remote Phase Banner (with fade-out)
                if (FloodStateMachine.ActivePhaseBanner != null && FloodStateMachine.ActivePhaseBannerRemainingSec > 0f)
                {
                    DrawRemotePhaseBanner(
                        FloodStateMachine.ActivePhaseBanner,
                        FloodStateMachine.ActivePhaseBannerRemainingSec,
                        vw,
                        vh,
                        topStackBottom + 12f);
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
        // Ultra-Minimal Diegetic HUD (Zero Permanent Boxes, 90% Pure Screen)
        // -----------------------------------------------------------------

        private static void DrawDiegeticTopHud(float vw)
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
            }

            float lineW = Mathf.Max(320f, vw - 64f);
            float lineX = (vw - lineW) * 0.5f;

            // 1. Clean Valheim Gold (#FFE294) drop-shadowed title at y = 14f (0 box)
            DrawShadowedText(new Rect(lineX, 14f, lineW, 24f), _cachedTopHeader, _hudHeaderStyle, _hudHeaderShadowStyle);

            // 2. Single crisp warm parchment (#E8D8B8) drop-shadowed status line at y = 40f (0 box)
            UpdateDiegeticStatusLine(mode, phase);
            if (!string.IsNullOrEmpty(_cachedStatusLine))
            {
                DrawShadowedText(new Rect(lineX, 40f, lineW, 22f), _cachedStatusLine, _hudStatusStyle, _hudStatusShadowStyle);
            }
        }

        private static void UpdateDiegeticStatusLine(FloodGameMode mode, FloodPhase phase)
        {
            // Lobby / RoundEnd / MatchOver / Idle: surface concise objective guidance cleanly
            if (phase == FloodPhase.Idle ||
                phase == FloodPhase.Lobby ||
                phase == FloodPhase.RoundEnd ||
                phase == FloodPhase.MatchOver)
            {
                if (!_statusCacheValid || mode != _lastStatusMode || phase != _lastStatusPhase)
                {
                    _statusCacheValid = true;
                    _lastStatusMode = mode;
                    _lastStatusPhase = phase;
                    _cachedStatusLine = FloodHudObjectiveHelper.FormatPhaseObjectiveCue(mode, phase);
                }

                return;
            }

            int personalGold = FloodStateMachine.LocalPersonalGold;
            int teamGold = FloodStateMachine.LocalTeamGold;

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
                    blueMax != _lastStatusBlueMax)
                {
                    _statusCacheValid = true;
                    _lastStatusMode = mode;
                    _lastStatusPhase = phase;
                    _lastStatusGold = personalGold;
                    _lastStatusRedHp = redHp;
                    _lastStatusRedMax = redMax;
                    _lastStatusBlueHp = blueHp;
                    _lastStatusBlueMax = blueMax;

                    string fleetPart = (red != null && blue != null)
                        ? $"Red {redHp}/{redMax} vs Blue {blueHp}/{blueMax}"
                        : "Fleets Deploying";
                    _cachedStatusLine = $"{fleetPart}  •  {personalGold}g  •  [N] Armory";
                }

                return;
            }

            if (mode == FloodGameMode.RagnarokArmada)
            {
                ShipZoneState flagship = DrakkarShipEngine.RedShipState;
                int hullHp = flagship != null ? Mathf.RoundToInt(flagship.HullHp) : -1;
                int hullMax = flagship != null ? Mathf.RoundToInt(flagship.HullMaxHp) : -1;
                int hullPct = Mathf.RoundToInt(ArmadaFlagshipHullPct * 100f);
                int enemies = ArmadaEnemiesRemaining;
                bool isIntermission = ArmadaIsIntermission;
                int interSec = Mathf.CeilToInt(ArmadaWaveTimerSec);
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
                    interSec != _lastStatusArmadaSec ||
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
                    _lastStatusArmadaSec = interSec;
                    _lastStatusArmadaHazards = hazards;

                    string hullPart = flagship != null
                        ? $"Drakkar Hull {hullHp}/{hullMax}"
                        : $"Drakkar Hull {hullPct}%";
                    string wavePart = isIntermission
                        ? $"Intermission {interSec}s"
                        : $"Enemies {enemies}";
                    string hazardPart = FormatCompactHazards(hazards);
                    _cachedStatusLine = string.IsNullOrEmpty(hazardPart)
                        ? $"{hullPart}  •  {wavePart}  •  {personalGold}g  •  [N] Armory"
                        : $"{hullPart}  •  {wavePart}  •  {hazardPart}  •  {personalGold}g  •  [N] Armory";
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
                !string.Equals(hullCacheKey, _lastStatusShipwrightHull, StringComparison.Ordinal))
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
                    _cachedStatusLine = $"{buoyPart}  •  Ready {ready}/{living}  •  {goldPart}  •  [N] Shipwright";
                }
                else
                {
                    _cachedStatusLine = $"{buoyPart}  •  {goldPart}  •  [N] Shipwright";
                }
            }
        }

        private static void DrawDiegeticUtilityPrompt(float vw, float vh)
        {
            float y = ComputeUtilityBarY(vh);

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
                if (isWarshipUtility)
                {
                    string statusPart = cdDeci > 0 ? $"CD {cdDeci * 0.1f:F1}s" : "READY";
                    _cachedUtilPrompt = $"[{keyName}] Plank Repair ({statusPart})  •  [N] Armory  •  [O] Standings";
                }
                else
                {
                    string bombPart = cdDeci > 0
                        ? $"x{charges}, CD {cdDeci * 0.1f:F1}s"
                        : $"x{charges}";
                    _cachedUtilPrompt = $"[{keyName}] Basalt Bomb ({bombPart})  •  [N] Shipwright  •  [O] Standings";
                }
            }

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
                float barY = y - 22f;
                DrawProgressBar(new Rect(barX, barY, barW, 14f), repairProgress, _barGoldTex);
                DrawShadowedText(new Rect(barX, barY - 2f, barW, 18f), _cachedRepairLine, _hudPromptStyle, _hudPromptShadowStyle);
            }

            float promptW = Mathf.Max(320f, vw - 64f);
            float promptX = (vw - promptW) * 0.5f;
            DrawShadowedText(new Rect(promptX, y, promptW, 22f), _cachedUtilPrompt, _hudPromptStyle, _hudPromptShadowStyle);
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

        private static string FormatModeDisplayName(FloodGameMode mode)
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

        private static string FormatShortPhaseName(FloodPhase phase)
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

        private static void DrawRemotePhaseBanner(FloodPhaseBannerData banner, float remainingSec, float vw, float vh, float minBannerY)
        {
            if (!ReferenceEquals(banner, _lastBannerRef))
            {
                _lastBannerRef = banner;
                string safeHex = string.IsNullOrWhiteSpace(banner.AccentHex) ? "#FFD97D" : banner.AccentHex.Trim();
                if (!ColorUtility.TryParseHtmlString(safeHex, out Color parsed))
                {
                    parsed = new Color(0.784f, 0.608f, 0.235f, 1f);
                    safeHex = "#FFD97D";
                }

                _cachedBannerAccent = parsed;
                _cachedBannerTitle = $"<color={safeHex}><b>{banner.Title ?? string.Empty}</b></color>";
                _cachedBannerSubtitle = $"<color=#F2E4C6>{banner.Subtitle ?? string.Empty}</color>";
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
            float y = Mathf.Max(minBannerY, Mathf.Max(110f, vh * 0.19f));

            Color prevColor = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, alpha);
            GUI.Box(new Rect(x, y, w, h), GUIContent.none, _bannerStyle);

            Color stripe = _cachedBannerAccent;
            stripe.a = alpha * 0.95f;
            GUI.color = stripe;
            GUI.DrawTexture(new Rect(x, y, w, 2f), _vignetteTex);
            GUI.DrawTexture(new Rect(x, y + h - 2f, w, 2f), _vignetteTex);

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

            if (player.GetStandingOnShip() != null)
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
            if (mode != _lastSbMode || round != _lastSbRound || maxRounds != _lastSbMaxRounds)
            {
                _lastSbMode = mode;
                _lastSbRound = round;
                _lastSbMaxRounds = maxRounds;
                _cachedSbHeader =
                    $"<color=#FFD97D><b>VALHEIM FLOOD STANDINGS [O]</b></color>  —  <color=#F2E4C6>{mode} (Round {round}/{maxRounds})</color>";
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

            int maxRows = Mathf.Min(rows.Count, 12);
            for (int i = 0; i < maxRows; i++)
            {
                ScoreboardRow r = rows[i];
                GUI.Label(new Rect(x + 14f, rowY, 210f, 22f), r.DisplayName, _tableCellStyle);
                GUI.Label(new Rect(x + 228f, rowY, 70f, 22f), $"#{r.TeamId}", _tableCellStyle);
                GUI.Label(new Rect(x + 302f, rowY, 90f, 22f), $"<color=#FFD97D>{r.Gold}g</color>", _tableCellStyle);
                GUI.Label(new Rect(x + 396f, rowY, 100f, 22f), $"{r.DamageDealt:F0}", _tableCellStyle);
                GUI.Label(new Rect(x + 500f, rowY, 70f, 22f), r.RoundsWon.ToString(), _tableCellStyle);
                GUI.Label(new Rect(x + 574f, rowY, 90f, 22f), r.IsAlive ? "<color=#94E89B>Afloat</color>" : "<color=#FF7868>Sunk</color>", _tableCellStyle);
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
            _lastStatusArmadaSec = int.MinValue;
            _lastStatusArmadaPct = int.MinValue;
            _lastStatusArmadaHazards = 0;
            _cachedStatusLine = string.Empty;

            _lastUtilKey = KeyCode.None;
            _lastUtilMode = (FloodGameMode)(-1);
            _lastUtilCdDeci = int.MinValue;
            _lastUtilBasaltCharges = -1;
            _cachedUtilPrompt = string.Empty;

            _lastRepairPct = -1;
            _cachedRepairLine = string.Empty;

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
        // Style Initialization (Weathered Dark-Oak & Hammered Gold)
        // -----------------------------------------------------------------

        private static void EnsureStyles()
        {
            if (_stylesReady)
            {
                return;
            }

            // High-Contrast Obsidian-Oak (#0D0906 / #16100B) + Bright Gold (#FFE082) + Warm-White (#FFFDF7)
            _panelBgTex = MakeTex(new Color(13f / 255f, 9f / 255f, 6f / 255f, 0.97f));
            _bannerBgTex = MakeTex(new Color(13f / 255f, 9f / 255f, 6f / 255f, 0.98f));
            _podiumCardTex = MakeTex(new Color(22f / 255f, 16f / 255f, 11f / 255f, 0.96f));
            _barBgTex = MakeTex(new Color(13f / 255f, 9f / 255f, 6f / 255f, 0.94f));
            _barGoldTex = MakeTex(new Color(201f / 255f, 131f / 255f, 26f / 255f, 0.98f));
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
                fontSize = 17,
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
                fontSize = 13,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
                richText = false,
                normal = { textColor = parchmentStatusColor }
            };

            _hudStatusShadowStyle = new GUIStyle(_hudStatusStyle)
            {
                normal = { textColor = shadowColor }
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
