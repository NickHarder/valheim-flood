#nullable enable
using System;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Xunit;

namespace ValheimFlood.Tests
{
    /// <summary>
    /// Static Mono.Cecil 0.11.6 audit tests for Milestone M1:
    /// - Vanilla raid suppression (RandEventSystem.UpdateRandomEvent)
    /// - Complete Player.OnDeath() survival leak shield (Minimap.AddPin 7-arg, PlayerProfile.SetDeathPoint,
    ///   Skills.OnDeath, Skills.Clear, Player.CreateTombStone) &amp; weather debuff clearing
    /// - Tamed survival animal (Character.IsTamed) &amp; survival vehicle/tombstone (Vagon, TombStone, Ship) immunity
    /// - DrakkarShipEngine kinematic catapult/keg ZSyncTransform.m_syncBodyVelocity = false fix
    /// - Zero System.Collections.Generic.Queue&lt;T&gt; guardrail
    /// </summary>
    public class SurvivalProtectionM1Tests
    {
        private static AssemblyDefinition ReadModAssembly(out DefaultAssemblyResolver resolver, out string managedDir)
        {
            var (modPath, foundManagedDir) = HookCheckTests.LocateArtifacts();
            managedDir = foundManagedDir;
            resolver = new DefaultAssemblyResolver();
            resolver.AddSearchDirectory(managedDir);
            resolver.AddSearchDirectory(Path.GetDirectoryName(modPath)!);

            return AssemblyDefinition.ReadAssembly(
                modPath,
                new ReaderParameters { AssemblyResolver = resolver, ReadSymbols = false });
        }

        [Fact]
        public void VanillaRaidSuppression_PatchesRandEventSystemUpdateRandomEventOnServer()
        {
            using var modAssembly = ReadModAssembly(out var resolver, out var managedDir);
            using var resolverScope = resolver;
            using var valheimAsm = AssemblyDefinition.ReadAssembly(
                Path.Combine(managedDir, "assembly_valheim.dll"),
                new ReaderParameters { AssemblyResolver = resolver, ReadSymbols = false });

            // Confirm exact Valheim 1.0 target method exists
            TypeDefinition? randEventType = valheimAsm.MainModule.GetType("RandEventSystem");
            Assert.NotNull(randEventType);
            Assert.Contains(
                randEventType!.Methods,
                m => m.Name == "UpdateRandomEvent" &&
                     m.Parameters.Count == 1 &&
                     m.Parameters[0].ParameterType.FullName == "System.Single");

            // Confirm FloodDamageFirewall defines the HarmonyPrefix targeting RandEventSystem.UpdateRandomEvent(float)
            TypeDefinition? firewallType = modAssembly.MainModule.GetType("ValheimFlood.Combat.FloodDamageFirewall");
            Assert.NotNull(firewallType);

            MethodDefinition? prefix = firewallType!.Methods.FirstOrDefault(m => m.Name == "RandEventSystem_UpdateRandomEvent_Prefix");
            Assert.NotNull(prefix);
            Assert.True(prefix!.HasBody);

            CustomAttribute? patchAttr = prefix.CustomAttributes.FirstOrDefault(a => a.AttributeType.FullName == "HarmonyLib.HarmonyPatch");
            Assert.NotNull(patchAttr);
            Assert.Equal("RandEventSystem", ((TypeReference)patchAttr!.ConstructorArguments[0].Value).Name);
            Assert.Equal("UpdateRandomEvent", (string)patchAttr.ConstructorArguments[1].Value);

            // Must gate on ZNet.IsServer() (never ZNet.IsDedicated()) and match-active flag
            var calledMethods = prefix.Body.Instructions
                .Select(i => i.Operand)
                .OfType<MethodReference>()
                .Select(mr => $"{mr.DeclaringType.Name}.{mr.Name}")
                .ToHashSet(StringComparer.Ordinal);

            Assert.Contains("ZNet.IsServer", calledMethods);
            Assert.Contains("FloodDamageFirewall.get_IsMatchActive", calledMethods);
        }

        [Fact]
        public void CharacterSnapshotService_PatchesAllPlayerOnDeathSurvivalLeakVectors()
        {
            using var modAssembly = ReadModAssembly(out var resolver, out var managedDir);
            using var resolverScope = resolver;
            using var valheimAsm = AssemblyDefinition.ReadAssembly(
                Path.Combine(managedDir, "assembly_valheim.dll"),
                new ReaderParameters { AssemblyResolver = resolver, ReadSymbols = false });

            // Confirm Valheim 1.0 target signatures exist
            TypeDefinition? minimapType = valheimAsm.MainModule.GetType("Minimap");
            TypeDefinition? profileType = valheimAsm.MainModule.GetType("PlayerProfile");
            TypeDefinition? skillsType = valheimAsm.MainModule.GetType("Skills");
            TypeDefinition? playerType = valheimAsm.MainModule.GetType("Player");

            Assert.NotNull(minimapType);
            Assert.NotNull(profileType);
            Assert.NotNull(skillsType);
            Assert.NotNull(playerType);

            Assert.Contains(minimapType!.Methods, m => m.Name == "AddPin" && m.Parameters.Count == 7);
            Assert.Contains(profileType!.Methods, m => m.Name == "SetDeathPoint" && m.Parameters.Count == 1);
            Assert.Contains(skillsType!.Methods, m => m.Name == "OnDeath" && m.Parameters.Count == 0);
            Assert.Contains(skillsType.Methods, m => m.Name == "Clear" && m.Parameters.Count == 0);
            Assert.Contains(playerType!.Methods, m => m.Name == "CreateTombStone" && m.Parameters.Count == 0);

            // Confirm all 5 Harmony prefixes are declared in CharacterSnapshotService
            TypeDefinition? snapType = modAssembly.MainModule.GetType("ValheimFlood.Combat.CharacterSnapshotService");
            Assert.NotNull(snapType);

            var expectedPatches = new (string HandlerName, string TargetType, string TargetMethod, int ArgCount)[]
            {
                ("Minimap_AddPin_Prefix", "Minimap", "AddPin", 7),
                ("PlayerProfile_SetDeathPoint_Prefix", "PlayerProfile", "SetDeathPoint", 1),
                ("Skills_OnDeath_Prefix", "Skills", "OnDeath", 0),
                ("Skills_Clear_Prefix", "Skills", "Clear", 0),
                ("Player_CreateTombStone_Prefix", "Player", "CreateTombStone", 0)
            };

            foreach (var (handlerName, targetType, targetMethod, argCount) in expectedPatches)
            {
                MethodDefinition? handler = snapType!.Methods.FirstOrDefault(m => m.Name == handlerName);
                Assert.NotNull(handler);
                Assert.True(handler!.HasBody);

                CustomAttribute? patchAttr = handler.CustomAttributes.FirstOrDefault(a => a.AttributeType.FullName == "HarmonyLib.HarmonyPatch");
                Assert.NotNull(patchAttr);
                Assert.Equal(targetType, ((TypeReference)patchAttr!.ConstructorArguments[0].Value).Name);
                Assert.Equal(targetMethod, (string)patchAttr.ConstructorArguments[1].Value);
                Assert.True(patchAttr.ConstructorArguments.Count >= 3);

                var argTypes = (CustomAttributeArgument[])patchAttr.ConstructorArguments[2].Value;
                Assert.Equal(argCount, argTypes.Length);

                // Every death-leak prefix checks IsSurvivalShieldActive
                Assert.Contains(
                    handler.Body.Instructions,
                    i => i.Operand is MethodReference mr && mr.Name == "get_IsSurvivalShieldActive");
            }

            // IsSurvivalShieldActive must check FloodDamageFirewall.IsMatchActive, HasActiveSnapshot, and SuppressProfileSave
            MethodDefinition? shieldGetter = snapType!.Methods.FirstOrDefault(m => m.Name == "get_IsSurvivalShieldActive");
            Assert.NotNull(shieldGetter);
            var shieldCalls = shieldGetter!.Body.Instructions
                .Select(i => i.Operand)
                .OfType<MethodReference>()
                .Select(mr => $"{mr.DeclaringType.Name}.{mr.Name}")
                .ToHashSet(StringComparer.Ordinal);
            Assert.Contains("FloodDamageFirewall.get_IsMatchActive", shieldCalls);
            Assert.Contains("CharacterSnapshotService.get_HasActiveSnapshot", shieldCalls);
            Assert.Contains("CharacterSnapshotService.get_SuppressProfileSave", shieldCalls);
        }

        [Fact]
        public void CharacterSnapshotService_ClearsWeatherDebuffsOnRoundBuildAndPrepSpawn()
        {
            using var modAssembly = ReadModAssembly(out var resolver, out _);
            using var resolverScope = resolver;

            TypeDefinition? snapType = modAssembly.MainModule.GetType("ValheimFlood.Combat.CharacterSnapshotService");
            TypeDefinition? stateMachineType = modAssembly.MainModule.GetType("ValheimFlood.Match.FloodStateMachine");
            Assert.NotNull(snapType);
            Assert.NotNull(stateMachineType);

            // Static cctor hashes "Wet", "Cold", "Freezing"
            MethodDefinition? cctor = snapType!.Methods.FirstOrDefault(m => m.Name == ".cctor");
            Assert.NotNull(cctor);
            var cctorStrings = cctor!.Body.Instructions
                .Where(i => i.OpCode == OpCodes.Ldstr)
                .Select(i => (string)i.Operand)
                .ToHashSet(StringComparer.Ordinal);
            Assert.Contains("Wet", cctorStrings);
            Assert.Contains("Cold", cctorStrings);
            Assert.Contains("Freezing", cctorStrings);

            // ClearSurvivalWeatherDebuffs calls SEMan.RemoveStatusEffect(int, bool) 3 times
            MethodDefinition? clearWeather = snapType.Methods.FirstOrDefault(m => m.Name == "ClearSurvivalWeatherDebuffs");
            Assert.NotNull(clearWeather);
            int removeCalls = clearWeather!.Body.Instructions.Count(i =>
                i.Operand is MethodReference mr &&
                mr.DeclaringType.Name == "SEMan" &&
                mr.Name == "RemoveStatusEffect" &&
                mr.Parameters.Count == 2 &&
                mr.Parameters[0].ParameterType.FullName == "System.Int32" &&
                mr.Parameters[1].ParameterType.FullName == "System.Boolean");
            Assert.Equal(3, removeCalls);

            // FloodStateMachine invokes ClearSurvivalWeatherDebuffs on both server BeginRoundServer and client ApplySyncedMatchState
            MethodDefinition? beginRound = stateMachineType!.Methods.FirstOrDefault(m => m.Name == "BeginRoundServer");
            MethodDefinition? applyState = stateMachineType.Methods.FirstOrDefault(m => m.Name == "ApplySyncedMatchState");
            Assert.NotNull(beginRound);
            Assert.NotNull(applyState);

            Assert.Contains(
                beginRound!.Body.Instructions,
                i => i.Operand is MethodReference mr && mr.Name == "ClearSurvivalWeatherDebuffs");
            Assert.Contains(
                applyState!.Body.Instructions,
                i => i.Operand is MethodReference mr && mr.Name == "ClearSurvivalWeatherDebuffs");
        }

        [Fact]
        public void FloodDamageFirewall_ProtectsTamedAnimalsAndUntaggedSurvivalVehicles()
        {
            using var modAssembly = ReadModAssembly(out var resolver, out _);
            using var resolverScope = resolver;

            TypeDefinition? firewallType = modAssembly.MainModule.GetType("ValheimFlood.Combat.FloodDamageFirewall");
            Assert.NotNull(firewallType);

            // Tamed animal guard uses Character.IsTamed() and is wired into both Character.Damage and Character.RPC_Damage
            MethodDefinition? tamedHelper = firewallType!.Methods.FirstOrDefault(m => m.Name == "IsProtectedTamedAnimal");
            MethodDefinition? charDamage = firewallType.Methods.FirstOrDefault(m => m.Name == "Character_Damage_Prefix");
            MethodDefinition? charRpcDamage = firewallType.Methods.FirstOrDefault(m => m.Name == "Character_RPC_Damage_Prefix");
            Assert.NotNull(tamedHelper);
            Assert.NotNull(charDamage);
            Assert.NotNull(charRpcDamage);

            Assert.Contains(
                tamedHelper!.Body.Instructions,
                i => i.Operand is MethodReference mr &&
                     mr.DeclaringType.Name == "Character" &&
                     mr.Name == "IsTamed" &&
                     mr.Parameters.Count == 0);
            Assert.Contains(
                charDamage!.Body.Instructions,
                i => i.Operand is MethodReference mr && mr.Name == "IsProtectedTamedAnimal");
            Assert.Contains(
                charRpcDamage!.Body.Instructions,
                i => i.Operand is MethodReference mr && mr.Name == "IsProtectedTamedAnimal");

            // Survival vehicle & tombstone immunity covers Vagon, TombStone, and non-match Ship in WearNTear & Destructible
            MethodDefinition? vehicleHelper = firewallType.Methods.FirstOrDefault(m => m.Name == "IsProtectedSurvivalVehicleOrTombstone");
            MethodDefinition? wntPrefix = firewallType.Methods.FirstOrDefault(m => m.Name == "WearNTear_RPC_Damage_Prefix");
            MethodDefinition? destPrefix = firewallType.Methods.FirstOrDefault(m => m.Name == "Destructible_RPC_Damage_Prefix");
            Assert.NotNull(vehicleHelper);
            Assert.NotNull(wntPrefix);
            Assert.NotNull(destPrefix);

            var checkedComponentTypes = vehicleHelper!.Body.Instructions
                .Select(i => i.Operand)
                .OfType<GenericInstanceMethod>()
                .SelectMany(g => g.GenericArguments)
                .Select(t => t.Name)
                .ToHashSet(StringComparer.Ordinal);
            Assert.Contains("Vagon", checkedComponentTypes);
            Assert.Contains("TombStone", checkedComponentTypes);
            Assert.Contains("Ship", checkedComponentTypes);

            var zdoKeyLiterals = vehicleHelper.Body.Instructions
                .Where(i => i.OpCode == OpCodes.Ldstr)
                .Select(i => (string)i.Operand)
                .ToHashSet(StringComparer.Ordinal);
            Assert.Contains("vf_ship_team", zdoKeyLiterals);
            Assert.Contains("vf_round_piece", zdoKeyLiterals);

            Assert.Contains(
                wntPrefix!.Body.Instructions,
                i => i.Operand is MethodReference mr && mr.Name == "IsProtectedSurvivalVehicleOrTombstone");
            Assert.Contains(
                destPrefix!.Body.Instructions,
                i => i.Operand is MethodReference mr && mr.Name == "IsProtectedSurvivalVehicleOrTombstone");
        }

        [Fact]
        public void DrakkarShipEngine_DisablesZSyncTransformBodyVelocityOnKinematicCatapultsAndKegs()
        {
            using var modAssembly = ReadModAssembly(out var resolver, out _);
            using var resolverScope = resolver;

            TypeDefinition? engineType = modAssembly.MainModule.GetType("ValheimFlood.Combat.DrakkarShipEngine");
            Assert.NotNull(engineType);

            MethodDefinition? lockMethod = engineType!.Methods.FirstOrDefault(m => m.Name == "EnsureKinematicMountLocked");
            MethodDefinition? configMethod = engineType.Methods.FirstOrDefault(m => m.Name == "ConfigureKinematicMountPhysics");
            MethodDefinition? mountCats = engineType.Methods.FirstOrDefault(m => m.Name == "MountBroadsideCatapults");
            MethodDefinition? mountKeg = engineType.Methods.FirstOrDefault(m => m.Name == "MountPowderKeg");
            MethodDefinition? discoverClient = engineType.Methods.FirstOrDefault(m => m.Name == "DiscoverClientMounts");

            Assert.NotNull(lockMethod);
            Assert.NotNull(configMethod);
            Assert.NotNull(mountCats);
            Assert.NotNull(mountKeg);
            Assert.NotNull(discoverClient);

            // EnsureKinematicMountLocked writes false to ZSyncTransform.m_syncBodyVelocity and true to m_isKinematicBody
            var stfldInstructions = lockMethod!.Body.Instructions
                .Where(i => i.OpCode == OpCodes.Stfld && i.Operand is FieldReference)
                .ToList();

            Instruction? syncBodyVelStore = stfldInstructions.FirstOrDefault(i =>
                ((FieldReference)i.Operand).DeclaringType.Name == "ZSyncTransform" &&
                ((FieldReference)i.Operand).Name == "m_syncBodyVelocity");
            Assert.NotNull(syncBodyVelStore);
            Assert.Equal(OpCodes.Ldc_I4_0, syncBodyVelStore!.Previous.OpCode);

            Instruction? kinematicStore = stfldInstructions.FirstOrDefault(i =>
                ((FieldReference)i.Operand).DeclaringType.Name == "ZSyncTransform" &&
                ((FieldReference)i.Operand).Name == "m_isKinematicBody");
            Assert.NotNull(kinematicStore);
            Assert.Equal(OpCodes.Ldc_I4_1, kinematicStore!.Previous.OpCode);

            // Both server mount methods (including extracted MountSingleCatapultOnShip helper) and client discovery call ConfigureKinematicMountPhysics
            MethodDefinition? mountSingleCat = engineType.Methods.FirstOrDefault(m => m.Name == "MountSingleCatapultOnShip");
            bool catCallsConfigDirectly = mountCats!.Body.Instructions.Any(
                i => i.Operand is MethodReference mr && mr.Name == "ConfigureKinematicMountPhysics");
            bool catCallsHelperThatCallsConfig =
                mountSingleCat != null &&
                mountCats.Body.Instructions.Any(i => i.Operand is MethodReference mr && mr.Name == "MountSingleCatapultOnShip") &&
                mountSingleCat.Body.Instructions.Any(i => i.Operand is MethodReference mr && mr.Name == "ConfigureKinematicMountPhysics");
            Assert.True(catCallsConfigDirectly || catCallsHelperThatCallsConfig,
                "MountBroadsideCatapults must call ConfigureKinematicMountPhysics directly or via MountSingleCatapultOnShip.");
            Assert.Contains(
                mountKeg!.Body.Instructions,
                i => i.Operand is MethodReference mr && mr.Name == "ConfigureKinematicMountPhysics");
            Assert.Contains(
                discoverClient!.Body.Instructions,
                i => i.Operand is MethodReference mr && mr.Name == "ConfigureKinematicMountPhysics");
        }
    }
}
