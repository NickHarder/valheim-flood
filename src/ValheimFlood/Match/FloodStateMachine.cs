#nullable disable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using HarmonyLib;
using Jotunn.Managers;
using UnityEngine;
using ValheimFlood.Arena;
using ValheimFlood.Audio;
using ValheimFlood.Combat;
using ValheimFlood.Config;
using ValheimFlood.Core;
using ValheimFlood.UI;

namespace ValheimFlood.Match
{
    /// <summary>
    /// Authoritative match lifecycle state machine for ValheimFlood v1.1.0 across all 4 game modes
    /// (ClassicFlood, TeamFlood, DrakkarWars, PracticeDockyard). Coordinates Build -> FloodRise ->
    /// Fight -> RoundEnd -> MatchOver transitions, O(1) server-authoritative raft graph sync,
    /// cross-mod mutex acquisition/release, 4 Hz water hazard ticks, 10s survival Gold ticks,
    /// 2 Hz water sync, AI 2.0 bot ticks, Naval Twists, Track 3 audio/radar/podium/capture,
    /// and ValheimPartyHub leg orchestration.
    /// </summary>
    public static class FloodStateMachine
    {
        private const float WaterHazardTickIntervalSec = 0.25f;
        private const float WaterSyncIntervalSec = 0.50f;
        private const float ScoreboardSyncIntervalSec = 1.00f;
        private const float DisconnectPruneIntervalSec = 1.00f;
        private const float PlankRepairInterruptMoveMeters = 2.0f;
        private const float PlankRepairInterruptCooldownSec = 3.0f;
        private const float PlankRepairAudioTickSec = 0.60f;
        private const float SuddenTideOvertimeLimitSec = 60.0f;
        private const float TeamTurretFireIntervalSec = 3.2f;
        private const float TeamTurretVolleyDamage = 48f;
        private const float PlankRepairMaxShipDistanceMeters = 4.0f;
        private const float ArmadaAshenEmberIntervalSec = 4.5f;
        private const float ArmadaBoarderRescueMinY = 28.5f;
        private const float ArmadaSkiffAbeamDistanceMeters = 11.0f;
        private const float ReadyVoteClampSeconds = 3.0f;
        private const float ArmadaSyncIntervalSec = 0.50f;
        private const float ArmadaEnemyPollIntervalSec = 0.50f;
        private const float ArmadaTetherIntervalSec = 1.00f;
        private const float ArmadaMaxTetherDistanceMeters = 240.0f;
        private const float ArmadaCrewRespawnSec = 12.0f;
        private const int ArmadaEnemyKillGoldBonus = 40;

        private static readonly int TickPrefabHash = "Tick".GetStableHashCode();
        private static readonly int[] ArmadaBoarderPrefabHashes =
        {
            "Draugr".GetStableHashCode(),
            "Draugr_Ranged".GetStableHashCode(),
            "Skeleton".GetStableHashCode(),
            "Charred_Archer".GetStableHashCode(),
            "Charred_Melee".GetStableHashCode()
        };
        private static readonly string[] ArmadaWaveHornCandidates =
        {
            "sfx_raid_start",
            "sfx_horn",
            "sfx_Gjall_horn"
        };

        public static bool IsOceanShipMode(FloodGameMode mode)
        {
            return mode == FloodGameMode.DrakkarWars || mode == FloodGameMode.RagnarokArmada;
        }

        private sealed class TrackedTurret
        {
            public int PieceId;
            public int TeamId;
            public ZDOID ZdoId;
            public Vector3 WorldPos;
            public float FireTimer;
        }

        // -----------------------------------------------------------------
        // Client-Visible Synced State Properties (Exact Public Contract)
        // -----------------------------------------------------------------

        public static FloodGameMode CurrentMode { get; internal set; } = FloodGameMode.ClassicFlood;
        public static FloodPhase CurrentPhase { get; internal set; } = FloodPhase.Idle;
        public static int CurrentRound { get; internal set; }
        public static int MaxRounds { get; internal set; } = 5;
        public static float PhaseRemainingSec { get; internal set; }
        public static string ActiveArenaOrShipLabel { get; internal set; } = "MeadhallBasin";
        public static int LocalTeamId { get; internal set; }
        public static int LocalPersonalGold { get; internal set; }
        public static int LocalTeamGold { get; internal set; }
        public static HashSet<string> LocalUnlockedItems { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public static TeamBuoyancySummary LocalBuoyancy { get; internal set; }
        public static List<ScoreboardRow> CachedScoreboard { get; } = new List<ScoreboardRow>();
        public static float LocalUtilityCooldownRemaining { get; internal set; }
        public static float PlankRepairChannelProgress { get; internal set; }
        public static bool IsMatchActive => CurrentPhase != FloodPhase.Idle;

        // Auxiliary HUD-friendly synced indicators
        public static int LocalBasaltCharges { get; internal set; } = 1;
        public static bool IsLocalSubmerged { get; internal set; }
        public static int ActiveTeamCount { get; internal set; }
        public static int LocalSurvivingRaftTradeInGold { get; internal set; }

        // Pinned v1.1.0 Public UI Properties (VF2-5b contract)
        public static int LocalReadyCount { get; private set; }
        public static int LocalLivingHumanCount { get; private set; }
        public static FloodPhaseBannerData ActivePhaseBanner { get; private set; }
        public static float ActivePhaseBannerRemainingSec { get; private set; }
        public static FloodMatchAwardsData LatestMatchAwards { get; private set; }
        public static ArmadaWaveSyncData LatestArmadaWaveSync { get; private set; }

        // -----------------------------------------------------------------
        // Server-Authoritative Runtime State
        // -----------------------------------------------------------------

        private static readonly RaftStructuralGraph Graph = new RaftStructuralGraph();
        private static readonly FloodEconomyEngine Economy = new FloodEconomyEngine();
        private static readonly RagnarokArmadaDirector ArmadaDirector = new RagnarokArmadaDirector();
        private static readonly List<ZDOID> ActiveArmadaEnemyZdos = new List<ZDOID>(32);
        private static readonly List<ZDOID> ActiveArmadaPropZdos = new List<ZDOID>(16);
        private static readonly List<(Ship Skiff, bool IsStarboard)> ActiveArmadaSkiffs = new List<(Ship, bool)>(4);
        private static readonly List<(int TeamId, Ship ParentShip, GameObject RootObject, Vector3 LocalPos)> ShipwrightTurretScratch =
            new List<(int, Ship, GameObject, Vector3)>(8);
        private static readonly Dictionary<int, float> ShipwrightTurretCooldownsByTeam = new Dictionary<int, float>(4);
        private static readonly Dictionary<string, float> ArmadaRespawnTimers =
            new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        private static readonly List<string> ArmadaRespawnKeysScratch = new List<string>(8);
        private static readonly Dictionary<int, ZDOID> RaftPieceZdosById = new Dictionary<int, ZDOID>(256);
        private static readonly List<TrackedTurret> ActiveTeamTurrets = new List<TrackedTurret>(8);
        private static readonly Dictionary<string, int> PeerTeams = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> ReadyPeers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, FloodPlayerMatchTelemetry> MatchTelemetry =
            new Dictionary<string, FloodPlayerMatchTelemetry>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> SubmergedPeersLastTick =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<int, RaftCarryoverSnapshot> RoundCarryoverSnapshots =
            new Dictionary<int, RaftCarryoverSnapshot>(8);

        // Pre-allocated zero-GC client scratch buffers
        private static readonly List<RadarBlip> RadarBlipScratch = new List<RadarBlip>(32);
        private static readonly List<Vector3> FlotsamPosScratch = new List<Vector3>(16);
        private static readonly List<(string PrefabName, Vector3 Pos, Quaternion Rot)> SinkTupleScratch =
            new List<(string PrefabName, Vector3 Pos, Quaternion Rot)>(24);

        private static bool _initialized;
        private static FloodGameMode _configuredMode = FloodGameMode.ClassicFlood;
        private static string _configuredBasin = "MeadhallBasin";
        private static FloodShipClass _configuredShipClass = FloodShipClass.Drakkar;
        private static int _configuredBotCount = 2;
        private static int _partyHubRoundOverride;
        private static FloodBalanceData _prePartyHubBalanceSnapshot;
        private static string _lastRoundWinnerBanner = string.Empty;
        private static Vector3 _activeOceanCenter;
        private static Vector3? _pendingOpenWorldAnchor;
        private static bool _suddenTideOvertime;
        public static bool IsSuddenTideOvertime => _suddenTideOvertime;
        private static float _suddenTideElapsed;
        private static float _phaseElapsedSec;
        private static float _waterHazardAccum;
        private static float _waterSyncAccum;
        private static float _survivalGoldAccum;
        private static float _scoreboardSyncAccum;
        private static float _disconnectPruneAccum;
        private static float _serverClock;
        private static float _armadaSyncAccum;
        private static float _armadaPollAccum;
        private static float _armadaTetherAccum;
        private static float _armadaAshenEmberTimer;
        private static int _lastObservedArmadaWave;

        // Local client [P] Deck Plank Repair & spectator state
        private static bool _isChannelingPlankRepair;
        private static bool _wasCrouchingForPlankRepair;
        private static float _plankRepairElapsed;
        private static float _plankRepairAudioAccum;
        private static Vector3 _plankRepairStartPos;
        private static Ship _plankRepairShip;
        private static bool _plankRepairUseShipLocal;
        private static ItemDrop.ItemData _plankRepairPrevRightItem;
        private static ItemDrop.ItemData _plankRepairTempHammer;
        private static float _plankRepairStartHp;
        private static FloodPhase _lastObservedClientPhase = FloodPhase.Idle;
        private static bool _localWasDeadDuringFight;
        private static GameObject _oceanSpectatorPlatform;

        // Cross-sector ZDO-synced warp & arrival hold state (never toggles isKinematic)
        private const float ArrivalHoldMaxSeconds = 3.5f;
        private const float ArrivalHoldZoneFallbackDelaySec = 0.75f;
        private static Coroutine _arrivalHoldCoroutine;
        private static Player _arrivalHoldPlayer;

        public static void Initialize()
        {
            if (_initialized)
            {
                return;
            }

            _initialized = true;

            _configuredMode = FloodConfig.DefaultMode != null ? FloodConfig.DefaultMode.Value : FloodGameMode.ClassicFlood;
            _configuredBasin = FloodConfig.DefaultBasinName != null && !string.IsNullOrWhiteSpace(FloodConfig.DefaultBasinName.Value)
                ? FloodConfig.DefaultBasinName.Value
                : "MeadhallBasin";
            _configuredShipClass = FloodConfig.DefaultShipClass != null ? FloodConfig.DefaultShipClass.Value : FloodShipClass.Drakkar;
            _configuredBotCount = FloodConfig.DefaultBotCount != null ? Mathf.Clamp(FloodConfig.DefaultBotCount.Value, 0, 3) : 2;

            // Wire FloodBuildAndShopService callbacks
            FloodBuildAndShopService.BuildBayCheck = HandleBuildBayCheck;
            FloodBuildAndShopService.TryChargePieceBuild = HandleTryChargePieceBuild;
            FloodBuildAndShopService.OnPieceDismantledRefund = HandlePieceDismantledRefund;
            FloodBuildAndShopService.OnRaftPieceRegistered = HandleRaftPieceRegistered;
            FloodBuildAndShopService.OnRaftPieceDismantled = HandleRaftPieceDismantled;
            FloodBuildAndShopService.LocalPeerIdResolver = FloodRpcBus.ResolveLocalPeerId;

            // Wire FloodDamageFirewall callbacks
            FloodDamageFirewall.ResolvePlayerTeam = ResolveTeamForPeer;
            FloodDamageFirewall.OnRaftPieceDamagedServer = HandleRaftPieceDamagedServer;
            FloodDamageFirewall.OnShipDamagedServer = HandleShipDamagedServer;
            FloodDamageFirewall.OnPowderKegHitServer = HandlePowderKegHitServer;
            FloodDamageFirewall.ResolvePeerIdByUid = FloodRpcBus.ResolvePeerIdFromSender;
            FloodDamageFirewall.ResolvePeerIdByPlayer = ResolvePeerIdFromPlayer;

            // Wire DrakkarShipEngine callbacks
            DrakkarShipEngine.OnShipZoneStateChangedServer = state =>
            {
                if (state != null)
                {
                    FloodRpcBus.BroadcastShipZone(state);
                }
            };
            DrakkarShipEngine.OnPowderKegDetonatedServer = HandlePowderKegDetonatedServer;
            DrakkarShipEngine.OnShipSunkServer = HandleShipSunkServer;
            FloodCustomModelBuilder.OnManualBallistaFireRequested = HandleManualBallistaFire;

            // Wire FloodBotController callbacks
            FloodBotController.OnBotDealtRaftDamageServer = HandleRaftPieceDamagedServer;
            FloodBotController.ResolvePriorityArmadaTargetServer = ResolvePriorityArmadaTargetServer;
            FloodBotController.OnArmadaBotRepairCompletedServer = HandleArmadaBotRepairCompletedServer;

            // Wire v1.1.0 FloodRpcBus server inbound handlers
            FloodRpcBus.OnRegisterPieceReqServer += HandleRegisterPieceReqServer;
            FloodRpcBus.OnDismantlePieceReqServer += HandleDismantlePieceReqServer;
            FloodRpcBus.OnStarterRaftReqServer += HandleStarterRaftReqServer;
            FloodRpcBus.OnHarpoonWinchReqServer += HandleHarpoonWinchReqServer;

            // Wire v1.1.0 FloodRpcBus client inbound handlers
            FloodRpcBus.OnMatchStateSnapshotClient += HandleMatchStateSnapshotClient;
            FloodRpcBus.OnShipZoneSyncClient += HandleShipZoneSyncClient;
            FloodRpcBus.OnRaftSinkVisualsClient += HandleRaftSinkVisualsClient;
            FloodRpcBus.OnGrantConsumableClient += FloodBuildAndShopService.GrantConsumableLocal;
            FloodRpcBus.OnBotSyncClient += FloodBotController.ApplyClientBotSync;
            FloodRpcBus.OnMatchAwardsClient += HandleMatchAwardsClient;
            FloodRpcBus.OnCustomBasinClient += HandleCustomBasinClient;
            FloodRpcBus.OnWindSquallClient += FloodNavalTwistsController.ApplyWindSquallClient;
            FloodRpcBus.OnPhaseBannerClient += HandlePhaseBannerClient;

            // Wire circling serpent dunk audio event
            DynamicWaterController.OnLocalPlayerDunkedInWater += HandleLocalPlayerDunkedInWater;

            FloodRpcBus.RegisterRpcs();
        }

        // -----------------------------------------------------------------
        // Pinned Public UI & PartyHub Entrypoints (VF2-5b & Track 5)
        // -----------------------------------------------------------------

        public static void RequestStarterRaftClient(string templateId, bool clearExisting)
        {
            if (string.IsNullOrWhiteSpace(templateId))
            {
                return;
            }

            if (!GUIManager.IsHeadless())
            {
                FloodSpatialAudioVfx.PlayUiSound("sfx_gui_button");
            }

            FloodRpcBus.SendStarterRaftReq(templateId.Trim(), clearExisting);
        }

        public static string ExecuteCaptureFromUi(string harborName, float radius, bool autoClearBays)
        {
            bool ok = FloodBasinCaptureService.TryCaptureNearbyHarbor(
                harborName,
                radius,
                autoClearBays,
                out BasinCaptureResult captureResult,
                out _,
                out string statusMessage);

            if (ok && captureResult != null && !string.IsNullOrWhiteSpace(captureResult.SanitizedName))
            {
                _configuredBasin = captureResult.SanitizedName;
            }

            if (!GUIManager.IsHeadless())
            {
                FloodSpatialAudioVfx.PlayUiSound("sfx_gui_button", ok ? 1.08f : 0.75f);
            }

            return statusMessage;
        }

        public static void ApplyBalanceToggleFromHostMenu(Action<FloodBalanceData> mutator)
        {
            if (mutator == null)
            {
                return;
            }

            FloodBalanceData next = (FloodBalanceConfig.Current ?? new FloodBalanceData()).Clone();
            mutator(next);

            if (ZNet.instance != null && ZNet.instance.IsServer())
            {
                if (FloodBalanceConfig.SaveToDisk(next, out string err))
                {
                    FloodRpcBus.BroadcastBalanceJson(FloodBalanceConfig.SerializeJson(FloodBalanceConfig.Current));
                    if (!GUIManager.IsHeadless())
                    {
                        FloodHostMenuModal.SetFeedback("Updated live balance & synced to lobby.", true);
                    }
                }
                else if (!GUIManager.IsHeadless())
                {
                    FloodHostMenuModal.SetFeedback($"Failed to save balance: {err}", false);
                }
            }
            else
            {
                FloodRpcBus.SendHostCommand("balance_json", FloodBalanceConfig.SerializeJson(next), string.Empty);
                if (!GUIManager.IsHeadless())
                {
                    FloodHostMenuModal.SetFeedback("Sent live balance update to server.", true);
                }
            }
        }

        public static bool StartLegFromPartyHub(IDictionary<string, object> spec)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return false;
            }

            // Ensure no prior PartyHub twist leaks into a new leg
            RestorePrePartyHubBalanceServer();

            FloodGameMode mode = _configuredMode;
            string arenaOrShip = string.Empty;
            int bots = _configuredBotCount;
            _partyHubRoundOverride = 0;

            if (spec != null)
            {
                if (TryGetSpecString(spec, "SubMode", out string subModeStr) && TryParseMode(subModeStr, out FloodGameMode parsedMode))
                {
                    mode = parsedMode;
                }

                if (TryGetSpecString(spec, "Arena", out string arenaStr) &&
                    !string.IsNullOrWhiteSpace(arenaStr) &&
                    !string.Equals(arenaStr.Trim(), "Random", StringComparison.OrdinalIgnoreCase))
                {
                    arenaOrShip = arenaStr.Trim();
                }

                if (TryGetSpecInt(spec, "Rounds", out int reqRounds) && reqRounds > 0)
                {
                    _partyHubRoundOverride = Mathf.Clamp(reqRounds, 1, 10);
                }

                if (TryGetSpecInt(spec, "Bots", out int reqBots))
                {
                    bots = Mathf.Clamp(reqBots, 0, 3);
                }

                if (TryGetSpecString(spec, "TwistPreset", out string twistPreset) && !string.IsNullOrWhiteSpace(twistPreset))
                {
                    string twistToken = twistPreset.Trim();
                    FloodBalanceData twisted = null;

                    if (string.Equals(twistToken, "HighTide", StringComparison.OrdinalIgnoreCase))
                    {
                        twisted = (FloodBalanceConfig.Current ?? new FloodBalanceData()).Clone();
                        twisted.FloodRiseDurationSec = Mathf.Min(twisted.FloodRiseDurationSec, 9f);
                        twisted.EnableBoilingScaldTide = true;
                    }
                    else if (string.Equals(twistToken, "StormSurge", StringComparison.OrdinalIgnoreCase))
                    {
                        twisted = (FloodBalanceConfig.Current ?? new FloodBalanceData()).Clone();
                        twisted.EnableOdinWindSqualls = true;
                        twisted.EnableMaelstromWhirlpool = true;
                        twisted.EnableLeviathanIslandTwist = true;
                        twisted.WindSquallIntervalSec = Mathf.Min(twisted.WindSquallIntervalSec, 30f);
                    }
                    else if (string.Equals(twistToken, "ChaosWaves", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(twistToken, "ChaosMode", StringComparison.OrdinalIgnoreCase))
                    {
                        twisted = FloodProfileManager.TryLoadProfile("turbo_chaos", out FloodBalanceData turbo, out _) && turbo != null
                            ? turbo.Clone()
                            : (FloodBalanceConfig.Current ?? new FloodBalanceData()).Clone();
                        twisted.EnableLeviathanIslandTwist = true;
                        twisted.EnableYardarmGrappleAndHarpoonWinch = true;
                        twisted.EnableMaelstromWhirlpool = true;
                        twisted.EnableBoilingScaldTide = true;
                        twisted.EnableFlotsamAndGjallOvertime = true;
                        twisted.EnableOdinWindSqualls = true;
                    }
                    else if (FloodProfileManager.TryLoadProfile(twistToken, out FloodBalanceData loaded, out _))
                    {
                        twisted = loaded;
                    }

                    if (twisted != null)
                    {
                        _prePartyHubBalanceSnapshot = (FloodBalanceConfig.Current ?? new FloodBalanceData()).Clone();
                        FloodBalanceConfig.ApplyBalance(twisted);
                        FloodRpcBus.BroadcastBalanceJson(FloodBalanceConfig.SerializeJson(FloodBalanceConfig.Current));
                    }
                }
            }

            if (IsOceanShipMode(mode))
            {
                if (string.Equals(arenaOrShip, "Karve", StringComparison.OrdinalIgnoreCase))
                {
                    arenaOrShip = FloodShipClass.Karve.ToString();
                }
                else if (string.Equals(arenaOrShip, "Drakkar", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(arenaOrShip, "OceanArena", StringComparison.OrdinalIgnoreCase))
                {
                    arenaOrShip = FloodShipClass.Drakkar.ToString();
                }
                else if (string.IsNullOrWhiteSpace(arenaOrShip))
                {
                    arenaOrShip = _configuredShipClass.ToString();
                }
            }
            else if (string.IsNullOrWhiteSpace(arenaOrShip))
            {
                string[] available = FloodBasinManager.ListAvailableBasins();
                arenaOrShip = available != null && available.Length > 0
                    ? available[UnityEngine.Random.Range(0, available.Length)]
                    : _configuredBasin;
            }

            bool started = StartMatchServer(mode, arenaOrShip, bots, out string feedback);
            if (!started)
            {
                _partyHubRoundOverride = 0;
                RestorePrePartyHubBalanceServer();
                Jotunn.Logger.LogWarning($"[ValheimFlood] PartyHub StartLegServer failed: {feedback}");
            }

            return started;
        }

        public static void StopLegFromPartyHub(string reason)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return;
            }

            bool isPlaylistRotate = string.Equals(reason, "PlaylistRotate", StringComparison.OrdinalIgnoreCase);
            string winnerBanner = _lastRoundWinnerBanner;

            _partyHubRoundOverride = 0;
            StopMatchServer(string.IsNullOrWhiteSpace(reason) ? "Stopped by ValheimPartyHub" : reason);
            RestorePrePartyHubBalanceServer();

            if (isPlaylistRotate && !string.IsNullOrWhiteSpace(winnerBanner))
            {
                string summary = $"ValheimFlood Round Winner: {winnerBanner}";
                Jotunn.Logger.LogInfo("[ValheimFlood] " + summary);
                if (!GUIManager.IsHeadless())
                {
                    Player local = Player.m_localPlayer;
                    if (local != null)
                    {
                        local.Message(MessageHud.MessageType.Center, summary, 0, null, false);
                    }

                    FloodHudOverlay.ShowToast(summary, 4.0f);
                }
            }
        }

        private static void RestorePrePartyHubBalanceServer()
        {
            if (_prePartyHubBalanceSnapshot == null)
            {
                return;
            }

            FloodBalanceData restored = _prePartyHubBalanceSnapshot;
            _prePartyHubBalanceSnapshot = null;
            FloodBalanceConfig.ApplyBalance(restored);
            if (ZNet.instance != null && ZNet.instance.IsServer())
            {
                FloodRpcBus.BroadcastBalanceJson(FloodBalanceConfig.SerializeJson(FloodBalanceConfig.Current));
            }
        }

        // -----------------------------------------------------------------
        // Server Authoritative Lifecycle (Start / Stop / Skip / Tick)
        // -----------------------------------------------------------------

        public static bool StartMatchServer(FloodGameMode mode, string arenaOrShip, int botCount, out string feedback)
        {
            feedback = string.Empty;

            if (ZNet.instance == null || !ZNet.instance.IsServer())
            {
                feedback = "Only the server or listen-host can start a ValheimFlood match.";
                return false;
            }

            if (!FloodCrossModMutex.TryAcquire(out string blockingMod))
            {
                feedback = $"[ValheimFlood] Cannot start: '{blockingMod}' is currently active. Stop '{blockingMod}' first.";
                return false;
            }

            try
            {
                FloodBalanceData balance = FloodBalanceConfig.Current ?? new FloodBalanceData();
                _configuredMode = mode;
                _configuredBotCount = Mathf.Clamp(botCount, 0, 3);

                if (IsOceanShipMode(mode))
                {
                    _configuredShipClass = ParseShipClass(arenaOrShip, _configuredShipClass);
                    ActiveArenaOrShipLabel = _configuredShipClass.ToString();
                }
                else
                {
                    _configuredBasin = FloodBasinManager.ResolveBasinName(
                        string.IsNullOrWhiteSpace(arenaOrShip) ? _configuredBasin : arenaOrShip);
                    ActiveArenaOrShipLabel = _configuredBasin;
                }

                // Clear any residual round/match state before starting fresh.
                CleanupRoundEntitiesServer();
                FloodBotController.ResetMatchProgression();
                Graph.Clear();
                RaftPieceZdosById.Clear();
                ActiveTeamTurrets.Clear();
                Economy.InitializeMatch(mode, balance);
                PeerTeams.Clear();
                ReadyPeers.Clear();
                MatchTelemetry.Clear();
                SubmergedPeersLastTick.Clear();
                RoundCarryoverSnapshots.Clear();
                LocalSurvivingRaftTradeInGold = 0;
                ArmadaDirector.Reset();
                ArmadaRespawnTimers.Clear();
                LatestArmadaWaveSync = null;
                _lastObservedArmadaWave = 0;
                LatestMatchAwards = null;
                ActivePhaseBanner = null;
                ActivePhaseBannerRemainingSec = 0f;
                _lastRoundWinnerBanner = string.Empty;

                CurrentMode = mode;
                CurrentRound = 1;
                MaxRounds = _partyHubRoundOverride > 0
                    ? _partyHubRoundOverride
                    : (mode == FloodGameMode.RagnarokArmada
                        ? 1
                        : Mathf.Clamp(
                            FloodConfig.DefaultRoundCount != null ? FloodConfig.DefaultRoundCount.Value : balance.RoundsPerMatch,
                            1,
                            25));
                _partyHubRoundOverride = 0;

                RefreshHeadlessReferencePositionServer();
                RegisterConnectedParticipantsServer(mode);

                // Snapshot local listen-host player safely before modifying inventory or teleporting.
                Player localPlayer = !GUIManager.IsHeadless() ? Player.m_localPlayer : null;
                if (localPlayer != null && !CharacterSnapshotService.HasActiveSnapshot)
                {
                    CharacterSnapshotService.CaptureLocalSnapshot(localPlayer);
                }

                FloodDamageFirewall.IsMatchActive = true;
                FloodDamageFirewall.ActiveMode = mode;
                FloodDamageFirewall.AllowWaterHazardDamage = false;

                FloodRpcBus.BroadcastBalanceJson(FloodBalanceConfig.SerializeJson(balance));

                // FL-4: Broadcast assigned teams & economies BEFORE VF_MatchState so remote clients
                // know their authoritative LocalTeamId before teleporting!
                BroadcastAllEconomiesServer();

                if (!BeginRoundServer(balance, out string roundErr))
                {
                    StopMatchServer(roundErr);
                    feedback = roundErr;
                    return false;
                }

                BroadcastScoreboardNowServer();
                feedback = $"Started {mode} ({ActiveArenaOrShipLabel}, Round 1/{MaxRounds}).";
                Jotunn.Logger.LogInfo("[ValheimFlood] " + feedback);
                return true;
            }
            catch (Exception ex)
            {
                Jotunn.Logger.LogError($"[ValheimFlood] StartMatchServer failed: {ex}");
                StopMatchServer("Match startup error");
                feedback = $"Failed to start ValheimFlood: {ex.Message}";
                return false;
            }
        }

        public static void StopMatchServer(string reason = "Stopped by host")
        {
            bool wasActive = IsMatchActive || FloodCrossModMutex.IsOwnedByFlood();

            CleanupRoundEntitiesServer();
            ResetHeadlessReferencePositionServer();
            RestorePrePartyHubBalanceServer();
            FloodBotController.ResetMatchProgression();
            Graph.Clear();
            RaftPieceZdosById.Clear();
            ActiveTeamTurrets.Clear();
            ShipwrightTurretCooldownsByTeam.Clear();
            ActiveArmadaSkiffs.Clear();
            PeerTeams.Clear();
            ReadyPeers.Clear();
            SubmergedPeersLastTick.Clear();
            RoundCarryoverSnapshots.Clear();
            LocalSurvivingRaftTradeInGold = 0;
            ArmadaDirector.Reset();
            ArmadaRespawnTimers.Clear();
            LatestArmadaWaveSync = null;
            _lastObservedArmadaWave = 0;
            _partyHubRoundOverride = 0;
            _lastRoundWinnerBanner = string.Empty;
            _pendingOpenWorldAnchor = null;

            FloodBuildAndShopService.Reset();
            FloodDamageFirewall.Reset();
            DynamicWaterController.ResetToDry();
            DynamicWaterController.IsBuildSafetyWarpActive = false;
            DynamicWaterController.IsSkySwimmingActive = false;
            OceanLocatorService.RestoreVanillaWind();
            FloodBasinManager.SetSkyBasinActiveClient(false);
            FloodAtmosphereController.Reset();
            FloodTacticalRadar.RestoreOriginalMap();
            FloodSpatialAudioVfx.Cleanup();
            DestroyOceanSpectatorPlatform();

            CurrentPhase = FloodPhase.Idle;
            CurrentRound = 0;
            PhaseRemainingSec = 0f;
            _suddenTideOvertime = false;
            _suddenTideElapsed = 0f;
            _phaseElapsedSec = 0f;
            LocalReadyCount = 0;
            LocalLivingHumanCount = 0;
            ActivePhaseBanner = null;
            ActivePhaseBannerRemainingSec = 0f;
            CancelLocalPlankRepair(applyPenalty: false);
            LocalUtilityCooldownRemaining = 0f;
            LocalBuoyancy = null;
            IsLocalSubmerged = false;
            _localWasDeadDuringFight = false;

            if (!GUIManager.IsHeadless() && Player.m_localPlayer != null)
            {
                CancelArrivalHold();
                FloodBuildAndShopService.ClearBuildNoPlacementCost(Player.m_localPlayer);
                if (CharacterSnapshotService.HasActiveSnapshot)
                {
                    CharacterSnapshotService.RestoreLocalSnapshot(Player.m_localPlayer, saveAfterRestore: false);
                }
            }

            if (ZNet.instance != null && ZNet.instance.IsServer())
            {
                FloodRpcBus.BroadcastWaterState(FloodBasinManager.DryWaterWorldY, FloodBasinManager.DryWaterWorldY, 0f, false);
                FloodRpcBus.BroadcastMatchState(CurrentMode, FloodPhase.Idle, 0, MaxRounds, 0f, ActiveArenaOrShipLabel, 0);
            }

            FloodCrossModMutex.ReleaseIfOwned();

            if (wasActive)
            {
                Jotunn.Logger.LogInfo($"[ValheimFlood] Match stopped: {reason}");
                ShowLocalCenterMessage($"ValheimFlood ended: {reason}");
            }
        }

        public static void GrantBonusGoldForTestingServer(int amount)
        {
            if (amount <= 0 || ZNet.instance == null || !ZNet.instance.IsServer() || !IsMatchActive)
            {
                return;
            }

            foreach (PlayerMatchState p in Economy.Players.Values)
            {
                if (p == null || p.IsBot || string.IsNullOrEmpty(p.PeerId))
                {
                    continue;
                }

                Economy.RefundBuildPiece(p.PeerId, p.TeamId, amount);
                BroadcastSingleEconomyServer(p.PeerId);
            }
        }

        public static void SkipBuildPhaseServer()
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return;
            }

            FloodBalanceData balance = FloodBalanceConfig.Current ?? new FloodBalanceData();
            if (CurrentPhase == FloodPhase.Build)
            {
                TransitionToFloodRiseServer(balance);
            }
            else if (CurrentPhase == FloodPhase.Lobby && CurrentMode == FloodGameMode.DrakkarWars)
            {
                TransitionToDrakkarFightServer(balance);
            }
            else if (CurrentPhase == FloodPhase.Lobby && CurrentMode == FloodGameMode.RagnarokArmada)
            {
                TransitionToArmadaFightServer(balance);
            }
        }

        public static void TickServer(float dt)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer() || !IsMatchActive || dt <= 0f)
            {
                return;
            }

            _serverClock += dt;
            _phaseElapsedSec += dt;
            RefreshHeadlessReferencePositionServer();
            FloodBalanceData balance = FloodBalanceConfig.Current ?? new FloodBalanceData();

            // Periodic disconnect pruning & late-joiner spectator registration
            _disconnectPruneAccum += dt;
            if (_disconnectPruneAccum >= DisconnectPruneIntervalSec)
            {
                _disconnectPruneAccum = 0f;
                PruneDisconnectedPeersServer();
            }

            // Periodic 1 Hz scoreboard sync
            _scoreboardSyncAccum += dt;
            if (_scoreboardSyncAccum >= ScoreboardSyncIntervalSec)
            {
                _scoreboardSyncAccum = 0f;
                BroadcastScoreboardNowServer();
            }

            // Mode-specific entity ticks
            if (IsOceanShipMode(CurrentMode))
            {
                DrakkarShipEngine.TickServer(dt, balance);
                bool runMaelstrom = CurrentMode == FloodGameMode.DrakkarWars
                    ? balance.EnableMaelstromWhirlpool
                    : (ArmadaDirector.ActiveHazardsBitmask & ArmadaWaveSyncData.HazardMaelstrom) != 0;
                if (CurrentPhase == FloodPhase.Fight && runMaelstrom)
                {
                    DrakkarShipEngine.TickMaelstromAndWinchServer(
                        dt,
                        true,
                        balance.MaelstromRadiusMeters,
                        balance.MaelstromEyeRadiusMeters,
                        balance.MaelstromEyeCrushDps,
                        balance.HarpoonWinchForce);
                }
                else if (DrakkarShipEngine.IsMaelstromActive || DrakkarShipEngine.IsWinchActive)
                {
                    DrakkarShipEngine.DeactivateMaelstromAndWinchServer();
                }
            }
            else
            {
                DynamicWaterController.TickServer(dt, _suddenTideOvertime);
                FloodBasinManager.TickBuildBayClutterSweep();

                if (DrakkarShipEngine.IsCoastalSailingActive)
                {
                    DrakkarShipEngine.TickCoastalSailingServer(dt, balance);
                }

                if (CurrentPhase == FloodPhase.FloodRise || CurrentPhase == FloodPhase.Fight)
                {
                    _waterSyncAccum += dt;
                    if (_waterSyncAccum >= WaterSyncIntervalSec)
                    {
                        _waterSyncAccum = 0f;
                        FloodRpcBus.BroadcastWaterState(
                            DynamicWaterController.CurrentWaterY,
                            DynamicWaterController.TargetWaterY,
                            DynamicWaterController.CurrentRiseRate,
                            DynamicWaterController.IsFloodActive);
                    }
                }
            }

            // Track 4 Naval Twists server tick (Leviathan, Boiling Tide, Flotsam, Gjall Overtime, Wind Squalls)
            // RagnarokArmada orchestrates its own wave-timed Flotsam/Squalls/Maelstrom/Leviathan.
            if (CurrentMode != FloodGameMode.RagnarokArmada)
            {
                FloodNavalTwistsController.TickServer(
                    dt,
                    CurrentMode,
                    CurrentPhase,
                    _phaseElapsedSec,
                    _suddenTideOvertime,
                    ActiveArenaOrShipLabel,
                    GetActiveArenaCenter(),
                    DynamicWaterController.CurrentWaterY,
                    Graph,
                    HandleTwistStructureDamageServer,
                    HandleTwistTeamRewardServer,
                    BroadcastPhaseBannerServer);
            }

            // AI 2.0 Bots tick (Multi-mode Jarls, 3-role Drakkar crew, & RagnarokArmada friendly crew)
            Vector3 playerTarget = ResolvePrimaryPlayerTargetPos();
            FloodBotController.TickServer(dt, CurrentPhase, CurrentMode, playerTarget, balance);

            // Placed team auto-turrets & Shipwright deck ballistas fire across all Fight phases (moving ships + Armada).
            if (CurrentPhase == FloodPhase.Fight)
            {
                TickActiveTeamTurretsServer(dt);
            }

            // Phase timer advancement
            PhaseRemainingSec = Mathf.Max(0f, PhaseRemainingSec - dt);

            switch (CurrentPhase)
            {
                case FloodPhase.Lobby:
                    if (PhaseRemainingSec <= 0f)
                    {
                        if (CurrentMode == FloodGameMode.DrakkarWars)
                        {
                            TransitionToDrakkarFightServer(balance);
                        }
                        else if (CurrentMode == FloodGameMode.RagnarokArmada)
                        {
                            TransitionToArmadaFightServer(balance);
                        }
                        else
                        {
                            TransitionToFloodRiseServer(balance);
                        }
                    }
                    break;

                case FloodPhase.Build:
                    if (PhaseRemainingSec <= 0f)
                    {
                        TransitionToFloodRiseServer(balance);
                    }
                    break;

                case FloodPhase.FloodRise:
                    if (PhaseRemainingSec <= 0f)
                    {
                        TransitionToFloodFightServer(balance);
                    }
                    break;

                case FloodPhase.Fight:
                    TickFightPhaseServer(dt, balance);
                    break;

                case FloodPhase.RoundEnd:
                    if (PhaseRemainingSec <= 0f)
                    {
                        if (CurrentRound < MaxRounds)
                        {
                            CurrentRound++;
                            Economy.ResetForNewRound();
                            CleanupRoundEntitiesServer();
                            Graph.Clear();
                            RaftPieceZdosById.Clear();
                            ActiveTeamTurrets.Clear();
                            BroadcastAllEconomiesServer();
                            if (!BeginRoundServer(balance, out string err))
                            {
                                StopMatchServer(err);
                            }
                        }
                        else
                        {
                            EnterMatchOverServer();
                        }
                    }
                    break;

                case FloodPhase.MatchOver:
                    if (PhaseRemainingSec <= 0f)
                    {
                        StopMatchServer("Match complete");
                    }
                    break;
            }
        }

        // -----------------------------------------------------------------
        // Client Tick (Input Hotkeys, Utility [P], Water Vignette, Radar, Audio)
        // -----------------------------------------------------------------

        public static void TickClient(float dt)
        {
            if (dt <= 0f)
            {
                return;
            }

            // Smooth client countdown between match-state RPCs on non-server peers.
            if (IsMatchActive && (ZNet.instance == null || !ZNet.instance.IsServer()))
            {
                PhaseRemainingSec = Mathf.Max(0f, PhaseRemainingSec - dt);
            }

            if (LocalUtilityCooldownRemaining > 0f)
            {
                LocalUtilityCooldownRemaining = Mathf.Max(0f, LocalUtilityCooldownRemaining - dt);
            }

            if (ActivePhaseBannerRemainingSec > 0f)
            {
                ActivePhaseBannerRemainingSec = Mathf.Max(0f, ActivePhaseBannerRemainingSec - dt);
                if (ActivePhaseBannerRemainingSec <= 0f)
                {
                    ActivePhaseBanner = null;
                }
            }

            if (GUIManager.IsHeadless())
            {
                return;
            }

            FloodBalanceData balance = FloodBalanceConfig.Current ?? new FloodBalanceData();

            // Client-side AI 2.0 Viking visual proxies & naval twist visuals
            FloodBotController.TickClientVisuals(dt);
            FloodNavalTwistsController.TickClient(dt);
            if (IsMatchActive && IsOceanShipMode(CurrentMode))
            {
                DrakkarShipEngine.TickClient(dt);
                Player localShipPlayer = Player.m_localPlayer;
                if (CurrentPhase == FloodPhase.Lobby &&
                    _arrivalHoldCoroutine == null &&
                    localShipPlayer != null &&
                    !localShipPlayer.IsDead() &&
                    localShipPlayer.transform.position.y < 27.5f)
                {
                    Vector3 deckPos = DrakkarShipEngine.GetTeamDeckSpawn(GetLocalTeamOrDefault());
                    if (deckPos.sqrMagnitude > 0.01f && deckPos.y >= 29.5f)
                    {
                        TeleportLocalPlayer(localShipPlayer, deckPos);
                    }
                }
            }
            else if (IsMatchActive)
            {
                FloodBasinManager.TickBuildBayClutterSweep();
                if (DrakkarShipEngine.IsCoastalSailingActive)
                {
                    DrakkarShipEngine.TickClient(dt);
                }
            }

            // Dynamic MusicMan & indoor sky-wind suppression
            FloodAtmosphereController.UpdateAtmosphere(
                dt,
                IsMatchActive,
                CurrentMode,
                CurrentPhase,
                _suddenTideOvertime,
                balance.EnableDynamicMusicAndIndoorAudio);

            // Update rising-water 3D audio loop during FloodRise
            if (IsMatchActive && !IsOceanShipMode(CurrentMode) &&
                CurrentPhase == FloodPhase.FloodRise && FloodSpatialAudioVfx.IsRisingWaterLoopActive)
            {
                float normRate = Mathf.Clamp01(Mathf.Abs(DynamicWaterController.CurrentRiseRate) / 1.0f);
                FloodSpatialAudioVfx.UpdateRisingWaterLoop(DynamicWaterController.GetWaterAudioPosition(), normRate);
            }

            Player local = Player.m_localPlayer;
            if (local == null)
            {
                IsLocalSubmerged = false;
                CancelLocalPlankRepair(applyPenalty: false);
                FloodTacticalRadar.UpdateRadar(dt, false, false, Vector3.zero, 55f, Vector3.zero, 0f, null);
                return;
            }

            // FL-5: Spectator Balcony respawn warp if local player died during active FloodRise/Fight
            if (IsMatchActive && (CurrentPhase == FloodPhase.FloodRise || CurrentPhase == FloodPhase.Fight))
            {
                if (local.IsDead())
                {
                    _localWasDeadDuringFight = true;
                }
                else if (_localWasDeadDuringFight)
                {
                    _localWasDeadDuringFight = false;
                    if (CurrentMode == FloodGameMode.RagnarokArmada)
                    {
                        TeleportLocalPlayer(local, DrakkarShipEngine.GetTeamDeckSpawn(1));
                        FloodHudOverlay.ShowToast("Respawned aboard the Flagship — hold the line!", 3.0f);
                    }
                    else
                    {
                        WarpLocalPlayerToSpectatorBalcony(local);
                    }
                }
            }
            else
            {
                _localWasDeadDuringFight = false;
            }

            // Track local water submersion for HUD vignette & dunked "stagger" flail
            // Suppress whenever standing dry on a ship/raft or clearly above water surface.
            bool standingDryOnShip = local.GetStandingOnShip() != null ||
                                     local.transform.position.y >= DynamicWaterController.CurrentWaterY + 0.25f;
            IsLocalSubmerged = IsMatchActive &&
                               !IsOceanShipMode(CurrentMode) &&
                               !standingDryOnShip &&
                               DynamicWaterController.IsPointSubmerged(local.transform.position);

            if (IsLocalSubmerged && (CurrentPhase == FloodPhase.FloodRise || CurrentPhase == FloodPhase.Fight))
            {
                FloodSpatialAudioVfx.PlayDunkStaggerAndCameraRoll(local.transform.position, forceImmediate: false);
            }

            // Update 4 Hz 128x128 Tactical Minimap Radar
            UpdateClientTacticalRadar(dt, local, balance);

            // Process active [P] Deck Plank Repair channel
            if (_isChannelingPlankRepair)
            {
                TickLocalPlankRepairChannel(local, dt);
            }

            // Hotkey polling (blocked while typing in chat/console/menus)
            if (IsUiCapturingTextInput())
            {
                return;
            }

            if (Input.GetKeyDown(KeyCode.Escape))
            {
                if (FloodHostMenuModal.IsOpen)
                {
                    FloodHostMenuModal.Close();
                }
                else if (FloodShopModal.IsOpen)
                {
                    FloodShopModal.Close();
                }
            }

            KeyCode menuKey = FloodConfig.MenuKey != null ? FloodConfig.MenuKey.Value : KeyCode.F7;
            if (Input.GetKeyDown(menuKey))
            {
                FloodHostMenuModal.Toggle();
            }

            // Suppress letter hotkeys while [F7] Host Menu is open (protects profile/harbor TextFields)
            if (FloodHostMenuModal.IsOpen)
            {
                return;
            }

            KeyCode shopKey = FloodConfig.ShopKey != null ? FloodConfig.ShopKey.Value : KeyCode.N;
            if (Input.GetKeyDown(shopKey))
            {
                FloodShopModal.Toggle();
            }

            if (FloodShopModal.IsOpen)
            {
                return;
            }

            KeyCode scoreKey = FloodConfig.ScoreboardKey != null ? FloodConfig.ScoreboardKey.Value : KeyCode.O;
            if (Input.GetKeyDown(scoreKey))
            {
                FloodHudOverlay.ToggleScoreboard();
            }

            KeyCode utilKey = FloodConfig.UtilityKey != null ? FloodConfig.UtilityKey.Value : KeyCode.P;
            if (IsMatchActive && Input.GetKeyDown(utilKey))
            {
                TryTriggerLocalUtility(local);
            }
        }

        // -----------------------------------------------------------------
        // Chat / Console Command Executor (/flood & flood)
        // -----------------------------------------------------------------

        public static string ExecuteCommand(string[] args, bool isLocalAdmin)
        {
            if (args == null || args.Length == 0)
            {
                return "Usage: /flood <start|here|stop|practice|mode|basin|arena|capture|ship|bots|ready|skip|shop|profile|status|menu>";
            }

            string sub = args[0].Trim().ToLowerInvariant();
            bool isServer = ZNet.instance != null && ZNet.instance.IsServer();

            switch (sub)
            {
                case "menu":
                    if (!GUIManager.IsHeadless())
                    {
                        FloodHostMenuModal.Toggle();
                        return $"Toggled ValheimFlood Host Menu [{FloodConfig.MenuKeyLabel}].";
                    }
                    return "Host Menu is unavailable on headless servers.";

                case "shop":
                    if (!GUIManager.IsHeadless())
                    {
                        FloodShopModal.Toggle();
                        return $"Toggled Haldor Shop [{FloodConfig.ShopKeyLabel}].";
                    }
                    return "Haldor Shop is unavailable on headless servers.";

                case "status":
                    return BuildStatusString();

                case "capture":
                {
                    if (args.Length < 2)
                    {
                        return "Usage: /flood capture <name> [radius] [--clear-bays]";
                    }

                    string harborName = args[1];
                    float radius = FloodBasinCaptureService.DefaultCaptureRadius;
                    bool clearBays = false;

                    for (int i = 2; i < args.Length; i++)
                    {
                        string token = args[i].Trim();
                        if (string.Equals(token, "--clear-bays", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(token, "clear", StringComparison.OrdinalIgnoreCase))
                        {
                            clearBays = true;
                        }
                        else if (float.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsedRadius))
                        {
                            radius = parsedRadius;
                        }
                    }

                    return ExecuteCaptureFromUi(harborName, radius, clearBays);
                }

                case "here":
                {
                    if (ZNet.instance == null)
                    {
                        return "Load into a world before starting ValheimFlood.";
                    }

                    FloodGameMode hereMode = IsOceanShipMode(_configuredMode)
                        ? FloodGameMode.ClassicFlood
                        : _configuredMode;
                    int hereBots = _configuredBotCount;

                    if (args.Length >= 2 && TryParseMode(args[1], out FloodGameMode parsedHereMode) && !IsOceanShipMode(parsedHereMode))
                    {
                        hereMode = parsedHereMode;
                    }

                    if (args.Length >= 3 && int.TryParse(args[2], out int parsedHereBots))
                    {
                        hereBots = Mathf.Clamp(parsedHereBots, 0, 3);
                    }

                    Vector3 localPos = !GUIManager.IsHeadless() && Player.m_localPlayer != null
                        ? Player.m_localPlayer.transform.position
                        : Vector3.zero;

                    if (!isServer)
                    {
                        string anchorArg = localPos.sqrMagnitude > 1f
                            ? string.Format(CultureInfo.InvariantCulture, "{0:F1},{1:F1},{2:F1}", localPos.x, localPos.y, localPos.z)
                            : string.Empty;
                        FloodRpcBus.SendHostCommand("here", hereMode.ToString(), anchorArg);
                        return $"Requested OpenWorldCoast {hereMode} match near your shoreline.";
                    }

                    _pendingOpenWorldAnchor = localPos.sqrMagnitude > 1f ? localPos : (Vector3?)null;
                    StartMatchServer(hereMode, FloodBasinManager.OpenWorldCoastBasinName, hereBots, out string hereFb);
                    return hereFb;
                }

                case "start":
                {
                    if (ZNet.instance == null)
                    {
                        return "Load into a world before starting ValheimFlood.";
                    }

                    FloodGameMode mode = _configuredMode;
                    string arenaOrShip = IsOceanShipMode(mode)
                        ? _configuredShipClass.ToString()
                        : _configuredBasin;

                    if (args.Length >= 2)
                    {
                        if (TryParseMode(args[1], out FloodGameMode parsedMode))
                        {
                            mode = parsedMode;
                            arenaOrShip = args.Length >= 3
                                ? args[2]
                                : (IsOceanShipMode(mode) ? _configuredShipClass.ToString() : _configuredBasin);
                        }
                        else
                        {
                            arenaOrShip = args[1];
                        }
                    }

                    if (!isServer)
                    {
                        FloodRpcBus.SendHostCommand("start", mode.ToString(), arenaOrShip);
                        return $"Requested server to start {mode} ({arenaOrShip}).";
                    }

                    StartMatchServer(mode, arenaOrShip, _configuredBotCount, out string fb);
                    return fb;
                }

                case "practice":
                {
                    if (ZNet.instance == null)
                    {
                        return "Load into a world before starting Practice Dockyard.";
                    }

                    if (args.Length >= 2 && TryParseMode(args[1], out FloodGameMode practiceMode) && practiceMode == FloodGameMode.RagnarokArmada)
                    {
                        string shipArg = args.Length >= 3 ? args[2] : _configuredShipClass.ToString();
                        if (!isServer)
                        {
                            FloodRpcBus.SendHostCommand("start", FloodGameMode.RagnarokArmada.ToString(), shipArg);
                            return $"Requested RagnarokArmada solo practice ({shipArg}).";
                        }

                        StartMatchServer(FloodGameMode.RagnarokArmada, shipArg, Math.Max(2, _configuredBotCount), out string armadaFb);
                        return armadaFb;
                    }

                    string basin = args.Length >= 2 ? args[1] : _configuredBasin;
                    int bots = _configuredBotCount > 0 ? _configuredBotCount : 2;
                    if (args.Length >= 3 && int.TryParse(args[2], out int parsedBots))
                    {
                        bots = Mathf.Clamp(parsedBots, 1, 3);
                    }

                    if (!isServer)
                    {
                        FloodRpcBus.SendHostCommand("practice", basin, bots.ToString());
                        return $"Requested Practice Dockyard ({basin}, {bots} bot(s)).";
                    }

                    StartMatchServer(FloodGameMode.PracticeDockyard, basin, bots, out string fb);
                    return fb;
                }

                case "stop":
                    if (!isServer)
                    {
                        FloodRpcBus.SendHostCommand("stop");
                        return "Requested server to stop ValheimFlood.";
                    }

                    StopMatchServer("Stopped via /flood stop");
                    return "ValheimFlood match stopped and world/character restored.";

                case "mode":
                {
                    if (args.Length < 2)
                    {
                        return $"Current mode: {_configuredMode}. Options: classic | team | drakkar | practice | armada";
                    }

                    if (!TryParseMode(args[1], out FloodGameMode nextMode))
                    {
                        return $"Unknown mode '{args[1]}'. Options: classic | team | drakkar | practice | armada";
                    }

                    if (!isServer)
                    {
                        FloodRpcBus.SendHostCommand("mode", nextMode.ToString());
                        return $"Requested mode change to {nextMode}.";
                    }

                    _configuredMode = nextMode;
                    return $"ValheimFlood mode set to {_configuredMode}.";
                }

                case "arena":
                case "basin":
                {
                    string[] available = FloodBasinManager.ListAvailableBasins();
                    if (args.Length < 2)
                    {
                        return $"Current basin: {_configuredBasin}. Available: {string.Join(" | ", available)}";
                    }

                    string resolved = FloodBasinManager.ResolveBasinName(args[1]);
                    if (!isServer)
                    {
                        FloodRpcBus.SendHostCommand("basin", resolved);
                        return $"Requested Sky Basin '{resolved}'.";
                    }

                    _configuredBasin = resolved;
                    return $"ValheimFlood Sky Basin set to {_configuredBasin}.";
                }

                case "ship":
                {
                    if (args.Length < 2)
                    {
                        return $"Current ship class: {_configuredShipClass}. Options: drakkar | longship | karve | raft";
                    }

                    FloodShipClass shipClass = ParseShipClass(args[1], _configuredShipClass);
                    if (!isServer)
                    {
                        FloodRpcBus.SendHostCommand("ship", shipClass.ToString());
                        return $"Requested warship class '{shipClass}'.";
                    }

                    _configuredShipClass = shipClass;
                    return $"Drakkar Wars ship class set to {_configuredShipClass}.";
                }

                case "bots":
                {
                    if (args.Length < 2 || !int.TryParse(args[1], out int botCount))
                    {
                        return $"Current AI bot count: {_configuredBotCount}. Usage: /flood bots <0-3>";
                    }

                    int clamped = Mathf.Clamp(botCount, 0, 3);
                    if (!isServer)
                    {
                        FloodRpcBus.SendHostCommand("bots", clamped.ToString());
                        return $"Requested AI bot count = {clamped}.";
                    }

                    _configuredBotCount = clamped;
                    return $"ValheimFlood AI bot count set to {_configuredBotCount}.";
                }

                case "ready":
                {
                    if (!isServer)
                    {
                        FloodRpcBus.SendHostCommand("ready");
                        return "Sent ready vote to flood!";
                    }

                    return HandleReadyVoteServer(0L);
                }

                case "skip":
                {
                    if (!isServer)
                    {
                        FloodRpcBus.SendHostCommand("skip");
                        return "Requested build phase skip.";
                    }

                    SkipBuildPhaseServer();
                    return "Skipped Build/Prep phase — releasing the tide!";
                }

                case "profile":
                    return ExecuteProfileSubcommand(args, isServer);

                default:
                    return $"Unknown subcommand '{sub}'. Usage: /flood <start|here|stop|practice|mode|basin|arena|capture|ship|bots|ready|skip|shop|profile|status|menu>";
            }
        }

        // -----------------------------------------------------------------
        // Inbound Server RPC Handlers
        // -----------------------------------------------------------------

        public static void HandleHostCommandFromRpc(long senderPeerId, string cmd, string arg1, string arg2)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return;
            }

            string normalizedCmd = (cmd ?? string.Empty).Trim().ToLowerInvariant();
            if (normalizedCmd != "ready" && senderPeerId != 0L && !FloodRpcBus.IsPeerHostOrAdmin(senderPeerId))
            {
                return;
            }

            string feedback = string.Empty;

            switch (normalizedCmd)
            {
                case "here":
                {
                    FloodGameMode hereMode = TryParseMode(arg1, out FloodGameMode parsedHere) && !IsOceanShipMode(parsedHere)
                        ? parsedHere
                        : (IsOceanShipMode(_configuredMode) ? FloodGameMode.ClassicFlood : _configuredMode);

                    Vector3? anchor = TryParseAnchorCsv(arg2);
                    if (!anchor.HasValue)
                    {
                        anchor = ResolveSenderWorldPositionServer(senderPeerId);
                    }

                    _pendingOpenWorldAnchor = anchor;
                    StartMatchServer(hereMode, FloodBasinManager.OpenWorldCoastBasinName, _configuredBotCount, out feedback);
                    break;
                }

                case "start":
                {
                    FloodGameMode mode = TryParseMode(arg1, out FloodGameMode m) ? m : _configuredMode;
                    string arenaOrShip = !string.IsNullOrWhiteSpace(arg2)
                        ? arg2
                        : (IsOceanShipMode(mode) ? _configuredShipClass.ToString() : _configuredBasin);
                    StartMatchServer(mode, arenaOrShip, _configuredBotCount, out feedback);
                    break;
                }

                case "practice":
                {
                    if (TryParseMode(arg1, out FloodGameMode pm) && pm == FloodGameMode.RagnarokArmada)
                    {
                        string ship = !string.IsNullOrWhiteSpace(arg2) ? arg2 : _configuredShipClass.ToString();
                        StartMatchServer(FloodGameMode.RagnarokArmada, ship, Math.Max(2, _configuredBotCount), out feedback);
                        break;
                    }

                    string basin = !string.IsNullOrWhiteSpace(arg1) ? arg1 : _configuredBasin;
                    int bots = int.TryParse(arg2, out int parsed) ? Mathf.Clamp(parsed, 1, 3) : Math.Max(1, _configuredBotCount);
                    StartMatchServer(FloodGameMode.PracticeDockyard, basin, bots, out feedback);
                    break;
                }

                case "stop":
                    StopMatchServer("Stopped by host");
                    feedback = "Match stopped.";
                    break;

                case "mode":
                    if (TryParseMode(arg1, out FloodGameMode nextMode))
                    {
                        _configuredMode = nextMode;
                        feedback = $"Mode set to {_configuredMode}.";
                    }
                    break;

                case "arena":
                case "basin":
                    _configuredBasin = FloodBasinManager.ResolveBasinName(arg1);
                    feedback = $"Basin set to {_configuredBasin}.";
                    break;

                case "placement":
                {
                    string normalizedPlacement = NormalizeBasinPlacementMode(arg1);
                    if (FloodConfig.BasinPlacementMode != null)
                    {
                        FloodConfig.BasinPlacementMode.Value = normalizedPlacement;
                    }
                    feedback = $"Basin placement set to {normalizedPlacement}.";
                    break;
                }

                case "ship":
                    _configuredShipClass = ParseShipClass(arg1, _configuredShipClass);
                    feedback = $"Ship class set to {_configuredShipClass}.";
                    break;

                case "bots":
                    if (int.TryParse(arg1, out int bCount))
                    {
                        _configuredBotCount = Mathf.Clamp(bCount, 0, 3);
                        feedback = $"AI bot count set to {_configuredBotCount}.";
                    }
                    break;

                case "ready":
                    feedback = HandleReadyVoteServer(senderPeerId);
                    break;

                case "skip":
                    SkipBuildPhaseServer();
                    feedback = "Skipped Build/Prep phase.";
                    break;

                case "profile":
                {
                    string action = (arg1 ?? string.Empty).Trim().ToLowerInvariant();
                    if (action == "load")
                    {
                        if (FloodProfileManager.TryLoadProfile(arg2, out FloodBalanceData loaded, out feedback))
                        {
                            FloodBalanceConfig.SaveToDisk(loaded, out _);
                            FloodRpcBus.BroadcastBalanceJson(FloodBalanceConfig.SerializeJson(FloodBalanceConfig.Current));
                        }
                    }
                    else if (action == "save")
                    {
                        FloodProfileManager.SaveProfile(arg2, FloodBalanceConfig.Current, out feedback);
                    }
                    break;
                }

                case "balance_json":
                    if (!string.IsNullOrWhiteSpace(arg1) &&
                        FloodBalanceConfig.TryDeserializeJson(arg1, out FloodBalanceData updated, out _))
                    {
                        FloodBalanceConfig.SaveToDisk(updated, out _);
                        FloodRpcBus.BroadcastBalanceJson(FloodBalanceConfig.SerializeJson(FloodBalanceConfig.Current));
                        feedback = "Updated live balance settings.";
                    }
                    else
                    {
                        feedback = "Invalid balance payload.";
                    }
                    break;
            }

            if (!string.IsNullOrEmpty(feedback))
            {
                Jotunn.Logger.LogInfo("[ValheimFlood] " + feedback);
                if (!GUIManager.IsHeadless() && FloodHostMenuModal.IsOpen)
                {
                    FloodHostMenuModal.SetFeedback(feedback, !feedback.StartsWith("Failed", StringComparison.OrdinalIgnoreCase) && !feedback.Contains("Cannot start"));
                }
            }
        }

        /// <summary>
        /// FL-1 Server-authoritative raft piece placement registration, validation, gold charge,
        /// special system setup (ShieldGenerator fuel / Auto-Turret tracking), and O(1) ZDO indexing.
        /// </summary>
        public static void HandleRegisterPieceReqServer(long senderPeerId, ZDOID zdoId, string prefabName, Vector3 worldPos)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return;
            }

            string peerId = FloodRpcBus.ResolvePeerIdFromSender(senderPeerId);
            int teamId = ResolveTeamForPeer(peerId);
            FloodBalanceData balance = FloodBalanceConfig.Current ?? new FloodBalanceData();

            RaftPieceSpec spec = null;
            bool valid =
                IsMatchActive &&
                CurrentPhase == FloodPhase.Build &&
                !IsOceanShipMode(CurrentMode) &&
                teamId > 0 &&
                FloodCatalog.TryGetRaftPiece(prefabName, out spec) &&
                FloodBasinManager.IsInsideBuildBay(teamId, worldPos) &&
                Graph.GetTeamPieceCount(teamId) < balance.MaxPiecesPerTeam &&
                (spec.TeamCap <= 0 || Graph.GetTeamPieceCount(teamId, spec.PrefabName) < spec.TeamCap) &&
                Economy.TrySpendForBuildPiece(peerId, teamId, spec.CostGold, out _);

            if (!valid)
            {
                DestroyZdoByIdImmediate(zdoId);
                BroadcastSingleEconomyServer(peerId);
                return;
            }

            int pieceId = Graph.AddPiece(teamId, spec.PrefabName, worldPos.x, worldPos.y, worldPos.z, spec);
            if (!zdoId.IsNone())
            {
                RaftPieceZdosById[pieceId] = zdoId;
            }

            ZDO zdo = !zdoId.IsNone() && ZDOMan.instance != null ? ZDOMan.instance.GetZDO(zdoId) : null;
            if (zdo != null && zdo.IsValid())
            {
                zdo.Persistent = false;
                zdo.Set(FloodZdoKeys.RoundPiece, true);
                zdo.Set(FloodZdoKeys.RaftPiece, true);
                zdo.Set(FloodZdoKeys.OwnerTeam, teamId);
                zdo.Set(FloodZdoKeys.PieceId, pieceId);

                ConfigureSpecialRaftPieceZdoServer(pieceId, teamId, spec.PrefabName, worldPos, zdo);
                if (!GUIManager.IsHeadless() && ZNetScene.instance != null)
                {
                    ZNetView inst = ZNetScene.instance.FindInstance(zdo);
                    if (inst != null)
                    {
                        DrakkarShipEngine.AttachRaftPieceHoverable(inst.gameObject, pieceId);
                        if (string.Equals(spec.PrefabName, "fermenter", StringComparison.OrdinalIgnoreCase))
                        {
                            FloodCustomModelBuilder.EnsureBarrelPontoonVisualOnPiece(inst.gameObject);
                        }
                        else if (string.Equals(spec.PrefabName, "piece_shieldgenerator", StringComparison.OrdinalIgnoreCase))
                        {
                            FloodCustomModelBuilder.EnsureRunicWardVisualOnPiece(inst.gameObject);
                        }
                    }
                }
            }

            RefreshLocalSurvivingRaftTradeInGoldServer();
            BroadcastSingleEconomyServer(peerId);
            FloodRpcBus.BroadcastBuoyancy(Graph.GetTeamSummary(teamId));
        }

        /// <summary>
        /// FL-1 Server-authoritative raft piece dismantle, 100% Gold refund, and O(1) ZDO cleanup.
        /// </summary>
        public static void HandleDismantlePieceReqServer(long senderPeerId, int pieceId, ZDOID zdoId, string prefabName)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer() || !IsMatchActive || CurrentPhase != FloodPhase.Build)
            {
                return;
            }

            string peerId = FloodRpcBus.ResolvePeerIdFromSender(senderPeerId);
            int teamId = ResolveTeamForPeer(peerId);
            if (teamId <= 0)
            {
                return;
            }

            int resolvedPieceId = pieceId;
            if (resolvedPieceId <= 0 && !zdoId.IsNone())
            {
                ZDO lookupZdo = ZDOMan.instance != null ? ZDOMan.instance.GetZDO(zdoId) : null;
                if (lookupZdo != null && lookupZdo.IsValid())
                {
                    resolvedPieceId = lookupZdo.GetInt(FloodZdoKeys.PieceId, 0);
                }

                if (resolvedPieceId <= 0)
                {
                    foreach (KeyValuePair<int, ZDOID> kvp in RaftPieceZdosById)
                    {
                        if (kvp.Value == zdoId)
                        {
                            resolvedPieceId = kvp.Key;
                            break;
                        }
                    }
                }
            }

            if (resolvedPieceId <= 0 || !Graph.TryGetNode(resolvedPieceId, out RaftNode node) || node.TeamId != teamId)
            {
                return;
            }

            RaftPieceSpec spec = null;
            if (!FloodCatalog.TryGetRaftPiece(node.PrefabName, out spec))
            {
                FloodCatalog.TryGetRaftPiece(prefabName, out spec);
            }

            Graph.RemovePiece(resolvedPieceId);
            RaftPieceZdosById.Remove(resolvedPieceId);
            RemoveTrackedTurret(resolvedPieceId);
            DestroyZdoByIdImmediate(zdoId);

            int refund = spec != null ? spec.CostGold : FloodBuildAndShopService.GetPieceCostGold(node.PrefabName);
            Economy.RefundBuildPiece(peerId, node.TeamId, refund);

            RefreshLocalSurvivingRaftTradeInGoldServer();
            BroadcastSingleEconomyServer(peerId);
            FloodRpcBus.BroadcastBuoyancy(Graph.GetTeamSummary(node.TeamId));
        }

        /// <summary>
        /// Track 3 Server-authoritative 1-click Starter Raft Blueprint &amp; Coastal Shipwright spawner (`VF_StarterRaftReq`).
        /// </summary>
        public static void HandleStarterRaftReqServer(long senderPeerId, string templateId, bool clearExisting)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer() || !IsMatchActive)
            {
                return;
            }

            FloodBalanceData balance = FloodBalanceConfig.Current ?? new FloodBalanceData();
            if (CurrentPhase != FloodPhase.Build || IsOceanShipMode(CurrentMode))
            {
                return;
            }

            if (FloodShipwrightMath.TryParseShipwrightRequest(
                    templateId,
                    out bool isHullUpgrade,
                    out FloodShipClass hullClass,
                    out string mountId))
            {
                HandleShipwrightRequestServer(senderPeerId, isHullUpgrade, hullClass, mountId, clearExisting, balance);
                return;
            }

            if (!balance.EnableStarterRaftBlueprints)
            {
                return;
            }

            if (!StarterRaftCatalog.TryGetTemplate(templateId, out StarterRaftTemplate template) ||
                template == null ||
                template.IsEmergencyAuto)
            {
                return;
            }

            string peerId = FloodRpcBus.ResolvePeerIdFromSender(senderPeerId);
            int teamId = ResolveTeamForPeer(peerId);
            if (teamId <= 0)
            {
                return;
            }

            if (CurrentRound < template.MinRound)
            {
                if (!GUIManager.IsHeadless() && FloodPeerIdHelper.AreSamePeer(peerId, FloodRpcBus.ResolveLocalPeerId()))
                {
                    FloodShopModal.SetFeedback($"{template.DisplayName} unlocks on Round {template.MinRound}+.", false);
                }

                return;
            }

            if (clearExisting)
            {
                ClearAndRefundTeamRaftServer(peerId, teamId);
            }

            int currentCount = Graph.GetTeamPieceCount(teamId);
            if (currentCount + template.Pieces.Count > balance.MaxPiecesPerTeam)
            {
                if (!GUIManager.IsHeadless() && FloodPeerIdHelper.AreSamePeer(peerId, FloodRpcBus.ResolveLocalPeerId()))
                {
                    FloodShopModal.SetFeedback($"Exceeds max pieces/team ({balance.MaxPiecesPerTeam}). Clear existing raft first!", false);
                }

                return;
            }

            if (!Economy.TrySpendForBuildPiece(peerId, teamId, template.CostGold, out string spendErr))
            {
                if (!GUIManager.IsHeadless() && FloodPeerIdHelper.AreSamePeer(peerId, FloodRpcBus.ResolveLocalPeerId()))
                {
                    FloodShopModal.SetFeedback(spendErr, false);
                    FloodSpatialAudioVfx.PlayUiSound("sfx_gui_button", 0.72f);
                }

                return;
            }

            SpawnStarterTemplatePiecesServer(teamId, template);
            RefreshLocalSurvivingRaftTradeInGoldServer();
            BroadcastSingleEconomyServer(peerId);
            FloodRpcBus.BroadcastBuoyancy(Graph.GetTeamSummary(teamId));

            if (!GUIManager.IsHeadless() && FloodPeerIdHelper.AreSamePeer(peerId, FloodRpcBus.ResolveLocalPeerId()))
            {
                FloodShopModal.SetFeedback($"Deployed {template.DisplayName} (-{template.CostGold}g)!", true);
                FloodSpatialAudioVfx.PlayUiSound("sfx_coins_placed");
                FloodSpatialAudioVfx.SpawnLocalEffect("sfx_build_hammer_wood", FloodBasinManager.GetBuildBayCenter(teamId), Quaternion.identity, 3.0f);
            }
        }

        private static void HandleShipwrightRequestServer(
            long senderPeerId,
            bool isHullUpgrade,
            FloodShipClass hullClass,
            string mountId,
            bool clearExisting,
            FloodBalanceData balance)
        {
            string peerId = FloodRpcBus.ResolvePeerIdFromSender(senderPeerId);
            int teamId = ResolveTeamForPeer(peerId);
            if (teamId <= 0)
            {
                return;
            }

            bool isLocalPeer = !GUIManager.IsHeadless() && FloodPeerIdHelper.AreSamePeer(peerId, FloodRpcBus.ResolveLocalPeerId());
            Vector3 bayCenter = FloodBasinManager.GetBuildBayCenter(teamId);
            Vector3 harborCenter = FloodBasinManager.BasinOrigin;

            if (isHullUpgrade)
            {
                // Credit 100% of surviving custom raft piece salvage trade-in gold toward the Shipwright hull upgrade.
                int tradeInGold = FloodShipwrightMath.ComputeTeamRaftTradeInGold(Graph.GetTeamNodes(teamId));
                int baseCost = DrakkarShipEngine.GetShipwrightHullCost(hullClass);
                int effectiveCost = FloodShipwrightMath.ComputeEffectiveHullUpgradeCost(hullClass, tradeInGold);
                int surplusRefund = tradeInGold > baseCost ? (tradeInGold - baseCost) : 0;

                if (effectiveCost > 0 && !Economy.TrySpendForBuildPiece(peerId, teamId, effectiveCost, out string spendErr))
                {
                    BroadcastSingleEconomyServer(peerId);
                    if (isLocalPeer)
                    {
                        FloodShopModal.SetFeedback(spendErr, false);
                        FloodSpatialAudioVfx.PlayUiSound("sfx_gui_button", 0.72f);
                    }

                    return;
                }

                bool spawned = DrakkarShipEngine.SpawnOrUpgradeCoastalShipwrightHullServer(
                    teamId,
                    hullClass,
                    bayCenter,
                    harborCenter,
                    balance);

                if (!spawned)
                {
                    if (effectiveCost > 0)
                    {
                        Economy.RefundBuildPiece(peerId, teamId, effectiveCost);
                    }

                    BroadcastSingleEconomyServer(peerId);
                    if (isLocalPeer)
                    {
                        FloodShopModal.SetFeedback($"Failed to launch Shipwright {hullClass} hull.", false);
                        FloodSpatialAudioVfx.PlayUiSound("sfx_gui_button", 0.72f);
                    }

                    return;
                }

                if (surplusRefund > 0)
                {
                    Economy.RefundBuildPiece(peerId, teamId, surplusRefund);
                }

                // Clear any remaining custom raft graph nodes for this team since loose vf_raft_piece
                // blocks and dry-dock scaffolds were removed when the Shipwright hull spawned.
                ClearTeamRaftGraphOnlyServer(teamId);
                RefreshLocalSurvivingRaftTradeInGoldServer();

                BroadcastSingleEconomyServer(peerId);
                FloodRpcBus.BroadcastBuoyancy(Graph.GetTeamSummary(teamId));

                if (isLocalPeer)
                {
                    Player local = Player.m_localPlayer;
                    if (local != null && FloodBasinManager.IsInsideBuildBay(teamId, local.transform.position))
                    {
                        Vector3 deckSpawn = DrakkarShipEngine.GetTeamDeckSpawn(teamId);
                        if (deckSpawn.sqrMagnitude > 0.01f)
                        {
                            local.transform.position = deckSpawn + Vector3.up * 0.25f;
                        }
                    }

                    string msg;
                    if (tradeInGold > 0 && effectiveCost > 0)
                    {
                        msg = $"Shipwright hull upgraded to {hullClass} (-{effectiveCost}g after {tradeInGold}g raft trade-in)!";
                    }
                    else if (tradeInGold > 0 && surplusRefund > 0)
                    {
                        msg = $"Shipwright hull upgraded to {hullClass} (FREE + {surplusRefund}g salvage surplus)!";
                    }
                    else if (tradeInGold > 0)
                    {
                        msg = $"Shipwright hull upgraded to {hullClass} (100% covered by {tradeInGold}g raft trade-in)!";
                    }
                    else
                    {
                        msg = effectiveCost > 0
                            ? $"Shipwright hull upgraded to {hullClass} (-{effectiveCost}g)!"
                            : $"Launched Shipwright {hullClass}!";
                    }

                    FloodShopModal.SetFeedback(msg, true);
                    FloodHudOverlay.ShowToast(msg, 3.5f);
                    FloodSpatialAudioVfx.PlayUiSound("sfx_coins_placed");
                    FloodSpatialAudioVfx.SpawnLocalEffect("sfx_build_hammer_wood", bayCenter, Quaternion.identity, 3.0f);
                }
            }
            else
            {
                int cost = DrakkarShipEngine.GetShipwrightMountCost(mountId);
                if (cost <= 0)
                {
                    return;
                }

                if (!Economy.TrySpendForBuildPiece(peerId, teamId, cost, out string spendErr))
                {
                    if (isLocalPeer)
                    {
                        FloodShopModal.SetFeedback(spendErr, false);
                        FloodSpatialAudioVfx.PlayUiSound("sfx_gui_button", 0.72f);
                    }

                    return;
                }

                bool mounted = DrakkarShipEngine.AddCoastalShipwrightMountServer(
                    teamId,
                    mountId,
                    bayCenter,
                    harborCenter,
                    balance);

                if (!mounted)
                {
                    Economy.RefundBuildPiece(peerId, teamId, cost);
                    BroadcastSingleEconomyServer(peerId);
                    if (isLocalPeer)
                    {
                        FloodShopModal.SetFeedback($"Failed to mount Shipwright {mountId}.", false);
                        FloodSpatialAudioVfx.PlayUiSound("sfx_gui_button", 0.72f);
                    }

                    return;
                }

                BroadcastSingleEconomyServer(peerId);
                if (isLocalPeer)
                {
                    string msg = $"Mounted Shipwright {mountId} (-{cost}g)!";
                    FloodShopModal.SetFeedback(msg, true);
                    FloodHudOverlay.ShowToast(msg, 3.0f);
                    FloodSpatialAudioVfx.PlayUiSound("sfx_coins_placed");
                    FloodSpatialAudioVfx.SpawnLocalEffect("sfx_build_hammer_wood", bayCenter, Quaternion.identity, 3.0f);
                }
            }
        }

        public static void HandleShopPurchaseFromRpc(long senderPeerId, string itemId)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer() || !IsMatchActive)
            {
                return;
            }

            string peerId = FloodRpcBus.ResolvePeerIdFromSender(senderPeerId);
            if (!Economy.TryPurchaseShopItem(peerId, itemId, out ShopItemSpec spec, out string reason))
            {
                if (!GUIManager.IsHeadless() && FloodPeerIdHelper.AreSamePeer(peerId, FloodRpcBus.ResolveLocalPeerId()))
                {
                    FloodShopModal.SetFeedback(reason, false);
                    FloodSpatialAudioVfx.PlayUiSound("sfx_gui_button", 0.72f);
                }

                return;
            }

            if (CurrentMode == FloodGameMode.RagnarokArmada)
            {
                foreach (PlayerMatchState p in Economy.Players.Values)
                {
                    BroadcastSingleEconomyServer(p.PeerId);
                }
            }
            else
            {
                BroadcastSingleEconomyServer(peerId);
            }
            if (spec.IsConsumable)
            {
                int qty = Math.Max(1, spec.AmmoCount);
                if (!string.IsNullOrWhiteSpace(spec.PrefabName))
                {
                    FloodRpcBus.SendGrantConsumableToPeer(senderPeerId, spec.PrefabName, qty);
                }

                if (!GUIManager.IsHeadless() && FloodPeerIdHelper.AreSamePeer(peerId, FloodRpcBus.ResolveLocalPeerId()))
                {
                    FloodShopModal.SetFeedback($"Purchased {spec.DisplayName}!", true);
                    FloodSpatialAudioVfx.PlayUiSound("sfx_coins_placed");
                }

                return;
            }

            // Immediately grant non-consumable weapon/utility to listen-host; remote clients receive it on VF_EconomySync.
            if (!GUIManager.IsHeadless() &&
                Player.m_localPlayer != null &&
                FloodPeerIdHelper.AreSamePeer(peerId, FloodRpcBus.ResolveLocalPeerId()))
            {
                FloodBuildAndShopService.GrantSingleShopItem(Player.m_localPlayer, spec);
                FloodShopModal.SetFeedback($"Purchased {spec.DisplayName}!", true);
                FloodSpatialAudioVfx.PlayUiSound("sfx_coins_placed");
            }
        }

        public static void HandleUtilityTriggerFromRpc(long senderPeerId, FloodUtilityKind kind, Vector3 aimPos)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer() || !IsMatchActive)
            {
                return;
            }

            FloodBalanceData balance = FloodBalanceConfig.Current ?? new FloodBalanceData();
            string peerId = FloodRpcBus.ResolvePeerIdFromSender(senderPeerId);
            if (!Economy.Players.TryGetValue(peerId, out PlayerMatchState playerState) || !playerState.IsAlive)
            {
                return;
            }

            if (kind == FloodUtilityKind.BasaltBomb)
            {
                if (IsOceanShipMode(CurrentMode))
                {
                    return;
                }

                float cd = Mathf.Max(2f, balance.BasaltBombCooldownSec);
                if (_serverClock - playerState.LastUtilityUseTime < cd)
                {
                    return;
                }

                if (playerState.BasaltBombCharges <= 0)
                {
                    return;
                }

                if (DynamicWaterController.TrySpawnBasaltPadServer(aimPos, balance.BasaltPadLifetimeSec))
                {
                    playerState.BasaltBombCharges--;
                    playerState.LastUtilityUseTime = _serverClock;
                    BroadcastSingleEconomyServer(peerId);
                }
            }
            else if (kind == FloodUtilityKind.PlankRepair)
            {
                if (!IsOceanShipMode(CurrentMode))
                {
                    return;
                }

                float cd = CurrentMode == FloodGameMode.RagnarokArmada
                    ? Mathf.Clamp(balance.PlankRepairCooldownSec, 2f, 12f)
                    : Mathf.Max(2f, balance.PlankRepairCooldownSec);
                if (_serverClock - playerState.LastUtilityUseTime < cd)
                {
                    return;
                }

                if (DrakkarShipEngine.TryCompletePlankRepairServer(playerState.TeamId, balance))
                {
                    playerState.LastUtilityUseTime = _serverClock;
                    GetOrCreateTelemetry(playerState).RepairsCompleted++;
                    if (CurrentMode == FloodGameMode.RagnarokArmada)
                    {
                        ArmadaDirector.RecordRepairCompleted();
                        BroadcastArmadaWaveSyncNowServer();
                        ShowLocalCenterMessage($"{playerState.DisplayName} repaired Flagship planks (+14% Hull, +25% Rudder)!");
                    }
                    else
                    {
                        ShowLocalCenterMessage($"Team {playerState.TeamId} repaired hull planks (+12% Hull, +20% Rudder)!");
                    }
                }
            }
        }

        public static void HandleHarpoonWinchReqServer(long senderPeerId, ZDOID hitShipZdoId, Vector3 hitPoint)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return;
            }

            if (!IsMatchActive ||
                CurrentMode != FloodGameMode.DrakkarWars ||
                CurrentPhase != FloodPhase.Fight ||
                hitShipZdoId.IsNone() ||
                ZDOMan.instance == null)
            {
                return;
            }

            FloodBalanceData balance = FloodBalanceConfig.Current ?? new FloodBalanceData();
            if (!balance.EnableYardarmGrappleAndHarpoonWinch)
            {
                return;
            }

            ZDO hitShipZdo = ZDOMan.instance.GetZDO(hitShipZdoId);
            if (hitShipZdo == null || !hitShipZdo.IsValid())
            {
                return;
            }

            int teamB = hitShipZdo.GetInt(FloodZdoKeys.ShipTeam, 0);
            if (teamB != 1 && teamB != 2)
            {
                return;
            }

            string peerId = FloodRpcBus.ResolvePeerIdFromSender(senderPeerId);
            if (!Economy.Players.TryGetValue(peerId, out PlayerMatchState pState) || !pState.IsAlive)
            {
                return;
            }

            int teamA = pState.TeamId;
            if ((teamA != 1 && teamA != 2) || teamA == teamB)
            {
                return;
            }

            // Validate hitPoint is plausibly near the target ship and within harpoon winch range of shooter.
            Vector3 shipPos = hitShipZdo.GetPosition();
            if ((shipPos - hitPoint).sqrMagnitude > 25f * 25f)
            {
                hitPoint = shipPos;
            }

            ZNetPeer senderPeer = senderPeerId != 0L ? ZNet.instance.GetPeer(senderPeerId) : null;
            if (senderPeer != null && !senderPeer.m_characterID.IsNone())
            {
                ZDO charZdo = ZDOMan.instance.GetZDO(senderPeer.m_characterID);
                if (charZdo != null && charZdo.IsValid())
                {
                    if ((charZdo.GetPosition() - hitPoint).sqrMagnitude > 48f * 48f)
                    {
                        return;
                    }
                }
            }

            DrakkarShipEngine.TryRegisterHarpoonWinchServer(teamA, teamB, hitPoint);
        }

        public static void OnShutdown()
        {
            CancelArrivalHold();
            CancelLocalPlankRepair(applyPenalty: false);
            ResetHeadlessReferencePositionServer();
            FloodBasinManager.RestoreHiddenBuildBayClutter();
            FloodBasinManager.ClearBuildBayCornerLanterns();
            FloodBasinManager.ClearCoastalHarborDressing();
            FloodBotController.ClearBotsServer();
            FloodBotController.DisposeMaterials();
            FloodBotController.ResetMatchProgression();
            DrakkarShipEngine.CleanupFleetServer();
            FloodNavalTwistsController.ResetAll();
            FloodBuildAndShopService.Reset();
            FloodDamageFirewall.Reset();
            FloodAtmosphereController.Reset();
            FloodTacticalRadar.Dispose();
            FloodSpatialAudioVfx.Cleanup();
            DestroyOceanSpectatorPlatform();

            Graph.Clear();
            RaftPieceZdosById.Clear();
            ActiveTeamTurrets.Clear();
            ShipwrightTurretCooldownsByTeam.Clear();
            ActiveArmadaSkiffs.Clear();
            PeerTeams.Clear();
            ReadyPeers.Clear();
            MatchTelemetry.Clear();
            SubmergedPeersLastTick.Clear();
            ArmadaDirector.Reset();
            ArmadaRespawnTimers.Clear();
            ActiveArmadaEnemyZdos.Clear();
            ActiveArmadaPropZdos.Clear();
            LatestArmadaWaveSync = null;
            _lastObservedArmadaWave = 0;
            CachedScoreboard.Clear();
            LocalUnlockedItems.Clear();

            CurrentPhase = FloodPhase.Idle;
            CurrentRound = 0;
            PhaseRemainingSec = 0f;
            LocalReadyCount = 0;
            LocalLivingHumanCount = 0;
            ActivePhaseBanner = null;
            ActivePhaseBannerRemainingSec = 0f;
            LatestMatchAwards = null;
            _prePartyHubBalanceSnapshot = null;
            _lastRoundWinnerBanner = string.Empty;
            _pendingOpenWorldAnchor = null;
            LocalBuoyancy = null;
            IsLocalSubmerged = false;

            if (!GUIManager.IsHeadless())
            {
                FloodHostMenuModal.Dispose();
                FloodShopModal.Dispose();
            }

            FloodCrossModMutex.ReleaseIfOwned();
        }

        // -----------------------------------------------------------------
        // Client RPC Application Methods (Exact Public Contract + v1.1.0 Events)
        // -----------------------------------------------------------------

        private static void HandleMatchStateSnapshotClient(FloodMatchStateSnapshot snapshot)
        {
            if (snapshot == null)
            {
                return;
            }

            LocalReadyCount = Math.Max(0, snapshot.ReadyCount);
            LocalLivingHumanCount = Math.Max(0, snapshot.LivingHumanCount);

            if (IsOceanShipMode(snapshot.Mode))
            {
                Vector3 oceanCenter = new Vector3(snapshot.OceanCenterX, snapshot.OceanCenterY, snapshot.OceanCenterZ);
                Vector3 redSpawn = new Vector3(snapshot.RedDeckSpawnX, snapshot.RedDeckSpawnY, snapshot.RedDeckSpawnZ);
                Vector3 blueSpawn = new Vector3(snapshot.BlueDeckSpawnX, snapshot.BlueDeckSpawnY, snapshot.BlueDeckSpawnZ);
                if (oceanCenter.sqrMagnitude > 1f)
                {
                    _activeOceanCenter = oceanCenter;
                    DrakkarShipEngine.ApplyClientOceanArena(oceanCenter, redSpawn, blueSpawn);
                }
            }
            else if (snapshot.HasBasinOrigin)
            {
                FloodBasinManager.ApplySyncedBasinOriginClient(
                    new Vector3(snapshot.BasinOriginX, snapshot.BasinOriginY, snapshot.BasinOriginZ));
            }
        }

        public static void ApplySyncedArmadaWave(ArmadaWaveSyncData data)
        {
            if (data == null)
            {
                return;
            }

            LatestArmadaWaveSync = data;

            if (!GUIManager.IsHeadless() && !data.IsIntermission && data.WaveNumber > _lastObservedArmadaWave)
            {
                _lastObservedArmadaWave = data.WaveNumber;
                Player local = Player.m_localPlayer;
                Vector3 hornPos = local != null ? local.transform.position : GetActiveArenaCenter();
                FloodSpatialAudioVfx.SpawnFirstExistingEffect(ArmadaWaveHornCandidates, hornPos, Quaternion.identity, 5.0f);
                if (local != null && !local.IsDead())
                {
                    // Horn-to-lips warhorn gesture (replicated via Valheim 1.0 ZSyncAnimation)
                    local.m_zanim?.SetTrigger("eat");
                }
            }
        }

        public static void ApplySyncedMatchState(
            FloodGameMode mode,
            FloodPhase phase,
            int roundNum,
            int maxRounds,
            float phaseRemainingSec,
            string arenaOrShipLabel,
            int teamCount)
        {
            FloodPhase previousPhase = _lastObservedClientPhase;
            _lastObservedClientPhase = phase;

            CurrentMode = mode;
            CurrentPhase = phase;
            CurrentRound = roundNum;
            MaxRounds = Math.Max(1, maxRounds);
            PhaseRemainingSec = Mathf.Max(0f, phaseRemainingSec);
            ActiveArenaOrShipLabel = string.IsNullOrEmpty(arenaOrShipLabel) ? "MeadhallBasin" : arenaOrShipLabel;
            ActiveTeamCount = teamCount;

            bool active = phase != FloodPhase.Idle;
            bool isOceanMode = IsOceanShipMode(mode);
            bool isBuildPhase = active && phase == FloodPhase.Build && !isOceanMode;
            bool isSkyWaterPhase = active && !isOceanMode &&
                                   (phase == FloodPhase.FloodRise || phase == FloodPhase.Fight);

            FloodDamageFirewall.IsMatchActive = active;
            FloodDamageFirewall.ActiveMode = mode;
            FloodBuildAndShopService.IsFloodBuildActive = isBuildPhase;
            FloodBasinManager.SetSkyBasinActiveClient(active && !isOceanMode, ActiveArenaOrShipLabel);

            DynamicWaterController.IsSkySwimmingActive = isSkyWaterPhase;
            DynamicWaterController.IsBuildSafetyWarpActive = isBuildPhase;
            DynamicWaterController.LocalPlayerTeamIdForSafetyWarp = LocalTeamId > 0 ? LocalTeamId : 1;

            if (GUIManager.IsHeadless())
            {
                return;
            }

            Player local = Player.m_localPlayer;
            bool isRemoteClient = ZNet.instance != null && !ZNet.instance.IsServer();

            if (active && local != null && !CharacterSnapshotService.HasActiveSnapshot)
            {
                CharacterSnapshotService.CaptureLocalSnapshot(local);
            }

            if (local != null)
            {
                if (!isBuildPhase)
                {
                    FloodBuildAndShopService.ClearBuildNoPlacementCost(local);
                }

                if (active)
                {
                    // DrakkarWars enables boarding PvP; RagnarokArmada is strictly co-op (PvP off).
                    local.SetPVP(mode == FloodGameMode.DrakkarWars);
                }
            }

            if (!active)
            {
                CancelArrivalHold();
                CancelLocalPlankRepair(applyPenalty: false);
                IsLocalSubmerged = false;
                LocalBuoyancy = null;
                LatestArmadaWaveSync = null;
                _lastObservedArmadaWave = 0;
                ActivePhaseBanner = null;
                ActivePhaseBannerRemainingSec = 0f;
                OceanLocatorService.RestoreVanillaWind();
                DrakkarShipEngine.ResetClientState();
                FloodSpatialAudioVfx.StopRisingWaterLoop();
                FloodAtmosphereController.Reset();
                FloodTacticalRadar.RestoreOriginalMap();
                FloodBotController.ClearClientVisuals();
                DestroyOceanSpectatorPlatform();

                if (local != null && CharacterSnapshotService.HasActiveSnapshot)
                {
                    CharacterSnapshotService.RestoreLocalSnapshot(local, saveAfterRestore: false);
                }

                return;
            }

            if (isOceanMode && (phase == FloodPhase.Lobby || phase == FloodPhase.Fight))
            {
                if (!FloodNavalTwistsController.IsClientWindSquallActive)
                {
                    OceanLocatorService.ApplyDeterministicWind(90f, 0.65f);
                }
            }
            else if (!isOceanMode || phase == FloodPhase.RoundEnd || phase == FloodPhase.MatchOver)
            {
                OceanLocatorService.RestoreVanillaWind();
            }

            if (previousPhase != phase)
            {
                // Build bay corner beacons
                if (isBuildPhase)
                {
                    FloodBasinManager.SpawnBuildBayCornerLanterns(teamCount);
                }
                else
                {
                    FloodBasinManager.ClearBuildBayCornerLanterns();
                }

                // Rising-water spatial horn & loop
                if (phase == FloodPhase.FloodRise && !isOceanMode)
                {
                    FloodSpatialAudioVfx.PlayFloodRiseHornAndStartLoop(DynamicWaterController.GetWaterAudioPosition());
                }
                else if (phase != FloodPhase.FloodRise)
                {
                    FloodSpatialAudioVfx.StopRisingWaterLoop();
                }

                if (local != null)
                {
                    if (isRemoteClient)
                    {
                        bool joinedMidFight = previousPhase == FloodPhase.Idle &&
                                              (phase == FloodPhase.FloodRise || phase == FloodPhase.Fight);

                        if (joinedMidFight && mode != FloodGameMode.RagnarokArmada)
                        {
                            WarpLocalPlayerToSpectatorBalcony(local);
                        }
                        else
                        {
                            int teamSlot = mode == FloodGameMode.RagnarokArmada ? 1 : (LocalTeamId > 0 ? LocalTeamId : 1);
                            if (phase == FloodPhase.Build && !isOceanMode)
                            {
                                CharacterSnapshotService.ClearSurvivalWeatherDebuffs(local);
                                TeleportLocalPlayer(local, FloodBasinManager.GetBuildBayCenter(teamSlot) + Vector3.up * 0.6f);
                                FloodBuildAndShopService.GrantBuildStarterKit(local);
                            }
                            else if (phase == FloodPhase.FloodRise || (isOceanMode && (phase == FloodPhase.Lobby || joinedMidFight)))
                            {
                                if (isOceanMode)
                                {
                                    CharacterSnapshotService.ClearSurvivalWeatherDebuffs(local);
                                    TeleportLocalPlayer(local, DrakkarShipEngine.GetTeamDeckSpawn(teamSlot));
                                }

                                FloodGameMode kitMode = mode == FloodGameMode.RagnarokArmada ? FloodGameMode.DrakkarWars : mode;
                                FloodBuildAndShopService.GrantFightStarterKit(local, kitMode, LocalUnlockedItems);
                            }
                        }
                    }

                    AnnouncePhaseBanner(phase, mode, roundNum, MaxRounds);
                }
            }
        }

        public static void ApplySyncedEconomy(
            string peerId,
            int teamId,
            int personalGold,
            int teamGold,
            string unlockedItemCsv,
            int basaltCharges)
        {
            string localPeerId = FloodRpcBus.ResolveLocalPeerId();
            if (!FloodPeerIdHelper.AreSamePeer(peerId, localPeerId))
            {
                return;
            }

            int previousGold = LocalPersonalGold;
            LocalTeamId = teamId;
            FloodBuildAndShopService.LocalTeamId = teamId;
            DynamicWaterController.LocalPlayerTeamIdForSafetyWarp = teamId > 0 ? teamId : 1;
            LocalPersonalGold = personalGold;
            LocalTeamGold = teamGold;
            LocalBasaltCharges = Math.Max(0, basaltCharges);

            var previousUnlocked = new HashSet<string>(LocalUnlockedItems, StringComparer.OrdinalIgnoreCase);
            LocalUnlockedItems.Clear();

            bool unlockedNewItem = false;
            if (!string.IsNullOrWhiteSpace(unlockedItemCsv))
            {
                string[] parts = unlockedItemCsv.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < parts.Length; i++)
                {
                    string id = parts[i].Trim();
                    if (!string.IsNullOrEmpty(id))
                    {
                        LocalUnlockedItems.Add(id);

                        // On remote clients, grant newly unlocked shop items as soon as server confirms purchase.
                        if (!GUIManager.IsHeadless() &&
                            ZNet.instance != null &&
                            !ZNet.instance.IsServer() &&
                            Player.m_localPlayer != null &&
                            !previousUnlocked.Contains(id) &&
                            FloodCatalog.TryGetShopItem(id, out ShopItemSpec spec))
                        {
                            unlockedNewItem = true;
                            FloodBuildAndShopService.GrantSingleShopItem(Player.m_localPlayer, spec);
                            FloodShopModal.SetFeedback($"Purchased {spec.DisplayName}!", true);
                        }
                    }
                }
            }

            if (!GUIManager.IsHeadless() &&
                ZNet.instance != null &&
                !ZNet.instance.IsServer() &&
                (unlockedNewItem || (FloodShopModal.IsOpen && personalGold < previousGold)))
            {
                FloodSpatialAudioVfx.PlayUiSound("sfx_coins_placed");
            }
        }

        public static void ApplySyncedBuoyancy(TeamBuoyancySummary summary)
        {
            if (summary == null)
            {
                return;
            }

            int localTeam = LocalTeamId > 0 ? LocalTeamId : 1;
            if (summary.TeamId == localTeam)
            {
                LocalBuoyancy = summary;
            }
        }

        public static void ApplySyncedScoreboard(List<ScoreboardRow> rows)
        {
            CachedScoreboard.Clear();
            if (rows != null)
            {
                for (int i = 0; i < rows.Count; i++)
                {
                    CachedScoreboard.Add(rows[i]);
                }
            }
        }

        public static void ApplyRaftSinkVisuals(int teamId, RaftSinkReason reason, List<Vector3> sunkPositions)
        {
            if (GUIManager.IsHeadless())
            {
                return;
            }

            string reasonLabel = reason == RaftSinkReason.NoHullFoundation
                ? "lost all hull foundations"
                : (reason == RaftSinkReason.NegativeBuoyancy ? "overloaded buoyancy" : "broke apart");

            int count = sunkPositions != null ? sunkPositions.Count : 0;
            if (count > 0)
            {
                string teamLabel = $"Team {teamId}";
                FloodHudOverlay.ShowToast($"{teamLabel}'s raft {reasonLabel} ({count} piece(s) sunk)!", 3.5f);
            }
        }

        private static void HandleRaftSinkVisualsClient(int teamId, Vector3 centroid, List<FloodSunkPieceVisualInfo> visuals)
        {
            if (GUIManager.IsHeadless())
            {
                return;
            }

            SinkTupleScratch.Clear();
            if (visuals != null)
            {
                int count = Math.Min(visuals.Count, 24);
                for (int i = 0; i < count; i++)
                {
                    FloodSunkPieceVisualInfo info = visuals[i];
                    if (info == null || string.IsNullOrEmpty(info.PrefabName))
                    {
                        continue;
                    }

                    SinkTupleScratch.Add((
                        info.PrefabName,
                        new Vector3(info.PosX, info.PosY, info.PosZ),
                        new Quaternion(info.RotX, info.RotY, info.RotZ, info.RotW)));
                }
            }

            FloodSpatialAudioVfx.PlayRaftSinkAnimation(Plugin.Instance, centroid, SinkTupleScratch);
        }

        private static void HandleShipZoneSyncClient(ShipZoneSync sync)
        {
            if (sync == null || GUIManager.IsHeadless())
            {
                return;
            }

            if (sync.MastSnapped)
            {
                Vector3 mastPos = new Vector3(sync.ShipPosX, sync.ShipPosY + 5.5f, sync.ShipPosZ);
                FloodSpatialAudioVfx.PlayDrakkarMastSnap(mastPos);
            }
        }

        private static void HandlePhaseBannerClient(FloodPhaseBannerData banner)
        {
            if (banner == null)
            {
                return;
            }

            ActivePhaseBanner = banner;
            ActivePhaseBannerRemainingSec = banner.DurationSec > 0.2f ? banner.DurationSec : 3.5f;
        }

        private static void HandleMatchAwardsClient(FloodMatchAwardsData awards)
        {
            LatestMatchAwards = awards;
            if (!GUIManager.IsHeadless())
            {
                FloodSpatialAudioVfx.PlayMatchOverFireworks(Plugin.Instance, GetActiveArenaCenter());
            }
        }

        private static void HandleCustomBasinClient(string basinName, byte[] gzipBytes)
        {
            if (string.IsNullOrWhiteSpace(basinName) || gzipBytes == null || gzipBytes.Length == 0)
            {
                return;
            }

            if (FloodBasinCaptureService.TryDecompressBlueprintGzip(gzipBytes, out string blueprintText))
            {
                FloodBasinManager.RegisterRemoteCustomBasin(basinName, blueprintText);
            }
        }

        private static void HandleLocalPlayerDunkedInWater(Vector3 serpentPos, bool isRepeatOrLowHp)
        {
            if (!GUIManager.IsHeadless())
            {
                FloodSpatialAudioVfx.PlaySerpentDunkAudio(serpentPos, isRepeatOrLowHp);
                Vector3 playerPos = Player.m_localPlayer != null ? Player.m_localPlayer.transform.position : serpentPos;
                FloodSpatialAudioVfx.PlayDunkStaggerAndCameraRoll(playerPos, forceImmediate: true);
            }
        }

        public static void ApplyPowderKegBoomVisuals(int victimTeamId, string saboteurName, Vector3 worldPos)
        {
            FloodRpcBus.ApplyPowderKegBoomVisuals(victimTeamId, saboteurName, worldPos);
        }

        // -----------------------------------------------------------------
        // Internal Round Transitions & Callbacks
        // -----------------------------------------------------------------

        private static bool BeginRoundServer(FloodBalanceData balance, out string error)
        {
            error = string.Empty;
            _suddenTideOvertime = false;
            _suddenTideElapsed = 0f;
            _phaseElapsedSec = 0f;
            _waterHazardAccum = 0f;
            _waterSyncAccum = 0f;
            _survivalGoldAccum = 0f;
            _scoreboardSyncAccum = 0f;
            ReadyPeers.Clear();
            SubmergedPeersLastTick.Clear();
            _lastRoundWinnerBanner = string.Empty;
            FloodNavalTwistsController.ResetAll();

            Player localPlayer = !GUIManager.IsHeadless() ? Player.m_localPlayer : null;
            string localPeerId = FloodRpcBus.ResolveLocalPeerId();
            int localTeam = ResolveTeamForPeer(localPeerId);
            if (localTeam <= 0)
            {
                localTeam = 1;
            }

            LocalTeamId = localTeam;
            FloodBuildAndShopService.LocalTeamId = localTeam;

            if (CurrentMode == FloodGameMode.RagnarokArmada)
            {
                if (!OceanLocatorService.TryLocateDeepOceanArena(out _activeOceanCenter))
                {
                    error = "Could not locate a 220m deep-ocean pocket in the NW quadrant.";
                    return false;
                }

                RefreshHeadlessReferencePositionServer();
                OceanLocatorService.ApplyDeterministicWind(90f, 0.65f);
                FloodRpcBus.BroadcastWindSquall(new FloodWindSquallData
                {
                    AngleDeg = 90f,
                    Intensity = 0.65f,
                    DurationSec = 0f,
                    ResetToVanilla = false
                });

                DrakkarShipEngine.SpawnArmadaFlagshipServer(_activeOceanCenter, _configuredShipClass, balance);

                int humanCount = Math.Max(1, CountHumansOnTeam(1));
                FloodBotController.SpawnArmadaFriendlyCrewServer(
                    humanCount,
                    DrakkarShipEngine.GetTeamDeckSpawn(1),
                    _activeOceanCenter,
                    Economy,
                    balance);

                float prepSec = Mathf.Clamp(balance.DrakkarPrepDurationSec, 8f, 25f);
                ArmadaDirector.StartMatch(
                    crewSize: humanCount,
                    prepDurationSec: prepSec,
                    intermissionDurationSec: RagnarokArmadaDirector.DefaultIntermissionSec,
                    wave5SurviveCountsAsWin: true);
                _armadaSyncAccum = 0f;
                _armadaPollAccum = 0f;
                _armadaTetherAccum = 0f;
                _lastObservedArmadaWave = 0;
                ArmadaRespawnTimers.Clear();

                FloodBuildAndShopService.IsFloodBuildActive = false;
                CurrentPhase = FloodPhase.Lobby;
                PhaseRemainingSec = ArmadaDirector.StateRemainingSec;

                if (localPlayer != null)
                {
                    CharacterSnapshotService.ClearSurvivalWeatherDebuffs(localPlayer);
                    TeleportLocalPlayer(localPlayer, DrakkarShipEngine.GetTeamDeckSpawn(1));
                    FloodBuildAndShopService.GrantFightStarterKit(localPlayer, FloodGameMode.DrakkarWars, GetUnlockedSetForPeer(localPeerId));
                }

                BroadcastAllEconomiesServer();
                BroadcastCurrentMatchStateServer();
                BroadcastArmadaWaveSyncNowServer();
                BroadcastPhaseBannerServer(
                    "RAGNAROK ARMADA — PREPARE THE FLAGSHIP!",
                    "Co-op 5-Wave Survival! Gear up [N], man Catapults, repair with [P]!",
                    "#FFD700",
                    4.0f);
                return true;
            }

            if (CurrentMode == FloodGameMode.DrakkarWars)
            {
                if (!OceanLocatorService.TryLocateDeepOceanArena(out _activeOceanCenter))
                {
                    error = "Could not locate a 220m deep-ocean pocket in the NW quadrant.";
                    return false;
                }

                RefreshHeadlessReferencePositionServer();
                OceanLocatorService.ApplyDeterministicWind(90f, 0.65f);
                FloodRpcBus.BroadcastWindSquall(new FloodWindSquallData
                {
                    AngleDeg = 90f,
                    Intensity = 0.65f,
                    DurationSec = 0f,
                    ResetToVanilla = false
                });
                DrakkarShipEngine.SpawnFleetServer(_activeOceanCenter, _configuredShipClass, balance);

                // Spawn 3-role Drakkar AI Warship Crew whenever opposing team has no human crew and bots > 0.
                int team2Humans = CountHumansOnTeam(2);
                if (_configuredBotCount > 0 && team2Humans == 0)
                {
                    FloodBotController.SpawnDrakkarCrewServer(
                        2,
                        DrakkarShipEngine.GetTeamDeckSpawn(2),
                        _activeOceanCenter,
                        Economy,
                        balance);
                }

                FloodBuildAndShopService.IsFloodBuildActive = false;
                CurrentPhase = FloodPhase.Lobby;
                PhaseRemainingSec = Mathf.Max(5f, balance.DrakkarPrepDurationSec);

                if (localPlayer != null)
                {
                    CharacterSnapshotService.ClearSurvivalWeatherDebuffs(localPlayer);
                    TeleportLocalPlayer(localPlayer, DrakkarShipEngine.GetTeamDeckSpawn(localTeam));
                    FloodBuildAndShopService.GrantFightStarterKit(localPlayer, CurrentMode, GetUnlockedSetForPeer(localPeerId));
                }

                BroadcastAllEconomiesServer();
                BroadcastCurrentMatchStateServer();
                BroadcastPhaseBannerServer(
                    $"ROUND {CurrentRound}/{MaxRounds} — MAN THE SAILS!",
                    "Board your warship, load broadside catapults, prepare to battle!",
                    "#FFD700");
                return true;
            }

            // Broadcast custom basin bytes over VF_CustomBasinSync when using a non-built-in harbor
            if (!IsBuiltInBasin(_configuredBasin) &&
                FloodBasinManager.TryGetRawBlueprintText(_configuredBasin, out string customBpText))
            {
                byte[] gz = FloodBasinCaptureService.CompressBlueprintGzip(customBpText);
                if (gz != null && gz.Length > 0)
                {
                    FloodRpcBus.BroadcastCustomBasin(_configuredBasin, gz);
                }
            }

            // Coastal Harbor / Sky Basin Flood modes (ClassicFlood, TeamFlood, PracticeDockyard)
            if (!FloodBasinManager.SpawnBasinServer(_configuredBasin, _pendingOpenWorldAnchor))
            {
                error = $"Failed to spawn Flood basin '{_configuredBasin}'.";
                return false;
            }

            RefreshHeadlessReferencePositionServer();

            DynamicWaterController.ResetToDry();
            FloodRpcBus.BroadcastWaterState(FloodBasinManager.DryWaterWorldY, FloodBasinManager.DryWaterWorldY, 0f, false);

            FloodBuildAndShopService.IsFloodBuildActive = true;
            CurrentPhase = FloodPhase.Build;
            PhaseRemainingSec = CurrentMode == FloodGameMode.TeamFlood
                ? balance.TeamBuildDurationSec
                : balance.BuildDurationSec;

            // Multi-mode slot-filling AI Jarls in ClassicFlood, TeamFlood, AND PracticeDockyard
            var occupiedHumanBays = CollectOccupiedHumanBays();

            // Multi-round raft carryover & surviving Shipwright hull restoration (Round 2+)
            if (CurrentRound > 1)
            {
                RestoreCarriedOverTeamVesselsServer(balance, occupiedHumanBays);
            }

            int effectiveBots = CurrentMode == FloodGameMode.PracticeDockyard
                ? Mathf.Clamp(_configuredBotCount > 0 ? _configuredBotCount : 2, 1, 3)
                : _configuredBotCount;
            if (effectiveBots > 0)
            {
                FloodBotController.SpawnAiRivalRaftsServer(
                    effectiveBots,
                    CurrentMode,
                    CurrentRound,
                    Graph,
                    Economy,
                    balance,
                    RaftPieceZdosById,
                    occupiedHumanBays);
            }

            RefreshLocalSurvivingRaftTradeInGoldServer();

            if (localPlayer != null)
            {
                CharacterSnapshotService.ClearSurvivalWeatherDebuffs(localPlayer);
                Vector3 spawnTarget = DrakkarShipEngine.HasTeamShipwrightHull(localTeam)
                    ? DrakkarShipEngine.GetTeamDeckSpawn(localTeam) + Vector3.up * 0.25f
                    : FloodBasinManager.GetBuildBayCenter(localTeam) + Vector3.up * 0.6f;
                TeleportLocalPlayer(localPlayer, spawnTarget);
                FloodBuildAndShopService.GrantBuildStarterKit(localPlayer);
            }

            BroadcastAllEconomiesServer();
            BroadcastAllTeamBuoyanciesServer();
            BroadcastCurrentMatchStateServer();
            BroadcastPhaseBannerServer(
                $"ROUND {CurrentRound}/{MaxRounds} — BUILD PHASE",
                "Fortify your raft! [N] Haldor Shop & Starter Rafts • /flood ready",
                "#FFD700");
            return true;
        }

        private static void TransitionToFloodRiseServer(FloodBalanceData balance)
        {
            bool coastalOcean = FloodBasinManager.IsCoastalOceanMode;
            bool deployedEmergencyRaft = false;
            // Track 3: Automatic 80g Emergency Life-Raft Safety Net for empty teams in SkyBasinFallback mode.
            // In CoastalOcean mode, empty teams receive a real sailing Valheim Raft via AttachCustomRaftToSailingChassisServer.
            if (balance.EnableAutoLifeRaftSafetyNet && !IsOceanShipMode(CurrentMode) && !coastalOcean)
            {
                deployedEmergencyRaft = DeployEmergencyLifeRaftsForEmptyTeamsServer() > 0;
            }

            FloodBuildAndShopService.IsFloodBuildActive = false;
            CurrentPhase = FloodPhase.FloodRise;
            _phaseElapsedSec = 0f;
            PhaseRemainingSec = coastalOcean
                ? Mathf.Clamp(balance.FloodRiseDurationSec, 2.5f, 5.0f)
                : Mathf.Max(2f, balance.FloodRiseDurationSec);

            if (coastalOcean)
            {
                // Drop wooden dry-dock scaffolds and launch every active team onto a real sailing vessel or Raft chassis!
                FloodBasinManager.DropDockScaffoldsServer();

                var activeTeams = new HashSet<int>();
                foreach (PlayerMatchState p in Economy.Players.Values)
                {
                    if (p != null && p.TeamId >= 1 && p.TeamId <= 4)
                    {
                        activeTeams.Add(p.TeamId);
                    }
                }

                for (int t = 1; t <= 4; t++)
                {
                    if (Graph.GetTeamPieceCount(t) > 0 || DrakkarShipEngine.HasTeamShipwrightHull(t))
                    {
                        activeTeams.Add(t);
                    }
                }

                if (activeTeams.Count == 0)
                {
                    activeTeams.Add(1);
                }

                Vector3 harborOrigin = FloodBasinManager.BasinOrigin;
                foreach (int teamId in activeTeams)
                {
                    if (DrakkarShipEngine.HasTeamShipwrightHull(teamId))
                    {
                        ClearTeamRaftGraphOnlyServer(teamId);
                    }

                    DrakkarShipEngine.AttachCustomRaftToSailingChassisServer(
                        teamId,
                        FloodBasinManager.GetBuildBayCenter(teamId),
                        harborOrigin,
                        Graph,
                        RaftPieceZdosById,
                        balance);
                }

                if (!DrakkarShipEngine.IsCoastalSailingActive)
                {
                    DynamicWaterController.BeginCoastalSlipwayLaunchServer(Graph, RaftPieceZdosById);
                }
            }

            DynamicWaterController.BeginFloodRise(FloodBasinManager.FloodTargetWorldY, PhaseRemainingSec);
            FloodRpcBus.BroadcastWaterState(
                DynamicWaterController.CurrentWaterY,
                DynamicWaterController.TargetWaterY,
                DynamicWaterController.CurrentRiseRate,
                true);

            Player localPlayer = !GUIManager.IsHeadless() ? Player.m_localPlayer : null;
            if (localPlayer != null)
            {
                FloodBuildAndShopService.ClearBuildNoPlacementCost(localPlayer);
                string localPeerId = FloodRpcBus.ResolveLocalPeerId();
                FloodBuildAndShopService.GrantFightStarterKit(localPlayer, CurrentMode, GetUnlockedSetForPeer(localPeerId));
            }

            BroadcastCurrentMatchStateServer();
            if (!deployedEmergencyRaft)
            {
                BroadcastPhaseBannerServer(
                    "THE TIDE RISES!",
                    "Board your raft — freezing serpent waters ascending!",
                    "#4DC8FF");
            }
        }

        private static void TransitionToFloodFightServer(FloodBalanceData balance)
        {
            FloodBasinManager.DropDockScaffoldsServer();
            DynamicWaterController.CompleteCoastalSlipwayLaunchServer(Graph);

            // Evaluate every team's structural buoyancy immediately when scaffolds drop.
            List<RaftSinkBatch> sinkBatches = Graph.EvaluateAllTeams();
            for (int i = 0; i < sinkBatches.Count; i++)
            {
                ProcessSinkBatchServer(sinkBatches[i]);
            }

            BroadcastAllTeamBuoyanciesServer();

            CurrentPhase = FloodPhase.Fight;
            _phaseElapsedSec = 0f;
            PhaseRemainingSec = Mathf.Max(20f, balance.FightDurationSec);
            _suddenTideOvertime = false;
            _suddenTideElapsed = 0f;
            BroadcastCurrentMatchStateServer();
            BroadcastPhaseBannerServer(
                "FIGHT! SINK RIVAL RAFTS!",
                "Destroy enemy hulls — stay out of the icy tide!",
                "#FF6E5E");
        }

        private static void TransitionToDrakkarFightServer(FloodBalanceData balance)
        {
            CurrentPhase = FloodPhase.Fight;
            _phaseElapsedSec = 0f;
            PhaseRemainingSec = Mathf.Max(30f, balance.DrakkarFightDurationSec);
            DrakkarShipEngine.SyncHazardStateToClientsServer(balance.EnableMaelstromWhirlpool, balance);
            BroadcastCurrentMatchStateServer();
            BroadcastPhaseBannerServer(
                "DRAKKAR WARFARE!",
                "Fire broadside catapults, board enemy decks, detonate their Powder Keg!",
                "#FF6E5E");
        }

        private static void TransitionToArmadaFightServer(FloodBalanceData balance)
        {
            CurrentPhase = FloodPhase.Fight;
            _phaseElapsedSec = 0f;

            ArmadaTickResult startRes = ArmadaDirector.SkipPrep();
            PhaseRemainingSec = ArmadaDirector.StateRemainingSec;
            BroadcastCurrentMatchStateServer();

            if (startRes.WaveStarted && startRes.StartedWave != null)
            {
                SpawnArmadaWaveServer(startRes.StartedWave, balance);
            }

            BroadcastArmadaWaveSyncNowServer();
        }

        private static void TickFightPhaseServer(float dt, FloodBalanceData balance)
        {
            // Accumulate per-player survival telemetry
            foreach (PlayerMatchState p in Economy.Players.Values)
            {
                if (p.IsAlive)
                {
                    GetOrCreateTelemetry(p).TotalSurvivalSec += dt;
                }
            }

            // 10s Survival Gold tick
            _survivalGoldAccum += dt;
            float survivalInterval = Mathf.Max(1f, balance.SurvivalGoldIntervalSec);
            if (_survivalGoldAccum >= survivalInterval)
            {
                _survivalGoldAccum -= survivalInterval;
                foreach (PlayerMatchState p in Economy.Players.Values)
                {
                    if (p.IsAlive)
                    {
                        int gained = Economy.AwardSurvivalTick(p.PeerId);
                        if (gained > 0)
                        {
                            GetOrCreateTelemetry(p).TotalGoldEarned += gained;
                            if (!p.IsBot)
                            {
                                BroadcastSingleEconomyServer(p.PeerId);
                            }
                        }
                    }
                }
            }

            if (CurrentMode == FloodGameMode.DrakkarWars)
            {
                CheckDrakkarWinConditionServer(balance);
                return;
            }

            if (CurrentMode == FloodGameMode.RagnarokArmada)
            {
                TickArmadaFightServer(dt, balance);
                return;
            }

            // 4 Hz Freezing / Serpent Water Hazard tick (25 HP/s)
            _waterHazardAccum += dt;
            if (_waterHazardAccum >= WaterHazardTickIntervalSec)
            {
                _waterHazardAccum -= WaterHazardTickIntervalSec;
                ApplyWaterHazardTickServer(balance);
            }

            // Check Flood win condition
            CheckFloodWinConditionServer(dt, balance);
        }

        private static void ApplyWaterHazardTickServer(FloodBalanceData balance)
        {
            if (!DynamicWaterController.IsFloodActive)
            {
                return;
            }

            float tickDamage = Mathf.Max(1f, balance.WaterHazardDps) * WaterHazardTickIntervalSec;

            // Evaluate local host player directly
            if (!GUIManager.IsHeadless() && Player.m_localPlayer != null)
            {
                Player local = Player.m_localPlayer;
                string localPeerId = FloodRpcBus.ResolveLocalPeerId();
                if (Economy.Players.TryGetValue(localPeerId, out PlayerMatchState localState) && localState.IsAlive)
                {
                    if (local.IsDead())
                    {
                        localState.IsAlive = false;
                        SubmergedPeersLastTick.Remove(localPeerId);
                    }
                    else if (local.GetStandingOnShip() == null && DynamicWaterController.IsPointSubmerged(local.transform.position))
                    {
                        if (SubmergedPeersLastTick.Add(localPeerId))
                        {
                            GetOrCreateTelemetry(localState).WaterDunkCount++;
                        }

                        var hit = new HitData();
                        hit.m_damage.m_frost = tickDamage;
                        hit.m_point = local.transform.position + Vector3.up * 0.5f;
                        hit.m_dir = Vector3.up;
                        hit.m_hitType = HitData.HitType.Drowning;

                        FloodDamageFirewall.AllowWaterHazardDamage = true;
                        try
                        {
                            local.Damage(hit);
                        }
                        finally
                        {
                            FloodDamageFirewall.AllowWaterHazardDamage = false;
                        }

                        if (local.IsDead() || local.GetHealth() <= 0f)
                        {
                            localState.IsAlive = false;
                        }
                    }
                    else
                    {
                        SubmergedPeersLastTick.Remove(localPeerId);
                    }
                }
            }

            // Evaluate remote peers by ZDO position
            ZNet znet = ZNet.instance;
            if (znet == null || ZDOMan.instance == null)
            {
                return;
            }

            List<ZNetPeer> peers = znet.GetPeers();
            for (int i = 0; i < peers.Count; i++)
            {
                ZNetPeer peer = peers[i];
                if (peer == null || peer.m_characterID.IsNone())
                {
                    continue;
                }

                string peerId = FloodRpcBus.ResolvePeerIdFromSender(peer.m_uid);
                if (!Economy.Players.TryGetValue(peerId, out PlayerMatchState pState) || !pState.IsAlive)
                {
                    continue;
                }

                ZDO charZdo = ZDOMan.instance.GetZDO(peer.m_characterID);
                if (charZdo == null || !charZdo.IsValid())
                {
                    continue;
                }

                Vector3 pos = charZdo.GetPosition();
                if (DynamicWaterController.IsPointSubmerged(pos))
                {
                    if (SubmergedPeersLastTick.Add(peerId))
                    {
                        GetOrCreateTelemetry(pState).WaterDunkCount++;
                    }

                    var hit = new HitData();
                    hit.m_damage.m_frost = tickDamage;
                    hit.m_point = pos + Vector3.up * 0.5f;
                    hit.m_dir = Vector3.up;
                    hit.m_hitType = HitData.HitType.Drowning;

                    ZRoutedRpc.instance?.InvokeRoutedRPC(peer.m_uid, peer.m_characterID, "RPC_Damage", hit);
                }
                else
                {
                    SubmergedPeersLastTick.Remove(peerId);
                }

                if (charZdo.GetFloat("health", 100f) <= 0.1f)
                {
                    pState.IsAlive = false;
                }
            }
        }

        private static void CheckFloodWinConditionServer(float dt, FloodBalanceData balance)
        {
            var aliveTeams = new HashSet<int>();
            string lastAlivePeerId = string.Empty;
            int aliveHumans = 0;

            foreach (PlayerMatchState p in Economy.Players.Values)
            {
                if (p.IsAlive)
                {
                    aliveTeams.Add(p.TeamId);
                    lastAlivePeerId = p.PeerId;
                    if (!p.IsBot)
                    {
                        aliveHumans++;
                    }
                }
            }

            if (CurrentMode == FloodGameMode.PracticeDockyard)
            {
                int aliveBots = FloodBotController.ActiveAliveBotCount;
                if (aliveHumans == 0)
                {
                    EndRoundServer(0, string.Empty, "The tide claimed every Viking!", balance);
                    return;
                }

                if (aliveBots == 0)
                {
                    EndRoundServer(1, lastAlivePeerId, "All AI Rival Rafts sunk! Victory!", balance);
                    return;
                }
            }
            else if (Economy.Players.Count > 1 && aliveTeams.Count <= 1)
            {
                int winningTeam = 0;
                foreach (int t in aliveTeams)
                {
                    winningTeam = t;
                    break;
                }

                string winPeer = CurrentMode == FloodGameMode.ClassicFlood ? lastAlivePeerId : string.Empty;
                string banner = winningTeam > 0
                    ? $"Team {winningTeam} survived the Flood!"
                    : "The rising tide claimed all Vikings!";
                EndRoundServer(winningTeam, winPeer, banner, balance);
                return;
            }
            else if (Economy.Players.Count <= 1 && aliveHumans == 0)
            {
                EndRoundServer(0, string.Empty, "You fell into the icy tide!", balance);
                return;
            }

            if (PhaseRemainingSec <= 0f)
            {
                if (!_suddenTideOvertime)
                {
                    _suddenTideOvertime = true;
                    _suddenTideElapsed = 0f;
                    BroadcastPhaseBannerServer(
                        "SUDDEN TIDE OVERTIME!",
                        "Water surging rapidly — survive or sink!",
                        "#FF3838",
                        4.0f);
                }
                else
                {
                    _suddenTideElapsed += dt;
                    if (_suddenTideElapsed >= SuddenTideOvertimeLimitSec)
                    {
                        int winningTeam = 0;
                        foreach (int t in aliveTeams)
                        {
                            winningTeam = t;
                            break;
                        }

                        EndRoundServer(winningTeam, string.Empty, "Time expired — survivors share victory!", balance);
                    }
                }
            }
        }

        private static void CheckDrakkarWinConditionServer(FloodBalanceData balance)
        {
            ShipZoneState red = DrakkarShipEngine.RedShipState;
            ShipZoneState blue = DrakkarShipEngine.BlueShipState;

            if (red != null && red.IsSunk)
            {
                EndRoundServer(2, string.Empty, "Blue Wolves sank the Red Ravens warship!", balance);
                return;
            }

            if (blue != null && blue.IsSunk)
            {
                EndRoundServer(1, string.Empty, "Red Ravens sank the Blue Wolves warship!", balance);
                return;
            }

            if (PhaseRemainingSec <= 0f)
            {
                float redRatio = red != null && red.HullMaxHp > 0f ? red.HullHp / red.HullMaxHp : 0f;
                float blueRatio = blue != null && blue.HullMaxHp > 0f ? blue.HullHp / blue.HullMaxHp : 0f;
                int winner = redRatio >= blueRatio ? 1 : 2;
                string fleet = winner == 1 ? "Red Ravens" : "Blue Wolves";
                EndRoundServer(winner, string.Empty, $"Time expired — {fleet} win on hull integrity!", balance);
            }
        }

        // -----------------------------------------------------------------
        // RagnarokArmada Co-op Naval Horde Survival Server Engine
        // -----------------------------------------------------------------

        private static void TickArmadaFightServer(float dt, FloodBalanceData balance)
        {
            // 0. Ensure NavalTwistsController callbacks stay wired for Wave 1 Flotsam & Wave 5 Leviathan rewards
            //    and advance awakened Wave 5 Leviathan dive countdown cleanly.
            FloodNavalTwistsController.SetServerCallbacks(HandleTwistTeamRewardServer, BroadcastPhaseBannerServer);
            FloodNavalTwistsController.TickExternalLeviathanDiveServer(dt);

            // 1. Track human alive states & 12s deck respawn timers while flagship is afloat.
            UpdateArmadaCrewAliveAndRespawnsServer(dt, out bool allHumansDead);

            // 1b. Actively steer & advance Wave 2 Raider Skiffs alongside the flagship (11m abeam).
            TickArmadaRaiderSkiffsServer(dt);

            // 1c. Wave 3 Ashen Embers volcanic cinder bursts.
            if (ArmadaDirector.Phase == ArmadaPhase.WaveActive &&
                ArmadaDirector.ActiveWaveSpec != null &&
                ArmadaDirector.ActiveWaveSpec.Hazard == ArmadaHazardKind.AshenEmbers)
            {
                TickArmadaAshenEmbersServer(dt);
            }

            // 2. Reconcile live vf_armada_enemy ZDOs (detect kills -> credit gold + advance waves).
            _armadaPollAccum += dt;
            if (_armadaPollAccum >= ArmadaEnemyPollIntervalSec)
            {
                _armadaPollAccum = 0f;
                ArmadaTickResult killRes = ReconcileArmadaEnemiesServer();
                if (ProcessArmadaDirectorResultServer(killRes, balance))
                {
                    return;
                }
            }

            // 3. Enforce 240m ocean boundary tether so fleeing serpents/gjalls never soft-lock a wave.
            _armadaTetherAccum += dt;
            if (_armadaTetherAccum >= ArmadaTetherIntervalSec)
            {
                _armadaTetherAccum = 0f;
                EnforceArmadaEnemyTetherServer();
            }

            // 4. Advance RagnarokArmadaDirector timer & win/loss resolution.
            ShipZoneState flagship = DrakkarShipEngine.RedShipState;
            bool flagshipSunk = flagship == null || flagship.IsSunk;
            ArmadaTickResult tickRes = ArmadaDirector.Tick(dt, flagshipSunk, allHumansDead);
            PhaseRemainingSec = ArmadaDirector.StateRemainingSec;

            if (ProcessArmadaDirectorResultServer(tickRes, balance))
            {
                return;
            }

            // 5. 2 Hz VF_ArmadaWaveSync broadcast
            _armadaSyncAccum += dt;
            if (_armadaSyncAccum >= ArmadaSyncIntervalSec)
            {
                _armadaSyncAccum = 0f;
                BroadcastArmadaWaveSyncNowServer();
            }
        }

        private static bool ProcessArmadaDirectorResultServer(ArmadaTickResult res, FloodBalanceData balance)
        {
            if (res == null)
            {
                return false;
            }

            if (res.WaveCleared)
            {
                AwardArmadaWaveClearBountyServer(res.ClearedTeamBounty, res.ClearedPersonalBounty);
                RespawnAllFallenArmadaCrewServer();
                CleanupArmadaWavePropsServer();

                if (!res.TriggeredVictory)
                {
                    BroadcastPhaseBannerServer(
                        $"WAVE {res.ClearedWaveNumber}/5 CLEARED!",
                        $"+{res.ClearedPersonalBounty}g Personal & +{res.ClearedTeamBounty}g Team! Repair [P] & Shop [N]!",
                        "#72FF8C",
                        4.0f);
                }
            }

            if (res.WaveStarted && res.StartedWave != null)
            {
                SpawnArmadaWaveServer(res.StartedWave, balance);
            }

            if (res.TriggeredVictory)
            {
                BroadcastArmadaWaveSyncNowServer();
                EndRoundServer(1, string.Empty, res.OutcomeBanner, balance);
                return true;
            }

            if (res.TriggeredDefeat)
            {
                BroadcastArmadaWaveSyncNowServer();
                EndRoundServer(0, string.Empty, res.OutcomeBanner, balance);
                return true;
            }

            if (res.WaveCleared || res.WaveStarted)
            {
                BroadcastArmadaWaveSyncNowServer();
            }

            return false;
        }

        private static void SpawnArmadaWaveServer(ArmadaWaveSpec wave, FloodBalanceData balance)
        {
            if (wave == null || ZNetScene.instance == null)
            {
                return;
            }

            Vector3 shipPos = DrakkarShipEngine.TryGetShipTransform(1, out Vector3 liveShipPos, out Vector3 liveShipFwd)
                ? liveShipPos
                : _activeOceanCenter;
            Vector3 shipFwd = new Vector3(liveShipFwd.x, 0f, liveShipFwd.z);
            if (shipFwd.sqrMagnitude < 0.001f)
            {
                shipFwd = Vector3.forward;
            }
            else
            {
                shipFwd.Normalize();
            }

            Vector3 shipRight = new Vector3(shipFwd.z, 0f, -shipFwd.x);
            int spawnedEnemies = 0;
            _armadaAshenEmberTimer = 1.8f;

            // Ensure NavalTwistsController gold/banner callbacks are wired before spawning Flotsam/Leviathan.
            FloodNavalTwistsController.SetServerCallbacks(HandleTwistTeamRewardServer, BroadcastPhaseBannerServer);

            // Optional flanking boarding skiffs on Wave 2 (11m abeam of flagship)
            Vector3 portSkiffPos = shipPos - (shipRight * ArmadaSkiffAbeamDistanceMeters);
            portSkiffPos.y = FloodConstants.SeaLevelY;
            Vector3 stbdSkiffPos = shipPos + (shipRight * ArmadaSkiffAbeamDistanceMeters);
            stbdSkiffPos.y = FloodConstants.SeaLevelY;

            if (wave.WaveNumber == 2)
            {
                SpawnArmadaSkiffServer(portSkiffPos, Quaternion.LookRotation(shipFwd, Vector3.up), isStarboard: false);
                SpawnArmadaSkiffServer(stbdSkiffPos, Quaternion.LookRotation(shipFwd, Vector3.up), isStarboard: true);
            }

            // Spawn all enemies for this wave with zdo.Persistent = false + vf_round_piece + vf_armada_enemy
            int spawnOrdinal = 0;
            for (int i = 0; i < wave.Spawns.Count; i++)
            {
                ArmadaSpawnEntry entry = wave.Spawns[i];
                if (entry == null || entry.Count <= 0 || string.IsNullOrWhiteSpace(entry.PrefabName))
                {
                    continue;
                }

                GameObject prefab = ZNetScene.instance.GetPrefab(entry.PrefabName);
                if (prefab == null)
                {
                    Jotunn.Logger.LogWarning($"[ValheimFlood] RagnarokArmada missing prefab '{entry.PrefabName}'.");
                    continue;
                }

                for (int c = 0; c < entry.Count; c++)
                {
                    spawnOrdinal++;
                    Vector3 pos = ComputeArmadaEnemySpawnPos(entry, spawnOrdinal, shipPos, shipFwd, shipRight, portSkiffPos, stbdSkiffPos);
                    Quaternion rot = Quaternion.LookRotation((shipPos - pos).sqrMagnitude > 0.1f
                        ? new Vector3(shipPos.x - pos.x, 0f, shipPos.z - pos.z).normalized
                        : shipFwd, Vector3.up);

                    GameObject go = UnityEngine.Object.Instantiate(prefab, pos, rot);
                    if (go == null)
                    {
                        continue;
                    }

                    ZNetView nv = go.GetComponent<ZNetView>();
                    if (nv != null && nv.IsValid())
                    {
                        TagArmadaZdo(nv, isEnemy: true);
                        spawnedEnemies++;
                    }

                    Character ch = go.GetComponent<Character>();
                    if (ch != null)
                    {
                        // Unify all Armada wave monsters under Character.Faction.Boss to eliminate cross-faction infighting.
                        ch.m_faction = Character.Faction.Boss;
                    }

                    MonsterAI monsterAi = go.GetComponent<MonsterAI>();
                    if (monsterAi != null)
                    {
                        monsterAi.m_fleeIfLowHealth = 0f;
                        monsterAi.SetAlerted(true);
                        monsterAi.SetHuntPlayer(true);
                    }
                    else
                    {
                        BaseAI baseAi = go.GetComponent<BaseAI>();
                        if (baseAi != null)
                        {
                            baseAi.SetAlerted(true);
                            baseAi.SetHuntPlayer(true);
                        }
                    }
                }
            }

            ArmadaDirector.ReportSpawnedEnemyCount(spawnedEnemies);

            // Spawn wave-specific mythic naval hazards
            if (wave.FlotsamCrateCount > 0)
            {
                SpawnArmadaFlotsamCratesServer(shipPos, shipFwd, shipRight, wave.FlotsamCrateCount);
            }

            if (wave.Hazard == ArmadaHazardKind.WindSquall || wave.Hazard == ArmadaHazardKind.LeviathanFinale)
            {
                float squallAngle = wave.WaveNumber == 2 ? 215f : 315f;
                float squallIntensity = balance != null ? Mathf.Clamp(balance.WindSquallGaleIntensity, 0.7f, 1.0f) : 0.95f;
                var squall = new FloodWindSquallData
                {
                    AngleDeg = squallAngle,
                    Intensity = squallIntensity,
                    DurationSec = 30f,
                    ResetToVanilla = false
                };
                FloodRpcBus.BroadcastWindSquall(squall);
                FloodNavalTwistsController.ApplyWindSquallClient(squall);
            }

            if (wave.Hazard == ArmadaHazardKind.Maelstrom)
            {
                DrakkarShipEngine.SyncHazardStateToClientsServer(true, balance);
            }
            else if (DrakkarShipEngine.IsMaelstromActive)
            {
                DrakkarShipEngine.DeactivateMaelstromAndWinchServer();
            }

            if (wave.Hazard == ArmadaHazardKind.LeviathanFinale)
            {
                SpawnArmadaLeviathanServer(shipPos + (shipFwd * 42f));
            }

            // Warhorn animation cue: AI crew roars ("emote_roar"), clients play horn + "eat" on VF_ArmadaWaveSync!
            FloodBotController.TriggerWaveRoarServer(2.2f);
            BroadcastPhaseBannerServer(
                wave.Title,
                wave.Subtitle,
                wave.WaveNumber >= 5 ? "#FF4242" : "#FFA834",
                4.5f);
            Jotunn.Logger.LogInfo($"[ValheimFlood] RagnarokArmada launched {wave.Title} ({spawnedEnemies} creatures).");
        }

        private static Vector3 ComputeArmadaEnemySpawnPos(
            ArmadaSpawnEntry entry,
            int ordinal,
            Vector3 shipPos,
            Vector3 shipFwd,
            Vector3 shipRight,
            Vector3 portSkiffPos,
            Vector3 stbdSkiffPos)
        {
            float angleRad = (ordinal * 137.5f) * Mathf.Deg2Rad;

            switch (entry.Kind)
            {
                case ArmadaEnemyKind.DeckBoarder:
                {
                    if (entry.SpawnOnSkiff && (ordinal % 2 == 0))
                    {
                        Vector3 skiff = (ordinal % 4 == 0) ? stbdSkiffPos : portSkiffPos;
                        RagnarokArmadaDirector.ClampArmadaDeckSpawnLocalOffset(
                            FloodShipClass.Raft,
                            UnityEngine.Random.Range(-1.0f, 1.0f),
                            UnityEngine.Random.Range(-1.1f, 1.1f),
                            out float skX,
                            out float skY,
                            out float skZ);
                        return skiff + (shipRight * skX) + (shipFwd * skZ) + new Vector3(0f, skY, 0f);
                    }

                    // Use DrakkarShipEngine.GetDeckSpawnLocalOffset + per-hull clamped walkable deck half-extents
                    // + downward raycast onto deck collider so boarders never spawn inside Drakkar lower hull or off-deck.
                    FloodShipClass hullKind = DrakkarShipEngine.RedShipState != null
                        ? DrakkarShipEngine.RedShipState.ShipClass
                        : _configuredShipClass;
                    Vector3 baseDeckLocal = DrakkarShipEngine.GetDeckSpawnLocalOffset(hullKind);
                    float rawX = ((ordinal % 2 == 0) ? 1f : -1f) * UnityEngine.Random.Range(0.55f, 1.90f);
                    float rawZ = baseDeckLocal.z + UnityEngine.Random.Range(-2.6f, 5.2f);
                    RagnarokArmadaDirector.ClampArmadaDeckSpawnLocalOffset(
                        hullKind,
                        rawX,
                        rawZ,
                        out float clampedX,
                        out float clampedDeckY,
                        out float clampedZ);

                    Ship flagship = DrakkarShipEngine.TryGetLiveTeamShip(1);
                    Vector3 candidateWorld = flagship != null
                        ? flagship.transform.TransformPoint(new Vector3(clampedX, clampedDeckY, clampedZ))
                        : (shipPos + (shipRight * clampedX) + (shipFwd * clampedZ) + new Vector3(0f, clampedDeckY, 0f));

                    // Downward raycast onto deck collider (ignoring water/character/trigger layers)
                    const int deckMask = ~((1 << 2) | (1 << 4) | (1 << 9) | (1 << 26));
                    Vector3 rayStart = candidateWorld + new Vector3(0f, 2.2f, 0f);
                    if (Physics.Raycast(rayStart, Vector3.down, out RaycastHit hit, 4.5f, deckMask, QueryTriggerInteraction.Ignore))
                    {
                        candidateWorld.y = Mathf.Max(candidateWorld.y - 0.35f, hit.point.y + 0.15f);
                    }

                    return candidateWorld;
                }

                case ArmadaEnemyKind.Aerial:
                {
                    float radius = UnityEngine.Random.Range(36f, 48f);
                    return new Vector3(
                        shipPos.x + Mathf.Cos(angleRad) * radius,
                        FloodConstants.SeaLevelY + 18f,
                        shipPos.z + Mathf.Sin(angleRad) * radius);
                }

                case ArmadaEnemyKind.Boss:
                {
                    bool isFlyingBoss = string.Equals(entry.PrefabName, "FallenValkyrie", StringComparison.OrdinalIgnoreCase);
                    float radius = isFlyingBoss ? 44f : 42f;
                    float y = isFlyingBoss ? (FloodConstants.SeaLevelY + 16f) : (FloodConstants.SeaLevelY - 0.5f);
                    return new Vector3(
                        shipPos.x + Mathf.Cos(angleRad) * radius,
                        y,
                        shipPos.z + Mathf.Sin(angleRad) * radius);
                }

                default:
                {
                    float radius = UnityEngine.Random.Range(32f, 50f);
                    return new Vector3(
                        shipPos.x + Mathf.Cos(angleRad) * radius,
                        FloodConstants.SeaLevelY - 0.5f,
                        shipPos.z + Mathf.Sin(angleRad) * radius);
                }
            }
        }

        private static void SpawnArmadaSkiffServer(Vector3 pos, Quaternion rot, bool isStarboard)
        {
            if (ZNetScene.instance == null)
            {
                return;
            }

            GameObject raftPrefab = ZNetScene.instance.GetPrefab("Raft");
            if (raftPrefab == null)
            {
                return;
            }

            GameObject go = UnityEngine.Object.Instantiate(raftPrefab, pos, rot);
            if (go == null)
            {
                return;
            }

            ZNetView nv = go.GetComponent<ZNetView>();
            if (nv != null && nv.IsValid())
            {
                TagArmadaZdo(nv, isEnemy: false);
            }

            Ship skiffShip = go.GetComponent<Ship>();
            if (skiffShip != null)
            {
                if (!GUIManager.IsHeadless())
                {
                    FloodCustomModelBuilder.EnsureVikingBargeHullMountedOnShip(skiffShip);
                    FloodCustomModelBuilder.EnsureVikingSquareSailMountedOnShip(skiffShip);
                }

                ActiveArmadaSkiffs.Add((skiffShip, isStarboard));
            }
        }

        private static void TickArmadaRaiderSkiffsServer(float dt)
        {
            if (ActiveArmadaSkiffs.Count == 0)
            {
                return;
            }

            if (!DrakkarShipEngine.TryGetShipTransform(1, out Vector3 shipPos, out Vector3 shipFwd))
            {
                return;
            }

            Vector3 fwdFlat = new Vector3(shipFwd.x, 0f, shipFwd.z);
            if (fwdFlat.sqrMagnitude < 0.001f)
            {
                fwdFlat = Vector3.forward;
            }
            else
            {
                fwdFlat.Normalize();
            }

            Vector3 rightFlat = new Vector3(fwdFlat.z, 0f, -fwdFlat.x);

            for (int i = ActiveArmadaSkiffs.Count - 1; i >= 0; i--)
            {
                Ship skiff = ActiveArmadaSkiffs[i].Skiff;
                bool isStarboard = ActiveArmadaSkiffs[i].IsStarboard;
                if (skiff == null)
                {
                    ActiveArmadaSkiffs.RemoveAt(i);
                    continue;
                }

                float sideSign = isStarboard ? 1f : -1f;
                Vector3 targetPos = shipPos + (rightFlat * (sideSign * ArmadaSkiffAbeamDistanceMeters)) + (fwdFlat * 2.5f);
                targetPos.y = FloodConstants.SeaLevelY;

                if (skiff.m_nview != null && skiff.m_nview.IsValid())
                {
                    ZDO skiffZdo = skiff.m_nview.GetZDO();
                    if (skiffZdo != null && !skiffZdo.IsOwner())
                    {
                        skiffZdo.SetOwner(ZDOMan.GetSessionID());
                    }
                }

                Vector3 toTarget = targetPos - skiff.transform.position;
                toTarget.y = 0f;
                float dist = toTarget.magnitude;

                if (dist > 70f)
                {
                    // Prevent Wave 2 barge skiffs from drifting out of combat behind a fast flagship.
                    Vector3 pullPos = shipPos + (rightFlat * (sideSign * 22f)) - (fwdFlat * 8f);
                    pullPos.y = FloodConstants.SeaLevelY;
                    skiff.transform.position = pullPos;
                    if (skiff.m_body != null && !skiff.m_body.isKinematic)
                    {
                        skiff.m_body.linearVelocity = Vector3.zero;
                    }

                    if (skiff.m_nview != null && skiff.m_nview.IsValid())
                    {
                        ZDO skiffZdo = skiff.m_nview.GetZDO();
                        if (skiffZdo != null)
                        {
                            skiffZdo.SetPosition(pullPos);
                        }
                    }

                    toTarget = targetPos - pullPos;
                    toTarget.y = 0f;
                    dist = toTarget.magnitude;
                }

                if (dist > 3.5f)
                {
                    Vector3 skiffFwd = skiff.transform.forward;
                    skiffFwd.y = 0f;
                    if (skiffFwd.sqrMagnitude > 0.001f)
                    {
                        float signedDeg = Vector3.SignedAngle(skiffFwd.normalized, toTarget.normalized, Vector3.up);
                        float steer = Mathf.Clamp(signedDeg / 35f, -1f, 1f);
                        skiff.m_rudder = steer;
                        skiff.m_rudderValue = steer;
                    }

                    skiff.m_speed = dist > 18f ? Ship.Speed.Full : Ship.Speed.Half;
                    if (skiff.m_body != null && !skiff.m_body.isKinematic)
                    {
                        float thrust = dist > 22f ? 14f : 7.5f;
                        skiff.m_body.AddForce(toTarget.normalized * thrust, ForceMode.Acceleration);
                    }
                }
                else
                {
                    skiff.m_speed = Ship.Speed.Slow;
                    skiff.m_rudder = 0f;
                    skiff.m_rudderValue = 0f;
                }
            }
        }

        private static void TickArmadaAshenEmbersServer(float dt)
        {
            if (!RagnarokArmadaDirector.ComputeAshenEmberTick(ref _armadaAshenEmberTimer, dt, ArmadaAshenEmberIntervalSec))
            {
                return;
            }

            Ship flagship = DrakkarShipEngine.TryGetLiveTeamShip(1);
            if (flagship == null)
            {
                return;
            }

            FloodShipClass hullKind = DrakkarShipEngine.RedShipState != null
                ? DrakkarShipEngine.RedShipState.ShipClass
                : _configuredShipClass;
            RagnarokArmadaDirector.ClampArmadaDeckSpawnLocalOffset(
                hullKind,
                UnityEngine.Random.Range(-1.8f, 1.8f),
                UnityEngine.Random.Range(-4.0f, 4.0f),
                out float lx,
                out float ly,
                out float lz);

            Vector3 burstPos = flagship.transform.TransformPoint(new Vector3(lx, ly + 0.35f, lz));

            if (!GUIManager.IsHeadless())
            {
                FloodSpatialAudioVfx.SpawnLocalEffect("vfx_fire_addfuel", burstPos + new Vector3(0f, 2.2f, 0f), Quaternion.identity, 3.0f);
                FloodSpatialAudioVfx.SpawnLocalEffect("vfx_siege_explosion", burstPos, Quaternion.identity, 3.2f);
                FloodSpatialAudioVfx.SpawnLocalEffect("sfx_fireball_hit", burstPos, Quaternion.identity, 3.0f);
            }

            // Light scorching cinder hit on the flagship hull (encourages [P] repair during Wave 3!)
            DrakkarShipEngine.ApplyShipHitServer(1, burstPos, 18f, string.Empty, out _, out _);
        }

        private static void SpawnArmadaFlotsamCratesServer(Vector3 shipPos, Vector3 shipFwd, Vector3 shipRight, int count)
        {
            if (ZNetScene.instance == null)
            {
                return;
            }

            GameObject cratePrefab = ZNetScene.instance.GetPrefab("CargoCrate")
                ?? ZNetScene.instance.GetPrefab("piece_chest_barrel");
            if (cratePrefab == null)
            {
                return;
            }

            for (int i = 0; i < count; i++)
            {
                float side = (i % 2 == 0) ? 1f : -1f;
                Vector3 pos = shipPos + (shipFwd * 24f) + (shipRight * (side * 22f));
                pos.y = FloodConstants.SeaLevelY + 0.1f;

                GameObject go = UnityEngine.Object.Instantiate(cratePrefab, pos, Quaternion.Euler(0f, i * 75f, 0f));
                if (go == null)
                {
                    continue;
                }

                FlotsamCrateInteractable interactable = go.GetComponent<FlotsamCrateInteractable>()
                    ?? go.AddComponent<FlotsamCrateInteractable>();
                interactable.CrateId = 900 + i;
                interactable.IsClaimed = false;

                ZNetView nv = go.GetComponent<ZNetView>();
                if (nv != null && nv.IsValid())
                {
                    ZDO zdo = nv.GetZDO();
                    if (zdo != null)
                    {
                        zdo.Persistent = false;
                        zdo.Set(FloodZdoKeys.RoundPiece, true);
                        zdo.Set(FloodZdoKeys.FlotsamCrate, true);
                        zdo.Set(FloodZdoKeys.ArmadaEnemyTag, true);
                        ActiveArmadaPropZdos.Add(zdo.m_uid);
                    }
                }

                FloodNavalTwistsController.RegisterExternalFlotsamCrateServer(go, nv, interactable, interactable.CrateId);
            }
        }

        private static void SpawnArmadaLeviathanServer(Vector3 pos)
        {
            if (ZNetScene.instance == null)
            {
                return;
            }

            GameObject prefab = ZNetScene.instance.GetPrefab("Leviathan");
            if (prefab == null)
            {
                return;
            }

            Vector3 spawnPos = new Vector3(pos.x, FloodConstants.SeaLevelY, pos.z);
            GameObject go = UnityEngine.Object.Instantiate(prefab, spawnPos, Quaternion.Euler(0f, UnityEngine.Random.Range(0f, 360f), 0f));
            if (go == null)
            {
                return;
            }

            ZNetView nv = go.GetComponent<ZNetView>();
            if (nv != null && nv.IsValid())
            {
                ZDO zdo = nv.GetZDO();
                if (zdo != null)
                {
                    zdo.Persistent = false;
                    zdo.Set(FloodZdoKeys.RoundPiece, true);
                    zdo.Set(FloodZdoKeys.Leviathan, true);
                    zdo.Set(FloodZdoKeys.ArmadaEnemyTag, true);
                    ActiveArmadaPropZdos.Add(zdo.m_uid);
                }
            }

            Leviathan lev = go.GetComponent<Leviathan>();
            MineRock mineRock = lev != null && lev.m_mineRock != null
                ? lev.m_mineRock
                : go.GetComponentInChildren<MineRock>(true);
            GameObject markerHost = mineRock != null ? mineRock.gameObject : go;
            LeviathanBarnacleMarker marker = markerHost.GetComponent<LeviathanBarnacleMarker>()
                ?? markerHost.AddComponent<LeviathanBarnacleMarker>();
            marker.GoldBonus = 150;
            FloodNavalTwistsController.RegisterExternalLeviathanServer(lev, mineRock, nv);
        }

        private static void TagArmadaZdo(ZNetView nv, bool isEnemy)
        {
            if (nv == null || !nv.IsValid())
            {
                return;
            }

            ZDO zdo = nv.GetZDO();
            if (zdo != null)
            {
                zdo.Persistent = false;
                zdo.Set(FloodZdoKeys.RoundPiece, true);
                zdo.Set(FloodZdoKeys.ArmadaEnemyTag, true);
                if (isEnemy)
                {
                    ActiveArmadaEnemyZdos.Add(zdo.m_uid);
                }
                else
                {
                    ActiveArmadaPropZdos.Add(zdo.m_uid);
                }
            }
        }

        private static ArmadaTickResult ReconcileArmadaEnemiesServer()
        {
            if (ArmadaDirector.Phase != ArmadaPhase.WaveActive)
            {
                return null;
            }

            int newlySlain = 0;
            ZDOMan zdoman = ZDOMan.instance;
            ZNetScene netScene = ZNetScene.instance;

            for (int i = ActiveArmadaEnemyZdos.Count - 1; i >= 0; i--)
            {
                ZDOID id = ActiveArmadaEnemyZdos[i];
                ZDO zdo = zdoman != null ? zdoman.GetZDO(id) : null;
                bool dead = zdo == null || !zdo.IsValid();

                if (!dead && netScene != null)
                {
                    ZNetView inst = netScene.FindInstance(zdo);
                    if (inst != null)
                    {
                        Character ch = inst.GetComponent<Character>();
                        if (ch != null && (ch.IsDead() || ch.GetHealth() <= 0.05f))
                        {
                            dead = true;
                        }
                    }
                    else if (zdo.GetFloat("health", 1f) <= 0.05f)
                    {
                        dead = true;
                    }
                }

                if (dead)
                {
                    ActiveArmadaEnemyZdos.RemoveAt(i);
                    newlySlain++;
                }
            }

            if (newlySlain > 0)
            {
                AwardArmadaKillGoldServer(newlySlain);
                return ArmadaDirector.RecordEnemyKilled(newlySlain);
            }

            return ArmadaDirector.SyncLiveEnemyCount(ActiveArmadaEnemyZdos.Count);
        }

        private static void EnforceArmadaEnemyTetherServer()
        {
            if (ActiveArmadaEnemyZdos.Count == 0 || ZDOMan.instance == null)
            {
                return;
            }

            Vector3 shipPos = DrakkarShipEngine.TryGetShipTransform(1, out Vector3 livePos, out Vector3 liveFwd)
                ? livePos
                : _activeOceanCenter;
            Vector3 safeFwd = new Vector3(liveFwd.x, 0f, liveFwd.z);
            if (safeFwd.sqrMagnitude < 0.001f)
            {
                safeFwd = Vector3.forward;
            }
            else
            {
                safeFwd.Normalize();
            }

            long sessionId = ZDOMan.GetSessionID();
            ZNetScene netScene = ZNetScene.instance;

            for (int i = 0; i < ActiveArmadaEnemyZdos.Count; i++)
            {
                ZDO zdo = ZDOMan.instance.GetZDO(ActiveArmadaEnemyZdos[i]);
                if (zdo == null || !zdo.IsValid())
                {
                    continue;
                }

                Vector3 pos = zdo.GetPosition();
                ZNetView inst = netScene != null ? netScene.FindInstance(zdo) : null;

                // Rescue any non-swimming deck boarder (loaded or unloaded ZDO) that falls below Y < 28.5m
                // in open ocean via a boarding-grapple splash directly onto the clamped flagship deck rail.
                bool isBoarder = inst != null
                    ? RagnarokArmadaDirector.ShouldRescueArmadaBoarder(inst.gameObject.name, pos.y, ArmadaBoarderRescueMinY)
                    : (IsNonSwimmingArmadaBoarderPrefabHash(zdo.GetPrefab()) &&
                       (float.IsNaN(pos.y) || float.IsInfinity(pos.y) || pos.y < ArmadaBoarderRescueMinY));

                if (isBoarder)
                {
                    Ship flagship = DrakkarShipEngine.TryGetLiveTeamShip(1);
                    FloodShipClass hullKind = DrakkarShipEngine.RedShipState != null
                        ? DrakkarShipEngine.RedShipState.ShipClass
                        : _configuredShipClass;
                    float side = ((i & 1) == 0) ? 1.5f : -1.5f;
                    RagnarokArmadaDirector.ClampArmadaDeckSpawnLocalOffset(
                        hullKind,
                        side,
                        UnityEngine.Random.Range(-2.5f, 2.5f),
                        out float rx,
                        out float ry,
                        out float rz);
                    Vector3 railPos = flagship != null
                        ? flagship.transform.TransformPoint(new Vector3(rx, ry + 0.35f, rz))
                        : new Vector3(shipPos.x + side, FloodConstants.SeaLevelY + ry, shipPos.z);

                    if (!zdo.IsOwner())
                    {
                        zdo.SetOwner(sessionId);
                    }

                    zdo.SetPosition(railPos);

                    if (inst != null)
                    {
                        inst.transform.position = railPos;
                        Rigidbody rb = inst.GetComponent<Rigidbody>();
                        if (rb != null && !rb.isKinematic)
                        {
                            rb.linearVelocity = Vector3.zero;
                            rb.angularVelocity = Vector3.zero;
                        }

                        BaseAI rescueAi = inst.GetComponent<BaseAI>();
                        if (rescueAi != null)
                        {
                            rescueAi.SetAlerted(true);
                            rescueAi.SetHuntPlayer(true);
                        }
                    }

                    if (!GUIManager.IsHeadless())
                    {
                        FloodSpatialAudioVfx.SpawnLocalEffect("vfx_water_splash", railPos, Quaternion.identity, 2.5f);
                        FloodSpatialAudioVfx.SpawnLocalEffect("sfx_water_splash", railPos, Quaternion.identity, 2.5f);
                    }

                    continue;
                }

                if (RagnarokArmadaDirector.ShouldTetherArmadaEnemy(
                        pos.x,
                        pos.y,
                        pos.z,
                        shipPos.x,
                        shipPos.z,
                        ArmadaMaxTetherDistanceMeters))
                {
                    bool finiteXZ = !float.IsNaN(pos.x) && !float.IsInfinity(pos.x) &&
                                    !float.IsNaN(pos.z) && !float.IsInfinity(pos.z);
                    Vector3 delta = finiteXZ ? (pos - shipPos) : safeFwd;
                    delta.y = 0f;
                    Vector3 pullDir = delta.sqrMagnitude > 0.001f ? delta.normalized : safeFwd;
                    float safeY = (!float.IsNaN(pos.y) && !float.IsInfinity(pos.y))
                        ? Mathf.Max(pos.y, FloodConstants.SeaLevelY)
                        : FloodConstants.SeaLevelY;
                    Vector3 nudged = new Vector3(
                        shipPos.x + pullDir.x * 58f,
                        safeY,
                        shipPos.z + pullDir.z * 58f);

                    if (!zdo.IsOwner())
                    {
                        zdo.SetOwner(sessionId);
                    }

                    zdo.SetPosition(nudged);

                    if (inst != null)
                    {
                        inst.transform.position = nudged;
                        BaseAI ai = inst.GetComponent<BaseAI>();
                        if (ai != null)
                        {
                            ai.SetAlerted(true);
                            ai.SetHuntPlayer(true);
                        }
                    }
                }
            }
        }

        private static bool IsNonSwimmingArmadaBoarderPrefabHash(int prefabHash)
        {
            for (int i = 0; i < ArmadaBoarderPrefabHashes.Length; i++)
            {
                if (ArmadaBoarderPrefabHashes[i] == prefabHash)
                {
                    return true;
                }
            }

            return false;
        }

        private static (bool Found, Vector3 Pos, Character Target) ResolvePriorityArmadaTargetServer(Vector3 originPos, float maxRangeMeters)
        {
            if (ActiveArmadaEnemyZdos.Count == 0 || ZDOMan.instance == null || ZNetScene.instance == null)
            {
                return (false, Vector3.zero, null);
            }

            float maxDistSq = maxRangeMeters * maxRangeMeters;
            Character bestTarget = null;
            Vector3 bestPos = Vector3.zero;
            float bestScore = float.NegativeInfinity;

            for (int i = 0; i < ActiveArmadaEnemyZdos.Count; i++)
            {
                ZDO zdo = ZDOMan.instance.GetZDO(ActiveArmadaEnemyZdos[i]);
                if (zdo == null || !zdo.IsValid())
                {
                    continue;
                }

                ZNetView inst = ZNetScene.instance.FindInstance(zdo);
                if (inst == null)
                {
                    continue;
                }

                Character ch = inst.GetComponent<Character>();
                if (ch == null || ch.IsDead() || ch.GetHealth() <= 0.05f)
                {
                    continue;
                }

                Vector3 pos = ch.transform.position;
                float distSq = (pos - originPos).sqrMagnitude;
                if (distSq > maxDistSq)
                {
                    continue;
                }

                string clean = FloodCatalog.CleanPrefabName(ch.gameObject.name);
                float priority = 20f;
                if (string.Equals(clean, "FallenValkyrie", StringComparison.OrdinalIgnoreCase)) priority = 120f;
                else if (string.Equals(clean, "Gjall", StringComparison.OrdinalIgnoreCase)) priority = 100f;
                else if (string.Equals(clean, "BonemawSerpent", StringComparison.OrdinalIgnoreCase)) priority = 90f;
                else if (string.Equals(clean, "Serpent", StringComparison.OrdinalIgnoreCase)) priority = 70f;
                else if (distSq <= 12f * 12f) priority = 110f; // Boarders on deck!

                float score = priority - (Mathf.Sqrt(distSq) * 0.45f);
                if (score > bestScore)
                {
                    bestScore = score;
                    bestTarget = ch;
                    bestPos = pos;
                }
            }

            return bestTarget != null ? (true, bestPos, bestTarget) : (false, Vector3.zero, null);
        }

        private static void HandleArmadaBotRepairCompletedServer(string botPeerId)
        {
            if (CurrentMode != FloodGameMode.RagnarokArmada)
            {
                return;
            }

            ArmadaDirector.RecordRepairCompleted();
            if (!string.IsNullOrEmpty(botPeerId) && Economy.Players.TryGetValue(botPeerId, out PlayerMatchState botState))
            {
                GetOrCreateTelemetry(botState).RepairsCompleted++;
            }

            BroadcastArmadaWaveSyncNowServer();
        }

        private static void AwardArmadaKillGoldServer(int killCount)
        {
            if (killCount <= 0)
            {
                return;
            }

            Economy.AwardArmadaKillGold(1, killCount, ArmadaEnemyKillGoldBonus, out _, out int perHuman);

            foreach (PlayerMatchState p in Economy.Players.Values)
            {
                if (p == null || p.TeamId != 1)
                {
                    continue;
                }

                FloodPlayerMatchTelemetry tel = GetOrCreateTelemetry(p);
                tel.ArmadaKills += killCount;
                tel.TotalStructureDamageDealt += killCount * 120f;

                if (!p.IsBot)
                {
                    tel.TotalGoldEarned += perHuman;
                    BroadcastSingleEconomyServer(p.PeerId);
                }
            }
        }

        private static void AwardArmadaWaveClearBountyServer(int teamBounty, int personalBounty)
        {
            if (teamBounty > 0)
            {
                Economy.TeamTreasuries[1] = Economy.GetTeamGold(1) + teamBounty;
            }

            foreach (PlayerMatchState p in Economy.Players.Values)
            {
                if (p == null || p.IsBot || p.TeamId != 1)
                {
                    continue;
                }

                if (personalBounty > 0)
                {
                    p.PersonalGold += personalBounty;
                    GetOrCreateTelemetry(p).TotalGoldEarned += personalBounty;
                }

                BroadcastSingleEconomyServer(p.PeerId);
            }
        }

        private static void UpdateArmadaCrewAliveAndRespawnsServer(float dt, out bool allHumansDead)
        {
            int totalHumans = 0;
            int aliveHumans = 0;

            if (!GUIManager.IsHeadless() && Player.m_localPlayer != null)
            {
                string localPeer = FloodRpcBus.ResolveLocalPeerId();
                if (Economy.Players.TryGetValue(localPeer, out PlayerMatchState localState) && !localState.IsBot)
                {
                    totalHumans++;
                    if (Player.m_localPlayer.IsDead())
                    {
                        localState.IsAlive = false;
                        if (!ArmadaRespawnTimers.ContainsKey(localPeer))
                        {
                            ArmadaRespawnTimers[localPeer] = ArmadaCrewRespawnSec;
                        }
                    }
                    else
                    {
                        localState.IsAlive = true;
                        ArmadaRespawnTimers.Remove(localPeer);
                        aliveHumans++;
                    }
                }
            }

            ZNet znet = ZNet.instance;
            if (znet != null && ZDOMan.instance != null)
            {
                List<ZNetPeer> peers = znet.GetPeers();
                for (int i = 0; i < peers.Count; i++)
                {
                    ZNetPeer peer = peers[i];
                    if (peer == null || peer.m_characterID.IsNone())
                    {
                        continue;
                    }

                    string peerId = FloodRpcBus.ResolvePeerIdFromSender(peer.m_uid);
                    if (!Economy.Players.TryGetValue(peerId, out PlayerMatchState pState) || pState.IsBot)
                    {
                        continue;
                    }

                    totalHumans++;
                    ZDO charZdo = ZDOMan.instance.GetZDO(peer.m_characterID);
                    bool dead = charZdo == null || !charZdo.IsValid() || charZdo.GetFloat("health", 100f) <= 0.1f;
                    if (dead)
                    {
                        pState.IsAlive = false;
                        if (!ArmadaRespawnTimers.ContainsKey(peerId))
                        {
                            ArmadaRespawnTimers[peerId] = ArmadaCrewRespawnSec;
                        }
                    }
                    else
                    {
                        pState.IsAlive = true;
                        ArmadaRespawnTimers.Remove(peerId);
                        aliveHumans++;
                    }
                }
            }

            allHumansDead = totalHumans > 0 && aliveHumans == 0;
            if (allHumansDead)
            {
                return;
            }

            // Decrement individual crew respawn timers while at least 1 human stands!
            ArmadaRespawnKeysScratch.Clear();
            foreach (string key in ArmadaRespawnTimers.Keys)
            {
                ArmadaRespawnKeysScratch.Add(key);
            }

            for (int i = 0; i < ArmadaRespawnKeysScratch.Count; i++)
            {
                string peerId = ArmadaRespawnKeysScratch[i];
                float remaining = ArmadaRespawnTimers[peerId] - dt;
                if (remaining <= 0f)
                {
                    ArmadaRespawnTimers.Remove(peerId);
                    if (Economy.Players.TryGetValue(peerId, out PlayerMatchState ps))
                    {
                        ps.IsAlive = true;
                    }
                }
                else
                {
                    ArmadaRespawnTimers[peerId] = remaining;
                }
            }
        }

        private static void RespawnAllFallenArmadaCrewServer()
        {
            ArmadaRespawnTimers.Clear();
            foreach (PlayerMatchState p in Economy.Players.Values)
            {
                if (p != null && !p.IsBot && p.TeamId == 1)
                {
                    p.IsAlive = true;
                }
            }
        }

        private static void CleanupArmadaWavePropsServer()
        {
            for (int i = ActiveArmadaPropZdos.Count - 1; i >= 0; i--)
            {
                DestroyZdoByIdImmediate(ActiveArmadaPropZdos[i]);
            }

            ActiveArmadaPropZdos.Clear();
            ActiveArmadaSkiffs.Clear();

            // Restore baseline ocean sailing wind between Armada waves so Wave 2 squalls never bleed into Wave 3.
            if (ZNet.instance != null && ZNet.instance.IsServer() && CurrentMode == FloodGameMode.RagnarokArmada)
            {
                var baselineWind = new FloodWindSquallData
                {
                    AngleDeg = 90f,
                    Intensity = 0.65f,
                    DurationSec = 0f,
                    ResetToVanilla = false
                };
                FloodRpcBus.BroadcastWindSquall(baselineWind);
                FloodNavalTwistsController.ApplyWindSquallClient(baselineWind);
            }
        }

        private static void CleanupArmadaEntitiesServer()
        {
            for (int i = ActiveArmadaEnemyZdos.Count - 1; i >= 0; i--)
            {
                DestroyZdoByIdImmediate(ActiveArmadaEnemyZdos[i]);
            }

            ActiveArmadaEnemyZdos.Clear();
            CleanupArmadaWavePropsServer();

            // Sweep any remaining vf_armada_enemy ZDOs and secondary Gjall Tick summons within 280m of ocean center.
            if (ZNet.instance != null && ZNet.instance.IsServer() && ZDOMan.instance != null)
            {
                long sessionId = ZDOMan.GetSessionID();
                var toDestroy = new List<ZDO>(16);
                bool hasOcean = _activeOceanCenter.sqrMagnitude > 1f;
                float tickSweepRadiusSq = 280f * 280f;

                foreach (ZDO zdo in ZDOMan.instance.m_objectsByID.Values)
                {
                    if (zdo == null || !zdo.IsValid())
                    {
                        continue;
                    }

                    bool isArmada = zdo.GetBool(FloodZdoKeys.ArmadaEnemyTag, false);
                    bool isGjallTick = !isArmada && hasOcean &&
                                       zdo.GetPrefab() == TickPrefabHash &&
                                       (zdo.GetPosition() - _activeOceanCenter).sqrMagnitude <= tickSweepRadiusSq;

                    if (isArmada || isGjallTick)
                    {
                        toDestroy.Add(zdo);
                    }
                }

                for (int i = 0; i < toDestroy.Count; i++)
                {
                    ZDO zdo = toDestroy[i];
                    if (zdo != null && zdo.IsValid())
                    {
                        FloodBasinManager.DestroyZdoAndDetachInstance(zdo, sessionId);
                    }
                }
            }

            ArmadaDirector.Reset();
            ArmadaRespawnTimers.Clear();
        }

        private static void BroadcastArmadaWaveSyncNowServer()
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer() || CurrentMode != FloodGameMode.RagnarokArmada)
            {
                return;
            }

            ShipZoneState flagship = DrakkarShipEngine.RedShipState;
            float hullPct = flagship != null && flagship.HullMaxHp > 0f
                ? Mathf.Clamp01(flagship.HullHp / flagship.HullMaxHp)
                : 0f;
            ArmadaWaveSyncData sync = ArmadaDirector.BuildSyncData(hullPct);
            LatestArmadaWaveSync = sync;
            FloodRpcBus.BroadcastArmadaWaveSync(sync);
        }

        private static void EndRoundServer(int winningTeamId, string winningPeerId, string banner, FloodBalanceData balance)
        {
            if (!IsOceanShipMode(CurrentMode))
            {
                SnapshotSurvivingRaftsForNextRoundServer();
            }

            Economy.AwardRoundEndPayouts(winningTeamId, winningPeerId);

            if (winningTeamId > 0 || !string.IsNullOrWhiteSpace(winningPeerId))
            {
                string winnerLabel = banner;
                if (!string.IsNullOrWhiteSpace(winningPeerId))
                {
                    string normWin = FloodPeerIdHelper.NormalizePeerId(winningPeerId);
                    if (Economy.Players.TryGetValue(normWin, out PlayerMatchState winnerState) &&
                        !string.IsNullOrWhiteSpace(winnerState.DisplayName))
                    {
                        winnerLabel = $"{winnerState.DisplayName} ({banner})";
                    }
                }

                _lastRoundWinnerBanner = !string.IsNullOrWhiteSpace(winnerLabel)
                    ? winnerLabel
                    : $"Team {winningTeamId} won the round!";
            }
            else
            {
                _lastRoundWinnerBanner = string.Empty;
            }

            foreach (PlayerMatchState p in Economy.Players.Values)
            {
                FloodPlayerMatchTelemetry tel = GetOrCreateTelemetry(p);
                tel.RoundWins = p.RoundsWon;
            }

            CurrentPhase = FloodPhase.RoundEnd;
            _phaseElapsedSec = 0f;
            PhaseRemainingSec = Mathf.Max(3f, balance.RoundEndDurationSec);
            _suddenTideOvertime = false;

            BroadcastAllEconomiesServer();
            BroadcastScoreboardNowServer();
            BroadcastCurrentMatchStateServer();
            BroadcastPhaseBannerServer("ROUND COMPLETE", banner, "#72FF8C", 4.0f);

            bool isLegComplete = CurrentRound >= MaxRounds;
            PublishPartyHubRoundCompletedServer(winningTeamId, winningPeerId, isLegComplete);
        }

        private static void EnterMatchOverServer()
        {
            CurrentPhase = FloodPhase.MatchOver;
            _phaseElapsedSec = 0f;
            PhaseRemainingSec = 10.0f;

            FloodMatchAwardsData awards = ComputeMatchAwardsServer();
            LatestMatchAwards = awards;

            BroadcastCurrentMatchStateServer();
            FloodRpcBus.BroadcastMatchAwards(awards);
            BroadcastPhaseBannerServer(
                "MATCH OVER!",
                $"Champion: {awards.ChampionName} ({awards.ChampionWins} Win(s))",
                "#FFD700",
                6.0f);
        }

        private static FloodMatchAwardsData ComputeMatchAwardsServer()
        {
            var list = new List<FloodPlayerMatchTelemetry>(MatchTelemetry.Values);
            if (list.Count == 0)
            {
                foreach (PlayerMatchState p in Economy.Players.Values)
                {
                    list.Add(GetOrCreateTelemetry(p));
                }
            }

            FloodPlayerMatchTelemetry jarl = null;
            FloodPlayerMatchTelemetry keelbreaker = null;
            FloodPlayerMatchTelemetry magnate = null;
            FloodPlayerMatchTelemetry powderMonkey = null;
            FloodPlayerMatchTelemetry serpentBait = null;
            FloodPlayerMatchTelemetry shipwright = null;

            for (int i = 0; i < list.Count; i++)
            {
                FloodPlayerMatchTelemetry t = list[i];
                if (jarl == null || t.RoundWins > jarl.RoundWins ||
                    (t.RoundWins == jarl.RoundWins && t.TotalSurvivalSec > jarl.TotalSurvivalSec))
                {
                    jarl = t;
                }

                if (keelbreaker == null || t.TotalStructureDamageDealt > keelbreaker.TotalStructureDamageDealt)
                {
                    keelbreaker = t;
                }

                if (magnate == null || t.TotalGoldEarned > magnate.TotalGoldEarned)
                {
                    magnate = t;
                }

                if (powderMonkey == null || t.PowderKegsAndCatapultHits > powderMonkey.PowderKegsAndCatapultHits)
                {
                    powderMonkey = t;
                }

                if (serpentBait == null || t.WaterDunkCount > serpentBait.WaterDunkCount)
                {
                    serpentBait = t;
                }

                if (shipwright == null || t.RepairsCompleted > shipwright.RepairsCompleted)
                {
                    shipwright = t;
                }
            }

            var awards = new FloodMatchAwardsData
            {
                ChampionName = jarl != null ? jarl.DisplayName : "The Rising Tide",
                ChampionWins = jarl != null ? jarl.RoundWins : 0
            };

            if (CurrentMode == FloodGameMode.RagnarokArmada)
            {
                awards.Awards.Add(new FloodMatchAwardEntry
                {
                    AwardTitle = "Kraken Slayer",
                    WinnerName = keelbreaker != null ? keelbreaker.DisplayName : "None",
                    MetricText = keelbreaker != null ? $"{keelbreaker.ArmadaKills} armada kills • {keelbreaker.TotalStructureDamageDealt:F0} score" : "-"
                });
                awards.Awards.Add(new FloodMatchAwardEntry
                {
                    AwardTitle = "Master Shipwright",
                    WinnerName = shipwright != null ? shipwright.DisplayName : "None",
                    MetricText = shipwright != null ? $"{shipwright.RepairsCompleted} plank repair(s)" : "-"
                });
                awards.Awards.Add(new FloodMatchAwardEntry
                {
                    AwardTitle = "Haldor's Magnate",
                    WinnerName = magnate != null ? magnate.DisplayName : "None",
                    MetricText = magnate != null ? $"{magnate.TotalGoldEarned}g earned" : "-"
                });
                return awards;
            }

            awards.Awards.Add(new FloodMatchAwardEntry
            {
                AwardTitle = "Jarl of the Tide",
                WinnerName = jarl != null ? jarl.DisplayName : "None",
                MetricText = jarl != null ? $"{jarl.RoundWins} wins • {jarl.TotalSurvivalSec:F0}s afloat" : "-"
            });
            awards.Awards.Add(new FloodMatchAwardEntry
            {
                AwardTitle = "Keelbreaker",
                WinnerName = keelbreaker != null ? keelbreaker.DisplayName : "None",
                MetricText = keelbreaker != null ? $"{keelbreaker.TotalStructureDamageDealt:F0} structural dmg" : "-"
            });
            awards.Awards.Add(new FloodMatchAwardEntry
            {
                AwardTitle = "Haldor's Magnate",
                WinnerName = magnate != null ? magnate.DisplayName : "None",
                MetricText = magnate != null ? $"{magnate.TotalGoldEarned}g earned" : "-"
            });
            awards.Awards.Add(new FloodMatchAwardEntry
            {
                AwardTitle = "Powder-Monkey",
                WinnerName = powderMonkey != null ? powderMonkey.DisplayName : "None",
                MetricText = powderMonkey != null ? $"{powderMonkey.PowderKegsAndCatapultHits} ordnance hits" : "-"
            });
            awards.Awards.Add(new FloodMatchAwardEntry
            {
                AwardTitle = "Serpent Bait",
                WinnerName = serpentBait != null ? serpentBait.DisplayName : "None",
                MetricText = serpentBait != null ? $"{serpentBait.WaterDunkCount} water dunk(s)" : "-"
            });

            return awards;
        }

        private static void PublishPartyHubRoundCompletedServer(int winningTeamId, string winningPeerId, bool isLegComplete)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return;
            }

            string normalizedWinPeer = FloodPeerIdHelper.NormalizePeerId(winningPeerId);
            var humans = new List<PlayerMatchState>();

            foreach (PlayerMatchState p in Economy.Players.Values)
            {
                if (p == null || p.IsBot || IsSyntheticBotPeer(p.PeerId))
                {
                    continue;
                }

                humans.Add(p);
            }

            humans.Sort((a, b) =>
            {
                bool aWon = DidPlayerWinRound(a, winningTeamId, normalizedWinPeer);
                bool bWon = DidPlayerWinRound(b, winningTeamId, normalizedWinPeer);
                int cmp = bWon.CompareTo(aWon);
                if (cmp != 0) return cmp;
                cmp = b.IsAlive.CompareTo(a.IsAlive);
                if (cmp != 0) return cmp;
                cmp = b.DamageDealt.CompareTo(a.DamageDealt);
                if (cmp != 0) return cmp;
                return b.PersonalGold.CompareTo(a.PersonalGold);
            });

            var playerEntries = new List<IDictionary<string, object>>(humans.Count);
            if (CurrentMode == FloodGameMode.RagnarokArmada)
            {
                bool coopVictory = winningTeamId == 1;
                string topSlayerPeer = string.Empty;
                float topSlayerScore = -1f;
                string topShipwrightPeer = string.Empty;
                int topRepairs = 1; // Requires >= 2 repairs for Master Shipwright MVP accolade

                for (int i = 0; i < humans.Count; i++)
                {
                    PlayerMatchState p = humans[i];
                    FloodPlayerMatchTelemetry tel = GetOrCreateTelemetry(p);
                    float slayerScore = p.DamageDealt + (tel.ArmadaKills * 120f);
                    if (slayerScore > topSlayerScore)
                    {
                        topSlayerScore = slayerScore;
                        topSlayerPeer = p.PeerId;
                    }

                    if (tel.RepairsCompleted > topRepairs)
                    {
                        topRepairs = tel.RepairsCompleted;
                        topShipwrightPeer = p.PeerId;
                    }
                }

                int defeatPlacement = ArmadaDirector.WavesCleared >= 3 ? 2 : 4;
                for (int i = 0; i < humans.Count; i++)
                {
                    PlayerMatchState p = humans[i];
                    FloodPlayerMatchTelemetry tel = GetOrCreateTelemetry(p);
                    float rawScore = p.DamageDealt + (tel.RepairsCompleted * 350f) + (tel.ArmadaKills * 120f) + (coopVictory ? 300f : 0f);
                    bool isShipwright = !string.IsNullOrEmpty(topShipwrightPeer) &&
                                        FloodPeerIdHelper.AreSamePeer(p.PeerId, topShipwrightPeer);
                    bool isSlayer = !string.IsNullOrEmpty(topSlayerPeer) &&
                                    FloodPeerIdHelper.AreSamePeer(p.PeerId, topSlayerPeer);
                    bool isMvp = isSlayer || isShipwright;
                    string accolade = isShipwright && !isSlayer
                        ? "Master Shipwright"
                        : (isSlayer ? "Kraken Slayer" : string.Empty);

                    playerEntries.Add(PartyHubBridge.BuildPlayerEntry(
                        p.PeerId,
                        p.DisplayName,
                        coopVictory,
                        coopVictory ? 1 : defeatPlacement,
                        rawScore,
                        isMvp,
                        accolade));
                }
            }
            else
            {
                string mvpTitle = CurrentMode == FloodGameMode.DrakkarWars
                    ? "Admiral of the Fjords"
                    : "Jarl of the Tide";

                for (int i = 0; i < humans.Count; i++)
                {
                    PlayerMatchState p = humans[i];
                    bool won = DidPlayerWinRound(p, winningTeamId, normalizedWinPeer);
                    bool isMvp = i == 0 && (won || p.DamageDealt > 0f);
                    float rawScore = p.DamageDealt + (p.PersonalGold * 0.25f) + (won ? 200f : 0f);

                    playerEntries.Add(PartyHubBridge.BuildPlayerEntry(
                        p.PeerId,
                        p.DisplayName,
                        won,
                        i + 1,
                        rawScore,
                        isMvp,
                        isMvp ? mvpTitle : string.Empty));
                }
            }

            IDictionary<string, object> payload = PartyHubBridge.BuildRoundCompletedPayload(
                CurrentMode.ToString(),
                ActiveArenaOrShipLabel,
                CurrentRound,
                MaxRounds,
                isLegComplete,
                playerEntries);

            PartyHubBridge.PublishRoundCompleted(payload);
        }

        private static bool DidPlayerWinRound(PlayerMatchState p, int winningTeamId, string normalizedWinPeer)
        {
            if (p == null)
            {
                return false;
            }

            if (!string.IsNullOrEmpty(normalizedWinPeer))
            {
                return FloodPeerIdHelper.AreSamePeer(p.PeerId, normalizedWinPeer);
            }

            return winningTeamId > 0 && p.TeamId == winningTeamId;
        }

        private static bool IsSyntheticBotPeer(string peerId)
        {
            if (string.IsNullOrWhiteSpace(peerId))
            {
                return true;
            }

            return peerId.StartsWith("bot_", StringComparison.OrdinalIgnoreCase) ||
                   peerId.StartsWith("ai_", StringComparison.OrdinalIgnoreCase);
        }

        // -----------------------------------------------------------------
        // Combat, Twists, Turrets, and Structure Callbacks
        // -----------------------------------------------------------------

        private static void HandleRaftPieceDamagedServer(string attackerPeerId, int pieceId, float damage)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer() || !IsMatchActive || pieceId <= 0 || damage <= 0f)
            {
                return;
            }

            if (!string.IsNullOrWhiteSpace(attackerPeerId))
            {
                int goldEarned = Economy.AwardDamageGold(attackerPeerId, damage);
                string normAttacker = FloodPeerIdHelper.NormalizePeerId(attackerPeerId);
                if (Economy.Players.TryGetValue(normAttacker, out PlayerMatchState ap))
                {
                    FloodPlayerMatchTelemetry tel = GetOrCreateTelemetry(ap);
                    tel.TotalStructureDamageDealt += damage;
                    tel.TotalGoldEarned += goldEarned;
                }

                if (goldEarned > 0)
                {
                    BroadcastSingleEconomyServer(attackerPeerId);
                }
            }

            int affectedTeam = Graph.TryGetNode(pieceId, out RaftNode existing) ? existing.TeamId : 0;

            if (Graph.ApplyDamage(pieceId, damage, out bool destroyed, out RaftSinkBatch sinkBatch) && destroyed)
            {
                DestroyRaftPieceZdoByPieceId(pieceId);

                if (sinkBatch != null && sinkBatch.HasSunkNodes)
                {
                    ProcessSinkBatchServer(sinkBatch);
                }

                if (affectedTeam > 0)
                {
                    if (DrakkarShipEngine.IsCoastalSailingActive)
                    {
                        DrakkarShipEngine.NotifyCustomRaftPieceDestroyedServer(affectedTeam, pieceId, Graph);
                    }

                    FloodRpcBus.BroadcastBuoyancy(Graph.GetTeamSummary(affectedTeam));
                }
            }
        }

        private static void HandleTwistStructureDamageServer(int pieceId, float damage)
        {
            HandleRaftPieceDamagedServer(string.Empty, pieceId, damage);
        }

        private static void HandleTwistTeamRewardServer(int teamId, int goldBonus, int basaltBonus)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer() || teamId <= 0)
            {
                return;
            }

            int treasuryDelta = Economy.AwardTwistTeamReward(teamId, goldBonus, basaltBonus, out int personalPerMember);

            foreach (PlayerMatchState p in Economy.Players.Values)
            {
                if (p == null || p.TeamId != teamId)
                {
                    continue;
                }

                if (personalPerMember > 0)
                {
                    GetOrCreateTelemetry(p).TotalGoldEarned += personalPerMember;
                }
                else if (treasuryDelta > 0 && !p.IsBot)
                {
                    GetOrCreateTelemetry(p).TotalGoldEarned += treasuryDelta;
                }

                if (!p.IsBot)
                {
                    BroadcastSingleEconomyServer(p.PeerId);
                }
            }
        }

        private static void HandleShipDamagedServer(int shipTeamId, Vector3 worldHitPoint, float damage, string attackerPeerId)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer() || !IsMatchActive)
            {
                return;
            }

            int goldEarned = Economy.AwardDamageGold(attackerPeerId, damage);
            string normAttacker = FloodPeerIdHelper.NormalizePeerId(attackerPeerId);
            if (Economy.Players.TryGetValue(normAttacker, out PlayerMatchState ap))
            {
                FloodPlayerMatchTelemetry tel = GetOrCreateTelemetry(ap);
                tel.TotalStructureDamageDealt += damage;
                tel.TotalGoldEarned += goldEarned;
                if (damage >= 50f)
                {
                    tel.PowderKegsAndCatapultHits++;
                }
            }

            if (goldEarned > 0)
            {
                BroadcastSingleEconomyServer(attackerPeerId);
            }

            DrakkarShipEngine.ApplyShipHitServer(shipTeamId, worldHitPoint, damage, attackerPeerId, out _, out _);
        }

        private static void HandlePowderKegHitServer(int shipTeamId, Vector3 worldHitPoint, string attackerPeerId)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer() || !IsMatchActive)
            {
                return;
            }

            // Route sabotage strike directly through DrakkarShipEngine's zone system (high damage on Powder Keg).
            DrakkarShipEngine.ApplyShipHitServer(shipTeamId, worldHitPoint, 250f, attackerPeerId, out _, out _);
        }

        private static void HandlePowderKegDetonatedServer(int victimTeamId, string saboteurPeerId, Vector3 worldPos)
        {
            string displayName = "Raider";
            string normalized = FloodPeerIdHelper.NormalizePeerId(saboteurPeerId);
            if (Economy.Players.TryGetValue(normalized, out PlayerMatchState p))
            {
                if (!string.IsNullOrEmpty(p.DisplayName))
                {
                    displayName = p.DisplayName;
                }

                GetOrCreateTelemetry(p).PowderKegsAndCatapultHits += 3;
            }

            FloodRpcBus.BroadcastPowderKegBoom(victimTeamId, displayName, worldPos);
        }

        private static void HandleShipSunkServer(int victimTeamId, string killerPeerId)
        {
            if (CurrentPhase != FloodPhase.Fight)
            {
                return;
            }

            if (!IsOceanShipMode(CurrentMode))
            {
                string sinkMsg = $"Team {victimTeamId}'s vessel sank into the deep!";
                ShowLocalCenterMessage(sinkMsg);
                BroadcastPhaseBannerServer("VESSEL SUNK!", sinkMsg, "#FF6E5E", 3.0f);
                return;
            }

            FloodBalanceData balance = FloodBalanceConfig.Current ?? new FloodBalanceData();
            if (CurrentMode == FloodGameMode.RagnarokArmada)
            {
                ArmadaTickResult sinkRes = ArmadaDirector.ReportFlagshipSunk();
                BroadcastArmadaWaveSyncNowServer();
                EndRoundServer(0, string.Empty, sinkRes.OutcomeBanner, balance);
                return;
            }

            int winnerTeam = victimTeamId == 1 ? 2 : 1;
            string winnerName = winnerTeam == 1 ? "Red Ravens" : "Blue Wolves";
            EndRoundServer(winnerTeam, string.Empty, $"{winnerName} sank the enemy warship!", balance);
        }

        private static bool HandleBuildBayCheck(int teamId, Vector3 pos)
        {
            int resolvedTeam = teamId > 0 ? teamId : (LocalTeamId > 0 ? LocalTeamId : 1);
            return FloodBasinManager.IsInsideBuildBay(resolvedTeam, pos);
        }

        /// <summary>
        /// Read-only affordability &amp; piece-cap preview check before Player.PlacePiece.
        /// Authoritative gold deduction &amp; graph insertion happen exclusively in HandleRegisterPieceReqServer.
        /// </summary>
        private static bool HandleTryChargePieceBuild(string peerId, int teamId, int costGold)
        {
            FloodBalanceData balance = FloodBalanceConfig.Current ?? new FloodBalanceData();
            if (ZNet.instance != null && ZNet.instance.IsServer())
            {
                int resolvedTeam = teamId > 0 ? teamId : ResolveTeamForPeer(peerId);
                if (resolvedTeam <= 0)
                {
                    resolvedTeam = 1;
                }

                if (Graph.GetTeamPieceCount(resolvedTeam) >= balance.MaxPiecesPerTeam)
                {
                    return false;
                }

                return Economy.GetSpendableBuildGold(peerId, resolvedTeam) >= costGold;
            }

            int spendable = CurrentMode == FloodGameMode.TeamFlood
                ? LocalPersonalGold + LocalTeamGold
                : LocalPersonalGold;
            return spendable >= costGold;
        }

        private static void HandlePieceDismantledRefund(string peerId, int teamId, int costGold)
        {
            // Handled authoritatively in HandleDismantlePieceReqServer via VF_DismantlePieceReq.
        }

        private static int HandleRaftPieceRegistered(int teamId, string prefabName, Vector3 pos)
        {
            // Handled authoritatively in HandleRegisterPieceReqServer via VF_RegisterPieceReq.
            return 0;
        }

        private static void HandleRaftPieceDismantled(int pieceId)
        {
            // Handled authoritatively in HandleDismantlePieceReqServer via VF_DismantlePieceReq.
        }

        private static void ConfigureSpecialRaftPieceZdoServer(
            int pieceId,
            int teamId,
            string prefabName,
            Vector3 worldPos,
            ZDO zdo)
        {
            if (string.Equals(prefabName, "piece_shieldgenerator", StringComparison.OrdinalIgnoreCase))
            {
                zdo.Set(ZDOVars.s_fuel, 10f);
                if (ZNetScene.instance != null)
                {
                    ZNetView inst = ZNetScene.instance.FindInstance(zdo);
                    ShieldGenerator sg = inst != null ? inst.GetComponent<ShieldGenerator>() : null;
                    if (sg != null)
                    {
                        sg.SetFuel(10f);
                    }
                }
            }
            else if (string.Equals(prefabName, "piece_turret", StringComparison.OrdinalIgnoreCase))
            {
                zdo.Set(ZDOVars.s_ammo, 20);
                zdo.Set(ZDOVars.s_ammoType, "TurretBolt");
                if (ZNetScene.instance != null)
                {
                    ZNetView inst = ZNetScene.instance.FindInstance(zdo);
                    Turret turret = inst != null ? inst.GetComponent<Turret>() : null;
                    if (turret != null)
                    {
                        turret.m_targetPlayers = false;
                        turret.m_targetEnemies = false;
                    }
                }

                ActiveTeamTurrets.Add(new TrackedTurret
                {
                    PieceId = pieceId,
                    TeamId = teamId,
                    ZdoId = zdo.m_uid,
                    WorldPos = worldPos,
                    FireTimer = TeamTurretFireIntervalSec * 0.5f
                });
            }
        }

        private static void TickActiveTeamTurretsServer(float dt)
        {
            ZDOMan zdoman = ZDOMan.instance;
            ZNetScene netScene = ZNetScene.instance;

            // 1. Hammer-placed piece_turret instances: resolve LIVE world transform coordinates (moving ships!).
            for (int i = ActiveTeamTurrets.Count - 1; i >= 0; i--)
            {
                TrackedTurret turret = ActiveTeamTurrets[i];
                if (!Graph.TryGetNode(turret.PieceId, out _))
                {
                    ActiveTeamTurrets.RemoveAt(i);
                    continue;
                }

                Vector3 livePos = turret.WorldPos;
                if (zdoman != null && !turret.ZdoId.IsNone())
                {
                    ZDO zdo = zdoman.GetZDO(turret.ZdoId);
                    if (zdo != null && zdo.IsValid())
                    {
                        ZNetView inst = netScene != null ? netScene.FindInstance(zdo) : null;
                        livePos = inst != null ? inst.transform.position : zdo.GetPosition();
                        turret.WorldPos = livePos;
                    }
                }

                turret.FireTimer -= dt;
                if (turret.FireTimer > 0f)
                {
                    continue;
                }

                if (FireTurretOrBallistaAtBestTargetServer(turret.TeamId, livePos, isShipwrightBallista: false))
                {
                    turret.FireTimer = TeamTurretFireIntervalSec;
                }
                else
                {
                    turret.FireTimer = 0.5f;
                }
            }

            // 2. Shipwright mounted "turret" deck ballistas: resolve LIVE world transform coordinates on moving ships!
            DrakkarShipEngine.CopyMountedShipwrightTurretsServer(ShipwrightTurretScratch);
            for (int i = 0; i < ShipwrightTurretScratch.Count; i++)
            {
                var mount = ShipwrightTurretScratch[i];
                if (mount.ParentShip == null)
                {
                    continue;
                }

                int teamId = mount.TeamId;
                float cd = ShipwrightTurretCooldownsByTeam.TryGetValue(teamId, out float rem) ? rem - dt : 0f;
                if (cd > 0f)
                {
                    ShipwrightTurretCooldownsByTeam[teamId] = cd;
                    continue;
                }

                Vector3 livePos = mount.RootObject != null
                    ? mount.RootObject.transform.position
                    : mount.ParentShip.transform.TransformPoint(mount.LocalPos);

                if (FireTurretOrBallistaAtBestTargetServer(teamId, livePos, isShipwrightBallista: true))
                {
                    ShipwrightTurretCooldownsByTeam[teamId] = TeamTurretFireIntervalSec;
                }
                else
                {
                    ShipwrightTurretCooldownsByTeam[teamId] = 0.5f;
                }
            }
        }

        private static bool FireTurretOrBallistaAtBestTargetServer(
            int teamId,
            Vector3 liveTurretPos,
            bool isShipwrightBallista)
        {
            const float maxRange = 78.0f;
            float maxRangeSq = maxRange * maxRange;
            string teamPeer = FindPrimaryPeerForTeam(teamId);
            Vector3 muzzlePos = liveTurretPos + new Vector3(0f, 0.95f, 0f);

            // Priority 1: Live RagnarokArmada / PvE enemies
            if (CurrentMode == FloodGameMode.RagnarokArmada || ActiveArmadaEnemyZdos.Count > 0)
            {
                (bool foundMonster, Vector3 monsterPos, Character monster) =
                    ResolvePriorityArmadaTargetServer(liveTurretPos, maxRange);
                if (foundMonster && monster != null && !monster.IsDead())
                {
                    var hit = new HitData();
                    hit.m_damage.m_pierce = TeamTurretVolleyDamage;
                    hit.m_point = monsterPos;
                    hit.m_dir = (monsterPos - muzzlePos).normalized;
                    hit.m_toolTier = 2;
                    monster.Damage(hit);

                    EmitBallistaFireFeedback(teamId, muzzlePos, monsterPos, isShipwrightBallista);
                    return true;
                }
            }

            // Priority 2: Rival raft pieces within range
            RaftTargetCandidate raftTarget = RaftTargetSelector.SelectBestTarget(
                Graph,
                teamId,
                liveTurretPos.x,
                liveTurretPos.z);
            if (raftTarget != null)
            {
                Vector3 targetPos = new Vector3(raftTarget.PosX, raftTarget.PosY + 0.45f, raftTarget.PosZ);
                if ((targetPos - liveTurretPos).sqrMagnitude <= maxRangeSq)
                {
                    HandleRaftPieceDamagedServer(teamPeer, raftTarget.PieceId, TeamTurretVolleyDamage);
                    EmitBallistaFireFeedback(teamId, muzzlePos, targetPos, isShipwrightBallista);
                    return true;
                }
            }

            // Priority 3: Rival Shipwright hulls (Drakkar / Longship / Karve / sailing Raft)
            int bestRivalTeam = 0;
            Vector3 bestShipPos = Vector3.zero;
            float bestShipDistSq = maxRangeSq;
            for (int otherTeam = 1; otherTeam <= 4; otherTeam++)
            {
                if (otherTeam == teamId)
                {
                    continue;
                }

                ShipZoneState st = DrakkarShipEngine.GetTeamShipState(otherTeam);
                if (st != null && st.IsSunk)
                {
                    continue;
                }

                if (DrakkarShipEngine.TryGetShipTransform(otherTeam, out Vector3 otherPos, out _))
                {
                    float dSq = (otherPos - liveTurretPos).sqrMagnitude;
                    if (dSq <= bestShipDistSq)
                    {
                        bestShipDistSq = dSq;
                        bestRivalTeam = otherTeam;
                        bestShipPos = otherPos + new Vector3(0f, 1.35f, 0f);
                    }
                }
            }

            if (bestRivalTeam > 0)
            {
                DrakkarShipEngine.ApplyShipHitServer(
                    bestRivalTeam,
                    bestShipPos,
                    TeamTurretVolleyDamage,
                    teamPeer,
                    out _,
                    out _);
                EmitBallistaFireFeedback(teamId, muzzlePos, bestShipPos, isShipwrightBallista);
                return true;
            }

            return false;
        }

        private static void EmitBallistaFireFeedback(
            int teamId,
            Vector3 muzzlePos,
            Vector3 targetPos,
            bool isShipwrightBallista)
        {
            if (GUIManager.IsHeadless())
            {
                return;
            }

            if (isShipwrightBallista)
            {
                DrakkarShipEngine.NotifyTeamDeckBallistaFired(teamId, targetPos, TeamTurretFireIntervalSec);
            }
            else
            {
                FloodSpatialAudioVfx.PlayBallistaBoltLaunch(muzzlePos, targetPos, ZNetScene.instance);
            }
        }

        private static void HandleManualBallistaFire(Ship ship, Vector3 muzzlePos, Vector3 targetPos)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer() || CurrentPhase != FloodPhase.Fight)
            {
                return;
            }

            int teamId = LocalTeamId > 0 ? LocalTeamId : 1;
            if (ship != null && DrakkarShipEngine.TryGetShipTeamForInstance(ship, out int shipTeam))
            {
                teamId = shipTeam;
            }

            FireTurretOrBallistaAtBestTargetServer(teamId, muzzlePos, isShipwrightBallista: false);
            ShipwrightTurretCooldownsByTeam[teamId] = TeamTurretFireIntervalSec;
        }

        private static void RemoveTrackedTurret(int pieceId)
        {
            for (int i = ActiveTeamTurrets.Count - 1; i >= 0; i--)
            {
                if (ActiveTeamTurrets[i].PieceId == pieceId)
                {
                    ActiveTeamTurrets.RemoveAt(i);
                }
            }
        }

        private static void ProcessSinkBatchServer(RaftSinkBatch batch)
        {
            if (batch == null || !batch.HasSunkNodes)
            {
                return;
            }

            var positions = new List<Vector3>(batch.SunkNodes.Count);
            var visuals = new List<FloodSunkPieceVisualInfo>(Math.Min(batch.SunkNodes.Count, 24));

            for (int i = 0; i < batch.SunkNodes.Count; i++)
            {
                RaftNode node = batch.SunkNodes[i];
                Vector3 pos = new Vector3(node.PosX, node.PosY, node.PosZ);
                positions.Add(pos);

                if (visuals.Count < 24)
                {
                    Quaternion rot = Quaternion.identity;
                    if (RaftPieceZdosById.TryGetValue(node.PieceId, out ZDOID zId) && ZDOMan.instance != null)
                    {
                        ZDO zdo = ZDOMan.instance.GetZDO(zId);
                        if (zdo != null && zdo.IsValid())
                        {
                            rot = zdo.GetRotation();
                        }
                    }

                    visuals.Add(new FloodSunkPieceVisualInfo
                    {
                        PrefabName = node.PrefabName,
                        PosX = pos.x,
                        PosY = pos.y,
                        PosZ = pos.z,
                        RotX = rot.x,
                        RotY = rot.y,
                        RotZ = rot.z,
                        RotW = rot.w
                    });
                }

                DestroyRaftPieceZdoByPieceId(node.PieceId);
            }

            FloodRpcBus.BroadcastRaftSink(batch.TeamId, batch.Reason, positions, visuals);
        }

        /// <summary>
        /// FL-1 O(1) raft piece ZDO destruction using RaftPieceZdosById (no world scan!).
        /// </summary>
        private static void DestroyRaftPieceZdoByPieceId(int pieceId)
        {
            if (pieceId <= 0)
            {
                return;
            }

            RemoveTrackedTurret(pieceId);

            if (!RaftPieceZdosById.TryGetValue(pieceId, out ZDOID zdoId))
            {
                return;
            }

            RaftPieceZdosById.Remove(pieceId);
            DestroyZdoByIdImmediate(zdoId);
        }

        private static void DestroyZdoByIdImmediate(ZDOID zdoId)
        {
            if (zdoId.IsNone() || ZDOMan.instance == null)
            {
                return;
            }

            ZDO zdo = ZDOMan.instance.GetZDO(zdoId);
            if (zdo != null && zdo.IsValid())
            {
                FloodBasinManager.DestroyZdoAndDetachInstance(zdo, ZDOMan.GetSessionID());
            }
        }

        private static void ClearAndRefundTeamRaftServer(string peerId, int teamId)
        {
            List<RaftNode> existing = Graph.GetTeamNodes(teamId);
            for (int i = 0; i < existing.Count; i++)
            {
                RaftNode node = existing[i];
                Graph.RemovePiece(node.PieceId);
                DestroyRaftPieceZdoByPieceId(node.PieceId);
                int refund = FloodBuildAndShopService.GetPieceCostGold(node.PrefabName);
                Economy.RefundBuildPiece(peerId, teamId, refund);
            }
        }

        private static void ClearTeamRaftGraphOnlyServer(int teamId)
        {
            List<RaftNode> existing = Graph.GetTeamNodes(teamId);
            for (int i = 0; i < existing.Count; i++)
            {
                RaftNode node = existing[i];
                Graph.RemovePiece(node.PieceId);
                RaftPieceZdosById.Remove(node.PieceId);
            }
        }

        private static void SpawnStarterTemplatePiecesServer(int teamId, StarterRaftTemplate template)
        {
            if (template == null || template.Pieces == null || ZNetScene.instance == null)
            {
                return;
            }

            Vector3 bayCenter = FloodBasinManager.GetBuildBayCenter(teamId);
            for (int i = 0; i < template.Pieces.Count; i++)
            {
                StarterRaftPieceOffset p = template.Pieces[i];
                if (p == null || string.IsNullOrWhiteSpace(p.PrefabName))
                {
                    continue;
                }

                Vector3 worldPos = bayCenter + new Vector3(p.OffsetX, p.OffsetY, p.OffsetZ);
                Quaternion worldRot = Quaternion.Euler(0f, p.YawDeg, 0f);

                if (!FloodCatalog.TryGetRaftPiece(p.PrefabName, out RaftPieceSpec spec))
                {
                    spec = new RaftPieceSpec
                    {
                        PrefabName = p.PrefabName,
                        DisplayName = p.PrefabName,
                        CostGold = FloodBuildAndShopService.GetPieceCostGold(p.PrefabName),
                        MaxHp = 1100f,
                        BuoyancyScore = 0f,
                        WeightScore = 4.5f,
                        IsHullFoundation = false,
                        TouchRadius = 2.25f
                    };
                }

                int pieceId = Graph.AddPiece(teamId, p.PrefabName, worldPos.x, worldPos.y, worldPos.z, spec);
                GameObject prefab = ZNetScene.instance.GetPrefab(p.PrefabName);
                if (prefab == null)
                {
                    continue;
                }

                GameObject go = UnityEngine.Object.Instantiate(prefab, worldPos, worldRot);
                if (go == null)
                {
                    continue;
                }

                WearNTear wnt = go.GetComponent<WearNTear>();
                if (wnt != null)
                {
                    wnt.m_noSupportWear = true;
                    wnt.m_noRoofWear = true;
                    wnt.m_support = 100f;
                    if (spec.MaxHp > 0f)
                    {
                        wnt.m_health = spec.MaxHp;
                    }
                }

                ZNetView znv = go.GetComponent<ZNetView>();
                if (znv != null && znv.IsValid())
                {
                    ZDO zdo = znv.GetZDO();
                    if (zdo != null)
                    {
                        zdo.Persistent = false;
                        zdo.Set(FloodZdoKeys.RoundPiece, true);
                        zdo.Set(FloodZdoKeys.RaftPiece, true);
                        zdo.Set(FloodZdoKeys.OwnerTeam, teamId);
                        zdo.Set(FloodZdoKeys.PieceId, pieceId);
                        RaftPieceZdosById[pieceId] = zdo.m_uid;
                        ConfigureSpecialRaftPieceZdoServer(pieceId, teamId, p.PrefabName, worldPos, zdo);
                    }
                }

                if (!GUIManager.IsHeadless() &&
                    string.Equals(p.PrefabName, "fermenter", StringComparison.OrdinalIgnoreCase))
                {
                    FloodCustomModelBuilder.EnsureBarrelPontoonVisualOnPiece(go);
                }
            }
        }

        private static void RefreshLocalSurvivingRaftTradeInGoldServer()
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return;
            }

            int localTeam = LocalTeamId > 0 ? LocalTeamId : 1;
            LocalSurvivingRaftTradeInGold = FloodShipwrightMath.ComputeTeamRaftTradeInGold(Graph.GetTeamNodes(localTeam));
        }

        private static void SnapshotSurvivingRaftsForNextRoundServer()
        {
            RoundCarryoverSnapshots.Clear();
            if (ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return;
            }

            for (int teamId = 1; teamId <= 4; teamId++)
            {
                bool hasShipwrightHull = DrakkarShipEngine.HasTeamShipwrightHull(teamId);
                ShipZoneState shipState = DrakkarShipEngine.GetTeamShipState(teamId);
                if (hasShipwrightHull && (shipState == null || !shipState.IsSunk))
                {
                    FloodShipClass survivingClass = DrakkarShipEngine.GetTeamShipClass(teamId);
                    RoundCarryoverSnapshots[teamId] = RaftCarryoverSnapshot.Capture(
                        teamId,
                        survivingNodes: null,
                        anchorX: 0f,
                        anchorY: 0f,
                        anchorZ: 0f,
                        hasShipwrightHull: true,
                        survivingHullClass: survivingClass);
                    continue;
                }

                List<RaftNode> teamNodes = Graph.GetTeamNodes(teamId);
                if (teamNodes == null || teamNodes.Count == 0)
                {
                    continue;
                }

                float sumX = 0f;
                float sumZ = 0f;
                float minY = float.MaxValue;
                int aliveCount = 0;

                for (int i = 0; i < teamNodes.Count; i++)
                {
                    RaftNode n = teamNodes[i];
                    if (n == null || n.CurrentHp <= 0f)
                    {
                        continue;
                    }

                    sumX += n.PosX;
                    sumZ += n.PosZ;
                    if (n.PosY < minY)
                    {
                        minY = n.PosY;
                    }

                    aliveCount++;
                }

                if (aliveCount <= 0)
                {
                    continue;
                }

                float anchorX = sumX / aliveCount;
                float anchorZ = sumZ / aliveCount;
                float anchorY = minY;

                RaftCarryoverSnapshot snapshot = RaftCarryoverSnapshot.Capture(
                    teamId,
                    teamNodes,
                    anchorX,
                    anchorY,
                    anchorZ,
                    hasShipwrightHull: false,
                    survivingHullClass: FloodShipClass.Raft);

                // Preserve piece rotations relative to the ship/bay heading when live ZDOs exist.
                if (ZDOMan.instance != null && snapshot.SurvivingPieces.Count > 0)
                {
                    int entryIdx = 0;
                    for (int i = 0; i < teamNodes.Count && entryIdx < snapshot.SurvivingPieces.Count; i++)
                    {
                        RaftNode n = teamNodes[i];
                        if (n == null || n.CurrentHp <= 0f || string.IsNullOrWhiteSpace(n.PrefabName))
                        {
                            continue;
                        }

                        if (RaftPieceZdosById.TryGetValue(n.PieceId, out ZDOID zdoId))
                        {
                            ZDO zdo = ZDOMan.instance.GetZDO(zdoId);
                            if (zdo != null && zdo.IsValid())
                            {
                                Quaternion q = zdo.GetRotation();
                                RaftCarryoverPieceEntry entry = snapshot.SurvivingPieces[entryIdx];
                                entry.RotX = q.x;
                                entry.RotY = q.y;
                                entry.RotZ = q.z;
                                entry.RotW = q.w;
                            }
                        }

                        entryIdx++;
                    }
                }

                if (snapshot.SurvivingPieces.Count > 0)
                {
                    RoundCarryoverSnapshots[teamId] = snapshot;
                }
            }
        }

        private static void RestoreCarriedOverTeamVesselsServer(
            FloodBalanceData balance,
            HashSet<int> occupiedHumanBays)
        {
            if (RoundCarryoverSnapshots.Count == 0 || occupiedHumanBays == null || occupiedHumanBays.Count == 0)
            {
                return;
            }

            Vector3 harborOrigin = FloodBasinManager.BasinOrigin;
            foreach (int teamId in occupiedHumanBays)
            {
                if (!RoundCarryoverSnapshots.TryGetValue(teamId, out RaftCarryoverSnapshot snapshot) || snapshot == null)
                {
                    continue;
                }

                Vector3 bayCenter = FloodBasinManager.GetBuildBayCenter(teamId);
                if (snapshot.HasShipwrightHull && snapshot.SurvivingHullClass != FloodShipClass.Raft)
                {
                    if (DrakkarShipEngine.SpawnOrUpgradeCoastalShipwrightHullServer(
                            teamId,
                            snapshot.SurvivingHullClass,
                            bayCenter,
                            harborOrigin,
                            balance))
                    {
                        Jotunn.Logger.LogInfo(
                            $"[ValheimFlood] Carried over Team {teamId}'s surviving Shipwright {snapshot.SurvivingHullClass} into Round {CurrentRound}.");
                        if (!GUIManager.IsHeadless() && teamId == LocalTeamId)
                        {
                            FloodHudOverlay.ShowToast(
                                $"Carried over your surviving {snapshot.SurvivingHullClass} into Round {CurrentRound}!",
                                3.8f);
                        }
                    }
                }
                else if (snapshot.SurvivingPieces != null && snapshot.SurvivingPieces.Count > 0)
                {
                    int restored = RestoreCarriedOverRaftPiecesServer(teamId, snapshot);
                    if (restored > 0)
                    {
                        Jotunn.Logger.LogInfo(
                            $"[ValheimFlood] Restored {restored} surviving raft pieces ({snapshot.SurvivingRaftTradeInGold}g trade-in value) for Team {teamId} in Round {CurrentRound}.");
                        if (!GUIManager.IsHeadless() && teamId == LocalTeamId)
                        {
                            FloodHudOverlay.ShowToast(
                                $"Restored {restored} surviving raft pieces ({snapshot.SurvivingRaftTradeInGold}g Shipwright trade-in value)!",
                                3.8f);
                        }
                    }
                }
            }
        }

        private static int RestoreCarriedOverRaftPiecesServer(int teamId, RaftCarryoverSnapshot snapshot)
        {
            if (snapshot == null || snapshot.SurvivingPieces == null || ZNetScene.instance == null)
            {
                return 0;
            }

            Vector3 bayCenter = FloodBasinManager.GetBuildBayCenter(teamId);
            float maxHalf = Mathf.Max(2.5f, FloodBasinManager.BuildBayHalfExtent - 1.0f);
            int restored = 0;

            for (int i = 0; i < snapshot.SurvivingPieces.Count; i++)
            {
                RaftCarryoverPieceEntry entry = snapshot.SurvivingPieces[i];
                if (entry == null || string.IsNullOrWhiteSpace(entry.PrefabName))
                {
                    continue;
                }

                if (!FloodCatalog.TryGetRaftPiece(entry.PrefabName, out RaftPieceSpec spec) || spec == null)
                {
                    continue;
                }

                GameObject prefab = ZNetScene.instance.GetPrefab(spec.PrefabName);
                if (prefab == null)
                {
                    continue;
                }

                float clampedX = Mathf.Clamp(entry.LocalOffsetX, -maxHalf, maxHalf);
                float clampedY = Mathf.Clamp(entry.LocalOffsetY, 0f, 10f);
                float clampedZ = Mathf.Clamp(entry.LocalOffsetZ, -maxHalf, maxHalf);
                Vector3 worldPos = bayCenter + new Vector3(clampedX, clampedY, clampedZ);

                float qMagSq = (entry.RotX * entry.RotX) + (entry.RotY * entry.RotY) + (entry.RotZ * entry.RotZ) + (entry.RotW * entry.RotW);
                Quaternion worldRot;
                if (qMagSq > 0.0001f && !float.IsNaN(qMagSq) && !float.IsInfinity(qMagSq))
                {
                    float inv = 1f / Mathf.Sqrt(qMagSq);
                    worldRot = new Quaternion(entry.RotX * inv, entry.RotY * inv, entry.RotZ * inv, entry.RotW * inv);
                }
                else
                {
                    worldRot = Quaternion.identity;
                }

                int pieceId = Graph.AddPiece(teamId, spec.PrefabName, worldPos.x, worldPos.y, worldPos.z, spec);
                GameObject go = UnityEngine.Object.Instantiate(prefab, worldPos, worldRot);
                if (go == null)
                {
                    Graph.RemovePiece(pieceId);
                    continue;
                }

                WearNTear wnt = go.GetComponent<WearNTear>();
                if (wnt != null)
                {
                    wnt.m_noSupportWear = true;
                    wnt.m_noRoofWear = true;
                    wnt.m_support = 100f;
                    if (spec.MaxHp > 0f)
                    {
                        wnt.m_health = spec.MaxHp;
                    }
                }

                ZNetView znv = go.GetComponent<ZNetView>();
                if (znv != null && znv.IsValid())
                {
                    ZDO zdo = znv.GetZDO();
                    if (zdo != null)
                    {
                        zdo.Persistent = false;
                        zdo.Set(FloodZdoKeys.RoundPiece, true);
                        zdo.Set(FloodZdoKeys.RaftPiece, true);
                        zdo.Set(FloodZdoKeys.OwnerTeam, teamId);
                        zdo.Set(FloodZdoKeys.PieceId, pieceId);
                        RaftPieceZdosById[pieceId] = zdo.m_uid;
                        ConfigureSpecialRaftPieceZdoServer(pieceId, teamId, spec.PrefabName, worldPos, zdo);
                    }
                }

                if (!GUIManager.IsHeadless() &&
                    string.Equals(spec.PrefabName, "fermenter", StringComparison.OrdinalIgnoreCase))
                {
                    FloodCustomModelBuilder.EnsureBarrelPontoonVisualOnPiece(go);
                }

                restored++;
            }

            return restored;
        }

        private static int DeployEmergencyLifeRaftsForEmptyTeamsServer()
        {
            StarterRaftTemplate lifeRaft = StarterRaftCatalog.EmergencyLifeRaft;
            if (lifeRaft == null)
            {
                return 0;
            }

            int deployedCount = 0;
            var handledTeams = new HashSet<int>();
            foreach (PlayerMatchState p in Economy.Players.Values)
            {
                if (p == null || p.IsBot || !p.IsAlive || p.TeamId <= 0 || !handledTeams.Add(p.TeamId))
                {
                    continue;
                }

                if (Graph.GetTeamPieceCount(p.TeamId) > 0)
                {
                    continue;
                }

                if (Economy.GetSpendableBuildGold(p.PeerId, p.TeamId) < lifeRaft.CostGold)
                {
                    continue;
                }

                if (Economy.TrySpendForBuildPiece(p.PeerId, p.TeamId, lifeRaft.CostGold, out _))
                {
                    SpawnStarterTemplatePiecesServer(p.TeamId, lifeRaft);
                    BroadcastSingleEconomyServer(p.PeerId);
                    FloodRpcBus.BroadcastBuoyancy(Graph.GetTeamSummary(p.TeamId));
                    deployedCount++;
                    Jotunn.Logger.LogInfo($"[ValheimFlood] Deployed automatic {lifeRaft.CostGold}g Emergency Life-Raft for Team {p.TeamId}.");
                }
            }

            if (deployedCount > 0)
            {
                string alert = $"Auto Life-Raft deployed (-{lifeRaft.CostGold}g) — jump aboard!";
                BroadcastPhaseBannerServer("THE TIDE RISES!", alert, "#FFD700", 4.0f);
                if (!GUIManager.IsHeadless())
                {
                    FloodHudOverlay.ShowToast(alert, 4.5f);
                }
            }

            return deployedCount;
        }

        // -----------------------------------------------------------------
        // Ready Vote, Participants, Sync & Telemetry Helpers
        // -----------------------------------------------------------------

        private static string HandleReadyVoteServer(long senderPeerId)
        {
            if (!IsMatchActive || (CurrentPhase != FloodPhase.Build && CurrentPhase != FloodPhase.Lobby))
            {
                return "Ready vote is only active during Build / Prep phase.";
            }

            string peerId = FloodRpcBus.ResolvePeerIdFromSender(senderPeerId);
            if (!ReadyPeers.Add(peerId))
            {
                ReadyPeers.Remove(peerId);
            }

            int livingHumans = Math.Max(1, CountLivingHumansServer());
            int threshold = livingHumans <= 2 ? livingHumans : (livingHumans / 2) + 1;
            int readyCount = ReadyPeers.Count;

            if (readyCount >= threshold && PhaseRemainingSec > ReadyVoteClampSeconds)
            {
                PhaseRemainingSec = ReadyVoteClampSeconds;
                BroadcastCurrentMatchStateServer();
                BroadcastPhaseBannerServer(
                    "MAJORITY READY!",
                    $"Flood gates opening in {ReadyVoteClampSeconds:F0}s! ({readyCount}/{livingHumans})",
                    "#72FF8C",
                    3.0f);
                return $"Majority Ready ({readyCount}/{livingHumans}) — clamping timer to {ReadyVoteClampSeconds:F0}s!";
            }

            BroadcastCurrentMatchStateServer();
            return $"Ready vote updated: {readyCount}/{livingHumans} ready (need {threshold}).";
        }

        private static void RegisterConnectedParticipantsServer(FloodGameMode mode)
        {
            var roster = new List<(string PeerId, string Name)>();

            if (!GUIManager.IsHeadless() && Player.m_localPlayer != null)
            {
                string localPeer = FloodRpcBus.ResolveLocalPeerId();
                string localName = Player.m_localPlayer.GetPlayerName();
                roster.Add((localPeer, string.IsNullOrWhiteSpace(localName) ? "Host" : localName));
            }

            ZNet znet = ZNet.instance;
            if (znet != null)
            {
                List<ZNetPeer> peers = znet.GetPeers();
                for (int i = 0; i < peers.Count; i++)
                {
                    ZNetPeer peer = peers[i];
                    if (peer == null)
                    {
                        continue;
                    }

                    string peerId = FloodRpcBus.ResolvePeerIdFromSender(peer.m_uid);
                    string pName = !string.IsNullOrWhiteSpace(peer.m_playerName) ? peer.m_playerName : peerId;
                    roster.Add((peerId, pName));
                }
            }

            if (roster.Count == 0)
            {
                roster.Add((FloodRpcBus.ResolveLocalPeerId(), "Viking"));
            }

            int maxTeamCount = mode == FloodGameMode.RagnarokArmada
                ? 1
                : (mode == FloodGameMode.DrakkarWars
                    ? 2
                    : (mode == FloodGameMode.TeamFlood ? Math.Min(4, Math.Max(2, (roster.Count + 1) / 2)) : Math.Min(4, Math.Max(1, roster.Count))));

            for (int i = 0; i < roster.Count; i++)
            {
                int teamId = (mode == FloodGameMode.PracticeDockyard || mode == FloodGameMode.RagnarokArmada)
                    ? 1
                    : ((i % maxTeamCount) + 1);

                PeerTeams[roster[i].PeerId] = teamId;
                PlayerMatchState p = Economy.RegisterPlayer(roster[i].PeerId, roster[i].Name, teamId, isBot: false);
                GetOrCreateTelemetry(p);
            }

            ActiveTeamCount = maxTeamCount;
        }

        private static void PruneDisconnectedPeersServer()
        {
            ZNet znet = ZNet.instance;
            if (znet == null)
            {
                return;
            }

            var connected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!GUIManager.IsHeadless() && Player.m_localPlayer != null)
            {
                connected.Add(FloodRpcBus.ResolveLocalPeerId());
            }

            List<ZNetPeer> peers = znet.GetPeers();
            for (int i = 0; i < peers.Count; i++)
            {
                ZNetPeer peer = peers[i];
                if (peer == null)
                {
                    continue;
                }

                string peerId = FloodRpcBus.ResolvePeerIdFromSender(peer.m_uid);
                connected.Add(peerId);

                // Register mid-match late-joiners cleanly (marked dead during active FloodRise/Fight -> spectator, except co-op Armada joins Team 1).
                if (!Economy.Players.ContainsKey(peerId))
                {
                    int teamId = (CurrentMode == FloodGameMode.PracticeDockyard || CurrentMode == FloodGameMode.RagnarokArmada)
                        ? 1
                        : ((PeerTeams.Count % Math.Max(1, ActiveTeamCount)) + 1);
                    PeerTeams[peerId] = teamId;
                    string pName = !string.IsNullOrWhiteSpace(peer.m_playerName) ? peer.m_playerName : peerId;
                    PlayerMatchState joined = Economy.RegisterPlayer(peerId, pName, teamId, isBot: false);
                    if (CurrentMode != FloodGameMode.RagnarokArmada &&
                        (CurrentPhase == FloodPhase.FloodRise || CurrentPhase == FloodPhase.Fight))
                    {
                        joined.IsAlive = false;
                    }

                    GetOrCreateTelemetry(joined);
                    BroadcastSingleEconomyServer(peerId);
                    BroadcastCurrentMatchStateServer();
                }
            }

            bool prunedReady = false;
            foreach (PlayerMatchState p in Economy.Players.Values)
            {
                if (!p.IsBot && p.IsAlive && !connected.Contains(p.PeerId))
                {
                    p.IsAlive = false;
                    if (ReadyPeers.Remove(p.PeerId))
                    {
                        prunedReady = true;
                    }
                }
            }

            if (prunedReady)
            {
                BroadcastCurrentMatchStateServer();
            }
        }

        private static void CleanupRoundEntitiesServer()
        {
            CleanupArmadaEntitiesServer();
            FloodBotController.ClearBotsServer();
            DrakkarShipEngine.CleanupFleetServer();
            FloodNavalTwistsController.ResetAll();
            OceanLocatorService.RestoreVanillaWind();
            FloodBasinManager.CleanupAllRoundZdosServer();
        }

        private static void BroadcastCurrentMatchStateServer()
        {
            int readyCount = ReadyPeers.Count;
            int livingHumans = CountLivingHumansServer();
            LocalReadyCount = readyCount;
            LocalLivingHumanCount = livingHumans;

            bool isOceanMode = IsOceanShipMode(CurrentMode);
            Vector3 oceanCenter = isOceanMode ? _activeOceanCenter : Vector3.zero;
            Vector3 redSpawn = isOceanMode ? DrakkarShipEngine.GetTeamDeckSpawn(1) : Vector3.zero;
            Vector3 blueSpawn = isOceanMode
                ? (CurrentMode == FloodGameMode.RagnarokArmada ? redSpawn : DrakkarShipEngine.GetTeamDeckSpawn(2))
                : Vector3.zero;

            FloodRpcBus.BroadcastMatchState(
                CurrentMode,
                CurrentPhase,
                CurrentRound,
                MaxRounds,
                PhaseRemainingSec,
                ActiveArenaOrShipLabel,
                ActiveTeamCount,
                oceanCenter,
                redSpawn,
                blueSpawn,
                readyCount,
                livingHumans);
        }

        private static void BroadcastPhaseBannerServer(string title, string subtitle, string accentHex, float durationSec = 3.5f)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return;
            }

            FloodRpcBus.BroadcastPhaseBanner(new FloodPhaseBannerData
            {
                Title = title ?? string.Empty,
                Subtitle = subtitle ?? string.Empty,
                AccentHex = string.IsNullOrWhiteSpace(accentHex) ? "#FFD700" : accentHex,
                DurationSec = durationSec > 0.2f ? durationSec : 3.5f
            });
        }

        private static void BroadcastAllEconomiesServer()
        {
            foreach (string peerId in Economy.Players.Keys)
            {
                if (!Economy.Players[peerId].IsBot)
                {
                    BroadcastSingleEconomyServer(peerId);
                }
            }
        }

        private static void BroadcastSingleEconomyServer(string peerId)
        {
            string normalized = FloodPeerIdHelper.NormalizePeerId(peerId);
            if (!Economy.Players.TryGetValue(normalized, out PlayerMatchState p) || p.IsBot)
            {
                return;
            }

            string csv = JoinHashSetCsv(p.UnlockedShopItems);
            FloodRpcBus.BroadcastEconomy(
                p.PeerId,
                p.TeamId,
                p.PersonalGold,
                Economy.GetTeamGold(p.TeamId),
                csv,
                p.BasaltBombCharges);
        }

        private static void BroadcastAllTeamBuoyanciesServer()
        {
            var seen = new HashSet<int>();
            foreach (int teamId in PeerTeams.Values)
            {
                if (seen.Add(teamId))
                {
                    FloodRpcBus.BroadcastBuoyancy(Graph.GetTeamSummary(teamId));
                }
            }
        }

        private static void BroadcastScoreboardNowServer()
        {
            FloodRpcBus.BroadcastScoreboard(Economy.BuildScoreboard());
        }

        private static FloodPlayerMatchTelemetry GetOrCreateTelemetry(PlayerMatchState p)
        {
            if (p == null)
            {
                return new FloodPlayerMatchTelemetry();
            }

            if (!MatchTelemetry.TryGetValue(p.PeerId, out FloodPlayerMatchTelemetry tel))
            {
                tel = new FloodPlayerMatchTelemetry
                {
                    PeerId = p.PeerId,
                    DisplayName = p.DisplayName,
                    IsBot = p.IsBot
                };
                MatchTelemetry[p.PeerId] = tel;
            }
            else if (!string.IsNullOrWhiteSpace(p.DisplayName))
            {
                tel.DisplayName = p.DisplayName;
            }

            return tel;
        }

        private static int CountLivingHumansServer()
        {
            int count = 0;
            foreach (PlayerMatchState p in Economy.Players.Values)
            {
                if (!p.IsBot && p.IsAlive)
                {
                    count++;
                }
            }

            return count;
        }

        private static int CountHumansOnTeam(int teamId)
        {
            int count = 0;
            foreach (PlayerMatchState p in Economy.Players.Values)
            {
                if (!p.IsBot && p.TeamId == teamId)
                {
                    count++;
                }
            }

            return count;
        }

        private static HashSet<int> CollectOccupiedHumanBays()
        {
            var bays = new HashSet<int>();
            foreach (PlayerMatchState p in Economy.Players.Values)
            {
                if (!p.IsBot && p.TeamId >= 1 && p.TeamId <= 4)
                {
                    bays.Add(p.TeamId);
                }
            }

            if (bays.Count == 0)
            {
                bays.Add(1);
            }

            return bays;
        }

        private static string FindPrimaryPeerForTeam(int teamId)
        {
            foreach (PlayerMatchState p in Economy.Players.Values)
            {
                if (p.TeamId == teamId)
                {
                    return p.PeerId;
                }
            }

            return string.Empty;
        }

        private static int ResolveTeamForPeer(string peerId)
        {
            string normalized = FloodPeerIdHelper.NormalizePeerId(peerId);
            if (string.IsNullOrEmpty(normalized))
            {
                return 0;
            }

            if (PeerTeams.TryGetValue(normalized, out int team))
            {
                return team;
            }

            if (FloodPeerIdHelper.AreSamePeer(normalized, FloodRpcBus.ResolveLocalPeerId()))
            {
                return LocalTeamId;
            }

            return 0;
        }

        private static string ResolvePeerIdFromPlayer(Player player)
        {
            if (player == null)
            {
                return string.Empty;
            }

            if (player == Player.m_localPlayer)
            {
                return FloodRpcBus.ResolveLocalPeerId();
            }

            ZNet znet = ZNet.instance;
            if (znet != null)
            {
                ZDOID charId = player.GetZDOID();
                List<ZNetPeer> peers = znet.GetPeers();
                if (peers != null)
                {
                    for (int i = 0; i < peers.Count; i++)
                    {
                        ZNetPeer peer = peers[i];
                        if (peer != null && peer.m_characterID == charId)
                        {
                            return FloodRpcBus.ResolvePeerIdFromSender(peer.m_uid);
                        }
                    }
                }
            }

            return string.Empty;
        }

        private static HashSet<string> GetUnlockedSetForPeer(string peerId)
        {
            string normalized = FloodPeerIdHelper.NormalizePeerId(peerId);
            if (Economy.Players.TryGetValue(normalized, out PlayerMatchState p))
            {
                return p.UnlockedShopItems;
            }

            return LocalUnlockedItems;
        }

        public static Vector3 GetActiveArenaCenter()
        {
            return IsOceanShipMode(CurrentMode)
                ? _activeOceanCenter
                : FloodBasinManager.BasinOrigin;
        }

        private static void RefreshHeadlessReferencePositionServer()
        {
            if (!GUIManager.IsHeadless() || ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return;
            }

            Vector3 activeCenter = GetActiveArenaCenter();
            if (activeCenter.sqrMagnitude > 1f)
            {
                ZNet.instance.SetReferencePosition(activeCenter);
            }
        }

        private static void ResetHeadlessReferencePositionServer()
        {
            if (GUIManager.IsHeadless() && ZNet.instance != null && ZNet.instance.IsServer())
            {
                ZNet.instance.SetReferencePosition(Vector3.zero);
            }
        }

        private static Vector3 ResolvePrimaryPlayerTargetPos()
        {
            if (!GUIManager.IsHeadless() && Player.m_localPlayer != null)
            {
                return Player.m_localPlayer.transform.position;
            }

            if (IsOceanShipMode(CurrentMode))
            {
                return DrakkarShipEngine.GetTeamDeckSpawn(1);
            }

            return FloodBasinManager.GetBuildBayCenter(1);
        }

        // -----------------------------------------------------------------
        // Client Tactical Radar Assembly & Spectator Perch
        // -----------------------------------------------------------------

        private static void UpdateClientTacticalRadar(float dt, Player local, FloodBalanceData balance)
        {
            bool radarEnabled = balance != null && balance.EnableTacticalMinimapRadar;
            if (!IsMatchActive || !radarEnabled)
            {
                FloodTacticalRadar.UpdateRadar(dt, IsMatchActive, radarEnabled, Vector3.zero, 55f, Vector3.zero, 0f, null);
                return;
            }

            RadarBlipScratch.Clear();
            Vector3 arenaCenter = GetActiveArenaCenter();
            bool isOceanMode = IsOceanShipMode(CurrentMode);
            float halfSpan = isOceanMode ? 180f : 55f;

            if (isOceanMode)
            {
                if (DrakkarShipEngine.IsMaelstromActive)
                {
                    RadarBlipScratch.Add(new RadarBlip(arenaCenter.x, arenaCenter.z, RadarBlip.KindMaelstromEye));
                }

                if (DrakkarShipEngine.TryGetShipTransform(1, out Vector3 redPos, out _))
                {
                    RadarBlipScratch.Add(new RadarBlip(redPos.x, redPos.z, RadarBlip.KindTeam1Red));
                }
                else if (DrakkarShipEngine.RedShipState != null)
                {
                    RadarBlipScratch.Add(new RadarBlip(DrakkarShipEngine.RedShipState.ShipPosX, DrakkarShipEngine.RedShipState.ShipPosZ, RadarBlip.KindTeam1Red));
                }

                if (CurrentMode == FloodGameMode.DrakkarWars)
                {
                    if (DrakkarShipEngine.TryGetShipTransform(2, out Vector3 bluePos, out _))
                    {
                        RadarBlipScratch.Add(new RadarBlip(bluePos.x, bluePos.z, RadarBlip.KindTeam2Blue));
                    }
                    else if (DrakkarShipEngine.BlueShipState != null)
                    {
                        RadarBlipScratch.Add(new RadarBlip(DrakkarShipEngine.BlueShipState.ShipPosX, DrakkarShipEngine.BlueShipState.ShipPosZ, RadarBlip.KindTeam2Blue));
                    }
                }
            }
            else
            {
                int teams = Mathf.Clamp(ActiveTeamCount > 0 ? ActiveTeamCount : 4, 1, 4);
                for (int t = 1; t <= teams; t++)
                {
                    Vector3 bay = FloodBasinManager.GetBuildBayCenter(t);
                    RadarBlipScratch.Add(new RadarBlip(bay.x, bay.z, (byte)t));
                }
            }

            if (FloodNavalTwistsController.TryGetLeviathanPosition(out Vector3 levPos))
            {
                RadarBlipScratch.Add(new RadarBlip(levPos.x, levPos.z, RadarBlip.KindLeviathan));
            }

            FlotsamPosScratch.Clear();
            FloodNavalTwistsController.CopyFlotsamPositions(FlotsamPosScratch);
            for (int i = 0; i < FlotsamPosScratch.Count; i++)
            {
                RadarBlipScratch.Add(new RadarBlip(FlotsamPosScratch[i].x, FlotsamPosScratch[i].z, RadarBlip.KindFlotsam));
            }

            FloodBotController.CopyBotRadarBlips(RadarBlipScratch);

            FloodTacticalRadar.UpdateRadar(
                dt,
                isActive: true,
                enabled: true,
                arenaCenter: arenaCenter,
                halfSpanMeters: halfSpan,
                localPlayerPos: local.transform.position,
                localYawDeg: local.transform.eulerAngles.y,
                blips: RadarBlipScratch);
        }

        private static void WarpLocalPlayerToSpectatorBalcony(Player local)
        {
            if (local == null)
            {
                return;
            }

            Vector3 perchPos;
            bool hasLookRot = false;
            Quaternion lookRot = Quaternion.identity;
            string toastMessage = "Spectator Balcony — watching the rest of the round!";

            if (IsOceanShipMode(CurrentMode))
            {
                Vector3 center = _activeOceanCenter.sqrMagnitude > 1f ? _activeOceanCenter : local.transform.position;
                perchPos = new Vector3(center.x, FloodConstants.SeaLevelY + 24f, center.z - 95f);
                EnsureOceanSpectatorPlatform(perchPos);
                perchPos += Vector3.up * 1.2f;
            }
            else if (FloodBasinManager.IsCoastalOceanMode &&
                     OceanLocatorService.TryResolveShorelineSpectatorPerch(
                         FloodBasinManager.ActiveBasinOrigin,
                         out Vector3 shorelinePerch,
                         out Quaternion shorelineLookRot))
            {
                FloodBasinManager.SpawnCoastalHarborDressingClient();
                perchPos = shorelinePerch + Vector3.up * 0.45f;
                lookRot = shorelineLookRot;
                hasLookRot = true;
                toastMessage = "Shoreline Campfire Overlook — watching the harbor battle!";
            }
            else
            {
                perchPos = FloodBasinManager.GetSpectatorSpawnPoint() + Vector3.up * 0.6f;
            }

            TeleportLocalPlayer(local, perchPos);
            if (hasLookRot)
            {
                ApplyLocalPlayerLookRotation(local, lookRot);
            }

            FloodHudOverlay.ShowToast(toastMessage, 3.5f);
        }

        private static void ApplyLocalPlayerLookRotation(Player local, Quaternion lookRot)
        {
            if (local == null)
            {
                return;
            }

            local.transform.rotation = lookRot;
            if (local.m_body != null)
            {
                local.m_body.rotation = lookRot;
            }

            local.m_lookYaw = lookRot;
            local.SetLookDir(lookRot * Vector3.forward);

            ZDO playerZdo = local.m_nview != null ? local.m_nview.GetZDO() : null;
            if (playerZdo != null)
            {
                playerZdo.SetRotation(lookRot);
            }
        }

        private static void EnsureOceanSpectatorPlatform(Vector3 platformPos)
        {
            if (_oceanSpectatorPlatform == null)
            {
                _oceanSpectatorPlatform = new GameObject("ValheimFlood_OceanSpectatorPerch");
                int pieceLayer = LayerMask.NameToLayer("piece");
                _oceanSpectatorPlatform.layer = pieceLayer >= 0 ? pieceLayer : 0;
                BoxCollider box = _oceanSpectatorPlatform.AddComponent<BoxCollider>();
                box.size = new Vector3(12f, 1.0f, 12f);
            }

            _oceanSpectatorPlatform.transform.SetPositionAndRotation(platformPos, Quaternion.identity);
        }

        private static void DestroyOceanSpectatorPlatform()
        {
            if (_oceanSpectatorPlatform != null)
            {
                UnityEngine.Object.Destroy(_oceanSpectatorPlatform);
                _oceanSpectatorPlatform = null;
            }
        }

        // -----------------------------------------------------------------
        // Local Client Utility ([P] Basalt Bomb / 2.5s Deck Plank Repair)
        // -----------------------------------------------------------------

        private static void TryTriggerLocalUtility(Player local)
        {
            if (local == null || local.IsDead())
            {
                return;
            }

            if (LocalUtilityCooldownRemaining > 0.05f)
            {
                FloodHudOverlay.ShowToast($"Utility on cooldown ({LocalUtilityCooldownRemaining:F1}s).", 2.0f);
                return;
            }

            FloodBalanceData balance = FloodBalanceConfig.Current ?? new FloodBalanceData();

            if (IsOceanShipMode(CurrentMode))
            {
                if (CurrentPhase != FloodPhase.Fight)
                {
                    FloodHudOverlay.ShowToast("Deck Plank Repair is available during Naval Battle.", 2.0f);
                    return;
                }

                if (_isChannelingPlankRepair)
                {
                    return;
                }

                // Enforce being aboard or within 4.0m of own team's ship/raft (no swimming 50m away!).
                if (!TryResolveOwnShipForPlankRepair(local, out Ship repairShip))
                {
                    FloodHudOverlay.ShowToast("Board or swim within 4m of your ship to repair!", 2.4f);
                    return;
                }

                _isChannelingPlankRepair = true;
                _wasCrouchingForPlankRepair = true;
                _plankRepairElapsed = 0f;
                _plankRepairAudioAccum = 0f;
                _plankRepairShip = repairShip;
                if (repairShip != null)
                {
                    // Store start position in ship-local space so standing still on a moving ship NEVER aborts [P] repair!
                    _plankRepairUseShipLocal = true;
                    _plankRepairStartPos = repairShip.transform.InverseTransformPoint(local.transform.position);
                }
                else
                {
                    _plankRepairUseShipLocal = false;
                    _plankRepairStartPos = local.transform.position;
                }

                _plankRepairStartHp = local.GetHealth();
                PlankRepairChannelProgress = 0.01f;
                TryTemporarilyEquipHammerForRepair(local);
                local.SetCrouch(true);
                local.m_zanim?.SetTrigger("swing_hammer");
                FloodSpatialAudioVfx.PlayPlankRepairTick(local.transform.position, completed: false);
                FloodHudOverlay.ShowToast("Repairing deck planks... hold steady!", 2.5f);
                return;
            }

            // Flood modes: [P] Basalt Bomb
            if (CurrentPhase != FloodPhase.FloodRise && CurrentPhase != FloodPhase.Fight)
            {
                FloodHudOverlay.ShowToast("Basalt Bomb can be thrown once the Flood begins!", 2.0f);
                return;
            }

            if (LocalBasaltCharges <= 0)
            {
                FloodHudOverlay.ShowToast($"No Basalt Bomb charges left! Buy refills in Haldor Shop [{FloodConfig.ShopKeyLabel}].", 2.5f);
                return;
            }

            Vector3 forward = local.GetLookDir();
            forward.y = 0f;
            if (forward.sqrMagnitude < 0.01f)
            {
                forward = local.transform.forward;
            }

            Vector3 aimPos = local.transform.position + (forward.normalized * 4.0f);
            aimPos.y = DynamicWaterController.CurrentWaterY;

            LocalUtilityCooldownRemaining = Mathf.Max(2f, balance.BasaltBombCooldownSec);
            FloodRpcBus.SendUtilityTriggerRequest(FloodUtilityKind.BasaltBomb, aimPos);
            FloodHudOverlay.ShowToast("Basalt Bomb deployed! 8s floating stepping stone!", 2.5f);
        }

        private static bool TryResolveOwnShipForPlankRepair(Player local, out Ship repairShip)
        {
            repairShip = null;
            if (local == null)
            {
                return false;
            }

            int ownTeam = CurrentMode == FloodGameMode.RagnarokArmada
                ? 1
                : (LocalTeamId > 0 ? LocalTeamId : 1);

            Ship standingShip = local.GetStandingOnShip();
            if (standingShip != null)
            {
                if (!DrakkarShipEngine.TryGetShipTeamForInstance(standingShip, out int standingTeam) ||
                    standingTeam == ownTeam ||
                    CurrentMode == FloodGameMode.RagnarokArmada)
                {
                    repairShip = standingShip;
                    return true;
                }
            }

            Ship ownShip = DrakkarShipEngine.TryGetLiveTeamShip(ownTeam);
            if (ownShip == null)
            {
                return false;
            }

            Vector3 p = local.transform.position;
            float bestDistSq = float.MaxValue;
            Collider[] cols = ownShip.GetComponentsInChildren<Collider>(false);
            if (cols != null && cols.Length > 0)
            {
                for (int i = 0; i < cols.Length; i++)
                {
                    Collider col = cols[i];
                    if (col == null || !col.enabled || col.isTrigger)
                    {
                        continue;
                    }

                    Vector3 closest = col.ClosestPoint(p);
                    float dSq = (closest - p).sqrMagnitude;
                    if (dSq < bestDistSq)
                    {
                        bestDistSq = dSq;
                    }
                }
            }

            if (bestDistSq == float.MaxValue)
            {
                // Fallback horizontal check around ship deck footprint
                Vector3 localPt = ownShip.transform.InverseTransformPoint(p);
                float dx = Mathf.Max(0f, Mathf.Abs(localPt.x) - 2.4f);
                float dz = Mathf.Max(0f, Mathf.Abs(localPt.z) - 5.5f);
                float dy = Mathf.Max(0f, Mathf.Abs(localPt.y - 1.5f) - 2.0f);
                bestDistSq = (dx * dx) + (dy * dy) + (dz * dz);
            }

            if (bestDistSq <= PlankRepairMaxShipDistanceMeters * PlankRepairMaxShipDistanceMeters)
            {
                repairShip = ownShip;
                return true;
            }

            return false;
        }

        private static void TryTemporarilyEquipHammerForRepair(Player local)
        {
            _plankRepairPrevRightItem = null;
            _plankRepairTempHammer = null;
            if (local == null || local.GetInventory() == null)
            {
                return;
            }

            ItemDrop.ItemData currentRight = local.m_rightItem;
            if (currentRight != null &&
                currentRight.m_dropPrefab != null &&
                string.Equals(currentRight.m_dropPrefab.name, "Hammer", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            ItemDrop.ItemData hammer = local.GetInventory().GetItem("$item_hammer");
            if (hammer == null)
            {
                List<ItemDrop.ItemData> allItems = local.GetInventory().GetAllItems();
                if (allItems != null)
                {
                    for (int i = 0; i < allItems.Count; i++)
                    {
                        ItemDrop.ItemData candidate = allItems[i];
                        if (candidate != null &&
                            candidate.m_dropPrefab != null &&
                            string.Equals(candidate.m_dropPrefab.name, "Hammer", StringComparison.OrdinalIgnoreCase))
                        {
                            hammer = candidate;
                            break;
                        }
                    }
                }
            }

            if (hammer != null)
            {
                _plankRepairPrevRightItem = currentRight;
                _plankRepairTempHammer = hammer;
                local.EquipItem(hammer, triggerEquipEffects: false);
            }
        }

        private static void RestorePreRepairWeaponIfNeeded(Player local)
        {
            if (local != null && !local.IsDead() && _plankRepairTempHammer != null)
            {
                if (_plankRepairPrevRightItem != null &&
                    local.GetInventory() != null &&
                    local.GetInventory().GetAllItems().Contains(_plankRepairPrevRightItem))
                {
                    local.EquipItem(_plankRepairPrevRightItem, triggerEquipEffects: false);
                }
                else
                {
                    local.UnequipItem(_plankRepairTempHammer, triggerEquipEffects: false);
                }
            }

            _plankRepairPrevRightItem = null;
            _plankRepairTempHammer = null;
        }

        private static void TickLocalPlankRepairChannel(Player local, float dt)
        {
            FloodBalanceData balance = FloodBalanceConfig.Current ?? new FloodBalanceData();
            float duration = Mathf.Max(0.5f, balance.PlankRepairDurationSec);

            if (local == null || local.IsDead() || CurrentPhase != FloodPhase.Fight)
            {
                CancelLocalPlankRepair(applyPenalty: false);
                return;
            }

            Vector3 currentPos = (_plankRepairUseShipLocal && _plankRepairShip != null)
                ? _plankRepairShip.transform.InverseTransformPoint(local.transform.position)
                : local.transform.position;

            bool withinMoveLimit = FloodShipwrightMath.IsLocalRepairWithinMoveLimit(
                _plankRepairStartPos.x,
                _plankRepairStartPos.y,
                _plankRepairStartPos.z,
                currentPos.x,
                currentPos.y,
                currentPos.z,
                PlankRepairInterruptMoveMeters);

            if (!withinMoveLimit || local.GetHealth() < _plankRepairStartHp - 0.5f)
            {
                CancelLocalPlankRepair(applyPenalty: true);
                FloodHudOverlay.ShowToast("Deck Plank Repair interrupted! (3s penalty)", 2.2f);
                return;
            }

            _plankRepairElapsed += dt;
            _plankRepairAudioAccum += dt;
            local.SetCrouch(true);
            if (_plankRepairAudioAccum >= PlankRepairAudioTickSec)
            {
                _plankRepairAudioAccum -= PlankRepairAudioTickSec;
                local.m_zanim?.SetTrigger("swing_hammer");
                FloodSpatialAudioVfx.PlayPlankRepairTick(local.transform.position, completed: false);
            }

            PlankRepairChannelProgress = Mathf.Clamp01(_plankRepairElapsed / duration);

            if (_plankRepairElapsed >= duration)
            {
                CancelLocalPlankRepair(applyPenalty: false);
                float cd = CurrentMode == FloodGameMode.RagnarokArmada
                    ? Mathf.Clamp(balance.PlankRepairCooldownSec, 2f, 12f)
                    : Mathf.Max(2f, balance.PlankRepairCooldownSec);
                LocalUtilityCooldownRemaining = cd;
                FloodSpatialAudioVfx.PlayPlankRepairTick(local.transform.position, completed: true);
                FloodRpcBus.SendUtilityTriggerRequest(FloodUtilityKind.PlankRepair, local.transform.position);
                FloodHudOverlay.ShowToast("Deck Plank Repair complete!", 2.5f);
            }
        }

        private static void CancelLocalPlankRepair(bool applyPenalty)
        {
            if (!GUIManager.IsHeadless() && Player.m_localPlayer != null)
            {
                if (_wasCrouchingForPlankRepair)
                {
                    Player.m_localPlayer.SetCrouch(false);
                }

                RestorePreRepairWeaponIfNeeded(Player.m_localPlayer);
            }
            else
            {
                _plankRepairPrevRightItem = null;
                _plankRepairTempHammer = null;
            }

            _wasCrouchingForPlankRepair = false;
            _isChannelingPlankRepair = false;
            _plankRepairShip = null;
            _plankRepairUseShipLocal = false;
            _plankRepairElapsed = 0f;
            _plankRepairAudioAccum = 0f;
            PlankRepairChannelProgress = 0f;
            if (applyPenalty)
            {
                LocalUtilityCooldownRemaining = Mathf.Max(LocalUtilityCooldownRemaining, PlankRepairInterruptCooldownSec);
            }
        }

        // -----------------------------------------------------------------
        // Helpers
        // -----------------------------------------------------------------

        private static bool IsBuiltInBasin(string basinName)
        {
            if (string.IsNullOrWhiteSpace(basinName))
            {
                return true;
            }

            string trimmed = basinName.Trim();
            if (string.Equals(trimmed, FloodBasinManager.OpenWorldCoastBasinName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            for (int i = 0; i < FloodBasinManager.BuiltInBasinNames.Length; i++)
            {
                if (string.Equals(FloodBasinManager.BuiltInBasinNames[i], trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static Vector3? TryParseAnchorCsv(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return null;
            }

            string[] parts = raw.Split(',');
            if (parts.Length != 3)
            {
                return null;
            }

            if (float.TryParse(parts[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float x) &&
                float.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float y) &&
                float.TryParse(parts[2].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float z) &&
                CoastalHarborMath.IsValidBasinOrigin(x, y, z))
            {
                return new Vector3(x, y, z);
            }

            return null;
        }

        private static Vector3? ResolveSenderWorldPositionServer(long senderPeerId)
        {
            if (senderPeerId == 0L || (ZNet.instance != null && senderPeerId == ZNet.GetUID()))
            {
                if (!GUIManager.IsHeadless() && Player.m_localPlayer != null)
                {
                    return Player.m_localPlayer.transform.position;
                }

                return null;
            }

            if (ZNet.instance != null && ZDOMan.instance != null)
            {
                ZNetPeer peer = ZNet.instance.GetPeer(senderPeerId);
                if (peer != null && !peer.m_characterID.IsNone())
                {
                    ZDO charZdo = ZDOMan.instance.GetZDO(peer.m_characterID);
                    if (charZdo != null && charZdo.IsValid())
                    {
                        return charZdo.GetPosition();
                    }
                }
            }

            return null;
        }

        private static bool TryGetSpecString(IDictionary<string, object> spec, string key, out string value)
        {
            value = string.Empty;
            if (spec == null || !spec.TryGetValue(key, out object raw) || raw == null)
            {
                return false;
            }

            value = raw.ToString();
            return !string.IsNullOrWhiteSpace(value);
        }

        private static bool TryGetSpecInt(IDictionary<string, object> spec, string key, out int value)
        {
            value = 0;
            if (spec == null || !spec.TryGetValue(key, out object raw) || raw == null)
            {
                return false;
            }

            if (raw is int i)
            {
                value = i;
                return true;
            }

            if (raw is long l)
            {
                value = (int)l;
                return true;
            }

            return int.TryParse(raw.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }

        private static string ExecuteProfileSubcommand(string[] args, bool isServer)
        {
            if (args.Length < 2)
            {
                return "Usage: /flood profile <list | load <name> | save <name>>";
            }

            string action = args[1].Trim().ToLowerInvariant();
            if (action == "list")
            {
                List<string> profiles = FloodProfileManager.ListProfiles();
                return "Profiles: " + string.Join(", ", profiles.ToArray());
            }

            if (args.Length < 3)
            {
                return $"Usage: /flood profile {action} <name>";
            }

            string name = args[2].Trim();
            if (!isServer)
            {
                FloodRpcBus.SendHostCommand("profile", action, name);
                return $"Sent profile {action} '{name}' request to server.";
            }

            if (action == "load")
            {
                if (FloodProfileManager.TryLoadProfile(name, out FloodBalanceData loaded, out string fb))
                {
                    FloodBalanceConfig.SaveToDisk(loaded, out _);
                    FloodRpcBus.BroadcastBalanceJson(FloodBalanceConfig.SerializeJson(FloodBalanceConfig.Current));
                }

                return fb;
            }

            if (action == "save")
            {
                FloodProfileManager.SaveProfile(name, FloodBalanceConfig.Current, out string fb);
                return fb;
            }

            return "Usage: /flood profile <list | load <name> | save <name>>";
        }

        private static string BuildStatusString()
        {
            string mutexState = FloodCrossModMutex.IsOwnedByFlood()
                ? "Owned by Flood"
                : (FloodCrossModMutex.IsOtherModActive(out string other) ? $"Blocked by {other}" : "Clear");

            return $"[ValheimFlood v{FloodConstants.PluginVersion}] Phase={CurrentPhase} | Mode={CurrentMode} | Round={CurrentRound}/{MaxRounds} | " +
                   $"Timer={PhaseRemainingSec:F0}s | Arena/Ship={ActiveArenaOrShipLabel} | Ready={LocalReadyCount}/{LocalLivingHumanCount} | Gold={LocalPersonalGold}g | Mutex={mutexState}";
        }

        private static bool TryParseMode(string raw, out FloodGameMode mode)
        {
            mode = _configuredMode;
            if (string.IsNullOrWhiteSpace(raw))
            {
                return false;
            }

            string clean = raw.Trim().ToLowerInvariant();
            switch (clean)
            {
                case "classic":
                case "classicflood":
                case "flood":
                    mode = FloodGameMode.ClassicFlood;
                    return true;
                case "team":
                case "teamflood":
                    mode = FloodGameMode.TeamFlood;
                    return true;
                case "drakkar":
                case "drakkarwars":
                case "ships":
                case "shipwars":
                    mode = FloodGameMode.DrakkarWars;
                    return true;
                case "practice":
                case "practicedockyard":
                case "dockyard":
                    mode = FloodGameMode.PracticeDockyard;
                    return true;
                case "armada":
                case "ragnarok":
                case "ragnarokarmada":
                case "coop":
                case "horde":
                    mode = FloodGameMode.RagnarokArmada;
                    return true;
                default:
                    return false;
            }
        }

        private static FloodShipClass ParseShipClass(string raw, FloodShipClass fallback)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return fallback;
            }

            string clean = raw.Trim().ToLowerInvariant();
            if (clean.Contains("raft"))
            {
                return FloodShipClass.Raft;
            }

            if (clean.Contains("karve"))
            {
                return FloodShipClass.Karve;
            }

            if (clean.Contains("drakkar") || clean.Contains("ashlands") || clean.Contains("oceanarena"))
            {
                return FloodShipClass.Drakkar;
            }

            if (clean.Contains("longship") || clean.Contains("vikingship"))
            {
                return FloodShipClass.Longship;
            }

            return fallback;
        }

        private static string NormalizeBasinPlacementMode(string raw)
        {
            if (string.Equals(raw, "OpenWorldCoast", StringComparison.OrdinalIgnoreCase))
            {
                return "OpenWorldCoast";
            }

            if (string.Equals(raw, "SkyBasinFallback", StringComparison.OrdinalIgnoreCase))
            {
                return "SkyBasinFallback";
            }

            return "CoastalOcean";
        }

        private static void PokeZoneGrid3x3(Vector3 worldPos)
        {
            ZoneSystem zs = ZoneSystem.instance;
            if (zs == null)
            {
                return;
            }

            Vector2s centerZone = ZoneSystem.GetZone(worldPos);
            for (int dx = -1; dx <= 1; dx++)
            {
                for (int dz = -1; dz <= 1; dz++)
                {
                    zs.PokeLocalZone(new Vector2s((short)(centerZone.x + dx), (short)(centerZone.y + dz)));
                }
            }
        }

        private static int GetLocalTeamOrDefault()
        {
            if (CurrentMode == FloodGameMode.RagnarokArmada)
            {
                return 1;
            }

            return LocalTeamId > 0 ? LocalTeamId : 1;
        }

        private static void CancelArrivalHold()
        {
            if (_arrivalHoldCoroutine != null && Plugin.Instance != null)
            {
                Plugin.Instance.StopCoroutine(_arrivalHoldCoroutine);
            }

            _arrivalHoldCoroutine = null;

            if (_arrivalHoldPlayer != null &&
                _arrivalHoldPlayer.m_body != null &&
                !_arrivalHoldPlayer.m_body.isKinematic)
            {
                _arrivalHoldPlayer.m_body.linearVelocity = Vector3.zero;
            }

            _arrivalHoldPlayer = null;
        }

        private static void TeleportLocalPlayer(Player player, Vector3 targetPos)
        {
            if (player == null)
            {
                return;
            }

            CancelArrivalHold();

            player.InvalidateCachedLiquidDepth();
            if (player.IsAttached())
            {
                player.AttachStop();
            }

            player.StopDoodadControl();
            player.m_teleporting = false;
            player.m_teleportTimer = 0f;
            player.m_teleportCooldown = 10f;
            player.m_maxAirAltitude = targetPos.y;

            player.transform.position = targetPos;
            if (player.m_body != null)
            {
                player.m_body.position = targetPos;
                if (!player.m_body.isKinematic)
                {
                    player.m_body.linearVelocity = Vector3.zero;
                    player.m_body.angularVelocity = Vector3.zero;
                }
            }

            Physics.SyncTransforms();

            ZDO playerZdo = player.m_nview != null ? player.m_nview.GetZDO() : null;
            if (playerZdo != null)
            {
                playerZdo.SetPosition(targetPos);
            }

            if (player == Player.m_localPlayer && ZNet.instance != null)
            {
                ZNet.instance.SetReferencePosition(targetPos);
            }

            PokeZoneGrid3x3(targetPos);

            if (player == Player.m_localPlayer &&
                Plugin.Instance != null &&
                !(Game.instance != null && Game.instance.m_shuttingDown))
            {
                _arrivalHoldCoroutine = Plugin.Instance.StartCoroutine(
                    HoldPlayerUntilArrivalReadyCoroutine(player, targetPos));
            }
        }

        private static IEnumerator HoldPlayerUntilArrivalReadyCoroutine(Player player, Vector3 targetPos)
        {
            // Exclude IgnoreRaycast (2), Water (4), character (9), and character_trigger (26)
            const int floorAndShipMask = ~((1 << 2) | (1 << 4) | (1 << 9) | (1 << 26));
            float elapsed = 0f;
            Vector3 holdPos = targetPos;

            _arrivalHoldPlayer = player;

            try
            {
                while (elapsed < ArrivalHoldMaxSeconds)
                {
                    if (player == null ||
                        player != Player.m_localPlayer ||
                        !IsMatchActive ||
                        (Game.instance != null && Game.instance.m_shuttingDown))
                    {
                        yield break;
                    }

                    if (IsOceanShipMode(CurrentMode))
                    {
                        Vector3 liveDeckSpawn = DrakkarShipEngine.GetTeamDeckSpawn(GetLocalTeamOrDefault());
                        if (liveDeckSpawn.sqrMagnitude > 0.01f)
                        {
                            holdPos = liveDeckSpawn;
                        }
                    }

                    PokeZoneGrid3x3(holdPos);

                    player.transform.position = holdPos;
                    if (player.m_body != null)
                    {
                        player.m_body.position = holdPos;
                        if (!player.m_body.isKinematic)
                        {
                            player.m_body.linearVelocity = Vector3.zero;
                        }
                    }

                    Physics.SyncTransforms();
                    player.m_maxAirAltitude = holdPos.y;
                    player.InvalidateCachedLiquidDepth();

                    ZDO playerZdo = player.m_nview != null ? player.m_nview.GetZDO() : null;
                    if (playerZdo != null)
                    {
                        playerZdo.SetPosition(holdPos);
                    }

                    if (ZNet.instance != null)
                    {
                        ZNet.instance.SetReferencePosition(holdPos);
                    }

                    bool areaReady = ZNetScene.instance == null || ZNetScene.instance.IsAreaReady(holdPos);
                    bool hasFloorOrShipCollider = Physics.Raycast(
                        holdPos + Vector3.up * 0.75f,
                        Vector3.down,
                        4.5f,
                        floorAndShipMask,
                        QueryTriggerInteraction.Ignore);
                    bool zoneLoaded = ZoneSystem.instance != null &&
                                      ZoneSystem.instance.IsZoneLoaded(ZoneSystem.GetZone(holdPos));

                    bool shipMode = IsOceanShipMode(CurrentMode);
                    bool readyToRelease = shipMode
                        ? (areaReady && hasFloorOrShipCollider && elapsed >= 0.75f && holdPos.y >= 30.5f)
                        : (areaReady && (hasFloorOrShipCollider || (elapsed >= ArrivalHoldZoneFallbackDelaySec && zoneLoaded)));
                    if (readyToRelease)
                    {
                        yield break;
                    }

                    elapsed += Time.unscaledDeltaTime;
                    yield return null;
                }
            }
            finally
            {
                if (player != null)
                {
                    if (player.m_body != null && !player.m_body.isKinematic)
                    {
                        player.m_body.linearVelocity = Vector3.zero;
                    }

                    player.m_maxAirAltitude = holdPos.y;
                    player.InvalidateCachedLiquidDepth();
                }

                _arrivalHoldPlayer = null;
                _arrivalHoldCoroutine = null;
            }
        }

        private static void AnnouncePhaseBanner(FloodPhase phase, FloodGameMode mode, int round, int maxRounds)
        {
            string shopKey = FloodConfig.ShopKeyLabel;
            string utilKey = FloodConfig.UtilityKeyLabel;

            switch (phase)
            {
                case FloodPhase.Build:
                    ShowLocalCenterMessage($"ROUND {round}/{maxRounds} — BUILD YOUR RAFT! ([{shopKey}] Haldor Shop)");
                    break;
                case FloodPhase.FloodRise:
                    ShowLocalCenterMessage("THE FLOOD IS RISING! Board your raft!");
                    break;
                case FloodPhase.Fight:
                    ShowLocalCenterMessage(mode == FloodGameMode.RagnarokArmada
                        ? "RAGNAROK ARMADA! Defend the Flagship against 5 mythic waves!"
                        : (mode == FloodGameMode.DrakkarWars
                            ? $"ROUND {round}/{maxRounds} — DRAKKAR WARFARE! Sink the enemy ship!"
                            : "FIGHT! Destroy enemy rafts — stay out of the icy water!"));
                    break;
                case FloodPhase.Lobby:
                    if (mode == FloodGameMode.RagnarokArmada)
                    {
                        ShowLocalCenterMessage($"RAGNAROK ARMADA — PREPARE THE FLAGSHIP! ([{shopKey}] Shop, [{utilKey}] Repair)");
                    }
                    else if (mode == FloodGameMode.DrakkarWars)
                    {
                        ShowLocalCenterMessage($"ROUND {round}/{maxRounds} — MAN THE CATAPULTS & SAILS!");
                    }
                    break;
            }
        }

        private static void ShowLocalCenterMessage(string text)
        {
            if (GUIManager.IsHeadless() || string.IsNullOrEmpty(text))
            {
                return;
            }

            Player local = Player.m_localPlayer;
            if (local != null)
            {
                local.Message(MessageHud.MessageType.Center, text, 0, null, false);
            }

            FloodHudOverlay.ShowToast(text, 3.5f);
        }

        private static bool IsUiCapturingTextInput()
        {
            return FloodHudOverlay.IsExternalUiCapturingInput();
        }

        private static string JoinHashSetCsv(HashSet<string> items)
        {
            if (items == null || items.Count == 0)
            {
                return string.Empty;
            }

            var sb = new StringBuilder(128);
            bool first = true;
            foreach (string item in items)
            {
                if (!first)
                {
                    sb.Append(',');
                }

                sb.Append(item);
                first = false;
            }

            return sb.ToString();
        }

        /// <summary>
        /// Suppresses vanilla Valheim "New item / New material / New recipe" unlock banners
        /// during active ValheimFlood rounds so combat &amp; shipwright HUD stays clutter-free.
        /// </summary>
        [HarmonyPatch]
        private static class UnlockPopupSuppressionPatch
        {
            [HarmonyPatch(typeof(MessageHud), nameof(MessageHud.QueueUnlockMsg), new[] { typeof(Sprite), typeof(string), typeof(string) })]
            [HarmonyPrefix]
            private static bool MessageHud_QueueUnlockMsg_Prefix()
            {
                return !IsMatchActive;
            }
        }
    }
}
