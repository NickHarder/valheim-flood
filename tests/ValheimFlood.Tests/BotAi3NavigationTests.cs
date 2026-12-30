#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using ValheimFlood.Core;
using Xunit;

namespace ValheimFlood.Tests
{
    /// <summary>
    /// Milestone M3 tests:
    /// - Pure-C# Grounded &amp; Naval Bot Navigation 3.0 helpers (<see cref="FloodBotNavMath"/>)
    /// - Static Mono.Cecil 0.11.6 audit verifying <c>VikingVisualCloneFactory</c> and
    ///   <c>FloodBuildAndShopService</c> validate items via <c>ObjectDB::GetItemPrefab</c>,
    ///   preserve <c>EnsureDummyZeroZdoNetView</c> &amp; <c>animator.fireEvents = false</c>,
    ///   wire all 4 Bot AI 3.0 helpers in <c>FloodBotController</c>, and maintain zero
    ///   <c>System.Collections.Generic.Queue&lt;T&gt;</c> references across <c>ValheimFlood.dll</c>.
    /// </summary>
    public class BotAi3NavigationTests
    {
        private static AssemblyDefinition ReadModAssembly(out DefaultAssemblyResolver resolver)
        {
            var (modPath, managedDir) = HookCheckTests.LocateArtifacts();
            resolver = new DefaultAssemblyResolver();
            resolver.AddSearchDirectory(managedDir);
            resolver.AddSearchDirectory(Path.GetDirectoryName(modPath)!);

            return AssemblyDefinition.ReadAssembly(
                modPath,
                new ReaderParameters { AssemblyResolver = resolver, ReadSymbols = false });
        }

        private static IEnumerable<TypeDefinition> CollectAllTypes(ModuleDefinition module)
        {
            foreach (TypeDefinition type in module.Types)
            {
                foreach (TypeDefinition nested in CollectTypeTree(type))
                {
                    yield return nested;
                }
            }
        }

        private static IEnumerable<TypeDefinition> CollectTypeTree(TypeDefinition type)
        {
            yield return type;
            foreach (TypeDefinition nested in type.NestedTypes)
            {
                foreach (TypeDefinition sub in CollectTypeTree(nested))
                {
                    yield return sub;
                }
            }
        }

        // -----------------------------------------------------------------
        // 1. Dual-Layer Raft/Dock/Ship Vertical Snapping
        // -----------------------------------------------------------------

        [Fact]
        public void ComputeSmoothedVerticalSnap_TracksDeckColliderWithinStepUp_AndIgnoresOverheadMasts()
        {
            // Step-up <= 1.4m onto raft plank / ship deck tracks smoothly upward without overshooting.
            float currentY = 30.80f;
            float snappedY = FloodBotNavMath.ComputeSmoothedVerticalSnap(
                currentY: currentY,
                hasColliderSurface: true,
                colliderSurfaceY: 31.90f, // +1.10m (<= 1.4m)
                hasTerrainFallback: true,
                terrainFallbackY: 30.50f,
                waterSurfaceY: 30.00f,
                isSwimming: false,
                dt: 0.05f);

            Assert.True(snappedY > currentY, "Expected upward snap toward deck collider within 1.4m step-up.");
            Assert.True(snappedY <= 31.90f, "Smoothed snap must never overshoot target deck height.");

            // Overhead mast / roof hit (> 1.8m above currentY) MUST be ignored, falling back to terrain/anchor.
            float underMastY = FloodBotNavMath.ComputeSmoothedVerticalSnap(
                currentY: 31.00f,
                hasColliderSurface: true,
                colliderSurfaceY: 33.40f, // +2.40m (> 1.8m overhead mast/roof)
                hasTerrainFallback: true,
                terrainFallbackY: 30.65f,
                waterSurfaceY: 30.00f,
                isSwimming: false,
                dt: 0.10f);

            Assert.True(underMastY < 31.00f && underMastY >= 30.65f,
                $"Overhead mast collider must be ignored; expected fallback toward 30.65m, got {underMastY:F3}m.");

            // Wall ledge > 1.4m (even when <= 1.8m) must NOT step up; falls back to terrain.
            float wallStepY = FloodBotNavMath.ComputeSmoothedVerticalSnap(
                currentY: 30.65f,
                hasColliderSurface: true,
                colliderSurfaceY: 32.25f, // +1.60m (> 1.4m max step-up)
                hasTerrainFallback: true,
                terrainFallbackY: 30.65f,
                waterSurfaceY: 30.00f,
                isSwimming: false,
                dt: 0.10f);

            Assert.Equal(30.65f, wallStepY, 3);
        }

        [Fact]
        public void ComputeSmoothedVerticalSnap_DropsOntoSlipwayAndClampsSwimSurfaceFallback()
        {
            // Dropping from 32.2m slipway down to 30.65m raft plank is always allowed.
            float y = 32.20f;
            for (int i = 0; i < 12; i++)
            {
                y = FloodBotNavMath.ComputeSmoothedVerticalSnap(
                    currentY: y,
                    hasColliderSurface: true,
                    colliderSurfaceY: 30.65f,
                    hasTerrainFallback: false,
                    terrainFallbackY: 0f,
                    waterSurfaceY: 30.00f,
                    isSwimming: false,
                    dt: 0.05f);
            }

            Assert.InRange(y, 30.64f, 30.70f);

            // Swimming with no collider/terrain above water settles smoothly to waterY - 0.35f (29.65m).
            float swimY = 28.50f;
            for (int i = 0; i < 20; i++)
            {
                swimY = FloodBotNavMath.ComputeSmoothedVerticalSnap(
                    currentY: swimY,
                    hasColliderSurface: false,
                    colliderSurfaceY: 0f,
                    hasTerrainFallback: true,
                    terrainFallbackY: 22.00f, // seabed well below water
                    waterSurfaceY: 30.00f,
                    isSwimming: true,
                    dt: 0.05f);
            }

            Assert.InRange(swimY, 29.64f, 29.66f);

            // Zero/negative dt keeps currentY unchanged.
            Assert.Equal(31.25f, FloodBotNavMath.ComputeSmoothedVerticalSnap(31.25f, true, 32.0f, false, 0f, 30f, false, 0f), 4);
        }

        // -----------------------------------------------------------------
        // 2. 3-Ray Whisker Obstacle Avoidance
        // -----------------------------------------------------------------

        [Fact]
        public void ComputeWhiskerSteerDirection_HandlesClearBlockedSideAndCornerCases()
        {
            // All clear: preserves normalized forward (+Z) heading.
            bool deflectedClear = FloodBotNavMath.ComputeWhiskerSteerDirection(
                0f, 2f,
                centerBlocked: false, 1.5f,
                leftBlocked: false, 1.5f,
                rightBlocked: false, 1.5f,
                out float cx, out float cz);

            Assert.False(deflectedClear);
            Assert.Equal(0f, cx, 4);
            Assert.Equal(1f, cz, 4);

            // Center + right blocked (catapult/wall on right), left clear -> steers left (-X).
            bool deflectedLeft = FloodBotNavMath.ComputeWhiskerSteerDirection(
                0f, 1f,
                centerBlocked: true, 0.7f,
                leftBlocked: false, 1.5f,
                rightBlocked: true, 0.9f,
                out float lx, out float lz);

            Assert.True(deflectedLeft);
            Assert.True(lx < -0.5f, $"Expected left steer (-X), got ({lx:F3}, {lz:F3}).");
            Assert.Equal(1f, MathF.Sqrt((lx * lx) + (lz * lz)), 3);

            // Center + left blocked (mast on left), right clear -> steers right (+X).
            bool deflectedRight = FloodBotNavMath.ComputeWhiskerSteerDirection(
                0f, 1f,
                centerBlocked: true, 0.8f,
                leftBlocked: true, 0.6f,
                rightBlocked: false, 1.5f,
                out float rx, out float rz);

            Assert.True(deflectedRight);
            Assert.True(rx > 0.5f, $"Expected right steer (+X), got ({rx:F3}, {rz:F3}).");
            Assert.Equal(1f, MathF.Sqrt((rx * rx) + (rz * rz)), 3);

            // All 3 rays blocked (corner ahead): chooses clearer side (left has 1.2m vs right 0.4m) with sharp turn.
            bool deflectedCorner = FloodBotNavMath.ComputeWhiskerSteerDirection(
                0f, 1f,
                centerBlocked: true, 0.5f,
                leftBlocked: true, 1.2f,
                rightBlocked: true, 0.4f,
                out float kx, out float kz);

            Assert.True(deflectedCorner);
            Assert.True(kx < -0.8f, $"Expected sharp left escape (-X), got ({kx:F3}, {kz:F3}).");
            Assert.Equal(1f, MathF.Sqrt((kx * kx) + (kz * kz)), 3);

            // Narrow corridor: left & right equally blocked, center clear -> stay straight.
            bool deflectedCorridor = FloodBotNavMath.ComputeWhiskerSteerDirection(
                0f, 1f,
                centerBlocked: false, 1.5f,
                leftBlocked: true, 0.9f,
                rightBlocked: true, 0.9f,
                out float nx, out float nz);

            Assert.False(deflectedCorridor);
            Assert.Equal(0f, nx, 4);
            Assert.Equal(1f, nz, 4);
        }

        // -----------------------------------------------------------------
        // 3. Stuck-Unwedge Rotation
        // -----------------------------------------------------------------

        [Fact]
        public void ComputeUnwedgeHeading_DetectsStuckProgressOverWindow_AndRotates80To115Deg()
        {
            // Sufficient progress (>= 0.35m) -> NOT stuck.
            bool notStuckProgress = FloodBotNavMath.ComputeUnwedgeHeading(
                0f, 1f,
                progressMeters: 0.42f,
                elapsedWindowSec: 1.2f,
                attemptIndex: 0,
                out float nhx, out float nhz, out float turn0);

            Assert.False(notStuckProgress);
            Assert.Equal(0f, turn0, 4);
            Assert.Equal(0f, nhx, 4);
            Assert.Equal(1f, nhz, 4);

            // Window not yet elapsed (< 1.1s) -> NOT stuck.
            bool notStuckWindow = FloodBotNavMath.ComputeUnwedgeHeading(
                0f, 1f,
                progressMeters: 0.05f,
                elapsedWindowSec: 0.85f,
                attemptIndex: 0,
                out _, out _, out float turnEarly);

            Assert.False(notStuckWindow);
            Assert.Equal(0f, turnEarly, 4);

            // Stuck (< 0.35m over >= 1.1s): rotates 80°-115° and alternates sign per attempt.
            int prevSign = 0;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                bool stuck = FloodBotNavMath.ComputeUnwedgeHeading(
                    0f, 1f,
                    progressMeters: 0.12f,
                    elapsedWindowSec: 1.15f,
                    attemptIndex: attempt,
                    out float ux, out float uz, out float appliedDeg);

                Assert.True(stuck);
                float absDeg = MathF.Abs(appliedDeg);
                Assert.InRange(absDeg, FloodBotNavMath.UnwedgeMinTurnDeg, FloodBotNavMath.UnwedgeMaxTurnDeg);
                Assert.Equal(1f, MathF.Sqrt((ux * ux) + (uz * uz)), 3);

                int sign = appliedDeg > 0f ? 1 : -1;
                if (prevSign != 0)
                {
                    Assert.Equal(-prevSign, sign);
                }

                prevSign = sign;
            }
        }

        // -----------------------------------------------------------------
        // 4. Ocean Water Swim & Re-Board Recovery
        // -----------------------------------------------------------------

        [Fact]
        public void ComputeWaterRecoverySteer_ClampsSwimSurfaceAndSteersToHighestSurvivingPiece()
        {
            var teamNodes = new List<RaftNode>
            {
                new RaftNode { PieceId = 1, TeamId = 2, PosX = 10f, PosY = 30.65f, PosZ = 0f, CurrentHp = 200f, IsHullFoundation = true },
                new RaftNode { PieceId = 2, TeamId = 2, PosX = 16f, PosY = 32.10f, PosZ = 4f, CurrentHp = 0f, IsHullFoundation = false }, // destroyed
                new RaftNode { PieceId = 3, TeamId = 2, PosX = 14f, PosY = 31.40f, PosZ = 0f, CurrentHp = 150f, IsHullFoundation = false } // highest surviving
            };

            bool foundTarget = FloodBotNavMath.TrySelectHighestSurvivingRaftPiece(
                teamNodes,
                out float tx, out float ty, out float tz);

            Assert.True(foundTarget);
            Assert.Equal(14f, tx, 3);
            Assert.Equal(31.75f, ty, 3); // 31.40 + 0.35 standing offset
            Assert.Equal(0f, tz, 3);

            // Live bot dropped into Y <= 30.0m ocean water clamps to waterY - 0.35f (29.65m),
            // flags inWater swim animation, and steers directly toward (14, 0) along +X.
            bool recovering = FloodBotNavMath.ComputeWaterRecoverySteer(
                botX: 4f,
                botY: 29.10f,
                botZ: 0f,
                isAlive: true,
                waterSurfaceY: 30.00f,
                hasRecoveryTarget: true,
                targetX: tx,
                targetY: ty,
                targetZ: tz,
                out float clampedY,
                out float sx,
                out float sz,
                out bool inWaterAnim);

            Assert.True(recovering);
            Assert.True(inWaterAnim);
            Assert.Equal(29.65f, clampedY, 3);
            Assert.Equal(1f, sx, 3);
            Assert.Equal(0f, sz, 3);

            // Dry bot standing above ocean water (31.5m > 30.0m) does not trigger swim recovery.
            bool dryRecovery = FloodBotNavMath.ComputeWaterRecoverySteer(
                botX: 4f,
                botY: 31.50f,
                botZ: 0f,
                isAlive: true,
                waterSurfaceY: 30.00f,
                hasRecoveryTarget: true,
                targetX: tx,
                targetY: ty,
                targetZ: tz,
                out float dryY,
                out _,
                out _,
                out bool dryAnim);

            Assert.False(dryRecovery);
            Assert.False(dryAnim);
            Assert.Equal(31.50f, dryY, 3);

            // Dead bot in water does not trigger live recovery.
            bool deadRecovery = FloodBotNavMath.ComputeWaterRecoverySteer(
                botX: 4f,
                botY: 28.00f,
                botZ: 0f,
                isAlive: false,
                waterSurfaceY: 30.00f,
                hasRecoveryTarget: true,
                targetX: tx,
                targetY: ty,
                targetZ: tz,
                out _,
                out _,
                out _,
                out bool deadAnim);

            Assert.False(deadRecovery);
            Assert.False(deadAnim);
        }

        // -----------------------------------------------------------------
        // 5. Mono.Cecil Static Audits (VisEquipment Validation + Zero Queue<T>)
        // -----------------------------------------------------------------

        [Fact]
        public void VikingVisualCloneFactory_ValidatesItemsViaObjectDBGetItemPrefab_AndPreservesGuardrails()
        {
            using var modAssembly = ReadModAssembly(out var resolver);
            using var resolverScope = resolver;

            TypeDefinition? factoryType = modAssembly.MainModule.GetType("ValheimFlood.Visuals.VikingVisualCloneFactory");
            Assert.NotNull(factoryType);

            MethodDefinition? resolveName = factoryType!.Methods.FirstOrDefault(m => m.Name == "ResolveSafeVisItemName");
            MethodDefinition? resolveHash = factoryType.Methods.FirstOrDefault(m => m.Name == "ResolveSafeVisItemHash");
            MethodDefinition? safeHash = factoryType.Methods.FirstOrDefault(m => m.Name == "SafeHashOrZero");
            MethodDefinition? dummyNetView = factoryType.Methods.FirstOrDefault(m => m.Name == "EnsureDummyZeroZdoNetView");

            Assert.NotNull(resolveName);
            Assert.NotNull(resolveHash);
            Assert.NotNull(safeHash);
            Assert.NotNull(dummyNetView);

            // ResolveSafeVisItemName must call ObjectDB::GetItemPrefab(string)
            Assert.Contains(
                resolveName!.Body.Instructions,
                i => i.Operand is MethodReference mr &&
                     mr.DeclaringType.Name == "ObjectDB" &&
                     mr.Name == "GetItemPrefab" &&
                     mr.Parameters.Count == 1 &&
                     mr.Parameters[0].ParameterType.FullName == "System.String");

            // ResolveSafeVisItemHash must call ObjectDB::GetItemPrefab(int) and ResolveSafeVisItemName
            Assert.Contains(
                resolveHash!.Body.Instructions,
                i => i.Operand is MethodReference mr &&
                     mr.DeclaringType.Name == "ObjectDB" &&
                     mr.Name == "GetItemPrefab" &&
                     mr.Parameters.Count == 1 &&
                     mr.Parameters[0].ParameterType.FullName == "System.Int32");

            Assert.Contains(
                resolveHash.Body.Instructions,
                i => i.Operand is MethodReference mr && mr.Name == "ResolveSafeVisItemName");

            // VikingVisualProxy.ApplyEquipment(9-arg) must validate via ResolveSafeVisItemHash & ResolveSafeVisItemName
            // before calling all VisEquipment setters (including SetUtilityItem).
            TypeDefinition? proxyType = factoryType.NestedTypes.FirstOrDefault(t => t.Name == "VikingVisualProxy");
            Assert.NotNull(proxyType);

            MethodDefinition? applyEq = proxyType!.Methods.FirstOrDefault(m => m.Name == "ApplyEquipment" && m.Parameters.Count == 9);
            Assert.NotNull(applyEq);

            var applyEqCalls = applyEq!.Body.Instructions
                .Select(i => i.Operand)
                .OfType<MethodReference>()
                .Select(mr => $"{mr.DeclaringType.Name}.{mr.Name}")
                .ToHashSet(StringComparer.Ordinal);

            Assert.Contains("VikingVisualCloneFactory.ResolveSafeVisItemHash", applyEqCalls);
            Assert.Contains("VikingVisualCloneFactory.ResolveSafeVisItemName", applyEqCalls);
            Assert.Contains("VikingVisualCloneFactory.EnsureDummyZeroZdoNetView", applyEqCalls);
            Assert.Contains("VisEquipment.SetChestItem", applyEqCalls);
            Assert.Contains("VisEquipment.SetLegItem", applyEqCalls);
            Assert.Contains("VisEquipment.SetHelmetItem", applyEqCalls);
            Assert.Contains("VisEquipment.SetBeardItem", applyEqCalls);
            Assert.Contains("VisEquipment.SetHairItem", applyEqCalls);
            Assert.Contains("VisEquipment.SetShoulderItem", applyEqCalls);
            Assert.Contains("VisEquipment.SetRightItem", applyEqCalls);
            Assert.Contains("VisEquipment.SetLeftItem", applyEqCalls);
            Assert.Contains("VisEquipment.SetUtilityItem", applyEqCalls);

            // Confirm animator.fireEvents = false is preserved in CreateProxy and ApplyPose
            MethodDefinition? createProxy = factoryType.Methods.FirstOrDefault(m => m.Name == "CreateProxy");
            Assert.NotNull(createProxy);
            Assert.Contains(
                createProxy!.Body.Instructions,
                i => i.Operand is MethodReference mr &&
                     mr.DeclaringType.Name == "Animator" &&
                     mr.Name == "set_fireEvents");

            // Confirm ZERO "clap" emote string literals exist anywhere in VikingVisualCloneFactory
            foreach (MethodDefinition method in CollectTypeTree(factoryType).SelectMany(t => t.Methods))
            {
                if (!method.HasBody) continue;
                foreach (Instruction instr in method.Body.Instructions)
                {
                    if (instr.OpCode == OpCodes.Ldstr && instr.Operand is string s)
                    {
                        Assert.DoesNotContain("clap", s, StringComparison.OrdinalIgnoreCase);
                    }
                }
            }
        }

        [Fact]
        public void FloodBuildAndShopService_ValidatesPrefabsViaObjectDBGetItemPrefabBeforeEquipping()
        {
            using var modAssembly = ReadModAssembly(out var resolver);
            using var resolverScope = resolver;

            TypeDefinition? shopType = modAssembly.MainModule.GetType("ValheimFlood.Combat.FloodBuildAndShopService");
            Assert.NotNull(shopType);

            MethodDefinition? validateMethod = shopType!.Methods.FirstOrDefault(m => m.Name == "TryValidateItemPrefab");
            MethodDefinition? equipMethod = shopType.Methods.FirstOrDefault(m => m.Name == "TryEquipVerifiedTempItem");
            MethodDefinition? buildKit = shopType.Methods.FirstOrDefault(m => m.Name == "GrantBuildStarterKit");
            MethodDefinition? fightKit = shopType.Methods.FirstOrDefault(m => m.Name == "GrantFightStarterKit");
            MethodDefinition? createTemp = shopType.Methods.FirstOrDefault(m => m.Name == "CreateAndAddTempItem");

            Assert.NotNull(validateMethod);
            Assert.NotNull(equipMethod);
            Assert.NotNull(buildKit);
            Assert.NotNull(fightKit);
            Assert.NotNull(createTemp);

            Assert.Contains(
                validateMethod!.Body.Instructions,
                i => i.Operand is MethodReference mr &&
                     mr.DeclaringType.Name == "ObjectDB" &&
                     mr.Name == "GetItemPrefab" &&
                     mr.Parameters.Count == 1 &&
                     mr.Parameters[0].ParameterType.FullName == "System.String");

            Assert.Contains(
                equipMethod!.Body.Instructions,
                i => i.Operand is MethodReference mr && mr.Name == "TryValidateItemPrefab");

            Assert.Contains(
                buildKit!.Body.Instructions,
                i => i.Operand is MethodReference mr && mr.Name == "TryEquipVerifiedTempItem");

            Assert.Contains(
                fightKit!.Body.Instructions,
                i => i.Operand is MethodReference mr && mr.Name == "TryEquipVerifiedTempItem");

            Assert.Contains(
                createTemp!.Body.Instructions,
                i => i.Operand is MethodReference mr && mr.Name == "TryValidateItemPrefab");
        }

        [Fact]
        public void FloodBotController_WiresAllBotAi3NavHelpers_AndZeroGenericQueueAcrossValheimFloodDll()
        {
            using var modAssembly = ReadModAssembly(out var resolver);
            using var resolverScope = resolver;

            TypeDefinition? botType = modAssembly.MainModule.GetType("ValheimFlood.Match.FloodBotController");
            Assert.NotNull(botType);

            var botCalledMethods = botType!.Methods
                .Where(m => m.HasBody)
                .SelectMany(m => m.Body.Instructions)
                .Select(i => i.Operand)
                .OfType<MethodReference>()
                .Select(mr => $"{mr.DeclaringType.Name}.{mr.Name}")
                .ToHashSet(StringComparer.Ordinal);

            Assert.Contains("FloodBotNavMath.ComputeSmoothedVerticalSnap", botCalledMethods);
            Assert.Contains("FloodBotNavMath.ComputeWhiskerSteerDirection", botCalledMethods);
            Assert.Contains("FloodBotNavMath.ComputeUnwedgeHeading", botCalledMethods);
            Assert.Contains("FloodBotNavMath.ComputeWaterRecoverySteer", botCalledMethods);
            Assert.Contains("VikingVisualCloneFactory.SafeHashOrZero", botCalledMethods);

            // Global zero System.Collections.Generic.Queue<T> check across the entire compiled ValheimFlood.dll
            var queueViolations = new List<string>();

            void InspectType(TypeReference? tr, string context)
            {
                if (tr == null) return;
                if (tr is GenericInstanceType git)
                {
                    InspectType(git.ElementType, context);
                    foreach (TypeReference ga in git.GenericArguments)
                    {
                        InspectType(ga, context);
                    }
                    return;
                }

                TypeReference current = tr;
                while (current is TypeSpecification ts)
                {
                    current = ts.ElementType;
                }

                if (current.FullName.StartsWith("System.Collections.Generic.Queue", StringComparison.Ordinal))
                {
                    queueViolations.Add($"{context} -> {current.FullName}");
                }
            }

            foreach (TypeDefinition type in CollectAllTypes(modAssembly.MainModule))
            {
                InspectType(type.BaseType, $"{type.FullName} (BaseType)");
                foreach (FieldDefinition f in type.Fields) InspectType(f.FieldType, $"{type.FullName}.{f.Name}");
                foreach (PropertyDefinition p in type.Properties) InspectType(p.PropertyType, $"{type.FullName}.{p.Name}");

                foreach (MethodDefinition method in type.Methods)
                {
                    string ctx = $"{type.FullName}.{method.Name}";
                    InspectType(method.ReturnType, ctx);
                    foreach (ParameterDefinition p in method.Parameters) InspectType(p.ParameterType, ctx);

                    if (!method.HasBody) continue;
                    foreach (VariableDefinition v in method.Body.Variables) InspectType(v.VariableType, ctx);

                    foreach (Instruction instr in method.Body.Instructions)
                    {
                        if (instr.Operand is TypeReference tr) InspectType(tr, ctx);
                        else if (instr.Operand is MethodReference mr) InspectType(mr.DeclaringType, ctx);
                        else if (instr.Operand is FieldReference fr)
                        {
                            InspectType(fr.DeclaringType, ctx);
                            InspectType(fr.FieldType, ctx);
                        }
                    }
                }
            }

            Assert.True(
                queueViolations.Count == 0,
                "Forbidden System.Collections.Generic.Queue<T> reference found in ValheimFlood.dll:\n" +
                string.Join("\n", queueViolations));
        }
    }
}
