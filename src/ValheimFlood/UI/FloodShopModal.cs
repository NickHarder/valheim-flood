#nullable disable
using System;
using System.Collections.Generic;
using Jotunn.Managers;
using UnityEngine;
using ValheimFlood.Audio;
using ValheimFlood.Config;
using ValheimFlood.Core;
using ValheimFlood.Match;

namespace ValheimFlood.UI
{
    /// <summary>
    /// [N] Haldor Gold Shop IMGUI modal (guarded by !GUIManager.IsHeadless()).
    /// Displays personal/team Gold balance, 1-click Starter Raft Blueprints during Build Phase,
    /// category filter (All/Weapons/Siege/Utility), 1-click purchase buttons via
    /// FloodRpcBus.SendShopPurchaseRequest, spatial-free UI sound cues, and a raft piece cost legend.
    /// </summary>
    public static class FloodShopModal
    {
        private enum ShopCategoryFilter
        {
            All = 0,
            Weapon = 1,
            Siege = 2,
            Utility = 3
        }

        // Cached static GUILayoutOption arrays for near-zero per-frame GC
        private static readonly GUILayoutOption[] OptNone = Array.Empty<GUILayoutOption>();
        private static readonly GUILayoutOption[] OptCloseButton = { GUILayout.Width(104f), GUILayout.Height(28f) };
        private static readonly GUILayoutOption[] OptTabButton = { GUILayout.Height(28f) };
        private static readonly GUILayoutOption[] OptBuyButton = { GUILayout.Width(132f), GUILayout.Height(36f) };
        private static readonly GUILayoutOption[] OptStarterBuildButton = { GUILayout.Width(116f), GUILayout.Height(34f) };
        private static readonly GUILayoutOption[] OptStarterReplaceButton = { GUILayout.Width(164f), GUILayout.Height(34f) };
        private static readonly GUILayoutOption[] OptScrollExpand = { GUILayout.ExpandHeight(true) };
        private static readonly GUILayoutOption[] OptIcon20 = { GUILayout.Width(20f), GUILayout.Height(20f) };
        private static readonly GUILayoutOption[] OptIcon28 = { GUILayout.Width(28f), GUILayout.Height(28f) };
        private static readonly GUILayoutOption[] OptIcon36 = { GUILayout.Width(36f), GUILayout.Height(36f) };

        private static bool _isOpen;
        private static bool _isBlockingInput;
        private static ShopCategoryFilter _selectedCategory = ShopCategoryFilter.All;
        private static Vector2 _scrollPos;
        private static string _feedbackText = string.Empty;
        private static bool _feedbackOk = true;
        private static float _feedbackUntilTime;

        // Cached IMGUI styles & textures (Weathered Dark-Oak & Hammered Gold)
        private static bool _stylesReady;
        private static Texture2D _bgTex;
        private static Texture2D _cardTex;
        private static Texture2D _blueprintCardTex;
        private static Texture2D _goldTrimTex;
        private static Texture2D _btnNormalTex;
        private static Texture2D _btnHoverTex;
        private static Texture2D _btnActiveTex;
        private static Texture2D _btnBuyTex;
        private static Texture2D _btnReplaceTex;
        private static Texture2D _btnOwnedTex;
        private static Texture2D _btnDisabledTex;

        private static GUIStyle _windowStyle;
        private static GUIStyle _cardStyle;
        private static GUIStyle _blueprintCardStyle;
        private static GUIStyle _titleStyle;
        private static GUIStyle _goldStyle;
        private static GUIStyle _bodyStyle;
        private static GUIStyle _subStyle;
        private static GUIStyle _tabStyle;
        private static GUIStyle _tabActiveStyle;
        private static GUIStyle _buyButtonStyle;
        private static GUIStyle _replaceButtonStyle;
        private static GUIStyle _ownedButtonStyle;
        private static GUIStyle _disabledButtonStyle;
        private static GUIStyle _closeButtonStyle;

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

            if (FloodHostMenuModal.IsOpen)
            {
                FloodHostMenuModal.Close();
            }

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
            _feedbackUntilTime = Time.unscaledTime + 4.0f;
        }

        public static void Dispose()
        {
            Close();
            DestroyTex(ref _bgTex);
            DestroyTex(ref _cardTex);
            DestroyTex(ref _blueprintCardTex);
            DestroyTex(ref _goldTrimTex);
            DestroyTex(ref _btnNormalTex);
            DestroyTex(ref _btnHoverTex);
            DestroyTex(ref _btnActiveTex);
            DestroyTex(ref _btnBuyTex);
            DestroyTex(ref _btnReplaceTex);
            DestroyTex(ref _btnOwnedTex);
            DestroyTex(ref _btnDisabledTex);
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

            Matrix4x4 prevMatrix = FloodHudOverlay.BeginGuiScale(out float vw, out float vh);
            try
            {
                float width = Mathf.Min(800f, vw - 48f);
                float height = Mathf.Min(620f, vh - 48f);
                float x = (vw - width) * 0.5f;
                float y = (vh - height) * 0.5f;

                GUILayout.BeginArea(new Rect(x, y, width, height), _windowStyle);

            // Header
            GUILayout.BeginHorizontal(OptNone);
            GUILayout.Label("<color=#FFD97D><b>HALDOR'S SHIPWRIGHT &amp; NAVAL ARMORY</b></color>  <size=12><color=#D4C3A3>[N]</color></size>", _titleStyle, OptNone);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Close [Esc]", _closeButtonStyle, OptCloseButton))
            {
                FloodSpatialAudioVfx.PlayUiSound("sfx_gui_button");
                Close();
            }
            GUILayout.EndHorizontal();

            GUILayout.Space(6f);

            // Gold balance strip
            GUILayout.BeginHorizontal(_cardStyle, OptNone);
            Rect goldIconRect = GUILayoutUtility.GetRect(20f, 20f, OptIcon20);
            FloodIconAtlas.DrawIcon(goldIconRect, FloodIconAtlas.KeyHudGold);
            GUILayout.Space(4f);
            GUILayout.Label(
                $"<color=#FFD97D><b>Personal Gold:</b> {FloodStateMachine.LocalPersonalGold}g</color>",
                _goldStyle,
                OptNone);

            if (FloodStateMachine.CurrentMode == FloodGameMode.TeamFlood ||
                FloodStateMachine.CurrentMode == FloodGameMode.RagnarokArmada)
            {
                GUILayout.Space(18f);
                GUILayout.Label(
                    $"<color=#E8C988><b>Team Treasury:</b> {FloodStateMachine.LocalTeamGold}g</color>",
                    _goldStyle,
                    OptNone);
            }

            GUILayout.FlexibleSpace();
            Rect modeIconRect = GUILayoutUtility.GetRect(20f, 20f, OptIcon20);
            FloodIconAtlas.DrawIcon(modeIconRect, FloodIconAtlas.GetModeKey(FloodStateMachine.CurrentMode));
            GUILayout.Space(4f);
            GUILayout.Label(
                $"<color=#D4C3A3>Mode: <b>{FloodStateMachine.CurrentMode}</b>  |  Phase: <b>{FloodStateMachine.CurrentPhase}</b></color>",
                _subStyle,
                OptNone);
            GUILayout.EndHorizontal();

            GUILayout.Space(6f);

            // Category filter tabs
            GUILayout.BeginHorizontal(OptNone);
            DrawCategoryButton("All", ShopCategoryFilter.All, FloodIconAtlas.KeyTabAll);
            DrawCategoryButton("Weapons", ShopCategoryFilter.Weapon, FloodIconAtlas.KeyTabWeapons);
            DrawCategoryButton("Siege", ShopCategoryFilter.Siege, FloodIconAtlas.KeyTabSiege);
            DrawCategoryButton("Utility", ShopCategoryFilter.Utility, FloodIconAtlas.KeyTabUtility);
            GUILayout.EndHorizontal();

            if (!string.IsNullOrEmpty(_feedbackText) && Time.unscaledTime <= _feedbackUntilTime)
            {
                GUILayout.Space(4f);
                string hex = _feedbackOk ? "#72FF8C" : "#FF6E5E";
                GUILayout.Label($"<color={hex}><b>{_feedbackText}</b></color>", _bodyStyle, OptNone);
            }

            GUILayout.Space(6f);

            _scrollPos = GUILayout.BeginScrollView(_scrollPos, OptScrollExpand);

            if (!FloodStateMachine.IsMatchActive)
            {
                GUILayout.BeginVertical(_cardStyle, OptNone);
                GUILayout.Label(
                    "<color=#FFA94D><b>Match is currently dormant.</b></color> Start a Flood or Drakkar match via <b>[F7]</b> Host Menu or <b>/flood start</b> to earn and spend Haldor Gold.",
                    _bodyStyle,
                    OptNone);
                GUILayout.EndVertical();
                GUILayout.Space(6f);
            }

            // Starter Raft Blueprints (1-click dry-dock spawn during Build Phase)
            bool isWarshipMode =
                FloodStateMachine.CurrentMode == FloodGameMode.DrakkarWars ||
                FloodStateMachine.CurrentMode == FloodGameMode.RagnarokArmada;

            bool showStarterBlueprints =
                FloodStateMachine.CurrentPhase == FloodPhase.Build &&
                !isWarshipMode &&
                (FloodBalanceConfig.Current == null || FloodBalanceConfig.Current.EnableStarterRaftBlueprints);

            if (showStarterBlueprints)
            {
                DrawStarterRaftBlueprintsSection();
                GUILayout.Space(8f);
            }

            List<ShopItemSpec> modeItems = FloodCatalog.GetShopItemsForMode(FloodStateMachine.CurrentMode);
            int drawnCount = 0;

            for (int i = 0; i < modeItems.Count; i++)
            {
                ShopItemSpec item = modeItems[i];
                if (!MatchesFilter(item, _selectedCategory))
                {
                    continue;
                }

                drawnCount++;
                DrawShopItemRow(item);
                GUILayout.Space(4f);
            }

            if (drawnCount == 0)
            {
                GUILayout.BeginVertical(_cardStyle, OptNone);
                GUILayout.Label("<color=#D4C3A3>No items available in this category for the current game mode.</color>", _bodyStyle, OptNone);
                GUILayout.EndVertical();
            }

            // Raft Piece Blueprint Cost Legend during Flood modes
            if (!isWarshipMode)
            {
                GUILayout.Space(10f);
                GUILayout.BeginHorizontal(OptNone);
                Rect raftHdrIcon = GUILayoutUtility.GetRect(20f, 20f, OptIcon20);
                FloodIconAtlas.DrawIcon(raftHdrIcon, FloodIconAtlas.KeyTabRaftPieces);
                GUILayout.Space(4f);
                GUILayout.Label("<color=#FFD97D><b>RAFT BUILD PIECE CATALOG (Place with Hammer during Build Phase)</b></color>", _bodyStyle, OptNone);
                GUILayout.EndHorizontal();
                GUILayout.Space(4f);

                IReadOnlyList<RaftPieceSpec> raftPieces = FloodCatalog.AllRaftPieces;
                for (int i = 0; i < raftPieces.Count; i++)
                {
                    RaftPieceSpec p = raftPieces[i];
                    string hullTag = p.IsHullFoundation ? "<color=#94E89B>HULL</color>" : "<color=#D4C3A3>DECK</color>";
                    string capTag = p.TeamCap > 0 ? $"  <color=#E8B064>(Max {p.TeamCap}/team)</color>" : string.Empty;
                    string funcDesc = GetSpecialRaftPieceDescription(p.PrefabName);
                    GUILayout.BeginHorizontal(_cardStyle, OptNone);
                    Rect pieceIconRect = GUILayoutUtility.GetRect(28f, 28f, OptIcon28);
                    FloodIconAtlas.DrawIcon(pieceIconRect, FloodIconAtlas.GetRaftPieceKey(p.PrefabName));
                    GUILayout.Space(6f);
                    GUILayout.BeginVertical(OptNone);
                    GUILayout.Label(
                        $"<b>{p.DisplayName}</b>  [{hullTag}]  <color=#FFD97D>{p.CostGold}g</color>  |  HP: {p.MaxHp:F0}  |  Buoyancy: +{p.BuoyancyScore:F1}  |  Weight: {p.WeightScore:F1}{capTag}",
                        _subStyle,
                        OptNone);
                    if (!string.IsNullOrEmpty(funcDesc))
                    {
                        GUILayout.Label($"<color=#E8C988>{funcDesc}</color>", _subStyle, OptNone);
                    }
                    GUILayout.EndVertical();
                    GUILayout.EndHorizontal();
                }
            }

            GUILayout.EndScrollView();

            GUILayout.Space(4f);
            GUILayout.Label(
                "<color=#D4C3A3>Weapons unlock for the full match. Consumables grant instant charges/items. Press [N] or [Esc] to close.</color>",
                _subStyle,
                OptNone);

            GUILayout.EndArea();

            // Subtle 2px Hammered Gold top & bottom trim border
            if (_goldTrimTex != null)
            {
                GUI.DrawTexture(new Rect(x, y, width, 2f), _goldTrimTex);
                GUI.DrawTexture(new Rect(x, y + height - 2f, width, 2f), _goldTrimTex);
            }
            }
            finally
            {
                FloodHudOverlay.EndGuiScale(prevMatrix);
            }
        }

        private static string GetSpecialRaftPieceDescription(string prefabName)
        {
            if (string.Equals(prefabName, "piece_shieldgenerator", StringComparison.OrdinalIgnoreCase))
            {
                return "Blocks enemy projectiles (pre-fueled)";
            }

            if (string.Equals(prefabName, "piece_turret", StringComparison.OrdinalIgnoreCase))
            {
                return "Auto-fires bolts at rival rafts";
            }

            return string.Empty;
        }

        private static void DrawStarterRaftBlueprintsSection()
        {
            GUILayout.BeginHorizontal(OptNone);
            Rect bpHdrIcon = GUILayoutUtility.GetRect(20f, 20f, OptIcon20);
            FloodIconAtlas.DrawIcon(bpHdrIcon, FloodIconAtlas.KeyTabStarterBlueprints);
            GUILayout.Space(4f);
            GUILayout.Label(
                "<color=#FFD97D><b>VALHEIM SHIPWRIGHT &amp; SAIL-RAFT DOCKYARD</b></color>",
                _bodyStyle,
                OptNone);
            GUILayout.EndHorizontal();
            GUILayout.Space(4f);

            int spendableGold = FloodStateMachine.CurrentMode == FloodGameMode.TeamFlood
                ? FloodStateMachine.LocalTeamGold + FloodStateMachine.LocalPersonalGold
                : FloodStateMachine.LocalPersonalGold;
            int currentRound = Math.Max(1, FloodStateMachine.CurrentRound);

            // Subsection 1: 1-Click Sail-Raft Blueprints
            GUILayout.Label(
                "<color=#E8C988><b>1. 1-Click Sail-Raft Blueprints</b></color>  <color=#D4C3A3>(Launches onto a working Viking Sail &amp; Rudder on Flood Rise)</color>",
                _subStyle,
                OptNone);
            GUILayout.Space(3f);

            IReadOnlyList<StarterRaftTemplate> templates = StarterRaftCatalog.ShopTemplates;
            for (int i = 0; i < templates.Count; i++)
            {
                StarterRaftTemplate tpl = templates[i];
                if (tpl == null)
                {
                    continue;
                }

                bool roundLocked = currentRound < tpl.MinRound;
                bool canAfford = spendableGold >= tpl.CostGold;
                int pieceCount = tpl.Pieces != null ? tpl.Pieces.Count : 0;
                string roundTag = tpl.MinRound > 1 ? $"  <color=#E8B064>[Round {tpl.MinRound}+]</color>" : string.Empty;

                GUILayout.BeginHorizontal(_blueprintCardStyle, OptNone);
                Rect tplIconRect = GUILayoutUtility.GetRect(36f, 36f, OptIcon36);
                FloodIconAtlas.DrawIcon(tplIconRect, FloodIconAtlas.GetStarterRaftKey(tpl.Id));
                GUILayout.Space(8f);

                GUILayout.BeginVertical(OptNone);
                GUILayout.Label(
                    $"<b>{tpl.DisplayName}</b>  <color=#FFD97D>{tpl.CostGold}g</color>{roundTag}  <size=11><color=#94E89B>({pieceCount} pieces)</color></size>",
                    _bodyStyle,
                    OptNone);
                GUILayout.Label($"<color=#D4C3A3>{tpl.Description}</color>", _subStyle, OptNone);
                GUILayout.EndVertical();

                GUILayout.FlexibleSpace();

                if (roundLocked)
                {
                    if (GUILayout.Button($"ROUND {tpl.MinRound}+", _disabledButtonStyle, OptStarterBuildButton))
                    {
                        FloodSpatialAudioVfx.PlayUiSound("sfx_gui_button", 0.72f);
                        SetFeedback($"'{tpl.DisplayName}' unlocks on Round {tpl.MinRound}.", false);
                    }
                }
                else if (!canAfford)
                {
                    if (GUILayout.Button($"NEED {tpl.CostGold}g", _disabledButtonStyle, OptStarterBuildButton))
                    {
                        FloodSpatialAudioVfx.PlayUiSound("sfx_gui_button", 0.72f);
                        SetFeedback($"Need {tpl.CostGold}g to build '{tpl.DisplayName}' (have {spendableGold}g).", false);
                    }
                }
                else
                {
                    if (GUILayout.Button($"BUILD ({tpl.CostGold}g)", _buyButtonStyle, OptStarterBuildButton))
                    {
                        FloodSpatialAudioVfx.PlayUiSound("sfx_coins_placed");
                        FloodStateMachine.RequestStarterRaftClient(tpl.Id, clearExisting: false);
                        SetFeedback($"Requested starter raft '{tpl.DisplayName}'...", true);
                    }

                    GUILayout.Space(4f);

                    if (GUILayout.Button("REPLACE (100% Refund)", _replaceButtonStyle, OptStarterReplaceButton))
                    {
                        FloodSpatialAudioVfx.PlayUiSound("sfx_coins_placed");
                        FloodStateMachine.RequestStarterRaftClient(tpl.Id, clearExisting: true);
                        SetFeedback($"Replacing bay with '{tpl.DisplayName}'...", true);
                    }
                }

                GUILayout.EndHorizontal();
                GUILayout.Space(3f);
            }

            // Subsection 2: Real Ship Hull Upgrades
            GUILayout.Space(6f);
            GUILayout.Label(
                "<color=#E8C988><b>2. Real Ship Hull Upgrades</b></color>  <color=#D4C3A3>(Replaces your bay with an authentic drivable Valheim hull)</color>",
                _subStyle,
                OptNone);
            GUILayout.Space(3f);

            DrawShipwrightHullRow(
                "Karve Hull",
                "shipwright_hull:karve",
                FloodShipwrightMath.GetShipwrightHullCost(FloodShipClass.Karve),
                "Agile Viking coastal hull with working sail & rudder (1250 HP).",
                FloodIconAtlas.KeyHudDrakkarHull,
                spendableGold);

            DrawShipwrightHullRow(
                "Longship Hull",
                "shipwright_hull:longship",
                FloodShipwrightMath.GetShipwrightHullCost(FloodShipClass.Longship),
                "Fast Viking longship with high gunwales & broadside deck (2000 HP).",
                FloodIconAtlas.KeyHudDrakkarMast,
                spendableGold);

            DrawShipwrightHullRow(
                "Drakkar Warship",
                "shipwright_hull:drakkar",
                FloodShipwrightMath.GetShipwrightHullCost(FloodShipClass.Drakkar),
                "Heavy Ashlands flagship hull with commanding deck space (2850 HP).",
                FloodIconAtlas.KeyModeDrakkarWars,
                spendableGold);

            // Subsection 3: Deck Hardpoint Mounts
            GUILayout.Space(6f);
            GUILayout.Label(
                "<color=#E8C988><b>3. Deck Hardpoint Mounts</b></color>  <color=#D4C3A3>(Bolted directly onto your Sail-Raft or Warship deck)</color>",
                _subStyle,
                OptNone);
            GUILayout.Space(3f);

            DrawShipwrightMountRow(
                "Shield Bulwarks",
                "shipwright_mount:bulwark",
                FloodShipwrightMath.GetShipwrightMountCost("bulwark"),
                "Port & starboard armored timber bulwarks mounted to your vessel.",
                FloodIconAtlas.KeyRaftDarkwoodWall,
                spendableGold);

            DrawShipwrightMountRow(
                "Ballista Turret",
                "shipwright_mount:turret",
                FloodShipwrightMath.GetShipwrightMountCost("turret"),
                "Pre-loaded deck auto-ballista bolted to your ship.",
                FloodIconAtlas.KeyRaftTurret,
                spendableGold);

            DrawShipwrightMountRow(
                "Dvergr Ward Dome",
                "shipwright_mount:ward",
                FloodShipwrightMath.GetShipwrightMountCost("ward"),
                "Pre-fueled projectile shield dome anchored on deck.",
                FloodIconAtlas.KeyRaftShieldGenerator,
                spendableGold);

            DrawShipwrightMountRow(
                "Broadside Catapult",
                "shipwright_mount:catapult",
                FloodShipwrightMath.GetShipwrightMountCost("catapult"),
                "Auto-reloading siege catapult mounted to your vessel!",
                FloodIconAtlas.KeyTabSiege,
                spendableGold);
        }

        private static void DrawShipwrightHullRow(
            string displayName,
            string requestId,
            int costGold,
            string description,
            string iconKey,
            int spendableGold)
        {
            bool canAfford = spendableGold >= costGold;

            GUILayout.BeginHorizontal(_blueprintCardStyle, OptNone);
            Rect iconRect = GUILayoutUtility.GetRect(36f, 36f, OptIcon36);
            FloodIconAtlas.DrawIcon(iconRect, iconKey);
            GUILayout.Space(8f);

            GUILayout.BeginVertical(OptNone);
            GUILayout.Label($"<b>{displayName}</b>  <color=#FFD97D>{costGold}g</color>  <size=11><color=#E8C988>[Ship Hull]</color></size>", _bodyStyle, OptNone);
            GUILayout.Label($"<color=#D4C3A3>{description}</color>", _subStyle, OptNone);
            GUILayout.EndVertical();

            GUILayout.FlexibleSpace();

            if (!canAfford)
            {
                if (GUILayout.Button($"NEED {costGold}g", _disabledButtonStyle, OptBuyButton))
                {
                    FloodSpatialAudioVfx.PlayUiSound("sfx_gui_button", 0.72f);
                    SetFeedback($"Need {costGold}g to upgrade to '{displayName}' (have {spendableGold}g).", false);
                }
            }
            else
            {
                if (GUILayout.Button($"UPGRADE ({costGold}g)", _buyButtonStyle, OptBuyButton))
                {
                    FloodSpatialAudioVfx.PlayUiSound("sfx_coins_placed");
                    FloodStateMachine.RequestStarterRaftClient(requestId, clearExisting: true);
                    SetFeedback($"Commissioned '{displayName}' at the dockyard...", true);
                }
            }

            GUILayout.EndHorizontal();
            GUILayout.Space(3f);
        }

        private static void DrawShipwrightMountRow(
            string displayName,
            string requestId,
            int costGold,
            string description,
            string iconKey,
            int spendableGold)
        {
            bool canAfford = spendableGold >= costGold;

            GUILayout.BeginHorizontal(_blueprintCardStyle, OptNone);
            Rect iconRect = GUILayoutUtility.GetRect(36f, 36f, OptIcon36);
            FloodIconAtlas.DrawIcon(iconRect, iconKey);
            GUILayout.Space(8f);

            GUILayout.BeginVertical(OptNone);
            GUILayout.Label($"<b>{displayName}</b>  <color=#FFD97D>{costGold}g</color>  <size=11><color=#94E89B>[Deck Mount]</color></size>", _bodyStyle, OptNone);
            GUILayout.Label($"<color=#D4C3A3>{description}</color>", _subStyle, OptNone);
            GUILayout.EndVertical();

            GUILayout.FlexibleSpace();

            if (!canAfford)
            {
                if (GUILayout.Button($"NEED {costGold}g", _disabledButtonStyle, OptBuyButton))
                {
                    FloodSpatialAudioVfx.PlayUiSound("sfx_gui_button", 0.72f);
                    SetFeedback($"Need {costGold}g to mount '{displayName}' (have {spendableGold}g).", false);
                }
            }
            else
            {
                if (GUILayout.Button($"MOUNT ({costGold}g)", _buyButtonStyle, OptBuyButton))
                {
                    FloodSpatialAudioVfx.PlayUiSound("sfx_coins_placed");
                    FloodStateMachine.RequestStarterRaftClient(requestId, clearExisting: false);
                    SetFeedback($"Mounting '{displayName}' onto your vessel...", true);
                }
            }

            GUILayout.EndHorizontal();
            GUILayout.Space(3f);
        }

        private static void DrawCategoryButton(string label, ShopCategoryFilter filter, string iconKey)
        {
            GUIStyle style = _selectedCategory == filter ? _tabActiveStyle : _tabStyle;
            bool clicked = GUILayout.Button("     " + label, style, OptTabButton);
            Rect btnRect = GUILayoutUtility.GetLastRect();
            if (Event.current.type == EventType.Repaint && btnRect.width > 24f)
            {
                FloodIconAtlas.DrawIcon(
                    new Rect(btnRect.x + 8f, btnRect.y + ((btnRect.height - 18f) * 0.5f), 18f, 18f),
                    iconKey);
            }

            if (clicked)
            {
                _selectedCategory = filter;
                FloodSpatialAudioVfx.PlayUiSound("sfx_gui_button");
            }
        }

        private static bool MatchesFilter(ShopItemSpec item, ShopCategoryFilter filter)
        {
            if (item == null)
            {
                return false;
            }

            switch (filter)
            {
                case ShopCategoryFilter.Weapon:
                    return string.Equals(item.Category, "Weapon", StringComparison.OrdinalIgnoreCase);
                case ShopCategoryFilter.Siege:
                    return string.Equals(item.Category, "Siege", StringComparison.OrdinalIgnoreCase);
                case ShopCategoryFilter.Utility:
                    return string.Equals(item.Category, "Utility", StringComparison.OrdinalIgnoreCase);
                default:
                    return true;
            }
        }

        private static void DrawShopItemRow(ShopItemSpec item)
        {
            bool owned = !item.IsConsumable && FloodStateMachine.LocalUnlockedItems.Contains(item.ItemId);
            int spendable = FloodStateMachine.CurrentMode == FloodGameMode.RagnarokArmada
                ? FloodStateMachine.LocalPersonalGold + FloodStateMachine.LocalTeamGold
                : FloodStateMachine.LocalPersonalGold;
            bool canAfford = spendable >= item.CostGold;
            bool matchActive = FloodStateMachine.IsMatchActive;

            GUILayout.BeginHorizontal(_cardStyle, OptNone);
            Rect itemIconRect = GUILayoutUtility.GetRect(36f, 36f, OptIcon36);
            FloodIconAtlas.DrawIcon(itemIconRect, FloodIconAtlas.GetShopItemKey(item.ItemId));
            GUILayout.Space(8f);

            GUILayout.BeginVertical(OptNone);
            string typeTag = item.IsConsumable ? "<color=#E8C988>Consumable</color>" : "<color=#FFD97D>Match Unlock</color>";
            GUILayout.Label($"<b>{item.DisplayName}</b>  <size=11>[{item.Category} • {typeTag}]</size>", _bodyStyle, OptNone);

            string ammoDetail = !string.IsNullOrEmpty(item.AmmoPrefab) && item.AmmoCount > 0
                ? $"Includes {item.AmmoCount}x {item.AmmoPrefab}"
                : (item.IsConsumable && item.AmmoCount > 0 ? $"Grants +{item.AmmoCount} charge(s)" : $"Prefab: {item.PrefabName}");
            GUILayout.Label($"<color=#D4C3A3>{ammoDetail}</color>", _subStyle, OptNone);
            GUILayout.EndVertical();

            GUILayout.FlexibleSpace();

            if (owned)
            {
                if (GUILayout.Button("OWNED", _ownedButtonStyle, OptBuyButton))
                {
                    FloodSpatialAudioVfx.PlayUiSound("sfx_gui_button", 0.72f);
                    SetFeedback($"'{item.DisplayName}' is already unlocked for this match.", true);
                }
            }
            else if (!matchActive)
            {
                if (GUILayout.Button($"{item.CostGold}g", _disabledButtonStyle, OptBuyButton))
                {
                    FloodSpatialAudioVfx.PlayUiSound("sfx_gui_button", 0.72f);
                    SetFeedback("Start a match via [F7] to purchase items.", false);
                }
            }
            else if (canAfford)
            {
                string buyLabel = item.CostGold <= 0 ? "CLAIM FREE" : $"BUY ({item.CostGold}g)";
                if (GUILayout.Button(buyLabel, _buyButtonStyle, OptBuyButton))
                {
                    FloodSpatialAudioVfx.PlayUiSound("sfx_coins_placed");
                    FloodRpcBus.SendShopPurchaseRequest(item.ItemId);
                    SetFeedback($"Requested '{item.DisplayName}'...", true);
                }
            }
            else
            {
                if (GUILayout.Button($"NEED {item.CostGold}g", _disabledButtonStyle, OptBuyButton))
                {
                    FloodSpatialAudioVfx.PlayUiSound("sfx_gui_button", 0.72f);
                    SetFeedback($"Not enough Gold for '{item.DisplayName}' (need {item.CostGold}g).", false);
                }
            }

            GUILayout.EndHorizontal();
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

            // Weathered Valheim Dark Oak (#18100A / #22170F), Warm Oak Cards (#2C1E14), Shipwright Timber (#302216), Hammered Gold (#C89B3C / #FFD97D), Warm Parchment (#F2E4C6)
            _bgTex = MakeTex(new Color(0.094f, 0.063f, 0.039f, 0.97f));            // #18100A
            _cardTex = MakeTex(new Color(0.173f, 0.118f, 0.078f, 0.92f));          // #2C1E14
            _blueprintCardTex = MakeTex(new Color(0.188f, 0.133f, 0.086f, 0.94f)); // #302216
            _goldTrimTex = MakeTex(new Color(0.784f, 0.608f, 0.235f, 0.96f));      // #C89B3C
            _btnNormalTex = MakeTex(new Color(0.220f, 0.153f, 0.102f, 0.96f));     // Warm Timber
            _btnHoverTex = MakeTex(new Color(0.298f, 0.212f, 0.141f, 0.98f));      // Burnished Oak
            _btnActiveTex = MakeTex(new Color(0.620f, 0.455f, 0.165f, 0.96f));     // Hammered Gold Accent
            _btnBuyTex = MakeTex(new Color(0.180f, 0.420f, 0.210f, 0.96f));        // Deep Pine Green
            _btnReplaceTex = MakeTex(new Color(0.560f, 0.365f, 0.130f, 0.96f));    // Warm Amber
            _btnOwnedTex = MakeTex(new Color(0.200f, 0.280f, 0.180f, 0.92f));      // Moss Oak Owned
            _btnDisabledTex = MakeTex(new Color(0.180f, 0.145f, 0.118f, 0.85f));   // Muted Aged Wood

            Color warmParchment = new Color(0.949f, 0.894f, 0.776f, 1f);           // #F2E4C6
            Color warmSub = new Color(0.831f, 0.765f, 0.639f, 1f);                 // #D4C3A3
            Color hammeredGoldText = new Color(1.0f, 0.851f, 0.490f, 1f);          // #FFD97D

            _windowStyle = new GUIStyle(GUI.skin.box)
            {
                padding = new RectOffset(14, 14, 12, 12),
                normal = { background = _bgTex }
            };

            _cardStyle = new GUIStyle(GUI.skin.box)
            {
                padding = new RectOffset(10, 10, 7, 7),
                margin = new RectOffset(2, 2, 2, 2),
                normal = { background = _cardTex }
            };

            _blueprintCardStyle = new GUIStyle(GUI.skin.box)
            {
                padding = new RectOffset(10, 10, 7, 7),
                margin = new RectOffset(2, 2, 2, 2),
                normal = { background = _blueprintCardTex }
            };

            _titleStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 18,
                fontStyle = FontStyle.Bold,
                richText = true,
                normal = { textColor = hammeredGoldText }
            };

            _goldStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 14,
                fontStyle = FontStyle.Bold,
                richText = true,
                normal = { textColor = warmParchment }
            };

            _bodyStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 13,
                richText = true,
                wordWrap = true,
                normal = { textColor = warmParchment }
            };

            _subStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 11,
                richText = true,
                wordWrap = true,
                normal = { textColor = warmSub }
            };

            _tabStyle = new GUIStyle(GUI.skin.button)
            {
                fontSize = 12,
                fontStyle = FontStyle.Bold,
                normal = { background = _btnNormalTex, textColor = warmParchment },
                hover = { background = _btnHoverTex, textColor = Color.white }
            };

            _tabActiveStyle = new GUIStyle(_tabStyle)
            {
                normal = { background = _btnActiveTex, textColor = new Color(1f, 0.96f, 0.80f, 1f) },
                hover = { background = _btnActiveTex, textColor = Color.white }
            };

            _buyButtonStyle = new GUIStyle(GUI.skin.button)
            {
                fontSize = 12,
                fontStyle = FontStyle.Bold,
                normal = { background = _btnBuyTex, textColor = warmParchment },
                hover = { background = _btnActiveTex, textColor = Color.white }
            };

            _replaceButtonStyle = new GUIStyle(GUI.skin.button)
            {
                fontSize = 11,
                fontStyle = FontStyle.Bold,
                normal = { background = _btnReplaceTex, textColor = warmParchment },
                hover = { background = _btnActiveTex, textColor = Color.white }
            };

            _ownedButtonStyle = new GUIStyle(GUI.skin.button)
            {
                fontSize = 12,
                fontStyle = FontStyle.Bold,
                normal = { background = _btnOwnedTex, textColor = new Color(0.76f, 0.95f, 0.72f, 1f) },
                hover = { background = _btnOwnedTex, textColor = new Color(0.76f, 0.95f, 0.72f, 1f) }
            };

            _disabledButtonStyle = new GUIStyle(GUI.skin.button)
            {
                fontSize = 12,
                fontStyle = FontStyle.Bold,
                normal = { background = _btnDisabledTex, textColor = new Color(0.58f, 0.52f, 0.45f, 1f) },
                hover = { background = _btnDisabledTex, textColor = new Color(0.58f, 0.52f, 0.45f, 1f) }
            };

            _closeButtonStyle = new GUIStyle(GUI.skin.button)
            {
                fontSize = 12,
                fontStyle = FontStyle.Bold,
                normal = { background = _btnNormalTex, textColor = warmParchment },
                hover = { background = _btnHoverTex, textColor = Color.white }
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
