#nullable disable
using System;
using System.Collections.Generic;
using System.Text;
using Jotunn.Managers;
using UnityEngine;
using ValheimFlood.Arena;
using ValheimFlood.Combat;
using ValheimFlood.Config;
using ValheimFlood.Core;
using ValheimFlood.UI;

namespace ValheimFlood.Match
{
    /// <summary>
    /// Authoritative match lifecycle state machine for ValheimFlood v1.0.0 across all 4 game modes
    /// (ClassicFlood, TeamFlood, DrakkarWars, PracticeDockyard). Coordinates Build -> FloodRise ->
    /// Fight -> RoundEnd -> MatchOver transitions, cross-mod mutex acquisition/release, 4 Hz water
    /// hazard ticks, 10s survival Gold ticks, 2 Hz water sync, AI bot ticks, [P] utility handling,
    /// and /flood + console commands.
    /// </summary>
    public static class FloodStateMachine
    {
        private const float WaterHazardTickIntervalSec = 0.25f;
        private const float WaterSyncIntervalSec = 0.50f;
        private const float ScoreboardSyncIntervalSec = 1.00f;
        private const float DisconnectPruneIntervalSec = 1.00f;
        private const float PlankRepairInterruptMoveMeters = 2.0f;
        private const float PlankRepairInterruptCooldownSec = 3.0f;
        private const float SuddenTideOvertimeLimitSec = 60.0f;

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

        // -----------------------------------------------------------------
        // Server-Authoritative Runtime State
        // -----------------------------------------------------------------

        private static readonly RaftStructuralGraph Graph = new RaftStructuralGraph();
        private static readonly FloodEconomyEngine Economy = new FloodEconomyEngine();
        private static readonly Dictionary<string, int> PeerTeams = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> ReadyPeers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private static bool _initialized;
        private static FloodGameMode _configuredMode = FloodGameMode.ClassicFlood;
        private static string _configuredBasin = "MeadhallBasin";
        private static FloodShipClass _configuredShipClass = FloodShipClass.Drakkar;
        private static int _configuredBotCount = 2;
        private static Vector3 _activeOceanCenter;
        private static bool _suddenTideOvertime;
        private static float _suddenTideElapsed;
        private static float _waterHazardAccum;
        private static float _waterSyncAccum;
        private static float _survivalGoldAccum;
        private static float _scoreboardSyncAccum;
        private static float _disconnectPruneAccum;
        private static float _serverClock;

        // Local client [P] Deck Plank Repair channeling state
        private static bool _isChannelingPlankRepair;
        private static float _plankRepairElapsed;
        private static Vector3 _plankRepairStartPos;
        private static float _plankRepairStartHp;
        private static FloodPhase _lastObservedClientPhase = FloodPhase.Idle;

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

            FloodRpcBus.RegisterRpcs();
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

                if (mode == FloodGameMode.DrakkarWars)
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

                // Clear any residual round state before starting fresh.
                CleanupRoundEntitiesServer();
                Graph.Clear();
                Economy.InitializeMatch(mode, balance);
                PeerTeams.Clear();
                ReadyPeers.Clear();

                CurrentMode = mode;
                CurrentRound = 1;
                MaxRounds = Mathf.Clamp(
                    FloodConfig.DefaultRoundCount != null ? FloodConfig.DefaultRoundCount.Value : balance.RoundsPerMatch,
                    1,
                    25);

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

                if (!BeginRoundServer(balance, out string roundErr))
                {
                    StopMatchServer(roundErr);
                    feedback = roundErr;
                    return false;
                }

                BroadcastAllEconomiesServer();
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
            Graph.Clear();
            PeerTeams.Clear();
            ReadyPeers.Clear();

            FloodBuildAndShopService.Reset();
            FloodDamageFirewall.Reset();
            DynamicWaterController.ResetToDry();
            OceanLocatorService.RestoreVanillaWind();
            FloodBasinManager.SetSkyBasinActiveClient(false);

            CurrentPhase = FloodPhase.Idle;
            CurrentRound = 0;
            PhaseRemainingSec = 0f;
            _suddenTideOvertime = false;
            _suddenTideElapsed = 0f;
            CancelLocalPlankRepair(applyPenalty: false);
            LocalUtilityCooldownRemaining = 0f;
            LocalBuoyancy = null;
            IsLocalSubmerged = false;

            if (!GUIManager.IsHeadless() && Player.m_localPlayer != null && CharacterSnapshotService.HasActiveSnapshot)
            {
                CharacterSnapshotService.RestoreLocalSnapshot(Player.m_localPlayer, saveAfterRestore: false);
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
        }

        public static void TickServer(float dt)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer() || !IsMatchActive || dt <= 0f)
            {
                return;
            }

            _serverClock += dt;
            FloodBalanceData balance = FloodBalanceConfig.Current ?? new FloodBalanceData();

            // Periodic disconnect pruning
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
            if (CurrentMode == FloodGameMode.DrakkarWars)
            {
                DrakkarShipEngine.TickServer(dt, balance);
            }
            else
            {
                DynamicWaterController.TickServer(dt, _suddenTideOvertime);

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

            // AI Bots tick (PracticeDockyard & solo Drakkar practice)
            Vector3 playerTarget = ResolvePrimaryPlayerTargetPos();
            FloodBotController.TickServer(dt, CurrentPhase, CurrentMode, playerTarget, balance);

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
                            if (!BeginRoundServer(balance, out string err))
                            {
                                StopMatchServer(err);
                            }
                            else
                            {
                                BroadcastAllEconomiesServer();
                            }
                        }
                        else
                        {
                            CurrentPhase = FloodPhase.MatchOver;
                            PhaseRemainingSec = 8.0f;
                            BroadcastCurrentMatchStateServer();
                            ShowLocalCenterMessage("MATCH OVER! Final Payouts Recorded.");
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
        // Client Tick (Input Hotkeys, Utility [P], Water Vignette)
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

            if (GUIManager.IsHeadless())
            {
                return;
            }

            Player local = Player.m_localPlayer;
            if (local == null)
            {
                IsLocalSubmerged = false;
                CancelLocalPlankRepair(applyPenalty: false);
                return;
            }

            // Track local water submersion for HUD vignette
            IsLocalSubmerged = IsMatchActive &&
                               CurrentMode != FloodGameMode.DrakkarWars &&
                               DynamicWaterController.IsPointSubmerged(local.transform.position);

            // Process active [P] Deck Plank Repair channel
            if (_isChannelingPlankRepair)
            {
                TickLocalPlankRepairChannel(local, dt);
            }

            // Hotkey polling (blocked while typing in chat/console/menus)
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

            if (IsUiCapturingTextInput())
            {
                return;
            }

            KeyCode menuKey = FloodConfig.MenuKey != null ? FloodConfig.MenuKey.Value : KeyCode.F7;
            if (Input.GetKeyDown(menuKey))
            {
                FloodHostMenuModal.Toggle();
            }

            KeyCode shopKey = FloodConfig.ShopKey != null ? FloodConfig.ShopKey.Value : KeyCode.N;
            if (Input.GetKeyDown(shopKey))
            {
                FloodShopModal.Toggle();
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
                return "Usage: /flood <start|stop|practice|mode|basin|ship|bots|ready|skip|shop|profile|status|menu>";
            }

            string sub = args[0].Trim().ToLowerInvariant();
            bool isServer = ZNet.instance != null && ZNet.instance.IsServer();

            switch (sub)
            {
                case "menu":
                    if (!GUIManager.IsHeadless())
                    {
                        FloodHostMenuModal.Toggle();
                        return "Toggled ValheimFlood Host Menu [F7].";
                    }
                    return "Host Menu is unavailable on headless servers.";

                case "shop":
                    if (!GUIManager.IsHeadless())
                    {
                        FloodShopModal.Toggle();
                        return "Toggled Haldor Shop [N].";
                    }
                    return "Haldor Shop is unavailable on headless servers.";

                case "status":
                    return BuildStatusString();

                case "start":
                {
                    if (ZNet.instance == null)
                    {
                        return "Load into a world before starting ValheimFlood.";
                    }

                    FloodGameMode mode = _configuredMode;
                    string arenaOrShip = mode == FloodGameMode.DrakkarWars
                        ? _configuredShipClass.ToString()
                        : _configuredBasin;

                    if (args.Length >= 2)
                    {
                        if (TryParseMode(args[1], out FloodGameMode parsedMode))
                        {
                            mode = parsedMode;
                            arenaOrShip = args.Length >= 3
                                ? args[2]
                                : (mode == FloodGameMode.DrakkarWars ? _configuredShipClass.ToString() : _configuredBasin);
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
                        return $"Current mode: {_configuredMode}. Options: classic | team | drakkar | practice";
                    }

                    if (!TryParseMode(args[1], out FloodGameMode nextMode))
                    {
                        return $"Unknown mode '{args[1]}'. Options: classic | team | drakkar | practice";
                    }

                    if (!isServer)
                    {
                        FloodRpcBus.SendHostCommand("mode", nextMode.ToString());
                        return $"Requested mode change to {nextMode}.";
                    }

                    _configuredMode = nextMode;
                    return $"ValheimFlood mode set to {_configuredMode}.";
                }

                case "basin":
                {
                    if (args.Length < 2)
                    {
                        return $"Current basin: {_configuredBasin}. Options: MeadhallBasin | DvergrAtoll | AshlandsCaldera";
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
                        return $"Current ship class: {_configuredShipClass}. Options: drakkar | karve";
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
                case "skip":
                {
                    if (!isServer)
                    {
                        FloodRpcBus.SendHostCommand(sub);
                        return sub == "skip" ? "Requested build phase skip." : "Marked ready to flood!";
                    }

                    SkipBuildPhaseServer();
                    return "Skipped Build/Prep phase — releasing the tide!";
                }

                case "profile":
                    return ExecuteProfileSubcommand(args, isServer);

                default:
                    return $"Unknown subcommand '{sub}'. Usage: /flood <start|stop|practice|mode|basin|ship|bots|ready|skip|shop|profile|status|menu>";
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

            if (senderPeerId != 0L && !FloodRpcBus.IsPeerHostOrAdmin(senderPeerId))
            {
                return;
            }

            string normalizedCmd = (cmd ?? string.Empty).Trim().ToLowerInvariant();
            string feedback = string.Empty;

            switch (normalizedCmd)
            {
                case "start":
                {
                    FloodGameMode mode = TryParseMode(arg1, out FloodGameMode m) ? m : _configuredMode;
                    string arenaOrShip = !string.IsNullOrWhiteSpace(arg2)
                        ? arg2
                        : (mode == FloodGameMode.DrakkarWars ? _configuredShipClass.ToString() : _configuredBasin);
                    StartMatchServer(mode, arenaOrShip, _configuredBotCount, out feedback);
                    break;
                }

                case "practice":
                {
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

                case "basin":
                    _configuredBasin = FloodBasinManager.ResolveBasinName(arg1);
                    feedback = $"Basin set to {_configuredBasin}.";
                    break;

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
                        FloodBalanceConfig.TryDeserializeJson(arg1, out FloodBalanceData updated, out string err))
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
                }

                return;
            }

            BroadcastSingleEconomyServer(peerId);

            // Immediately grant the item to the listen-host if local, or sync unlocked set so clients receive it.
            if (!GUIManager.IsHeadless() &&
                Player.m_localPlayer != null &&
                FloodPeerIdHelper.AreSamePeer(peerId, FloodRpcBus.ResolveLocalPeerId()))
            {
                FloodBuildAndShopService.GrantSingleShopItem(Player.m_localPlayer, spec);
                FloodShopModal.SetFeedback($"Purchased {spec.DisplayName}!", true);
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
                if (CurrentMode == FloodGameMode.DrakkarWars)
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
                if (CurrentMode != FloodGameMode.DrakkarWars)
                {
                    return;
                }

                float cd = Mathf.Max(2f, balance.PlankRepairCooldownSec);
                if (_serverClock - playerState.LastUtilityUseTime < cd)
                {
                    return;
                }

                if (DrakkarShipEngine.TryCompletePlankRepairServer(playerState.TeamId, balance))
                {
                    playerState.LastUtilityUseTime = _serverClock;
                    ShowLocalCenterMessage($"Team {playerState.TeamId} repaired hull planks (+12% Hull, +20% Rudder)!");
                }
            }
        }

        public static void OnShutdown()
        {
            CancelLocalPlankRepair(applyPenalty: false);
            FloodBotController.ClearBotsServer();
            FloodBotController.DisposeMaterials();
            DrakkarShipEngine.CleanupFleetServer();
            FloodBuildAndShopService.Reset();
            FloodDamageFirewall.Reset();
            Graph.Clear();
            PeerTeams.Clear();
            ReadyPeers.Clear();
            CachedScoreboard.Clear();
            LocalUnlockedItems.Clear();

            CurrentPhase = FloodPhase.Idle;
            CurrentRound = 0;
            PhaseRemainingSec = 0f;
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
        // Client RPC Application Methods (Exact Public Contract)
        // -----------------------------------------------------------------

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
            FloodDamageFirewall.IsMatchActive = active;
            FloodDamageFirewall.ActiveMode = mode;
            FloodBuildAndShopService.IsFloodBuildActive = active && phase == FloodPhase.Build && mode != FloodGameMode.DrakkarWars;
            FloodBasinManager.SetSkyBasinActiveClient(active && mode != FloodGameMode.DrakkarWars, ActiveArenaOrShipLabel);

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

            if (!active)
            {
                CancelLocalPlankRepair(applyPenalty: false);
                IsLocalSubmerged = false;
                LocalBuoyancy = null;
                if (local != null && CharacterSnapshotService.HasActiveSnapshot)
                {
                    CharacterSnapshotService.RestoreLocalSnapshot(local, saveAfterRestore: false);
                }
                return;
            }

            if (previousPhase != phase && local != null)
            {
                if (isRemoteClient)
                {
                    int teamSlot = LocalTeamId > 0 ? LocalTeamId : 1;
                    if (phase == FloodPhase.Build && mode != FloodGameMode.DrakkarWars)
                    {
                        TeleportLocalPlayer(local, FloodBasinManager.GetBuildBayCenter(teamSlot) + Vector3.up * 0.6f);
                        FloodBuildAndShopService.GrantBuildStarterKit(local);
                    }
                    else if (phase == FloodPhase.FloodRise || (phase == FloodPhase.Lobby && mode == FloodGameMode.DrakkarWars))
                    {
                        if (mode == FloodGameMode.DrakkarWars)
                        {
                            TeleportLocalPlayer(local, DrakkarShipEngine.GetTeamDeckSpawn(teamSlot));
                        }

                        FloodBuildAndShopService.GrantFightStarterKit(local, mode, LocalUnlockedItems);
                    }
                }

                AnnouncePhaseBanner(phase, mode, roundNum, MaxRounds);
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

            LocalTeamId = teamId;
            FloodBuildAndShopService.LocalTeamId = teamId;
            LocalPersonalGold = personalGold;
            LocalTeamGold = teamGold;
            LocalBasaltCharges = Math.Max(0, basaltCharges);

            var previousUnlocked = new HashSet<string>(LocalUnlockedItems, StringComparer.OrdinalIgnoreCase);
            LocalUnlockedItems.Clear();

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
                            FloodBuildAndShopService.GrantSingleShopItem(Player.m_localPlayer, spec);
                            FloodShopModal.SetFeedback($"Purchased {spec.DisplayName}!", true);
                        }
                    }
                }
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

            if (ZNetScene.instance != null && sunkPositions != null)
            {
                GameObject splashPrefab = ZNetScene.instance.GetPrefab("vfx_water_splash")
                    ?? ZNetScene.instance.GetPrefab("vfx_wood_break");

                if (splashPrefab != null)
                {
                    int limit = Math.Min(sunkPositions.Count, 12);
                    for (int i = 0; i < limit; i++)
                    {
                        SpawnZeroZdoEffect(splashPrefab, sunkPositions[i], 3.0f);
                    }
                }
            }

            string reasonLabel = reason == RaftSinkReason.NoHullFoundation
                ? "lost all hull foundations"
                : (reason == RaftSinkReason.NegativeBuoyancy ? "overloaded buoyancy" : "broke apart");

            int count = sunkPositions != null ? sunkPositions.Count : 0;
            if (count > 0)
            {
                string teamLabel = teamId >= 100 ? $"AI Rival #{teamId - 99}" : $"Team {teamId}";
                FloodHudOverlay.ShowToast($"{teamLabel}'s raft {reasonLabel} ({count} piece(s) sunk)!", 3.5f);
            }
        }

        public static void ApplyPowderKegBoomVisuals(int victimTeamId, string saboteurName, Vector3 worldPos)
        {
            if (GUIManager.IsHeadless())
            {
                return;
            }

            if (ZNetScene.instance != null)
            {
                GameObject boomPrefab = ZNetScene.instance.GetPrefab("vfx_siege_explosion")
                    ?? ZNetScene.instance.GetPrefab("vfx_firework_explosion")
                    ?? ZNetScene.instance.GetPrefab("vfx_HitSparks");

                if (boomPrefab != null)
                {
                    SpawnZeroZdoEffect(boomPrefab, worldPos, 4.0f);
                }
            }

            string victimFleet = victimTeamId == 1 ? "Red Ravens" : "Blue Wolves";
            ShowLocalCenterMessage($"POWDER KEG DETONATED! {saboteurName} crippled {victimFleet} (-40% Hull HP)!");
        }

        // -----------------------------------------------------------------
        // Internal Round Transitions & Callbacks
        // -----------------------------------------------------------------

        private static bool BeginRoundServer(FloodBalanceData balance, out string error)
        {
            error = string.Empty;
            _suddenTideOvertime = false;
            _suddenTideElapsed = 0f;
            _waterHazardAccum = 0f;
            _waterSyncAccum = 0f;
            _survivalGoldAccum = 0f;
            _scoreboardSyncAccum = 0f;
            ReadyPeers.Clear();

            Player localPlayer = !GUIManager.IsHeadless() ? Player.m_localPlayer : null;
            string localPeerId = FloodRpcBus.ResolveLocalPeerId();
            int localTeam = ResolveTeamForPeer(localPeerId);
            if (localTeam <= 0)
            {
                localTeam = 1;
            }

            LocalTeamId = localTeam;
            FloodBuildAndShopService.LocalTeamId = localTeam;

            if (CurrentMode == FloodGameMode.DrakkarWars)
            {
                if (!OceanLocatorService.TryLocateDeepOceanArena(out _activeOceanCenter))
                {
                    error = "Could not locate a 220m deep-ocean pocket in the NW quadrant.";
                    return false;
                }

                OceanLocatorService.ApplyDeterministicWind(90f, 0.65f);
                DrakkarShipEngine.SpawnFleetServer(_activeOceanCenter, _configuredShipClass, balance);

                if (_configuredBotCount > 0 && (ZNet.instance == null || ZNet.instance.GetPeers().Count == 0))
                {
                    FloodBotController.SpawnDrakkarPracticeBotServer(
                        DrakkarShipEngine.GetTeamDeckSpawn(2),
                        2,
                        balance);
                }

                FloodBuildAndShopService.IsFloodBuildActive = false;
                CurrentPhase = FloodPhase.Lobby;
                PhaseRemainingSec = Mathf.Max(5f, balance.DrakkarPrepDurationSec);

                if (localPlayer != null)
                {
                    TeleportLocalPlayer(localPlayer, DrakkarShipEngine.GetTeamDeckSpawn(localTeam));
                    FloodBuildAndShopService.GrantFightStarterKit(localPlayer, CurrentMode, GetUnlockedSetForPeer(localPeerId));
                }

                BroadcastCurrentMatchStateServer();
                return true;
            }

            // Sky Basin Flood modes (ClassicFlood, TeamFlood, PracticeDockyard)
            if (!FloodBasinManager.SpawnBasinServer(_configuredBasin))
            {
                error = $"Failed to spawn Sky Basin '{_configuredBasin}'.";
                return false;
            }

            DynamicWaterController.ResetToDry();
            FloodRpcBus.BroadcastWaterState(FloodBasinManager.DryWaterWorldY, FloodBasinManager.DryWaterWorldY, 0f, false);

            FloodBuildAndShopService.IsFloodBuildActive = true;
            CurrentPhase = FloodPhase.Build;
            PhaseRemainingSec = CurrentMode == FloodGameMode.TeamFlood
                ? balance.TeamBuildDurationSec
                : balance.BuildDurationSec;

            if (CurrentMode == FloodGameMode.PracticeDockyard)
            {
                int bots = Mathf.Clamp(_configuredBotCount > 0 ? _configuredBotCount : 2, 1, 3);
                FloodBotController.SpawnAiRivalRaftsServer(bots, Graph, balance);
            }

            if (localPlayer != null)
            {
                TeleportLocalPlayer(localPlayer, FloodBasinManager.GetBuildBayCenter(localTeam) + Vector3.up * 0.6f);
                FloodBuildAndShopService.GrantBuildStarterKit(localPlayer);
            }

            FloodRpcBus.BroadcastBuoyancy(Graph.GetTeamSummary(localTeam));
            BroadcastCurrentMatchStateServer();
            return true;
        }

        private static void TransitionToFloodRiseServer(FloodBalanceData balance)
        {
            FloodBuildAndShopService.IsFloodBuildActive = false;
            CurrentPhase = FloodPhase.FloodRise;
            PhaseRemainingSec = Mathf.Max(2f, balance.FloodRiseDurationSec);

            DynamicWaterController.BeginFloodRise(FloodBasinManager.FloodTargetWorldY, PhaseRemainingSec);
            FloodRpcBus.BroadcastWaterState(
                DynamicWaterController.CurrentWaterY,
                DynamicWaterController.TargetWaterY,
                DynamicWaterController.CurrentRiseRate,
                true);

            Player localPlayer = !GUIManager.IsHeadless() ? Player.m_localPlayer : null;
            if (localPlayer != null)
            {
                string localPeerId = FloodRpcBus.ResolveLocalPeerId();
                FloodBuildAndShopService.GrantFightStarterKit(localPlayer, CurrentMode, GetUnlockedSetForPeer(localPeerId));
            }

            BroadcastCurrentMatchStateServer();
        }

        private static void TransitionToFloodFightServer(FloodBalanceData balance)
        {
            FloodBasinManager.DropDockScaffoldsServer();

            // Evaluate every team's structural buoyancy immediately when scaffolds drop.
            List<RaftSinkBatch> sinkBatches = Graph.EvaluateAllTeams();
            for (int i = 0; i < sinkBatches.Count; i++)
            {
                ProcessSinkBatchServer(sinkBatches[i]);
            }

            BroadcastAllTeamBuoyanciesServer();

            CurrentPhase = FloodPhase.Fight;
            PhaseRemainingSec = Mathf.Max(20f, balance.FightDurationSec);
            _suddenTideOvertime = false;
            _suddenTideElapsed = 0f;
            BroadcastCurrentMatchStateServer();
        }

        private static void TransitionToDrakkarFightServer(FloodBalanceData balance)
        {
            CurrentPhase = FloodPhase.Fight;
            PhaseRemainingSec = Mathf.Max(30f, balance.DrakkarFightDurationSec);
            BroadcastCurrentMatchStateServer();
        }

        private static void TickFightPhaseServer(float dt, FloodBalanceData balance)
        {
            // 10s Survival Gold tick
            _survivalGoldAccum += dt;
            float survivalInterval = Mathf.Max(1f, balance.SurvivalGoldIntervalSec);
            if (_survivalGoldAccum >= survivalInterval)
            {
                _survivalGoldAccum -= survivalInterval;
                foreach (PlayerMatchState p in Economy.Players.Values)
                {
                    if (p.IsAlive && !p.IsBot)
                    {
                        if (Economy.AwardSurvivalTick(p.PeerId) > 0)
                        {
                            BroadcastSingleEconomyServer(p.PeerId);
                        }
                    }
                }
            }

            if (CurrentMode == FloodGameMode.DrakkarWars)
            {
                CheckDrakkarWinConditionServer(balance);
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
                    }
                    else if (DynamicWaterController.IsPointSubmerged(local.transform.position))
                    {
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
                    var hit = new HitData();
                    hit.m_damage.m_frost = tickDamage;
                    hit.m_point = pos + Vector3.up * 0.5f;
                    hit.m_dir = Vector3.up;
                    hit.m_hitType = HitData.HitType.Drowning;

                    ZRoutedRpc.instance?.InvokeRoutedRPC(peer.m_uid, peer.m_characterID, "RPC_Damage", hit);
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
                if (!p.IsBot && p.IsAlive)
                {
                    aliveHumans++;
                    aliveTeams.Add(p.TeamId);
                    lastAlivePeerId = p.PeerId;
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
                    ShowLocalCenterMessage("SUDDEN TIDE OVERTIME! Water rising rapidly!");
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

        private static void EndRoundServer(int winningTeamId, string winningPeerId, string banner, FloodBalanceData balance)
        {
            Economy.AwardRoundEndPayouts(winningTeamId, winningPeerId);
            CurrentPhase = FloodPhase.RoundEnd;
            PhaseRemainingSec = Mathf.Max(3f, balance.RoundEndDurationSec);
            _suddenTideOvertime = false;

            BroadcastAllEconomiesServer();
            BroadcastScoreboardNowServer();
            BroadcastCurrentMatchStateServer();
            ShowLocalCenterMessage(banner);
        }

        private static void HandleRaftPieceDamagedServer(string attackerPeerId, int pieceId, float damage)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer() || !IsMatchActive || pieceId <= 0 || damage <= 0f)
            {
                return;
            }

            int goldEarned = Economy.AwardDamageGold(attackerPeerId, damage);
            if (goldEarned > 0)
            {
                BroadcastSingleEconomyServer(attackerPeerId);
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
                    FloodRpcBus.BroadcastBuoyancy(Graph.GetTeamSummary(affectedTeam));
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
            if (Economy.Players.TryGetValue(normalized, out PlayerMatchState p) && !string.IsNullOrEmpty(p.DisplayName))
            {
                displayName = p.DisplayName;
            }

            FloodRpcBus.BroadcastPowderKegBoom(victimTeamId, displayName, worldPos);
        }

        private static void HandleShipSunkServer(int victimTeamId, string killerPeerId)
        {
            if (CurrentPhase != FloodPhase.Fight)
            {
                return;
            }

            FloodBalanceData balance = FloodBalanceConfig.Current ?? new FloodBalanceData();
            int winnerTeam = victimTeamId == 1 ? 2 : 1;
            string winnerName = winnerTeam == 1 ? "Red Ravens" : "Blue Wolves";
            EndRoundServer(winnerTeam, string.Empty, $"{winnerName} sank the enemy warship!", balance);
        }

        private static bool HandleBuildBayCheck(int teamId, Vector3 pos)
        {
            int resolvedTeam = teamId > 0 ? teamId : (LocalTeamId > 0 ? LocalTeamId : 1);
            return FloodBasinManager.IsInsideBuildBay(resolvedTeam, pos);
        }

        private static bool HandleTryChargePieceBuild(string peerId, int teamId, int costGold)
        {
            if (ZNet.instance != null && ZNet.instance.IsServer())
            {
                int resolvedTeam = teamId > 0 ? teamId : ResolveTeamForPeer(peerId);
                if (resolvedTeam <= 0)
                {
                    resolvedTeam = 1;
                }

                FloodBalanceData balance = FloodBalanceConfig.Current ?? new FloodBalanceData();
                if (Graph.GetTeamPieceCount(resolvedTeam) >= balance.MaxPiecesPerTeam)
                {
                    return false;
                }

                if (!Economy.TrySpendForBuildPiece(peerId, resolvedTeam, costGold, out _))
                {
                    return false;
                }

                BroadcastSingleEconomyServer(peerId);
                return true;
            }

            // Client-side optimistic affordability preview
            int spendable = CurrentMode == FloodGameMode.TeamFlood
                ? LocalPersonalGold + LocalTeamGold
                : LocalPersonalGold;
            return spendable >= costGold;
        }

        private static void HandlePieceDismantledRefund(string peerId, int teamId, int costGold)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer())
            {
                return;
            }

            Economy.RefundBuildPiece(peerId, teamId > 0 ? teamId : 1, costGold);
            BroadcastSingleEconomyServer(peerId);
        }

        private static int HandleRaftPieceRegistered(int teamId, string prefabName, Vector3 pos)
        {
            int resolvedTeam = teamId > 0 ? teamId : (LocalTeamId > 0 ? LocalTeamId : 1);
            FloodCatalog.TryGetRaftPiece(prefabName, out RaftPieceSpec spec);
            int id = Graph.AddPiece(resolvedTeam, prefabName, pos.x, pos.y, pos.z, spec);

            if (ZNet.instance != null && ZNet.instance.IsServer())
            {
                FloodRpcBus.BroadcastBuoyancy(Graph.GetTeamSummary(resolvedTeam));
            }
            else
            {
                LocalBuoyancy = Graph.GetTeamSummary(resolvedTeam);
            }

            return id;
        }

        private static void HandleRaftPieceDismantled(int pieceId)
        {
            int teamId = Graph.TryGetNode(pieceId, out RaftNode n) ? n.TeamId : LocalTeamId;
            Graph.RemovePiece(pieceId);

            if (teamId > 0)
            {
                if (ZNet.instance != null && ZNet.instance.IsServer())
                {
                    FloodRpcBus.BroadcastBuoyancy(Graph.GetTeamSummary(teamId));
                }
                else
                {
                    LocalBuoyancy = Graph.GetTeamSummary(teamId);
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
            for (int i = 0; i < batch.SunkNodes.Count; i++)
            {
                RaftNode node = batch.SunkNodes[i];
                positions.Add(new Vector3(node.PosX, node.PosY, node.PosZ));
                DestroyRaftPieceZdoByPieceId(node.PieceId);
            }

            FloodRpcBus.BroadcastRaftSink(batch.TeamId, batch.Reason, positions);
        }

        private static void DestroyRaftPieceZdoByPieceId(int pieceId)
        {
            if (pieceId <= 0 || ZDOMan.instance == null)
            {
                return;
            }

            long sessionId = ZDOMan.GetSessionID();
            ZDO found = null;
            foreach (ZDO zdo in ZDOMan.instance.m_objectsByID.Values)
            {
                if (zdo != null &&
                    zdo.IsValid() &&
                    zdo.GetBool(FloodZdoKeys.RaftPiece, false) &&
                    zdo.GetInt(FloodZdoKeys.PieceId, 0) == pieceId)
                {
                    found = zdo;
                    break;
                }
            }

            if (found != null)
            {
                if (!found.IsOwner())
                {
                    found.SetOwner(sessionId);
                }

                ZDOMan.instance.DestroyZDO(found);
            }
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

            int maxTeamCount = mode == FloodGameMode.DrakkarWars
                ? 2
                : (mode == FloodGameMode.TeamFlood ? Math.Min(4, Math.Max(2, (roster.Count + 1) / 2)) : Math.Min(4, Math.Max(1, roster.Count)));

            for (int i = 0; i < roster.Count; i++)
            {
                int teamId = mode == FloodGameMode.PracticeDockyard
                    ? 1
                    : ((i % maxTeamCount) + 1);

                PeerTeams[roster[i].PeerId] = teamId;
                Economy.RegisterPlayer(roster[i].PeerId, roster[i].Name, teamId, isBot: false);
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
                if (peers[i] != null)
                {
                    connected.Add(FloodRpcBus.ResolvePeerIdFromSender(peers[i].m_uid));
                }
            }

            foreach (PlayerMatchState p in Economy.Players.Values)
            {
                if (!p.IsBot && p.IsAlive && !connected.Contains(p.PeerId))
                {
                    p.IsAlive = false;
                }
            }
        }

        private static void CleanupRoundEntitiesServer()
        {
            FloodBotController.ClearBotsServer();
            DrakkarShipEngine.CleanupFleetServer();
            FloodBasinManager.CleanupAllRoundZdosServer();
        }

        private static void BroadcastCurrentMatchStateServer()
        {
            FloodRpcBus.BroadcastMatchState(
                CurrentMode,
                CurrentPhase,
                CurrentRound,
                MaxRounds,
                PhaseRemainingSec,
                ActiveArenaOrShipLabel,
                ActiveTeamCount);
        }

        private static void BroadcastAllEconomiesServer()
        {
            foreach (string peerId in Economy.Players.Keys)
            {
                BroadcastSingleEconomyServer(peerId);
            }
        }

        private static void BroadcastSingleEconomyServer(string peerId)
        {
            string normalized = FloodPeerIdHelper.NormalizePeerId(peerId);
            if (!Economy.Players.TryGetValue(normalized, out PlayerMatchState p))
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

        private static Vector3 ResolvePrimaryPlayerTargetPos()
        {
            if (!GUIManager.IsHeadless() && Player.m_localPlayer != null)
            {
                return Player.m_localPlayer.transform.position;
            }

            if (CurrentMode == FloodGameMode.DrakkarWars)
            {
                return DrakkarShipEngine.GetTeamDeckSpawn(1);
            }

            return FloodBasinManager.GetBuildBayCenter(1);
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

            if (CurrentMode == FloodGameMode.DrakkarWars)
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

                _isChannelingPlankRepair = true;
                _plankRepairElapsed = 0f;
                _plankRepairStartPos = local.transform.position;
                _plankRepairStartHp = local.GetHealth();
                PlankRepairChannelProgress = 0.01f;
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
                FloodHudOverlay.ShowToast("No Basalt Bomb charges left! Buy refills in Haldor Shop [N].", 2.5f);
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

        private static void TickLocalPlankRepairChannel(Player local, float dt)
        {
            FloodBalanceData balance = FloodBalanceConfig.Current ?? new FloodBalanceData();
            float duration = Mathf.Max(0.5f, balance.PlankRepairDurationSec);

            if (local == null || local.IsDead() || CurrentPhase != FloodPhase.Fight)
            {
                CancelLocalPlankRepair(applyPenalty: false);
                return;
            }

            float movedSq = (local.transform.position - _plankRepairStartPos).sqrMagnitude;
            if (movedSq > PlankRepairInterruptMoveMeters * PlankRepairInterruptMoveMeters ||
                local.GetHealth() < _plankRepairStartHp - 0.5f)
            {
                CancelLocalPlankRepair(applyPenalty: true);
                FloodHudOverlay.ShowToast("Deck Plank Repair interrupted! (3s penalty)", 2.2f);
                return;
            }

            _plankRepairElapsed += dt;
            PlankRepairChannelProgress = Mathf.Clamp01(_plankRepairElapsed / duration);

            if (_plankRepairElapsed >= duration)
            {
                CancelLocalPlankRepair(applyPenalty: false);
                LocalUtilityCooldownRemaining = Mathf.Max(2f, balance.PlankRepairCooldownSec);
                FloodRpcBus.SendUtilityTriggerRequest(FloodUtilityKind.PlankRepair, local.transform.position);
                FloodHudOverlay.ShowToast("Deck Plank Repair complete!", 2.5f);
            }
        }

        private static void CancelLocalPlankRepair(bool applyPenalty)
        {
            _isChannelingPlankRepair = false;
            _plankRepairElapsed = 0f;
            PlankRepairChannelProgress = 0f;
            if (applyPenalty)
            {
                LocalUtilityCooldownRemaining = Mathf.Max(LocalUtilityCooldownRemaining, PlankRepairInterruptCooldownSec);
            }
        }

        // -----------------------------------------------------------------
        // Helpers
        // -----------------------------------------------------------------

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

            return $"[ValheimFlood v1.0.0] Phase={CurrentPhase} | Mode={CurrentMode} | Round={CurrentRound}/{MaxRounds} | " +
                   $"Timer={PhaseRemainingSec:F0}s | Arena/Ship={ActiveArenaOrShipLabel} | Gold={LocalPersonalGold}g | Mutex={mutexState}";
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
            if (clean.Contains("karve"))
            {
                return FloodShipClass.Karve;
            }

            if (clean.Contains("drakkar") || clean.Contains("ashlands"))
            {
                return FloodShipClass.Drakkar;
            }

            return fallback;
        }

        private static void TeleportLocalPlayer(Player player, Vector3 targetPos)
        {
            if (player == null)
            {
                return;
            }

            player.TeleportTo(targetPos, player.transform.rotation, false);
        }

        private static void AnnouncePhaseBanner(FloodPhase phase, FloodGameMode mode, int round, int maxRounds)
        {
            switch (phase)
            {
                case FloodPhase.Build:
                    ShowLocalCenterMessage($"ROUND {round}/{maxRounds} — BUILD YOUR RAFT! ([N] Haldor Shop)");
                    break;
                case FloodPhase.FloodRise:
                    ShowLocalCenterMessage("THE FLOOD IS RISING! Board your raft!");
                    break;
                case FloodPhase.Fight:
                    ShowLocalCenterMessage(mode == FloodGameMode.DrakkarWars
                        ? $"ROUND {round}/{maxRounds} — DRAKKAR WARFARE! Sink the enemy ship!"
                        : "FIGHT! Destroy enemy rafts — stay out of the icy water!");
                    break;
                case FloodPhase.Lobby:
                    if (mode == FloodGameMode.DrakkarWars)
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

        private static void SpawnZeroZdoEffect(GameObject prefab, Vector3 pos, float destroyDelaySec)
        {
            if (prefab == null || GUIManager.IsHeadless())
            {
                return;
            }

            ZNetView.m_forceDisableInit = true;
            try
            {
                GameObject fx = UnityEngine.Object.Instantiate(prefab, pos, Quaternion.identity);
                if (fx != null)
                {
                    UnityEngine.Object.Destroy(fx, destroyDelaySec);
                }
            }
            finally
            {
                ZNetView.m_forceDisableInit = false;
            }
        }

        private static bool IsUiCapturingTextInput()
        {
            if (Chat.instance != null && Chat.instance.HasFocus())
            {
                return true;
            }

            if (global::Console.IsVisible() ||
                TextInput.IsVisible() ||
                Menu.IsVisible() ||
                Minimap.IsOpen())
            {
                return true;
            }

            return false;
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
    }
}
