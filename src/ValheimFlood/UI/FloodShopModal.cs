#nullable disable
using System;
using System.Collections.Generic;
using Jotunn.Managers;
using UnityEngine;
using ValheimFlood.Core;
using ValheimFlood.Match;

namespace ValheimFlood.UI
{
    /// <summary>
    /// [N] Haldor Gold Shop IMGUI modal (guarded by !GUIManager.IsHeadless()).
    /// Displays personal/team Gold balance, category filter (All/Weapons/Siege/Utility),
    /// 1-click purchase buttons via FloodRpcBus.SendShopPurchaseRequest, and a raft piece cost legend.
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

        private static bool _isOpen;
        private static bool _isBlockingInput;
        private static ShopCategoryFilter _selectedCategory = ShopCategoryFilter.All;
        private static Vector2 _scrollPos;
        private static string _feedbackText = string.Empty;
        private static bool _feedbackOk = true;
        private static float _feedbackUntilTime;

        // Cached IMGUI styles & textures
        private static bool _stylesReady;
        private static Texture2D _bgTex;
        private static Texture2D _cardTex;
        private static Texture2D _btnNormalTex;
        private static Texture2D _btnHoverTex;
        private static Texture2D _btnActiveTex;
        private static Texture2D _btnBuyTex;
        private static Texture2D _btnOwnedTex;
        private static Texture2D _btnDisabledTex;

        private static GUIStyle _windowStyle;
        private static GUIStyle _cardStyle;
        private static GUIStyle _titleStyle;
        private static GUIStyle _goldStyle;
        private static GUIStyle _bodyStyle;
        private static GUIStyle _subStyle;
        private static GUIStyle _tabStyle;
        private static GUIStyle _tabActiveStyle;
        private static GUIStyle _buyButtonStyle;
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
            DestroyTex(ref _btnNormalTex);
            DestroyTex(ref _btnHoverTex);
            DestroyTex(ref _btnActiveTex);
            DestroyTex(ref _btnBuyTex);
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

            EnsureStyles();

            float width = Mathf.Min(780f, Screen.width - 48f);
            float height = Mathf.Min(600f, Screen.height - 48f);
            float x = (Screen.width - width) * 0.5f;
            float y = (Screen.height - height) * 0.5f;

            GUILayout.BeginArea(new Rect(x, y, width, height), _windowStyle);

            // Header
            GUILayout.BeginHorizontal();
            GUILayout.Label("<color=#FFD466><b>HALDOR'S FLOOD &amp; NAVAL SHOP</b></color>  <size=12><color=#C8C2B0>[N]</color></size>", _titleStyle);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Close [Esc]", _closeButtonStyle, GUILayout.Width(104f), GUILayout.Height(28f)))
            {
                Close();
            }
            GUILayout.EndHorizontal();

            GUILayout.Space(6f);

            // Gold balance strip
            GUILayout.BeginHorizontal(_cardStyle);
            GUILayout.Label(
                $"<color=#FFE066><b>Personal Gold:</b> {FloodStateMachine.LocalPersonalGold}g</color>",
                _goldStyle);

            if (FloodStateMachine.CurrentMode == FloodGameMode.TeamFlood)
            {
                GUILayout.Space(20f);
                GUILayout.Label(
                    $"<color=#66D9FF><b>Team Treasury:</b> {FloodStateMachine.LocalTeamGold}g</color>",
                    _goldStyle);
            }

            GUILayout.FlexibleSpace();
            GUILayout.Label(
                $"<color=#B8C4CC>Mode: <b>{FloodStateMachine.CurrentMode}</b>  |  Phase: <b>{FloodStateMachine.CurrentPhase}</b></color>",
                _subStyle);
            GUILayout.EndHorizontal();

            GUILayout.Space(6f);

            // Category filter tabs
            GUILayout.BeginHorizontal();
            DrawCategoryButton("All", ShopCategoryFilter.All);
            DrawCategoryButton("Weapons", ShopCategoryFilter.Weapon);
            DrawCategoryButton("Siege", ShopCategoryFilter.Siege);
            DrawCategoryButton("Utility", ShopCategoryFilter.Utility);
            GUILayout.EndHorizontal();

            if (!string.IsNullOrEmpty(_feedbackText) && Time.unscaledTime <= _feedbackUntilTime)
            {
                GUILayout.Space(4f);
                string hex = _feedbackOk ? "#72FF8C" : "#FF6E5E";
                GUILayout.Label($"<color={hex}><b>{_feedbackText}</b></color>", _bodyStyle);
            }

            GUILayout.Space(6f);

            _scrollPos = GUILayout.BeginScrollView(_scrollPos, GUILayout.ExpandHeight(true));

            if (!FloodStateMachine.IsMatchActive)
            {
                GUILayout.BeginVertical(_cardStyle);
                GUILayout.Label(
                    "<color=#FFA94D><b>Match is currently dormant.</b></color> Start a Flood or Drakkar match via <b>[F7]</b> Host Menu or <b>/flood start</b> to earn and spend Haldor Gold.",
                    _bodyStyle);
                GUILayout.EndVertical();
                GUILayout.Space(6f);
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
                GUILayout.BeginVertical(_cardStyle);
                GUILayout.Label("<color=#C8C2B0>No items available in this category for the current game mode.</color>", _bodyStyle);
                GUILayout.EndVertical();
            }

            // Raft Piece Blueprint Cost Legend during Flood modes
            if (FloodStateMachine.CurrentMode != FloodGameMode.DrakkarWars)
            {
                GUILayout.Space(10f);
                GUILayout.Label("<color=#FFD466><b>RAFT BUILD PIECE CATALOG (Place with Hammer during Build Phase)</b></color>", _bodyStyle);
                GUILayout.Space(4f);

                IReadOnlyList<RaftPieceSpec> raftPieces = FloodCatalog.AllRaftPieces;
                for (int i = 0; i < raftPieces.Count; i++)
                {
                    RaftPieceSpec p = raftPieces[i];
                    string hullTag = p.IsHullFoundation ? "<color=#66E68A>HULL</color>" : "<color=#A8B0B8>DECK</color>";
                    string capTag = p.TeamCap > 0 ? $"  <color=#FFBE55>(Max {p.TeamCap}/team)</color>" : string.Empty;
                    GUILayout.BeginHorizontal(_cardStyle);
                    GUILayout.Label(
                        $"<b>{p.DisplayName}</b>  [{hullTag}]  <color=#FFE066>{p.CostGold}g</color>  |  HP: {p.MaxHp:F0}  |  Buoyancy: +{p.BuoyancyScore:F1}  |  Weight: {p.WeightScore:F1}{capTag}",
                        _subStyle);
                    GUILayout.EndHorizontal();
                }
            }

            GUILayout.EndScrollView();

            GUILayout.Space(4f);
            GUILayout.Label(
                "<color=#9EA8B2>Weapons unlock for the full match. Consumables grant instant charges/items. Press [N] or [Esc] to close.</color>",
                _subStyle);

            GUILayout.EndArea();
        }

        private static void DrawCategoryButton(string label, ShopCategoryFilter filter)
        {
            GUIStyle style = _selectedCategory == filter ? _tabActiveStyle : _tabStyle;
            if (GUILayout.Button(label, style, GUILayout.Height(28f)))
            {
                _selectedCategory = filter;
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
            bool canAfford = FloodStateMachine.LocalPersonalGold >= item.CostGold;
            bool matchActive = FloodStateMachine.IsMatchActive;

            GUILayout.BeginHorizontal(_cardStyle);

            GUILayout.BeginVertical();
            string typeTag = item.IsConsumable ? "<color=#66D9FF>Consumable</color>" : "<color=#FFD466>Match Unlock</color>";
            GUILayout.Label($"<b>{item.DisplayName}</b>  <size=11>[{item.Category} • {typeTag}]</size>", _bodyStyle);

            string ammoDetail = !string.IsNullOrEmpty(item.AmmoPrefab) && item.AmmoCount > 0
                ? $"Includes {item.AmmoCount}x {item.AmmoPrefab}"
                : (item.IsConsumable && item.AmmoCount > 0 ? $"Grants +{item.AmmoCount} charge(s)" : $"Prefab: {item.PrefabName}");
            GUILayout.Label($"<color=#B4BDC6>{ammoDetail}</color>", _subStyle);
            GUILayout.EndVertical();

            GUILayout.FlexibleSpace();

            if (owned)
            {
                GUILayout.Button("OWNED", _ownedButtonStyle, GUILayout.Width(132f), GUILayout.Height(36f));
            }
            else if (!matchActive)
            {
                GUILayout.Button($"{item.CostGold}g", _disabledButtonStyle, GUILayout.Width(132f), GUILayout.Height(36f));
            }
            else if (canAfford)
            {
                string buyLabel = item.CostGold <= 0 ? "CLAIM FREE" : $"BUY ({item.CostGold}g)";
                if (GUILayout.Button(buyLabel, _buyButtonStyle, GUILayout.Width(132f), GUILayout.Height(36f)))
                {
                    FloodRpcBus.SendShopPurchaseRequest(item.ItemId);
                    SetFeedback($"Requested '{item.DisplayName}'...", true);
                }
            }
            else
            {
                GUILayout.Button($"NEED {item.CostGold}g", _disabledButtonStyle, GUILayout.Width(132f), GUILayout.Height(36f));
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

            _bgTex = MakeTex(new Color(0.07f, 0.09f, 0.12f, 0.95f));
            _cardTex = MakeTex(new Color(0.12f, 0.15f, 0.19f, 0.88f));
            _btnNormalTex = MakeTex(new Color(0.18f, 0.22f, 0.27f, 0.95f));
            _btnHoverTex = MakeTex(new Color(0.25f, 0.30f, 0.36f, 0.98f));
            _btnActiveTex = MakeTex(new Color(0.55f, 0.40f, 0.12f, 0.96f));
            _btnBuyTex = MakeTex(new Color(0.16f, 0.48f, 0.24f, 0.96f));
            _btnOwnedTex = MakeTex(new Color(0.14f, 0.30f, 0.34f, 0.90f));
            _btnDisabledTex = MakeTex(new Color(0.20f, 0.20f, 0.22f, 0.82f));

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

            _titleStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 18,
                fontStyle = FontStyle.Bold,
                richText = true,
                normal = { textColor = Color.white }
            };

            _goldStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 14,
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
                normal = { textColor = new Color(0.84f, 0.86f, 0.88f, 1f) }
            };

            _tabStyle = new GUIStyle(GUI.skin.button)
            {
                fontSize = 12,
                fontStyle = FontStyle.Bold,
                normal = { background = _btnNormalTex, textColor = Color.white },
                hover = { background = _btnHoverTex, textColor = Color.white }
            };

            _tabActiveStyle = new GUIStyle(_tabStyle)
            {
                normal = { background = _btnActiveTex, textColor = new Color(1f, 0.94f, 0.72f, 1f) },
                hover = { background = _btnActiveTex, textColor = Color.white }
            };

            _buyButtonStyle = new GUIStyle(GUI.skin.button)
            {
                fontSize = 12,
                fontStyle = FontStyle.Bold,
                normal = { background = _btnBuyTex, textColor = Color.white },
                hover = { background = _btnActiveTex, textColor = Color.white }
            };

            _ownedButtonStyle = new GUIStyle(GUI.skin.button)
            {
                fontSize = 12,
                fontStyle = FontStyle.Bold,
                normal = { background = _btnOwnedTex, textColor = new Color(0.68f, 0.95f, 0.82f, 1f) },
                hover = { background = _btnOwnedTex, textColor = new Color(0.68f, 0.95f, 0.82f, 1f) }
            };

            _disabledButtonStyle = new GUIStyle(GUI.skin.button)
            {
                fontSize = 12,
                fontStyle = FontStyle.Bold,
                normal = { background = _btnDisabledTex, textColor = new Color(0.60f, 0.60f, 0.62f, 1f) },
                hover = { background = _btnDisabledTex, textColor = new Color(0.60f, 0.60f, 0.62f, 1f) }
            };

            _closeButtonStyle = new GUIStyle(GUI.skin.button)
            {
                fontSize = 12,
                fontStyle = FontStyle.Bold,
                normal = { background = _btnNormalTex, textColor = Color.white },
                hover = { background = _btnHoverTex, textColor = Color.white }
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
