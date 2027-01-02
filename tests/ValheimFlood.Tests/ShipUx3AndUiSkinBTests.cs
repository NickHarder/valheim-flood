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
            Assert.Equal(0.69f, FloodShipwrightMath.CustomRaftBaseLiftY, precision: 4);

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
            Assert.Equal(2.69f, ly, precision: 4);
            Assert.Equal(2.0f, lz, precision: 4);

            // Lowest piece sitting directly at minPieceY lifts cleanly by CustomRaftBaseLiftY (0.69m = 0.35m + 0.34m)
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
            Assert.Equal(0.69f, baseLy, precision: 4);
            Assert.Equal(0.0f, baseLz, precision: 4);
        }

        [Fact]
        public void ShipwrightHullDisplayNameAndHudBuoyancyStatus_FormatsOwnedHullInsteadOfNoRaftYet()
        {
            Assert.True(FloodShipwrightMath.TryGetShipwrightHullDisplayName(FloodShipClass.Karve, out string karve));
            Assert.Equal("Karve", karve);

            Assert.True(FloodShipwrightMath.TryGetShipwrightHullDisplayName(FloodShipClass.Longship, out string longship));
            Assert.Equal("War Longship", longship);

            Assert.True(FloodShipwrightMath.TryGetShipwrightHullDisplayName(FloodShipClass.Drakkar, out string drakkar));
            Assert.Equal("Ashlands Drakkar", drakkar);

            Assert.False(FloodShipwrightMath.TryGetShipwrightHullDisplayName(FloodShipClass.Raft, out string raftName));
            Assert.Equal(string.Empty, raftName);

            Assert.Equal(
                "War Longship (Seaworthy)",
                FloodHudObjectiveHelper.FormatFloodBuoyancyStatus(0, 0, false, "War Longship"));
            Assert.Equal(
                "Karve (Seaworthy)",
                FloodHudObjectiveHelper.FormatFloodBuoyancyStatus(0, 0, false, "Karve"));
            Assert.Equal(
                "Ashlands Drakkar (Seaworthy)",
                FloodHudObjectiveHelper.FormatFloodBuoyancyStatus(0, 0, false, "Ashlands Drakkar"));
            Assert.Equal(
                "No Raft Yet",
                FloodHudObjectiveHelper.FormatFloodBuoyancyStatus(0, 0, false, string.Empty));
            Assert.Equal(
                "Seaworthy (+13)",
                FloodHudObjectiveHelper.FormatFloodBuoyancyStatus(6, 125, true, string.Empty));
            Assert.Equal(
                "Seaworthy (+21)",
                FloodHudObjectiveHelper.FormatFloodBuoyancyStatus(6, 205, true, string.Empty));
            Assert.Equal(
                "Sinking (-3)",
                FloodHudObjectiveHelper.FormatFloodBuoyancyStatus(4, -30, false, string.Empty));
        }

        [Fact]
        public void ResolveDeepOffshorePosition_MovesShallowBeachRivalSpawnIntoDeepWater()
        {
            // Harbor center at (0, 0) is deep water (22.0m -> 8.0m depth), sloping up to shallow beach (29.2m) for x >= 14
            float SampleSlopingBeach(float x, float z)
            {
                if (x >= 14f) return 29.2f; // shallow 0.8m beach sand
                if (x >= 8f) return 27.6f;  // 2.4m too shallow (< 3.0m)
                return 23.5f;               // 6.5m deep offshore water
            }

            // Shallow rival bay at (22, 22) must shift into >= 3.0m deep water (terrainY <= 27.0m across 6m hull ring)
            bool shifted = CoastalHarborMath.ResolveDeepOffshorePosition(
                candidateX: 22f,
                candidateZ: 22f,
                harborCenterX: 0f,
                harborCenterZ: 0f,
                sampleTerrainHeight: SampleSlopingBeach,
                minWaterDepthMeters: CoastalHarborMath.MinRivalBoatWaterDepthMeters,
                out float rx,
                out float rz);

            Assert.True(shifted);
            Assert.True(SampleSlopingBeach(rx, rz) <= 27.0f, $"Resolved center ({rx}, {rz}) must have >= 3.0m water depth.");
            Assert.True(SampleSlopingBeach(rx + 6f, rz) <= 27.0f, $"Resolved +X hull edge ({rx + 6f}, {rz}) must have >= 3.0m water depth.");
            Assert.True(SampleSlopingBeach(rx - 6f, rz) <= 27.0f, $"Resolved -X hull edge ({rx - 6f}, {rz}) must have >= 3.0m water depth.");

            // Already-deep bay at (-22, -22) stays untouched
            bool deepShifted = CoastalHarborMath.ResolveDeepOffshorePosition(
                candidateX: -22f,
                candidateZ: -22f,
                harborCenterX: 0f,
                harborCenterZ: 0f,
                sampleTerrainHeight: SampleSlopingBeach,
                minWaterDepthMeters: CoastalHarborMath.MinRivalBoatWaterDepthMeters,
                out float ux,
                out float uz);

            Assert.False(deepShifted);
            Assert.Equal(-22f, ux, precision: 3);
            Assert.Equal(-22f, uz, precision: 3);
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

            // 5. FloodTacticalRadar suppresses and restores Minimap.m_biomeNameSmall, m_pinRootSmall, and m_pinNameRootSmall
            var radarFields = radarType!.Methods
                .Where(m => m.HasBody)
                .SelectMany(m => m.Body.Instructions)
                .Select(i => i.Operand)
                .OfType<FieldReference>()
                .Select(fr => fr.Name)
                .ToHashSet(StringComparer.Ordinal);
            Assert.Contains("m_biomeNameSmall", radarFields);
            Assert.Contains("m_pinRootSmall", radarFields);
            Assert.Contains("m_pinNameRootSmall", radarFields);
        }

        [Fact]
        public void CompiledModAssembly_WiresOverhaulFloodDragonProwHudSyncAndHarborCleanup()
        {
            string repoRoot = HookCheckTests.FindRepoRoot();
            var (modPath, managedDir) = HookCheckTests.LocateArtifacts();
            using var resolver = new DefaultAssemblyResolver();
            resolver.AddSearchDirectory(managedDir);
            resolver.AddSearchDirectory(Path.GetDirectoryName(modPath)!);

            using var modAssembly = AssemblyDefinition.ReadAssembly(
                modPath,
                new ReaderParameters { AssemblyResolver = resolver, ReadSymbols = false });

            // 1. All 28 custom 3D model assets (7 models x 4 files) embedded verbatim in ValheimFlood.dll
            var embeddedResources = modAssembly.MainModule.Resources
                .OfType<EmbeddedResource>()
                .ToList();

            var expectedObjCounts = new Dictionary<string, (int Verts, int Faces)>(StringComparer.OrdinalIgnoreCase)
            {
                ["flood_dragon_prow.obj"] = (1062, 1856),
                ["flood_viking_barge_hull.obj"] = (1438, 2404),
                ["flood_viking_square_sail.obj"] = (698, 1324),
                ["flood_deck_ballista.obj"] = (648, 1156),
                ["flood_runic_ward_pylon.obj"] = (450, 848),
                ["flood_barrel_pontoon_cluster.obj"] = (1042, 1760),
                ["flood_painted_gunwale_shield.obj"] = (342, 632)
            };

            string[] modelBases =
            {
                "flood_dragon_prow",
                "flood_viking_barge_hull",
                "flood_viking_square_sail",
                "flood_deck_ballista",
                "flood_runic_ward_pylon",
                "flood_barrel_pontoon_cluster",
                "flood_painted_gunwale_shield"
            };

            var requiredAssets = new List<string>(28);
            foreach (string modelBase in modelBases)
            {
                requiredAssets.Add($"{modelBase}.obj");
                requiredAssets.Add($"{modelBase}_albedo.png");
                requiredAssets.Add($"{modelBase}_normal.png");
                requiredAssets.Add($"{modelBase}_emission.png");
            }

            Assert.Equal(28, requiredAssets.Count);

            foreach (string fileName in requiredAssets)
            {
                string suffix = $".Assets.CustomModels.{fileName}";
                EmbeddedResource? res = embeddedResources.FirstOrDefault(r =>
                    r.Name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
                Assert.True(
                    res != null,
                    $"ValheimFlood.dll missing EmbeddedResource ending with '{suffix}'.");

                byte[] embeddedBytes = res!.GetResourceData();
                string diskPath = Path.Combine(repoRoot, "src", "ValheimFlood", "Assets", "CustomModels", fileName);
                Assert.True(File.Exists(diskPath), $"Missing asset on disk: {diskPath}");
                Assert.Equal(File.ReadAllBytes(diskPath), embeddedBytes);

                if (expectedObjCounts.TryGetValue(fileName, out var expectedCounts))
                {
                    string objText = System.Text.Encoding.UTF8.GetString(embeddedBytes);
                    int vCount = objText.Split('\n').Count(l => l.StartsWith("v ", StringComparison.Ordinal));
                    int fCount = objText.Split('\n').Count(l => l.StartsWith("f ", StringComparison.Ordinal));
                    Assert.Equal(expectedCounts.Verts, vCount);
                    Assert.Equal(expectedCounts.Faces, fCount);
                }
            }

            // 2. FloodCustomModelBuilder exists, gates on GUIManager.IsHeadless, uses HideFlags,
            //    RecalculateBounds/Tangents, wood_pole_log_4 / stone_wall_2x1, and exposes all 7 model builders + chassis masking
            TypeDefinition? prowBuilder = modAssembly.MainModule.GetType("ValheimFlood.Combat.FloodCustomModelBuilder");
            Assert.NotNull(prowBuilder);

            Assert.Contains(prowBuilder!.Methods, m => m.Name == "CreateDragonProwInstance");
            Assert.Contains(prowBuilder.Methods, m => m.Name == "CreateVikingBargeHullInstance");
            Assert.Contains(prowBuilder.Methods, m => m.Name == "CreateVikingSquareSailInstance");
            Assert.Contains(prowBuilder.Methods, m => m.Name == "CreateDeckBallistaInstance");
            Assert.Contains(prowBuilder.Methods, m => m.Name == "CreateRunicWardPylonInstance");
            Assert.Contains(prowBuilder.Methods, m => m.Name == "CreateBarrelPontoonClusterInstance");
            Assert.Contains(prowBuilder.Methods, m => m.Name == "CreatePaintedGunwaleShieldInstance");
            Assert.Contains(prowBuilder.Methods, m => m.Name == "HideVanillaRaftChassisRenderers");
            Assert.Contains(prowBuilder.Methods, m => m.Name == "Dispose");

            var builderMethodCalls = prowBuilder.Methods
                .Where(m => m.HasBody)
                .SelectMany(m => m.Body.Instructions)
                .Select(i => i.Operand)
                .OfType<MethodReference>()
                .Select(mr => mr.Name)
                .ToHashSet(StringComparer.Ordinal);

            var builderStringLiterals = prowBuilder.Methods
                .Where(m => m.HasBody)
                .SelectMany(m => m.Body.Instructions)
                .Where(i => i.Operand is string)
                .Select(i => (string)i.Operand)
                .ToHashSet(StringComparer.Ordinal);

            Assert.Contains("IsHeadless", builderMethodCalls);
            Assert.Contains("set_hideFlags", builderMethodCalls);
            Assert.Contains("RecalculateBounds", builderMethodCalls);
            Assert.Contains("RecalculateTangents", builderMethodCalls);
            Assert.Contains("LoadImage", builderMethodCalls);
            Assert.Contains("wood_pole_log_4", builderStringLiterals);
            Assert.Contains("stone_wall_2x1", builderStringLiterals);
            Assert.Contains("_BumpMap", builderStringLiterals);
            Assert.Contains("_EmissionMap", builderStringLiterals);
            Assert.Contains("_EMISSION", builderStringLiterals);

            // 3. DrakkarShipEngine exposes TryGetTeamShipwrightHullDisplayName, mounts Viking barge hull,
            //    billowing square sail, deck ballista, runic ward pylon, and gunwale round shields
            TypeDefinition? drakkarType = modAssembly.MainModule.GetType("ValheimFlood.Combat.DrakkarShipEngine");
            Assert.NotNull(drakkarType);
            Assert.Contains(drakkarType!.Methods, m => m.Name == "TryGetTeamShipwrightHullDisplayName" && m.Parameters.Count == 2);

            var drakkarCalls = drakkarType.Methods
                .Where(m => m.HasBody)
                .SelectMany(m => m.Body.Instructions)
                .Select(i => i.Operand)
                .OfType<MethodReference>()
                .Select(mr => mr.Name)
                .ToHashSet(StringComparer.Ordinal);

            var drakkarStrings = drakkarType.Methods
                .Where(m => m.HasBody)
                .SelectMany(m => m.Body.Instructions)
                .Where(i => i.Operand is string)
                .Select(i => (string)i.Operand)
                .ToHashSet(StringComparer.Ordinal);

            Assert.Contains("EnsureVikingBargeHullMountedOnShip", drakkarCalls);
            Assert.Contains("EnsureVikingSquareSailMountedOnShip", drakkarCalls);
            Assert.Contains("EnsureDeckBallistaMountedOnShip", drakkarCalls);
            Assert.Contains("EnsureRunicWardPylonMountedOnShip", drakkarCalls);
            Assert.Contains("EnsureGunwaleShieldsMountedOnShip", drakkarCalls);
            Assert.Contains("CreatePaintedGunwaleShieldInstance", drakkarCalls);
            Assert.Contains("HideVanillaRaftChassisRenderers", drakkarCalls);
            Assert.Contains("HideVanillaShieldGeneratorVisualsForWard", drakkarCalls);
            Assert.Contains("EnsureBarrelPontoonVisualOnPiece", drakkarCalls);

            // 4. FloodHudOverlay queries DrakkarShipEngine.TryGetTeamShipwrightHullDisplayName and guards dry-deck ship standing
            TypeDefinition? hudType = modAssembly.MainModule.GetType("ValheimFlood.UI.FloodHudOverlay");
            Assert.NotNull(hudType);
            Assert.Contains(
                hudType!.Methods.Where(m => m.HasBody).SelectMany(m => m.Body.Instructions),
                i => i.Operand is MethodReference mr && mr.Name == "TryGetTeamShipwrightHullDisplayName");
            Assert.Contains(
                hudType.Methods.Where(m => m.HasBody).SelectMany(m => m.Body.Instructions),
                i => i.Operand is MethodReference mr && mr.Name == "GetStandingOnShip");

            // 5. FloodBasinManager exposes ResolveDeepOffshoreWaterPosition, ShouldSkipCoastalBlueprintPiece(string, float), and mounts harbor pier dragon prow
            TypeDefinition? basinType = modAssembly.MainModule.GetType("ValheimFlood.Arena.FloodBasinManager");
            Assert.NotNull(basinType);
            Assert.Contains(basinType!.Methods, m => m.Name == "ResolveDeepOffshoreWaterPosition");
            Assert.Contains(
                basinType.Methods,
                m => m.Name == "ShouldSkipCoastalBlueprintPiece" &&
                     m.Parameters.Count == 2 &&
                     m.Parameters[0].ParameterType.FullName == "System.String" &&
                     m.Parameters[1].ParameterType.FullName == "System.Single");
            Assert.Contains(
                basinType.Methods.Where(m => m.HasBody).SelectMany(m => m.Body.Instructions),
                i => i.Operand is MethodReference mr && mr.Name == "CreateHarborPierDragonProw");

            // 6. FloodStateMachine exposes GrantBonusGoldForTestingServer(int) and suppresses MessageHud.QueueUnlockMsg during active rounds
            TypeDefinition? stateMachineType = modAssembly.MainModule.GetType("ValheimFlood.Match.FloodStateMachine");
            Assert.NotNull(stateMachineType);

            MethodDefinition? grantGoldMethod = stateMachineType!.Methods.FirstOrDefault(m =>
                m.Name == "GrantBonusGoldForTestingServer" &&
                m.IsPublic &&
                m.IsStatic &&
                m.Parameters.Count == 1 &&
                m.Parameters[0].ParameterType.FullName == "System.Int32");
            Assert.NotNull(grantGoldMethod);
            Assert.Contains(
                grantGoldMethod!.Body.Instructions,
                i => i.Operand is MethodReference mr && mr.Name == "RefundBuildPiece");
            Assert.Contains(
                grantGoldMethod.Body.Instructions,
                i => i.Operand is MethodReference mr && mr.Name == "BroadcastSingleEconomyServer");

            TypeDefinition? unlockPatchType = stateMachineType.NestedTypes.FirstOrDefault(t => t.Name == "UnlockPopupSuppressionPatch");
            Assert.NotNull(unlockPatchType);
            Assert.Contains(unlockPatchType!.Methods, m => m.Name == "MessageHud_QueueUnlockMsg_Prefix");

            // 7. MeadhallBasin.blueprint no longer has stray open-water north darkwood_gate at (0, 4, 36)
            string meadhallPath = Path.Combine(repoRoot, "src", "ValheimFlood", "Arena", "DefaultArenas", "MeadhallBasin.blueprint");
            string meadhallRaw = File.ReadAllText(meadhallPath);
            Assert.DoesNotContain("darkwood_gate;Building;0;4;36;", meadhallRaw, StringComparison.Ordinal);
        }

        [Theory]
        [InlineData("stone_floor", 25.5f, true)]
        [InlineData("stone_floor_2x2", 30.0f, true)]
        [InlineData("stone_pillar", 26.5f, true)]
        [InlineData("stone_pillar", 30.5f, true)]
        [InlineData("stone_wall_4x2", 27.5f, true)]
        [InlineData("stone_wall_2x1", 35.4f, true)]
        [InlineData("stone_arch", 31.0f, true)]
        [InlineData("stone_pillar", 35.5f, false)]
        [InlineData("stone_wall_4x2", 36.0f, false)]
        [InlineData("stone_floor", 36.0f, false)]
        [InlineData("darkwood_gate", 37.0f, true)]
        [InlineData("wood_door", 35.0f, true)]
        [InlineData("wood_floor", 32.2f, false)]
        [InlineData("wood_floor", 25.5f, true)]
        [InlineData("wood_pole_log_4", 26.0f, false)]
        [InlineData("piece_walltorch", 32.5f, false)]
        public void ShouldSkipCoastalBlueprintPiece_SkipsSubmergedStoneRuinsAndGatesOnly(
            string prefabName,
            float worldY,
            bool expectedSkip)
        {
            Assert.Equal(35.5f, CoastalHarborMath.CoastalSubmergedStoneMaxY, precision: 3);
            Assert.Equal(expectedSkip, CoastalHarborMath.ShouldSkipCoastalBlueprintPiece(prefabName, worldY));
        }

        // =================================================================
        // 7. GMod Barrel-Raft Catalog, Multi-Round Trade-In, New OBJ Parse & Exterior Shields
        // =================================================================

        [Fact]
        public void FloodCatalog_IncludesBarrelPontoonAndCargoCrateWithoutBreakingOriginalEntries()
        {
            Assert.True(FloodCatalog.AllRaftPieces.Count >= 11);
            Assert.Equal("wood_floor", FloodCatalog.AllRaftPieces[0].PrefabName);
            Assert.Equal("piece_turret", FloodCatalog.AllRaftPieces[8].PrefabName);

            Assert.True(FloodCatalog.TryGetRaftPiece("fermenter", out RaftPieceSpec barrel));
            Assert.Equal("Mead-Barrel Float Pontoon", barrel.DisplayName);
            Assert.Equal(35, barrel.CostGold);
            Assert.Equal(320f, barrel.MaxHp, precision: 3);
            Assert.Equal(5.0f, barrel.BuoyancyScore, precision: 3);
            Assert.Equal(0.8f, barrel.WeightScore, precision: 3);
            Assert.True(barrel.IsHullFoundation);
            Assert.Equal(1.45f, barrel.TouchRadius, precision: 3);

            Assert.True(FloodCatalog.TryGetRaftPiece("piece_chest_wood", out RaftPieceSpec crate));
            Assert.Equal("Cargo Supply Crate Bulwark", crate.DisplayName);
            Assert.Equal(25, crate.CostGold);
            Assert.Equal(240f, crate.MaxHp, precision: 3);
            Assert.Equal(1.5f, crate.BuoyancyScore, precision: 3);
            Assert.Equal(0.7f, crate.WeightScore, precision: 3);
            Assert.False(crate.IsHullFoundation);
            Assert.Equal(1.20f, crate.TouchRadius, precision: 3);
        }

        [Fact]
        public void MultiRoundCarryoverSnapshot_AndEffectiveHullUpgradeCost_Applies100PercentTradeInMath()
        {
            var survivingNodes = new List<RaftNode>
            {
                new RaftNode { PieceId = 1, TeamId = 1, PrefabName = "fermenter", PosX = 10f, PosY = 32.2f, PosZ = 10f, MaxHp = 320f, CurrentHp = 320f },
                new RaftNode { PieceId = 2, TeamId = 1, PrefabName = "fermenter", PosX = 12f, PosY = 32.2f, PosZ = 10f, MaxHp = 320f, CurrentHp = 180f },
                new RaftNode { PieceId = 3, TeamId = 1, PrefabName = "piece_chest_wood", PosX = 11f, PosY = 33.2f, PosZ = 11f, MaxHp = 240f, CurrentHp = 240f },
                new RaftNode { PieceId = 4, TeamId = 1, PrefabName = "wood_floor", PosX = 11f, PosY = 32.2f, PosZ = 12f, MaxHp = 250f, CurrentHp = 0f } // destroyed
            };

            // 35 + 35 + 25 = 95g surviving trade-in (destroyed wood_floor excluded)
            Assert.Equal(95, FloodShipwrightMath.ComputeTeamRaftTradeInGold(survivingNodes));

            RaftCarryoverSnapshot snap = RaftCarryoverSnapshot.Capture(
                teamId: 1,
                survivingNodes: survivingNodes,
                anchorX: 11f,
                anchorY: 32.2f,
                anchorZ: 10.5f,
                hasShipwrightHull: false,
                survivingHullClass: FloodShipClass.Raft);

            Assert.Equal(1, snap.TeamId);
            Assert.False(snap.HasShipwrightHull);
            Assert.Equal(3, snap.SurvivingPieces.Count);
            Assert.Equal(95, snap.SurvivingRaftTradeInGold);
            Assert.Equal(95, snap.ComputeTotalTradeInGold());
            Assert.Equal(-1f, snap.SurvivingPieces[0].LocalOffsetX, precision: 3);
            Assert.Equal(0f, snap.SurvivingPieces[0].LocalOffsetY, precision: 3);
            Assert.Equal(1.0f, snap.SurvivingPieces[2].LocalOffsetY, precision: 3);

            // Effective Shipwright upgrade pricing with 100% trade-in credit (base GetShipwrightHullCost untouched)
            Assert.Equal(180, FloodShipwrightMath.GetShipwrightHullCost(FloodShipClass.Karve));
            Assert.Equal(85, FloodShipwrightMath.ComputeEffectiveHullUpgradeCost(FloodShipClass.Karve, 95));
            Assert.Equal(0, FloodShipwrightMath.ComputeEffectiveHullUpgradeCost(FloodShipClass.Karve, 180));
            Assert.Equal(0, FloodShipwrightMath.ComputeEffectiveHullUpgradeCost(FloodShipClass.Karve, 300));
            Assert.Equal(245, FloodShipwrightMath.ComputeEffectiveHullUpgradeCost(FloodShipClass.Longship, 95));
            Assert.Equal(425, FloodShipwrightMath.ComputeEffectiveHullUpgradeCost(FloodShipClass.Drakkar, 95));
            Assert.Equal(180, FloodShipwrightMath.ComputeEffectiveHullUpgradeCost(FloodShipClass.Karve, -50));
            Assert.Equal(0, FloodShipwrightMath.ComputeEffectiveHullUpgradeCost(FloodShipClass.Raft, 95));

            // Surviving Shipwright hull carries over directly
            RaftCarryoverSnapshot hullSnap = RaftCarryoverSnapshot.Capture(
                teamId: 2,
                survivingNodes: survivingNodes,
                anchorX: 0f,
                anchorY: 0f,
                anchorZ: 0f,
                hasShipwrightHull: true,
                survivingHullClass: FloodShipClass.Longship);
            Assert.True(hullSnap.HasShipwrightHull);
            Assert.Equal(FloodShipClass.Longship, hullSnap.SurvivingHullClass);
            Assert.Empty(hullSnap.SurvivingPieces);
        }

        [Fact]
        public void ExteriorGunwaleShieldPlacements_Mount12ShieldsOutsideLongshipHullSheer()
        {
            ExteriorGunwaleShieldPlacement[] longshipShields =
                FloodShipwrightMath.GetExteriorGunwaleShieldPlacements(FloodShipClass.Longship);

            Assert.Equal(12, longshipShields.Length);
            Assert.Equal(6, longshipShields.Count(s => s.IsStarboard && s.LocalX > 0f));
            Assert.Equal(6, longshipShields.Count(s => !s.IsStarboard && s.LocalX < 0f));

            float[] expectedLongshipX = { 1.72f, 2.06f, 2.20f, 2.20f, 2.06f, 1.74f };
            for (int i = 0; i < 6; i++)
            {
                Assert.Equal(expectedLongshipX[i], longshipShields[i].LocalX, precision: 3);
                Assert.Equal(-expectedLongshipX[i], longshipShields[i + 6].LocalX, precision: 3);
            }

            foreach (ExteriorGunwaleShieldPlacement shield in longshipShields)
            {
                Assert.True(
                    Math.Abs(shield.LocalX) >= 1.70f,
                    $"Longship exterior shield |localX| must be >= 1.70f, got {shield.LocalX}.");
                Assert.Equal(1.32f, shield.LocalY, precision: 3);
                Assert.InRange(shield.LocalZ, -4.01f, 3.61f);
                Assert.Contains(shield.RollDeg, new[] { 0f, 90f, 180f, 270f });
            }

            ExteriorGunwaleShieldPlacement[] karveShields =
                FloodShipwrightMath.GetExteriorGunwaleShieldPlacements(FloodShipClass.Karve);
            Assert.Equal(8, karveShields.Length);
            Assert.Equal(4, karveShields.Count(s => s.IsStarboard));
            Assert.Equal(4, karveShields.Count(s => !s.IsStarboard));
            foreach (ExteriorGunwaleShieldPlacement shield in karveShields)
            {
                Assert.True(Math.Abs(shield.LocalX) >= 1.35f);
                Assert.Equal(1.04f, shield.LocalY, precision: 3);
            }
        }

        [Fact]
        public void CompiledModAssembly_WiresRound2ShipVisualFixesForRaftWardDomeAndHarborChannel()
        {
            var (modPath, managedDir) = HookCheckTests.LocateArtifacts();
            using var resolver = new DefaultAssemblyResolver();
            resolver.AddSearchDirectory(managedDir);
            resolver.AddSearchDirectory(Path.GetDirectoryName(modPath)!);

            using var modAssembly = AssemblyDefinition.ReadAssembly(
                modPath,
                new ReaderParameters { AssemblyResolver = resolver, ReadSymbols = false });

            // DEF-08B: Crystal-clear glassy Fresnel ward dome (reduced radius 2.35f + procedural Texture2D + back-face culling)
            TypeDefinition? builderType = modAssembly.MainModule.GetType("ValheimFlood.Combat.FloodCustomModelBuilder");
            Assert.NotNull(builderType);
            FieldDefinition? radiusField = builderType!.Fields.FirstOrDefault(f => f.Name == "RunicWardDomeRadius");
            Assert.NotNull(radiusField);
            Assert.Equal(2.35f, Convert.ToSingle(radiusField!.Constant), precision: 3);
            Assert.Contains(builderType.Methods, m => m.Name == "GetOrBuildRunicWardDomeTexture");
            Assert.Contains(builderType.Methods, m => m.Name == "IsCleanWaterWakeParticle");

            var builderStrings = builderType.Methods
                .Where(m => m.HasBody)
                .SelectMany(m => m.Body.Instructions)
                .Where(i => i.Operand is string)
                .Select(i => (string)i.Operand)
                .ToHashSet(StringComparer.Ordinal);
            Assert.Contains("_Cull", builderStrings);
            Assert.Contains("_Metallic", builderStrings);
            Assert.Contains("_Glossiness", builderStrings);

            // DEF-08A: ShieldDomeImageEffect.SetShieldData + ShieldGenerator.UpdateShield suppression + m_shieldDome deactivation
            TypeDefinition? drakkarType = modAssembly.MainModule.GetType("ValheimFlood.Combat.DrakkarShipEngine");
            Assert.NotNull(drakkarType);
            Assert.Contains(drakkarType!.Methods, m => m.Name == "ShieldDomeImageEffect_SetShieldData_Prefix");
            Assert.Contains(drakkarType.Methods, m => m.Name == "ShieldGenerator_UpdateShield_Postfix");

            var drakkarFields = drakkarType.Methods
                .Where(m => m.HasBody)
                .SelectMany(m => m.Body.Instructions)
                .Select(i => i.Operand)
                .OfType<FieldReference>()
                .Select(fr => fr.Name)
                .ToHashSet(StringComparer.Ordinal);
            Assert.Contains("m_shieldDome", drakkarFields);
            Assert.Contains("m_shieldDomeEffect", drakkarFields);

            var drakkarCalls = drakkarType.Methods
                .Where(m => m.HasBody)
                .SelectMany(m => m.Body.Instructions)
                .Select(i => i.Operand)
                .OfType<MethodReference>()
                .Select(mr => mr.Name)
                .ToHashSet(StringComparer.Ordinal);
            Assert.Contains("RemoveShield", drakkarCalls);

            // DEF-07D: No stray open-water HarborOuterPierCornerOffsetsXZ poles in coastal sailing channel
            TypeDefinition? basinType = modAssembly.MainModule.GetType("ValheimFlood.Arena.FloodBasinManager");
            Assert.NotNull(basinType);
            Assert.DoesNotContain(basinType!.Fields, f => f.Name == "HarborOuterPierCornerOffsetsXZ");
        }

        [Theory]
        [InlineData("flood_barrel_pontoon_cluster.obj", 1042, 1760)]
        [InlineData("flood_painted_gunwale_shield.obj", 342, 632)]
        public void NewBlenderCustomModels_EmbeddedAndValidUnityLeftHandedObjGeometry(
            string objFileName,
            int expectedVerts,
            int expectedFaces)
        {
            var (modPath, managedDir) = HookCheckTests.LocateArtifacts();
            using var resolver = new DefaultAssemblyResolver();
            resolver.AddSearchDirectory(managedDir);
            resolver.AddSearchDirectory(Path.GetDirectoryName(modPath)!);

            using var modAssembly = AssemblyDefinition.ReadAssembly(
                modPath,
                new ReaderParameters { AssemblyResolver = resolver, ReadSymbols = false });

            string suffix = $".Assets.CustomModels.{objFileName}";
            EmbeddedResource? res = modAssembly.MainModule.Resources
                .OfType<EmbeddedResource>()
                .FirstOrDefault(r => r.Name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
            Assert.NotNull(res);

            string objText = System.Text.Encoding.UTF8.GetString(res!.GetResourceData());
            int vCount = 0;
            int vtCount = 0;
            int vnCount = 0;
            int fCount = 0;

            foreach (string rawLine in objText.Split('\n'))
            {
                string line = rawLine.Trim();
                if (line.StartsWith("v ", StringComparison.Ordinal))
                {
                    string[] parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                    Assert.True(parts.Length >= 4);
                    Assert.True(float.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float x) && !float.IsNaN(x));
                    Assert.True(float.TryParse(parts[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float y) && !float.IsNaN(y));
                    Assert.True(float.TryParse(parts[3], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float z) && !float.IsNaN(z));
                    vCount++;
                }
                else if (line.StartsWith("vt ", StringComparison.Ordinal))
                {
                    vtCount++;
                }
                else if (line.StartsWith("vn ", StringComparison.Ordinal))
                {
                    vnCount++;
                }
                else if (line.StartsWith("f ", StringComparison.Ordinal))
                {
                    string[] parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                    Assert.True(parts.Length >= 4);
                    for (int i = 1; i < parts.Length; i++)
                    {
                        string vToken = parts[i].Split('/')[0];
                        Assert.True(int.TryParse(vToken, out int idx));
                        Assert.InRange(idx, 1, vCount);
                    }
                    fCount++;
                }
            }

            Assert.Equal(expectedVerts, vCount);
            Assert.Equal(expectedFaces, fCount);
            Assert.True(vtCount > 0, $"{objFileName} must include UV coordinates.");
            Assert.True(vnCount > 0, $"{objFileName} must include vertex normals.");
        }

        [Fact]
        public void CompiledModAssembly_WiresRound9CompassRadarDeckRingDrakkarTorchesAndArmadaHullBar()
        {
            var (modPath, managedDir) = HookCheckTests.LocateArtifacts();
            using var resolver = new DefaultAssemblyResolver();
            resolver.AddSearchDirectory(managedDir);
            resolver.AddSearchDirectory(Path.GetDirectoryName(modPath)!);

            using var modAssembly = AssemblyDefinition.ReadAssembly(
                modPath,
                new ReaderParameters { AssemblyResolver = resolver, ReadSymbols = false });

            // 1. FloodTacticalRadar hides/restores m_windMarker + m_mapSmall square Images, samples WorldGenerator.GetHeight
            TypeDefinition? radarType = modAssembly.MainModule.GetType("ValheimFlood.UI.FloodTacticalRadar");
            Assert.NotNull(radarType);

            var radarFields = radarType!.Methods
                .Where(m => m.HasBody)
                .SelectMany(m => m.Body.Instructions)
                .Select(i => i.Operand)
                .OfType<FieldReference>()
                .Select(fr => fr.Name)
                .ToHashSet(StringComparer.Ordinal);
            Assert.Contains("m_windMarker", radarFields);
            Assert.Contains("m_mapSmall", radarFields);

            var radarCalls = radarType.Methods
                .Where(m => m.HasBody)
                .SelectMany(m => m.Body.Instructions)
                .Select(i => i.Operand)
                .OfType<MethodReference>()
                .Select(mr => mr.Name)
                .ToHashSet(StringComparer.Ordinal);
            Assert.Contains("GetHeight", radarCalls);
            Assert.Contains("set_filterMode", radarCalls);
            Assert.Contains("SuppressSmallMapSquareBackgroundImages", radarCalls);

            // 2. FloodCustomModelBuilder builds & disposes ValheimFlood_RunicWardDeckRing
            TypeDefinition? builderType = modAssembly.MainModule.GetType("ValheimFlood.Combat.FloodCustomModelBuilder");
            Assert.NotNull(builderType);
            FieldDefinition? deckRingConst = builderType!.Fields.FirstOrDefault(f => f.Name == "RunicWardDeckRingObjectName");
            Assert.NotNull(deckRingConst);
            Assert.Equal("ValheimFlood_RunicWardDeckRing", deckRingConst!.Constant as string);
            Assert.Contains(builderType.Methods, m => m.Name == "GetOrBuildRunicWardDeckRingMesh");
            Assert.Contains(builderType.Methods, m => m.Name == "GetOrBuildRunicWardDeckRingTexture");
            Assert.Contains(builderType.Methods, m => m.Name == "GetOrBuildRunicWardDeckRingMaterial");

            // 3. DrakkarShipEngine attaches & cleans up Fore/Aft Drakkar deck cresset torches
            TypeDefinition? drakkarType = modAssembly.MainModule.GetType("ValheimFlood.Combat.DrakkarShipEngine");
            Assert.NotNull(drakkarType);
            FieldDefinition? foreConst = drakkarType!.Fields.FirstOrDefault(f => f.Name == "DrakkarDeckTorchForeObjectName");
            FieldDefinition? aftConst = drakkarType.Fields.FirstOrDefault(f => f.Name == "DrakkarDeckTorchAftObjectName");
            Assert.NotNull(foreConst);
            Assert.NotNull(aftConst);
            Assert.Equal("ValheimFlood_DrakkarDeckTorch_Fore", foreConst!.Constant as string);
            Assert.Equal("ValheimFlood_DrakkarDeckTorch_Aft", aftConst!.Constant as string);
            Assert.Contains(drakkarType.Methods, m => m.Name == "EnsureDrakkarDeckTorchesMountedOnShip");
            Assert.Contains(drakkarType.Methods, m => m.Name == "DestroyDrakkarDeckTorchesOnShip");
            Assert.Contains(drakkarType.Methods, m => m.Name == "DestroyAllDrakkarDeckTorches");

            // 4. FloodHudOverlay renders inline Flagship Hull Integrity bar inside RagnarokArmada top pill
            TypeDefinition? hudType = modAssembly.MainModule.GetType("ValheimFlood.UI.FloodHudOverlay");
            Assert.NotNull(hudType);
            Assert.Contains(hudType!.Methods, m => m.Name == "DrawArmadaFlagshipHullBar");
        }

        [Fact]
        public void Round11ShipAnimationsInteractablesEconomyAndArmadaSwarmTests()
        {
            // 1. RagnarokArmada Team Treasury spendability in FloodEconomyEngine
            var econ = new FloodEconomyEngine();
            econ.InitializeMatch(FloodGameMode.RagnarokArmada, new ValheimFlood.Config.FloodBalanceData { StartingGold = 100 });
            PlayerMatchState viking = econ.RegisterPlayer("Steam_76561198000099991", "Captain Astrid", teamId: 1);
            econ.TeamTreasuries[1] = 300;

            Assert.Equal(100, viking.PersonalGold);
            Assert.Equal(300, econ.GetTeamGold(1));

            // Purchase 220g Huntsman Bow: drains 100g PersonalGold first, then 120g from TeamTreasury -> 180g remaining
            Assert.True(econ.TryPurchaseShopItem(viking.PeerId, "bow_huntsman", out ShopItemSpec bow, out _));
            Assert.Equal(220, bow.CostGold);
            Assert.Equal(0, viking.PersonalGold);
            Assert.Equal(180, econ.GetTeamGold(1));

            // Purchase 520g Arbalest with only 180g available: fails atomically without mutating balances
            Assert.False(econ.TryPurchaseShopItem(viking.PeerId, "crossbow_arbalest", out _, out string failReason));
            Assert.False(string.IsNullOrWhiteSpace(failReason));
            Assert.Equal(0, viking.PersonalGold);
            Assert.Equal(180, econ.GetTeamGold(1));

            // 2. Ship-local [P] repair check & overlapping starter floor visibility guard
            Assert.True(FloodShipwrightMath.IsLocalRepairWithinMoveLimit(0.5f, 1.5f, -1.0f, 0.5f, 1.5f, -1.0f, 2.0f));
            Assert.True(FloodShipwrightMath.IsLocalRepairWithinMoveLimit(0f, 0f, 0f, 1.9f, 0f, 0f, 2.0f));
            Assert.False(FloodShipwrightMath.IsLocalRepairWithinMoveLimit(0f, 0f, 0f, 2.5f, 0f, 0f, 2.0f));

            Assert.True(FloodShipwrightMath.ShouldHideOverlappingStarterDeckPlank("wood_floor", 0.15f));
            Assert.False(FloodShipwrightMath.ShouldHideOverlappingStarterDeckPlank("wood_floor", 0.85f));
            Assert.False(FloodShipwrightMath.ShouldHideOverlappingStarterDeckPlank("wood_wall", 0.10f));
            Assert.False(FloodShipwrightMath.ShouldHideOverlappingStarterDeckPlank("darkwood_wall", 0.10f));
            Assert.False(FloodShipwrightMath.ShouldHideOverlappingStarterDeckPlank("wood_stair", 0.05f));
            Assert.False(FloodShipwrightMath.ShouldHideOverlappingStarterDeckPlank("piece_chest_wood", 0.05f));
            Assert.False(FloodShipwrightMath.ShouldHideOverlappingStarterDeckPlank("piece_turret", 0.10f));

            // 3. Armada deck bounds clamping for all 4 hull classes + Wave 1/2 Skeleton vanguard
            RagnarokArmadaDirector.ClampArmadaDeckSpawnLocalOffset(FloodShipClass.Drakkar, 8.0f, -12.0f, out float dx, out float dy, out float dz);
            Assert.Equal(1.70f, dx, precision: 3);
            Assert.Equal(3.45f, dy, precision: 3);
            Assert.Equal(-4.20f, dz, precision: 3);

            RagnarokArmadaDirector.ClampArmadaDeckSpawnLocalOffset(FloodShipClass.Longship, -5.0f, 9.0f, out float lx, out float ly, out float lz);
            Assert.Equal(-1.30f, lx, precision: 3);
            Assert.Equal(1.75f, ly, precision: 3);
            Assert.Equal(3.60f, lz, precision: 3);

            RagnarokArmadaDirector.ClampArmadaDeckSpawnLocalOffset(FloodShipClass.Karve, 3.0f, -4.0f, out float kx, out float ky, out float kz);
            Assert.Equal(0.85f, kx, precision: 3);
            Assert.Equal(1.35f, ky, precision: 3);
            Assert.Equal(-2.00f, kz, precision: 3);

            RagnarokArmadaDirector.ClampArmadaDeckSpawnLocalOffset(FloodShipClass.Raft, -3.0f, 5.0f, out float rx, out float ry, out float rz);
            Assert.Equal(-1.10f, rx, precision: 3);
            Assert.Equal(0.95f, ry, precision: 3);
            Assert.Equal(1.30f, rz, precision: 3);

            ArmadaWaveSpec wave1 = RagnarokArmadaDirector.BuildWaveSpec(1, crewSize: 4);
            ArmadaWaveSpec wave2 = RagnarokArmadaDirector.BuildWaveSpec(2, crewSize: 4);
            Assert.Contains(wave1.Spawns, s => s.PrefabName == "Skeleton" && s.Count > 0);
            Assert.Contains(wave2.Spawns, s => s.PrefabName == "Skeleton" && s.Count > 0);

            // 3b. EnemyHud preserves PvE monster health bars in RagnarokArmada and Overtime
            string[] armadaMonsters = { "Serpent", "BonemawSerpent", "Draugr", "Charred_Melee", "Gjall", "FallenValkyrie", "Skeleton" };
            foreach (string monster in armadaMonsters)
            {
                Assert.True(FloodHudObjectiveHelper.ShouldShowEnemyHudForCreature(FloodGameMode.RagnarokArmada, false, monster));
                Assert.True(FloodHudObjectiveHelper.ShouldShowEnemyHudForCreature(FloodGameMode.ClassicFlood, true, monster));
                Assert.True(FloodHudObjectiveHelper.ShouldShowEnemyHudForCreature(FloodGameMode.DrakkarWars, false, monster));
            }
            Assert.False(FloodHudObjectiveHelper.ShouldShowEnemyHudForCreature(FloodGameMode.ClassicFlood, false, "Deer(Clone)"));

            // 4. Mono.Cecil 0.11.6 static audit: 3-method Hoverables, Ballista Animator, EnemyHud PvE preservation,
            //    ship-local repair, zero Queue<T>, zero CreatePrimitive outside DynamicWaterController.
            var (modPath, managedDir) = HookCheckTests.LocateArtifacts();
            using var resolver = new DefaultAssemblyResolver();
            resolver.AddSearchDirectory(managedDir);
            resolver.AddSearchDirectory(Path.GetDirectoryName(modPath)!);

            using var modAssembly = AssemblyDefinition.ReadAssembly(
                modPath,
                new ReaderParameters { AssemblyResolver = resolver, ReadSymbols = false });

            // 4a. Ballista animator & sail/rudder/ward behaviours present
            TypeDefinition? ballistaAnimType = modAssembly.MainModule.GetType("ValheimFlood.Combat.FloodDeckBallistaAnimator");
            Assert.NotNull(ballistaAnimType);
            Assert.Contains(ballistaAnimType!.Methods, m => m.Name == "TriggerFireRecoil");
            Assert.Contains(ballistaAnimType.Methods, m => m.Name == "TryManualFire");

            TypeDefinition? sailAnimType = modAssembly.MainModule.GetType("ValheimFlood.Combat.FloodSailWindAnimator");
            Assert.NotNull(sailAnimType);

            // 4b. Every custom Hoverable implements all 3 Valheim 1.0 Hoverable methods
            string[] round11Hoverables =
            {
                "ValheimFlood.Combat.FloodBallistaHoverable",
                "ValheimFlood.Combat.FloodRunicWardHoverable",
                "ValheimFlood.Combat.FloodBargeRudderBehaviour",
                "ValheimFlood.Combat.FloodCatapultOverlayHoverable",
                "ValheimFlood.Combat.FloodRaftPieceHoverable"
            };
            foreach (string typeFullName in round11Hoverables)
            {
                TypeDefinition? t = modAssembly.MainModule.GetType(typeFullName);
                Assert.True(t != null, $"Missing Hoverable type '{typeFullName}'.");
                Assert.Contains(t!.Interfaces, iface => iface.InterfaceType.Name == "Hoverable");
                Assert.Contains(t.Methods, m => m.Name == "GetHoverText" && m.Parameters.Count == 0);
                Assert.Contains(t.Methods, m => m.Name == "GetHoverName" && m.Parameters.Count == 0);
                Assert.Contains(t.Methods, m => m.Name == "GetHoverOffset" && m.Parameters.Count == 0);
            }

            // 4c. EnemyHud preserves PvE monster health bars via ShouldShowEnemyHudForCreature
            TypeDefinition? hudType = modAssembly.MainModule.GetType("ValheimFlood.UI.FloodHudOverlay");
            Assert.NotNull(hudType);
            Assert.Contains(hudType!.Methods, m => m.Name == "ShouldShowEnemyHudForCreature");
            MethodDefinition? enemyHudPostfix = hudType.Methods.FirstOrDefault(m => m.Name == "EnemyHud_UpdateHuds_Postfix");
            Assert.NotNull(enemyHudPostfix);
            Assert.Contains(
                enemyHudPostfix!.Body.Instructions,
                i => i.Operand is MethodReference mr && mr.Name == "ShouldShowEnemyHudForCreature");

            // 4d. Ship-local [P] repair uses InverseTransformPoint + IsLocalRepairWithinMoveLimit
            TypeDefinition? smType = modAssembly.MainModule.GetType("ValheimFlood.Match.FloodStateMachine");
            Assert.NotNull(smType);
            MethodDefinition? tickRepair = smType!.Methods.FirstOrDefault(m => m.Name == "TickLocalPlankRepairChannel");
            Assert.NotNull(tickRepair);
            Assert.Contains(
                tickRepair!.Body.Instructions,
                i => i.Operand is MethodReference mr && mr.Name == "InverseTransformPoint");
            Assert.Contains(
                tickRepair.Body.Instructions,
                i => i.Operand is MethodReference mr && mr.Name == "IsLocalRepairWithinMoveLimit");

            // 4e. Ship capsize sink animation wired in FloodSpatialAudioVfx & DrakkarShipEngine
            TypeDefinition? sfxType = modAssembly.MainModule.GetType("ValheimFlood.Audio.FloodSpatialAudioVfx");
            Assert.NotNull(sfxType);
            Assert.Contains(sfxType!.Methods, m => m.Name == "PlayShipCapsizeSinkAnimation");
            Assert.Contains(sfxType.Methods, m => m.Name == "PlayBallistaBoltLaunch");

            // 4f. ZERO System.Collections.Generic.Queue<T> anywhere in ValheimFlood.dll & ZERO CreatePrimitive outside DynamicWaterController
            var queueUsages = new List<string>();
            var forbiddenPrimitives = new List<string>();
            foreach (TypeDefinition type in EnumerateAllTypes(modAssembly.MainModule.Types))
            {
                TypeDefinition outermost = GetOutermostType(type);
                foreach (FieldDefinition field in type.Fields)
                {
                    if (field.FieldType.FullName.Contains("System.Collections.Generic.Queue`1", StringComparison.Ordinal))
                    {
                        queueUsages.Add($"{type.FullName}.{field.Name}");
                    }
                }

                foreach (MethodDefinition method in type.Methods)
                {
                    if (!method.HasBody)
                    {
                        continue;
                    }

                    foreach (var instr in method.Body.Instructions)
                    {
                        if (instr.Operand is MethodReference mr)
                        {
                            if (mr.DeclaringType.FullName.Contains("System.Collections.Generic.Queue`1", StringComparison.Ordinal))
                            {
                                queueUsages.Add($"{type.FullName}::{method.Name}");
                            }

                            if (mr.DeclaringType.Name == "GameObject" &&
                                mr.Name == "CreatePrimitive" &&
                                !string.Equals(outermost.FullName, "ValheimFlood.Arena.DynamicWaterController", StringComparison.Ordinal))
                            {
                                forbiddenPrimitives.Add($"{outermost.FullName}::{type.Name}.{method.Name}");
                            }
                        }
                    }
                }
            }

            Assert.Empty(queueUsages);
            Assert.Empty(forbiddenPrimitives);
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
