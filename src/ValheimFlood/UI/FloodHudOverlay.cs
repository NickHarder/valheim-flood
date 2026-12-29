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
    /// IMGUI match HUD overlay + [O] Scoreboard + EnemyHud.UpdateHuds Harmony patch.
    /// Completely dormant when FloodStateMachine.IsMatchActive is false and strictly guarded
    /// behind !GUIManager.IsHeadless() so dedicated Linux servers allocate zero GUI resources.
    /// </summary>
    [HarmonyPatch]
    public static class FloodHudOverlay
    {
        private static bool _initialized;
        private static bool _scoreboardOpen;

        private static string _toastMessage = string.Empty;
        private static float _toastUntilTime;

        // Cached IMGUI textures & styles
        private static bool _stylesReady;
        private static Texture2D _panelBgTex;
        private static Texture2D _barBgTex;
        private static Texture2D _barWaterTex;
        private static Texture2D _barGreenTex;
        private static Texture2D _barRedTex;
        private static Texture2D _barGoldTex;
        private static Texture2D _vignetteTex;

        private static GUIStyle _panelStyle;
        private static GUIStyle _topTitleStyle;
        private static GUIStyle _labelStyle;
        private static GUIStyle _subLabelStyle;
        private static GUIStyle _centerWarnStyle;
        private static GUIStyle _tableHeaderStyle;
        private static GUIStyle _tableCellStyle;

        public static bool IsScoreboardOpen => _scoreboardOpen;

        public static void Initialize()
        {
            if (GUIManager.IsHeadless() || _initialized)
            {
                return;
            }

            _initialized = true;
        }

        public static void Dispose()
        {
            _initialized = false;
            _scoreboardOpen = false;
            DestroyTex(ref _panelBgTex);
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
            _toastUntilTime = Time.unscaledTime + Mathf.Max(0.5f, durationSec);
        }

        public static void UpdateInput()
        {
            if (GUIManager.IsHeadless())
            {
                return;
            }

            if (_scoreboardOpen && Input.GetKeyDown(KeyCode.Escape))
            {
                _scoreboardOpen = false;
            }
        }

        public static void OnGuiDraw()
        {
            if (GUIManager.IsHeadless() || !FloodStateMachine.IsMatchActive || Player.m_localPlayer == null)
            {
                return;
            }

            EnsureStyles();

            // 1. Icy water hazard vignette when submerged
            if (FloodStateMachine.IsLocalSubmerged)
            {
                DrawSubmergedVignette();
            }

            // 2. Top Phase / Timer / WaterY Bar
            DrawTopPhaseAndWaterBar();

            // 3. Tactical Status Panel (Raft Buoyancy in Flood, or 4-Zone Drakkar Fleet Panel in Drakkar Wars)
            if (FloodStateMachine.CurrentMode == FloodGameMode.DrakkarWars)
            {
                DrawDrakkarFleetPanel();
            }
            else
            {
                DrawRaftBuoyancyPanel();
            }

            // 4. Bottom-Center [P] Utility Bar & Repair Channel Progress
            DrawUtilityBar();

            // 5. Bottom-Right Gold & Quick Hotkey Card
            DrawGoldAndHotkeysCard();

            // 6. Event Toast Banner
            if (!string.IsNullOrEmpty(_toastMessage) && Time.unscaledTime <= _toastUntilTime)
            {
                float toastW = 540f;
                float toastX = (Screen.width - toastW) * 0.5f;
                GUI.Box(new Rect(toastX, 92f, toastW, 34f), GUIContent.none, _panelStyle);
                GUI.Label(new Rect(toastX + 8f, 98f, toastW - 16f, 24f), $"<color=#FFE080><b>{_toastMessage}</b></color>", _centerWarnStyle);
            }

            // 7. [O] Scoreboard Overlay
            if (_scoreboardOpen)
            {
                DrawScoreboardOverlay();
            }
        }

        // -----------------------------------------------------------------
        // HUD Sections
        // -----------------------------------------------------------------

        private static void DrawTopPhaseAndWaterBar()
        {
            float w = 470f;
            float h = FloodStateMachine.CurrentMode == FloodGameMode.DrakkarWars ? 58f : 76f;
            float x = (Screen.width - w) * 0.5f;
            float y = 12f;

            GUI.Box(new Rect(x, y, w, h), GUIContent.none, _panelStyle);

            int mins = Mathf.FloorToInt(FloodStateMachine.PhaseRemainingSec / 60f);
            int secs = Mathf.FloorToInt(FloodStateMachine.PhaseRemainingSec % 60f);
            string timer = $"{mins:00}:{secs:00}";

            string header =
                $"<color=#FFD466><b>{FloodStateMachine.CurrentMode}</b></color>  |  " +
                $"Round {FloodStateMachine.CurrentRound}/{Math.Max(1, FloodStateMachine.MaxRounds)}  |  " +
                $"<color=#8AE6FF><b>{FloodStateMachine.CurrentPhase}</b></color>  —  <b>{timer}</b>";

            GUI.Label(new Rect(x + 10f, y + 6f, w - 20f, 24f), header, _topTitleStyle);
            GUI.Label(
                new Rect(x + 10f, y + 30f, w - 20f, 20f),
                $"<color=#C6CFD8>Arena / Fleet: <b>{FloodStateMachine.ActiveArenaOrShipLabel}</b>  |  Team #{Math.Max(1, FloodStateMachine.LocalTeamId)}</color>",
                _subLabelStyle);

            if (FloodStateMachine.CurrentMode != FloodGameMode.DrakkarWars)
            {
                float dryY = FloodBasinManager.DryWaterWorldY;
                float floodY = FloodBasinManager.FloodTargetWorldY;
                float currentY = DynamicWaterController.CurrentWaterY;
                float span = Mathf.Max(0.1f, floodY - dryY);
                float fill = Mathf.Clamp01((currentY - dryY) / span);

                Rect barRect = new Rect(x + 12f, y + 52f, w - 24f, 16f);
                DrawProgressBar(barRect, fill, _barWaterTex);
                GUI.Label(
                    new Rect(barRect.x + 6f, barRect.y - 1f, barRect.width - 12f, 18f),
                    $"<b>Water Level: {currentY:F1}m</b>  (Target: {floodY:F1}m)",
                    _subLabelStyle);
            }
        }

        private static void DrawRaftBuoyancyPanel()
        {
            float w = 270f;
            float h = 114f;
            float x = 16f;
            float y = 16f;

            GUI.Box(new Rect(x, y, w, h), GUIContent.none, _panelStyle);
            GUI.Label(new Rect(x + 10f, y + 8f, w - 20f, 20f), "<color=#FFD466><b>RAFT BUOYANCY MONITOR</b></color>", _labelStyle);

            TeamBuoyancySummary s = FloodStateMachine.LocalBuoyancy;
            if (s == null || s.PieceCount == 0)
            {
                GUI.Label(
                    new Rect(x + 10f, y + 34f, w - 20f, 64f),
                    "<color=#FFA94D><b>No raft pieces placed yet!</b></color>\nEquip Hammer and build Pine Decks / Corewood Pontoons inside your bay.",
                    _subLabelStyle);
                return;
            }

            float ratio = (s.TotalBuoyancy + s.TotalWeight) > 0.01f
                ? Mathf.Clamp01(s.TotalBuoyancy / (s.TotalBuoyancy + s.TotalWeight))
                : 0.5f;

            Texture2D fillTex = s.IsAfloat ? _barGreenTex : _barRedTex;
            DrawProgressBar(new Rect(x + 10f, y + 32f, w - 20f, 16f), ratio, fillTex);

            string statusHex = s.IsAfloat ? "#72FF8C" : "#FF6458";
            string statusLabel = s.IsAfloat
                ? "SEAWORTHY (AFLOAT)"
                : (s.HullCount == 0 ? "WARNING: NO HULL!" : "WARNING: WILL SINK!");

            GUI.Label(new Rect(x + 10f, y + 52f, w - 20f, 20f), $"<color={statusHex}><b>{statusLabel}</b></color>", _labelStyle);
            GUI.Label(
                new Rect(x + 10f, y + 74f, w - 20f, 34f),
                $"Pieces: <b>{s.PieceCount}</b>  |  Hulls: <b>{s.HullCount}</b>  |  Islands: <b>{s.ComponentCount}</b>\n" +
                $"Buoyancy: <b>+{s.TotalBuoyancy:F1}</b>  |  Weight: <b>-{s.TotalWeight:F1}</b>  (Net: <b>{s.NetBuoyancy:+0.0;-0.0;0.0}</b>)",
                _subLabelStyle);
        }

        private static void DrawDrakkarFleetPanel()
        {
            float w = 310f;
            float h = 178f;
            float x = 16f;
            float y = 16f;

            GUI.Box(new Rect(x, y, w, h), GUIContent.none, _panelStyle);
            GUI.Label(new Rect(x + 10f, y + 8f, w - 20f, 20f), "<color=#FFD466><b>DRAKKAR FLEET INTEGRITY (4-ZONE)</b></color>", _labelStyle);

            DrawSingleShipZoneBlock(new Rect(x + 10f, y + 32f, w - 20f, 66f), "RED RAVENS", "#FF6E64", DrakkarShipEngine.RedShipState);
            DrawSingleShipZoneBlock(new Rect(x + 10f, y + 104f, w - 20f, 66f), "BLUE WOLVES", "#6EC4FF", DrakkarShipEngine.BlueShipState);
        }

        private static void DrawSingleShipZoneBlock(Rect rect, string fleetName, string hex, ShipZoneState state)
        {
            if (state == null)
            {
                GUI.Label(rect, $"<color={hex}><b>{fleetName}</b></color>: Waiting for fleet sync...", _subLabelStyle);
                return;
            }

            float hullFrac = state.HullMaxHp > 0f ? Mathf.Clamp01(state.HullHp / state.HullMaxHp) : 0f;
            float rudderPct = state.RudderMaxHp > 0f ? (state.RudderHp / state.RudderMaxHp) * 100f : 0f;
            string kegTag = state.PowderKegIntact ? "<color=#FFE066>KEG: INTACT</color>" : "<color=#FF5850>KEG: DETONATED</color>";

            GUI.Label(
                new Rect(rect.x, rect.y, rect.width, 18f),
                $"<color={hex}><b>{fleetName}</b></color>  —  Hull: <b>{state.HullHp:F0}/{state.HullMaxHp:F0}</b>",
                _subLabelStyle);

            DrawProgressBar(
                new Rect(rect.x, rect.y + 19f, rect.width, 14f),
                hullFrac,
                hullFrac > 0.35f ? _barGreenTex : _barRedTex);

            GUI.Label(
                new Rect(rect.x, rect.y + 36f, rect.width, 24f),
                $"Mast: <b>{state.MastStagesRemaining}/2</b>  |  Rudder: <b>{rudderPct:F0}%</b>  |  {kegTag}",
                _subLabelStyle);
        }

        private static void DrawUtilityBar()
        {
            float w = 290f;
            float h = FloodStateMachine.PlankRepairChannelProgress > 0.001f ? 70f : 48f;
            float x = (Screen.width - w) * 0.5f;
            float y = Screen.height - h - 18f;

            GUI.Box(new Rect(x, y, w, h), GUIContent.none, _panelStyle);

            string keyName = (FloodConfig.UtilityKey != null ? FloodConfig.UtilityKey.Value : KeyCode.P).ToString();
            float cd = FloodStateMachine.LocalUtilityCooldownRemaining;
            string cdStr = cd > 0.05f ? $"<color=#FF8866>CD {cd:F1}s</color>" : "<color=#72FF8C>READY</color>";

            if (FloodStateMachine.CurrentMode == FloodGameMode.DrakkarWars)
            {
                GUI.Label(
                    new Rect(x + 10f, y + 8f, w - 20f, 28f),
                    $"<color=#FFD466><b>[{keyName}] Deck Plank Repair</b></color>  •  {cdStr}",
                    _labelStyle);

                if (FloodStateMachine.PlankRepairChannelProgress > 0.001f)
                {
                    DrawProgressBar(
                        new Rect(x + 12f, y + 40f, w - 24f, 18f),
                        FloodStateMachine.PlankRepairChannelProgress,
                        _barGoldTex);
                    GUI.Label(
                        new Rect(x + 16f, y + 40f, w - 32f, 18f),
                        $"<b>Repairing Planks... {FloodStateMachine.PlankRepairChannelProgress * 100f:F0}%</b>",
                        _subLabelStyle);
                }
            }
            else
            {
                GUI.Label(
                    new Rect(x + 10f, y + 10f, w - 20f, 28f),
                    $"<color=#FFD466><b>[{keyName}] Basalt Bomb</b></color>  (x{FloodStateMachine.LocalBasaltCharges})  •  {cdStr}",
                    _labelStyle);
            }
        }

        private static void DrawGoldAndHotkeysCard()
        {
            float w = 240f;
            float h = 84f;
            float x = Screen.width - w - 16f;
            float y = Screen.height - h - 18f;

            GUI.Box(new Rect(x, y, w, h), GUIContent.none, _panelStyle);

            string goldLine = FloodStateMachine.CurrentMode == FloodGameMode.TeamFlood
                ? $"<color=#FFE066><b>Gold: {FloodStateMachine.LocalPersonalGold}g</b></color>  <color=#66D9FF>(Team: {FloodStateMachine.LocalTeamGold}g)</color>"
                : $"<color=#FFE066><b>Haldor Gold: {FloodStateMachine.LocalPersonalGold}g</b></color>";

            GUI.Label(new Rect(x + 10f, y + 10f, w - 20f, 22f), goldLine, _labelStyle);
            GUI.Label(
                new Rect(x + 10f, y + 36f, w - 20f, 40f),
                "<color=#C6CFD8>[N] Haldor Shop   |   [O] Scoreboard\n[F7] Host Menu   |   [P] Utility</color>",
                _subLabelStyle);
        }

        private static void DrawSubmergedVignette()
        {
            float pulse = 0.22f + (0.14f * Mathf.Abs(Mathf.Sin(Time.unscaledTime * 4.5f)));
            Color prev = GUI.color;
            GUI.color = new Color(0.25f, 0.72f, 1.0f, pulse);

            float border = 26f;
            GUI.DrawTexture(new Rect(0f, 0f, Screen.width, border), _vignetteTex);
            GUI.DrawTexture(new Rect(0f, Screen.height - border, Screen.width, border), _vignetteTex);
            GUI.DrawTexture(new Rect(0f, border, border, Screen.height - (border * 2f)), _vignetteTex);
            GUI.DrawTexture(new Rect(Screen.width - border, border, border, Screen.height - (border * 2f)), _vignetteTex);
            GUI.color = prev;

            float warnW = 420f;
            float warnX = (Screen.width - warnW) * 0.5f;
            float warnY = Screen.height - 120f;
            GUI.Box(new Rect(warnX, warnY, warnW, 34f), GUIContent.none, _panelStyle);
            GUI.Label(
                new Rect(warnX + 8f, warnY + 6f, warnW - 16f, 24f),
                "<color=#FF7868><b>FREEZING SERPENT WATER! Press [P] to throw Basalt Bomb!</b></color>",
                _centerWarnStyle);
        }

        private static void DrawScoreboardOverlay()
        {
            float w = Mathf.Min(680f, Screen.width - 48f);
            float h = Mathf.Min(420f, Screen.height - 96f);
            float x = (Screen.width - w) * 0.5f;
            float y = (Screen.height - h) * 0.5f;

            GUI.Box(new Rect(x, y, w, h), GUIContent.none, _panelStyle);

            GUI.Label(
                new Rect(x + 14f, y + 10f, w - 28f, 26f),
                $"<color=#FFD466><b>VALHEIM FLOOD SCOREBOARD [O]</b></color>  —  {FloodStateMachine.CurrentMode} (Round {FloodStateMachine.CurrentRound}/{Math.Max(1, FloodStateMachine.MaxRounds)})",
                _topTitleStyle);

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
                string stateHex = r.IsAlive ? "#72FF8C" : "#FF7066";
                string stateText = r.IsAlive ? "Afloat" : "Sunk";

                GUI.Label(new Rect(x + 14f, rowY, 210f, 22f), r.DisplayName, _tableCellStyle);
                GUI.Label(new Rect(x + 228f, rowY, 70f, 22f), $"#{r.TeamId}", _tableCellStyle);
                GUI.Label(new Rect(x + 302f, rowY, 90f, 22f), $"<color=#FFE066>{r.Gold}g</color>", _tableCellStyle);
                GUI.Label(new Rect(x + 396f, rowY, 100f, 22f), $"{r.DamageDealt:F0}", _tableCellStyle);
                GUI.Label(new Rect(x + 500f, rowY, 70f, 22f), r.RoundsWon.ToString(), _tableCellStyle);
                GUI.Label(new Rect(x + 574f, rowY, 90f, 22f), $"<color={stateHex}>{stateText}</color>", _tableCellStyle);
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

            _topTitleStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 14,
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
