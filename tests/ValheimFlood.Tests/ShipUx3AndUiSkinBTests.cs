#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Mono.Cecil;
using ValheimFlood.Core;
using Xunit;

namespace ValheimFlood.Tests
{
    /// <summary>
    /// Unit and Mono.Cecil 0.11.6 static wiring tests for Ship UX-3 (4-tier shipwright hulls/mounts,
    /// custom raft chassis anchoring, deep-water coastal harbor thresholds, zero primitive clutter)
    /// and UI Skin-B HUD utility bar positioning.
    /// </summary>
    public class ShipUx3AndUiSkinBTests
    {
        // =================================================================
        // 1. 4-Tier FloodShipClass & ShipZoneState Defaults
        // =================================================================

        [Fact]
        public void FloodShipClass_FourTiersPreserveWireOrdinalValuesAndDefaultHullHp()
        {
            Assert.Equal(0, (int)FloodShipClass.Drakkar);
            Assert.Equal(1, (int)FloodShipClass.Karve);
            Assert.Equal(2, (int)FloodShipClass.Raft);
            Assert.Equal(3, (int)FloodShipClass.Longship);

            ShipZoneState raft = ShipZoneState.CreateDefault(1, FloodShipClass.Raft);
            ShipZoneState karve = ShipZoneState.CreateDefault(2, FloodShipClass.Karve);
            ShipZoneState longship = ShipZoneState.CreateDefault(3, FloodShipClass.Longship);
            ShipZoneState drakkar = ShipZoneState.CreateDefault(4, FloodShipClass.Drakkar);

            Assert.Equal(FloodShipClass.Raft, raft.ShipClass);
            Assert.Equal(650f, raft.HullHp, precision: 3);
            Assert.Equal(650f, raft.HullMaxHp, precision: 3);

            Assert.Equal(FloodShipClass.Karve, karve.ShipClass);
            Assert.Equal(1200f, karve.HullHp, precision: 3);
            Assert.Equal(1200f, karve.HullMaxHp, precision: 3);

            Assert.Equal(FloodShipClass.Longship, longship.ShipClass);
            Assert.Equal(2000f, longship.HullHp, precision: 3);
            Assert.Equal(2000f, longship.HullMaxHp, precision: 3);

            Assert.Equal(FloodShipClass.Drakkar, drakkar.ShipClass);
            Assert.Equal(2500f, drakkar.HullHp, precision: 3);
            Assert.Equal(2500f, drakkar.HullMaxHp, precision: 3);
        }

        // =================================================================
        // 2. Coastal Shipwright Pricing & Request Parsing
        // =================================================================

        [Theory]
        [InlineData(FloodShipClass.Raft, 0)]
        [InlineData(FloodShipClass.Karve, 180)]
        [InlineData(FloodShipClass.Longship, 340)]
        [InlineData(FloodShipClass.Drakkar, 520)]
        public void ShipwrightHullCost_MatchesExpectedTierPricing(FloodShipClass shipClass, int expectedCost)
        {
            Assert.Equal(expectedCost, FloodShipwrightMath.GetShipwrightHullCost(shipClass));
        }

        [Theory]
        [InlineData("bulwark", 120)]
        [InlineData("turret", 220)]
        [InlineData("ward", 240)]
        [InlineData("catapult", 280)]
        [InlineData("shipwright_mount:turret", 220)]
        [InlineData("SHIPWRIGHT_MOUNT:CATAPULT", 280)]
        [InlineData("unknown", 0)]
        [InlineData("pine_skiff", 0)]
        [InlineData("", 0)]
        public void ShipwrightMountCost_HandlesBarePrefixedAndUnknownIds(string mountId, int expectedCost)
        {
            Assert.Equal(expectedCost, FloodShipwrightMath.GetShipwrightMountCost(mountId));
        }

        [Fact]
        public void ShipwrightMountCost_ReturnsZeroForNullOrWhitespace()
        {
            Assert.Equal(0, FloodShipwrightMath.GetShipwrightMountCost(null!));
            Assert.Equal(0, FloodShipwrightMath.GetShipwrightMountCost("   "));
        }

        [Theory]
        [InlineData("shipwright_hull:karve", FloodShipClass.Karve)]
        [InlineData("shipwright_hull:longship", FloodShipClass.Longship)]
        [InlineData("shipwright_hull:drakkar", FloodShipClass.Drakkar)]
        [InlineData("shipwright_hull:raft", FloodShipClass.Raft)]
        public void TryParseShipwrightRequest_ParsesHullUpgrades(string rawRequest, FloodShipClass expectedClass)
        {
            bool ok = FloodShipwrightMath.TryParseShipwrightRequest(
                rawRequest,
                out bool isHullUpgrade,
                out FloodShipClass hullClass,
                out string mountId);

            Assert.True(ok);
            Assert.True(isHullUpgrade);
            Assert.Equal(expectedClass, hullClass);
            Assert.Equal(string.Empty, mountId);
        }

        [Theory]
        [InlineData("shipwright_mount:bulwark", "bulwark")]
        [InlineData("shipwright_mount:turret", "turret")]
        [InlineData("shipwright_mount:ward", "ward")]
        [InlineData("shipwright_mount:catapult", "catapult")]
        public void TryParseShipwrightRequest_ParsesDeckMounts(string rawRequest, string expectedMountId)
        {
            bool ok = FloodShipwrightMath.TryParseShipwrightRequest(
                rawRequest,
                out bool isHullUpgrade,
                out _,
                out string mountId);

            Assert.True(ok);
            Assert.False(isHullUpgrade);
            Assert.Equal(expectedMountId, mountId);
        }

        [Theory]
        [InlineData("pine_skiff")]
        [InlineData("shipwright_hull:galleon")]
        [InlineData("shipwright_mount:ballista")]
        [InlineData("shipwright_hull:")]
        [InlineData("shipwright_mount:")]
        [InlineData("")]
        [InlineData("   ")]
        public void TryParseShipwrightRequest_RejectsNonShipwrightAndInvalidIds(string rawRequest)
        {
            bool ok = FloodShipwrightMath.TryParseShipwrightRequest(
                rawRequest,
                out bool isHullUpgrade,
                out _,
                out string mountId);

            Assert.False(ok);
            Assert.False(isHullUpgrade);
            Assert.Equal(string.Empty, mountId);
        }

        [Fact]
        public void TryParseShipwrightRequest_RejectsNull()
        {
            Assert.False(FloodShipwrightMath.TryParseShipwrightRequest(null!, out _, out _, out _));
        }

        // =================================================================
        // 3. Deep-Water Harbor Threshold (25.2m Primary / 27.0m Fallback)
        // =================================================================

        [Fact]
        public void CoastalHarborDeepWaterThreshold_Rejects25_5mOnPrimaryAndAcceptsOn27_0mFallback()
        {
            Assert.True(CoastalHarborMath.HarborBayWaterMaxHeight <= 25.5f);
            Assert.Equal(25.2f, CoastalHarborMath.HarborBayWaterMaxHeight, precision: 3);
            Assert.Equal(27.0f, CoastalHarborMath.HarborBayWaterFallbackMaxHeight, precision: 3);

            float[] shallowBay = { 24.0f, 24.5f, 25.5f, 24.2f };
            float[] coveSectors = { 35.0f, 36.0f, 34.0f, 20.0f, 19.0f, 21.0f, 34.5f, 20.5f };
            CoastalBiomeKind[] biomes = Enumerable.Repeat(CoastalBiomeKind.Meadows, 8).ToArray();

            float primaryScore = CoastalHarborMath.EvaluateCoastalHarborCandidate(
                centerHeight: 24.0f,
                bayHeights: shallowBay,
                sectorMaxHeights: coveSectors,
                sectorBiomes: biomes,
                basinName: "MeadhallBasin",
                out bool primaryCove,
                out _,
                out _);

            Assert.True(float.IsNegativeInfinity(primaryScore));
            Assert.False(primaryCove);

            float fallbackScore = CoastalHarborMath.EvaluateCoastalHarborCandidate(
                centerHeight: 24.0f,
                bayHeights: shallowBay,
                sectorMaxHeights: coveSectors,
                sectorBiomes: biomes,
                basinName: "MeadhallBasin",
                maxBayWaterHeight: CoastalHarborMath.HarborBayWaterFallbackMaxHeight,
                out bool fallbackCove,
                out int fallbackLand,
                out _);

            Assert.False(float.IsNegativeInfinity(fallbackScore));
            Assert.True(fallbackCove);
            Assert.Equal(4, fallbackLand);
        }

        // =================================================================
        // 4. Custom Raft Local Anchor Offset Math
        // =================================================================

        [Fact]
        public void ComputeCustomRaftLocalAnchorOffset_CentersXzAndAppliesBaseLiftAboveMinY()
        {
            FloodShipwrightMath.ComputeCustomRaftLocalAnchorOffset(
                pieceX: 12f,
                pieceY: 34.2f,
                pieceZ: -8f,
                centroidX: 10f,
                centroidZ: -10f,
                minPieceY: 32.2f,
                out float lx,
                out float ly,
                out float lz);

            Assert.Equal(2.0f, lx, precision: 4);
            Assert.Equal(2.35f, ly, precision: 4);
            Assert.Equal(2.0f, lz, precision: 4);

            // Lowest piece sitting directly at minPieceY lifts cleanly by CustomRaftBaseLiftY (0.35m)
            FloodShipwrightMath.ComputeCustomRaftLocalAnchorOffset(
                pieceX: 10f,
                pieceY: 32.2f,
                pieceZ: -10f,
                centroidX: 10f,
                centroidZ: -10f,
                minPieceY: 32.2f,
                out float baseLx,
                out float baseLy,
                out float baseLz);

            Assert.Equal(0.0f, baseLx, precision: 4);
            Assert.Equal(0.35f, baseLy, precision: 4);
            Assert.Equal(0.0f, baseLz, precision: 4);
        }

        // =================================================================
        // 5. UI Skin-B Utility Bar Vertical Positioning
        // =================================================================

        [Fact]
        public void ComputeUtilityBarY_ClearsBottomEdgeAt1080p()
        {
            float barY = FloodHudObjectiveHelper.ComputeUtilityBarY(1080f);
            Assert.True(barY <= 990f, $"Expected utility bar Y <= 990f at 1080p, got {barY}.");
            Assert.Equal(988f, barY, precision: 3);
        }

        // =================================================================
        // 6. Mono.Cecil 0.11.6 Static Wiring Audit on ValheimFlood.dll
        // =================================================================

        [Fact]
        public void CompiledModAssembly_WiresShipwrightChassisHudUtilityBarAndZeroPrimitivesOutsideWater()
        {
            var (modPath, managedDir) = HookCheckTests.LocateArtifacts();
            using var resolver = new DefaultAssemblyResolver();
            resolver.AddSearchDirectory(managedDir);
            resolver.AddSearchDirectory(Path.GetDirectoryName(modPath)!);

            using var modAssembly = AssemblyDefinition.ReadAssembly(
                modPath,
                new ReaderParameters { AssemblyResolver = resolver, ReadSymbols = false });

            // 6a. DrakkarShipEngine wiring checks
            TypeDefinition? drakkarType = modAssembly.MainModule.GetType("ValheimFlood.Combat.DrakkarShipEngine");
            Assert.NotNull(drakkarType);

            MethodDefinition? ignoreCollision = drakkarType!.Methods
                .FirstOrDefault(m => m.Name == "IgnoreCollisionWithShip");
            Assert.NotNull(ignoreCollision);
            Assert.True(ignoreCollision!.HasBody);
            Assert.Contains(
                ignoreCollision.Body.Instructions,
                i => i.Operand is MethodReference mr &&
                     mr.DeclaringType.Name == "Physics" &&
                     mr.Name == "IgnoreCollision");

            Assert.Contains(drakkarType.Methods, m => m.Name == "ComputeCustomRaftLocalAnchorOffset");
            Assert.Contains(drakkarType.Methods, m => m.Name == "GetShipwrightHullCost");
            Assert.Contains(drakkarType.Methods, m => m.Name == "GetShipwrightMountCost");
            Assert.Contains(drakkarType.Methods, m => m.Name == "AttachCustomRaftToSailingChassisServer");
            Assert.Contains(drakkarType.Methods, m => m.Name == "SpawnOrUpgradeCoastalShipwrightHullServer");
            Assert.Contains(drakkarType.Methods, m => m.Name == "AddCoastalShipwrightMountServer");

            // 6b. FloodHudOverlay.ComputeUtilityBarY -> FloodHudObjectiveHelper.ComputeUtilityBarY
            TypeDefinition? hudOverlayType = modAssembly.MainModule.GetType("ValheimFlood.UI.FloodHudOverlay");
            Assert.NotNull(hudOverlayType);

            MethodDefinition? hudUtilityBarY = hudOverlayType!.Methods
                .FirstOrDefault(m => m.Name == "ComputeUtilityBarY");
            Assert.NotNull(hudUtilityBarY);
            Assert.True(hudUtilityBarY!.HasBody);
            Assert.Contains(
                hudUtilityBarY.Body.Instructions,
                i => i.Operand is MethodReference mr &&
                     mr.DeclaringType.Name == "FloodHudObjectiveHelper" &&
                     mr.Name == "ComputeUtilityBarY");

            // 6c. Zero GameObject.CreatePrimitive outside DynamicWaterController (sky water quad only)
            var forbiddenPrimitiveCallers = new List<string>();
            foreach (TypeDefinition type in EnumerateAllTypes(modAssembly.MainModule.Types))
            {
                TypeDefinition outermost = GetOutermostType(type);
                foreach (MethodDefinition method in type.Methods)
                {
                    if (!method.HasBody)
                    {
                        continue;
                    }

                    bool callsCreatePrimitive = method.Body.Instructions.Any(i =>
                        i.Operand is MethodReference mr &&
                        mr.DeclaringType.Name == "GameObject" &&
                        mr.Name == "CreatePrimitive");

                    if (callsCreatePrimitive &&
                        !string.Equals(outermost.FullName, "ValheimFlood.Arena.DynamicWaterController", StringComparison.Ordinal))
                    {
                        forbiddenPrimitiveCallers.Add($"{outermost.FullName}::{type.Name}.{method.Name}");
                    }
                }
            }

            Assert.True(
                forbiddenPrimitiveCallers.Count == 0,
                "Found forbidden GameObject.CreatePrimitive calls outside DynamicWaterController " +
                "(must not appear in FloodBasinManager, FloodBotController, VikingVisualCloneFactory, or any other type): " +
                string.Join(", ", forbiddenPrimitiveCallers));
        }

        [Fact]
        public void CompiledModAssembly_WiresFix2FloodScaffoldDropCollisionIgnoreToastCalcHeightAndRadarBiomeSuppression()
        {
            var (modPath, managedDir) = HookCheckTests.LocateArtifacts();
            using var resolver = new DefaultAssemblyResolver();
            resolver.AddSearchDirectory(managedDir);
            resolver.AddSearchDirectory(Path.GetDirectoryName(modPath)!);

            using var modAssembly = AssemblyDefinition.ReadAssembly(
                modPath,
                new ReaderParameters { AssemblyResolver = resolver, ReadSymbols = false });

            TypeDefinition? basinType = modAssembly.MainModule.GetType("ValheimFlood.Arena.FloodBasinManager");
            TypeDefinition? drakkarType = modAssembly.MainModule.GetType("ValheimFlood.Combat.DrakkarShipEngine");
            TypeDefinition? hudType = modAssembly.MainModule.GetType("ValheimFlood.UI.FloodHudOverlay");
            TypeDefinition? radarType = modAssembly.MainModule.GetType("ValheimFlood.UI.FloodTacticalRadar");

            Assert.NotNull(basinType);
            Assert.NotNull(drakkarType);
            Assert.NotNull(hudType);
            Assert.NotNull(radarType);

            // 1. FloodBasinManager exposes DropTeamDryDockScaffoldServer(int)
            Assert.Contains(basinType!.Methods, m => m.Name == "DropTeamDryDockScaffoldServer" && m.Parameters.Count == 1);

            // 2. DrakkarShipEngine.SpawnOrUpgradeCoastalShipwrightHullServer drops team dry-dock scaffold & clears loose raft pieces
            MethodDefinition? spawnHull = drakkarType!.Methods.FirstOrDefault(m => m.Name == "SpawnOrUpgradeCoastalShipwrightHullServer");
            Assert.NotNull(spawnHull);
            Assert.Contains(
                spawnHull!.Body.Instructions,
                i => i.Operand is MethodReference mr && mr.Name == "DropTeamDryDockScaffoldServer");
            Assert.Contains(
                spawnHull.Body.Instructions,
                i => i.Operand is MethodReference mr && mr.Name == "ClearTeamLooseRaftPiecesServer");

            // 3. DrakkarShipEngine mount nested classes track bool CollisionIgnored
            string[] mountTypes = { "MountedCatapult", "MountedPowderKeg", "MountedDeckPiece", "AnchoredCustomRaftPiece", "ClientCachedMount" };
            foreach (string nestedName in mountTypes)
            {
                TypeDefinition? nested = drakkarType.NestedTypes.FirstOrDefault(t => t.Name == nestedName);
                Assert.NotNull(nested);
                Assert.Contains(nested!.Fields, f => f.Name == "CollisionIgnored" && f.FieldType.FullName == "System.Boolean");
            }

            // 4. FloodHudOverlay.OnGuiDraw suppresses HUD when Menu.IsVisible() and dynamically sizes toasts via GUIStyle.CalcHeight
            MethodDefinition? onGuiDraw = hudType!.Methods.FirstOrDefault(m => m.Name == "OnGuiDraw");
            Assert.NotNull(onGuiDraw);
            Assert.Contains(
                onGuiDraw!.Body.Instructions,
                i => i.Operand is MethodReference mr && mr.DeclaringType.Name == "Menu" && mr.Name == "IsVisible");
            Assert.Contains(
                onGuiDraw.Body.Instructions,
                i => i.Operand is MethodReference mr && mr.DeclaringType.Name == "GUIStyle" && mr.Name == "CalcHeight");

            // 5. FloodTacticalRadar suppresses and restores Minimap.m_biomeNameSmall
            var radarFields = radarType!.Methods
                .Where(m => m.HasBody)
                .SelectMany(m => m.Body.Instructions)
                .Select(i => i.Operand)
                .OfType<FieldReference>()
                .Select(fr => fr.Name)
                .ToHashSet(StringComparer.Ordinal);
            Assert.Contains("m_biomeNameSmall", radarFields);
        }

        private static IEnumerable<TypeDefinition> EnumerateAllTypes(IEnumerable<TypeDefinition> types)
        {
            foreach (TypeDefinition type in types)
            {
                yield return type;
                if (type.HasNestedTypes)
                {
                    foreach (TypeDefinition nested in EnumerateAllTypes(type.NestedTypes))
                    {
                        yield return nested;
                    }
                }
            }
        }

        private static TypeDefinition GetOutermostType(TypeDefinition type)
        {
            TypeDefinition current = type;
            while (current.DeclaringType != null)
            {
                current = current.DeclaringType;
            }

            return current;
        }
    }
}
