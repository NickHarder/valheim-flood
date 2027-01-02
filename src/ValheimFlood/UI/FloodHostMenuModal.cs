#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using Jotunn.Managers;
using UnityEngine;
using ValheimFlood.Arena;
using ValheimFlood.Audio;
using ValheimFlood.Config;
using ValheimFlood.Core;
using ValheimFlood.Match;

namespace ValheimFlood.UI
{
    /// <summary>
    /// [F7] Zero-console 1-click Host Control Panel IMGUI modal (guarded by !GUIManager.IsHeadless()).
    /// Supports Mode picker, dynamic Sky Basin picker (built-in + custom captured harbors),
    /// "Capture Nearby Harbor" UI authoring, Ship Class picker, AI Bot stepper (0..3),
    /// Balance Profile selector, live Balance steppers, Valheim 1.0 Twists & Polish 1-click toggles,
    /// Start/Skip/Stop controls, and a live cross-mod mutex status banner.
    /// </summary>
    public static class FloodHostMenuModal
    {
        private enum HostModalTab
        {
            HostControls = 0,
            HowToPlay = 1
        }

        // Cached static GUILayoutOption arrays for near-zero GC
        private static readonly GUILayoutOption[] OptNone = Array.Empty<GUILayoutOption>();
        private static readonly GUILayoutOption[] OptCloseButton = { GUILayout.Width(104f), GUILayout.Height(28f) };
        private static readonly GUILayoutOption[] OptTabButton = { GUILayout.Height(30f) };
        private static readonly GUILayoutOption[] OptScrollExpand = { GUILayout.ExpandHeight(true) };
        private static readonly GUILayoutOption[] OptModeButton = { GUILayout.Height(32f) };
        private static readonly GUILayoutOption[] OptBasinButton = { GUILayout.Height(30f) };
        private static readonly GUILayoutOption[] OptCoastActionButton = { GUILayout.Height(30f) };
        private static readonly GUILayoutOption[] OptStepBtn26 = { GUILayout.Width(34f), GUILayout.Height(26f) };
        private static readonly GUILayoutOption[] OptStepBtn24 = { GUILayout.Width(34f), GUILayout.Height(24f) };
        private static readonly GUILayoutOption[] OptStepBtn28 = { GUILayout.Width(34f), GUILayout.Height(28f) };
        private static readonly GUILayoutOption[] OptWidth42 = { GUILayout.Width(42f) };
        private static readonly GUILayoutOption[] OptWidth54 = { GUILayout.Width(54f) };
        private static readonly GUILayoutOption[] OptWidth96 = { GUILayout.Width(96f) };
        private static readonly GUILayoutOption[] OptWidth130 = { GUILayout.Width(130f) };
        private static readonly GUILayoutOption[] OptWidth190 = { GUILayout.Width(190f) };
        private static readonly GUILayoutOption[] OptWidth220 = { GUILayout.Width(220f) };
        private static readonly GUILayoutOption[] OptWidth240 = { GUILayout.Width(240f) };
        private static readonly GUILayoutOption[] OptLoadProfileBtn = { GUILayout.Width(118f), GUILayout.Height(28f) };
        private static readonly GUILayoutOption[] OptSaveProfileBtn = { GUILayout.Width(86f), GUILayout.Height(28f) };
        private static readonly GUILayoutOption[] OptSaveProfileInput = { GUILayout.Width(150f), GUILayout.Height(26f) };
        private static readonly GUILayoutOption[] OptCaptureInput = { GUILayout.Width(160f), GUILayout.Height(26f) };
        private static readonly GUILayoutOption[] OptCaptureBtn = { GUILayout.Width(96f), GUILayout.Height(28f) };
        private static readonly GUILayoutOption[] OptToggleCol = { GUILayout.Width(360f), GUILayout.Height(24f) };
        private static readonly GUILayoutOption[] OptIcon18 = { GUILayout.Width(18f), GUILayout.Height(18f) };
        private static readonly GUILayoutOption[] OptFooterAction = { GUILayout.Height(38f) };
        private static readonly string[] SixBuiltInBasinFallbackNames =
        {
            "MeadhallBasin",
            "DvergrAtoll",
            "AshlandsCaldera",
            "DeepNorthIceFjord",
            "SunkenSwampCrypts",
            "PlainsFulingLagoon"
        };
        private static HostModalTab _activeTab = HostModalTab.HostControls;
        private static Vector2 _guideScrollPos;

        private static bool _isOpen;
        private static bool _isBlockingInput;
        private static Vector2 _scrollPos;

        // Pending host selection state
        private static bool _selectionInitialized;
        private static FloodGameMode _selectedMode = FloodGameMode.ClassicFlood;
        private static string _selectedBasin = "MeadhallBasin";
        private static FloodShipClass _selectedShip = FloodShipClass.Drakkar;
        private static int _selectedBotCount = 2;

        // Discovered basins (built-in + custom captured)
        private static string[] _availableBasins = FloodBasinManager.BuiltInBasinNames;

        // Capture Nearby Harbor state
        private static string _captureHarborName = "MyHarbor";
        private static float _captureRadius = 36f;
        private static bool _captureAutoClearBays = true;

        // Profile selector state
        private static List<string> _profiles = new List<string>();
        private static int _selectedProfileIndex;
        private static string _saveProfileInput = "party_custom";

        // Feedback toast
        private static string _feedbackText = string.Empty;
        private static bool _feedbackOk = true;
        private static float _feedbackUntilTime;

        // Throttled (2.0s cached) Live Biome & Nearest Harbor Coast Readiness state
        private const float CoastReadinessRefreshIntervalSec = 2.0f;
        private static float _nextCoastReadinessRefreshTime;
        private static bool _hasCoastScanSample;
        private static Vector3 _lastCoastScanPos;
        private static string _cachedBiomeName = "Unknown";
        private static float _cachedElevationY;
        private static bool _cachedHasNearbyCoast;
        private static float _cachedNearestCoastDistMeters;
        private static string _cachedCoastPlacementMode = string.Empty;
        private static string _cachedCoastReadinessRichText = string.Empty;

        // Cached IMGUI resources (High-Contrast Obsidian-Oak & Bright Gold)
        private static bool _stylesReady;
        private static Texture2D _bgTex;
        private static Texture2D _sectionTex;
        private static Texture2D _goldTrimTex;
        private static Texture2D _btnNormalTex;
        private static Texture2D _btnHoverTex;
        private static Texture2D _btnSelectedTex;
        private static Texture2D _btnSelectedHoverTex;
        private static Texture2D _btnStartTex;
        private static Texture2D _btnStartHoverTex;
        private static Texture2D _btnSkipTex;
        private static Texture2D _btnSkipHoverTex;
        private static Texture2D _btnStopTex;
        private static Texture2D _btnStopHoverTex;
        private static Texture2D _btnDisabledTex;
        private static Texture2D _mutexOkTex;
        private static Texture2D _mutexActiveTex;
        private static Texture2D _mutexWarnTex;

        private static GUIStyle _windowStyle;
        private static GUIStyle _sectionStyle;
        private static GUIStyle _titleStyle;
        private static GUIStyle _headerStyle;
        private static GUIStyle _bodyStyle;
        private static GUIStyle _subStyle;
        private static GUIStyle _toggleStyle;
        private static GUIStyle _btnStyle;
        private static GUIStyle _btnSelectedStyle;
        private static GUIStyle _btnStartStyle;
        private static GUIStyle _btnSkipStyle;
        private static GUIStyle _btnStopStyle;
        private static GUIStyle _btnDisabledStyle;
        private static GUIStyle _mutexOkStyle;
        private static GUIStyle _mutexActiveStyle;
        private static GUIStyle _mutexWarnStyle;

        public static bool IsOpen => _isOpen;

        public static void Toggle()
        {
            if (GUIManager.IsHeadless())
            {
                return;
            }

            if (_isOpen)
            {
                Close();
            }
            else
            {
                Open();
            }
        }

        public static void Open()
        {
            if (GUIManager.IsHeadless())
            {
                return;
            }

            if (FloodShopModal.IsOpen)
            {
                FloodShopModal.Close();
            }

            EnsureDefaultsLoaded();
            RefreshProfiles();
            RefreshAvailableBasins();
            _nextCoastReadinessRefreshTime = 0f;
            _isOpen = true;
            SetInputBlocked(true);
        }

        public static void Close()
        {
            _isOpen = false;
            SetInputBlocked(false);
        }

        public static void SetFeedback(string message, bool isSuccess = true)
        {
            _feedbackText = message ?? string.Empty;
            _feedbackOk = isSuccess;
            _feedbackUntilTime = Time.unscaledTime + 4.5f;
        }

        public static void RefreshAvailableBasins()
        {
            var merged = new List<string>(12);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            string[] discovered = FloodBasinManager.ListAvailableBasins();
            if (discovered != null)
            {
                for (int i = 0; i < discovered.Length; i++)
                {
                    if (!string.IsNullOrWhiteSpace(discovered[i]) && seen.Add(discovered[i]))
                    {
                        merged.Add(discovered[i]);
                    }
                }
            }

            // Ensure all 6 Phase-3 built-in Sky Basins are always selectable in the Host Control Panel.
            for (int i = 0; i < SixBuiltInBasinFallbackNames.Length; i++)
            {
                if (seen.Add(SixBuiltInBasinFallbackNames[i]))
                {
                    merged.Add(SixBuiltInBasinFallbackNames[i]);
                }
            }

            _availableBasins = merged.ToArray();
        }

        public static void Dispose()
        {
            Close();
            _nextCoastReadinessRefreshTime = 0f;
            _hasCoastScanSample = false;
            _cachedCoastPlacementMode = string.Empty;
            _cachedCoastReadinessRichText = string.Empty;
            DestroyTex(ref _bgTex);
            DestroyTex(ref _sectionTex);
            DestroyTex(ref _goldTrimTex);
            DestroyTex(ref _btnNormalTex);
            DestroyTex(ref _btnHoverTex);
            DestroyTex(ref _btnSelectedTex);
            DestroyTex(ref _btnSelectedHoverTex);
            DestroyTex(ref _btnStartTex);
            DestroyTex(ref _btnStartHoverTex);
            DestroyTex(ref _btnSkipTex);
            DestroyTex(ref _btnSkipHoverTex);
            DestroyTex(ref _btnStopTex);
            DestroyTex(ref _btnStopHoverTex);
            DestroyTex(ref _btnDisabledTex);
            DestroyTex(ref _mutexOkTex);
            DestroyTex(ref _mutexActiveTex);
            DestroyTex(ref _mutexWarnTex);
            _stylesReady = false;
        }

        public static void OnGuiDraw()
        {
            if (GUIManager.IsHeadless() || !_isOpen || ZNet.instance == null || Player.m_localPlayer == null)
            {
                return;
            }

            if (FloodHudOverlay.IsExternalUiCapturingInput())
            {
                return;
            }

            EnsureStyles();
            EnsureDefaultsLoaded();

            Matrix4x4 prevMatrix = FloodHudOverlay.BeginGuiScale(out float vw, out float vh);
            try
            {
                float width = Mathf.Min(880f, vw - 48f);
                float height = Mathf.Min(700f, vh - 48f);
                float x = (vw - width) * 0.5f;
                float y = (vh - height) * 0.5f;

                GUILayout.BeginArea(new Rect(x, y, width, height), _windowStyle);

                // Header bar
                string menuKeyLabel = FloodConfig.MenuKeyLabel;
                string shopKeyLabel = FloodConfig.ShopKeyLabel;
                string sbKeyLabel = FloodConfig.ScoreboardKeyLabel;
                string utilKeyLabel = FloodConfig.UtilityKeyLabel;

                GUILayout.BeginHorizontal(OptNone);
                GUILayout.Label(
                    $"<color=#FFE082><b>VALHEIM FLOOD v{FloodConstants.PluginVersion} — HOST CONTROL PANEL</b></color>  <size=12><color=#EADBC0>[{menuKeyLabel}]</color></size>",
                    _titleStyle,
                    OptNone);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Close [Esc]", _btnStyle, OptCloseButton))
            {
                FloodSpatialAudioVfx.PlayUiSound("sfx_gui_button");
                Close();
            }
            GUILayout.EndHorizontal();

            GUILayout.Space(6f);

            // Cross-Mod Mutex status banner
            DrawMutexBanner();

            if (!string.IsNullOrEmpty(_feedbackText) && Time.unscaledTime <= _feedbackUntilTime)
            {
                GUILayout.Space(4f);
                string hex = _feedbackOk ? "#72FF8C" : "#FF6E5E";
                GUILayout.Label($"<color={hex}><b>Status:</b> {_feedbackText}</color>", _bodyStyle, OptNone);
            }

            GUILayout.Space(6f);

            // Top-level Modal Tabs: Host Controls vs How to Play & Keybinds
            GUILayout.BeginHorizontal(OptNone);
            if (GUILayout.Button(
                _activeTab == HostModalTab.HostControls ? "★ Host Controls" : "Host Controls",
                _activeTab == HostModalTab.HostControls ? _btnSelectedStyle : _btnStyle,
                OptTabButton))
            {
                FloodSpatialAudioVfx.PlayUiSound("sfx_gui_button");
                _activeTab = HostModalTab.HostControls;
            }

            GUILayout.Space(6f);

            if (GUILayout.Button(
                _activeTab == HostModalTab.HowToPlay ? "★ How to Play & Keybinds" : "How to Play & Keybinds",
                _activeTab == HostModalTab.HowToPlay ? _btnSelectedStyle : _btnStyle,
                OptTabButton))
            {
                FloodSpatialAudioVfx.PlayUiSound("sfx_gui_button");
                _activeTab = HostModalTab.HowToPlay;
            }
            GUILayout.EndHorizontal();

            GUILayout.Space(6f);

            if (_activeTab == HostModalTab.HowToPlay)
            {
                DrawHowToPlayAndKeybindsTab(menuKeyLabel, shopKeyLabel, sbKeyLabel, utilKeyLabel);
            }
            else
            {
            _scrollPos = GUILayout.BeginScrollView(_scrollPos, OptScrollExpand);

            // Section 1: Mode Picker (5 Modes including RagnarokArmada Co-op)
            GUILayout.BeginVertical(_sectionStyle, OptNone);
            GUILayout.Label("<color=#FFE082><b>1. GAME MODE</b></color>", _headerStyle, OptNone);
            GUILayout.Space(4f);
            GUILayout.BeginHorizontal(OptNone);
            DrawModeButton("Classic Flood", FloodGameMode.ClassicFlood);
            DrawModeButton("Team Flood", FloodGameMode.TeamFlood);
            DrawModeButton("Drakkar Wars", FloodGameMode.DrakkarWars);
            GUILayout.EndHorizontal();
            GUILayout.Space(3f);
            GUILayout.BeginHorizontal(OptNone);
            DrawModeButton("Practice Dockyard", FloodGameMode.PracticeDockyard);
            DrawModeButton("Ragnarok Armada (Co-op)", FloodGameMode.RagnarokArmada);
            GUILayout.EndHorizontal();
            GUILayout.EndVertical();

            GUILayout.Space(6f);

            // Section 2: Arena / Ship Class, Capture Nearby Harbor, & AI Bots
            bool isWarshipMode = _selectedMode == FloodGameMode.DrakkarWars || _selectedMode == FloodGameMode.RagnarokArmada;
            bool otherModActive = FloodCrossModMutex.IsOtherModActive(out _);
            GUILayout.BeginVertical(_sectionStyle, OptNone);
            if (isWarshipMode)
            {
                string shipHeader = _selectedMode == FloodGameMode.RagnarokArmada
                    ? "<color=#FFE082><b>2. CO-OP FLAGSHIP CLASS — SCENIC COASTAL FJORDS &amp; DEEP OCEAN (5-Wave Ragnarok Armada)</b></color>"
                    : "<color=#FFE082><b>2. WARSHIP CLASS — SCENIC COASTAL FJORDS &amp; DEEP OCEAN</b></color>";
                GUILayout.Label(shipHeader, _headerStyle, OptNone);
                GUILayout.Space(4f);
                GUILayout.BeginHorizontal(OptNone);
                DrawShipButton("Drakkar (Ashlands Warship)", FloodShipClass.Drakkar);
                DrawShipButton("Longship (Viking Warship)", FloodShipClass.Longship);
                GUILayout.EndHorizontal();
                GUILayout.Space(3f);
                GUILayout.BeginHorizontal(OptNone);
                DrawShipButton("Karve (Agile Skirmisher)", FloodShipClass.Karve);
                DrawShipButton("Sail-Raft (Light Vessel)", FloodShipClass.Raft);
                GUILayout.EndHorizontal();
            }
            else
            {
                string placementMode = FloodConfig.GetEffectiveBasinPlacementMode();
                string arenaHeader = BuildCoastalHarborSectionHeader(placementMode);
                GUILayout.Label(arenaHeader, _headerStyle, OptNone);
                GUILayout.Space(4f);

                // Throttled (2.0s cached) Live Biome & Nearest Harbor Coast Readiness Strip
                DrawLiveCoastReadinessBadge(placementMode);
                GUILayout.Space(4f);

                // 1-click Coastal / Open-World Coast controls
                GUILayout.BeginHorizontal(OptNone);
                bool prevPlayHereEnabled = GUI.enabled;
                GUI.enabled = !otherModActive;
                if (GUILayout.Button("Play Right Here (Nearby Coast)", otherModActive ? _btnDisabledStyle : _btnStartStyle, OptCoastActionButton))
                {
                    FloodSpatialAudioVfx.PlayUiSound("sfx_gui_button");
                    Vector3 localPos = Player.m_localPlayer != null ? Player.m_localPlayer.transform.position : Vector3.zero;
                    string anchorArg = localPos.sqrMagnitude > 1f
                        ? string.Format(CultureInfo.InvariantCulture, "{0:F1},{1:F1},{2:F1}", localPos.x, localPos.y, localPos.z)
                        : string.Empty;
                    DispatchHostCommand("here", _selectedMode.ToString(), anchorArg);
                    SetFeedback("Launching OpenWorldCoast match near your shoreline...", true);
                    Close();
                }
                GUI.enabled = prevPlayHereEnabled;

                GUILayout.Space(6f);

                if (GUILayout.Button($"Placement: {placementMode}", _btnSelectedStyle, OptCoastActionButton))
                {
                    FloodSpatialAudioVfx.PlayUiSound("sfx_gui_button");
                    string nextPlacement = CycleBasinPlacementMode(placementMode);
                    if (FloodConfig.BasinPlacementMode != null)
                    {
                        FloodConfig.BasinPlacementMode.Value = nextPlacement;
                    }

                    DispatchHostCommand("placement", nextPlacement, string.Empty);
                    SetFeedback($"Basin placement set to {nextPlacement}.", true);
                }
                GUILayout.EndHorizontal();

                GUILayout.Space(5f);
                DrawBasinPickerGrid();

                GUILayout.Space(8f);
                DrawCaptureNearbyHarborRow();
            }

            GUILayout.Space(6f);

            // AI Bot Count Stepper (0..3)
            GUILayout.BeginHorizontal(OptNone);
            GUILayout.Label("<color=#FFFDF7><b>Practice AI Rival Bots (0–3):</b></color>", _bodyStyle, OptWidth220);
            if (GUILayout.Button("-", _btnStyle, OptStepBtn26))
            {
                FloodSpatialAudioVfx.PlayUiSound("sfx_gui_button");
                _selectedBotCount = Mathf.Clamp(_selectedBotCount - 1, 0, 3);
                DispatchHostCommand("bots", _selectedBotCount.ToString(), string.Empty);
            }
            GUILayout.Label($"<b>  {_selectedBotCount}  </b>", _bodyStyle, OptWidth42);
            if (GUILayout.Button("+", _btnStyle, OptStepBtn26))
            {
                FloodSpatialAudioVfx.PlayUiSound("sfx_gui_button");
                _selectedBotCount = Mathf.Clamp(_selectedBotCount + 1, 0, 3);
                DispatchHostCommand("bots", _selectedBotCount.ToString(), string.Empty);
            }
            GUILayout.FlexibleSpace();
            GUILayout.Label("<color=#EADBC0>Used in Practice Dockyard &amp; Solo Drakkar drills</color>", _subStyle, OptNone);
            GUILayout.EndHorizontal();
            GUILayout.EndVertical();

            GUILayout.Space(6f);

            // Section 3: Balance Profile Selector
            GUILayout.BeginVertical(_sectionStyle, OptNone);
            GUILayout.Label("<color=#FFE082><b>3. BALANCE PROFILES</b></color>", _headerStyle, OptNone);
            GUILayout.Space(4f);

            if (_profiles.Count == 0)
            {
                RefreshProfiles();
            }

            string currentProfileName = _profiles.Count > 0
                ? _profiles[Mathf.Clamp(_selectedProfileIndex, 0, _profiles.Count - 1)]
                : "classic_default";

            GUILayout.BeginHorizontal(OptNone);
            if (GUILayout.Button("<", _btnStyle, OptStepBtn28) && _profiles.Count > 0)
            {
                FloodSpatialAudioVfx.PlayUiSound("sfx_gui_button");
                _selectedProfileIndex = (_selectedProfileIndex - 1 + _profiles.Count) % _profiles.Count;
            }

            GUILayout.Label($"<b>  {currentProfileName}  </b>", _bodyStyle, OptWidth190);

            if (GUILayout.Button(">", _btnStyle, OptStepBtn28) && _profiles.Count > 0)
            {
                FloodSpatialAudioVfx.PlayUiSound("sfx_gui_button");
                _selectedProfileIndex = (_selectedProfileIndex + 1) % _profiles.Count;
            }

            if (GUILayout.Button("Load Profile", _btnSelectedStyle, OptLoadProfileBtn))
            {
                FloodSpatialAudioVfx.PlayUiSound("sfx_gui_button");
                DispatchHostCommand("profile", "load", currentProfileName);
                SetFeedback($"Loaded balance profile '{currentProfileName}'.", true);
            }

            GUILayout.Space(12f);
            _saveProfileInput = GUILayout.TextField(_saveProfileInput ?? string.Empty, 32, OptSaveProfileInput);
            if (GUILayout.Button("Save As", _btnStyle, OptSaveProfileBtn))
            {
                FloodSpatialAudioVfx.PlayUiSound("sfx_gui_button");
                string clean = FloodProfileManager.SanitizeProfileName(_saveProfileInput);
                if (string.IsNullOrEmpty(clean))
                {
                    SetFeedback("Enter a valid profile name (a-z, 0-9, _, -).", false);
                }
                else
                {
                    DispatchHostCommand("profile", "save", clean);
                    RefreshProfiles();
                    SetFeedback($"Saved profile '{clean}'.", true);
                }
            }

            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            GUILayout.EndVertical();

            GUILayout.Space(6f);

            // Section 4: Live Balance Steppers
            FloodBalanceData bal = FloodBalanceConfig.Current ?? new FloodBalanceData();
            GUILayout.BeginVertical(_sectionStyle, OptNone);
            GUILayout.Label("<color=#FFE082><b>4. LIVE BALANCE TUNING</b></color>", _headerStyle, OptNone);
            GUILayout.Space(4f);

            DrawBalanceFloatStepper(
                "Build Phase Duration",
                bal.BuildDurationSec,
                "s",
                15f,
                15f,
                300f,
                val => MutateBalance(d => d.BuildDurationSec = val));

            DrawBalanceFloatStepper(
                "Fight Phase Duration",
                bal.FightDurationSec,
                "s",
                30f,
                60f,
                600f,
                val => MutateBalance(d => d.FightDurationSec = val));

            DrawBalanceFloatStepper(
                "Water Hazard DPS",
                bal.WaterHazardDps,
                " HP/s",
                5f,
                5f,
                100f,
                val => MutateBalance(d => d.WaterHazardDps = val));

            DrawBalanceIntStepper(
                "Starting Haldor Gold",
                bal.StartingGold,
                "g",
                50,
                100,
                5000,
                val => MutateBalance(d => d.StartingGold = val));

            GUILayout.EndVertical();

            GUILayout.Space(6f);

            // Section 5: Valheim 1.0 Twists & Polish (Track 3 & 4 Mutators)
            DrawTwistsAndPolishSection(bal);

            GUILayout.EndScrollView();

            GUILayout.Space(8f);

            // Primary Action Footer
            GUILayout.BeginHorizontal(OptNone);

            GUI.enabled = !otherModActive;
            if (GUILayout.Button("START MATCH", otherModActive ? _btnDisabledStyle : _btnStartStyle, OptFooterAction))
            {
                FloodSpatialAudioVfx.PlayUiSound("sfx_gui_button");
                string arenaOrShip = isWarshipMode
                    ? _selectedShip.ToString()
                    : _selectedBasin;
                DispatchHostCommand("start", _selectedMode.ToString(), arenaOrShip);
                Close();
            }
            GUI.enabled = true;

            if (GUILayout.Button("SKIP BUILD PHASE", _btnSkipStyle, OptFooterAction))
            {
                FloodSpatialAudioVfx.PlayUiSound("sfx_gui_button");
                DispatchHostCommand("skip", string.Empty, string.Empty);
            }

            if (GUILayout.Button("STOP MATCH", _btnStopStyle, OptFooterAction))
            {
                FloodSpatialAudioVfx.PlayUiSound("sfx_gui_button");
                DispatchHostCommand("stop", string.Empty, string.Empty);
            }

            GUILayout.EndHorizontal();
            }

            GUILayout.Space(4f);
            GUILayout.Label(
                $"<color=#EADBC0>Hotkeys: [{menuKeyLabel}] Host Menu  |  [{shopKeyLabel}] Shipwright &amp; Armory  |  [{sbKeyLabel}] Standings  |  [{utilKeyLabel}] Basalt Bomb / Plank Repair  |  Chat: /flood</color>",
                _subStyle,
                OptNone);

            GUILayout.EndArea();

            // Crisp 2px Bright Gold (#FFE082) full outer border around the modal perimeter
            if (_goldTrimTex != null)
            {
                GUI.DrawTexture(new Rect(x, y, width, 2f), _goldTrimTex);
                GUI.DrawTexture(new Rect(x, y + height - 2f, width, 2f), _goldTrimTex);
                GUI.DrawTexture(new Rect(x, y, 2f, height), _goldTrimTex);
                GUI.DrawTexture(new Rect(x + width - 2f, y, 2f, height), _goldTrimTex);
            }
            }
            finally
            {
                FloodHudOverlay.EndGuiScale(prevMatrix);
            }
        }

        private static void DrawLiveCoastReadinessBadge(string placementMode)
        {
            RefreshLiveCoastReadinessIfDue(placementMode);

            GUIStyle badgeStyle = _cachedHasNearbyCoast ? _mutexActiveStyle : _mutexOkStyle;
            GUILayout.BeginHorizontal(badgeStyle, OptNone);
            GUILayout.Label(_cachedCoastReadinessRichText, _subStyle, OptNone);
            GUILayout.EndHorizontal();
        }

        private static void RefreshLiveCoastReadinessIfDue(string placementMode)
        {
            float now = Time.unscaledTime;
            string effectivePlacement = string.IsNullOrWhiteSpace(placementMode) ? "CoastalOcean" : placementMode;
            bool sampleUpdated = false;

            if (now >= _nextCoastReadinessRefreshTime)
            {
                _nextCoastReadinessRefreshTime = now + CoastReadinessRefreshIntervalSec;
                Player local = Player.m_localPlayer;
                if (local != null)
                {
                    Vector3 pos = local.transform.position;
                    Heightmap.Biome biome = local.GetCurrentBiome();
                    if (biome == Heightmap.Biome.None && WorldGenerator.instance != null)
                    {
                        biome = WorldGenerator.instance.GetBiome(pos);
                    }

                    _cachedBiomeName = biome == Heightmap.Biome.None ? "Unknown" : biome.ToString();
                    _cachedElevationY = pos.y;

                    float movedSq = (_lastCoastScanPos.x - pos.x) * (_lastCoastScanPos.x - pos.x) +
                                    (_lastCoastScanPos.z - pos.z) * (_lastCoastScanPos.z - pos.z);
                    if (!_hasCoastScanSample || movedSq >= 4.0f)
                    {
                        _lastCoastScanPos = pos;
                        if (OceanLocatorService.TryLocateOpenWorldCoastNear(pos, out Vector3 harborOrigin))
                        {
                            float distMeters = Vector2.Distance(
                                new Vector2(pos.x, pos.z),
                                new Vector2(harborOrigin.x, harborOrigin.z));
                            _cachedHasNearbyCoast = distMeters <= CoastalHarborMath.OpenWorldCoastMaxRadius + 0.5f;
                            _cachedNearestCoastDistMeters = distMeters;
                            _hasCoastScanSample = true;
                        }
                        else
                        {
                            _cachedHasNearbyCoast = false;
                            _cachedNearestCoastDistMeters = 0f;
                            _hasCoastScanSample = WorldGenerator.instance != null;
                        }
                    }

                    sampleUpdated = true;
                }
            }

            if (sampleUpdated ||
                string.IsNullOrEmpty(_cachedCoastReadinessRichText) ||
                !string.Equals(_cachedCoastPlacementMode, effectivePlacement, StringComparison.Ordinal))
            {
                _cachedCoastPlacementMode = effectivePlacement;
                string line = CoastalHarborMath.FormatLiveCoastReadinessLine(
                    _cachedBiomeName,
                    _cachedElevationY,
                    _cachedHasNearbyCoast,
                    _cachedNearestCoastDistMeters,
                    effectivePlacement);
                string hex = _cachedHasNearbyCoast ? "#C8F5B0" : "#FFFDF7";
                _cachedCoastReadinessRichText = $"<color={hex}><b>{line}</b></color>";
            }
        }

        private static void DrawBasinPickerGrid()
        {
            string[] basins = _availableBasins != null && _availableBasins.Length > 0
                ? _availableBasins
                : FloodBasinManager.BuiltInBasinNames;

            const int perRow = 3;
            for (int i = 0; i < basins.Length; i += perRow)
            {
                GUILayout.BeginHorizontal(OptNone);
                int end = Math.Min(basins.Length, i + perRow);
                for (int j = i; j < end; j++)
                {
                    DrawBasinButton(basins[j]);
                }
                GUILayout.EndHorizontal();
                if (end < basins.Length)
                {
                    GUILayout.Space(3f);
                }
            }
        }

        private static string BuildCoastalHarborSectionHeader(string placementMode)
        {
            if (string.Equals(placementMode, "OpenWorldCoast", StringComparison.OrdinalIgnoreCase))
            {
                return "<color=#FFE082><b>2. COASTAL OCEAN HARBORS &amp; SCENIC FJORDS (OpenWorldCoast: Nearby Shoreline) — 6 BUILT-IN &amp; CAPTURED HARBORS</b></color>";
            }

            if (string.Equals(placementMode, "SkyBasinFallback", StringComparison.OrdinalIgnoreCase))
            {
                return "<color=#FFE082><b>2. COASTAL OCEAN HARBORS &amp; SCENIC FJORDS (SkyBasinFallback Y=5600m) — 6 BUILT-IN &amp; CAPTURED HARBORS</b></color>";
            }

            return "<color=#FFE082><b>2. COASTAL OCEAN HARBORS &amp; SCENIC FJORDS (Real Y=30m Ocean) — 6 BUILT-IN &amp; CAPTURED HARBORS</b></color>";
        }

        private static string CycleBasinPlacementMode(string currentMode)
        {
            if (string.Equals(currentMode, "CoastalOcean", StringComparison.OrdinalIgnoreCase))
            {
                return "OpenWorldCoast";
            }

            if (string.Equals(currentMode, "OpenWorldCoast", StringComparison.OrdinalIgnoreCase))
            {
                return "SkyBasinFallback";
            }

            return "CoastalOcean";
        }

        private static void DrawCaptureNearbyHarborRow()
        {
            bool isRemoteClient = ZNet.instance != null && !ZNet.instance.IsServer();
            string headerText = isRemoteClient
                ? "<color=#FFE082><b>Capture Nearby Harbor (Custom Coastal Blueprint)</b></color>  <color=#EADBC0>(Host / Server only)</color>"
                : "<color=#FFE082><b>Capture Nearby Harbor (Custom Coastal Blueprint)</b></color>";
            GUILayout.Label(headerText, _subStyle, OptNone);
            GUILayout.Space(2f);

            GUILayout.BeginHorizontal(OptNone);
            _captureHarborName = GUILayout.TextField(_captureHarborName ?? string.Empty, 40, OptCaptureInput);
            GUILayout.Space(8f);

            GUILayout.Label("Radius:", _subStyle, OptWidth54);
            if (GUILayout.Button("-", _btnStyle, OptStepBtn26))
            {
                FloodSpatialAudioVfx.PlayUiSound("sfx_gui_button");
                _captureRadius = Mathf.Clamp(_captureRadius - 2f, 20f, 46f);
            }
            GUILayout.Label($"<b> {_captureRadius:F0}m </b>", _bodyStyle, OptWidth54);
            if (GUILayout.Button("+", _btnStyle, OptStepBtn26))
            {
                FloodSpatialAudioVfx.PlayUiSound("sfx_gui_button");
                _captureRadius = Mathf.Clamp(_captureRadius + 2f, 20f, 46f);
            }

            GUILayout.Space(10f);
            _captureAutoClearBays = GUILayout.Toggle(_captureAutoClearBays, " Auto-Clear Bays", _toggleStyle, OptWidth130);

            GUILayout.FlexibleSpace();
            bool prevEnabled = GUI.enabled;
            GUI.enabled = !isRemoteClient;
            if (GUILayout.Button("Capture", isRemoteClient ? _btnDisabledStyle : _btnSelectedStyle, OptCaptureBtn))
            {
                FloodSpatialAudioVfx.PlayUiSound("sfx_gui_button");
                string status = FloodStateMachine.ExecuteCaptureFromUi(_captureHarborName, _captureRadius, _captureAutoClearBays);
                RefreshAvailableBasins();
                bool ok = !string.IsNullOrEmpty(status) &&
                          status.IndexOf("fail", StringComparison.OrdinalIgnoreCase) < 0 &&
                          status.IndexOf("error", StringComparison.OrdinalIgnoreCase) < 0 &&
                          status.IndexOf("cannot", StringComparison.OrdinalIgnoreCase) < 0;
                SetFeedback(string.IsNullOrEmpty(status) ? "Capture command dispatched." : status, ok);
            }
            GUI.enabled = prevEnabled;
            GUILayout.EndHorizontal();
        }

        private static void DrawTwistsAndPolishSection(FloodBalanceData bal)
        {
            GUILayout.BeginVertical(_sectionStyle, OptNone);
            GUILayout.Label("<color=#FFE082><b>5. VALHEIM 1.0 TWISTS &amp; POLISH</b></color>", _headerStyle, OptNone);
            GUILayout.Space(4f);

            // Row 1
            GUILayout.BeginHorizontal(OptNone);
            DrawMutatorToggle("Dynamic Music & Indoor Audio", FloodIconAtlas.KeyTwistDynamicAudio, bal.EnableDynamicMusicAndIndoorAudio,
                v => FloodStateMachine.ApplyBalanceToggleFromHostMenu(d => d.EnableDynamicMusicAndIndoorAudio = v));
            DrawMutatorToggle("Tactical Minimap Radar", FloodIconAtlas.KeyTwistTacticalRadar, bal.EnableTacticalMinimapRadar,
                v => FloodStateMachine.ApplyBalanceToggleFromHostMenu(d => d.EnableTacticalMinimapRadar = v));
            GUILayout.EndHorizontal();

            // Row 2
            GUILayout.BeginHorizontal(OptNone);
            DrawMutatorToggle($"Starter Raft Blueprints ([{FloodConfig.ShopKeyLabel}] Shop)", FloodIconAtlas.KeyTwistStarterBlueprints, bal.EnableStarterRaftBlueprints,
                v => FloodStateMachine.ApplyBalanceToggleFromHostMenu(d => d.EnableStarterRaftBlueprints = v));
            DrawMutatorToggle("Auto Life-Raft Safety Net (80g)", FloodIconAtlas.KeyTwistAutoLifeRaft, bal.EnableAutoLifeRaftSafetyNet,
                v => FloodStateMachine.ApplyBalanceToggleFromHostMenu(d => d.EnableAutoLifeRaftSafetyNet = v));
            GUILayout.EndHorizontal();

            // Row 3
            GUILayout.BeginHorizontal(OptNone);
            DrawMutatorToggle("Leviathan Island Breach (Gold Barnacles)", FloodIconAtlas.KeyTwistLeviathan, bal.EnableLeviathanIslandTwist,
                v => FloodStateMachine.ApplyBalanceToggleFromHostMenu(d => d.EnableLeviathanIslandTwist = v));
            DrawMutatorToggle("Yardarm Grapple & Harpoon Winch", FloodIconAtlas.KeyTwistYardarmWinch, bal.EnableYardarmGrappleAndHarpoonWinch,
                v => FloodStateMachine.ApplyBalanceToggleFromHostMenu(d => d.EnableYardarmGrappleAndHarpoonWinch = v));
            GUILayout.EndHorizontal();

            // Row 4
            GUILayout.BeginHorizontal(OptNone);
            DrawMutatorToggle("Maelstrom Whirlpool (Sudden Tide / Ocean)", FloodIconAtlas.KeyTwistMaelstrom, bal.EnableMaelstromWhirlpool,
                v => FloodStateMachine.ApplyBalanceToggleFromHostMenu(d => d.EnableMaelstromWhirlpool = v));
            DrawMutatorToggle("Ashlands Boiling Scald Tide", FloodIconAtlas.KeyTwistBoilingTide, bal.EnableBoilingScaldTide,
                v => FloodStateMachine.ApplyBalanceToggleFromHostMenu(d => d.EnableBoilingScaldTide = v));
            GUILayout.EndHorizontal();

            // Row 5
            GUILayout.BeginHorizontal(OptNone);
            DrawMutatorToggle("Flotsam Crates & Gjall Overtime", FloodIconAtlas.KeyTwistFlotsamGjall, bal.EnableFlotsamAndGjallOvertime,
                v => FloodStateMachine.ApplyBalanceToggleFromHostMenu(d => d.EnableFlotsamAndGjallOvertime = v));
            DrawMutatorToggle("Odin's Wind Squalls (Drakkar Wars)", FloodIconAtlas.KeyTwistWindSqualls, bal.EnableOdinWindSqualls,
                v => FloodStateMachine.ApplyBalanceToggleFromHostMenu(d => d.EnableOdinWindSqualls = v));
            GUILayout.EndHorizontal();

            GUILayout.EndVertical();
        }

        private static void DrawHowToPlayAndKeybindsTab(
            string menuKeyLabel,
            string shopKeyLabel,
            string sbKeyLabel,
            string utilKeyLabel)
        {
            const string rawUse = "$KEY_Use";
            string useKeyLabel = Localization.instance != null
                ? Localization.instance.Localize(rawUse)
                : rawUse.Replace("$KEY_Use", "E");
            if (string.IsNullOrWhiteSpace(useKeyLabel) || useKeyLabel.Contains("$KEY_Use"))
            {
                useKeyLabel = "E";
            }

            _guideScrollPos = GUILayout.BeginScrollView(_guideScrollPos, OptScrollExpand);

            // Card 1: Live Keybinds
            GUILayout.BeginVertical(_sectionStyle, OptNone);
            GUILayout.Label("<color=#FFE082><b>LIVE KEYBINDS (Updates Dynamically From Config)</b></color>", _headerStyle, OptNone);
            GUILayout.Space(4f);
            GUILayout.Label(
                $"<b>[{menuKeyLabel}]</b> Host Control Panel &amp; How to Play Guide\n" +
                $"<b>[{shopKeyLabel}]</b> Haldor's Shipwright &amp; Naval Armory (Starter Rafts, Warships, Weapons, Siege)\n" +
                $"<b>[{sbKeyLabel}]</b> Match Standings &amp; Scoreboard\n" +
                $"<b>[{utilKeyLabel}]</b> Basalt Bomb Stepping Stone (Flood modes) / Hammer Deck Plank Repair (Warship modes)\n" +
                $"<b>[{useKeyLabel}]</b> Interact: Rudder Helm, Manual Ballista Bolt, Broadside Catapult, &amp; Supply Flotsam Crates\n" +
                "<b>[Right-Click]</b> Hammer Build Piece Menu (11 Flood Raft Pieces)  •  <b>[Middle-Click]</b> Refund Piece (100% Gold)",
                _bodyStyle,
                OptNone);
            GUILayout.EndVertical();

            GUILayout.Space(6f);

            // Card 2: Raft Building & Shipwright Escalation
            GUILayout.BeginVertical(_sectionStyle, OptNone);
            GUILayout.Label("<color=#FFE082><b>1. RAFT BUILDING &amp; SHIPWRIGHT ESCALATION</b></color>", _headerStyle, OptNone);
            GUILayout.Space(4f);
            GUILayout.Label(
                "• During <b>Build Phase</b>, equip your Hammer inside your flagged coastal dry-dock bay and build with 11 Flood pieces — including high-buoyancy <b>Barrel Float Pontoons (35g)</b> and <b>Cargo Crate Bulwarks (25g)</b>.\n" +
                $"• Need a fast vessel? Open <b>[{shopKeyLabel}] Shipwright</b> for 1-click Starter Raft Blueprints, or upgrade to a real sailing <b>Karve</b>, <b>War Longship</b>, or <b>Ashlands Drakkar</b>.\n" +
                "• Surviving custom rafts carry over between rounds and trade in for <b>100% Gold credit</b> toward Shipwright hulls!",
                _bodyStyle,
                OptNone);
            GUILayout.EndVertical();

            GUILayout.Space(6f);

            // Card 3: Seaworthiness & Buoyancy
            GUILayout.BeginVertical(_sectionStyle, OptNone);
            GUILayout.Label("<color=#FFE082><b>2. SEAWORTHINESS &amp; RISING TIDE SURVIVAL</b></color>", _headerStyle, OptNone);
            GUILayout.Space(4f);
            GUILayout.Label(
                "• Hull foundations (Wood Floors, Barrel Pontoons) add positive buoyancy; heavy armor walls, wards, and ballistas add weight.\n" +
                "• Keep your top HUD readout <b>Seaworthy (+)</b> before the tide surges — if net buoyancy drops negative, your raft sinks!\n" +
                $"• Knocked into freezing ocean water? Press <b>[{utilKeyLabel}]</b> to throw a floating <b>Basalt Bomb</b> stepping stone and climb back aboard. Smash or press <b>[{useKeyLabel}]</b> on glowing <b>Supply Flotsam Crates</b> for +100g &amp; bombs!",
                _bodyStyle,
                OptNone);
            GUILayout.EndVertical();

            GUILayout.Space(6f);

            // Card 4: Ballista & Catapult Aiming
            GUILayout.BeginVertical(_sectionStyle, OptNone);
            GUILayout.Label("<color=#FFE082><b>3. BALLISTA &amp; BROADSIDE CATAPULT AIMING</b></color>", _headerStyle, OptNone);
            GUILayout.Space(4f);
            GUILayout.Label(
                $"• <b>Viking Deck Ballista:</b> Automatically tracks &amp; fires at rival hulls, OR walk within 3.8m and press <b>[{useKeyLabel}]</b> to loose a manual broadside bolt on demand.\n" +
                $"• <b>Broadside Catapults:</b> When status shows <color=#7DFF8A>READY</color>, press <b>[{useKeyLabel}]</b> to launch an explosive barrage. Aim smoothly <b>±22°</b> with your camera direction — catapults auto-reload between salvos.\n" +
                "• Target enemy <b>Masts</b> (cripples sails), <b>Rudders</b>, or below-deck <b>Powder Kegs</b> (-40% Hull HP detonation!).",
                _bodyStyle,
                OptNone);
            GUILayout.EndVertical();

            GUILayout.Space(6f);

            // Card 5: Hammer Plank Repair
            GUILayout.BeginVertical(_sectionStyle, OptNone);
            GUILayout.Label($"<color=#FFE082><b>4. [{utilKeyLabel}] HAMMER DECK PLANK REPAIR</b></color>", _headerStyle, OptNone);
            GUILayout.Space(4f);
            GUILayout.Label(
                $"• In <b>Drakkar Wars</b> and <b>Ragnarok Armada</b>, press <b>[{utilKeyLabel}]</b> while aboard your ship to channel a 2.5s Hammer Plank Repair.\n" +
                "• Restores Hull HP, Rudder integrity, and +1 Mast stage (raising reefed sails back to full height!).\n" +
                "• Movement is tracked in <b>ship-local space</b>, so standing steady on a moving sailing ship never interrupts your repair.",
                _bodyStyle,
                OptNone);
            GUILayout.EndVertical();

            GUILayout.Space(6f);

            // Card 6: Ragnarok Armada & Team Treasury
            GUILayout.BeginVertical(_sectionStyle, OptNone);
            GUILayout.Label("<color=#FFE082><b>5. RAGNAROK ARMADA &amp; SHARED TEAM TREASURY</b></color>", _headerStyle, OptNone);
            GUILayout.Space(4f);
            GUILayout.Label(
                "• Defend the Co-op Flagship through <b>5 escalating mythic waves</b> of Draugr, Skeleton boarders, Sea Serpents, Charred raiders, and Gjall airships!\n" +
                $"• Clearing waves awards both <b>Personal Gold</b> and shared <b>Team Treasury Gold</b>.\n" +
                $"• When buying bows, arbalests, siege gear, or refills in <b>[{shopKeyLabel}] Haldor Armory</b>, purchases automatically spend Personal Gold first and seamlessly draw any remainder from the <b>Team Treasury</b>!",
                _bodyStyle,
                OptNone);
            GUILayout.EndVertical();

            GUILayout.EndScrollView();
        }

        private static void DrawMutatorToggle(string label, string iconKey, bool current, Action<bool> onChanged)
        {
            Rect iconRect = GUILayoutUtility.GetRect(18f, 18f, OptIcon18);
            FloodIconAtlas.DrawIcon(iconRect, iconKey);
            GUILayout.Space(4f);
            bool next = GUILayout.Toggle(current, " " + label, _toggleStyle, OptToggleCol);
            if (next != current)
            {
                FloodSpatialAudioVfx.PlayUiSound("sfx_gui_button");
                onChanged?.Invoke(next);
                SetFeedback($"{label}: {(next ? "ENABLED" : "DISABLED")}", true);
            }
        }

        private static void DrawMutexBanner()
        {
            if (FloodCrossModMutex.IsOtherModActive(out string otherMod))
            {
                GUILayout.BeginHorizontal(_mutexWarnStyle, OptNone);
                GUILayout.Label(
                    $"<color=#FFD0B0><b>CROSS-MOD MUTEX BLOCKED:</b> '{otherMod}' currently holds ValheimPartyMods.ActiveGamemode. Stop '{otherMod}' before starting ValheimFlood.</color>",
                    _bodyStyle,
                    OptNone);
                GUILayout.EndHorizontal();
            }
            else if (FloodCrossModMutex.IsOwnedByFlood() || FloodStateMachine.IsMatchActive)
            {
                GUILayout.BeginHorizontal(_mutexActiveStyle, OptNone);
                GUILayout.Label(
                    $"<color=#C8F5B0><b>ACTIVE MATCH:</b> {FloodHudOverlay.FormatModeDisplayName(FloodStateMachine.CurrentMode)}  |  Phase: {FloodHudOverlay.FormatShortPhaseName(FloodStateMachine.CurrentPhase)}  |  Round {FloodStateMachine.CurrentRound}/{Math.Max(1, FloodStateMachine.MaxRounds)}  |  Arena: {FloodStateMachine.ActiveArenaOrShipLabel}</color>",
                    _bodyStyle,
                    OptNone);
                GUILayout.EndHorizontal();
            }
            else
            {
                GUILayout.BeginHorizontal(_mutexOkStyle, OptNone);
                GUILayout.Label(
                    "<color=#FFFDF7><b>DORMANT &amp; READY:</b> Cross-mod mutex is clear. Survival world &amp; character snapshots are protected.</color>",
                    _bodyStyle,
                    OptNone);
                GUILayout.EndHorizontal();
            }
        }

        private static void DrawModeButton(string label, FloodGameMode mode)
        {
            GUIStyle style = _selectedMode == mode ? _btnSelectedStyle : _btnStyle;
            string caption = _selectedMode == mode ? "      ★ " + label : "      " + label;
            bool clicked = GUILayout.Button(caption, style, OptModeButton);
            Rect btnRect = GUILayoutUtility.GetLastRect();
            if (Event.current.type == EventType.Repaint && btnRect.width > 26f)
            {
                FloodIconAtlas.DrawIcon(
                    new Rect(btnRect.x + 8f, btnRect.y + ((btnRect.height - 20f) * 0.5f), 20f, 20f),
                    FloodIconAtlas.GetModeKey(mode));
            }

            if (clicked)
            {
                FloodSpatialAudioVfx.PlayUiSound("sfx_gui_button");
                _selectedMode = mode;
                DispatchHostCommand("mode", mode.ToString(), string.Empty);
            }
        }

        private static void DrawBasinButton(string basinName)
        {
            bool selected = string.Equals(_selectedBasin, basinName, StringComparison.OrdinalIgnoreCase);
            GUIStyle style = selected ? _btnSelectedStyle : _btnStyle;
            if (GUILayout.Button(selected ? "★ " + basinName : basinName, style, OptBasinButton))
            {
                FloodSpatialAudioVfx.PlayUiSound("sfx_gui_button");
                _selectedBasin = basinName;
                DispatchHostCommand("basin", basinName, string.Empty);
            }
        }

        private static void DrawShipButton(string label, FloodShipClass shipClass)
        {
            bool selected = _selectedShip == shipClass;
            GUIStyle style = selected ? _btnSelectedStyle : _btnStyle;
            if (GUILayout.Button(selected ? "★ " + label : label, style, OptBasinButton))
            {
                FloodSpatialAudioVfx.PlayUiSound("sfx_gui_button");
                _selectedShip = shipClass;
                DispatchHostCommand("ship", shipClass.ToString(), string.Empty);
            }
        }

        private static void DrawBalanceFloatStepper(
            string label,
            float currentValue,
            string unit,
            float step,
            float min,
            float max,
            Action<float> onChanged)
        {
            GUILayout.BeginHorizontal(OptNone);
            GUILayout.Label(label, _bodyStyle, OptWidth240);
            if (GUILayout.Button("-", _btnStyle, OptStepBtn24))
            {
                FloodSpatialAudioVfx.PlayUiSound("sfx_gui_button");
                onChanged(Mathf.Clamp(currentValue - step, min, max));
            }
            GUILayout.Label($"<b>  {currentValue:F0}{unit}  </b>", _bodyStyle, OptWidth96);
            if (GUILayout.Button("+", _btnStyle, OptStepBtn24))
            {
                FloodSpatialAudioVfx.PlayUiSound("sfx_gui_button");
                onChanged(Mathf.Clamp(currentValue + step, min, max));
            }
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            GUILayout.Space(2f);
        }

        private static void DrawBalanceIntStepper(
            string label,
            int currentValue,
            string unit,
            int step,
            int min,
            int max,
            Action<int> onChanged)
        {
            GUILayout.BeginHorizontal(OptNone);
            GUILayout.Label(label, _bodyStyle, OptWidth240);
            if (GUILayout.Button("-", _btnStyle, OptStepBtn24))
            {
                FloodSpatialAudioVfx.PlayUiSound("sfx_gui_button");
                onChanged(Mathf.Clamp(currentValue - step, min, max));
            }
            GUILayout.Label($"<b>  {currentValue}{unit}  </b>", _bodyStyle, OptWidth96);
            if (GUILayout.Button("+", _btnStyle, OptStepBtn24))
            {
                FloodSpatialAudioVfx.PlayUiSound("sfx_gui_button");
                onChanged(Mathf.Clamp(currentValue + step, min, max));
            }
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            GUILayout.Space(2f);
        }

        private static void MutateBalance(Action<FloodBalanceData> mutator)
        {
            if (mutator == null)
            {
                return;
            }

            FloodStateMachine.ApplyBalanceToggleFromHostMenu(mutator);
            SetFeedback("Updated live balance & synced to lobby.", true);
        }

        private static void DispatchHostCommand(string cmd, string arg1, string arg2)
        {
            if (ZNet.instance != null && ZNet.instance.IsServer())
            {
                FloodStateMachine.HandleHostCommandFromRpc(0L, cmd, arg1 ?? string.Empty, arg2 ?? string.Empty);
            }
            else
            {
                FloodRpcBus.SendHostCommand(cmd, arg1 ?? string.Empty, arg2 ?? string.Empty);
            }
        }

        private static void EnsureDefaultsLoaded()
        {
            if (_selectionInitialized)
            {
                return;
            }

            _selectionInitialized = true;
            _selectedMode = FloodConfig.DefaultMode != null ? FloodConfig.DefaultMode.Value : FloodGameMode.ClassicFlood;
            _selectedBasin = FloodConfig.DefaultBasinName != null && !string.IsNullOrWhiteSpace(FloodConfig.DefaultBasinName.Value)
                ? FloodConfig.DefaultBasinName.Value
                : "MeadhallBasin";
            _selectedShip = FloodConfig.DefaultShipClass != null ? FloodConfig.DefaultShipClass.Value : FloodShipClass.Drakkar;
            _selectedBotCount = FloodConfig.DefaultBotCount != null ? Mathf.Clamp(FloodConfig.DefaultBotCount.Value, 0, 3) : 2;
            RefreshAvailableBasins();
        }

        private static void RefreshProfiles()
        {
            _profiles = FloodProfileManager.ListProfiles();
            if (_selectedProfileIndex >= _profiles.Count)
            {
                _selectedProfileIndex = 0;
            }
        }

        private static void SetInputBlocked(bool block)
        {
            if (_isBlockingInput == block)
            {
                return;
            }

            _isBlockingInput = block;
            if (!GUIManager.IsHeadless())
            {
                GUIManager.BlockInput(block);
            }
        }

        private static void EnsureStyles()
        {
            if (_stylesReady)
            {
                return;
            }

            // High-Contrast Obsidian-Oak (#0D0906 @ 0.985f, #16100B card wells w/ #A67C37 bronze border, 2px #FFE082 outer gold border)
            Color obsidianBg = new Color(13f / 255f, 9f / 255f, 6f / 255f, 0.985f);          // #0D0906
            Color cardWell = new Color(22f / 255f, 16f / 255f, 11f / 255f, 0.98f);           // #16100B
            Color bronzeBorder = new Color(166f / 255f, 124f / 255f, 55f / 255f, 0.96f);     // #A67C37
            Color brightGold = new Color(255f / 255f, 224f / 255f, 130f / 255f, 1.0f);       // #FFE082
            Color warmWhite = new Color(255f / 255f, 253f / 255f, 247f / 255f, 1.0f);        // #FFFDF7
            Color subTextColor = new Color(234f / 255f, 219f / 255f, 192f / 255f, 1.0f);     // #EADBC0
            Color amberSat = new Color(201f / 255f, 131f / 255f, 26f / 255f, 0.98f);         // #C9831A
            Color amberHover = new Color(222f / 255f, 149f / 255f, 36f / 255f, 1.0f);
            Color greenSat = new Color(27f / 255f, 115f / 255f, 62f / 255f, 0.98f);          // #1B733E
            Color greenHover = new Color(35f / 255f, 140f / 255f, 77f / 255f, 1.0f);
            Color redSat = new Color(150f / 255f, 36f / 255f, 36f / 255f, 0.98f);            // #962424
            Color redHover = new Color(179f / 255f, 45f / 255f, 45f / 255f, 1.0f);
            Color disabledDark = new Color(20f / 255f, 17f / 255f, 14f / 255f, 0.96f);       // #14110E

            _bgTex = MakeTex(obsidianBg);
            _sectionTex = MakeBorderedTex(cardWell, bronzeBorder);
            _goldTrimTex = MakeTex(brightGold);
            _btnNormalTex = MakeBorderedTex(new Color(34f / 255f, 24f / 255f, 16f / 255f, 0.98f), bronzeBorder);
            _btnHoverTex = MakeBorderedTex(new Color(52f / 255f, 37f / 255f, 24f / 255f, 1.0f), brightGold);
            _btnSelectedTex = MakeBorderedTex(amberSat, brightGold);
            _btnSelectedHoverTex = MakeBorderedTex(amberHover, brightGold);
            _btnStartTex = MakeBorderedTex(greenSat, new Color(74f / 255f, 194f / 255f, 118f / 255f, 0.98f));
            _btnStartHoverTex = MakeBorderedTex(greenHover, brightGold);
            _btnSkipTex = MakeBorderedTex(amberSat, brightGold);
            _btnSkipHoverTex = MakeBorderedTex(amberHover, brightGold);
            _btnStopTex = MakeBorderedTex(redSat, new Color(224f / 255f, 92f / 255f, 92f / 255f, 0.98f));
            _btnStopHoverTex = MakeBorderedTex(redHover, brightGold);
            _btnDisabledTex = MakeBorderedTex(disabledDark, new Color(74f / 255f, 61f / 255f, 49f / 255f, 0.90f));
            _mutexOkTex = MakeBorderedTex(cardWell, bronzeBorder);
            _mutexActiveTex = MakeBorderedTex(new Color(18f / 255f, 44f / 255f, 27f / 255f, 0.98f), new Color(62f / 255f, 168f / 255f, 98f / 255f, 0.95f));
            _mutexWarnTex = MakeBorderedTex(new Color(58f / 255f, 18f / 255f, 18f / 255f, 0.98f), new Color(214f / 255f, 76f / 255f, 76f / 255f, 0.95f));

            _windowStyle = new GUIStyle(GUI.skin.box)
            {
                padding = new RectOffset(14, 14, 12, 12),
                normal = { background = _bgTex }
            };

            _sectionStyle = new GUIStyle(GUI.skin.box)
            {
                padding = new RectOffset(10, 10, 8, 8),
                border = new RectOffset(1, 1, 1, 1),
                normal = { background = _sectionTex }
            };

            _titleStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 18,
                fontStyle = FontStyle.Bold,
                richText = true,
                normal = { textColor = brightGold }
            };

            _headerStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 13,
                fontStyle = FontStyle.Bold,
                richText = true,
                normal = { textColor = brightGold }
            };

            _bodyStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 13,
                richText = true,
                wordWrap = true,
                normal = { textColor = warmWhite }
            };

            _subStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 11,
                richText = true,
                wordWrap = true,
                normal = { textColor = subTextColor }
            };

            _toggleStyle = new GUIStyle(GUI.skin.toggle)
            {
                fontSize = 12,
                normal = { textColor = warmWhite },
                onNormal = { textColor = new Color(0.75f, 0.98f, 0.70f, 1f) },
                hover = { textColor = Color.white },
                onHover = { textColor = brightGold }
            };

            _btnStyle = new GUIStyle(GUI.skin.button)
            {
                fontSize = 12,
                fontStyle = FontStyle.Bold,
                border = new RectOffset(1, 1, 1, 1),
                normal = { background = _btnNormalTex, textColor = Color.white },
                hover = { background = _btnHoverTex, textColor = Color.white },
                active = { background = _btnSelectedTex, textColor = Color.white }
            };

            _btnSelectedStyle = new GUIStyle(_btnStyle)
            {
                normal = { background = _btnSelectedTex, textColor = Color.white },
                hover = { background = _btnSelectedHoverTex, textColor = Color.white },
                active = { background = _btnSelectedTex, textColor = Color.white }
            };

            _btnStartStyle = new GUIStyle(_btnStyle)
            {
                fontSize = 13,
                normal = { background = _btnStartTex, textColor = Color.white },
                hover = { background = _btnStartHoverTex, textColor = Color.white },
                active = { background = _btnStartTex, textColor = Color.white }
            };

            _btnSkipStyle = new GUIStyle(_btnStyle)
            {
                fontSize = 13,
                normal = { background = _btnSkipTex, textColor = Color.white },
                hover = { background = _btnSkipHoverTex, textColor = Color.white },
                active = { background = _btnSkipTex, textColor = Color.white }
            };

            _btnStopStyle = new GUIStyle(_btnStyle)
            {
                fontSize = 13,
                normal = { background = _btnStopTex, textColor = Color.white },
                hover = { background = _btnStopHoverTex, textColor = Color.white },
                active = { background = _btnStopTex, textColor = Color.white }
            };

            _btnDisabledStyle = new GUIStyle(_btnStyle)
            {
                fontSize = 12,
                normal = { background = _btnDisabledTex, textColor = new Color(0.56f, 0.51f, 0.46f, 1f) },
                hover = { background = _btnDisabledTex, textColor = new Color(0.56f, 0.51f, 0.46f, 1f) },
                active = { background = _btnDisabledTex, textColor = new Color(0.56f, 0.51f, 0.46f, 1f) }
            };

            _mutexOkStyle = new GUIStyle(_sectionStyle) { normal = { background = _mutexOkTex } };
            _mutexActiveStyle = new GUIStyle(_sectionStyle) { normal = { background = _mutexActiveTex } };
            _mutexWarnStyle = new GUIStyle(_sectionStyle) { normal = { background = _mutexWarnTex } };

            _stylesReady = true;
        }

        private static Texture2D MakeBorderedTex(Color fill, Color borderColor)
        {
            const int size = 8;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };
            var pixels = new Color[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    bool isBorder = x == 0 || y == 0 || x == size - 1 || y == size - 1;
                    pixels[y * size + x] = isBorder ? borderColor : fill;
                }
            }

            tex.SetPixels(pixels);
            tex.Apply();
            return tex;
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
