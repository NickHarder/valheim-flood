using System;
using System.Collections.Generic;
using BepInEx;
using HarmonyLib;
using Jotunn.Entities;
using Jotunn.Managers;
using Jotunn.Utils;
using UnityEngine;
using ValheimFlood.Arena;
using ValheimFlood.Audio;
using ValheimFlood.Combat;
using ValheimFlood.Config;
using ValheimFlood.Core;
using ValheimFlood.Match;
using ValheimFlood.UI;
using ValheimFlood.Visuals;

namespace ValheimFlood
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    [BepInDependency(Jotunn.Main.ModGuid)]
    [NetworkCompatibility(CompatibilityLevel.EveryoneMustHaveMod, VersionStrictness.Minor)]
    [SynchronizationMode(AdminOnlyStrictness.IfOnServer)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = FloodConstants.PluginGuid;
        public const string PluginName = FloodConstants.PluginName;
        public const string PluginVersion = FloodConstants.PluginVersion;

        public static Plugin Instance { get; private set; }

        private Harmony _harmony;
        private bool _isHeadless;

        private void Awake()
        {
            Instance = this;
            _isHeadless = GUIManager.IsHeadless();

            FloodConfig.Bind(Config);
            FloodBalanceConfig.Initialize();
            FloodBalanceConfig.OnBalanceChanged += HandleServerBalanceChanged;
            FloodStateMachine.Initialize();

            CommandManager.Instance.AddConsoleCommand(new FloodConsoleCommand());

            PartyHubBridge.Register(
                "Valheim Flood & Drakkar Wars",
                PluginVersion,
                FloodConfig.MenuKey != null ? FloodConfig.MenuKey.Value.ToString() : "F7",
                new[] { "ClassicFlood", "TeamFlood", "DrakkarWars", "PracticeDockyard", "RagnarokArmada" },
                () => FloodBasinManager.ListAvailableBasins(),
                spec => FloodStateMachine.StartLegFromPartyHub(spec),
                reason => FloodStateMachine.StopLegFromPartyHub(reason),
                () => FloodCrossModMutex.IsOwnedByFlood());

            if (!_isHeadless)
            {
                FloodHudOverlay.Initialize();
            }

            _harmony = Harmony.CreateAndPatchAll(typeof(Plugin).Assembly, PluginGuid);
            Jotunn.Logger.LogInfo($"{PluginName} v{PluginVersion} loaded.");
        }

        private void Update()
        {
            if (ZNet.instance != null && ZNet.instance.IsServer())
            {
                FloodBalanceConfig.PollPendingReload();
                FloodStateMachine.TickServer(Time.deltaTime);
            }

            if (ZNet.instance != null)
            {
                FloodStateMachine.TickClient(Time.deltaTime);
            }

            if (!_isHeadless)
            {
                DynamicWaterController.TickClientVisuals(Time.deltaTime);
                FloodHudOverlay.UpdateInput();
            }
        }

        private void OnGUI()
        {
            if (_isHeadless)
            {
                return;
            }

            FloodHudOverlay.OnGuiDraw();
            FloodHostMenuModal.OnGuiDraw();
            FloodShopModal.OnGuiDraw();
        }

        private void OnDestroy()
        {
            PartyHubBridge.Unregister();
            FloodBalanceConfig.OnBalanceChanged -= HandleServerBalanceChanged;
            FloodBalanceConfig.DisposeWatcher();

            if (Player.m_localPlayer != null && CharacterSnapshotService.HasActiveSnapshot)
            {
                CharacterSnapshotService.RestoreAndSaveOnDisconnect(Player.m_localPlayer);
            }

            FloodStateMachine.OnShutdown();
            FloodNavalTwistsController.ResetAll();
            DynamicWaterController.CleanupVisuals();
            OceanLocatorService.RestoreVanillaWind();
            FloodCrossModMutex.ReleaseIfOwned();

            if (!_isHeadless)
            {
                FloodAtmosphereController.Reset();
                FloodSpatialAudioVfx.Cleanup();
                FloodTacticalRadar.Dispose();
                FloodCustomModelBuilder.Dispose();
                VikingVisualCloneFactory.DisposeAll();
                FloodHudOverlay.Dispose();
            }

            _harmony?.UnpatchSelf();
            _harmony = null;

            if (Instance == this)
            {
                Instance = null;
            }
        }

        private static void HandleServerBalanceChanged(FloodBalanceData data)
        {
            if (ZNet.instance != null && ZNet.instance.IsServer() && data != null)
            {
                FloodRpcBus.BroadcastBalanceJson(FloodBalanceConfig.SerializeJson(data));
            }
        }

        private sealed class FloodConsoleCommand : ConsoleCommand
        {
            public override string Name => "flood";
            public override string Help => "ValheimFlood commands: flood <start|stop|practice|mode|basin|arena|capture|ship|bots|ready|skip|shop|profile|status|menu>";
            public override bool IsCheat => false;

            public override void Run(string[] args)
            {
                bool isLocalAdmin = ZNet.instance == null || ZNet.instance.IsServer();
                string reply = FloodStateMachine.ExecuteCommand(args, isLocalAdmin);
                if (!string.IsNullOrEmpty(reply))
                {
                    global::Console.instance?.Print(reply);
                }
            }

            public override List<string> CommandOptionList()
            {
                return new List<string>
                {
                    "start",
                    "stop",
                    "practice",
                    "mode classic",
                    "mode team",
                    "mode drakkar",
                    "mode armada",
                    "mode practice",
                    "basin MeadhallBasin",
                    "basin DvergrAtoll",
                    "basin AshlandsCaldera",
                    "basin DeepNorthIceFjord",
                    "basin SunkenSwampCrypts",
                    "basin PlainsFulingLagoon",
                    "arena MeadhallBasin",
                    "capture MyHarbor 42 --clear-bays",
                    "ship drakkar",
                    "ship karve",
                    "bots 0",
                    "bots 1",
                    "bots 2",
                    "bots 3",
                    "ready",
                    "skip",
                    "shop",
                    "profile list",
                    "profile load classic_default",
                    "profile load turbo_chaos",
                    "profile load ironclad_siege",
                    "status",
                    "menu"
                };
            }
        }

        [HarmonyPatch]
        private static class LifecycleAndChatPatches
        {
            [HarmonyPatch(typeof(Chat), nameof(Chat.SendText), new[] { typeof(Talker.Type), typeof(string) })]
            [HarmonyPrefix]
            private static bool Chat_SendText_Prefix(Chat __instance, string text)
            {
                if (string.IsNullOrWhiteSpace(text))
                {
                    return true;
                }

                string trimmed = text.Trim();
                if (!trimmed.Equals("/flood", StringComparison.OrdinalIgnoreCase) &&
                    !trimmed.StartsWith("/flood ", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                string remainder = trimmed.Length > 6 ? trimmed.Substring(6).Trim() : string.Empty;
                string[] args = string.IsNullOrEmpty(remainder)
                    ? Array.Empty<string>()
                    : remainder.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);

                bool isLocalAdmin = ZNet.instance == null || ZNet.instance.IsServer();
                string reply = FloodStateMachine.ExecuteCommand(args, isLocalAdmin);
                if (!string.IsNullOrEmpty(reply))
                {
                    if (__instance != null)
                    {
                        __instance.AddString(reply);
                    }
                    else
                    {
                        Jotunn.Logger.LogInfo(reply);
                    }
                }

                return false;
            }

            [HarmonyPatch(typeof(ZNet), nameof(ZNet.Start))]
            [HarmonyPostfix]
            private static void ZNet_Start_Postfix(ZNet __instance)
            {
                FloodRpcBus.RegisterRpcs();

                if (__instance != null && __instance.IsServer())
                {
                    FloodBasinManager.SweepOrphanedBasinZdosOnStartup();
                }

                if (Player.m_localPlayer != null)
                {
                    CharacterSnapshotService.TryRecoverCrashSnapshot(Player.m_localPlayer);
                }
            }

            [HarmonyPatch(typeof(ZNet), nameof(ZNet.Shutdown))]
            [HarmonyPrefix]
            private static void ZNet_Shutdown_Prefix(ZNet __instance)
            {
                if (Player.m_localPlayer != null && CharacterSnapshotService.HasActiveSnapshot)
                {
                    CharacterSnapshotService.RestoreAndSaveOnDisconnect(Player.m_localPlayer);
                }

                if (__instance != null && __instance.IsServer())
                {
                    FloodStateMachine.StopMatchServer("Server shutdown");
                }

                FloodStateMachine.OnShutdown();
                FloodNavalTwistsController.ResetAll();
                FloodRpcBus.ResetRegistration();
                DynamicWaterController.CleanupVisuals();
                OceanLocatorService.RestoreVanillaWind();
                OceanLocatorService.ClearCache();
                if (!GUIManager.IsHeadless())
                {
                    FloodAtmosphereController.Reset();
                    FloodSpatialAudioVfx.Cleanup();
                    FloodTacticalRadar.RestoreOriginalMap();
                    VikingVisualCloneFactory.DisposeAll();
                }
                FloodCrossModMutex.ReleaseIfOwned();
            }
        }
    }
}
