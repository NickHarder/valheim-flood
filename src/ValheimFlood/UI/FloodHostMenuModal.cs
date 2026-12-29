#nullable disable
using System;
using System.Collections.Generic;
using Jotunn.Managers;
using UnityEngine;
using ValheimFlood.Config;
using ValheimFlood.Core;
using ValheimFlood.Match;

namespace ValheimFlood.UI
{
    /// <summary>
    /// [F7] Zero-console 1-click Host Control Panel IMGUI modal (guarded by !GUIManager.IsHeadless()).
    /// Supports Mode picker, Sky Basin / Ship Class picker, AI Bot stepper (0..3),
    /// Balance Profile selector (classic_default, turbo_chaos, ironclad_siege + saved profiles),
    /// live Balance steppers (Build sec, Fight sec, Water DPS, Starting Gold), Start/Skip/Stop controls,
    /// and a live cross-mod mutex status banner.
    /// </summary>
    public static class FloodHostMenuModal
    {
        private static readonly string[] BuiltInBasins =
        {
            "MeadhallBasin",
            "DvergrAtoll",
            "AshlandsCaldera"
        };

        private static bool _isOpen;
        private static bool _isBlockingInput;
        private static Vector2 _scrollPos;

        // Pending host selection state
        private static bool _selectionInitialized;
        private static FloodGameMode _selectedMode = FloodGameMode.ClassicFlood;
        private static string _selectedBasin = "MeadhallBasin";
        private static FloodShipClass _selectedShip = FloodShipClass.Drakkar;
        private static int _selectedBotCount = 2;

        // Profile selector state
        private static List<string> _profiles = new List<string>();
        private static int _selectedProfileIndex;
        private static string _saveProfileInput = "party_custom";

        // Feedback toast
        private static string _feedbackText = string.Empty;
        private static bool _feedbackOk = true;
        private static float _feedbackUntilTime;

        // Cached IMGUI resources
        private static bool _stylesReady;
        private static Texture2D _bgTex;
        private static Texture2D _sectionTex;
        private static Texture2D _btnNormalTex;
        private static Texture2D _btnHoverTex;
        private static Texture2D _btnSelectedTex;
        private static Texture2D _btnStartTex;
        private static Texture2D _btnSkipTex;
        private static Texture2D _btnStopTex;
        private static Texture2D _mutexOkTex;
        private static Texture2D _mutexActiveTex;
        private static Texture2D _mutexWarnTex;

        private static GUIStyle _windowStyle;
        private static GUIStyle _sectionStyle;
        private static GUIStyle _titleStyle;
        private static GUIStyle _headerStyle;
        private static GUIStyle _bodyStyle;
        private static GUIStyle _subStyle;
        private static GUIStyle _btnStyle;
        private static GUIStyle _btnSelectedStyle;
        private static GUIStyle _btnStartStyle;
        private static GUIStyle _btnSkipStyle;
        private static GUIStyle _btnStopStyle;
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

        public static void Dispose()
        {
            Close();
            DestroyTex(ref _bgTex);
            DestroyTex(ref _sectionTex);
            DestroyTex(ref _btnNormalTex);
            DestroyTex(ref _btnHoverTex);
            DestroyTex(ref _btnSelectedTex);
            DestroyTex(ref _btnStartTex);
            DestroyTex(ref _btnSkipTex);
            DestroyTex(ref _btnStopTex);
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

            EnsureStyles();
            EnsureDefaultsLoaded();

            float width = Mathf.Min(860f, Screen.width - 48f);
            float height = Mathf.Min(680f, Screen.height - 48f);
            float x = (Screen.width - width) * 0.5f;
            float y = (Screen.height - height) * 0.5f;

            GUILayout.BeginArea(new Rect(x, y, width, height), _windowStyle);

            // Header bar
            GUILayout.BeginHorizontal();
            GUILayout.Label(
                "<color=#FFD466><b>VALHEIM FLOOD v1.0.0 — HOST CONTROL PANEL</b></color>  <size=12><color=#C0C8D0>[F7]</color></size>",
                _titleStyle);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Close [Esc]", _btnStyle, GUILayout.Width(104f), GUILayout.Height(28f)))
            {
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
                GUILayout.Label($"<color={hex}><b>Status:</b> {_feedbackText}</color>", _bodyStyle);
            }

            GUILayout.Space(6f);

            _scrollPos = GUILayout.BeginScrollView(_scrollPos, GUILayout.ExpandHeight(true));

            // Section 1: Mode Picker
            GUILayout.BeginVertical(_sectionStyle);
            GUILayout.Label("<color=#FFD466><b>1. GAME MODE</b></color>", _headerStyle);
            GUILayout.Space(4f);
            GUILayout.BeginHorizontal();
            DrawModeButton("Classic Flood", FloodGameMode.ClassicFlood);
            DrawModeButton("Team Flood", FloodGameMode.TeamFlood);
            DrawModeButton("Drakkar Wars", FloodGameMode.DrakkarWars);
            DrawModeButton("Practice Dockyard", FloodGameMode.PracticeDockyard);
            GUILayout.EndHorizontal();
            GUILayout.EndVertical();

            GUILayout.Space(6f);

            // Section 2: Arena / Ship Class & AI Bots
            GUILayout.BeginVertical(_sectionStyle);
            if (_selectedMode == FloodGameMode.DrakkarWars)
            {
                GUILayout.Label("<color=#FFD466><b>2. WARSHIP CLASS (NW Deep Ocean)</b></color>", _headerStyle);
                GUILayout.Space(4f);
                GUILayout.BeginHorizontal();
                DrawShipButton("Drakkar (Ashlands Warship)", FloodShipClass.Drakkar);
                DrawShipButton("Karve (Agile Skirmisher)", FloodShipClass.Karve);
                GUILayout.EndHorizontal();
            }
            else
            {
                GUILayout.Label("<color=#FFD466><b>2. SKY BASIN ARENA (-4096, 5600, 4096)</b></color>", _headerStyle);
                GUILayout.Space(4f);
                GUILayout.BeginHorizontal();
                for (int i = 0; i < BuiltInBasins.Length; i++)
                {
                    DrawBasinButton(BuiltInBasins[i]);
                }
                GUILayout.EndHorizontal();
            }

            GUILayout.Space(6f);

            // AI Bot Count Stepper (0..3)
            GUILayout.BeginHorizontal();
            GUILayout.Label("<color=#DDE4EC><b>Practice AI Rival Bots (0–3):</b></color>", _bodyStyle, GUILayout.Width(220f));
            if (GUILayout.Button("-", _btnStyle, GUILayout.Width(34f), GUILayout.Height(26f)))
            {
                _selectedBotCount = Mathf.Clamp(_selectedBotCount - 1, 0, 3);
                DispatchHostCommand("bots", _selectedBotCount.ToString(), string.Empty);
            }
            GUILayout.Label($"<b>  {_selectedBotCount}  </b>", _bodyStyle, GUILayout.Width(42f));
            if (GUILayout.Button("+", _btnStyle, GUILayout.Width(34f), GUILayout.Height(26f)))
            {
                _selectedBotCount = Mathf.Clamp(_selectedBotCount + 1, 0, 3);
                DispatchHostCommand("bots", _selectedBotCount.ToString(), string.Empty);
            }
            GUILayout.FlexibleSpace();
            GUILayout.Label("<color=#A6B2BE>Used in Practice Dockyard &amp; Solo Drakkar drills</color>", _subStyle);
            GUILayout.EndHorizontal();
            GUILayout.EndVertical();

            GUILayout.Space(6f);

            // Section 3: Balance Profile Selector
            GUILayout.BeginVertical(_sectionStyle);
            GUILayout.Label("<color=#FFD466><b>3. BALANCE PROFILES</b></color>", _headerStyle);
            GUILayout.Space(4f);

            if (_profiles.Count == 0)
            {
                RefreshProfiles();
            }

            string currentProfileName = _profiles.Count > 0
                ? _profiles[Mathf.Clamp(_selectedProfileIndex, 0, _profiles.Count - 1)]
                : "classic_default";

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("<", _btnStyle, GUILayout.Width(34f), GUILayout.Height(28f)) && _profiles.Count > 0)
            {
                _selectedProfileIndex = (_selectedProfileIndex - 1 + _profiles.Count) % _profiles.Count;
            }

            GUILayout.Label($"<b>  {currentProfileName}  </b>", _bodyStyle, GUILayout.Width(190f));

            if (GUILayout.Button(">", _btnStyle, GUILayout.Width(34f), GUILayout.Height(28f)) && _profiles.Count > 0)
            {
                _selectedProfileIndex = (_selectedProfileIndex + 1) % _profiles.Count;
            }

            if (GUILayout.Button("Load Profile", _btnSelectedStyle, GUILayout.Width(118f), GUILayout.Height(28f)))
            {
                DispatchHostCommand("profile", "load", currentProfileName);
                SetFeedback($"Loaded balance profile '{currentProfileName}'.", true);
            }

            GUILayout.Space(12f);
            _saveProfileInput = GUILayout.TextField(_saveProfileInput ?? string.Empty, 32, GUILayout.Width(150f), GUILayout.Height(26f));
            if (GUILayout.Button("Save As", _btnStyle, GUILayout.Width(86f), GUILayout.Height(28f)))
            {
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
            GUILayout.BeginVertical(_sectionStyle);
            GUILayout.Label("<color=#FFD466><b>4. LIVE BALANCE TUNING</b></color>", _headerStyle);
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

            GUILayout.EndScrollView();

            GUILayout.Space(8f);

            // Primary Action Footer
            bool otherModActive = FloodCrossModMutex.IsOtherModActive(out _);
            GUILayout.BeginHorizontal();

            GUI.enabled = !otherModActive;
            if (GUILayout.Button("START MATCH", _btnStartStyle, GUILayout.Height(38f)))
            {
                string arenaOrShip = _selectedMode == FloodGameMode.DrakkarWars
                    ? _selectedShip.ToString()
                    : _selectedBasin;
                DispatchHostCommand("start", _selectedMode.ToString(), arenaOrShip);
                Close();
            }
            GUI.enabled = true;

            if (GUILayout.Button("SKIP BUILD PHASE", _btnSkipStyle, GUILayout.Height(38f)))
            {
                DispatchHostCommand("skip", string.Empty, string.Empty);
            }

            if (GUILayout.Button("STOP MATCH", _btnStopStyle, GUILayout.Height(38f)))
            {
                DispatchHostCommand("stop", string.Empty, string.Empty);
            }

            GUILayout.EndHorizontal();

            GUILayout.Space(4f);
            GUILayout.Label(
                "<color=#9EA8B2>Hotkeys: [F7] Host Menu  |  [N] Haldor Shop  |  [O] Scoreboard  |  [P] Basalt Bomb / Plank Repair  |  Chat: /flood</color>",
                _subStyle);

            GUILayout.EndArea();
        }

        private static void DrawMutexBanner()
        {
            if (FloodCrossModMutex.IsOtherModActive(out string otherMod))
            {
                GUILayout.BeginHorizontal(_mutexWarnStyle);
                GUILayout.Label(
                    $"<color=#FFD0B0><b>CROSS-MOD MUTEX BLOCKED:</b> '{otherMod}' currently holds ValheimPartyMods.ActiveGamemode. Stop '{otherMod}' before starting ValheimFlood.</color>",
                    _bodyStyle);
                GUILayout.EndHorizontal();
            }
            else if (FloodCrossModMutex.IsOwnedByFlood() || FloodStateMachine.IsMatchActive)
            {
                GUILayout.BeginHorizontal(_mutexActiveStyle);
                GUILayout.Label(
                    $"<color=#C6FFD4><b>ACTIVE MATCH:</b> {FloodStateMachine.CurrentMode}  |  Phase: {FloodStateMachine.CurrentPhase}  |  Round {FloodStateMachine.CurrentRound}/{Math.Max(1, FloodStateMachine.MaxRounds)}  |  Arena: {FloodStateMachine.ActiveArenaOrShipLabel}</color>",
                    _bodyStyle);
                GUILayout.EndHorizontal();
            }
            else
            {
                GUILayout.BeginHorizontal(_mutexOkStyle);
                GUILayout.Label(
                    "<color=#C6DCFF><b>DORMANT &amp; READY:</b> Cross-mod mutex is clear. Survival world &amp; character snapshots are protected.</color>",
                    _bodyStyle);
                GUILayout.EndHorizontal();
            }
        }

        private static void DrawModeButton(string label, FloodGameMode mode)
        {
            GUIStyle style = _selectedMode == mode ? _btnSelectedStyle : _btnStyle;
            if (GUILayout.Button(_selectedMode == mode ? "★ " + label : label, style, GUILayout.Height(32f)))
            {
                _selectedMode = mode;
                DispatchHostCommand("mode", mode.ToString(), string.Empty);
            }
        }

        private static void DrawBasinButton(string basinName)
        {
            bool selected = string.Equals(_selectedBasin, basinName, StringComparison.OrdinalIgnoreCase);
            GUIStyle style = selected ? _btnSelectedStyle : _btnStyle;
            if (GUILayout.Button(selected ? "★ " + basinName : basinName, style, GUILayout.Height(30f)))
            {
                _selectedBasin = basinName;
                DispatchHostCommand("basin", basinName, string.Empty);
            }
        }

        private static void DrawShipButton(string label, FloodShipClass shipClass)
        {
            bool selected = _selectedShip == shipClass;
            GUIStyle style = selected ? _btnSelectedStyle : _btnStyle;
            if (GUILayout.Button(selected ? "★ " + label : label, style, GUILayout.Height(30f)))
            {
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
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, _bodyStyle, GUILayout.Width(240f));
            if (GUILayout.Button("-", _btnStyle, GUILayout.Width(34f), GUILayout.Height(24f)))
            {
                onChanged(Mathf.Clamp(currentValue - step, min, max));
            }
            GUILayout.Label($"<b>  {currentValue:F0}{unit}  </b>", _bodyStyle, GUILayout.Width(96f));
            if (GUILayout.Button("+", _btnStyle, GUILayout.Width(34f), GUILayout.Height(24f)))
            {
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
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, _bodyStyle, GUILayout.Width(240f));
            if (GUILayout.Button("-", _btnStyle, GUILayout.Width(34f), GUILayout.Height(24f)))
            {
                onChanged(Mathf.Clamp(currentValue - step, min, max));
            }
            GUILayout.Label($"<b>  {currentValue}{unit}  </b>", _bodyStyle, GUILayout.Width(96f));
            if (GUILayout.Button("+", _btnStyle, GUILayout.Width(34f), GUILayout.Height(24f)))
            {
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

            if (ZNet.instance != null && ZNet.instance.IsServer())
            {
                FloodBalanceData next = (FloodBalanceConfig.Current ?? new FloodBalanceData()).Clone();
                mutator(next);
                if (FloodBalanceConfig.SaveToDisk(next, out string err))
                {
                    FloodRpcBus.BroadcastBalanceJson(FloodBalanceConfig.SerializeJson(FloodBalanceConfig.Current));
                    SetFeedback("Updated live balance & synced to lobby.", true);
                }
                else
                {
                    SetFeedback($"Failed to save balance: {err}", false);
                }
            }
            else
            {
                FloodBalanceData next = (FloodBalanceConfig.Current ?? new FloodBalanceData()).Clone();
                mutator(next);
                DispatchHostCommand("balance_json", FloodBalanceConfig.SerializeJson(next), string.Empty);
                SetFeedback("Sent live balance update to server.", true);
            }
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

            _bgTex = MakeTex(new Color(0.06f, 0.08f, 0.11f, 0.96f));
            _sectionTex = MakeTex(new Color(0.11f, 0.14f, 0.18f, 0.90f));
            _btnNormalTex = MakeTex(new Color(0.18f, 0.22f, 0.27f, 0.95f));
            _btnHoverTex = MakeTex(new Color(0.26f, 0.31f, 0.38f, 0.98f));
            _btnSelectedTex = MakeTex(new Color(0.56f, 0.41f, 0.12f, 0.96f));
            _btnStartTex = MakeTex(new Color(0.15f, 0.48f, 0.24f, 0.96f));
            _btnSkipTex = MakeTex(new Color(0.58f, 0.38f, 0.10f, 0.96f));
            _btnStopTex = MakeTex(new Color(0.56f, 0.16f, 0.16f, 0.96f));
            _mutexOkTex = MakeTex(new Color(0.12f, 0.20f, 0.32f, 0.90f));
            _mutexActiveTex = MakeTex(new Color(0.12f, 0.30f, 0.18f, 0.92f));
            _mutexWarnTex = MakeTex(new Color(0.45f, 0.16f, 0.12f, 0.94f));

            _windowStyle = new GUIStyle(GUI.skin.box)
            {
                padding = new RectOffset(14, 14, 12, 12),
                normal = { background = _bgTex }
            };

            _sectionStyle = new GUIStyle(GUI.skin.box)
            {
                padding = new RectOffset(10, 10, 8, 8),
                normal = { background = _sectionTex }
            };

            _titleStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 18,
                fontStyle = FontStyle.Bold,
                richText = true,
                normal = { textColor = Color.white }
            };

            _headerStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 13,
                fontStyle = FontStyle.Bold,
                richText = true,
                normal = { textColor = Color.white }
            };

            _bodyStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 13,
                richText = true,
                wordWrap = true,
                normal = { textColor = Color.white }
            };

            _subStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 11,
                richText = true,
                wordWrap = true,
                normal = { textColor = new Color(0.82f, 0.85f, 0.88f, 1f) }
            };

            _btnStyle = new GUIStyle(GUI.skin.button)
            {
                fontSize = 12,
                fontStyle = FontStyle.Bold,
                normal = { background = _btnNormalTex, textColor = Color.white },
                hover = { background = _btnHoverTex, textColor = Color.white }
            };

            _btnSelectedStyle = new GUIStyle(_btnStyle)
            {
                normal = { background = _btnSelectedTex, textColor = new Color(1f, 0.95f, 0.72f, 1f) },
                hover = { background = _btnSelectedTex, textColor = Color.white }
            };

            _btnStartStyle = new GUIStyle(_btnStyle)
            {
                fontSize = 13,
                normal = { background = _btnStartTex, textColor = Color.white },
                hover = { background = _btnSelectedTex, textColor = Color.white }
            };

            _btnSkipStyle = new GUIStyle(_btnStyle)
            {
                fontSize = 13,
                normal = { background = _btnSkipTex, textColor = Color.white },
                hover = { background = _btnHoverTex, textColor = Color.white }
            };

            _btnStopStyle = new GUIStyle(_btnStyle)
            {
                fontSize = 13,
                normal = { background = _btnStopTex, textColor = Color.white },
                hover = { background = _btnHoverTex, textColor = Color.white }
            };

            _mutexOkStyle = new GUIStyle(_sectionStyle) { normal = { background = _mutexOkTex } };
            _mutexActiveStyle = new GUIStyle(_sectionStyle) { normal = { background = _mutexActiveTex } };
            _mutexWarnStyle = new GUIStyle(_sectionStyle) { normal = { background = _mutexWarnTex } };

            _stylesReady = true;
        }

        private static Texture2D MakeTex(Color color)
        {
            var tex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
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
