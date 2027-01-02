using System;
using System.Collections.Generic;
using HarmonyLib;
using Jotunn.Managers;
using UnityEngine;
using UnityEngine.Rendering;
using ValheimFlood.Arena;
using ValheimFlood.Audio;
using ValheimFlood.Config;
using ValheimFlood.Core;
using ValheimFlood.Match;
using ValheimFlood.UI;

namespace ValheimFlood.Combat
{
    /// <summary>
    /// Interactive Valheim 1.0 Hoverable marker attached to each Drakkar/Karve below-deck Powder Keg.
    /// Implements all 3 required Valheim 1.0 Hoverable methods with exact signatures.
    /// </summary>
    public sealed class PowderKegMarker : MonoBehaviour, Hoverable
    {
        public int ShipTeamId { get; set; }
        public bool IsIntact { get; set; } = true;

        public string GetHoverText()
        {
            if (!IsIntact)
            {
                return "Detonated Powder Keg";
            }

            int localTeam = FloodBuildAndShopService.LocalTeamId;
            if (localTeam > 0 && localTeam == ShipTeamId)
            {
                return "Allied Powder Keg\n<color=#FFD700>Defend from enemy boarders! (-40% Hull if detonated)</color>";
            }

            return "Enemy Powder Keg\n<color=#FF4D4D>Smash to Detonate (-40% Hull HP!)</color>";
        }

        public string GetHoverName()
        {
            return "Powder Keg";
        }

        public float GetHoverOffset() => 0.5f;
    }

    /// <summary>
    /// Lightweight component attached to projectiles launched by deck-mounted broadside Catapults
    /// so FloodDamageFirewall prevents self-hull clipping during wave pitch.
    /// </summary>
    public sealed class FloodCatapultProjectileTag : MonoBehaviour
    {
        public int SourceShipTeam;
    }

    /// <summary>
    /// Valheim 1.0 3-method Hoverable overlay for deck-mounted Broadside Catapults:
    /// displays live READY vs Auto-Reloading countdown and applies a 3.8m MaterialPropertyBlock
    /// proximity highlight on catapult renderers.
    /// </summary>
    public sealed class FloodCatapultOverlayHoverable : MonoBehaviour, Hoverable
    {
        private static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");

        public Catapult Catapult { get; set; }
        public int TeamId { get; set; }
        public float ReloadDurationSec { get; set; } = 6.0f;
        public float ReloadRemainingSec { get; set; }

        private Renderer[] _renderers;
        private MaterialPropertyBlock _mpb;
        private bool _highlighted;

        public bool IsReady =>
            Catapult != null && Catapult.m_loadedItem != null && Catapult.m_armAnimTime <= 0f;

        public string GetHoverText()
        {
            if (IsReady)
            {
                const string raw = "Broadside Catapult — <color=#7DFF8A>READY</color>\n[<color=yellow><b>$KEY_Use</b></color>] Fire (Aims ±22° with Camera)";
                return Localization.instance != null ? Localization.instance.Localize(raw) : raw.Replace("$KEY_Use", "E");
            }

            float rem = Mathf.Max(0.1f, ReloadRemainingSec > 0.05f ? ReloadRemainingSec : 1.0f);
            return $"Broadside Catapult — <color=#FFD166>Auto-Reloading ({rem:F1}s)</color>";
        }

        public string GetHoverName()
        {
            return "Broadside Catapult";
        }

        public float GetHoverOffset() => 0.65f;

        private void Awake()
        {
            _mpb = new MaterialPropertyBlock();
            if (Catapult == null)
            {
                Catapult = GetComponent<Catapult>() ?? GetComponentInParent<Catapult>();
            }
        }

        private void Update()
        {
            if (GUIManager.IsHeadless())
            {
                return;
            }

            if (Catapult == null)
            {
                Catapult = GetComponent<Catapult>() ?? GetComponentInParent<Catapult>();
            }

            if (IsReady)
            {
                ReloadRemainingSec = 0f;
            }
            else if (ReloadRemainingSec > 0f)
            {
                ReloadRemainingSec = Mathf.Max(0f, ReloadRemainingSec - Time.deltaTime);
            }

            Player local = Player.m_localPlayer;
            bool inRange = local != null &&
                           !local.IsDead() &&
                           (local.transform.position - transform.position).sqrMagnitude <=
                           FloodCustomModelBuilder.ProximityHighlightDistanceMeters * FloodCustomModelBuilder.ProximityHighlightDistanceMeters;

            if (!inRange && !_highlighted)
            {
                return;
            }

            _highlighted = inRange;
            if (_renderers == null)
            {
                _renderers = GetComponentsInChildren<Renderer>(false);
            }

            if (_renderers == null || _mpb == null)
            {
                return;
            }

            Color glow = inRange
                ? (IsReady ? new Color(0.16f, 0.24f, 0.10f, 1f) : new Color(0.24f, 0.16f, 0.05f, 1f))
                : Color.black;

            for (int i = 0; i < _renderers.Length; i++)
            {
                Renderer r = _renderers[i];
                if (r == null || r is ParticleSystemRenderer)
                {
                    continue;
                }

                r.GetPropertyBlock(_mpb);
                if (inRange)
                {
                    _mpb.SetColor(EmissionColorId, glow);
                }
                else
                {
                    _mpb.Clear();
                }

                r.SetPropertyBlock(_mpb);
            }
        }
    }

    /// <summary>
    /// Valheim 1.0 3-method Hoverable component attached to placed Flood Raft pieces:
    /// displays "{PieceTitle} ({CurrentHp}/{MaxHp} HP • +{Buoyancy} Buoyancy)" and applies
    /// a warm amber -> crimson MaterialPropertyBlock damage tint when HP &lt; 65% MaxHp
    /// plus a subtle 3.8m proximity highlight.
    /// </summary>
    public sealed class FloodRaftPieceHoverable : MonoBehaviour, Hoverable
    {
        private static readonly int ColorId = Shader.PropertyToID("_Color");
        private static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");
        private static readonly List<FloodRaftPieceHoverable> ActiveInstances = new List<FloodRaftPieceHoverable>(64);

        internal static IReadOnlyList<FloodRaftPieceHoverable> GetActiveInstances() => ActiveInstances;

        public string PieceTitle { get; set; } = "Raft Timber";
        public float MaxHp { get; set; } = 250f;
        public float BuoyancyScore { get; set; } = 2.0f;
        public int PieceId { get; set; }

        private WearNTear _wnt;
        private Renderer[] _renderers;
        private MaterialPropertyBlock _mpb;
        private float _tintTimer;
        private bool _hasActiveBlock;

        public void Configure(string title, float maxHp, float buoyancy, int pieceId = 0)
        {
            if (!string.IsNullOrWhiteSpace(title))
            {
                PieceTitle = title;
            }

            if (maxHp > 1f)
            {
                MaxHp = maxHp;
            }

            BuoyancyScore = buoyancy;
            if (pieceId > 0)
            {
                PieceId = pieceId;
            }
        }

        public float ResolveCurrentHp()
        {
            if (_wnt == null)
            {
                _wnt = GetComponent<WearNTear>();
            }

            if (_wnt != null)
            {
                float hp = _wnt.GetHealthPercentage() * Mathf.Max(1f, MaxHp);
                if (!float.IsNaN(hp) && !float.IsInfinity(hp))
                {
                    return Mathf.Clamp(hp, 0f, MaxHp);
                }
            }

            return MaxHp;
        }

        public string GetHoverText()
        {
            int cur = Mathf.RoundToInt(ResolveCurrentHp());
            int max = Mathf.Max(1, Mathf.RoundToInt(MaxHp));
            string buoyText = BuoyancyScore >= 0f
                ? $"+{BuoyancyScore:0.#}"
                : $"{BuoyancyScore:0.#}";
            return $"{PieceTitle} ({cur}/{max} HP • {buoyText} Buoyancy)";
        }

        public string GetHoverName()
        {
            return PieceTitle;
        }

        public float GetHoverOffset() => 0.45f;

        private void Awake()
        {
            _wnt = GetComponent<WearNTear>();
            _mpb = new MaterialPropertyBlock();
        }

        private void OnEnable()
        {
            if (!ActiveInstances.Contains(this))
            {
                ActiveInstances.Add(this);
            }
        }

        private void OnDisable()
        {
            ActiveInstances.Remove(this);
        }

        private void OnDestroy()
        {
            ActiveInstances.Remove(this);
        }

        private void Update()
        {
            if (GUIManager.IsHeadless() || _mpb == null)
            {
                return;
            }

            _tintTimer -= Time.deltaTime;
            if (_tintTimer > 0f)
            {
                return;
            }

            _tintTimer = 0.16f;

            float hpFrac = MaxHp > 0.01f ? Mathf.Clamp01(ResolveCurrentHp() / MaxHp) : 1f;
            bool damaged = hpFrac < 0.65f;

            Player local = Player.m_localPlayer;
            bool inProximity = local != null &&
                               !local.IsDead() &&
                               (local.transform.position - transform.position).sqrMagnitude <=
                               FloodCustomModelBuilder.ProximityHighlightDistanceMeters * FloodCustomModelBuilder.ProximityHighlightDistanceMeters;

            if (!damaged && !inProximity && !_hasActiveBlock)
            {
                return;
            }

            if (_renderers == null)
            {
                _renderers = GetComponentsInChildren<Renderer>(false);
            }

            if (_renderers == null)
            {
                return;
            }

            bool applyBlock = damaged || inProximity;
            _hasActiveBlock = applyBlock;

            Color tintColor = Color.white;
            Color emissionColor = Color.black;

            if (damaged)
            {
                // Smooth warm amber (at 65% HP) -> deep crimson (at <= 15% HP)
                float dmgSeverity = Mathf.Clamp01((0.65f - hpFrac) / 0.50f);
                tintColor = Color.Lerp(
                    new Color(1.0f, 0.78f, 0.42f, 1.0f),
                    new Color(0.95f, 0.24f, 0.18f, 1.0f),
                    dmgSeverity);
                emissionColor = Color.Lerp(
                    new Color(0.24f, 0.12f, 0.02f, 1.0f),
                    new Color(0.45f, 0.05f, 0.04f, 1.0f),
                    dmgSeverity);
            }

            if (inProximity)
            {
                emissionColor += new Color(0.14f, 0.11f, 0.04f, 1.0f);
            }

            for (int i = 0; i < _renderers.Length; i++)
            {
                Renderer r = _renderers[i];
                if (r == null || !r.enabled || r is ParticleSystemRenderer)
                {
                    continue;
                }

                r.GetPropertyBlock(_mpb);
                if (applyBlock)
                {
                    _mpb.SetColor(ColorId, tintColor);
                    _mpb.SetColor(EmissionColorId, emissionColor);
                }
                else
                {
                    _mpb.Clear();
                }

                r.SetPropertyBlock(_mpb);
            }
        }
    }

    /// <summary>
    /// Server-authoritative &amp; client-synced Drakkar Ship Wars engine:
    /// - Spawns Red Ravens (team 1) and Blue Wolves (team 2) Ashlands Drakkar or Karve ships.
    /// - Syncs ocean center &amp; team deck spawn coordinates across remote/dedicated clients.
    /// - Anchors mounted broadside Catapults, below-deck Powder Kegs, and Yardarm GrapplingPoints
    ///   inside Ship.CustomFixedUpdate(float) on BOTH server and clients.
    /// - Enforces the 260m inward arena drift boundary &amp; AI helmsman steering on the Ship ZDO owner.
    /// - Tags catapult projectiles with FloodCatapultProjectileTag for self-hull immunity.
    /// - Drives Track 4 Maelstrom Whirlpool physics/VortexParticles and SpearChitin ship-to-ship winching.
    /// </summary>
    [HarmonyPatch]
    public static class DrakkarShipEngine
    {
        private const int RedTeamId = 1;
        private const int BlueTeamId = 2;
        private const int MaxTeams = 4;
        private const float FleetHalfSeparationMeters = 65f;
        private const float OceanSeaLevelY = 30f;
        private const float ArenaMaxDriftRadiusMeters = 260f;
        private const float CapsizedWaterY = 18f;
        private const float ClientMountScanIntervalSec = 1.5f;
        private const float AiControlStaleTimeoutSec = 2.0f;
        private const float MaelstromBroadcastIntervalSec = 0.25f;
        private const float MaelstromSplashIntervalSec = 0.85f;
        private const float WinchMinSeparationMeters = 9.0f;
        private const float HarpoonWinchCooldownSec = 3.0f;
        private const float CatapultRecoilDurationSec = 0.55f;
        private const float CatapultRecoilDistanceMeters = 0.55f;
        private const float CatapultMuzzleHopDegrees = 4.0f;
        private static readonly int WetStatusHash = "Wet".GetStableHashCode();
        public const string GunwaleShieldsObjectName = "ValheimFlood_GunwaleShields";
        public const string DrakkarDeckTorchForeObjectName = "ValheimFlood_DrakkarDeckTorch_Fore";
        public const string DrakkarDeckTorchAftObjectName = "ValheimFlood_DrakkarDeckTorch_Aft";

        private static readonly Vector3 DrakkarDeckTorchForeLocalOffset = new Vector3(-2.25f, 2.42f, 2.85f);
        private static readonly Vector3 DrakkarDeckTorchAftLocalOffset = new Vector3(2.25f, 2.42f, -1.65f);
        private const float DrakkarTorchPointLightRange = 9.5f;
        private const float DrakkarTorchPointLightIntensity = 1.9f;

        private static readonly Vector3 YardarmLocalOffset = new Vector3(0f, 6.8f, 0f);
        private static readonly string[] CatapultMuzzleVfxCandidates =
        {
            "fx_firestaff_launch",
            "vfx_smoke",
            "vfx_HitSparks"
        };

        public static ShipZoneState RedShipState { get; private set; }
        public static ShipZoneState BlueShipState { get; private set; }
        public static bool IsDrakkarMatchActive { get; private set; }
        public static bool IsCoastalSailingActive { get; private set; }
        public static bool IsSingleFlagshipMode { get; private set; }
        public static bool IsMaelstromActive { get; private set; }
        public static bool IsWinchActive => _winchActive;
        public static float ActiveMaelstromRadius => _activeMaelstromRadius;

        /// <summary>
        /// Optional server callbacks wired by FloodStateMachine / FloodRpcBus for network sync &amp; VFX.
        /// </summary>
        public static Action<ShipZoneState> OnShipZoneStateChangedServer;
        public static Action<int, string, Vector3> OnPowderKegDetonatedServer;
        public static Action<int, string> OnShipSunkServer;

        private sealed class MountedCatapult
        {
            public int TeamId;
            public Ship ParentShip;
            public Catapult Catapult;
            public ZNetView NetView;
            public Rigidbody Body;
            public ZSyncTransform SyncTransform;
            public Vector3 LocalPosition;
            public Quaternion LocalRotation;
            public float ReloadTimer;
            public float RecoilTimer;
            public float PlayerTraverseYawDeg;
            public FloodCatapultOverlayHoverable OverlayHover;
            public bool CollisionIgnored;
        }

        private sealed class MountedPowderKeg
        {
            public int TeamId;
            public Ship ParentShip;
            public GameObject RootObject;
            public ZNetView NetView;
            public ZSyncTransform SyncTransform;
            public PowderKegMarker Marker;
            public Vector3 LocalPosition;
            public Quaternion LocalRotation;
            public bool CollisionIgnored;
        }

        private sealed class MountedDeckPiece
        {
            public int TeamId;
            public string MountId;
            public int SlotIndex;
            public Ship ParentShip;
            public GameObject RootObject;
            public ZNetView NetView;
            public Rigidbody Body;
            public ZSyncTransform SyncTransform;
            public Vector3 LocalPosition;
            public Quaternion LocalRotation;
            public bool CollisionIgnored;
        }

        private sealed class AnchoredCustomRaftPiece
        {
            public int TeamId;
            public int PieceId;
            public ZDOID ZdoId;
            public Ship ParentShip;
            public GameObject RootObject;
            public ZNetView NetView;
            public Rigidbody Body;
            public ZSyncTransform SyncTransform;
            public Vector3 LocalPosition;
            public Quaternion LocalRotation;
            public RaftStructuralGraph Graph;
            public bool CollisionIgnored;
            public Renderer[] CachedRenderers;
        }

        private sealed class ClientCachedMount
        {
            public int TeamId;
            public ZNetView NetView;
            public Catapult Catapult;
            public Rigidbody Body;
            public ZSyncTransform SyncTransform;
            public Vector3 LocalPosition;
            public Quaternion LocalRotation;
            public bool IsPowderKeg;
            public bool SyncedPoseOnly;
            public bool CollisionIgnored;
            public float RecoilTimer;
            public float PlayerTraverseYawDeg;
            public FloodCatapultOverlayHoverable OverlayHover;
        }

        private struct AiControlState
        {
            public bool Active;
            public float SteerInput;
            public int SailStage;
            public float LastUpdatedTime;
        }

        private static readonly List<MountedCatapult> MountedCatapults = new List<MountedCatapult>(12);
        private static readonly List<MountedPowderKeg> MountedPowderKegs = new List<MountedPowderKeg>(4);
        private static readonly List<MountedDeckPiece> MountedDeckPieces = new List<MountedDeckPiece>(24);
        private static readonly List<AnchoredCustomRaftPiece> AnchoredCustomRaftPieces = new List<AnchoredCustomRaftPiece>(128);
        private static readonly List<ClientCachedMount> ClientCachedMounts = new List<ClientCachedMount>(16);
        private static readonly HashSet<int> SuppressedWardShieldIds = new HashSet<int>();
        private static readonly HashSet<int> _superstructureInitializedShipIds = new HashSet<int>();

        private static readonly Ship[] TeamShips = new Ship[MaxTeams + 1];
        private static readonly ShipZoneState[] TeamShipStates = new ShipZoneState[MaxTeams + 1];
        private static readonly AiControlState[] TeamAiControls = new AiControlState[MaxTeams + 1];
        private static readonly FloodShipClass[] TeamShipClasses = new FloodShipClass[MaxTeams + 1];
        private static readonly bool[] TeamHasShipwrightHull = new bool[MaxTeams + 1];
        private static readonly bool[] TeamHasBarrelRaft = new bool[MaxTeams + 1];

        private static Ship _redShip;
        private static Ship _blueShip;
        private static GameObject _redYardarmAnchor;
        private static GameObject _blueYardarmAnchor;
        private static GrapplingPoint _redYardarmGrapplePoint;
        private static GrapplingPoint _blueYardarmGrapplePoint;
        private static Vector3 _oceanCenter;
        private static Vector3 _syncedRedDeckSpawn;
        private static Vector3 _syncedBlueDeckSpawn;
        private static bool _hasSyncedClientArena;
        private static FloodShipClass _activeShipClass = FloodShipClass.Drakkar;

        // Track 4: Harpoon Ship-to-Ship Winch state
        private static bool _winchActive;
        private static int _winchTeamA;
        private static int _winchTeamB;
        private static float _winchRemainingSec;
        private static float _winchCooldownRemainingSec;
        private static float _activeWinchForce = 18500f;
        private static Vector3 _winchHitWorldPos;
        private static GameObject _winchLineObject;
        private static LineRenderer _winchLineRenderer;
        private static Material _winchLineMaterial;

        // Track 4: Maelstrom Whirlpool state & client zero-ZDO VFX
        private static float _activeMaelstromRadius = 55f;
        private static float _maelstromSyncAccum;
        private static float _maelstromSplashAccum;
        private static int _maelstromSplashIndex;
        private static GameObject _maelstromVortexRoot;
        private static VortexParticles _maelstromVortexComponent;
        private static Material _maelstromParticleMaterial;

        // Drakkar flagship zero-ZDO deck cresset braziers/torches shared assets
        private static readonly List<GameObject> ActiveDrakkarDeckTorches = new List<GameObject>(4);
        private static Mesh _drakkarTorchStandMesh;
        private static Material _drakkarTorchBronzeMaterial;
        private static Mesh _drakkarTorchEmberCapMesh;
        private static Material _drakkarTorchEmberCapMaterial;
        private static Texture2D _drakkarTorchParticleTexture;
        private static Material _drakkarTorchParticleMaterial;

        // Client mount discovery & per-frame guard
        private static float _nextClientMountScanTime;
        private static int _lastClientVisualFrame = -1;

        private static bool IsValidTeam(int teamId)
        {
            return teamId >= 1 && teamId <= MaxTeams;
        }

        private static void SetShipForTeam(int teamId, Ship ship)
        {
            if (!IsValidTeam(teamId))
            {
                return;
            }

            TeamShips[teamId] = ship;
            if (teamId == RedTeamId)
            {
                _redShip = ship;
            }
            else if (teamId == BlueTeamId)
            {
                _blueShip = ship;
            }
        }

        private static void SetStateForTeam(int teamId, ShipZoneState state)
        {
            if (!IsValidTeam(teamId))
            {
                return;
            }

            TeamShipStates[teamId] = state;
            if (teamId == RedTeamId)
            {
                RedShipState = state;
            }
            else if (teamId == BlueTeamId)
            {
                BlueShipState = state;
            }
        }

        public static ShipZoneState GetTeamShipState(int teamId)
        {
            return IsValidTeam(teamId) ? TeamShipStates[teamId] : null;
        }

        public static bool HasTeamShipwrightHull(int teamId)
        {
            return IsValidTeam(teamId) && TeamHasShipwrightHull[teamId];
        }

        public static bool TryGetTeamShipwrightHullDisplayName(int teamId, out string hullName)
        {
            hullName = string.Empty;
            if (!IsValidTeam(teamId))
            {
                return false;
            }

            ShipZoneState state = TeamShipStates[teamId];
            if (state != null && state.IsSunk)
            {
                return false;
            }

            if (TeamHasShipwrightHull[teamId])
            {
                return FloodShipwrightMath.TryGetShipwrightHullDisplayName(TeamShipClasses[teamId], out hullName);
            }

            if (state != null && state.ShipClass != FloodShipClass.Raft)
            {
                return FloodShipwrightMath.TryGetShipwrightHullDisplayName(state.ShipClass, out hullName);
            }

            return false;
        }

        private static FloodShipClass ResolveShipClassFromInstance(Ship ship, int teamId)
        {
            if (ship != null && !string.IsNullOrEmpty(ship.name))
            {
                if (ship.name.StartsWith("Raft", StringComparison.OrdinalIgnoreCase))
                {
                    return FloodShipClass.Raft;
                }

                if (ship.name.StartsWith("Karve", StringComparison.OrdinalIgnoreCase))
                {
                    return FloodShipClass.Karve;
                }

                if (ship.name.StartsWith("VikingShip_Ashlands", StringComparison.OrdinalIgnoreCase))
                {
                    return FloodShipClass.Drakkar;
                }

                if (ship.name.StartsWith("VikingShip", StringComparison.OrdinalIgnoreCase))
                {
                    return FloodShipClass.Longship;
                }
            }

            return GetTeamShipClass(teamId);
        }

        private static bool IsCustomSailingRaft(Ship ship, int teamId)
        {
            if (ship == null || !IsValidTeam(teamId))
            {
                return false;
            }

            return ResolveShipClassFromInstance(ship, teamId) == FloodShipClass.Raft;
        }

        private static void EnsureCustomRaftBargeVisuals(Ship ship, int teamId = 0)
        {
            if (GUIManager.IsHeadless() || ship == null)
            {
                return;
            }

            FloodCustomModelBuilder.HideVanillaRaftChassisRenderers(ship);

            bool hasBarrelRaft = IsValidTeam(teamId) && TeamHasBarrelRaft[teamId];
            if (hasBarrelRaft)
            {
                Transform existingBarge = ship.transform.Find(FloodCustomModelBuilder.VikingBargeHullObjectName);
                if (existingBarge != null)
                {
                    UnityEngine.Object.Destroy(existingBarge.gameObject);
                }

                FloodCustomModelBuilder.EnsureVikingSquareSailMountedOnShip(ship);
                return;
            }

            FloodCustomModelBuilder.EnsureVikingBargeHullMountedOnShip(ship);
            FloodCustomModelBuilder.EnsureVikingSquareSailMountedOnShip(ship);
        }

        private static bool IsStarterRawWoodPlankPiece(GameObject pieceGo)
        {
            if (pieceGo == null || string.IsNullOrEmpty(pieceGo.name))
            {
                return false;
            }

            if (IsBarrelPontoonPiece(pieceGo))
            {
                return false;
            }

            string clean = FloodCatalog.CleanPrefabName(pieceGo.name);
            if (string.IsNullOrEmpty(clean))
            {
                return false;
            }

            return clean.StartsWith("wood_", StringComparison.OrdinalIgnoreCase) ||
                   clean.StartsWith("piece_", StringComparison.OrdinalIgnoreCase) ||
                   clean.StartsWith("darkwood_", StringComparison.OrdinalIgnoreCase) ||
                   clean.StartsWith("stone_", StringComparison.OrdinalIgnoreCase) ||
                   clean.StartsWith("blackmarble_", StringComparison.OrdinalIgnoreCase) ||
                   clean.StartsWith("raft", StringComparison.OrdinalIgnoreCase) ||
                   clean.IndexOf("floor", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   clean.IndexOf("beam", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   clean.IndexOf("wall", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   clean.IndexOf("pole", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   clean.IndexOf("stair", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsInsideFloodVisualHierarchy(Transform target, Transform stopRoot)
        {
            Transform current = target;
            while (current != null && current != stopRoot)
            {
                if (!string.IsNullOrEmpty(current.name) &&
                    current.name.StartsWith("ValheimFlood_", StringComparison.Ordinal))
                {
                    return true;
                }

                current = current.parent;
            }

            return false;
        }

        private static bool IsBarrelPontoonPiece(GameObject pieceGo)
        {
            if (pieceGo == null)
            {
                return false;
            }

            if (pieceGo.GetComponent<Fermenter>() != null)
            {
                return true;
            }

            string clean = FloodCatalog.CleanPrefabName(pieceGo.name);
            return string.Equals(clean, "fermenter", StringComparison.OrdinalIgnoreCase);
        }

        private static void ApplyAnchoredCustomRaftPieceVisuals(Ship ship, int teamId, GameObject pieceGo)
        {
            if (GUIManager.IsHeadless() || ship == null || pieceGo == null)
            {
                return;
            }

            AttachRaftPieceHoverable(pieceGo, pieceId: 0);

            if (IsBarrelPontoonPiece(pieceGo))
            {
                bool toggledBarrelRaft = false;
                if (IsValidTeam(teamId) && !TeamHasBarrelRaft[teamId])
                {
                    TeamHasBarrelRaft[teamId] = true;
                    toggledBarrelRaft = true;
                }

                FloodCustomModelBuilder.EnsureBarrelPontoonVisualOnPiece(pieceGo);
                if (toggledBarrelRaft || !_superstructureInitializedShipIds.Contains(ship.GetInstanceID()))
                {
                    InvalidateShipSuperstructureCache(ship);
                    EnsureCustomRaftBargeVisuals(ship, teamId);
                    _superstructureInitializedShipIds.Add(ship.GetInstanceID());
                }

                return;
            }

            string cleanName = FloodCatalog.CleanPrefabName(pieceGo.name);
            if (string.Equals(cleanName, "piece_shieldgenerator", StringComparison.OrdinalIgnoreCase))
            {
                FloodCustomModelBuilder.EnsureRunicWardVisualOnPiece(pieceGo);
                return;
            }

            // Keep all player-built wood_*/darkwood_*/piece_* walls, stairs, railings, chests, bunkers,
            // and turrets 100% visible! Only hide overlapping flat starter deck planks (localY <= 0.48f
            // floor prefabs like wood_floor) when flood_viking_barge_hull is mounted.
            bool hasBargeHull = ship.transform.Find(FloodCustomModelBuilder.VikingBargeHullObjectName) != null;
            float localY = ship.transform.InverseTransformPoint(pieceGo.transform.position).y;
            if (hasBargeHull && FloodShipwrightMath.ShouldHideOverlappingStarterDeckPlank(cleanName, localY))
            {
                Transform pieceRoot = pieceGo.transform;
                Renderer[] renderers = pieceGo.GetComponentsInChildren<Renderer>(true);
                if (renderers != null)
                {
                    for (int i = 0; i < renderers.Length; i++)
                    {
                        Renderer r = renderers[i];
                        if (r != null && r.enabled && !IsInsideFloodVisualHierarchy(r.transform, pieceRoot))
                        {
                            r.enabled = false;
                        }
                    }
                }

                ParticleSystem[] particles = pieceGo.GetComponentsInChildren<ParticleSystem>(true);
                if (particles != null)
                {
                    for (int i = 0; i < particles.Length; i++)
                    {
                        ParticleSystem ps = particles[i];
                        if (ps != null && !IsInsideFloodVisualHierarchy(ps.transform, pieceRoot))
                        {
                            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                        }
                    }
                }
            }
        }

        internal static FloodRaftPieceHoverable AttachRaftPieceHoverable(GameObject pieceGo, int pieceId)
        {
            if (GUIManager.IsHeadless() || pieceGo == null)
            {
                return null;
            }

            string clean = FloodCatalog.CleanPrefabName(pieceGo.name);
            FloodCatalog.TryGetRaftPiece(clean, out RaftPieceSpec spec);
            string title = spec != null && !string.IsNullOrWhiteSpace(spec.DisplayName)
                ? spec.DisplayName
                : (!string.IsNullOrWhiteSpace(clean) ? clean : "Raft Piece");
            float maxHp = spec != null && spec.MaxHp > 0f ? spec.MaxHp : 250f;
            float buoyancy = spec != null ? spec.BuoyancyScore : 1.0f;

            FloodRaftPieceHoverable hover = pieceGo.GetComponent<FloodRaftPieceHoverable>();
            if (hover == null)
            {
                hover = pieceGo.AddComponent<FloodRaftPieceHoverable>();
            }

            hover.Configure(title, maxHp, buoyancy, pieceId);
            return hover;
        }

        internal static void InvalidateShipSuperstructureCache(Ship ship)
        {
            if (ship != null)
            {
                _superstructureInitializedShipIds.Remove(ship.GetInstanceID());
            }
        }

        internal static void DisposeSharedAssets()
        {
            DestroyWinchLineVisual();
            DestroyMaelstromVortexVisual();
            DestroyAllDrakkarDeckTorches();
            _superstructureInitializedShipIds.Clear();

            if (_maelstromParticleMaterial != null)
            {
                UnityEngine.Object.Destroy(_maelstromParticleMaterial);
                _maelstromParticleMaterial = null;
            }

            if (_winchLineMaterial != null)
            {
                UnityEngine.Object.Destroy(_winchLineMaterial);
                _winchLineMaterial = null;
            }

            if (_drakkarTorchStandMesh != null)
            {
                UnityEngine.Object.Destroy(_drakkarTorchStandMesh);
                _drakkarTorchStandMesh = null;
            }

            if (_drakkarTorchBronzeMaterial != null)
            {
                UnityEngine.Object.Destroy(_drakkarTorchBronzeMaterial);
                _drakkarTorchBronzeMaterial = null;
            }

            if (_drakkarTorchEmberCapMesh != null)
            {
                UnityEngine.Object.Destroy(_drakkarTorchEmberCapMesh);
                _drakkarTorchEmberCapMesh = null;
            }

            if (_drakkarTorchEmberCapMaterial != null)
            {
                UnityEngine.Object.Destroy(_drakkarTorchEmberCapMaterial);
                _drakkarTorchEmberCapMaterial = null;
            }

            if (_drakkarTorchParticleMaterial != null)
            {
                UnityEngine.Object.Destroy(_drakkarTorchParticleMaterial);
                _drakkarTorchParticleMaterial = null;
            }

            if (_drakkarTorchParticleTexture != null)
            {
                UnityEngine.Object.Destroy(_drakkarTorchParticleTexture);
                _drakkarTorchParticleTexture = null;
            }
        }

        /// <summary>
        /// Returns true when the local Viking is safely standing on a seaworthy ship deck,
        /// steering/attached to a ship helm, or inside a ship volume (and not swimming).
        /// Prevents false-positive freezing-water vignette borders &amp; banners aboard seaworthy ships.
        /// </summary>
        public static bool IsPlayerAboardSeaworthyShip(Player player)
        {
            if (player == null)
            {
                return false;
            }

            if (player.GetStandingOnShip() != null ||
                player.GetControlledShip() != null ||
                player.IsAttachedToShip() ||
                player.InNumShipVolumes > 0)
            {
                return true;
            }

            if ((IsCoastalSailingActive || IsDrakkarMatchActive) && !player.IsSwimming())
            {
                Vector3 playerPos = player.transform.position;
                for (int t = 1; t <= MaxTeams; t++)
                {
                    Ship ship = TeamShips[t];
                    ShipZoneState state = TeamShipStates[t];
                    if (ship == null || (state != null && state.IsSunk))
                    {
                        continue;
                    }

                    Vector3 local = ship.transform.InverseTransformPoint(playerPos);
                    if (local.y >= -0.35f && local.y <= 5.5f &&
                        Mathf.Abs(local.x) <= 4.2f &&
                        Mathf.Abs(local.z) <= 9.5f)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>
        /// Returns true when the given Viking is cleanly aboard a seaworthy Drakkar/Warship deck
        /// (and NOT swimming) during a RagnarokArmada or DrakkarWars Lobby / Wave 1 start window,
        /// preventing transient waterline boot dips from triggering spurious "You are wet" HUD spam.
        /// </summary>
        public static bool ShouldKeepDryDrakkarDeck(Player player)
        {
            if (player == null || player.IsDead() || player.IsSwimming())
            {
                return false;
            }

            if (!FloodStateMachine.IsMatchActive && !IsDrakkarMatchActive)
            {
                return false;
            }

            FloodGameMode mode = FloodStateMachine.IsMatchActive
                ? FloodStateMachine.CurrentMode
                : FloodDamageFirewall.ActiveMode;
            if (mode != FloodGameMode.RagnarokArmada && mode != FloodGameMode.DrakkarWars)
            {
                return false;
            }

            FloodPhase phase = FloodStateMachine.CurrentPhase;
            bool isDryDeckWindow =
                phase == FloodPhase.Lobby ||
                (mode == FloodGameMode.RagnarokArmada &&
                 phase == FloodPhase.Fight &&
                 FloodHudOverlay.ArmadaWaveNumber <= 1);
            if (!isDryDeckWindow)
            {
                return false;
            }

            return IsPlayerAboardSeaworthyShip(player);
        }

        /// <summary>
        /// Quietly removes <c>SE_Wet</c> when the local player is cleanly aboard a seaworthy
        /// Drakkar flagship deck (not swimming) during Lobby / Wave 1 start.
        /// </summary>
        public static bool TryClearSpuriousDeckWetStatus(Player player)
        {
            if (!ShouldKeepDryDrakkarDeck(player))
            {
                return false;
            }

            SEMan seman = player.GetSEMan();
            if (seman == null || !seman.HaveStatusEffect(WetStatusHash))
            {
                return false;
            }

            seman.RemoveStatusEffect(WetStatusHash, quiet: true);
            return true;
        }

        private static void EnsureShipVisualSuperstructure(Ship ship, int teamId)
        {
            if (GUIManager.IsHeadless() || ship == null)
            {
                return;
            }

            int shipId = ship.GetInstanceID();
            if (_superstructureInitializedShipIds.Contains(shipId))
            {
                return;
            }

            FloodShipClass shipClass = ResolveShipClassFromInstance(ship, teamId);
            if (shipClass == FloodShipClass.Raft)
            {
                EnsureCustomRaftBargeVisuals(ship, teamId);
            }
            else if (shipClass == FloodShipClass.Karve || shipClass == FloodShipClass.Longship)
            {
                EnsureGunwaleShieldsMountedOnShip(ship, shipClass);
            }
            else if (shipClass == FloodShipClass.Drakkar)
            {
                EnsureDrakkarDeckTorchesMountedOnShip(ship);
            }

            _superstructureInitializedShipIds.Add(shipId);
        }

        private static void HideVanillaTurretVisualsForBallista(GameObject turretRoot)
        {
            if (GUIManager.IsHeadless() || turretRoot == null)
            {
                return;
            }

            Renderer[] renderers = turretRoot.GetComponentsInChildren<Renderer>(true);
            if (renderers != null)
            {
                for (int i = 0; i < renderers.Length; i++)
                {
                    Renderer r = renderers[i];
                    if (r != null && r.gameObject != null &&
                        !r.gameObject.name.StartsWith("ValheimFlood_", StringComparison.Ordinal))
                    {
                        r.enabled = false;
                    }
                }
            }

            Switch[] switches = turretRoot.GetComponentsInChildren<Switch>(true);
            if (switches != null)
            {
                for (int i = 0; i < switches.Length; i++)
                {
                    if (switches[i] != null)
                    {
                        switches[i].enabled = false;
                    }
                }
            }
        }

        private static bool IsSuppressedFloodWardShield(ShieldGenerator shield)
        {
            if (shield == null)
            {
                return false;
            }

            if (SuppressedWardShieldIds.Contains(shield.GetInstanceID()))
            {
                return true;
            }

            if ((IsCoastalSailingActive || IsDrakkarMatchActive) &&
                shield.m_nview != null &&
                shield.m_nview.IsValid())
            {
                ZDO zdo = shield.m_nview.GetZDO();
                if (zdo != null &&
                    (zdo.GetInt(FloodZdoKeys.ShipTeam, 0) != 0 || zdo.GetBool(FloodZdoKeys.RoundPiece, false)))
                {
                    SuppressedWardShieldIds.Add(shield.GetInstanceID());
                    return true;
                }
            }

            return false;
        }

        private static void SuppressVanillaShieldGeneratorComponents(ShieldGenerator sg)
        {
            if (sg == null)
            {
                return;
            }

            SuppressedWardShieldIds.Add(sg.GetInstanceID());

            if (ShieldGenerator.m_shieldDomeEffect != null)
            {
                ShieldGenerator.m_shieldDomeEffect.RemoveShield(sg);
            }

            if (sg.m_shieldDome != null && sg.m_shieldDome.activeSelf)
            {
                sg.m_shieldDome.SetActive(false);
            }

            if (sg.m_enabledObject != null && sg.m_enabledObject.activeSelf)
            {
                sg.m_enabledObject.SetActive(false);
            }

            if (sg.m_disabledObject != null && sg.m_disabledObject.activeSelf)
            {
                sg.m_disabledObject.SetActive(false);
            }

            if (sg.m_attackObject != null && sg.m_attackObject.activeSelf)
            {
                sg.m_attackObject.SetActive(false);
            }

            if (sg.m_energyParticles != null)
            {
                for (int i = 0; i < sg.m_energyParticles.Length; i++)
                {
                    if (sg.m_energyParticles[i] != null)
                    {
                        sg.m_energyParticles[i].Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                    }
                }
            }

            if (sg.m_energyParticlesFlare != null)
            {
                sg.m_energyParticlesFlare.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            }

            if (sg.m_coloredLights != null)
            {
                for (int i = 0; i < sg.m_coloredLights.Length; i++)
                {
                    if (sg.m_coloredLights[i] != null)
                    {
                        sg.m_coloredLights[i].enabled = false;
                    }
                }
            }

            if (sg.m_meshRenderers != null)
            {
                for (int i = 0; i < sg.m_meshRenderers.Length; i++)
                {
                    if (sg.m_meshRenderers[i] != null)
                    {
                        sg.m_meshRenderers[i].enabled = false;
                    }
                }
            }
        }

        /// <summary>
        /// Banishes the 4m Ashlands bone-tendril <c>piece_shieldgenerator</c> tower visuals, its
        /// <c>m_shieldDome</c> / <c>ShieldDomeImageEffect</c> neon-cyan water-intersection ribbon,
        /// and its <c>"[E] Add bones"</c> switch prompt while preserving the underlying
        /// <see cref="ShieldGenerator"/> gameplay projectile barrier component intact.
        /// </summary>
        internal static void HideVanillaShieldGeneratorVisualsForWard(GameObject wardRoot)
        {
            if (GUIManager.IsHeadless() || wardRoot == null)
            {
                return;
            }

            Transform rootTr = wardRoot.transform;

            ShieldGenerator[] generators = wardRoot.GetComponentsInChildren<ShieldGenerator>(true);
            if (generators != null)
            {
                for (int i = 0; i < generators.Length; i++)
                {
                    SuppressVanillaShieldGeneratorComponents(generators[i]);
                }
            }

            // Explicitly deactivate any ShieldDome* child objects so their ground/water intersection rim never renders.
            Transform[] allChildren = wardRoot.GetComponentsInChildren<Transform>(true);
            if (allChildren != null)
            {
                for (int i = 0; i < allChildren.Length; i++)
                {
                    Transform child = allChildren[i];
                    if (child == null || child == rootTr || IsInsideFloodVisualHierarchy(child, rootTr))
                    {
                        continue;
                    }

                    if (!string.IsNullOrEmpty(child.name) &&
                        child.name.IndexOf("ShieldDome", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        child.gameObject.SetActive(false);
                    }
                }
            }

            // Disable EVERY Renderer subtype (MeshRenderer, SkinnedMeshRenderer, LineRenderer, TrailRenderer, ParticleSystemRenderer).
            Renderer[] renderers = wardRoot.GetComponentsInChildren<Renderer>(true);
            if (renderers != null)
            {
                for (int i = 0; i < renderers.Length; i++)
                {
                    Renderer r = renderers[i];
                    if (r != null && !IsInsideFloodVisualHierarchy(r.transform, rootTr))
                    {
                        r.enabled = false;
                    }
                }
            }

            ParticleSystem[] particles = wardRoot.GetComponentsInChildren<ParticleSystem>(true);
            if (particles != null)
            {
                for (int i = 0; i < particles.Length; i++)
                {
                    ParticleSystem ps = particles[i];
                    if (ps != null && !IsInsideFloodVisualHierarchy(ps.transform, rootTr))
                    {
                        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                    }
                }
            }

            Light[] lights = wardRoot.GetComponentsInChildren<Light>(true);
            if (lights != null)
            {
                for (int i = 0; i < lights.Length; i++)
                {
                    Light l = lights[i];
                    if (l != null && !IsInsideFloodVisualHierarchy(l.transform, rootTr))
                    {
                        l.enabled = false;
                    }
                }
            }

            // Disable "[E] Add bones" Switch prompts and their hover colliders without touching ShieldGenerator gameplay.
            Switch[] switches = wardRoot.GetComponentsInChildren<Switch>(true);
            if (switches != null)
            {
                for (int i = 0; i < switches.Length; i++)
                {
                    Switch sw = switches[i];
                    if (sw == null)
                    {
                        continue;
                    }

                    sw.enabled = false;
                    Collider[] switchCols = sw.GetComponents<Collider>();
                    if (switchCols != null)
                    {
                        for (int c = 0; c < switchCols.Length; c++)
                        {
                            if (switchCols[c] != null)
                            {
                                switchCols[c].enabled = false;
                            }
                        }
                    }
                }
            }
        }

        private static readonly float[] LongshipGunwaleShieldZ = { -4.2f, -2.5f, -0.8f, 0.9f, 2.6f, 4.2f };
        private static readonly float[] LongshipGunwaleShieldXMag = { 1.88f, 2.26f, 2.44f, 2.44f, 2.24f, 1.88f };
        private static readonly float[] LongshipGunwaleShieldYawDeg = { 14f, 7f, 2f, -2f, -7f, -14f };

        private static void EnsureGunwaleShieldsMountedOnShip(Ship ship, FloodShipClass shipClass)
        {
            if (GUIManager.IsHeadless() || ship == null)
            {
                return;
            }

            if (shipClass != FloodShipClass.Karve && shipClass != FloodShipClass.Longship)
            {
                return;
            }

            if (ship.transform.Find(GunwaleShieldsObjectName) != null)
            {
                return;
            }

            ExteriorGunwaleShieldPlacement[] placements = FloodShipwrightMath.GetExteriorGunwaleShieldPlacements(shipClass);
            if (placements == null || placements.Length == 0)
            {
                return;
            }

            var container = new GameObject(GunwaleShieldsObjectName)
            {
                hideFlags = HideFlags.HideAndDontSave
            };
            container.transform.SetParent(ship.transform, false);
            container.transform.localPosition = Vector3.zero;
            container.transform.localRotation = Quaternion.identity;
            container.transform.localScale = Vector3.one;

            // Round 5: +15% larger War Longship shields (0.92 * 1.15 = 1.058), seated -0.08m lower (0.32 -> 0.24)
            // flush against the outer strakes across 6 evenly spaced Z stations tracing the bow/stern hull taper.
            const float LongshipExteriorOffsetY = 0.24f;
            float shieldScale = shipClass == FloodShipClass.Longship ? (0.92f * 1.15f) : 0.85f;
            int perSide = placements.Length / 2;

            for (int i = 0; i < placements.Length; i++)
            {
                ExteriorGunwaleShieldPlacement p = placements[i];

                float localX = p.LocalX;
                float localY = p.LocalY;
                float localZ = p.LocalZ;
                float hullTaperYawDeg = 0f;
                if (shipClass == FloodShipClass.Longship)
                {
                    int slot = perSide > 0 ? (i % perSide) : 0;
                    if (slot < LongshipGunwaleShieldZ.Length)
                    {
                        localZ = LongshipGunwaleShieldZ[slot];
                        localX = (p.IsStarboard ? 1f : -1f) * LongshipGunwaleShieldXMag[slot];
                        hullTaperYawDeg = p.IsStarboard
                            ? LongshipGunwaleShieldYawDeg[slot]
                            : -LongshipGunwaleShieldYawDeg[slot];
                    }

                    localY += LongshipExteriorOffsetY;
                }

                // flood_painted_gunwale_shield faces strictly +X outward / +Y up.
                // Compose hull-taper yaw and subtle per-shield local-X roll (0/90/180/270 deg) so painted Norse pinwheel heraldry alternates.
                Quaternion baseFacing = p.IsStarboard
                    ? Quaternion.Euler(0f, hullTaperYawDeg, -8f)
                    : Quaternion.Euler(0f, 180f + hullTaperYawDeg, 8f);
                Quaternion shieldRot = baseFacing * Quaternion.Euler(p.RollDeg, 0f, 0f);

                GameObject shieldGo = FloodCustomModelBuilder.CreatePaintedGunwaleShieldInstance(
                    container.transform,
                    new Vector3(localX, localY, localZ),
                    shieldRot,
                    $"GunwaleShield_{(p.IsStarboard ? "S" : "P")}_{i + 1}");

                if (shieldGo != null)
                {
                    shieldGo.transform.localScale = Vector3.one * shieldScale;
                }
            }
        }

        private sealed class DrakkarDeckTorchFlickerBehaviour : MonoBehaviour
        {
            private Light _pointLight;
            private float _baseIntensity = DrakkarTorchPointLightIntensity;
            private float _baseRange = DrakkarTorchPointLightRange;
            private float _phaseOffset;

            public void Initialize(Light pointLight, float baseIntensity, float baseRange, float phaseOffset)
            {
                _pointLight = pointLight;
                _baseIntensity = baseIntensity;
                _baseRange = baseRange;
                _phaseOffset = phaseOffset;
            }

            private void LateUpdate()
            {
                if (GUIManager.IsHeadless() || _pointLight == null)
                {
                    return;
                }

                float t = Time.unscaledTime;
                float waveA = Mathf.Sin((t * 7.3f) + _phaseOffset);
                float waveB = Mathf.Sin((t * 15.1f) + (_phaseOffset * 1.7f));
                float flicker = 0.89f + (0.11f * ((0.62f * waveA) + (0.38f * waveB)));
                _pointLight.intensity = _baseIntensity * flicker;
                _pointLight.range = _baseRange * (0.965f + (0.035f * Mathf.Sin((t * 4.8f) + _phaseOffset)));
            }
        }

        private static void EnsureDrakkarDeckTorchesMountedOnShip(Ship ship)
        {
            if (GUIManager.IsHeadless() || ship == null)
            {
                return;
            }

            EnsureSingleDrakkarDeckTorch(ship.transform, DrakkarDeckTorchForeObjectName, DrakkarDeckTorchForeLocalOffset, 0.0f);
            EnsureSingleDrakkarDeckTorch(ship.transform, DrakkarDeckTorchAftObjectName, DrakkarDeckTorchAftLocalOffset, 2.35f);
        }

        private static void EnsureSingleDrakkarDeckTorch(
            Transform shipTransform,
            string torchName,
            Vector3 localOffset,
            float flickerPhase)
        {
            if (shipTransform == null)
            {
                return;
            }

            Transform existing = shipTransform.Find(torchName);
            if (existing != null)
            {
                existing.localPosition = localOffset;
                existing.localRotation = Quaternion.identity;
                existing.localScale = Vector3.one;
                return;
            }

            Mesh standMesh = GetOrBuildDrakkarTorchStandMesh();
            Material bronzeMat = GetOrBuildDrakkarTorchBronzeMaterial();
            Mesh capMesh = GetOrBuildDrakkarTorchEmberCapMesh();
            Material capMat = GetOrBuildDrakkarTorchEmberCapMaterial();
            if (standMesh == null || bronzeMat == null)
            {
                return;
            }

            var torchGo = new GameObject(torchName)
            {
                hideFlags = HideFlags.HideAndDontSave
            };
            torchGo.transform.SetParent(shipTransform, false);
            torchGo.transform.localPosition = localOffset;
            torchGo.transform.localRotation = Quaternion.identity;
            torchGo.transform.localScale = Vector3.one;

            MeshFilter standMf = torchGo.AddComponent<MeshFilter>();
            standMf.sharedMesh = standMesh;

            MeshRenderer standMr = torchGo.AddComponent<MeshRenderer>();
            standMr.sharedMaterial = bronzeMat;
            standMr.shadowCastingMode = ShadowCastingMode.On;
            standMr.receiveShadows = true;

            if (capMesh != null && capMat != null)
            {
                var capGo = new GameObject("EmberCap")
                {
                    hideFlags = HideFlags.HideAndDontSave
                };
                capGo.transform.SetParent(torchGo.transform, false);
                capGo.transform.localPosition = Vector3.zero;
                capGo.transform.localRotation = Quaternion.identity;
                capGo.transform.localScale = Vector3.one;

                MeshFilter capMf = capGo.AddComponent<MeshFilter>();
                capMf.sharedMesh = capMesh;

                MeshRenderer capMr = capGo.AddComponent<MeshRenderer>();
                capMr.sharedMaterial = capMat;
                capMr.shadowCastingMode = ShadowCastingMode.Off;
                capMr.receiveShadows = false;
            }

            var lightGo = new GameObject("CressetPointLight")
            {
                hideFlags = HideFlags.HideAndDontSave
            };
            lightGo.transform.SetParent(torchGo.transform, false);
            lightGo.transform.localPosition = new Vector3(0f, 1.85f, 0f);
            lightGo.transform.localRotation = Quaternion.identity;

            Light pointLight = lightGo.AddComponent<Light>();
            pointLight.type = LightType.Point;
            pointLight.color = new Color(1.0f, 0.62f, 0.22f, 1.0f);
            pointLight.range = DrakkarTorchPointLightRange;
            pointLight.intensity = DrakkarTorchPointLightIntensity;
            pointLight.shadows = LightShadows.None;

            DrakkarDeckTorchFlickerBehaviour flicker = torchGo.AddComponent<DrakkarDeckTorchFlickerBehaviour>();
            flicker.Initialize(pointLight, DrakkarTorchPointLightIntensity, DrakkarTorchPointLightRange, flickerPhase);

            // Compact warm ember & flame ParticleSystem anchored inside the brazier basket
            var emberGo = new GameObject("CressetEmbers")
            {
                hideFlags = HideFlags.HideAndDontSave
            };
            emberGo.transform.SetParent(torchGo.transform, false);
            emberGo.transform.localPosition = new Vector3(0f, 1.54f, 0f);
            emberGo.transform.localRotation = Quaternion.Euler(-90f, 0f, 0f);

            ParticleSystem ps = emberGo.AddComponent<ParticleSystem>();
            ParticleSystem.MainModule main = ps.main;
            main.loop = true;
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.55f, 1.05f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0.65f, 1.35f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.12f, 0.28f);
            main.gravityModifier = -0.18f;
            main.maxParticles = 32;
            main.simulationSpace = ParticleSystemSimulationSpace.Local;
            main.startColor = new ParticleSystem.MinMaxGradient(
                new Color(1.0f, 0.80f, 0.34f, 0.92f),
                new Color(1.0f, 0.44f, 0.10f, 0.85f));

            ParticleSystem.EmissionModule emission = ps.emission;
            emission.enabled = true;
            emission.rateOverTime = 20f;

            ParticleSystem.ShapeModule shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Cone;
            shape.angle = 16f;
            shape.radius = 0.14f;

            ParticleSystem.ColorOverLifetimeModule col = ps.colorOverLifetime;
            col.enabled = true;
            var grad = new Gradient();
            grad.SetKeys(
                new[]
                {
                    new GradientColorKey(new Color(1.0f, 0.88f, 0.45f), 0.0f),
                    new GradientColorKey(new Color(1.0f, 0.52f, 0.14f), 0.5f),
                    new GradientColorKey(new Color(0.85f, 0.22f, 0.05f), 1.0f)
                },
                new[]
                {
                    new GradientAlphaKey(0.0f, 0.0f),
                    new GradientAlphaKey(0.95f, 0.15f),
                    new GradientAlphaKey(0.65f, 0.65f),
                    new GradientAlphaKey(0.0f, 1.0f)
                });
            col.color = new ParticleSystem.MinMaxGradient(grad);

            ParticleSystem.SizeOverLifetimeModule sol = ps.sizeOverLifetime;
            sol.enabled = true;
            sol.size = new ParticleSystem.MinMaxCurve(
                1.0f,
                new AnimationCurve(
                    new Keyframe(0.0f, 0.65f),
                    new Keyframe(0.25f, 1.0f),
                    new Keyframe(1.0f, 0.12f)));

            ParticleSystemRenderer psr = emberGo.GetComponent<ParticleSystemRenderer>();
            if (psr != null)
            {
                Material particleMat = GetOrBuildDrakkarTorchParticleMaterial();
                if (particleMat != null)
                {
                    psr.sharedMaterial = particleMat;
                }

                psr.shadowCastingMode = ShadowCastingMode.Off;
                psr.receiveShadows = false;
            }

            ActiveDrakkarDeckTorches.Add(torchGo);
        }

        private static void DestroyDrakkarDeckTorchesOnShip(Ship ship)
        {
            if (ship == null)
            {
                return;
            }

            Transform fore = ship.transform.Find(DrakkarDeckTorchForeObjectName);
            if (fore != null)
            {
                ActiveDrakkarDeckTorches.Remove(fore.gameObject);
                UnityEngine.Object.Destroy(fore.gameObject);
            }

            Transform aft = ship.transform.Find(DrakkarDeckTorchAftObjectName);
            if (aft != null)
            {
                ActiveDrakkarDeckTorches.Remove(aft.gameObject);
                UnityEngine.Object.Destroy(aft.gameObject);
            }
        }

        private static void DestroyAllDrakkarDeckTorches()
        {
            for (int i = ActiveDrakkarDeckTorches.Count - 1; i >= 0; i--)
            {
                GameObject go = ActiveDrakkarDeckTorches[i];
                if (go != null)
                {
                    UnityEngine.Object.Destroy(go);
                }
            }

            ActiveDrakkarDeckTorches.Clear();
        }

        private static Mesh GetOrBuildDrakkarTorchStandMesh()
        {
            if (_drakkarTorchStandMesh != null)
            {
                return _drakkarTorchStandMesh;
            }

            // Procedural octagonal Norse bronze/iron cresset brazier pedestal + shaft + flared fire basket
            var verts = new List<Vector3>(160);
            var norms = new List<Vector3>(160);
            var uvs = new List<Vector2>(160);
            var tris = new List<int>(288);

            // (y, radius) profile rings from deck base to upper cresset rim
            float[] ringY = { 0.00f, 0.14f, 0.18f, 0.66f, 0.72f, 0.78f, 1.16f, 1.24f, 1.48f, 1.54f, 1.46f };
            float[] ringR = { 0.25f, 0.20f, 0.085f, 0.075f, 0.115f, 0.075f, 0.085f, 0.19f, 0.29f, 0.26f, 0.21f };
            AddLatheMeshRings(verts, norms, uvs, tris, ringY, ringR, segments: 8);

            var mesh = new Mesh
            {
                name = "ValheimFlood_DrakkarTorchStandMesh",
                hideFlags = HideFlags.HideAndDontSave
            };
            mesh.SetVertices(verts);
            mesh.SetNormals(norms);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            _drakkarTorchStandMesh = mesh;
            return _drakkarTorchStandMesh;
        }

        private static Mesh GetOrBuildDrakkarTorchEmberCapMesh()
        {
            if (_drakkarTorchEmberCapMesh != null)
            {
                return _drakkarTorchEmberCapMesh;
            }

            var verts = new List<Vector3>(64);
            var norms = new List<Vector3>(64);
            var uvs = new List<Vector2>(64);
            var tris = new List<int>(96);

            // Glowing mound of hot coals & flame core nestled cleanly inside the cresset fire bowl
            float[] ringY = { 1.44f, 1.51f, 1.58f, 1.63f };
            float[] ringR = { 0.22f, 0.19f, 0.11f, 0.015f };
            AddLatheMeshRings(verts, norms, uvs, tris, ringY, ringR, segments: 8);

            var mesh = new Mesh
            {
                name = "ValheimFlood_DrakkarTorchEmberCapMesh",
                hideFlags = HideFlags.HideAndDontSave
            };
            mesh.SetVertices(verts);
            mesh.SetNormals(norms);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            _drakkarTorchEmberCapMesh = mesh;
            return _drakkarTorchEmberCapMesh;
        }

        private static void AddLatheMeshRings(
            List<Vector3> verts,
            List<Vector3> norms,
            List<Vector2> uvs,
            List<int> tris,
            float[] ringY,
            float[] ringR,
            int segments)
        {
            int ringCount = Math.Min(ringY.Length, ringR.Length);
            int stride = segments + 1;
            int baseVert = verts.Count;

            for (int r = 0; r < ringCount; r++)
            {
                float v = ringCount > 1 ? ((float)r / (ringCount - 1)) : 0f;
                float y = ringY[r];
                float rad = ringR[r];
                for (int s = 0; s <= segments; s++)
                {
                    float u = (float)s / segments;
                    float angle = u * Mathf.PI * 2f;
                    float cosA = Mathf.Cos(angle);
                    float sinA = Mathf.Sin(angle);
                    verts.Add(new Vector3(cosA * rad, y, sinA * rad));
                    norms.Add(new Vector3(cosA, 0.2f, sinA).normalized);
                    uvs.Add(new Vector2(u, v));
                }
            }

            for (int r = 0; r < ringCount - 1; r++)
            {
                for (int s = 0; s < segments; s++)
                {
                    int i0 = baseVert + (r * stride) + s;
                    int i1 = i0 + 1;
                    int i2 = i0 + stride;
                    int i3 = i2 + 1;

                    // Unity LH outward CW winding
                    tris.Add(i0);
                    tris.Add(i2);
                    tris.Add(i1);

                    tris.Add(i1);
                    tris.Add(i2);
                    tris.Add(i3);
                }
            }
        }

        private static Material GetOrBuildDrakkarTorchBronzeMaterial()
        {
            if (_drakkarTorchBronzeMaterial != null)
            {
                return _drakkarTorchBronzeMaterial;
            }

            Shader shader = Shader.Find("Standard") ?? Shader.Find("Custom/Piece");
            if (shader == null)
            {
                return null;
            }

            var mat = new Material(shader)
            {
                name = "ValheimFlood_DrakkarTorchBronzeMat",
                hideFlags = HideFlags.HideAndDontSave
            };

            if (mat.HasProperty("_Color"))
            {
                mat.SetColor("_Color", new Color(0.36f, 0.26f, 0.16f, 1.0f));
            }

            if (mat.HasProperty("_Metallic"))
            {
                mat.SetFloat("_Metallic", 0.65f);
            }

            if (mat.HasProperty("_Glossiness"))
            {
                mat.SetFloat("_Glossiness", 0.42f);
            }

            if (mat.HasProperty("_Smoothness"))
            {
                mat.SetFloat("_Smoothness", 0.42f);
            }

            _drakkarTorchBronzeMaterial = mat;
            return _drakkarTorchBronzeMaterial;
        }

        private static Material GetOrBuildDrakkarTorchEmberCapMaterial()
        {
            if (_drakkarTorchEmberCapMaterial != null)
            {
                return _drakkarTorchEmberCapMaterial;
            }

            Shader shader = Shader.Find("Standard") ?? Shader.Find("Particles/Standard Unlit") ?? Shader.Find("Sprites/Default");
            if (shader == null)
            {
                return null;
            }

            var mat = new Material(shader)
            {
                name = "ValheimFlood_DrakkarTorchEmberCapMat",
                hideFlags = HideFlags.HideAndDontSave
            };

            if (mat.HasProperty("_Color"))
            {
                mat.SetColor("_Color", new Color(1.0f, 0.54f, 0.14f, 1.0f));
            }

            if (mat.HasProperty("_EmissionColor"))
            {
                mat.SetColor("_EmissionColor", new Color(1.0f, 0.58f, 0.16f, 1.0f) * 2.4f);
                mat.EnableKeyword("_EMISSION");
            }

            _drakkarTorchEmberCapMaterial = mat;
            return _drakkarTorchEmberCapMaterial;
        }

        private static Texture2D GetOrBuildDrakkarTorchParticleTexture()
        {
            if (_drakkarTorchParticleTexture != null)
            {
                return _drakkarTorchParticleTexture;
            }

            const int size = 32;
            const float center = 15.5f;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, mipChain: false, linear: false)
            {
                name = "ValheimFlood_DrakkarTorchEmberTex",
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };

            var pixels = new Color[size * size];
            for (int y = 0; y < size; y++)
            {
                float dy = (y - center) / center;
                for (int x = 0; x < size; x++)
                {
                    float dx = (x - center) / center;
                    float r = Mathf.Sqrt((dx * dx) + (dy * dy));
                    float alpha = Mathf.Clamp01(1f - r);
                    alpha = alpha * alpha;
                    pixels[(y * size) + x] = new Color(1f, 0.95f, 0.82f, alpha);
                }
            }

            tex.SetPixels(pixels);
            tex.Apply(updateMipmaps: false, makeNoLongerReadable: true);
            _drakkarTorchParticleTexture = tex;
            return _drakkarTorchParticleTexture;
        }

        private static Material GetOrBuildDrakkarTorchParticleMaterial()
        {
            if (_drakkarTorchParticleMaterial != null)
            {
                return _drakkarTorchParticleMaterial;
            }

            Shader shader = Shader.Find("Particles/Standard Unlit") ?? Shader.Find("Sprites/Default");
            if (shader == null)
            {
                return null;
            }

            var mat = new Material(shader)
            {
                name = "ValheimFlood_DrakkarTorchParticleMat",
                hideFlags = HideFlags.HideAndDontSave,
                renderQueue = 3000
            };

            Texture2D tex = GetOrBuildDrakkarTorchParticleTexture();
            if (tex != null && mat.HasProperty("_MainTex"))
            {
                mat.SetTexture("_MainTex", tex);
            }

            if (mat.HasProperty("_Color"))
            {
                mat.SetColor("_Color", Color.white);
            }

            if (mat.HasProperty("_Mode"))
            {
                mat.SetFloat("_Mode", 2f);
            }

            if (mat.HasProperty("_SrcBlend"))
            {
                mat.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
            }

            if (mat.HasProperty("_DstBlend"))
            {
                mat.SetInt("_DstBlend", (int)BlendMode.One);
            }

            if (mat.HasProperty("_ZWrite"))
            {
                mat.SetInt("_ZWrite", 0);
            }

            if (mat.HasProperty("_Cull"))
            {
                mat.SetInt("_Cull", (int)CullMode.Off);
            }

            mat.DisableKeyword("_ALPHATEST_ON");
            mat.EnableKeyword("_ALPHABLEND_ON");

            _drakkarTorchParticleMaterial = mat;
            return _drakkarTorchParticleMaterial;
        }

        public static FloodShipClass GetTeamShipClass(int teamId)
        {
            if (IsValidTeam(teamId) && (TeamShips[teamId] != null || TeamShipStates[teamId] != null || TeamHasShipwrightHull[teamId]))
            {
                return TeamShipClasses[teamId];
            }

            return _activeShipClass;
        }

        public static Vector3 ComputeCustomRaftLocalAnchorOffset(Vector3 pieceWorldPos, Vector3 centroidWorldPos, float minPieceY)
        {
            FloodShipwrightMath.ComputeCustomRaftLocalAnchorOffset(
                pieceWorldPos.x,
                pieceWorldPos.y,
                pieceWorldPos.z,
                centroidWorldPos.x,
                centroidWorldPos.z,
                minPieceY,
                out float lx,
                out float ly,
                out float lz);
            return new Vector3(lx, ly, lz);
        }

        public static int GetShipwrightHullCost(FloodShipClass shipClass) => FloodShipwrightMath.GetShipwrightHullCost(shipClass);

        public static int GetShipwrightMountCost(string mountId) => FloodShipwrightMath.GetShipwrightMountCost(mountId);

        public static bool IsPieceAnchoredToSailingChassis(ZDOID zdoId)
        {
            if (zdoId.IsNone())
            {
                return false;
            }

            for (int i = 0; i < AnchoredCustomRaftPieces.Count; i++)
            {
                if (AnchoredCustomRaftPieces[i] != null && AnchoredCustomRaftPieces[i].ZdoId == zdoId)
                {
                    return true;
                }
            }

            return false;
        }

        public static void IgnoreCollisionWithShip(Ship ship, GameObject mountedGo)
        {
            if (ship == null || mountedGo == null)
            {
                return;
            }

            Collider[] shipColliders = ship.GetComponentsInChildren<Collider>(true);
            Collider[] mountColliders = mountedGo.GetComponentsInChildren<Collider>(true);
            if (shipColliders == null || mountColliders == null)
            {
                return;
            }

            for (int i = 0; i < shipColliders.Length; i++)
            {
                Collider sc = shipColliders[i];
                if (sc == null)
                {
                    continue;
                }

                for (int j = 0; j < mountColliders.Length; j++)
                {
                    Collider mc = mountColliders[j];
                    if (mc == null || sc == mc)
                    {
                        continue;
                    }

                    Physics.IgnoreCollision(sc, mc, true);
                }
            }
        }

        private static bool ApplyCollisionIgnoreIfReady(Ship ship, GameObject mountedGo)
        {
            if (ship == null || mountedGo == null)
            {
                return false;
            }

            Collider[] shipColliders = ship.GetComponentsInChildren<Collider>(true);
            Collider[] mountColliders = mountedGo.GetComponentsInChildren<Collider>(true);
            if (shipColliders == null || shipColliders.Length == 0 ||
                mountColliders == null || mountColliders.Length == 0)
            {
                return false;
            }

            IgnoreCollisionWithShip(ship, mountedGo);
            return true;
        }

        public static int ClearTeamLooseRaftPiecesServer(int teamId)
        {
            for (int i = AnchoredCustomRaftPieces.Count - 1; i >= 0; i--)
            {
                if (AnchoredCustomRaftPieces[i] == null || AnchoredCustomRaftPieces[i].TeamId == teamId)
                {
                    AnchoredCustomRaftPieces.RemoveAt(i);
                }
            }

            if (!IsValidTeam(teamId) || ZNet.instance == null || !ZNet.instance.IsServer() || ZDOMan.instance == null)
            {
                return 0;
            }

            var toDestroy = new List<ZDO>();
            foreach (ZDO zdo in ZDOMan.instance.m_objectsByID.Values)
            {
                if (zdo == null || !zdo.IsValid())
                {
                    continue;
                }

                if (zdo.GetBool(FloodZdoKeys.RaftPiece, false) &&
                    zdo.GetInt(FloodZdoKeys.OwnerTeam, 0) == teamId)
                {
                    toDestroy.Add(zdo);
                }
            }

            if (toDestroy.Count == 0)
            {
                return 0;
            }

            long sessionId = ZDOMan.GetSessionID();
            for (int i = 0; i < toDestroy.Count; i++)
            {
                FloodBasinManager.DestroyZdoAndDetachInstance(toDestroy[i], sessionId);
            }

            return toDestroy.Count;
        }

        public static Vector3 GetDeckSpawnLocalOffset(FloodShipClass shipClass)
        {
            switch (shipClass)
            {
                case FloodShipClass.Raft:
                    return new Vector3(0f, 1.10f, -0.4f);
                case FloodShipClass.Karve:
                    return new Vector3(0f, 1.85f, -1.0f);
                case FloodShipClass.Longship:
                    return new Vector3(0f, 2.15f, -2.0f);
                default:
                    return new Vector3(0f, 3.35f, -3.2f);
            }
        }

        public static void SpawnFleetServer(Vector3 oceanCenter, FloodShipClass shipClass, FloodBalanceData balance)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return;
            }

            CleanupFleetServer();

            _oceanCenter = new Vector3(
                oceanCenter.x,
                oceanCenter.y >= 25f ? oceanCenter.y : OceanSeaLevelY,
                oceanCenter.z);
            _activeShipClass = shipClass;

            SetStateForTeam(RedTeamId, CreateInitialShipZoneState(RedTeamId, shipClass, balance));
            SetStateForTeam(BlueTeamId, CreateInitialShipZoneState(BlueTeamId, shipClass, balance));
            TeamShipClasses[RedTeamId] = shipClass;
            TeamShipClasses[BlueTeamId] = shipClass;

            Vector3 redPos = new Vector3(_oceanCenter.x - FleetHalfSeparationMeters, OceanSeaLevelY + 0.25f, _oceanCenter.z);
            Vector3 bluePos = new Vector3(_oceanCenter.x + FleetHalfSeparationMeters, OceanSeaLevelY + 0.25f, _oceanCenter.z);
            Quaternion redRot = Quaternion.Euler(0f, 90f, 0f);
            Quaternion blueRot = Quaternion.Euler(0f, 270f, 0f);

            Vector3 deckLocalOffset = GetDeckSpawnLocalOffset(shipClass);
            _syncedRedDeckSpawn = redPos + (redRot * deckLocalOffset);
            _syncedBlueDeckSpawn = bluePos + (blueRot * deckLocalOffset);
            _hasSyncedClientArena = true;

            SetShipForTeam(RedTeamId, SpawnTeamShip(RedTeamId, shipClass, redPos, redRot));
            SetShipForTeam(BlueTeamId, SpawnTeamShip(BlueTeamId, shipClass, bluePos, blueRot));

            if (_redShip != null)
            {
                MountBroadsideCatapults(RedTeamId, _redShip, shipClass);
                MountPowderKeg(RedTeamId, _redShip, shipClass);
                EnsureYardarmGrappleAnchor(RedTeamId, _redShip, balance);
            }

            if (_blueShip != null)
            {
                MountBroadsideCatapults(BlueTeamId, _blueShip, shipClass);
                MountPowderKeg(BlueTeamId, _blueShip, shipClass);
                EnsureYardarmGrappleAnchor(BlueTeamId, _blueShip, balance);
            }

            IsDrakkarMatchActive = true;
            IsCoastalSailingActive = false;
            IsSingleFlagshipMode = false;
            IsMaelstromActive = false;
            _activeMaelstromRadius = balance != null && balance.MaelstromRadiusMeters > 1f
                ? balance.MaelstromRadiusMeters
                : 55f;
            _activeWinchForce = balance != null && balance.HarpoonWinchForce > 0f
                ? balance.HarpoonWinchForce
                : 18500f;
            _winchCooldownRemainingSec = 0f;

            BroadcastShipStateWithMetadata(RedShipState, _redShip, mastSnapped: false);
            BroadcastShipStateWithMetadata(BlueShipState, _blueShip, mastSnapped: false);
        }

        /// <summary>
        /// Single-flagship Team 1 spawner for RagnarokArmada co-op naval horde survival.
        /// Mounts 3 auto-reloading broadside Catapults and Yardarm GrapplingPoint with no
        /// self-detonating below-deck Powder Keg.
        /// </summary>
        public static void SpawnArmadaFlagshipServer(Vector3 oceanCenter, FloodShipClass shipClass, FloodBalanceData balance)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return;
            }

            CleanupFleetServer();

            _oceanCenter = new Vector3(
                oceanCenter.x,
                oceanCenter.y >= 25f ? oceanCenter.y : OceanSeaLevelY,
                oceanCenter.z);
            _activeShipClass = shipClass;

            ShipZoneState flagshipState = CreateInitialShipZoneState(RedTeamId, shipClass, balance);
            // Co-op endurance hull boost (+15%) and disable powder-keg self-sabotage in co-op Armada.
            flagshipState.HullMaxHp = Mathf.Round(flagshipState.HullMaxHp * 1.15f);
            flagshipState.HullHp = flagshipState.HullMaxHp;
            flagshipState.PowderKegHp = 0f;
            flagshipState.PowderKegIntact = false;
            SetStateForTeam(RedTeamId, flagshipState);
            SetStateForTeam(BlueTeamId, null);
            TeamShipClasses[RedTeamId] = shipClass;

            Vector3 flagshipPos = new Vector3(_oceanCenter.x, OceanSeaLevelY + 0.25f, _oceanCenter.z);
            Quaternion flagshipRot = Quaternion.Euler(0f, 90f, 0f);

            _syncedRedDeckSpawn = flagshipPos + (flagshipRot * GetDeckSpawnLocalOffset(shipClass));
            _syncedBlueDeckSpawn = _syncedRedDeckSpawn;
            _hasSyncedClientArena = true;

            SetShipForTeam(RedTeamId, SpawnTeamShip(RedTeamId, shipClass, flagshipPos, flagshipRot));
            SetShipForTeam(BlueTeamId, null);

            if (_redShip != null)
            {
                MountBroadsideCatapults(RedTeamId, _redShip, shipClass, forceThreeArmadaMounts: true);
                EnsureYardarmGrappleAnchor(RedTeamId, _redShip, balance);
            }

            IsDrakkarMatchActive = true;
            IsCoastalSailingActive = false;
            IsSingleFlagshipMode = true;
            IsMaelstromActive = false;
            _activeMaelstromRadius = balance != null && balance.MaelstromRadiusMeters > 1f
                ? balance.MaelstromRadiusMeters
                : 55f;
            _activeWinchForce = balance != null && balance.HarpoonWinchForce > 0f
                ? balance.HarpoonWinchForce
                : 18500f;
            _winchCooldownRemainingSec = 0f;

            BroadcastShipStateWithMetadata(RedShipState, _redShip, mastSnapped: false);
        }

        // -----------------------------------------------------------------
        // Coastal Shipwright Hulls, Deck Mounts & Custom Hammer Raft Sailing
        // -----------------------------------------------------------------

        public static bool SpawnOrUpgradeCoastalShipwrightHullServer(
            int teamId,
            FloodShipClass shipClass,
            Vector3 bayCenter,
            Vector3 harborCenter,
            FloodBalanceData balance)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer() || !IsValidTeam(teamId))
            {
                return false;
            }

            Vector3 resolvedBay = FloodBasinManager.IsCoastalOceanMode
                ? FloodBasinManager.ResolveDeepOffshoreWaterPosition(bayCenter, CoastalHarborMath.MinRivalBoatWaterDepthMeters)
                : bayCenter;

            Vector3 toHarbor = new Vector3(harborCenter.x - resolvedBay.x, 0f, harborCenter.z - resolvedBay.z);
            Quaternion facingRot = toHarbor.sqrMagnitude > 0.01f
                ? Quaternion.LookRotation(toHarbor.normalized, Vector3.up)
                : Quaternion.identity;

            Vector3 spawnPos = new Vector3(resolvedBay.x, OceanSeaLevelY + 0.25f, resolvedBay.z);

            // Drop this team's Y=32.2m dry-dock scaffold, seabed pilings, and bay banners AND clear any
            // loose vf_raft_piece blocks BEFORE spawning the Shipwright hull at Y=30.25m so nothing skewers the hull.
            FloodBasinManager.DropTeamDryDockScaffoldServer(teamId);
            ClearTeamLooseRaftPiecesServer(teamId);

            Ship existingShip = GetShipForTeam(teamId);
            if (existingShip != null)
            {
                DestroyDrakkarDeckTorchesOnShip(existingShip);
                InvalidateShipSuperstructureCache(existingShip);
                FloodCustomModelBuilder.InvalidateHiddenRaftChassisCache(existingShip);
                DestroyNetworkedObject(existingShip.gameObject, existingShip.m_nview);
                SetShipForTeam(teamId, null);
            }

            Ship newShip = SpawnTeamShip(teamId, shipClass, spawnPos, facingRot);
            if (newShip == null)
            {
                return false;
            }

            if (!IsDrakkarMatchActive)
            {
                _oceanCenter = new Vector3(harborCenter.x, OceanSeaLevelY, harborCenter.z);
            }

            SetShipForTeam(teamId, newShip);
            TeamShipClasses[teamId] = shipClass;
            TeamHasShipwrightHull[teamId] = shipClass != FloodShipClass.Raft;
            TeamHasBarrelRaft[teamId] = false;
            IsCoastalSailingActive = true;

            if (!GUIManager.IsHeadless())
            {
                InvalidateShipSuperstructureCache(newShip);
                EnsureShipVisualSuperstructure(newShip, teamId);
            }

            ShipZoneState state = CreateInitialShipZoneState(teamId, shipClass, balance);
            state.PowderKegHp = 0f;
            state.PowderKegIntact = false;
            SetStateForTeam(teamId, state);

            // Re-attach existing Shipwright deck mounts onto the new hull at updated flush offsets.
            for (int i = MountedDeckPieces.Count - 1; i >= 0; i--)
            {
                MountedDeckPiece mount = MountedDeckPieces[i];
                if (mount == null || mount.RootObject == null)
                {
                    MountedDeckPieces.RemoveAt(i);
                    continue;
                }

                if (mount.TeamId != teamId)
                {
                    continue;
                }

                GetDeckMountLocalPose(shipClass, mount.MountId, mount.SlotIndex, out Vector3 localPos, out Quaternion localRot);
                mount.ParentShip = newShip;
                mount.LocalPosition = localPos;
                mount.LocalRotation = localRot;
                mount.CollisionIgnored = ApplyCollisionIgnoreIfReady(newShip, mount.RootObject);

                Vector3 worldPos = newShip.transform.TransformPoint(localPos);
                Quaternion worldRot = newShip.transform.rotation * localRot;
                mount.RootObject.transform.SetPositionAndRotation(worldPos, worldRot);
                if (mount.NetView != null && mount.NetView.IsValid())
                {
                    ZDO zdo = mount.NetView.GetZDO();
                    if (zdo != null)
                    {
                        zdo.SetPosition(worldPos);
                        zdo.SetRotation(worldRot);
                    }
                }

                if (!GUIManager.IsHeadless())
                {
                    if (string.Equals(mount.MountId, "turret", StringComparison.OrdinalIgnoreCase))
                    {
                        FloodCustomModelBuilder.EnsureDeckBallistaMountedOnShip(newShip, shipClass);
                        HideVanillaTurretVisualsForBallista(mount.RootObject);
                    }
                    else if (string.Equals(mount.MountId, "ward", StringComparison.OrdinalIgnoreCase))
                    {
                        FloodCustomModelBuilder.EnsureRunicWardPylonMountedOnShip(newShip, shipClass);
                        HideVanillaShieldGeneratorVisualsForWard(mount.RootObject);
                    }
                }
            }

            // Re-attach existing mounted catapults onto the new hull at updated offsets.
            GetCatapultMountLayout(shipClass, forceThreeArmadaMounts: true, out Vector3[] catOffsets, out Quaternion[] catRots);
            int catIdx = 0;
            for (int i = MountedCatapults.Count - 1; i >= 0; i--)
            {
                MountedCatapult cat = MountedCatapults[i];
                if (cat == null || cat.Catapult == null)
                {
                    MountedCatapults.RemoveAt(i);
                    continue;
                }

                if (cat.TeamId != teamId)
                {
                    continue;
                }

                int slot = catIdx % catOffsets.Length;
                catIdx++;
                cat.ParentShip = newShip;
                cat.LocalPosition = catOffsets[slot];
                cat.LocalRotation = catRots[slot];
                cat.CollisionIgnored = ApplyCollisionIgnoreIfReady(newShip, cat.Catapult.gameObject);

                Vector3 worldPos = newShip.transform.TransformPoint(cat.LocalPosition);
                Quaternion worldRot = newShip.transform.rotation * cat.LocalRotation;
                cat.Catapult.transform.SetPositionAndRotation(worldPos, worldRot);
                if (cat.NetView != null && cat.NetView.IsValid())
                {
                    ZDO zdo = cat.NetView.GetZDO();
                    if (zdo != null)
                    {
                        zdo.SetPosition(worldPos);
                        zdo.SetRotation(worldRot);
                    }
                }
            }

            BroadcastShipStateWithMetadata(state, newShip, mastSnapped: false);
            return true;
        }

        public static bool AddCoastalShipwrightMountServer(
            int teamId,
            string mountId,
            Vector3 bayCenter,
            Vector3 harborCenter,
            FloodBalanceData balance)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer() || !IsValidTeam(teamId) || ZNetScene.instance == null)
            {
                return false;
            }

            string cleanMount = FloodShipwrightMath.NormalizeMountId(mountId);
            if (string.IsNullOrEmpty(cleanMount))
            {
                return false;
            }

            Ship ship = ResolveLiveShipForTeam(teamId);
            if (ship == null)
            {
                if (!SpawnOrUpgradeCoastalShipwrightHullServer(teamId, FloodShipClass.Raft, bayCenter, harborCenter, balance))
                {
                    return false;
                }

                ship = ResolveLiveShipForTeam(teamId);
                if (ship == null)
                {
                    return false;
                }
            }

            FloodShipClass shipClass = TeamShipClasses[teamId];

            switch (cleanMount)
            {
                case "catapult":
                {
                    int existingCats = 0;
                    for (int i = 0; i < MountedCatapults.Count; i++)
                    {
                        if (MountedCatapults[i] != null && MountedCatapults[i].TeamId == teamId)
                        {
                            existingCats++;
                        }
                    }

                    GetCatapultMountLayout(shipClass, forceThreeArmadaMounts: true, out Vector3[] offsets, out Quaternion[] rots);
                    int slot = existingCats % offsets.Length;
                    return MountSingleCatapultOnShip(teamId, ship, offsets[slot], rots[slot]);
                }

                case "bulwark":
                {
                    GameObject prefab = ZNetScene.instance.GetPrefab("darkwood_wall")
                        ?? ZNetScene.instance.GetPrefab("wood_wall");
                    if (prefab == null)
                    {
                        return false;
                    }

                    bool anyMounted = false;
                    for (int slot = 0; slot < 2; slot++)
                    {
                        GetDeckMountLocalPose(shipClass, "bulwark", slot, out Vector3 localPos, out Quaternion localRot);
                        if (MountDeckPieceOnShip(teamId, "bulwark", slot, ship, prefab, localPos, localRot) != null)
                        {
                            anyMounted = true;
                        }
                    }

                    return anyMounted;
                }

                case "turret":
                {
                    GameObject prefab = ZNetScene.instance.GetPrefab("piece_turret");
                    if (prefab == null)
                    {
                        return false;
                    }

                    GetDeckMountLocalPose(shipClass, "turret", 0, out Vector3 localPos, out Quaternion localRot);
                    MountedDeckPiece mounted = MountDeckPieceOnShip(teamId, "turret", 0, ship, prefab, localPos, localRot);
                    if (mounted == null)
                    {
                        return false;
                    }

                    if (mounted.NetView != null && mounted.NetView.IsValid())
                    {
                        ZDO zdo = mounted.NetView.GetZDO();
                        if (zdo != null)
                        {
                            zdo.Set(ZDOVars.s_ammo, 20);
                            zdo.Set(ZDOVars.s_ammoType, "TurretBolt");
                        }
                    }

                    if (!GUIManager.IsHeadless())
                    {
                        FloodCustomModelBuilder.EnsureDeckBallistaMountedOnShip(ship, shipClass);
                        HideVanillaTurretVisualsForBallista(mounted.RootObject);
                    }

                    return true;
                }

                case "ward":
                {
                    GameObject prefab = ZNetScene.instance.GetPrefab("piece_shieldgenerator");
                    if (prefab == null)
                    {
                        return false;
                    }

                    GetDeckMountLocalPose(shipClass, "ward", 0, out Vector3 localPos, out Quaternion localRot);
                    MountedDeckPiece mounted = MountDeckPieceOnShip(teamId, "ward", 0, ship, prefab, localPos, localRot);
                    if (mounted == null)
                    {
                        return false;
                    }

                    if (mounted.NetView != null && mounted.NetView.IsValid())
                    {
                        ZDO zdo = mounted.NetView.GetZDO();
                        if (zdo != null)
                        {
                            zdo.Set(ZDOVars.s_fuel, 10f);
                        }
                    }

                    ShieldGenerator sg = mounted.RootObject != null ? mounted.RootObject.GetComponent<ShieldGenerator>() : null;
                    if (sg != null)
                    {
                        try { sg.SetFuel(10f); } catch { }
                    }

                    if (!GUIManager.IsHeadless())
                    {
                        FloodCustomModelBuilder.EnsureRunicWardPylonMountedOnShip(ship, shipClass);
                        HideVanillaShieldGeneratorVisualsForWard(mounted.RootObject);
                    }

                    return true;
                }

                default:
                    return false;
            }
        }

        public static bool AttachCustomRaftToSailingChassisServer(
            int teamId,
            Vector3 fallbackBayCenter,
            Vector3 harborCenter,
            RaftStructuralGraph graph,
            Dictionary<int, ZDOID> raftPieceZdosById,
            FloodBalanceData balance)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer() || !IsValidTeam(teamId) || ZDOMan.instance == null)
            {
                return false;
            }

            if (HasTeamShipwrightHull(teamId) && ResolveLiveShipForTeam(teamId) != null)
            {
                ClearTeamLooseRaftPiecesServer(teamId);
                IsCoastalSailingActive = true;
                return true;
            }

            var seen = new HashSet<ZDOID>();
            var pieceZdos = new List<(int PieceId, ZDO Zdo)>(32);

            if (raftPieceZdosById != null)
            {
                foreach (KeyValuePair<int, ZDOID> kvp in raftPieceZdosById)
                {
                    if (kvp.Value.IsNone() || !seen.Add(kvp.Value))
                    {
                        continue;
                    }

                    ZDO zdo = ZDOMan.instance.GetZDO(kvp.Value);
                    if (zdo == null || !zdo.IsValid() || !zdo.GetBool(FloodZdoKeys.RaftPiece, false))
                    {
                        continue;
                    }

                    if (zdo.GetInt(FloodZdoKeys.OwnerTeam, 0) != teamId)
                    {
                        continue;
                    }

                    int pid = kvp.Key > 0 ? kvp.Key : zdo.GetInt(FloodZdoKeys.PieceId, 0);
                    pieceZdos.Add((pid, zdo));
                }
            }

            foreach (ZDO zdo in ZDOMan.instance.m_objectsByID.Values)
            {
                if (zdo == null || !zdo.IsValid() || !zdo.GetBool(FloodZdoKeys.RaftPiece, false))
                {
                    continue;
                }

                if (zdo.GetInt(FloodZdoKeys.OwnerTeam, 0) != teamId)
                {
                    continue;
                }

                if (!seen.Add(zdo.m_uid))
                {
                    continue;
                }

                int pid = zdo.GetInt(FloodZdoKeys.PieceId, 0);
                pieceZdos.Add((pid, zdo));
            }

            if (pieceZdos.Count == 0)
            {
                if (ResolveLiveShipForTeam(teamId) == null)
                {
                    SpawnOrUpgradeCoastalShipwrightHullServer(teamId, FloodShipClass.Raft, fallbackBayCenter, harborCenter, balance);
                }

                IsCoastalSailingActive = true;
                return ResolveLiveShipForTeam(teamId) != null;
            }

            float sumX = 0f;
            float sumZ = 0f;
            float minY = float.MaxValue;
            for (int i = 0; i < pieceZdos.Count; i++)
            {
                Vector3 p = pieceZdos[i].Zdo.GetPosition();
                sumX += p.x;
                sumZ += p.z;
                if (p.y < minY)
                {
                    minY = p.y;
                }
            }

            float centroidX = sumX / pieceZdos.Count;
            float centroidZ = sumZ / pieceZdos.Count;
            Vector3 centroidWorld = new Vector3(centroidX, 0f, centroidZ);

            Vector3 deepChassisAnchor = FloodBasinManager.IsCoastalOceanMode
                ? FloodBasinManager.ResolveDeepOffshoreWaterPosition(
                    new Vector3(centroidX, OceanSeaLevelY + 0.15f, centroidZ),
                    CoastalHarborMath.MinRivalBoatWaterDepthMeters)
                : new Vector3(centroidX, OceanSeaLevelY + 0.15f, centroidZ);

            Vector3 toHarbor = new Vector3(harborCenter.x - deepChassisAnchor.x, 0f, harborCenter.z - deepChassisAnchor.z);
            Quaternion chassisRot = toHarbor.sqrMagnitude > 0.01f
                ? Quaternion.LookRotation(toHarbor.normalized, Vector3.up)
                : Quaternion.identity;
            Vector3 chassisPos = new Vector3(deepChassisAnchor.x, OceanSeaLevelY + 0.15f, deepChassisAnchor.z);

            Ship teamShip = ResolveLiveShipForTeam(teamId);
            if (teamShip == null)
            {
                teamShip = SpawnTeamShip(teamId, FloodShipClass.Raft, chassisPos, chassisRot);
                if (teamShip == null)
                {
                    return false;
                }

                SetShipForTeam(teamId, teamShip);
                TeamShipClasses[teamId] = FloodShipClass.Raft;
                TeamHasShipwrightHull[teamId] = false;

                ShipZoneState state = CreateInitialShipZoneState(teamId, FloodShipClass.Raft, balance);
                state.PowderKegHp = 0f;
                state.PowderKegIntact = false;
                SetStateForTeam(teamId, state);
            }
            else
            {
                teamShip.transform.SetPositionAndRotation(chassisPos, chassisRot);
                if (teamShip.m_body != null)
                {
                    teamShip.m_body.position = chassisPos;
                    teamShip.m_body.rotation = chassisRot;
                    if (!teamShip.m_body.isKinematic)
                    {
                        teamShip.m_body.linearVelocity = Vector3.zero;
                        teamShip.m_body.angularVelocity = Vector3.zero;
                    }
                }

                if (teamShip.m_nview != null && teamShip.m_nview.IsValid())
                {
                    ZDO shipZdo = teamShip.m_nview.GetZDO();
                    if (shipZdo != null)
                    {
                        shipZdo.SetPosition(chassisPos);
                        shipZdo.SetRotation(chassisRot);
                    }
                }
            }

            bool hasBarrelPontoons = false;
            if (graph != null)
            {
                for (int i = 0; i < pieceZdos.Count; i++)
                {
                    if (pieceZdos[i].PieceId > 0 &&
                        graph.TryGetNode(pieceZdos[i].PieceId, out RaftNode checkNode) &&
                        checkNode != null &&
                        string.Equals(checkNode.PrefabName, "fermenter", StringComparison.OrdinalIgnoreCase))
                    {
                        hasBarrelPontoons = true;
                        break;
                    }
                }
            }

            bool barrelRaftChanged = TeamHasBarrelRaft[teamId] != hasBarrelPontoons;
            TeamHasBarrelRaft[teamId] = hasBarrelPontoons;

            if (!GUIManager.IsHeadless())
            {
                if (barrelRaftChanged || !_superstructureInitializedShipIds.Contains(teamShip.GetInstanceID()))
                {
                    InvalidateShipSuperstructureCache(teamShip);
                    EnsureCustomRaftBargeVisuals(teamShip, teamId);
                    _superstructureInitializedShipIds.Add(teamShip.GetInstanceID());
                }
            }

            if (!IsDrakkarMatchActive)
            {
                _oceanCenter = new Vector3(harborCenter.x, OceanSeaLevelY, harborCenter.z);
            }

            IsCoastalSailingActive = true;

            for (int i = AnchoredCustomRaftPieces.Count - 1; i >= 0; i--)
            {
                if (AnchoredCustomRaftPieces[i] == null || AnchoredCustomRaftPieces[i].TeamId == teamId)
                {
                    AnchoredCustomRaftPieces.RemoveAt(i);
                }
            }

            long sessionId = ZDOMan.GetSessionID();
            Quaternion invChassisRot = Quaternion.Inverse(chassisRot);
            ZNetScene netScene = ZNetScene.instance;

            for (int i = 0; i < pieceZdos.Count; i++)
            {
                int pieceId = pieceZdos[i].PieceId;
                ZDO zdo = pieceZdos[i].Zdo;

                Vector3 piecePos = zdo.GetPosition();
                Quaternion pieceRot = zdo.GetRotation();
                Vector3 worldCenteredOffset = ComputeCustomRaftLocalAnchorOffset(piecePos, centroidWorld, minY);
                Vector3 localPos = invChassisRot * worldCenteredOffset;
                localPos.y = worldCenteredOffset.y;
                Quaternion localRot = invChassisRot * pieceRot;

                Vector3 anchoredWorldPos = teamShip.transform.TransformPoint(localPos);
                Quaternion anchoredWorldRot = teamShip.transform.rotation * localRot;

                if (!zdo.IsOwner())
                {
                    zdo.SetOwner(sessionId);
                }

                zdo.SetPosition(anchoredWorldPos);
                zdo.SetRotation(anchoredWorldRot);

                ZNetView inst = netScene != null ? netScene.FindInstance(zdo) : null;
                GameObject go = inst != null ? inst.gameObject : null;
                Rigidbody rb = null;
                ZSyncTransform zsync = null;

                bool collisionIgnored = false;
                if (go != null)
                {
                    WearNTear wnt = go.GetComponent<WearNTear>();
                    if (wnt != null)
                    {
                        wnt.m_noSupportWear = true;
                        wnt.m_noRoofWear = true;
                        wnt.m_support = 100f;
                    }

                    rb = go.GetComponent<Rigidbody>();
                    zsync = ConfigureKinematicMountPhysics(go, rb, disableGravity: true);
                    collisionIgnored = ApplyCollisionIgnoreIfReady(teamShip, go);
                    go.transform.SetPositionAndRotation(anchoredWorldPos, anchoredWorldRot);
                    if (!GUIManager.IsHeadless())
                    {
                        ApplyAnchoredCustomRaftPieceVisuals(teamShip, teamId, go);
                    }
                }

                if (graph != null && pieceId > 0 && graph.TryGetNode(pieceId, out RaftNode node) && node != null)
                {
                    node.PosX = anchoredWorldPos.x;
                    node.PosY = anchoredWorldPos.y;
                    node.PosZ = anchoredWorldPos.z;
                }

                AnchoredCustomRaftPieces.Add(new AnchoredCustomRaftPiece
                {
                    TeamId = teamId,
                    PieceId = pieceId,
                    ZdoId = zdo.m_uid,
                    ParentShip = teamShip,
                    RootObject = go,
                    NetView = inst,
                    Body = rb,
                    SyncTransform = zsync,
                    LocalPosition = localPos,
                    LocalRotation = localRot,
                    Graph = graph,
                    CollisionIgnored = collisionIgnored
                });
            }

            BroadcastShipStateWithMetadata(GetStateForTeam(teamId), teamShip, mastSnapped: false);
            return true;
        }

        public static void NotifyCustomRaftPieceDestroyedServer(int teamId, int pieceId, RaftStructuralGraph graph)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer() || !IsValidTeam(teamId))
            {
                return;
            }

            for (int i = AnchoredCustomRaftPieces.Count - 1; i >= 0; i--)
            {
                AnchoredCustomRaftPiece item = AnchoredCustomRaftPieces[i];
                if (item == null || (item.TeamId == teamId && item.PieceId == pieceId))
                {
                    AnchoredCustomRaftPieces.RemoveAt(i);
                }
            }

            if (!HasTeamShipwrightHull(teamId) && graph != null)
            {
                TeamBuoyancySummary summary = graph.GetTeamSummary(teamId);
                ShipZoneState state = GetStateForTeam(teamId);
                if (state != null && !state.IsSunk && (summary == null || !summary.IsAfloat || summary.PieceCount <= 0))
                {
                    state.HullHp = 0f;
                    state.IsSunk = true;
                    HandleShipSunkServer(teamId, string.Empty);
                    BroadcastShipStateWithMetadata(state, null, mastSnapped: false);
                }
            }
        }

        public static void TickCoastalSailingServer(float dt, FloodBalanceData balance)
        {
            if (!IsCoastalSailingActive || ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return;
            }

            float reloadSec = balance != null && balance.CatapultReloadSec > 0f
                ? balance.CatapultReloadSec
                : 6.0f;

            // Keep mounted Shipwright catapults anchored & auto-reloading.
            for (int i = MountedCatapults.Count - 1; i >= 0; i--)
            {
                MountedCatapult mount = MountedCatapults[i];
                if (mount == null || mount.Catapult == null || mount.ParentShip == null)
                {
                    MountedCatapults.RemoveAt(i);
                    continue;
                }

                Transform shipTr = mount.ParentShip.transform;
                if (!mount.CollisionIgnored)
                {
                    mount.CollisionIgnored = ApplyCollisionIgnoreIfReady(mount.ParentShip, mount.Catapult.gameObject);
                }

                ComputeCatapultRecoilPose(shipTr, mount.LocalPosition, mount.LocalRotation, mount.RecoilTimer, out Vector3 worldPos, out Quaternion worldRot, mount.PlayerTraverseYawDeg);
                EnsureKinematicMountLocked(mount.Body, mount.SyncTransform, disableGravity: true);
                mount.Catapult.transform.SetPositionAndRotation(worldPos, worldRot);

                if (mount.NetView != null && mount.NetView.IsValid())
                {
                    ZDO zdo = mount.NetView.GetZDO();
                    if (zdo != null)
                    {
                        zdo.SetPosition(worldPos);
                        zdo.SetRotation(worldRot);
                    }
                }

                TickCatapultAutoReload(mount, dt, reloadSec);
            }

            // Keep Shipwright deck mounts (bulwarks, turrets, wards) anchored to their ships.
            for (int i = MountedDeckPieces.Count - 1; i >= 0; i--)
            {
                MountedDeckPiece mount = MountedDeckPieces[i];
                if (mount == null || mount.RootObject == null || mount.ParentShip == null)
                {
                    MountedDeckPieces.RemoveAt(i);
                    continue;
                }

                if (!mount.CollisionIgnored)
                {
                    mount.CollisionIgnored = ApplyCollisionIgnoreIfReady(mount.ParentShip, mount.RootObject);
                }

                Transform shipTr = mount.ParentShip.transform;
                Vector3 worldPos = shipTr.TransformPoint(mount.LocalPosition);
                Quaternion worldRot = shipTr.rotation * mount.LocalRotation;
                EnsureKinematicMountLocked(mount.Body, mount.SyncTransform, disableGravity: true);
                mount.RootObject.transform.SetPositionAndRotation(worldPos, worldRot);

                if (mount.NetView != null && mount.NetView.IsValid())
                {
                    ZDO zdo = mount.NetView.GetZDO();
                    if (zdo != null)
                    {
                        zdo.SetPosition(worldPos);
                        zdo.SetRotation(worldRot);
                    }
                }
            }

            // Keep custom Hammer raft pieces anchored to their sailing Raft chassis and update graph coordinates.
            ZDOMan zdoman = ZDOMan.instance;
            ZNetScene netScene = ZNetScene.instance;
            long sessionId = zdoman != null ? ZDOMan.GetSessionID() : 0L;

            for (int i = AnchoredCustomRaftPieces.Count - 1; i >= 0; i--)
            {
                AnchoredCustomRaftPiece item = AnchoredCustomRaftPieces[i];
                if (item == null || item.ParentShip == null)
                {
                    AnchoredCustomRaftPieces.RemoveAt(i);
                    continue;
                }

                ZDO zdo = zdoman != null ? zdoman.GetZDO(item.ZdoId) : null;
                if (zdo == null || !zdo.IsValid())
                {
                    AnchoredCustomRaftPieces.RemoveAt(i);
                    continue;
                }

                Transform shipTr = item.ParentShip.transform;
                Vector3 worldPos = shipTr.TransformPoint(item.LocalPosition);
                Quaternion worldRot = shipTr.rotation * item.LocalRotation;

                if (!zdo.IsOwner())
                {
                    zdo.SetOwner(sessionId);
                }

                zdo.SetPosition(worldPos);
                zdo.SetRotation(worldRot);

                if (item.RootObject == null && netScene != null)
                {
                    ZNetView found = netScene.FindInstance(zdo);
                    if (found != null)
                    {
                        item.NetView = found;
                        item.RootObject = found.gameObject;
                        WearNTear wnt = item.RootObject.GetComponent<WearNTear>();
                        if (wnt != null)
                        {
                            wnt.m_noSupportWear = true;
                            wnt.m_noRoofWear = true;
                            wnt.m_support = 100f;
                        }

                        item.Body = item.RootObject.GetComponent<Rigidbody>();
                        item.SyncTransform = ConfigureKinematicMountPhysics(item.RootObject, item.Body, disableGravity: true);
                        item.CollisionIgnored = ApplyCollisionIgnoreIfReady(item.ParentShip, item.RootObject);
                        if (!GUIManager.IsHeadless())
                        {
                            ApplyAnchoredCustomRaftPieceVisuals(item.ParentShip, item.TeamId, item.RootObject);
                        }
                    }
                }

                if (item.RootObject != null)
                {
                    if (!item.CollisionIgnored)
                    {
                        item.CollisionIgnored = ApplyCollisionIgnoreIfReady(item.ParentShip, item.RootObject);
                    }

                    EnsureKinematicMountLocked(item.Body, item.SyncTransform, disableGravity: true);
                    item.RootObject.transform.SetPositionAndRotation(worldPos, worldRot);
                }

                if (item.Graph != null &&
                    item.PieceId > 0 &&
                    item.Graph.TryGetNode(item.PieceId, out RaftNode node) &&
                    node != null)
                {
                    node.PosX = worldPos.x;
                    node.PosY = worldPos.y;
                    node.PosZ = worldPos.z;
                }
            }

            for (int t = 1; t <= MaxTeams; t++)
            {
                CheckShipBoundariesAndIntegrity(t, TeamShips[t], TeamShipStates[t]);
            }
        }

        public static bool HasControllingPlayer(int teamId)
        {
            Ship ship = ResolveLiveShipForTeam(teamId);
            return ship != null && ship.HaveControllingPlayer();
        }

        public static void ApplyClientOceanArena(Vector3 oceanCenter, Vector3 redSpawn, Vector3 blueSpawn)
        {
            if (oceanCenter.sqrMagnitude > 0.01f)
            {
                _oceanCenter = new Vector3(
                    oceanCenter.x,
                    oceanCenter.y >= 25f ? oceanCenter.y : OceanSeaLevelY,
                    oceanCenter.z);
            }

            if (redSpawn.sqrMagnitude > 0.01f)
            {
                _syncedRedDeckSpawn = redSpawn;
                _hasSyncedClientArena = true;
            }

            if (blueSpawn.sqrMagnitude > 0.01f)
            {
                _syncedBlueDeckSpawn = blueSpawn;
                _hasSyncedClientArena = true;
            }
        }

        public static void SetAiShipControlInput(int teamId, float steerInput, int sailStage)
        {
            if (!IsValidTeam(teamId))
            {
                return;
            }

            float safeSteer = (float.IsNaN(steerInput) || float.IsInfinity(steerInput)) ? 0f : steerInput;
            TeamAiControls[teamId] = new AiControlState
            {
                Active = true,
                SteerInput = Mathf.Clamp(safeSteer, -1f, 1f),
                SailStage = Mathf.Clamp(sailStage, -1, 2),
                LastUpdatedTime = Time.time
            };
        }

        public static bool TryFireAiBroadsideCatapult(int teamId, bool starboard, Vector3 aimWorldPos)
        {
            if ((!IsDrakkarMatchActive && !IsCoastalSailingActive) || ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return false;
            }

            MountedCatapult chosen = null;
            MountedCatapult fallback = null;

            for (int i = 0; i < MountedCatapults.Count; i++)
            {
                MountedCatapult mount = MountedCatapults[i];
                if (mount == null || mount.TeamId != teamId || mount.Catapult == null || mount.ParentShip == null)
                {
                    continue;
                }

                if (mount.Catapult.m_loadedItem == null || mount.Catapult.m_armAnimTime > 0f)
                {
                    continue;
                }

                bool isStarboard = mount.LocalPosition.x >= 0.05f;
                bool isPort = mount.LocalPosition.x <= -0.05f;

                if ((starboard && isStarboard) || (!starboard && isPort))
                {
                    chosen = mount;
                    break;
                }

                if (fallback == null)
                {
                    fallback = mount;
                }
            }

            MountedCatapult target = chosen ?? fallback;
            if (target == null || target.Catapult == null)
            {
                return false;
            }

            if (aimWorldPos.sqrMagnitude > 0.01f && target.ParentShip != null)
            {
                Vector3 toAim = aimWorldPos - target.Catapult.transform.position;
                toAim.y = 0f;
                if (toAim.sqrMagnitude > 1.0f)
                {
                    Quaternion desiredWorldRot = Quaternion.LookRotation(toAim.normalized, Vector3.up);
                    target.Catapult.transform.rotation = desiredWorldRot;
                    if (target.NetView != null && target.NetView.IsValid())
                    {
                        ZDO zdo = target.NetView.GetZDO();
                        if (zdo != null)
                        {
                            zdo.SetRotation(desiredWorldRot);
                        }
                    }
                }
            }

            target.Catapult.Shoot();
            return true;
        }

        public static bool TryGetShipTransform(int teamId, out Vector3 pos, out Vector3 forward)
        {
            Ship ship = ResolveLiveShipForTeam(teamId);
            if (ship != null)
            {
                pos = ship.transform.position;
                forward = ship.transform.forward;
                return true;
            }

            pos = Vector3.zero;
            forward = Vector3.forward;
            return false;
        }

        public static void RegisterHarpoonWinchServer(int teamA, int teamB, Vector3 hitWorldPos)
        {
            TryRegisterHarpoonWinchServer(teamA, teamB, hitWorldPos);
        }

        public static bool TryRegisterHarpoonWinchServer(int teamA, int teamB, Vector3 hitWorldPos)
        {
            if (!IsDrakkarMatchActive || ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return false;
            }

            if (_winchCooldownRemainingSec > 0f)
            {
                return false;
            }

            if (teamA == teamB || (teamA != RedTeamId && teamA != BlueTeamId) || (teamB != RedTeamId && teamB != BlueTeamId))
            {
                return false;
            }

            FloodBalanceData balance = FloodBalanceConfig.Current;
            if (balance != null && !balance.EnableYardarmGrappleAndHarpoonWinch)
            {
                return false;
            }

            float duration = balance != null && balance.HarpoonWinchDurationSec > 0f
                ? balance.HarpoonWinchDurationSec
                : 10f;

            _winchActive = true;
            _winchTeamA = teamA;
            _winchTeamB = teamB;
            _winchRemainingSec = duration;
            _winchCooldownRemainingSec = HarpoonWinchCooldownSec;
            _activeWinchForce = balance != null && balance.HarpoonWinchForce > 0f
                ? balance.HarpoonWinchForce
                : 18500f;
            _winchHitWorldPos = hitWorldPos;

            if (!GUIManager.IsHeadless())
            {
                FloodSpatialAudioVfx.SpawnLocalEffect("sfx_ship_impact", hitWorldPos, Quaternion.identity, 3.0f);
            }

            BroadcastHazardStateServer();
            return true;
        }

        public static void SyncHazardStateToClientsServer(bool maelstromActive, FloodBalanceData balance)
        {
            if (!IsDrakkarMatchActive || ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return;
            }

            IsMaelstromActive = maelstromActive;
            if (balance != null)
            {
                if (balance.MaelstromRadiusMeters > 1f)
                {
                    _activeMaelstromRadius = balance.MaelstromRadiusMeters;
                }

                if (balance.HarpoonWinchForce > 0f)
                {
                    _activeWinchForce = balance.HarpoonWinchForce;
                }
            }

            BroadcastHazardStateServer();
        }

        public static void DeactivateMaelstromAndWinchServer()
        {
            bool changed = IsMaelstromActive || _winchActive;
            IsMaelstromActive = false;
            _winchActive = false;
            _winchRemainingSec = 0f;
            DestroyWinchLineVisual();

            if (changed && IsDrakkarMatchActive && ZNet.instance != null && ZNet.instance.IsServer())
            {
                BroadcastHazardStateServer();
            }
        }

        public static void GetSyncedHazardParams(
            out bool maelstromActive,
            out float maelstromRadius,
            out bool winchActive,
            out int winchTeamA,
            out int winchTeamB,
            out float winchRemainingSec,
            out float winchForce)
        {
            maelstromActive = IsMaelstromActive;
            maelstromRadius = _activeMaelstromRadius;
            winchActive = _winchActive;
            winchTeamA = _winchTeamA;
            winchTeamB = _winchTeamB;
            winchRemainingSec = _winchRemainingSec;
            winchForce = _activeWinchForce;
        }

        public static void ApplySyncedHazardState(
            bool maelstromActive,
            float maelstromRadius,
            bool winchActive,
            int winchTeamA,
            int winchTeamB,
            float winchRemainingSec,
            float winchForce)
        {
            if (ZNet.instance != null && ZNet.instance.IsServer())
            {
                return;
            }

            IsMaelstromActive = maelstromActive;
            if (maelstromRadius > 1f)
            {
                _activeMaelstromRadius = maelstromRadius;
            }

            _winchActive = winchActive && winchRemainingSec > 0f;
            _winchTeamA = winchTeamA;
            _winchTeamB = winchTeamB;
            _winchRemainingSec = Mathf.Max(0f, winchRemainingSec);
            if (winchForce > 0f)
            {
                _activeWinchForce = winchForce;
            }

            if (!_winchActive)
            {
                DestroyWinchLineVisual();
            }
        }

        public static void TickMaelstromAndWinchServer(
            float dt,
            bool maelstromEnabled,
            float maelstromRadius,
            float eyeRadius,
            float eyeCrushDps,
            float winchForce)
        {
            if (!IsDrakkarMatchActive || ZNet.instance == null || !ZNet.instance.IsServer() || dt <= 0f)
            {
                IsMaelstromActive = false;
                return;
            }

            bool prevMaelstrom = IsMaelstromActive;
            bool prevWinch = _winchActive;

            IsMaelstromActive = maelstromEnabled;
            if (maelstromRadius > 1f)
            {
                _activeMaelstromRadius = maelstromRadius;
            }

            if (winchForce > 0f)
            {
                _activeWinchForce = winchForce;
            }

            if (maelstromEnabled && maelstromRadius > 1f)
            {
                _maelstromSyncAccum += dt;
                bool allowBroadcast = _maelstromSyncAccum >= MaelstromBroadcastIntervalSec;
                if (allowBroadcast)
                {
                    _maelstromSyncAccum = 0f;
                }

                ApplyMaelstromToShipServer(RedTeamId, _redShip, RedShipState, dt, maelstromRadius, eyeRadius, eyeCrushDps, allowBroadcast);
                ApplyMaelstromToShipServer(BlueTeamId, _blueShip, BlueShipState, dt, maelstromRadius, eyeRadius, eyeCrushDps, allowBroadcast);
            }

            if (_winchActive)
            {
                _winchRemainingSec -= dt;
                Ship shipA = ResolveLiveShipForTeam(_winchTeamA);
                Ship shipB = ResolveLiveShipForTeam(_winchTeamB);
                ShipZoneState stateA = GetStateForTeam(_winchTeamA);
                ShipZoneState stateB = GetStateForTeam(_winchTeamB);

                if (_winchRemainingSec <= 0f ||
                    shipA == null || shipB == null ||
                    stateA == null || stateA.IsSunk ||
                    stateB == null || stateB.IsSunk)
                {
                    _winchActive = false;
                    _winchRemainingSec = 0f;
                    DestroyWinchLineVisual();
                }
            }

            if (prevMaelstrom != IsMaelstromActive || prevWinch != _winchActive)
            {
                BroadcastHazardStateServer();
            }
        }

        public static void TickServer(float dt, FloodBalanceData balance)
        {
            if (!IsDrakkarMatchActive || ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return;
            }

            float reloadSec = balance != null && balance.CatapultReloadSec > 0f
                ? balance.CatapultReloadSec
                : 6.0f;
            if (IsSingleFlagshipMode)
            {
                reloadSec = Mathf.Min(reloadSec, 5.0f);
            }

            // Keep mounted Catapults kinematically anchored to their ships (preserving recoil kickback) and auto-reload BombSiege.
            for (int i = MountedCatapults.Count - 1; i >= 0; i--)
            {
                MountedCatapult mount = MountedCatapults[i];
                if (mount == null || mount.Catapult == null || mount.ParentShip == null)
                {
                    MountedCatapults.RemoveAt(i);
                    continue;
                }

                Transform shipTr = mount.ParentShip.transform;
                ComputeCatapultRecoilPose(shipTr, mount.LocalPosition, mount.LocalRotation, mount.RecoilTimer, out Vector3 worldPos, out Quaternion worldRot, mount.PlayerTraverseYawDeg);

                EnsureKinematicMountLocked(mount.Body, mount.SyncTransform, disableGravity: true);

                mount.Catapult.transform.SetPositionAndRotation(worldPos, worldRot);

                if (mount.NetView != null && mount.NetView.IsValid())
                {
                    ZDO zdo = mount.NetView.GetZDO();
                    if (zdo != null)
                    {
                        zdo.SetPosition(worldPos);
                        zdo.SetRotation(worldRot);
                    }
                }

                TickCatapultAutoReload(mount, dt, reloadSec);
            }

            // Keep below-deck Powder Kegs anchored inside their ship hold.
            for (int i = MountedPowderKegs.Count - 1; i >= 0; i--)
            {
                MountedPowderKeg keg = MountedPowderKegs[i];
                if (keg == null || keg.RootObject == null || keg.ParentShip == null)
                {
                    MountedPowderKegs.RemoveAt(i);
                    continue;
                }

                Transform shipTr = keg.ParentShip.transform;
                Vector3 worldPos = shipTr.TransformPoint(keg.LocalPosition);
                Quaternion worldRot = shipTr.rotation * keg.LocalRotation;

                keg.RootObject.transform.SetPositionAndRotation(worldPos, worldRot);
                if (keg.NetView != null && keg.NetView.IsValid())
                {
                    ZDO zdo = keg.NetView.GetZDO();
                    if (zdo != null)
                    {
                        zdo.SetPosition(worldPos);
                        zdo.SetRotation(worldRot);
                    }
                }
            }

            if (_winchCooldownRemainingSec > 0f)
            {
                _winchCooldownRemainingSec = Mathf.Max(0f, _winchCooldownRemainingSec - dt);
            }

            CheckShipBoundariesAndIntegrity(RedTeamId, _redShip, RedShipState);
            CheckShipBoundariesAndIntegrity(BlueTeamId, _blueShip, BlueShipState);

            if (!GUIManager.IsHeadless())
            {
                TickClient(dt);
            }
        }

        public static void TickClient(float dt)
        {
            if (GUIManager.IsHeadless())
            {
                return;
            }

            int frame = Time.frameCount;
            if (_lastClientVisualFrame == frame)
            {
                return;
            }

            _lastClientVisualFrame = frame;

            TryClearSpuriousDeckWetStatus(Player.m_localPlayer);

            bool isServer = ZNet.instance != null && ZNet.instance.IsServer();
            if (!isServer && _winchActive && dt > 0f)
            {
                _winchRemainingSec -= dt;
                if (_winchRemainingSec <= 0f)
                {
                    _winchActive = false;
                    _winchRemainingSec = 0f;
                }
            }

            FloodBalanceData balance = FloodBalanceConfig.Current;
            float maelstromRadius = _activeMaelstromRadius > 1f
                ? _activeMaelstromRadius
                : (balance != null && balance.MaelstromRadiusMeters > 1f ? balance.MaelstromRadiusMeters : 55f);

            bool shouldShowMaelstrom = IsDrakkarMatchActive &&
                                       IsMaelstromActive &&
                                       _oceanCenter.sqrMagnitude > 0.01f;

            if (shouldShowMaelstrom)
            {
                EnsureMaelstromVortexVisual(maelstromRadius);
                UpdateMaelstromSplashRing(dt, maelstromRadius);
            }
            else if (_maelstromVortexRoot != null)
            {
                DestroyMaelstromVortexVisual();
            }

            if (_winchActive)
            {
                Ship shipA = ResolveLiveShipForTeam(_winchTeamA);
                Ship shipB = ResolveLiveShipForTeam(_winchTeamB);
                if (shipA != null && shipB != null)
                {
                    UpdateWinchLineVisual(
                        shipA.transform.TransformPoint(new Vector3(0f, 1.8f, 0f)),
                        shipB.transform.TransformPoint(new Vector3(0f, 1.8f, 0f)));
                }
                else
                {
                    DestroyWinchLineVisual();
                }
            }
            else if (_winchLineObject != null)
            {
                DestroyWinchLineVisual();
            }
        }

        public static void ApplyShipHitServer(
            int shipTeamId,
            Vector3 worldHitPoint,
            float damage,
            string attackerPeerId,
            out bool kegDetonated,
            out bool shipSunk)
        {
            kegDetonated = false;
            shipSunk = false;

            if ((!IsDrakkarMatchActive && !IsCoastalSailingActive) || ZNet.instance == null || !ZNet.instance.IsServer() || damage <= 0f)
            {
                return;
            }

            ShipZoneState state = GetStateForTeam(shipTeamId);
            if (state == null || state.IsSunk)
            {
                return;
            }

            Ship ship = GetShipForTeam(shipTeamId);
            FloodShipZone zone = ClassifyHitZone(shipTeamId, ship, state, worldHitPoint);
            int prevMastStages = state.MastStagesRemaining;

            state.ApplyZoneDamage(zone, damage, out kegDetonated, out shipSunk);
            bool mastSnapped = state.MastStagesRemaining < prevMastStages;

            if (kegDetonated)
            {
                HandlePowderKegDetonationServer(shipTeamId, attackerPeerId, worldHitPoint);
            }

            if (shipSunk)
            {
                HandleShipSunkServer(shipTeamId, attackerPeerId);
            }

            BroadcastShipStateWithMetadata(state, ship, mastSnapped);
        }

        public static bool TryCompletePlankRepairServer(int teamId, FloodBalanceData balance)
        {
            if ((!IsDrakkarMatchActive && !IsCoastalSailingActive) || ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return false;
            }

            ShipZoneState state = GetStateForTeam(teamId);
            if (state == null || state.IsSunk || state.HullHp <= 0f)
            {
                return false;
            }

            float hullFrac = balance != null && balance.PlankRepairHullFraction > 0f
                ? balance.PlankRepairHullFraction
                : 0.12f;
            float rudderFrac = balance != null && balance.PlankRepairRudderFraction > 0f
                ? balance.PlankRepairRudderFraction
                : 0.20f;
            if (IsSingleFlagshipMode)
            {
                hullFrac = Mathf.Max(hullFrac, 0.14f);
                rudderFrac = Mathf.Max(rudderFrac, 0.25f);
            }

            state.ApplyPlankRepair(hullFrac, rudderFrac);

            BroadcastShipStateWithMetadata(state, GetShipForTeam(teamId), mastSnapped: false);
            return true;
        }

        public static Vector3 GetTeamDeckSpawn(int teamId)
        {
            int effectiveTeam = IsSingleFlagshipMode ? RedTeamId : teamId;
            FloodShipClass shipClass = GetTeamShipClass(effectiveTeam);
            Vector3 deckLocalOffset = GetDeckSpawnLocalOffset(shipClass);
            Ship ship = ResolveLiveShipForTeam(effectiveTeam);
            if (ship != null)
            {
                return ship.transform.TransformPoint(deckLocalOffset);
            }

            if (_hasSyncedClientArena)
            {
                if (effectiveTeam == RedTeamId && _syncedRedDeckSpawn.sqrMagnitude > 0.01f)
                {
                    return _syncedRedDeckSpawn;
                }

                if (effectiveTeam == BlueTeamId && _syncedBlueDeckSpawn.sqrMagnitude > 0.01f)
                {
                    return _syncedBlueDeckSpawn;
                }
            }

            if (IsSingleFlagshipMode)
            {
                return new Vector3(_oceanCenter.x, OceanSeaLevelY + deckLocalOffset.y, _oceanCenter.z);
            }

            float offsetX = effectiveTeam == RedTeamId ? -FleetHalfSeparationMeters : FleetHalfSeparationMeters;
            return new Vector3(_oceanCenter.x + offsetX, OceanSeaLevelY + deckLocalOffset.y, _oceanCenter.z);
        }

        public static void ApplySyncedZoneState(ShipZoneState state)
        {
            if (state == null)
            {
                return;
            }

            bool isDrakkarOrArmada =
                FloodDamageFirewall.IsMatchActive &&
                (FloodDamageFirewall.ActiveMode == FloodGameMode.DrakkarWars ||
                 FloodDamageFirewall.ActiveMode == FloodGameMode.RagnarokArmada);
            bool isCoastalFlood = !isDrakkarOrArmada &&
                                  (FloodDamageFirewall.IsMatchActive ||
                                   FloodBasinManager.IsCoastalOceanMode ||
                                   state.ShipClass == FloodShipClass.Raft ||
                                   state.ShipClass == FloodShipClass.Longship ||
                                   state.TeamId > BlueTeamId);

            if (!isCoastalFlood)
            {
                _activeShipClass = state.ShipClass;
            }

            if (state.OceanCenterX != 0f || state.OceanCenterZ != 0f)
            {
                _oceanCenter = new Vector3(
                    state.OceanCenterX,
                    state.OceanCenterY >= 25f ? state.OceanCenterY : OceanSeaLevelY,
                    state.OceanCenterZ);
            }

            if (state.ShipPosX != 0f || state.ShipPosZ != 0f)
            {
                Vector3 deckOffset = GetDeckSpawnLocalOffset(state.ShipClass);
                Vector3 deckPos = new Vector3(state.ShipPosX, state.ShipPosY + deckOffset.y, state.ShipPosZ);
                if (state.TeamId == RedTeamId)
                {
                    _syncedRedDeckSpawn = deckPos;
                    _hasSyncedClientArena = true;
                }
                else if (state.TeamId == BlueTeamId)
                {
                    _syncedBlueDeckSpawn = deckPos;
                    _hasSyncedClientArena = true;
                }
            }

            if (IsValidTeam(state.TeamId))
            {
                ShipZoneState prevState = GetStateForTeam(state.TeamId);
                bool wasSunk = prevState != null && prevState.IsSunk;

                if (!wasSunk &&
                    state.IsSunk &&
                    !GUIManager.IsHeadless() &&
                    (ZNet.instance == null || !ZNet.instance.IsServer()))
                {
                    Ship liveShip = ResolveLiveShipForTeam(state.TeamId);
                    Vector3 sinkPos = liveShip != null
                        ? liveShip.transform.position
                        : new Vector3(state.ShipPosX, state.ShipPosY, state.ShipPosZ);
                    Quaternion sinkRot = liveShip != null
                        ? liveShip.transform.rotation
                        : Quaternion.identity;
                    bool useBargeHull = liveShip != null &&
                                        liveShip.transform.Find(FloodCustomModelBuilder.VikingBargeHullObjectName) != null;
                    FloodSpatialAudioVfx.PlayShipCapsizeSinkAnimation(
                        ZNetScene.instance,
                        state.ShipClass,
                        sinkPos,
                        sinkRot,
                        useBargeHull);
                }

                SetStateForTeam(state.TeamId, state);
                TeamShipClasses[state.TeamId] = state.ShipClass;
                if (isCoastalFlood)
                {
                    TeamHasShipwrightHull[state.TeamId] = !state.IsSunk && state.ShipClass != FloodShipClass.Raft;
                    IsCoastalSailingActive = true;
                    FloodBasinManager.ClearTeamBuildBayCornerLanterns(state.TeamId);
                }
                else if (state.TeamId == RedTeamId || state.TeamId == BlueTeamId)
                {
                    IsDrakkarMatchActive = true;
                }
            }

            if (state.MastSnapped && !GUIManager.IsHeadless())
            {
                Ship liveShip = ResolveLiveShipForTeam(state.TeamId);
                Vector3 mastWorldPos = liveShip != null
                    ? liveShip.transform.TransformPoint(new Vector3(0f, 4.2f, 0f))
                    : new Vector3(state.ShipPosX, state.ShipPosY + 4.2f, state.ShipPosZ);
                FloodSpatialAudioVfx.PlayDrakkarMastSnap(mastWorldPos);
            }
        }

        public static void CleanupFleetServer()
        {
            for (int i = MountedCatapults.Count - 1; i >= 0; i--)
            {
                MountedCatapult mount = MountedCatapults[i];
                if (mount != null && mount.Catapult != null)
                {
                    DestroyNetworkedObject(mount.Catapult.gameObject, mount.NetView);
                }
            }

            MountedCatapults.Clear();

            for (int i = MountedPowderKegs.Count - 1; i >= 0; i--)
            {
                MountedPowderKeg keg = MountedPowderKegs[i];
                if (keg != null && keg.RootObject != null)
                {
                    DestroyNetworkedObject(keg.RootObject, keg.NetView);
                }
            }

            MountedPowderKegs.Clear();

            for (int i = MountedDeckPieces.Count - 1; i >= 0; i--)
            {
                MountedDeckPiece mount = MountedDeckPieces[i];
                if (mount != null && mount.RootObject != null)
                {
                    DestroyNetworkedObject(mount.RootObject, mount.NetView);
                }
            }

            MountedDeckPieces.Clear();
            AnchoredCustomRaftPieces.Clear();
            ClientCachedMounts.Clear();
            SuppressedWardShieldIds.Clear();
            _superstructureInitializedShipIds.Clear();
            FloodCustomModelBuilder.ClearHiddenRaftChassisCache();

            if (_redYardarmAnchor != null)
            {
                UnityEngine.Object.Destroy(_redYardarmAnchor);
                _redYardarmAnchor = null;
            }
            _redYardarmGrapplePoint = null;

            if (_blueYardarmAnchor != null)
            {
                UnityEngine.Object.Destroy(_blueYardarmAnchor);
                _blueYardarmAnchor = null;
            }
            _blueYardarmGrapplePoint = null;

            for (int t = 1; t <= MaxTeams; t++)
            {
                Ship s = TeamShips[t];
                if (s != null)
                {
                    DestroyDrakkarDeckTorchesOnShip(s);
                    DestroyNetworkedObject(s.gameObject, s.m_nview);
                }

                TeamShips[t] = null;
                TeamShipStates[t] = null;
                TeamAiControls[t] = default;
                TeamShipClasses[t] = FloodShipClass.Drakkar;
                TeamHasShipwrightHull[t] = false;
                TeamHasBarrelRaft[t] = false;
            }

            _redShip = null;
            _blueShip = null;

            DisposeSharedAssets();

            _winchActive = false;
            _winchTeamA = 0;
            _winchTeamB = 0;
            _winchRemainingSec = 0f;
            _winchCooldownRemainingSec = 0f;
            _activeMaelstromRadius = 55f;
            _activeWinchForce = 18500f;
            _hasSyncedClientArena = false;
            _syncedRedDeckSpawn = Vector3.zero;
            _syncedBlueDeckSpawn = Vector3.zero;
            _nextClientMountScanTime = 0f;

            RedShipState = null;
            BlueShipState = null;
            IsDrakkarMatchActive = false;
            IsCoastalSailingActive = false;
            IsSingleFlagshipMode = false;
            IsMaelstromActive = false;
        }

        public static void ResetClientState()
        {
            DisposeSharedAssets();
            FloodCustomModelBuilder.ClearHiddenRaftChassisCache();
            ClientCachedMounts.Clear();
            MountedDeckPieces.Clear();
            AnchoredCustomRaftPieces.Clear();
            SuppressedWardShieldIds.Clear();

            if (_redYardarmAnchor != null)
            {
                UnityEngine.Object.Destroy(_redYardarmAnchor);
                _redYardarmAnchor = null;
            }
            _redYardarmGrapplePoint = null;

            if (_blueYardarmAnchor != null)
            {
                UnityEngine.Object.Destroy(_blueYardarmAnchor);
                _blueYardarmAnchor = null;
            }
            _blueYardarmGrapplePoint = null;

            for (int t = 1; t <= MaxTeams; t++)
            {
                Ship s = TeamShips[t];
                if (s != null)
                {
                    DestroyDrakkarDeckTorchesOnShip(s);
                }

                TeamShips[t] = null;
                TeamShipStates[t] = null;
                TeamAiControls[t] = default;
                TeamShipClasses[t] = FloodShipClass.Drakkar;
                TeamHasShipwrightHull[t] = false;
                TeamHasBarrelRaft[t] = false;
            }

            _redShip = null;
            _blueShip = null;
            _winchActive = false;
            _winchTeamA = 0;
            _winchTeamB = 0;
            _winchRemainingSec = 0f;
            _winchCooldownRemainingSec = 0f;
            _hasSyncedClientArena = false;
            _syncedRedDeckSpawn = Vector3.zero;
            _syncedBlueDeckSpawn = Vector3.zero;
            _nextClientMountScanTime = 0f;
            RedShipState = null;
            BlueShipState = null;
            IsDrakkarMatchActive = false;
            IsCoastalSailingActive = false;
            IsSingleFlagshipMode = false;
            IsMaelstromActive = false;
        }

        // -----------------------------------------------------------------
        // Harmony Patch 1 — Ship.UpdateControlls(float dt)
        // Verified Valheim 1.0 spelling: UpdateControlls (double 'l').
        // -----------------------------------------------------------------

        [HarmonyPatch(typeof(Ship), nameof(Ship.UpdateControlls), new[] { typeof(float) })]
        [HarmonyPrefix]
        private static void Ship_UpdateControlls_Prefix(Ship __instance, float dt)
        {
            ApplyShipZoneMobilityPenalties(__instance);
        }

        [HarmonyPatch(typeof(Ship), nameof(Ship.UpdateControlls), new[] { typeof(float) })]
        [HarmonyPostfix]
        private static void Ship_UpdateControlls_Postfix(Ship __instance, float dt)
        {
            ApplyShipZoneMobilityPenalties(__instance);
        }

        // -----------------------------------------------------------------
        // Harmony Patch 2 — Ship.CustomFixedUpdate(float fixedDeltaTime)
        // Runs on BOTH server and clients: anchors mounted Catapults, Powder Kegs,
        // and Yardarm GrapplingPoints; enforces 260m boundary & AI rudder/sail on ZDO owner.
        // -----------------------------------------------------------------

        [HarmonyPatch(typeof(Ship), nameof(Ship.CustomFixedUpdate), new[] { typeof(float) })]
        [HarmonyPostfix]
        private static void Ship_CustomFixedUpdate_Postfix(Ship __instance, float fixedDeltaTime)
        {
            if ((!IsDrakkarMatchActive && !IsCoastalSailingActive) ||
                __instance == null ||
                __instance.m_nview == null ||
                !__instance.m_nview.IsValid())
            {
                return;
            }

            ZDO zdo = __instance.m_nview.GetZDO();
            if (zdo == null)
            {
                return;
            }

            int shipTeam = zdo.GetInt(FloodZdoKeys.ShipTeam, 0);
            if (!IsValidTeam(shipTeam))
            {
                return;
            }

            // Cache replicated ship references on clients as well as server.
            if (TeamShips[shipTeam] == null)
            {
                SetShipForTeam(shipTeam, __instance);
            }

            // Ensure every custom sailing Raft carries the Viking barge superstructure + billowing square sail,
            // and every Karve/Longship carries zero-ZDO painted Viking round gunwale shields on host & remote clients.
            if (!GUIManager.IsHeadless())
            {
                EnsureShipVisualSuperstructure(__instance, shipTeam);
            }

            bool isServer = ZNet.instance != null && ZNet.instance.IsServer();
            Transform shipTr = __instance.transform;

            // Anchor Catapults, Powder Kegs, Shipwright deck mounts, and custom Hammer raft pieces.
            if (isServer)
            {
                SnapServerMountsToShip(shipTeam, __instance, shipTr, fixedDeltaTime);
            }
            else
            {
                SnapClientCachedMountsToShip(shipTeam, __instance, shipTr, fixedDeltaTime);
            }

            // Keep Track 4 Yardarm GrapplingPoint synced to ship mast crossbeam in Drakkar modes.
            if (IsDrakkarMatchActive && (shipTeam == RedTeamId || shipTeam == BlueTeamId))
            {
                FloodBalanceData balance = FloodBalanceConfig.Current;
                SyncYardarmAnchorToShip(shipTeam, __instance, balance);
            }

            // Enforce upright roll stabilization, water-floor guard, drift boundary, AI helmsman, and Maelstrom/Winch on ZDO owner.
            if (__instance.m_nview.IsOwner())
            {
                ShipZoneState ownedState = GetStateForTeam(shipTeam);
                bool shipSunk = ownedState != null && ownedState.IsSunk;
                Rigidbody shipBody = __instance.m_body;

                if (!shipSunk)
                {
                    // Guard freshly spawned ocean ships against plunging below Y=30m before WaterVolume streams in.
                    if (shipTr.position.y < OceanSeaLevelY - 0.8f)
                    {
                        Vector3 clampedPos = new Vector3(shipTr.position.x, OceanSeaLevelY, shipTr.position.z);
                        shipTr.position = clampedPos;
                        if (shipBody != null)
                        {
                            shipBody.position = clampedPos;
                            if (!shipBody.isKinematic && shipBody.linearVelocity.y < 0f)
                            {
                                shipBody.linearVelocity = new Vector3(shipBody.linearVelocity.x, 0f, shipBody.linearVelocity.z);
                            }
                        }
                    }

                    // Gentle roll/pitch righting torque & damping whenever tilt > 16 deg so ships never capsize until sunk.
                    float tiltDeg = Vector3.Angle(shipTr.up, Vector3.up);
                    if (tiltDeg > 16f)
                    {
                        Quaternion uprightRot = Quaternion.Euler(0f, shipTr.eulerAngles.y, 0f);
                        float blend = Mathf.Clamp01(fixedDeltaTime * (tiltDeg > 35f ? 8f : 4f));
                        Quaternion stabilized = Quaternion.Slerp(shipTr.rotation, uprightRot, blend);
                        shipTr.rotation = stabilized;
                        if (shipBody != null)
                        {
                            shipBody.rotation = stabilized;
                            if (!shipBody.isKinematic)
                            {
                                Vector3 angVel = shipBody.angularVelocity;
                                shipBody.angularVelocity = new Vector3(angVel.x * 0.65f, angVel.y, angVel.z * 0.65f);
                            }
                        }
                    }
                }

                EnforceOwnerDriftBoundary(__instance);
                ApplyAiHelmsmanControlsIfOwner(shipTeam, __instance);
                if (IsDrakkarMatchActive)
                {
                    ApplyOwnerMaelstromAndWinchForces(shipTeam, __instance);
                }
            }

            if (!GUIManager.IsHeadless())
            {
                TickClient(fixedDeltaTime);
            }
        }

        // -----------------------------------------------------------------
        // Harmony Patch 3 — Catapult.ShootProjectile()
        // Tags spawned projectiles with FloodCatapultProjectileTag for self-hull immunity.
        // -----------------------------------------------------------------

        [HarmonyPatch(typeof(Catapult), nameof(Catapult.ShootProjectile), new Type[0])]
        [HarmonyPostfix]
        private static void Catapult_ShootProjectile_Postfix(Catapult __instance)
        {
            if ((!IsDrakkarMatchActive && !IsCoastalSailingActive) ||
                __instance == null ||
                __instance.m_nview == null ||
                !__instance.m_nview.IsValid())
            {
                return;
            }

            ZDO zdo = __instance.m_nview.GetZDO();
            if (zdo == null)
            {
                return;
            }

            int shipTeam = zdo.GetInt(FloodZdoKeys.ShipTeam, 0);
            if (!IsValidTeam(shipTeam))
            {
                return;
            }

            Projectile spawned = __instance.m_lastProjectile;
            if (spawned != null)
            {
                TagCatapultProjectile(spawned, shipTeam);
                return;
            }

            // Defensive fallback if m_lastProjectile was cleared before postfix.
            Vector3 origin = __instance.m_shootPoint != null
                ? __instance.m_shootPoint.position
                : __instance.transform.position;

            Projectile[] projectiles = UnityEngine.Object.FindObjectsByType<Projectile>(FindObjectsSortMode.None);
            for (int i = 0; i < projectiles.Length; i++)
            {
                Projectile candidate = projectiles[i];
                if (candidate == null || candidate.GetComponent<FloodCatapultProjectileTag>() != null)
                {
                    continue;
                }

                if ((candidate.transform.position - origin).sqrMagnitude <= 20.25f)
                {
                    TagCatapultProjectile(candidate, shipTeam);
                }
            }
        }

        // -----------------------------------------------------------------
        // Harmony Patch 4 — Catapult.RPC_Shoot(long sender)
        // Kicks mounted Catapult carriage backward 0.55m with 4-deg muzzle hop over 0.55s,
        // spawns zero-ZDO smoke/muzzle flash, and applies broadside hull heel roll on ship owner.
        // -----------------------------------------------------------------

        [HarmonyPatch(typeof(Catapult), nameof(Catapult.RPC_Shoot), new[] { typeof(long) })]
        [HarmonyPostfix]
        private static void Catapult_RPC_Shoot_Postfix(Catapult __instance, long sender)
        {
            if ((!IsDrakkarMatchActive && !IsCoastalSailingActive) ||
                __instance == null ||
                __instance.m_nview == null ||
                !__instance.m_nview.IsValid())
            {
                return;
            }

            ZDO zdo = __instance.m_nview.GetZDO();
            if (zdo == null || !zdo.GetBool(FloodZdoKeys.ShipCatapult, false))
            {
                return;
            }

            int shipTeam = zdo.GetInt(FloodZdoKeys.ShipTeam, 0);
            if (!IsValidTeam(shipTeam))
            {
                return;
            }

            Ship parentShip = null;

            // Server-tracked mounted catapult recoil kickback
            for (int i = 0; i < MountedCatapults.Count; i++)
            {
                MountedCatapult mount = MountedCatapults[i];
                if (mount != null && mount.Catapult == __instance)
                {
                    mount.RecoilTimer = CatapultRecoilDurationSec;
                    parentShip = mount.ParentShip;
                    break;
                }
            }

            // Client-tracked mounted catapult recoil kickback
            bool matchedClient = false;
            for (int i = 0; i < ClientCachedMounts.Count; i++)
            {
                ClientCachedMount cached = ClientCachedMounts[i];
                if (cached != null && !cached.IsPowderKeg &&
                    (cached.Catapult == __instance || cached.NetView == __instance.m_nview))
                {
                    cached.RecoilTimer = CatapultRecoilDurationSec;
                    matchedClient = true;
                    break;
                }
            }

            if (!matchedClient && (ZNet.instance == null || !ZNet.instance.IsServer()))
            {
                DiscoverClientMounts();
                for (int i = 0; i < ClientCachedMounts.Count; i++)
                {
                    ClientCachedMount cached = ClientCachedMounts[i];
                    if (cached != null && !cached.IsPowderKeg &&
                        (cached.Catapult == __instance || cached.NetView == __instance.m_nview))
                    {
                        cached.RecoilTimer = CatapultRecoilDurationSec;
                        break;
                    }
                }
            }

            Transform shootTr = __instance.m_shootPoint != null ? __instance.m_shootPoint : __instance.transform;
            Vector3 shootPos = __instance.m_shootPoint != null
                ? __instance.m_shootPoint.position
                : __instance.transform.position + (Vector3.up * 1.1f) + (__instance.transform.forward * 0.6f);
            Vector3 worldMuzzleDir = shootTr.forward;
            if (worldMuzzleDir.sqrMagnitude < 0.0001f)
            {
                worldMuzzleDir = __instance.transform.forward;
            }
            else
            {
                worldMuzzleDir.Normalize();
            }

            // Zero-ZDO muzzle flash & powder smoke puff on non-headless peers
            if (!GUIManager.IsHeadless())
            {
                FloodSpatialAudioVfx.SpawnFirstExistingEffect(
                    CatapultMuzzleVfxCandidates,
                    shootPos,
                    Quaternion.LookRotation(worldMuzzleDir, Vector3.up),
                    1.5f);
            }

            // Broadside hull heel roll impulse on the authoritative Ship ZDO owner
            if (parentShip == null)
            {
                parentShip = ResolveLiveShipForTeam(shipTeam);
            }

            if (parentShip != null &&
                parentShip.m_nview != null &&
                parentShip.m_nview.IsValid() &&
                parentShip.m_nview.IsOwner() &&
                parentShip.m_body != null &&
                !parentShip.m_body.isKinematic)
            {
                parentShip.m_body.AddForceAtPosition(
                    (-worldMuzzleDir * 1400f) + (Vector3.down * 600f),
                    shootPos,
                    ForceMode.Impulse);
            }
        }

        // -----------------------------------------------------------------
        // Harmony Patch 5 & 6 — Suppress vanilla Ashlands ShieldDomeImageEffect
        // neon-cyan water-intersection ribbon & m_shieldDome for ValheimFlood wards
        // while keeping ShieldGenerator projectile blocking 100% intact.
        // -----------------------------------------------------------------

        [HarmonyPatch(
            typeof(SEMan),
            nameof(SEMan.AddStatusEffect),
            new[] { typeof(int), typeof(bool), typeof(int), typeof(float), typeof(short) })]
        [HarmonyPrefix]
        private static bool SEMan_AddStatusEffect_Hash_Prefix(
            SEMan __instance,
            int nameHash,
            ref StatusEffect __result)
        {
            if (nameHash == WetStatusHash &&
                __instance != null &&
                __instance.m_character is Player player &&
                player == Player.m_localPlayer &&
                ShouldKeepDryDrakkarDeck(player))
            {
                __result = null;
                return false;
            }

            return true;
        }

        [HarmonyPatch(
            typeof(SEMan),
            nameof(SEMan.AddStatusEffect),
            new[] { typeof(StatusEffect), typeof(bool), typeof(int), typeof(float), typeof(short) })]
        [HarmonyPrefix]
        private static bool SEMan_AddStatusEffect_Object_Prefix(
            SEMan __instance,
            StatusEffect statusEffect,
            ref StatusEffect __result)
        {
            if (statusEffect != null &&
                __instance != null &&
                __instance.m_character is Player player &&
                player == Player.m_localPlayer &&
                (statusEffect.NameHash() == WetStatusHash ||
                 string.Equals(statusEffect.name, "Wet", StringComparison.OrdinalIgnoreCase)) &&
                ShouldKeepDryDrakkarDeck(player))
            {
                __result = null;
                return false;
            }

            return true;
        }

        [HarmonyPatch(
            typeof(ShieldDomeImageEffect),
            nameof(ShieldDomeImageEffect.SetShieldData),
            new[] { typeof(ShieldGenerator), typeof(Vector3), typeof(float), typeof(float), typeof(float) })]
        [HarmonyPrefix]
        private static bool ShieldDomeImageEffect_SetShieldData_Prefix(
            ShieldDomeImageEffect __instance,
            ShieldGenerator shield)
        {
            if (!IsSuppressedFloodWardShield(shield))
            {
                return true;
            }

            if (__instance != null && shield != null)
            {
                __instance.RemoveShield(shield);
            }

            return false;
        }

        [HarmonyPatch(typeof(ShieldGenerator), nameof(ShieldGenerator.UpdateShield), new Type[0])]
        [HarmonyPostfix]
        private static void ShieldGenerator_UpdateShield_Postfix(ShieldGenerator __instance)
        {
            if (GUIManager.IsHeadless() || !IsSuppressedFloodWardShield(__instance))
            {
                return;
            }

            SuppressVanillaShieldGeneratorComponents(__instance);
        }

        private static void ComputeCatapultRecoilPose(
            Transform shipTr,
            Vector3 localPos,
            Quaternion localRot,
            float recoilTimer,
            out Vector3 worldPos,
            out Quaternion worldRot,
            float traverseYawDeg = 0f)
        {
            Quaternion aimedLocalRot = Mathf.Abs(traverseYawDeg) > 0.01f
                ? localRot * Quaternion.Euler(0f, Mathf.Clamp(traverseYawDeg, -22.0f, 22.0f), 0f)
                : localRot;

            if (recoilTimer <= 0.0001f)
            {
                worldPos = shipTr.TransformPoint(localPos);
                worldRot = shipTr.rotation * aimedLocalRot;
                return;
            }

            float elapsed = Mathf.Clamp(CatapultRecoilDurationSec - recoilTimer, 0f, CatapultRecoilDurationSec);
            const float kickPeakSec = 0.09f;
            float factor;
            if (elapsed < kickPeakSec)
            {
                factor = Mathf.Clamp01(elapsed / kickPeakSec);
            }
            else
            {
                float returnT = Mathf.Clamp01((elapsed - kickPeakSec) / (CatapultRecoilDurationSec - kickPeakSec));
                factor = (1f - returnT) * (1f - returnT);
            }

            Vector3 kickLocal = aimedLocalRot * new Vector3(0f, 0f, -CatapultRecoilDistanceMeters * factor);
            Quaternion hopLocal = Quaternion.Euler(-CatapultMuzzleHopDegrees * factor, 0f, 0f);
            worldPos = shipTr.TransformPoint(localPos + kickLocal);
            worldRot = shipTr.rotation * (aimedLocalRot * hopLocal);
        }

        private static float UpdateCatapultPlayerCameraTraverse(
            Ship parentShip,
            Vector3 localPos,
            Quaternion localRot,
            int teamId,
            float currentTraverseDeg,
            float dt)
        {
            if (GUIManager.IsHeadless() || parentShip == null || Player.m_localPlayer == null || Player.m_localPlayer.IsDead())
            {
                return currentTraverseDeg;
            }

            int localTeam = FloodStateMachine.LocalTeamId > 0
                ? FloodStateMachine.LocalTeamId
                : (FloodBuildAndShopService.LocalTeamId > 0 ? FloodBuildAndShopService.LocalTeamId : 1);
            if (teamId > 0 && localTeam > 0 && teamId != localTeam && !IsSingleFlagshipMode)
            {
                return currentTraverseDeg;
            }

            Vector3 catWorldPos = parentShip.transform.TransformPoint(localPos);
            Vector3 toPlayer = Player.m_localPlayer.transform.position - catWorldPos;
            if (toPlayer.sqrMagnitude > 3.8f * 3.8f)
            {
                return Mathf.MoveTowards(currentTraverseDeg, 0f, 25f * dt);
            }

            Vector3 lookDir = Player.m_localPlayer.GetLookDir();
            lookDir.y = 0f;
            if (lookDir.sqrMagnitude < 0.001f)
            {
                return currentTraverseDeg;
            }

            Vector3 baseForward = (parentShip.transform.rotation * localRot) * Vector3.forward;
            baseForward.y = 0f;
            if (baseForward.sqrMagnitude < 0.001f)
            {
                return currentTraverseDeg;
            }

            float signedAngle = Vector3.SignedAngle(baseForward.normalized, lookDir.normalized, Vector3.up);
            // Only traverse while the player is generally facing the catapult's broadside hemisphere.
            if (Mathf.Abs(signedAngle) > 85f)
            {
                return currentTraverseDeg;
            }

            float targetYaw = Mathf.Clamp(signedAngle, -22.0f, 22.0f);
            return Mathf.MoveTowards(currentTraverseDeg, targetYaw, 65f * dt);
        }

        [HarmonyPatch(typeof(Switch), nameof(Switch.GetHoverText), new Type[0])]
        [HarmonyPostfix]
        private static void Switch_GetHoverText_Postfix(Switch __instance, ref string __result)
        {
            if (GUIManager.IsHeadless() ||
                (!IsDrakkarMatchActive && !IsCoastalSailingActive) ||
                __instance == null)
            {
                return;
            }

            FloodCatapultOverlayHoverable overlay = __instance.GetComponentInParent<FloodCatapultOverlayHoverable>();
            if (overlay != null)
            {
                __result = overlay.GetHoverText();
            }
        }

        private static void TagCatapultProjectile(Projectile proj, int shipTeam)
        {
            if (proj == null || shipTeam <= 0)
            {
                return;
            }

            FloodCatapultProjectileTag tag = proj.GetComponent<FloodCatapultProjectileTag>();
            if (tag == null)
            {
                tag = proj.gameObject.AddComponent<FloodCatapultProjectileTag>();
            }

            tag.SourceShipTeam = shipTeam;
        }

        private static void ApplyShipZoneMobilityPenalties(Ship ship)
        {
            if ((!IsDrakkarMatchActive && !IsCoastalSailingActive) ||
                ship == null ||
                ship.m_nview == null ||
                !ship.m_nview.IsValid())
            {
                return;
            }

            ZDO zdo = ship.m_nview.GetZDO();
            if (zdo == null)
            {
                return;
            }

            int shipTeam = zdo.GetInt(FloodZdoKeys.ShipTeam, 0);
            if (!IsValidTeam(shipTeam))
            {
                return;
            }

            ShipZoneState state = GetStateForTeam(shipTeam);
            if (state == null)
            {
                return;
            }

            // Mast Stage speed cap: Stage 1 destroyed -> Half max; Stage 2 destroyed -> Slow max.
            int maxSpeedStage = state.GetMaxAllowedSpeedStage();
            if (maxSpeedStage <= 0)
            {
                if (ship.m_speed == Ship.Speed.Full || ship.m_speed == Ship.Speed.Half)
                {
                    ship.m_speed = Ship.Speed.Slow;
                }
            }
            else if (maxSpeedStage == 1)
            {
                if (ship.m_speed == Ship.Speed.Full)
                {
                    ship.m_speed = Ship.Speed.Half;
                }
            }

            // Rudder integrity turn-rate cap: <50% -> 0.5x steering, 0% -> 0.25x steering.
            float rudderCap = state.GetRudderMultiplier();
            if (rudderCap < 1.0f)
            {
                ship.m_rudderValue = Mathf.Clamp(ship.m_rudderValue, -rudderCap, rudderCap);
                ship.m_rudder = Mathf.Clamp(ship.m_rudder, -rudderCap, rudderCap);
            }
        }

        private static void SnapServerMountsToShip(int shipTeam, Ship ship, Transform shipTr, float dt)
        {
            for (int i = 0; i < MountedCatapults.Count; i++)
            {
                MountedCatapult mount = MountedCatapults[i];
                if (mount == null || mount.TeamId != shipTeam || mount.Catapult == null)
                {
                    continue;
                }

                if (!mount.CollisionIgnored)
                {
                    mount.CollisionIgnored = ApplyCollisionIgnoreIfReady(ship, mount.Catapult.gameObject);
                }

                if (mount.RecoilTimer > 0f && dt > 0f)
                {
                    mount.RecoilTimer = Mathf.Max(0f, mount.RecoilTimer - dt);
                }

                mount.PlayerTraverseYawDeg = UpdateCatapultPlayerCameraTraverse(
                    ship,
                    mount.LocalPosition,
                    mount.LocalRotation,
                    mount.TeamId,
                    mount.PlayerTraverseYawDeg,
                    dt);

                ComputeCatapultRecoilPose(shipTr, mount.LocalPosition, mount.LocalRotation, mount.RecoilTimer, out Vector3 worldPos, out Quaternion worldRot, mount.PlayerTraverseYawDeg);
                EnsureKinematicMountLocked(mount.Body, mount.SyncTransform, disableGravity: true);

                mount.Catapult.transform.SetPositionAndRotation(worldPos, worldRot);
            }

            for (int i = 0; i < MountedPowderKegs.Count; i++)
            {
                MountedPowderKeg keg = MountedPowderKegs[i];
                if (keg == null || keg.TeamId != shipTeam || keg.RootObject == null)
                {
                    continue;
                }

                if (!keg.CollisionIgnored)
                {
                    keg.CollisionIgnored = ApplyCollisionIgnoreIfReady(ship, keg.RootObject);
                }

                Vector3 worldPos = shipTr.TransformPoint(keg.LocalPosition);
                Quaternion worldRot = shipTr.rotation * keg.LocalRotation;
                keg.RootObject.transform.SetPositionAndRotation(worldPos, worldRot);
            }

            for (int i = 0; i < MountedDeckPieces.Count; i++)
            {
                MountedDeckPiece deckPiece = MountedDeckPieces[i];
                if (deckPiece == null || deckPiece.TeamId != shipTeam || deckPiece.RootObject == null)
                {
                    continue;
                }

                if (!deckPiece.CollisionIgnored)
                {
                    deckPiece.CollisionIgnored = ApplyCollisionIgnoreIfReady(ship, deckPiece.RootObject);
                }

                Vector3 worldPos = shipTr.TransformPoint(deckPiece.LocalPosition);
                Quaternion worldRot = shipTr.rotation * deckPiece.LocalRotation;
                EnsureKinematicMountLocked(deckPiece.Body, deckPiece.SyncTransform, disableGravity: true);
                deckPiece.RootObject.transform.SetPositionAndRotation(worldPos, worldRot);
            }

            if (AnchoredCustomRaftPieces.Count == 0)
            {
                return;
            }

            bool hasBargeHull = !GUIManager.IsHeadless() &&
                                ship != null &&
                                ship.transform.Find(FloodCustomModelBuilder.VikingBargeHullObjectName) != null;

            for (int i = 0; i < AnchoredCustomRaftPieces.Count; i++)
            {
                AnchoredCustomRaftPiece raftPiece = AnchoredCustomRaftPieces[i];
                if (raftPiece == null || raftPiece.TeamId != shipTeam || raftPiece.RootObject == null)
                {
                    continue;
                }

                if (!raftPiece.CollisionIgnored)
                {
                    raftPiece.CollisionIgnored = ApplyCollisionIgnoreIfReady(ship, raftPiece.RootObject);
                }

                if (hasBargeHull &&
                    FloodShipwrightMath.ShouldHideOverlappingStarterDeckPlank(raftPiece.RootObject.name, raftPiece.LocalPosition.y))
                {
                    if (raftPiece.CachedRenderers == null)
                    {
                        raftPiece.CachedRenderers = raftPiece.RootObject.GetComponentsInChildren<Renderer>(true);
                    }

                    Renderer[] cached = raftPiece.CachedRenderers;
                    Transform pieceRoot = raftPiece.RootObject.transform;
                    if (cached != null)
                    {
                        for (int rIdx = 0; rIdx < cached.Length; rIdx++)
                        {
                            Renderer r = cached[rIdx];
                            if (r != null && r.enabled && !IsInsideFloodVisualHierarchy(r.transform, pieceRoot))
                            {
                                r.enabled = false;
                            }
                        }
                    }
                }

                Vector3 worldPos = shipTr.TransformPoint(raftPiece.LocalPosition);
                Quaternion worldRot = shipTr.rotation * raftPiece.LocalRotation;
                EnsureKinematicMountLocked(raftPiece.Body, raftPiece.SyncTransform, disableGravity: true);
                raftPiece.RootObject.transform.SetPositionAndRotation(worldPos, worldRot);
            }
        }

        private static void SnapClientCachedMountsToShip(int shipTeam, Ship ship, Transform shipTr, float dt)
        {
            bool foundForTeam = false;
            for (int i = ClientCachedMounts.Count - 1; i >= 0; i--)
            {
                ClientCachedMount cached = ClientCachedMounts[i];
                if (cached == null || cached.NetView == null || !cached.NetView.IsValid())
                {
                    ClientCachedMounts.RemoveAt(i);
                    continue;
                }

                if (cached.TeamId != shipTeam)
                {
                    continue;
                }

                foundForTeam = true;
                if (!cached.CollisionIgnored)
                {
                    cached.CollisionIgnored = ApplyCollisionIgnoreIfReady(ship, cached.NetView.gameObject);
                }

                if (cached.SyncedPoseOnly)
                {
                    EnsureKinematicMountLocked(cached.Body, cached.SyncTransform, disableGravity: true);
                    continue;
                }

                if (!cached.IsPowderKeg && cached.RecoilTimer > 0f && dt > 0f)
                {
                    cached.RecoilTimer = Mathf.Max(0f, cached.RecoilTimer - dt);
                }

                Vector3 worldPos;
                Quaternion worldRot;
                if (!cached.IsPowderKeg)
                {
                    cached.PlayerTraverseYawDeg = UpdateCatapultPlayerCameraTraverse(
                        ship,
                        cached.LocalPosition,
                        cached.LocalRotation,
                        cached.TeamId,
                        cached.PlayerTraverseYawDeg,
                        dt);
                    ComputeCatapultRecoilPose(shipTr, cached.LocalPosition, cached.LocalRotation, cached.RecoilTimer, out worldPos, out worldRot, cached.PlayerTraverseYawDeg);
                }
                else
                {
                    worldPos = shipTr.TransformPoint(cached.LocalPosition);
                    worldRot = shipTr.rotation * cached.LocalRotation;
                }

                EnsureKinematicMountLocked(cached.Body, cached.SyncTransform, disableGravity: !cached.IsPowderKeg);

                cached.NetView.transform.SetPositionAndRotation(worldPos, worldRot);
            }

            if ((!foundForTeam || IsCoastalSailingActive) && Time.time >= _nextClientMountScanTime)
            {
                _nextClientMountScanTime = Time.time + ClientMountScanIntervalSec;
                DiscoverClientMounts();
            }
        }

        private static void DiscoverClientMounts()
        {
            // Preserve existing recoil timers before rebuilding the cached mount list.
            var existingRecoils = new Dictionary<ZNetView, float>(ClientCachedMounts.Count);
            for (int i = 0; i < ClientCachedMounts.Count; i++)
            {
                ClientCachedMount existing = ClientCachedMounts[i];
                if (existing != null && existing.NetView != null && existing.RecoilTimer > 0f)
                {
                    existingRecoils[existing.NetView] = existing.RecoilTimer;
                }
            }

            ClientCachedMounts.Clear();
            ZNetView[] views = UnityEngine.Object.FindObjectsByType<ZNetView>(FindObjectsSortMode.None);
            if (views == null || views.Length == 0)
            {
                return;
            }

            int[] teamCatIndices = new int[MaxTeams + 1];

            for (int i = 0; i < views.Length; i++)
            {
                ZNetView nview = views[i];
                if (nview == null || !nview.IsValid())
                {
                    continue;
                }

                ZDO zdo = nview.GetZDO();
                if (zdo == null)
                {
                    continue;
                }

                // Client-side custom Hammer raft pieces attached to a team's sailing ship: ignore collision & lock kinematic physics.
                if (zdo.GetBool(FloodZdoKeys.RaftPiece, false))
                {
                    int ownerTeam = zdo.GetInt(FloodZdoKeys.OwnerTeam, 0);
                    if (IsValidTeam(ownerTeam))
                    {
                        Ship ownerShip = ResolveLiveShipForTeam(ownerTeam);
                        if (ownerShip != null)
                        {
                            WearNTear wnt = nview.GetComponent<WearNTear>();
                            if (wnt != null)
                            {
                                wnt.m_noSupportWear = true;
                                wnt.m_noRoofWear = true;
                            }

                            Rigidbody rbRaft = nview.GetComponent<Rigidbody>();
                            ConfigureKinematicMountPhysics(nview.gameObject, rbRaft, disableGravity: true);
                            IgnoreCollisionWithShip(ownerShip, nview.gameObject);
                            if (!GUIManager.IsHeadless())
                            {
                                FloodCustomModelBuilder.HideVanillaRaftChassisRenderers(ownerShip);
                                ApplyAnchoredCustomRaftPieceVisuals(ownerShip, ownerTeam, nview.gameObject);
                            }
                        }
                    }

                    continue;
                }

                int teamId = zdo.GetInt(FloodZdoKeys.ShipTeam, 0);
                if (!IsValidTeam(teamId))
                {
                    continue;
                }

                // Skip the Ship root itself.
                if (nview.GetComponent<Ship>() != null)
                {
                    continue;
                }

                Ship teamShip = ResolveLiveShipForTeam(teamId);
                FloodShipClass shipClass = GetTeamShipClass(teamId);

                if (zdo.GetBool(FloodZdoKeys.ShipCatapult, false))
                {
                    GetCatapultMountLayout(shipClass, IsSingleFlagshipMode || IsCoastalSailingActive, out Vector3[] catOffsets, out Quaternion[] catRots);
                    int idx = teamCatIndices[teamId]++;
                    int clampedIdx = Math.Min(idx, catOffsets.Length - 1);
                    Rigidbody rb = nview.GetComponent<Rigidbody>();
                    ZSyncTransform zsync = ConfigureKinematicMountPhysics(nview.gameObject, rb, disableGravity: true);
                    bool collisionIgnored = ApplyCollisionIgnoreIfReady(teamShip, nview.gameObject);

                    existingRecoils.TryGetValue(nview, out float savedRecoil);
                    Catapult catComp = nview.GetComponent<Catapult>();
                    FloodCatapultOverlayHoverable overlayHover = nview.GetComponent<FloodCatapultOverlayHoverable>();
                    if (!GUIManager.IsHeadless() && overlayHover == null)
                    {
                        overlayHover = nview.gameObject.AddComponent<FloodCatapultOverlayHoverable>();
                    }

                    if (overlayHover != null)
                    {
                        overlayHover.Catapult = catComp;
                        overlayHover.TeamId = teamId;
                    }

                    ClientCachedMounts.Add(new ClientCachedMount
                    {
                        TeamId = teamId,
                        NetView = nview,
                        Catapult = catComp,
                        Body = rb,
                        SyncTransform = zsync,
                        LocalPosition = catOffsets[clampedIdx],
                        LocalRotation = catRots[clampedIdx],
                        IsPowderKeg = false,
                        SyncedPoseOnly = false,
                        CollisionIgnored = collisionIgnored,
                        RecoilTimer = savedRecoil,
                        OverlayHover = overlayHover
                    });
                }
                else if (zdo.GetBool(FloodZdoKeys.PowderKeg, false))
                {
                    Vector3 kegOffset = GetPowderKegLocalOffset(shipClass);
                    Rigidbody rb = nview.GetComponent<Rigidbody>();
                    ZSyncTransform zsync = ConfigureKinematicMountPhysics(nview.gameObject, rb, disableGravity: false);
                    bool collisionIgnored = ApplyCollisionIgnoreIfReady(teamShip, nview.gameObject);

                    PowderKegMarker marker = nview.GetComponent<PowderKegMarker>();
                    if (marker == null)
                    {
                        marker = nview.gameObject.AddComponent<PowderKegMarker>();
                    }

                    marker.ShipTeamId = teamId;
                    marker.IsIntact = true;

                    ClientCachedMounts.Add(new ClientCachedMount
                    {
                        TeamId = teamId,
                        NetView = nview,
                        Body = rb,
                        SyncTransform = zsync,
                        LocalPosition = kegOffset,
                        LocalRotation = Quaternion.identity,
                        IsPowderKeg = true,
                        SyncedPoseOnly = false,
                        CollisionIgnored = collisionIgnored
                    });
                }
                else if (zdo.GetBool(FloodZdoKeys.RoundPiece, false))
                {
                    // Shipwright deck mounts (bulwark, turret, ward) replicated to clients.
                    WearNTear wnt = nview.GetComponent<WearNTear>();
                    if (wnt != null)
                    {
                        wnt.m_noSupportWear = true;
                        wnt.m_noRoofWear = true;
                    }

                    Rigidbody rb = nview.GetComponent<Rigidbody>();
                    ZSyncTransform zsync = ConfigureKinematicMountPhysics(nview.gameObject, rb, disableGravity: true);
                    bool collisionIgnored = ApplyCollisionIgnoreIfReady(teamShip, nview.gameObject);

                    if (!GUIManager.IsHeadless() && teamShip != null)
                    {
                        FloodShipClass resolvedClass = ResolveShipClassFromInstance(teamShip, teamId);
                        if (nview.GetComponent<Turret>() != null ||
                            nview.gameObject.name.IndexOf("piece_turret", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            FloodCustomModelBuilder.EnsureDeckBallistaMountedOnShip(teamShip, resolvedClass);
                            HideVanillaTurretVisualsForBallista(nview.gameObject);
                        }
                        else if (nview.GetComponent<ShieldGenerator>() != null ||
                                 nview.gameObject.name.IndexOf("shieldgenerator", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            FloodCustomModelBuilder.EnsureRunicWardPylonMountedOnShip(teamShip, resolvedClass);
                            HideVanillaShieldGeneratorVisualsForWard(nview.gameObject);
                        }
                    }

                    ClientCachedMounts.Add(new ClientCachedMount
                    {
                        TeamId = teamId,
                        NetView = nview,
                        Body = rb,
                        SyncTransform = zsync,
                        IsPowderKeg = false,
                        SyncedPoseOnly = true,
                        CollisionIgnored = collisionIgnored
                    });
                }
            }
        }

        private static void EnforceOwnerDriftBoundary(Ship ship)
        {
            if (ship == null || ship.m_body == null || ship.m_body.isKinematic || _oceanCenter.sqrMagnitude <= 0.01f)
            {
                return;
            }

            Vector3 pos = ship.transform.position;
            if (float.IsNaN(pos.x) || float.IsInfinity(pos.x) ||
                float.IsNaN(pos.z) || float.IsInfinity(pos.z))
            {
                return;
            }

            Vector2 horizontalDelta = new Vector2(pos.x - _oceanCenter.x, pos.z - _oceanCenter.z);
            float dist = horizontalDelta.magnitude;
            if (dist > ArenaMaxDriftRadiusMeters && dist > 0.001f)
            {
                Vector3 inwardDir = new Vector3(-horizontalDelta.x / dist, 0f, -horizontalDelta.y / dist);
                ship.m_body.AddForce(inwardDir * 45f, ForceMode.Acceleration);
            }
        }

        private static void ApplyAiHelmsmanControlsIfOwner(int teamId, Ship ship)
        {
            if (ship == null || ship.HaveControllingPlayer() || !IsValidTeam(teamId))
            {
                return;
            }

            AiControlState ctrl = TeamAiControls[teamId];
            if (!ctrl.Active || (Time.time - ctrl.LastUpdatedTime) > AiControlStaleTimeoutSec)
            {
                return;
            }

            ShipZoneState state = GetStateForTeam(teamId);
            int maxSpeedStage = state != null ? state.GetMaxAllowedSpeedStage() : 2;
            float rudderCap = state != null ? state.GetRudderMultiplier() : 1.0f;

            float rawSteer = (float.IsNaN(ctrl.SteerInput) || float.IsInfinity(ctrl.SteerInput)) ? 0f : ctrl.SteerInput;
            float clampedSteer = Mathf.Clamp(rawSteer, -1f, 1f) * rudderCap;
            ship.m_rudder = clampedSteer;
            ship.m_rudderValue = clampedSteer;

            // SailStage matches ShipZoneState.GetMaxAllowedSpeedStage():
            // < 0 = Back, 0 = Slow (rowing when demasted so AI never deadlocks), 1 = Half, >= 2 = Full.
            Ship.Speed desiredSpeed;
            if (ctrl.SailStage < 0)
            {
                desiredSpeed = Ship.Speed.Back;
            }
            else
            {
                int effectiveStage = Math.Min(ctrl.SailStage, maxSpeedStage);
                if (effectiveStage <= 0)
                {
                    desiredSpeed = Ship.Speed.Slow;
                }
                else if (effectiveStage == 1)
                {
                    desiredSpeed = Ship.Speed.Half;
                }
                else
                {
                    desiredSpeed = Ship.Speed.Full;
                }
            }

            ship.m_speed = desiredSpeed;
        }

        // -----------------------------------------------------------------
        // Track 4: Yardarm GrapplingPoint, Maelstrom & Harpoon Winch Helpers
        // -----------------------------------------------------------------

        private static void EnsureYardarmGrappleAnchor(int teamId, Ship ship, FloodBalanceData balance)
        {
            if (ship == null)
            {
                return;
            }

            bool enabled = balance == null || balance.EnableYardarmGrappleAndHarpoonWinch;
            GameObject existing = teamId == RedTeamId ? _redYardarmAnchor : _blueYardarmAnchor;

            if (!enabled)
            {
                if (existing != null)
                {
                    UnityEngine.Object.Destroy(existing);
                    if (teamId == RedTeamId)
                    {
                        _redYardarmAnchor = null;
                        _redYardarmGrapplePoint = null;
                    }
                    else
                    {
                        _blueYardarmAnchor = null;
                        _blueYardarmGrapplePoint = null;
                    }
                }

                return;
            }

            float maxLength = balance != null && balance.YardarmGrappleMaxLength > 0f
                ? balance.YardarmGrappleMaxLength
                : 32f;

            if (existing == null)
            {
                existing = new GameObject(teamId == RedTeamId ? "ValheimFlood_RedYardarmGrapple" : "ValheimFlood_BlueYardarmGrapple")
                {
                    hideFlags = HideFlags.HideAndDontSave
                };
                existing.transform.SetParent(ship.transform, false);
                existing.transform.localPosition = YardarmLocalOffset;
                existing.transform.localRotation = Quaternion.identity;

                GrapplingPoint gp = existing.AddComponent<GrapplingPoint>();
                gp.m_maxLength = maxLength;
                gp.m_pullForce = 22f;
                gp.m_stopOnPoint = false;
                gp.m_jumpOnDone = 8f;
                gp.m_repellingAirControl = 0.7f;
                gp.m_attachPoint = existing.transform;

                if (teamId == RedTeamId)
                {
                    _redYardarmAnchor = existing;
                    _redYardarmGrapplePoint = gp;
                }
                else
                {
                    _blueYardarmAnchor = existing;
                    _blueYardarmGrapplePoint = gp;
                }
            }
            else
            {
                GrapplingPoint gp = teamId == RedTeamId ? _redYardarmGrapplePoint : _blueYardarmGrapplePoint;
                if (gp == null)
                {
                    gp = existing.GetComponent<GrapplingPoint>();
                    if (teamId == RedTeamId) _redYardarmGrapplePoint = gp;
                    else _blueYardarmGrapplePoint = gp;
                }

                if (gp != null)
                {
                    if (!Mathf.Approximately(gp.m_maxLength, maxLength))
                    {
                        gp.m_maxLength = maxLength;
                    }

                    gp.m_pullForce = 22f;
                    gp.m_stopOnPoint = false;
                }
            }
        }

        private static void SyncYardarmAnchorToShip(int teamId, Ship ship, FloodBalanceData balance)
        {
            EnsureYardarmGrappleAnchor(teamId, ship, balance);
            GameObject anchor = teamId == RedTeamId ? _redYardarmAnchor : _blueYardarmAnchor;
            if (anchor != null && ship != null)
            {
                anchor.transform.position = ship.transform.TransformPoint(YardarmLocalOffset);
            }
        }

        private static void ApplyOwnerMaelstromAndWinchForces(int shipTeam, Ship ship)
        {
            if (ship == null || ship.m_body == null || ship.m_body.isKinematic)
            {
                return;
            }

            ShipZoneState state = GetStateForTeam(shipTeam);
            if (state == null || state.IsSunk)
            {
                return;
            }

            // 1. Maelstrom orbital & inward vortex pull (applied on whichever peer owns ship.m_nview)
            if (IsMaelstromActive && _activeMaelstromRadius > 1f && _oceanCenter.sqrMagnitude > 0.01f)
            {
                Vector3 pos = ship.transform.position;
                float dx = pos.x - _oceanCenter.x;
                float dz = pos.z - _oceanCenter.z;
                float r = Mathf.Sqrt((dx * dx) + (dz * dz));
                if (r <= _activeMaelstromRadius)
                {
                    Vector3 tangent;
                    Vector3 inward;
                    if (r > 0.05f)
                    {
                        float invR = 1f / r;
                        tangent = new Vector3(-dz * invR, 0f, dx * invR);
                        inward = new Vector3(-dx * invR, 0f, -dz * invR);
                    }
                    else
                    {
                        tangent = Vector3.right;
                        inward = Vector3.zero;
                    }

                    bool isCrippled = state.MastStagesRemaining <= 0 || state.RudderHp <= 0.001f;
                    float falloff = Mathf.Clamp01(1f - (r / _activeMaelstromRadius) * 0.45f);
                    Vector3 force = isCrippled
                        ? (tangent * (4.0f * falloff)) + (inward * (2.2f * 2.8f * falloff))
                        : (tangent * (8.5f * falloff)) + (inward * (2.2f * falloff));
                    ship.m_body.AddForce(force, ForceMode.Acceleration);
                }
            }

            // 2. Harpoon Winch tether pull (applied on whichever peer owns ship.m_nview)
            if (_winchActive && _winchRemainingSec > 0f && _activeWinchForce > 0f &&
                (shipTeam == _winchTeamA || shipTeam == _winchTeamB))
            {
                int otherTeam = shipTeam == _winchTeamA ? _winchTeamB : _winchTeamA;
                Ship otherShip = ResolveLiveShipForTeam(otherTeam);
                ShipZoneState otherState = GetStateForTeam(otherTeam);

                if (otherShip != null && otherState != null && !otherState.IsSunk)
                {
                    Vector3 delta = otherShip.transform.position - ship.transform.position;
                    delta.y = 0f;
                    float dist = delta.magnitude;
                    if (dist > WinchMinSeparationMeters)
                    {
                        Vector3 pullDir = delta / dist;
                        ship.m_body.AddForce(pullDir * _activeWinchForce, ForceMode.Force);
                    }
                }
            }
        }

        private static void ApplyMaelstromToShipServer(
            int teamId,
            Ship ship,
            ShipZoneState state,
            float dt,
            float maelstromRadius,
            float eyeRadius,
            float eyeCrushDps,
            bool allowBroadcast)
        {
            if (ship == null || state == null || state.IsSunk)
            {
                return;
            }

            Vector3 pos = ship.transform.position;
            float dx = pos.x - _oceanCenter.x;
            float dz = pos.z - _oceanCenter.z;
            float r = Mathf.Sqrt((dx * dx) + (dz * dz));
            if (r > maelstromRadius)
            {
                return;
            }

            if (r <= eyeRadius && eyeCrushDps > 0f)
            {
                state.ApplyZoneDamage(FloodShipZone.Hull, eyeCrushDps * dt, out _, out bool shipSunk);
                if (shipSunk)
                {
                    HandleShipSunkServer(teamId, string.Empty);
                    BroadcastShipStateWithMetadata(state, ship, mastSnapped: false);
                }
                else if (allowBroadcast)
                {
                    BroadcastShipStateWithMetadata(state, ship, mastSnapped: false);
                    if (!GUIManager.IsHeadless())
                    {
                        FloodSpatialAudioVfx.SpawnLocalEffect("sfx_ship_impact", pos, Quaternion.identity, 2.5f);
                    }
                }
            }
        }

        private static void BroadcastHazardStateServer()
        {
            if (RedShipState != null)
            {
                BroadcastShipStateWithMetadata(RedShipState, _redShip, mastSnapped: false);
            }
            else if (BlueShipState != null)
            {
                BroadcastShipStateWithMetadata(BlueShipState, _blueShip, mastSnapped: false);
            }
        }

        private static void EnsureMaelstromVortexVisual(float maelstromRadius)
        {
            if (_maelstromVortexRoot != null)
            {
                _maelstromVortexRoot.transform.position = new Vector3(_oceanCenter.x, OceanSeaLevelY + 0.25f, _oceanCenter.z);
                return;
            }

            _maelstromVortexRoot = new GameObject("ValheimFlood_MaelstromVortex")
            {
                hideFlags = HideFlags.HideAndDontSave
            };
            _maelstromVortexRoot.transform.position = new Vector3(_oceanCenter.x, OceanSeaLevelY + 0.25f, _oceanCenter.z);

            ParticleSystem ps = _maelstromVortexRoot.AddComponent<ParticleSystem>();
            ParticleSystem.MainModule main = ps.main;
            main.loop = true;
            main.startLifetime = 2.6f;
            main.startSpeed = 1.5f;
            main.startSize = 1.8f;
            main.maxParticles = 240;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.startColor = new Color(0.55f, 0.88f, 1.0f, 0.65f);

            ParticleSystem.EmissionModule emission = ps.emission;
            emission.rateOverTime = 70f;

            ParticleSystem.ShapeModule shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Circle;
            shape.radius = Mathf.Clamp(maelstromRadius, 15f, 80f);
            shape.radiusThickness = 0.75f;

            ParticleSystemRenderer psr = _maelstromVortexRoot.GetComponent<ParticleSystemRenderer>();
            if (psr != null)
            {
                if (_maelstromParticleMaterial == null)
                {
                    Shader shader = Shader.Find("Particles/Standard Unlit") ?? Shader.Find("Sprites/Default");
                    if (shader != null)
                    {
                        _maelstromParticleMaterial = new Material(shader)
                        {
                            name = "ValheimFlood_MaelstromParticleMat",
                            hideFlags = HideFlags.HideAndDontSave
                        };
                    }
                }

                if (_maelstromParticleMaterial != null)
                {
                    psr.sharedMaterial = _maelstromParticleMaterial;
                }
            }

            _maelstromVortexComponent = _maelstromVortexRoot.AddComponent<VortexParticles>();
            _maelstromVortexComponent.ps = ps;
            _maelstromVortexComponent.effectOn = true;
            _maelstromVortexComponent.centerOffset = Vector3.zero;
            _maelstromVortexComponent.vortexStrength = 12f;
            _maelstromVortexComponent.pullStrength = 4.5f;
            _maelstromVortexComponent.distanceStrengthFalloff = true;
        }

        private static void UpdateMaelstromSplashRing(float dt, float maelstromRadius)
        {
            _maelstromSplashAccum += dt;
            if (_maelstromSplashAccum < MaelstromSplashIntervalSec)
            {
                return;
            }

            _maelstromSplashAccum = 0f;
            float angleRad = (_maelstromSplashIndex * 55f) * Mathf.Deg2Rad;
            _maelstromSplashIndex++;
            float ringRadius = Mathf.Clamp(maelstromRadius * 0.45f, 8f, 32f);
            Vector3 splashPos = new Vector3(
                _oceanCenter.x + Mathf.Cos(angleRad) * ringRadius,
                OceanSeaLevelY + 0.1f,
                _oceanCenter.z + Mathf.Sin(angleRad) * ringRadius);
            FloodSpatialAudioVfx.SpawnLocalEffect("vfx_water_splash", splashPos, Quaternion.identity, 2.5f);
        }

        private static void DestroyMaelstromVortexVisual()
        {
            if (_maelstromVortexRoot != null)
            {
                UnityEngine.Object.Destroy(_maelstromVortexRoot);
                _maelstromVortexRoot = null;
                _maelstromVortexComponent = null;
            }
        }

        private static void UpdateWinchLineVisual(Vector3 startPos, Vector3 endPos)
        {
            if (_winchLineObject == null)
            {
                _winchLineObject = new GameObject("ValheimFlood_HarpoonWinchTether")
                {
                    hideFlags = HideFlags.HideAndDontSave
                };
                _winchLineRenderer = _winchLineObject.AddComponent<LineRenderer>();
                _winchLineRenderer.positionCount = 2;
                _winchLineRenderer.startWidth = 0.14f;
                _winchLineRenderer.endWidth = 0.14f;
                _winchLineRenderer.useWorldSpace = true;

                if (_winchLineMaterial == null)
                {
                    Shader shader = Shader.Find("Sprites/Default") ?? Shader.Find("Unlit/Color");
                    if (shader != null)
                    {
                        _winchLineMaterial = new Material(shader)
                        {
                            name = "ValheimFlood_WinchLineMat",
                            hideFlags = HideFlags.HideAndDontSave,
                            color = new Color(0.88f, 0.76f, 0.48f, 0.95f)
                        };
                    }
                }

                if (_winchLineMaterial != null)
                {
                    _winchLineRenderer.sharedMaterial = _winchLineMaterial;
                }

                _winchLineRenderer.startColor = new Color(0.95f, 0.82f, 0.45f, 1f);
                _winchLineRenderer.endColor = new Color(0.95f, 0.82f, 0.45f, 1f);
            }

            if (_winchLineRenderer != null)
            {
                _winchLineRenderer.SetPosition(0, startPos);
                _winchLineRenderer.SetPosition(1, endPos);
            }
        }

        private static void DestroyWinchLineVisual()
        {
            if (_winchLineObject != null)
            {
                UnityEngine.Object.Destroy(_winchLineObject);
                _winchLineObject = null;
                _winchLineRenderer = null;
            }
        }

        // -----------------------------------------------------------------
        // Fleet Spawning, Mounting & Zone Classification Internals
        // -----------------------------------------------------------------

        private static ShipZoneState CreateInitialShipZoneState(
            int teamId,
            FloodShipClass shipClass,
            FloodBalanceData balance)
        {
            float kegHullFrac = balance != null && balance.PowderKegHullDamageFraction > 0f
                ? balance.PowderKegHullDamageFraction
                : 0.40f;

            switch (shipClass)
            {
                case FloodShipClass.Raft:
                    return ShipZoneState.Create(teamId, FloodShipClass.Raft, 650f, 200f, 180f, 120f, kegHullFrac);

                case FloodShipClass.Karve:
                {
                    float hullMax = balance != null && balance.KarveHullHp > 0f && Math.Abs(balance.KarveHullHp - 1200f) > 0.1f
                        ? balance.KarveHullHp
                        : 1250f;
                    float mastMax = balance != null && balance.KarveMastStageHp > 0f ? balance.KarveMastStageHp : 350f;
                    float rudderMax = balance != null && balance.KarveRudderHp > 0f ? balance.KarveRudderHp : 250f;
                    float kegMax = balance != null && balance.KarveKegHp > 0f ? balance.KarveKegHp : 150f;
                    return ShipZoneState.Create(teamId, FloodShipClass.Karve, hullMax, mastMax, rudderMax, kegMax, kegHullFrac);
                }

                case FloodShipClass.Longship:
                    return ShipZoneState.Create(teamId, FloodShipClass.Longship, 2000f, 480f, 360f, 175f, kegHullFrac);

                default:
                {
                    float hullMax = balance != null && balance.DrakkarHullHp > 0f && Math.Abs(balance.DrakkarHullHp - 2500f) > 0.1f
                        ? balance.DrakkarHullHp
                        : 2850f;
                    float mastMax = balance != null && balance.DrakkarMastStageHp > 0f ? balance.DrakkarMastStageHp : 600f;
                    float rudderMax = balance != null && balance.DrakkarRudderHp > 0f ? balance.DrakkarRudderHp : 450f;
                    float kegMax = balance != null && balance.DrakkarKegHp > 0f ? balance.DrakkarKegHp : 200f;
                    return ShipZoneState.Create(teamId, FloodShipClass.Drakkar, hullMax, mastMax, rudderMax, kegMax, kegHullFrac);
                }
            }
        }

        private static Ship SpawnTeamShip(int teamId, FloodShipClass shipClass, Vector3 pos, Quaternion rot)
        {
            if (ZNetScene.instance == null)
            {
                return null;
            }

            string preferredPrefab;
            switch (shipClass)
            {
                case FloodShipClass.Raft:
                    preferredPrefab = "Raft";
                    break;
                case FloodShipClass.Karve:
                    preferredPrefab = "Karve";
                    break;
                case FloodShipClass.Longship:
                    preferredPrefab = "VikingShip";
                    break;
                default:
                    preferredPrefab = "VikingShip_Ashlands";
                    break;
            }

            GameObject prefab = ZNetScene.instance.GetPrefab(preferredPrefab);
            if (prefab == null && shipClass == FloodShipClass.Drakkar)
            {
                prefab = ZNetScene.instance.GetPrefab("VikingShip");
            }

            if (prefab == null)
            {
                Jotunn.Logger.LogWarning($"[DrakkarShipEngine] Missing ship prefab '{preferredPrefab}'.");
                return null;
            }

            GameObject go = UnityEngine.Object.Instantiate(prefab, pos, rot);
            Ship ship = go.GetComponent<Ship>();
            if (ship != null && ship.m_body != null && !ship.m_body.isKinematic)
            {
                ship.m_body.linearVelocity = Vector3.zero;
                ship.m_body.angularVelocity = Vector3.zero;
            }

            ZNetView nview = go.GetComponent<ZNetView>();
            if (nview != null && nview.IsValid())
            {
                ZDO zdo = nview.GetZDO();
                if (zdo != null)
                {
                    zdo.Persistent = false;
                    zdo.Set(FloodZdoKeys.RoundPiece, true);
                    zdo.Set(FloodZdoKeys.ShipTeam, teamId);
                }
            }

            return ship;
        }

        private static void GetCatapultMountLayout(
            FloodShipClass shipClass,
            bool forceThreeArmadaMounts,
            out Vector3[] localOffsets,
            out Quaternion[] localRots)
        {
            switch (shipClass)
            {
                case FloodShipClass.Raft:
                    localOffsets = new[]
                    {
                        new Vector3(0.00f, 0.65f, 0.85f),
                        new Vector3(0.00f, 0.65f, -0.85f)
                    };
                    localRots = new[]
                    {
                        Quaternion.identity,
                        Quaternion.Euler(0f, 180f, 0f)
                    };
                    break;

                case FloodShipClass.Karve:
                    if (forceThreeArmadaMounts)
                    {
                        localOffsets = new[]
                        {
                            new Vector3(1.05f, 1.15f, 0.65f),
                            new Vector3(-1.05f, 1.15f, -0.65f),
                            new Vector3(0.00f, 1.25f, 2.40f)
                        };
                        localRots = new[]
                        {
                            Quaternion.Euler(0f, 90f, 0f),
                            Quaternion.Euler(0f, -90f, 0f),
                            Quaternion.identity
                        };
                    }
                    else
                    {
                        localOffsets = new[]
                        {
                            new Vector3(1.05f, 1.15f, 0.65f),
                            new Vector3(-1.05f, 1.15f, -0.65f)
                        };
                        localRots = new[]
                        {
                            Quaternion.Euler(0f, 90f, 0f),
                            Quaternion.Euler(0f, -90f, 0f)
                        };
                    }
                    break;

                case FloodShipClass.Longship:
                    localOffsets = new[]
                    {
                        new Vector3(1.35f, 1.55f, 1.40f),
                        new Vector3(-1.35f, 1.55f, -0.80f),
                        new Vector3(0.00f, 1.70f, 3.80f)
                    };
                    localRots = new[]
                    {
                        Quaternion.Euler(0f, 90f, 0f),
                        Quaternion.Euler(0f, -90f, 0f),
                        Quaternion.identity
                    };
                    break;

                default:
                    localOffsets = new[]
                    {
                        new Vector3(2.05f, 2.55f, 2.20f),
                        new Vector3(-2.05f, 2.55f, -0.80f),
                        new Vector3(0.00f, 2.75f, 5.40f)
                    };
                    localRots = new[]
                    {
                        Quaternion.Euler(0f, 90f, 0f),
                        Quaternion.Euler(0f, -90f, 0f),
                        Quaternion.identity
                    };
                    break;
            }
        }

        private static Vector3 GetPowderKegLocalOffset(FloodShipClass shipClass)
        {
            switch (shipClass)
            {
                case FloodShipClass.Raft:
                    return new Vector3(0.00f, 0.65f, -0.85f);
                case FloodShipClass.Karve:
                    return new Vector3(0.00f, 1.05f, -1.60f);
                case FloodShipClass.Longship:
                    return new Vector3(0.00f, 1.45f, -2.80f);
                default:
                    return new Vector3(0.00f, 2.45f, -4.10f);
            }
        }

        private static void GetDeckMountLocalPose(
            FloodShipClass shipClass,
            string mountId,
            int slotIndex,
            out Vector3 localPos,
            out Quaternion localRot)
        {
            bool starboard = (slotIndex & 1) == 0;
            float sideSign = starboard ? 1f : -1f;

            switch (mountId)
            {
                case "bulwark":
                    localRot = Quaternion.Euler(0f, starboard ? 90f : -90f, 0f);
                    switch (shipClass)
                    {
                        case FloodShipClass.Raft:
                            localPos = new Vector3(1.35f * sideSign, 0.40f, 0.0f);
                            break;
                        case FloodShipClass.Karve:
                            localPos = new Vector3(1.15f * sideSign, 0.82f, 0.2f);
                            break;
                        case FloodShipClass.Longship:
                            localPos = new Vector3(1.50f * sideSign, 1.05f, 0.4f);
                            break;
                        default:
                            localPos = new Vector3(2.20f * sideSign, 1.95f, 0.8f);
                            break;
                    }
                    break;

                case "turret":
                    localRot = Quaternion.identity;
                    localPos = FloodCustomModelBuilder.GetDeckBallistaLocalOffset(shipClass);
                    break;

                case "ward":
                default:
                    localRot = Quaternion.identity;
                    localPos = FloodCustomModelBuilder.GetRunicWardPylonLocalOffset(shipClass);
                    break;
            }
        }

        private static MountedDeckPiece MountDeckPieceOnShip(
            int teamId,
            string mountId,
            int slotIndex,
            Ship ship,
            GameObject prefab,
            Vector3 localPos,
            Quaternion localRot)
        {
            if (ship == null || prefab == null)
            {
                return null;
            }

            Vector3 worldPos = ship.transform.TransformPoint(localPos);
            Quaternion worldRot = ship.transform.rotation * localRot;
            GameObject go = UnityEngine.Object.Instantiate(prefab, worldPos, worldRot);
            if (go == null)
            {
                return null;
            }

            WearNTear wnt = go.GetComponent<WearNTear>();
            if (wnt != null)
            {
                wnt.m_noSupportWear = true;
                wnt.m_noRoofWear = true;
                wnt.m_support = 100f;
            }

            Rigidbody rb = go.GetComponent<Rigidbody>();
            ZSyncTransform zsync = ConfigureKinematicMountPhysics(go, rb, disableGravity: true);
            bool collisionIgnored = ApplyCollisionIgnoreIfReady(ship, go);

            ZNetView nview = go.GetComponent<ZNetView>();
            if (nview != null && nview.IsValid())
            {
                ZDO zdo = nview.GetZDO();
                if (zdo != null)
                {
                    zdo.Persistent = false;
                    zdo.Set(FloodZdoKeys.RoundPiece, true);
                    zdo.Set(FloodZdoKeys.ShipTeam, teamId);
                }
            }

            var mounted = new MountedDeckPiece
            {
                TeamId = teamId,
                MountId = mountId,
                SlotIndex = slotIndex,
                ParentShip = ship,
                RootObject = go,
                NetView = nview,
                Body = rb,
                SyncTransform = zsync,
                LocalPosition = localPos,
                LocalRotation = localRot,
                CollisionIgnored = collisionIgnored
            };

            MountedDeckPieces.Add(mounted);
            return mounted;
        }

        private static ZSyncTransform ConfigureKinematicMountPhysics(GameObject go, Rigidbody rb, bool disableGravity)
        {
            ZSyncTransform zsync = go != null ? go.GetComponent<ZSyncTransform>() : null;
            EnsureKinematicMountLocked(rb, zsync, disableGravity);
            return zsync;
        }

        private static void EnsureKinematicMountLocked(Rigidbody rb, ZSyncTransform zsync, bool disableGravity)
        {
            if (rb != null)
            {
                if (!rb.isKinematic)
                {
                    rb.linearVelocity = Vector3.zero;
                    rb.angularVelocity = Vector3.zero;
                    rb.isKinematic = true;
                }

                if (disableGravity && rb.useGravity)
                {
                    rb.useGravity = false;
                }
            }

            if (zsync != null)
            {
                zsync.m_syncBodyVelocity = false;
                zsync.m_isKinematicBody = true;
                if (disableGravity)
                {
                    zsync.m_useGravity = false;
                }
            }
        }

        private static bool MountSingleCatapultOnShip(int teamId, Ship ship, Vector3 localOffset, Quaternion localRot)
        {
            if (ship == null || ZNetScene.instance == null)
            {
                return false;
            }

            GameObject catPrefab = ZNetScene.instance.GetPrefab("Catapult");
            if (catPrefab == null)
            {
                Jotunn.Logger.LogWarning("[DrakkarShipEngine] Catapult prefab not found in ZNetScene.");
                return false;
            }

            Vector3 worldPos = ship.transform.TransformPoint(localOffset);
            Quaternion worldRot = ship.transform.rotation * localRot;

            GameObject catGo = UnityEngine.Object.Instantiate(catPrefab, worldPos, worldRot);
            Catapult cat = catGo.GetComponent<Catapult>();
            ZNetView nview = catGo.GetComponent<ZNetView>();
            Rigidbody rb = catGo.GetComponent<Rigidbody>();
            ZSyncTransform zsync = ConfigureKinematicMountPhysics(catGo, rb, disableGravity: true);
            bool collisionIgnored = ApplyCollisionIgnoreIfReady(ship, catGo);

            if (nview != null && nview.IsValid())
            {
                ZDO zdo = nview.GetZDO();
                if (zdo != null)
                {
                    zdo.Persistent = false;
                    zdo.Set(FloodZdoKeys.RoundPiece, true);
                    zdo.Set(FloodZdoKeys.ShipTeam, teamId);
                    zdo.Set(FloodZdoKeys.ShipCatapult, true);
                }
            }

            FloodCatapultOverlayHoverable overlayHover = null;
            if (!GUIManager.IsHeadless())
            {
                overlayHover = catGo.GetComponent<FloodCatapultOverlayHoverable>()
                    ?? catGo.AddComponent<FloodCatapultOverlayHoverable>();
                overlayHover.Catapult = cat;
                overlayHover.TeamId = teamId;
            }

            var mount = new MountedCatapult
            {
                TeamId = teamId,
                ParentShip = ship,
                Catapult = cat,
                NetView = nview,
                Body = rb,
                SyncTransform = zsync,
                LocalPosition = localOffset,
                LocalRotation = localRot,
                ReloadTimer = 0f,
                OverlayHover = overlayHover,
                CollisionIgnored = collisionIgnored
            };

            TryLoadBombSiege(mount);
            MountedCatapults.Add(mount);
            return true;
        }

        private static void MountBroadsideCatapults(int teamId, Ship ship, FloodShipClass shipClass, bool forceThreeArmadaMounts = false)
        {
            if (ship == null || ZNetScene.instance == null)
            {
                return;
            }

            GetCatapultMountLayout(shipClass, forceThreeArmadaMounts, out Vector3[] localOffsets, out Quaternion[] localRots);

            for (int i = 0; i < localOffsets.Length; i++)
            {
                MountSingleCatapultOnShip(teamId, ship, localOffsets[i], localRots[i]);
            }
        }

        private static void MountPowderKeg(int teamId, Ship ship, FloodShipClass shipClass)
        {
            if (ship == null || ZNetScene.instance == null)
            {
                return;
            }

            Vector3 localPos = GetPowderKegLocalOffset(shipClass);
            Quaternion localRot = Quaternion.identity;

            Vector3 worldPos = ship.transform.TransformPoint(localPos);
            Quaternion worldRot = ship.transform.rotation * localRot;

            // FL-4: Prefer WearNTear-backed prefabs (piece_chest_barrel -> wood_stack -> fallback).
            GameObject kegPrefab = ZNetScene.instance.GetPrefab("piece_chest_barrel")
                ?? ZNetScene.instance.GetPrefab("wood_stack")
                ?? ZNetScene.instance.GetPrefab("barrell")
                ?? ZNetScene.instance.GetPrefab("piece_chest_wood");

            if (kegPrefab == null)
            {
                return;
            }

            GameObject kegGo = UnityEngine.Object.Instantiate(kegPrefab, worldPos, worldRot);
            Rigidbody rb = kegGo.GetComponent<Rigidbody>();
            ZSyncTransform zsync = ConfigureKinematicMountPhysics(kegGo, rb, disableGravity: false);
            bool collisionIgnored = ApplyCollisionIgnoreIfReady(ship, kegGo);

            WearNTear wnt = kegGo.GetComponent<WearNTear>();
            if (wnt != null)
            {
                wnt.m_noSupportWear = true;
                wnt.m_noRoofWear = true;
            }

            PowderKegMarker marker = kegGo.GetComponent<PowderKegMarker>();
            if (marker == null)
            {
                marker = kegGo.AddComponent<PowderKegMarker>();
            }

            marker.ShipTeamId = teamId;
            marker.IsIntact = true;

            ZNetView nview = kegGo.GetComponent<ZNetView>();
            if (nview != null && nview.IsValid())
            {
                ZDO zdo = nview.GetZDO();
                if (zdo != null)
                {
                    zdo.Persistent = false;
                    zdo.Set(FloodZdoKeys.RoundPiece, true);
                    zdo.Set(FloodZdoKeys.ShipTeam, teamId);
                    zdo.Set(FloodZdoKeys.PowderKeg, true);
                }
            }

            MountedPowderKegs.Add(new MountedPowderKeg
            {
                TeamId = teamId,
                ParentShip = ship,
                RootObject = kegGo,
                NetView = nview,
                SyncTransform = zsync,
                Marker = marker,
                LocalPosition = localPos,
                LocalRotation = localRot,
                CollisionIgnored = collisionIgnored
            });
        }

        private static void TickCatapultAutoReload(MountedCatapult mount, float dt, float reloadSec)
        {
            Catapult cat = mount.Catapult;
            if (cat == null)
            {
                return;
            }

            if (cat.m_loadedItem != null)
            {
                mount.ReloadTimer = 0f;
                if (mount.OverlayHover != null)
                {
                    mount.OverlayHover.ReloadRemainingSec = 0f;
                    mount.OverlayHover.ReloadDurationSec = reloadSec;
                }

                return;
            }

            if (cat.m_armAnimTime > 0f)
            {
                if (mount.OverlayHover != null)
                {
                    mount.OverlayHover.ReloadDurationSec = reloadSec;
                    mount.OverlayHover.ReloadRemainingSec = reloadSec;
                }

                return;
            }

            mount.ReloadTimer += dt;
            if (mount.OverlayHover != null)
            {
                mount.OverlayHover.ReloadDurationSec = reloadSec;
                mount.OverlayHover.ReloadRemainingSec = Mathf.Max(0f, reloadSec - mount.ReloadTimer);
            }

            if (mount.ReloadTimer >= reloadSec)
            {
                mount.ReloadTimer = 0f;
                if (mount.OverlayHover != null)
                {
                    mount.OverlayHover.ReloadRemainingSec = 0f;
                }

                TryLoadBombSiege(mount);
            }
        }

        private static void TryLoadBombSiege(MountedCatapult mount)
        {
            if (mount == null || mount.Catapult == null || ObjectDB.instance == null)
            {
                return;
            }

            GameObject ammoPrefab = ObjectDB.instance.GetItemPrefab("BombSiege")
                ?? ObjectDB.instance.GetItemPrefab("BombLava");
            if (ammoPrefab == null)
            {
                return;
            }

            ItemDrop drop = ammoPrefab.GetComponent<ItemDrop>();
            if (drop == null || drop.m_itemData == null)
            {
                return;
            }

            ItemDrop.ItemData ammoData = drop.m_itemData.Clone();
            ammoData.m_dropPrefab = ammoPrefab;
            ammoData.m_stack = 1;

            mount.Catapult.m_loadedItem = ammoData;
            mount.Catapult.m_loadStack = 1;

            if (mount.NetView != null && mount.NetView.IsValid())
            {
                mount.NetView.InvokeRPC(ZNetView.Everybody, "RPC_SetLoadedVisual", ammoPrefab.name);
            }
        }

        private static FloodShipZone ClassifyHitZone(
            int shipTeamId,
            Ship ship,
            ShipZoneState state,
            Vector3 worldHitPoint)
        {
            if (state.PowderKegIntact)
            {
                for (int i = 0; i < MountedPowderKegs.Count; i++)
                {
                    MountedPowderKeg keg = MountedPowderKegs[i];
                    if (keg != null &&
                        keg.TeamId == shipTeamId &&
                        keg.RootObject != null &&
                        (keg.RootObject.transform.position - worldHitPoint).sqrMagnitude <= 2.56f)
                    {
                        return FloodShipZone.PowderKeg;
                    }
                }
            }

            if (ship == null)
            {
                return FloodShipZone.Hull;
            }

            Vector3 localHit = ship.transform.InverseTransformPoint(worldHitPoint);

            // Mast & Sail Rigging vertical cylinder.
            if (localHit.y >= 2.2f && Mathf.Abs(localHit.x) <= 2.5f && Mathf.Abs(localHit.z) <= 3.0f)
            {
                return FloodShipZone.Mast;
            }

            // Stern Rudder Assembly quadrant.
            float rudderThresholdZ;
            switch (state.ShipClass)
            {
                case FloodShipClass.Raft:
                    rudderThresholdZ = -1.2f;
                    break;
                case FloodShipClass.Karve:
                    rudderThresholdZ = -3.2f;
                    break;
                case FloodShipClass.Longship:
                    rudderThresholdZ = -4.8f;
                    break;
                default:
                    rudderThresholdZ = -6.5f;
                    break;
            }

            if (localHit.z <= rudderThresholdZ)
            {
                return FloodShipZone.Rudder;
            }

            return FloodShipZone.Hull;
        }

        private static void HandlePowderKegDetonationServer(
            int shipTeamId,
            string attackerPeerId,
            Vector3 fallbackPos)
        {
            Vector3 boomPos = fallbackPos;

            for (int i = MountedPowderKegs.Count - 1; i >= 0; i--)
            {
                MountedPowderKeg keg = MountedPowderKegs[i];
                if (keg == null || keg.TeamId != shipTeamId)
                {
                    continue;
                }

                if (keg.RootObject != null)
                {
                    boomPos = keg.RootObject.transform.position;
                }

                if (keg.Marker != null)
                {
                    keg.Marker.IsIntact = false;
                }

                if (keg.RootObject != null)
                {
                    DestroyNetworkedObject(keg.RootObject, keg.NetView);
                }

                MountedPowderKegs.RemoveAt(i);
            }

            // FL-4: Client VFX & local player knockback impulse are executed authoritatively on each client
            // via FloodRpcBus.BroadcastPowderKegBoom -> ApplyPowderKegBoomVisuals.
            OnPowderKegDetonatedServer?.Invoke(shipTeamId, attackerPeerId, boomPos);
        }

        private static void HandleShipSunkServer(int shipTeamId, string attackerPeerId)
        {
            Ship ship = GetShipForTeam(shipTeamId);
            if (ship != null && !GUIManager.IsHeadless())
            {
                // Spawn the cohesive capsize sink animation BEFORE destroying anchored raft pieces and deck
                // mounts so every visible deck plank, bulwark wall, railing, and mount clones cleanly onto
                // the rolling sinkRoot and hides its live renderers (zero detached floating slabs!).
                FloodShipClass sunkClass = GetTeamShipClass(shipTeamId);
                bool useBargeHull = ship.transform.Find(FloodCustomModelBuilder.VikingBargeHullObjectName) != null;
                FloodSpatialAudioVfx.PlayShipCapsizeSinkAnimation(
                    ZNetScene.instance,
                    sunkClass,
                    ship.transform.position,
                    ship.transform.rotation,
                    useBargeHull);
            }

            for (int i = MountedCatapults.Count - 1; i >= 0; i--)
            {
                MountedCatapult mount = MountedCatapults[i];
                if (mount != null && mount.TeamId == shipTeamId)
                {
                    if (mount.Catapult != null)
                    {
                        DestroyNetworkedObject(mount.Catapult.gameObject, mount.NetView);
                    }

                    MountedCatapults.RemoveAt(i);
                }
            }

            for (int i = MountedPowderKegs.Count - 1; i >= 0; i--)
            {
                MountedPowderKeg keg = MountedPowderKegs[i];
                if (keg != null && keg.TeamId == shipTeamId)
                {
                    if (keg.RootObject != null)
                    {
                        DestroyNetworkedObject(keg.RootObject, keg.NetView);
                    }

                    MountedPowderKegs.RemoveAt(i);
                }
            }

            for (int i = MountedDeckPieces.Count - 1; i >= 0; i--)
            {
                MountedDeckPiece deckPiece = MountedDeckPieces[i];
                if (deckPiece != null && deckPiece.TeamId == shipTeamId)
                {
                    if (deckPiece.RootObject != null)
                    {
                        DestroyNetworkedObject(deckPiece.RootObject, deckPiece.NetView);
                    }

                    MountedDeckPieces.RemoveAt(i);
                }
            }

            long sessionId = ZDOMan.instance != null ? ZDOMan.GetSessionID() : 0L;
            for (int i = AnchoredCustomRaftPieces.Count - 1; i >= 0; i--)
            {
                AnchoredCustomRaftPiece raftPiece = AnchoredCustomRaftPieces[i];
                if (raftPiece == null || raftPiece.TeamId == shipTeamId)
                {
                    if (raftPiece != null)
                    {
                        if (raftPiece.RootObject != null || (raftPiece.NetView != null && raftPiece.NetView.IsValid()))
                        {
                            DestroyNetworkedObject(raftPiece.RootObject, raftPiece.NetView);
                        }
                        else if (!raftPiece.ZdoId.IsNone() && ZDOMan.instance != null)
                        {
                            ZDO zdo = ZDOMan.instance.GetZDO(raftPiece.ZdoId);
                            if (zdo != null && zdo.IsValid())
                            {
                                FloodBasinManager.DestroyZdoAndDetachInstance(zdo, sessionId);
                            }
                        }
                    }

                    AnchoredCustomRaftPieces.RemoveAt(i);
                }
            }

            if (ship != null)
            {
                DestroyDrakkarDeckTorchesOnShip(ship);
                InvalidateShipSuperstructureCache(ship);
                FloodCustomModelBuilder.InvalidateHiddenRaftChassisCache(ship);
                DestroyNetworkedObject(ship.gameObject, ship.m_nview);
                SetShipForTeam(shipTeamId, null);
            }

            OnShipSunkServer?.Invoke(shipTeamId, attackerPeerId);
        }

        /// <summary>
        /// Clones every visible anchored custom raft piece, bulwark wall, railing, and mounted deck
        /// object belonging to the sinking ship at <paramref name="worldPos"/> as zero-ZDO children
        /// of <paramref name="sinkRoot"/> AND immediately hides all live renderers on those original
        /// objects (and on any live upright ship at that pose) so zero detached flat deck slabs ever
        /// stay floating horizontally on the water surface while the hull rolls and plunges beneath.
        /// </summary>
        internal static int AttachAndHideCapsizeSuperstructure(
            Vector3 worldPos,
            Quaternion worldRot,
            Transform sinkRoot,
            bool useCustomBargeHull)
        {
            if (GUIManager.IsHeadless() || sinkRoot == null)
            {
                return 0;
            }

            const float matchShipRadiusSq = 12.0f * 12.0f;
            const float footprintHorizRadiusSq = 6.5f * 6.5f;
            const float footprintVertLimit = 5.5f;
            const int maxClonedSuperstructure = 24;

            int matchedTeamId = 0;
            Ship matchedShip = null;
            float bestShipDistSq = matchShipRadiusSq;

            for (int t = 1; t <= MaxTeams; t++)
            {
                Ship candidate = TeamShips[t];
                if (candidate == null)
                {
                    continue;
                }

                float dSq = (candidate.transform.position - worldPos).sqrMagnitude;
                if (dSq < bestShipDistSq)
                {
                    bestShipDistSq = dSq;
                    matchedShip = candidate;
                    matchedTeamId = t;
                }
            }

            if (matchedTeamId == 0)
            {
                for (int i = 0; i < AnchoredCustomRaftPieces.Count; i++)
                {
                    AnchoredCustomRaftPiece rp = AnchoredCustomRaftPieces[i];
                    if (rp == null)
                    {
                        continue;
                    }

                    Vector3 probePos = rp.ParentShip != null
                        ? rp.ParentShip.transform.position
                        : (rp.RootObject != null ? rp.RootObject.transform.position : Vector3.positiveInfinity);
                    float dSq = (probePos - worldPos).sqrMagnitude;
                    if (dSq < bestShipDistSq)
                    {
                        bestShipDistSq = dSq;
                        matchedShip = rp.ParentShip;
                        matchedTeamId = rp.TeamId;
                    }
                }
            }

            if (matchedShip != null && matchedShip.gameObject.activeInHierarchy)
            {
                HideAllRenderersAndParticles(matchedShip.gameObject, sinkRoot);
            }

            var seenIds = new HashSet<int>();
            var collectedPieces = new List<GameObject>(24);

            void TryCollect(GameObject go)
            {
                if (go == null || go.transform.IsChildOf(sinkRoot))
                {
                    return;
                }

                if (seenIds.Add(go.GetInstanceID()))
                {
                    collectedPieces.Add(go);
                }
            }

            for (int i = 0; i < AnchoredCustomRaftPieces.Count; i++)
            {
                AnchoredCustomRaftPiece rp = AnchoredCustomRaftPieces[i];
                if (rp == null || rp.RootObject == null)
                {
                    continue;
                }

                bool matches = (matchedTeamId > 0 && rp.TeamId == matchedTeamId) ||
                               (matchedShip != null && rp.ParentShip == matchedShip) ||
                               IsWithinCapsizeFootprint(rp.RootObject.transform.position, worldPos, footprintHorizRadiusSq, footprintVertLimit);
                if (matches)
                {
                    TryCollect(rp.RootObject);
                }
            }

            for (int i = 0; i < MountedDeckPieces.Count; i++)
            {
                MountedDeckPiece mp = MountedDeckPieces[i];
                if (mp == null || mp.RootObject == null)
                {
                    continue;
                }

                bool matches = (matchedTeamId > 0 && mp.TeamId == matchedTeamId) ||
                               (matchedShip != null && mp.ParentShip == matchedShip) ||
                               IsWithinCapsizeFootprint(mp.RootObject.transform.position, worldPos, footprintHorizRadiusSq, footprintVertLimit);
                if (matches)
                {
                    TryCollect(mp.RootObject);
                }
            }

            for (int i = 0; i < MountedCatapults.Count; i++)
            {
                MountedCatapult mc = MountedCatapults[i];
                if (mc == null || mc.Catapult == null)
                {
                    continue;
                }

                bool matches = (matchedTeamId > 0 && mc.TeamId == matchedTeamId) ||
                               (matchedShip != null && mc.ParentShip == matchedShip) ||
                               IsWithinCapsizeFootprint(mc.Catapult.transform.position, worldPos, footprintHorizRadiusSq, footprintVertLimit);
                if (matches)
                {
                    TryCollect(mc.Catapult.gameObject);
                }
            }

            for (int i = 0; i < ClientCachedMounts.Count; i++)
            {
                ClientCachedMount cm = ClientCachedMounts[i];
                if (cm == null || cm.NetView == null || !cm.NetView.IsValid())
                {
                    continue;
                }

                bool matches = (matchedTeamId > 0 && cm.TeamId == matchedTeamId) ||
                               IsWithinCapsizeFootprint(cm.NetView.transform.position, worldPos, footprintHorizRadiusSq, footprintVertLimit);
                if (matches)
                {
                    TryCollect(cm.NetView.gameObject);
                }
            }

            // Fallback scan of active FloodRaftPieceHoverable instances covers dedicated remote clients
            // where server-only AnchoredCustomRaftPieces is empty.
            IReadOnlyList<FloodRaftPieceHoverable> activeHoverables = FloodRaftPieceHoverable.GetActiveInstances();
            for (int i = 0; i < activeHoverables.Count; i++)
            {
                FloodRaftPieceHoverable hover = activeHoverables[i];
                if (hover == null)
                {
                    continue;
                }

                if (IsWithinCapsizeFootprint(hover.transform.position, worldPos, footprintHorizRadiusSq, footprintVertLimit))
                {
                    TryCollect(hover.gameObject);
                }
            }

            if (collectedPieces.Count == 0)
            {
                return 0;
            }

            Quaternion invWorldRot = Quaternion.Inverse(worldRot);
            int clonedCount = 0;

            for (int i = 0; i < collectedPieces.Count; i++)
            {
                GameObject pieceGo = collectedPieces[i];
                if (pieceGo == null)
                {
                    continue;
                }

                bool visible = HasVisibleNonParticleRenderer(pieceGo);
                if (visible && clonedCount < maxClonedSuperstructure)
                {
                    string cleanName = FloodCatalog.CleanPrefabName(pieceGo.name);
                    Vector3 relPos = invWorldRot * (pieceGo.transform.position - worldPos);
                    Quaternion relRot = invWorldRot * pieceGo.transform.rotation;

                    GameObject cloned = null;
                    if (IsBarrelPontoonPiece(pieceGo))
                    {
                        cloned = FloodCustomModelBuilder.CreateBarrelPontoonClusterInstance(
                            sinkRoot,
                            relPos,
                            relRot);
                    }
                    else if (string.Equals(cleanName, "piece_shieldgenerator", StringComparison.OrdinalIgnoreCase))
                    {
                        cloned = FloodCustomModelBuilder.CreateRunicWardPylonInstance(
                            sinkRoot,
                            relPos,
                            relRot);
                    }
                    else if (!(useCustomBargeHull &&
                               FloodShipwrightMath.ShouldHideOverlappingStarterDeckPlank(cleanName, relPos.y)))
                    {
                        cloned = FloodSpatialAudioVfx.SpawnZeroZdoVisualChild(
                            cleanName,
                            pieceGo.transform.position,
                            pieceGo.transform.rotation,
                            pieceGo.transform.localScale,
                            sinkRoot);
                    }

                    if (cloned != null)
                    {
                        clonedCount++;
                    }
                }

                // Always hide live renderers & particles on every original anchored piece so ZERO
                // detached flat deck slabs or walls remain floating horizontally on the water surface!
                HideAllRenderersAndParticles(pieceGo, sinkRoot);
            }

            return collectedPieces.Count;
        }

        private static bool IsWithinCapsizeFootprint(
            Vector3 candidatePos,
            Vector3 shipPos,
            float maxHorizSq,
            float maxVert)
        {
            float dx = candidatePos.x - shipPos.x;
            float dz = candidatePos.z - shipPos.z;
            float dy = Mathf.Abs(candidatePos.y - shipPos.y);
            return ((dx * dx) + (dz * dz)) <= maxHorizSq && dy <= maxVert;
        }

        private static bool HasVisibleNonParticleRenderer(GameObject root)
        {
            if (root == null || !root.activeInHierarchy)
            {
                return false;
            }

            Renderer[] renderers = root.GetComponentsInChildren<Renderer>(false);
            if (renderers == null)
            {
                return false;
            }

            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer r = renderers[i];
                if (r != null && r.enabled && !(r is ParticleSystemRenderer))
                {
                    return true;
                }
            }

            return false;
        }

        private static void HideAllRenderersAndParticles(GameObject root, Transform skipHierarchy)
        {
            if (root == null)
            {
                return;
            }

            Renderer[] renderers = root.GetComponentsInChildren<Renderer>(true);
            if (renderers != null)
            {
                for (int i = 0; i < renderers.Length; i++)
                {
                    Renderer r = renderers[i];
                    if (r == null || (skipHierarchy != null && r.transform.IsChildOf(skipHierarchy)))
                    {
                        continue;
                    }

                    if (r.enabled)
                    {
                        r.enabled = false;
                    }
                }
            }

            ParticleSystem[] particles = root.GetComponentsInChildren<ParticleSystem>(true);
            if (particles != null)
            {
                for (int i = 0; i < particles.Length; i++)
                {
                    ParticleSystem ps = particles[i];
                    if (ps == null || (skipHierarchy != null && ps.transform.IsChildOf(skipHierarchy)))
                    {
                        continue;
                    }

                    ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                }
            }
        }

        public static Ship TryGetLiveTeamShip(int teamId)
        {
            return ResolveLiveShipForTeam(teamId);
        }

        internal static bool TryGetShipTeamForInstance(Ship ship, out int teamId)
        {
            teamId = 0;
            if (ship == null)
            {
                return false;
            }

            for (int t = 1; t <= MaxTeams; t++)
            {
                if (TeamShips[t] == ship)
                {
                    teamId = t;
                    return true;
                }
            }

            if (ship.m_nview != null && ship.m_nview.IsValid())
            {
                ZDO zdo = ship.m_nview.GetZDO();
                if (zdo != null)
                {
                    int zdoTeam = zdo.GetInt(FloodZdoKeys.ShipTeam, 0);
                    if (IsValidTeam(zdoTeam))
                    {
                        teamId = zdoTeam;
                        return true;
                    }
                }
            }

            return false;
        }

        public static bool TryGetTeamMastStagesForShip(Ship ship, out int mastStages)
        {
            mastStages = 2;
            if (!TryGetShipTeamForInstance(ship, out int teamId))
            {
                return false;
            }

            ShipZoneState state = GetStateForTeam(teamId);
            if (state == null)
            {
                return false;
            }

            mastStages = state.MastStagesRemaining;
            return true;
        }

        internal static void NotifyTeamDeckBallistaFired(int teamId, Vector3 targetWorldPos, float cooldownSec = 3.2f)
        {
            if (GUIManager.IsHeadless() || !IsValidTeam(teamId))
            {
                return;
            }

            Ship ship = ResolveLiveShipForTeam(teamId);
            if (ship == null)
            {
                return;
            }

            Transform ballistaTr = ship.transform.Find(FloodCustomModelBuilder.DeckBallistaObjectName);
            FloodDeckBallistaAnimator anim = ballistaTr != null ? ballistaTr.GetComponent<FloodDeckBallistaAnimator>() : null;
            if (anim != null)
            {
                anim.TriggerFireRecoil(targetWorldPos, cooldownSec);
            }
        }

        internal static void CopyMountedShipwrightTurretsServer(
            List<(int TeamId, Ship ParentShip, GameObject RootObject, Vector3 LocalPos)> dest)
        {
            if (dest == null)
            {
                return;
            }

            dest.Clear();
            for (int i = 0; i < MountedDeckPieces.Count; i++)
            {
                MountedDeckPiece mount = MountedDeckPieces[i];
                if (mount == null ||
                    mount.ParentShip == null ||
                    !string.Equals(mount.MountId, "turret", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                dest.Add((mount.TeamId, mount.ParentShip, mount.RootObject, mount.LocalPosition));
            }
        }

        public static bool TryFindNearestBallistaTargetClient(
            Ship ownerShip,
            Vector3 originWorldPos,
            float maxRangeMeters,
            out Vector3 targetWorldPos)
        {
            targetWorldPos = Vector3.zero;
            int ownerTeam = 0;
            TryGetShipTeamForInstance(ownerShip, out ownerTeam);

            float bestDistSq = maxRangeMeters * maxRangeMeters;
            bool found = false;

            // 1. Live PvE Armada / Overtime monsters
            List<Character> chars = Character.GetAllCharacters();
            if (chars != null)
            {
                for (int i = 0; i < chars.Count; i++)
                {
                    Character c = chars[i];
                    if (c == null || c is Player || c.IsDead() || c.GetHealth() <= 0.05f)
                    {
                        continue;
                    }

                    Vector3 pos = c.GetCenterPoint();
                    float dSq = (pos - originWorldPos).sqrMagnitude;
                    if (dSq < bestDistSq)
                    {
                        bestDistSq = dSq;
                        targetWorldPos = pos;
                        found = true;
                    }
                }
            }

            // 2. Rival live ships
            for (int t = 1; t <= MaxTeams; t++)
            {
                if (ownerTeam > 0 && t == ownerTeam)
                {
                    continue;
                }

                ShipZoneState st = GetStateForTeam(t);
                if (st != null && st.IsSunk)
                {
                    continue;
                }

                Ship rival = ResolveLiveShipForTeam(t);
                if (rival == null || rival == ownerShip)
                {
                    continue;
                }

                Vector3 pos = rival.transform.position + new Vector3(0f, 1.3f, 0f);
                float dSq = (pos - originWorldPos).sqrMagnitude;
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    targetWorldPos = pos;
                    found = true;
                }
            }

            return found;
        }

        private static void CheckShipBoundariesAndIntegrity(int teamId, Ship ship, ShipZoneState state)
        {
            if (state == null || state.IsSunk)
            {
                return;
            }

            if (ship == null)
            {
                state.HullHp = 0f;
                state.IsSunk = true;
                HandleShipSunkServer(teamId, string.Empty);
                BroadcastShipStateWithMetadata(state, null, mastSnapped: false);
                return;
            }

            Vector3 pos = ship.transform.position;
            if (pos.y < CapsizedWaterY)
            {
                state.HullHp = 0f;
                state.IsSunk = true;
                HandleShipSunkServer(teamId, string.Empty);
                BroadcastShipStateWithMetadata(state, ship, mastSnapped: false);
                return;
            }

            if (ship.m_nview != null && ship.m_nview.IsValid() && ship.m_nview.IsOwner())
            {
                EnforceOwnerDriftBoundary(ship);
            }
        }

        private static void BroadcastShipStateWithMetadata(ShipZoneState state, Ship ship, bool mastSnapped)
        {
            if (state == null)
            {
                return;
            }

            Vector3 shipPos = ship != null ? ship.transform.position : _oceanCenter;
            state.OceanCenterX = _oceanCenter.x;
            state.OceanCenterY = _oceanCenter.y;
            state.OceanCenterZ = _oceanCenter.z;
            state.ShipPosX = shipPos.x;
            state.ShipPosY = shipPos.y;
            state.ShipPosZ = shipPos.z;
            state.MastSnapped = mastSnapped;

            OnShipZoneStateChangedServer?.Invoke(state);
            state.MastSnapped = false;
        }

        private static ShipZoneState GetStateForTeam(int teamId)
        {
            return IsValidTeam(teamId) ? TeamShipStates[teamId] : null;
        }

        private static Ship GetShipForTeam(int teamId)
        {
            return IsValidTeam(teamId) ? TeamShips[teamId] : null;
        }

        private static Ship ResolveLiveShipForTeam(int teamId)
        {
            if (!IsValidTeam(teamId))
            {
                return null;
            }

            Ship cached = GetShipForTeam(teamId);
            if (cached != null)
            {
                return cached;
            }

            List<Ship> allShips = Ship.s_currentShips;
            if (allShips != null)
            {
                for (int i = 0; i < allShips.Count; i++)
                {
                    Ship candidate = allShips[i];
                    if (candidate == null || candidate.m_nview == null || !candidate.m_nview.IsValid())
                    {
                        continue;
                    }

                    ZDO zdo = candidate.m_nview.GetZDO();
                    if (zdo != null && zdo.GetInt(FloodZdoKeys.ShipTeam, 0) == teamId)
                    {
                        SetShipForTeam(teamId, candidate);
                        return candidate;
                    }
                }
            }

            return null;
        }

        private static void DestroyNetworkedObject(GameObject go, ZNetView nview)
        {
            if (nview != null && nview.IsValid())
            {
                ZDO zdo = nview.GetZDO();
                if (zdo != null && ZDOMan.instance != null)
                {
                    zdo.SetOwner(ZDOMan.GetSessionID());
                    ZDOMan.instance.DestroyZDO(zdo);
                    return;
                }
            }

            if (go != null)
            {
                if (ZNetScene.instance != null)
                {
                    ZNetScene.instance.Destroy(go);
                }
                else
                {
                    UnityEngine.Object.Destroy(go);
                }
            }
        }
    }
}
