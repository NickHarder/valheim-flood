#nullable enable
using System;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using ValheimFlood.Core;
using Xunit;

namespace ValheimFlood.Tests
{
    /// <summary>
    /// Unit and Mono.Cecil 0.11.6 static tests for ValheimFlood Coastal Ocean Harbors,
    /// OpenWorldCoast (/flood here), Scenic Coastal Fjords / Archipelagos, Slipway Raft Launch
    /// elevation math (32.2m -> 30.65m), and backward-compatible ActiveBasinOrigin sync decoding.
    /// </summary>
    public class CoastalHarborAndFjordTests
    {
        // =================================================================
        // 1. Coastal Harbor Candidate Scoring
        // =================================================================

        [Fact]
        public void CoastalHarborScoring_RejectsDryOrShallowBuildBays()
        {
            float[] okSectors = { 34f, 36f, 33f, 20f, 18f, 19f, 35f, 22f };
            CoastalBiomeKind[] biomes = Enumerable.Repeat(CoastalBiomeKind.Meadows, 8).ToArray();

            // Center too shallow (>= 28.8m)
            float shallowCenter = CoastalHarborMath.EvaluateCoastalHarborCandidate(
                centerHeight: 29.0f,
                bayHeights: new[] { 24f, 25f, 24f, 26f },
                sectorMaxHeights: okSectors,
                sectorBiomes: biomes,
                basinName: "MeadhallBasin",
                out bool isPrimaryCenter,
                out _,
                out _);
            Assert.True(float.IsNegativeInfinity(shallowCenter));
            Assert.False(isPrimaryCenter);

            // One build bay (>= 28.8m) fails clearance
            float shallowBay = CoastalHarborMath.EvaluateCoastalHarborCandidate(
                centerHeight: 24.0f,
                bayHeights: new[] { 24f, 25f, 28.8f, 26f },
                sectorMaxHeights: okSectors,
                sectorBiomes: biomes,
                basinName: "MeadhallBasin",
                out bool isPrimaryBay,
                out _,
                out _);
            Assert.True(float.IsNegativeInfinity(shallowBay));
            Assert.False(isPrimaryBay);
        }

        [Fact]
        public void CoastalHarborScoring_PrefersMatchingBiomeCoveOverNonMatchingAndOpenWater()
        {
            float[] clearBays = { 23.5f, 24.0f, 24.5f, 25.0f };
            float[] coveSectors = { 35.0f, 38.0f, 33.5f, 34.0f, 22.0f, 19.0f, 20.0f, 21.0f };
            float[] openOceanSectors = { 18.0f, 16.0f, 19.0f, 21.0f, 22.0f, 20.0f, 17.0f, 19.0f };

            CoastalBiomeKind[] meadowsBiomes =
            {
                CoastalBiomeKind.Meadows, CoastalBiomeKind.Meadows, CoastalBiomeKind.Meadows, CoastalBiomeKind.Meadows,
                CoastalBiomeKind.Ocean, CoastalBiomeKind.Ocean, CoastalBiomeKind.Ocean, CoastalBiomeKind.Ocean
            };
            CoastalBiomeKind[] swampBiomes =
            {
                CoastalBiomeKind.Swamp, CoastalBiomeKind.Swamp, CoastalBiomeKind.Swamp, CoastalBiomeKind.Swamp,
                CoastalBiomeKind.Ocean, CoastalBiomeKind.Ocean, CoastalBiomeKind.Ocean, CoastalBiomeKind.Ocean
            };

            float meadowsCove = CoastalHarborMath.EvaluateCoastalHarborCandidate(
                24.0f, clearBays, coveSectors, meadowsBiomes, "MeadhallBasin",
                out bool meadowsPrimary, out int meadowsLand, out int meadowsMatches);

            float swampCove = CoastalHarborMath.EvaluateCoastalHarborCandidate(
                24.0f, clearBays, coveSectors, swampBiomes, "MeadhallBasin",
                out bool swampPrimary, out int swampLand, out int swampMatches);

            float openOcean = CoastalHarborMath.EvaluateCoastalHarborCandidate(
                24.0f, clearBays, openOceanSectors, meadowsBiomes, "MeadhallBasin",
                out bool openPrimary, out int openLand, out int openMatches);

            Assert.True(meadowsPrimary);
            Assert.True(swampPrimary);
            Assert.False(openPrimary);
            Assert.Equal(4, meadowsLand);
            Assert.Equal(4, meadowsMatches);
            Assert.Equal(4, swampLand);
            Assert.Equal(0, swampMatches);
            Assert.Equal(0, openLand);
            Assert.Equal(0, openMatches);

            // Matching biome cove > fallback cove > open water
            Assert.True(meadowsCove > swampCove, $"Expected matching Meadows cove ({meadowsCove}) > non-matching Swamp cove ({swampCove}).");
            Assert.True(swampCove > openOcean, $"Expected fallback coastal cove ({swampCove}) > featureless open water ({openOcean}).");
        }

        [Theory]
        [InlineData("MeadhallBasin", CoastalBiomeKind.Meadows)]
        [InlineData("DvergrAtoll", CoastalBiomeKind.BlackForest | CoastalBiomeKind.Mistlands)]
        [InlineData("PlainsFulingLagoon", CoastalBiomeKind.Plains)]
        [InlineData("SunkenSwampCrypts", CoastalBiomeKind.Swamp)]
        [InlineData("DeepNorthIceFjord", CoastalBiomeKind.Mountain | CoastalBiomeKind.DeepNorth)]
        [InlineData("AshlandsCaldera", CoastalBiomeKind.AshLands | CoastalBiomeKind.Plains)]
        public void CoastalHarborScoring_MapsAllSixBuiltInBasinsToExpectedPreferredBiomes(
            string basinName,
            CoastalBiomeKind expectedBiomes)
        {
            Assert.Equal(expectedBiomes, CoastalHarborMath.GetPreferredBiomesForBasin(basinName));
        }

        [Fact]
        public void OpenWorldCoastScoring_PrefersClosestValidWaterPocketNearHostShoreline()
        {
            float[] clearBays = { 23.5f, 24.0f, 24.5f, 25.0f };
            float[] coastalSectors = { 34f, 33f, 32f, 21f, 18f, 19f };

            float nearScore = CoastalHarborMath.EvaluateOpenWorldCoastCandidate(
                distToAnchorMeters: 32f,
                centerHeight: 24.5f,
                bayHeights: clearBays,
                sectorMaxHeights: coastalSectors,
                out int nearLand);

            float farScore = CoastalHarborMath.EvaluateOpenWorldCoastCandidate(
                distToAnchorMeters: 140f,
                centerHeight: 24.5f,
                bayHeights: clearBays,
                sectorMaxHeights: coastalSectors,
                out int farLand);

            float outOfRange = CoastalHarborMath.EvaluateOpenWorldCoastCandidate(
                distToAnchorMeters: 175f,
                centerHeight: 24.5f,
                bayHeights: clearBays,
                sectorMaxHeights: coastalSectors,
                out _);

            Assert.Equal(3, nearLand);
            Assert.Equal(3, farLand);
            Assert.True(nearScore > farScore);
            Assert.True(float.IsNegativeInfinity(outOfRange));

            // Primary 25.2m deep-water threshold rejects 26.0m shallow bay, while 27.0m fallback overload accepts it
            float[] fallbackBays = { 25f, 24f, 26f, 25.5f };
            float primaryRejected = CoastalHarborMath.EvaluateOpenWorldCoastCandidate(
                distToAnchorMeters: 32f,
                centerHeight: 24.5f,
                bayHeights: fallbackBays,
                sectorMaxHeights: coastalSectors,
                out _);
            float fallbackAccepted = CoastalHarborMath.EvaluateOpenWorldCoastCandidate(
                distToAnchorMeters: 32f,
                centerHeight: 24.5f,
                bayHeights: fallbackBays,
                sectorMaxHeights: coastalSectors,
                CoastalHarborMath.HarborBayWaterFallbackMaxHeight,
                out int fallbackLand);

            Assert.True(float.IsNegativeInfinity(primaryRejected));
            Assert.False(float.IsNegativeInfinity(fallbackAccepted));
            Assert.Equal(3, fallbackLand);
        }

        // =================================================================
        // 2. Scenic Coastal Fjord / Archipelago Scoring (DrakkarWars & Armada)
        // =================================================================

        [Fact]
        public void ScenicFjordScoring_RequiresDeep125mNavigableCenterAndAtLeastThreeOuterCliffSectors()
        {
            float[] scenicOuter = { 42f, 38f, 35f, 44f, 36f, 12f, 10f, 14f, 18f, 12f, 11f, 15f };
            CoastalBiomeKind[] biomes =
            {
                CoastalBiomeKind.BlackForest, CoastalBiomeKind.Mountain, CoastalBiomeKind.Meadows,
                CoastalBiomeKind.BlackForest, CoastalBiomeKind.Plains,
                CoastalBiomeKind.Ocean, CoastalBiomeKind.Ocean, CoastalBiomeKind.Ocean,
                CoastalBiomeKind.Ocean, CoastalBiomeKind.Ocean, CoastalBiomeKind.Ocean, CoastalBiomeKind.Ocean
            };

            // Shallow inner shoal (>= 15.0m) must be rejected so Drakkar & Karve never run aground
            float shoalScore = CoastalHarborMath.EvaluateScenicFjordCandidate(
                maxInnerNavigableHeight: 16.5f,
                outerSectorMaxHeights: scenicOuter,
                outerSectorBiomes: biomes,
                out bool shoalOk,
                out _);
            Assert.False(shoalOk);
            Assert.True(float.IsNegativeInfinity(shoalScore));

            // Deep center with only 2 outer islands (< 3 sectors) is rejected for scenic fjord tier
            float[] sparseOuter = { 40f, 35f, 18f, 15f, 12f, 10f, 9f, 14f };
            float sparseScore = CoastalHarborMath.EvaluateScenicFjordCandidate(
                maxInnerNavigableHeight: 9.0f,
                outerSectorMaxHeights: sparseOuter,
                outerSectorBiomes: biomes,
                out bool sparseOk,
                out int sparseCount);
            Assert.False(sparseOk);
            Assert.Equal(2, sparseCount);
            Assert.True(float.IsNegativeInfinity(sparseScore));

            // Deep navigable center (< 15m) framed by 5 scenic island/cliff sectors (>= 33m) qualifies strongly
            float fjordScore = CoastalHarborMath.EvaluateScenicFjordCandidate(
                maxInnerNavigableHeight: 8.5f,
                outerSectorMaxHeights: scenicOuter,
                outerSectorBiomes: biomes,
                out bool fjordOk,
                out int fjordCount);
            Assert.True(fjordOk);
            Assert.Equal(5, fjordCount);
            Assert.True(fjordScore > 1500f);

            // Taller dramatic fjord cliffs beat low barely-above-sea islands
            float[] lowIslands = { 33.1f, 33.2f, 33.1f, 33.3f, 33.2f, 12f, 10f, 14f, 18f, 12f, 11f, 15f };
            float lowScore = CoastalHarborMath.EvaluateScenicFjordCandidate(
                maxInnerNavigableHeight: 8.5f,
                outerSectorMaxHeights: lowIslands,
                outerSectorBiomes: biomes,
                out bool lowOk,
                out _);
            Assert.True(lowOk);
            Assert.True(fjordScore > lowScore);
        }

        // =================================================================
        // 3. Slipway Raft Launch Settle Elevation Math (32.2m -> 30.65m over 2.2s)
        // =================================================================

        [Fact]
        public void SlipwayLaunchElevationMath_SmoothlySettlesFrom32_2To30_65Over2_2Seconds()
        {
            const float deckStartY = CoastalHarborMath.CoastalBuildDeckWorldY;
            const float deckTargetY = CoastalHarborMath.CoastalRaftLaunchTargetWorldY;
            const float duration = CoastalHarborMath.CoastalSlipwayLaunchDurationSec;

            Assert.Equal(32.2f, deckStartY, precision: 3);
            Assert.Equal(30.65f, deckTargetY, precision: 3);
            Assert.Equal(2.2f, duration, precision: 3);
            Assert.Equal(25.5f, CoastalHarborMath.CoastalBasinOriginY, precision: 3);
            Assert.Equal(29.4f, CoastalHarborMath.CoastalDryWaterWorldY, precision: 3);
            Assert.Equal(30.78f, CoastalHarborMath.CoastalFloodTargetWorldY, precision: 3);

            // Clamped at t <= 0
            Assert.Equal(32.2f, CoastalHarborMath.EvaluateSlipwayLaunchY(deckStartY, -0.5f, duration), precision: 4);
            Assert.Equal(32.2f, CoastalHarborMath.EvaluateSlipwayLaunchY(deckStartY, 0.0f, duration), precision: 4);

            // Exact midpoint at t = 1.1s (smoothstep(0.5) == 0.5)
            float midY = CoastalHarborMath.EvaluateSlipwayLaunchY(deckStartY, 1.1f, duration);
            Assert.Equal((32.2f + 30.65f) * 0.5f, midY, precision: 4);

            // Strictly monotonically decreasing from 0s to 2.2s
            float prevY = deckStartY + 0.01f;
            for (int step = 0; step <= 22; step++)
            {
                float t = step * 0.1f;
                float y = CoastalHarborMath.EvaluateSlipwayLaunchY(deckStartY, t, duration);
                Assert.True(y <= prevY, $"Expected monotonic descent at t={t:F1}s: {y} > {prevY}");
                prevY = y;
            }

            // Settles cleanly at 30.65f at t >= 2.2s
            Assert.Equal(30.65f, CoastalHarborMath.EvaluateSlipwayLaunchY(deckStartY, 2.2f, duration), precision: 4);
            Assert.Equal(30.65f, CoastalHarborMath.EvaluateSlipwayLaunchY(deckStartY, 5.0f, duration), precision: 4);

            // Preserves relative vertical offset for multi-story raft walls (+2.0m above deck)
            float wallInitialY = deckStartY + 2.0f;
            float wallFinalY = CoastalHarborMath.EvaluateSlipwayLaunchY(wallInitialY, duration, duration);
            Assert.Equal(deckTargetY + 2.0f, wallFinalY, precision: 4);
        }

        // =================================================================
        // 4. Backward-Compatible ActiveBasinOrigin Sync Decoding
        // =================================================================

        [Fact]
        public void ActiveBasinOriginTrailingDecode_HandlesLegacyTruncatedCorruptAndValidPayloads()
        {
            // Simulate VF_WaterState base payload: 3 floats + 1 bool = 13 bytes
            const int baseLen = 13;

            // Legacy v1.1/v1.2.0 packet without trailing 12 bytes -> returns false cleanly (keeps default)
            byte[] legacyPacket = new byte[baseLen];
            Assert.False(CoastalHarborMath.TryDecodeTrailingBasinOrigin(legacyPacket, baseLen, out _, out _, out _));

            // Truncated trailing bytes (+8 bytes instead of +12) -> rejected cleanly
            byte[] truncatedPacket = new byte[baseLen + 8];
            Assert.False(CoastalHarborMath.TryDecodeTrailingBasinOrigin(truncatedPacket, baseLen, out _, out _, out _));

            // Valid Coastal Harbor origin (-3840, 25.5, 4224)
            byte[] coastalPacket = BuildPacketWithTrailingOrigin(baseLen, -3840f, 25.5f, 4224f);
            Assert.True(CoastalHarborMath.TryDecodeTrailingBasinOrigin(coastalPacket, baseLen, out float cx, out float cy, out float cz));
            Assert.Equal(-3840f, cx, precision: 3);
            Assert.Equal(25.5f, cy, precision: 3);
            Assert.Equal(4224f, cz, precision: 3);
            Assert.True(cy < CoastalHarborMath.SkyBasinAltitudeThresholdY);

            // Valid SkyBasinFallback origin (-4096, 5600, 4096)
            byte[] skyPacket = BuildPacketWithTrailingOrigin(baseLen, -4096f, 5600f, 4096f);
            Assert.True(CoastalHarborMath.TryDecodeTrailingBasinOrigin(skyPacket, baseLen, out float sx, out float sy, out float sz));
            Assert.Equal(-4096f, sx, precision: 3);
            Assert.Equal(5600f, sy, precision: 3);
            Assert.Equal(4096f, sz, precision: 3);

            // Non-finite or out-of-world coordinates rejected cleanly
            byte[] nanPacket = BuildPacketWithTrailingOrigin(baseLen, float.NaN, 25.5f, 4096f);
            Assert.False(CoastalHarborMath.TryDecodeTrailingBasinOrigin(nanPacket, baseLen, out _, out _, out _));

            byte[] outOfBoundsPacket = BuildPacketWithTrailingOrigin(baseLen, 999999f, 25.5f, 4096f);
            Assert.False(CoastalHarborMath.TryDecodeTrailingBasinOrigin(outOfBoundsPacket, baseLen, out _, out _, out _));
        }

        // =================================================================
        // 5. Mono.Cecil 0.11.6 Static Wiring Checks on ValheimFlood.dll
        // =================================================================

        [Fact]
        public void CompiledModAssembly_WiresCoastalHarborOpenWorldCoastAndWaterVolumeSurge()
        {
            var (modPath, managedDir) = HookCheckTests.LocateArtifacts();
            using var resolver = new DefaultAssemblyResolver();
            resolver.AddSearchDirectory(managedDir);
            resolver.AddSearchDirectory(Path.GetDirectoryName(modPath)!);

            using var modAssembly = AssemblyDefinition.ReadAssembly(
                modPath,
                new ReaderParameters { AssemblyResolver = resolver, ReadSymbols = false });

            TypeDefinition? configType = modAssembly.MainModule.GetType("ValheimFlood.Config.FloodConfig");
            TypeDefinition? locatorType = modAssembly.MainModule.GetType("ValheimFlood.Arena.OceanLocatorService");
            TypeDefinition? basinType = modAssembly.MainModule.GetType("ValheimFlood.Arena.FloodBasinManager");
            TypeDefinition? waterType = modAssembly.MainModule.GetType("ValheimFlood.Arena.DynamicWaterController");

            Assert.NotNull(configType);
            Assert.NotNull(locatorType);
            Assert.NotNull(basinType);
            Assert.NotNull(waterType);

            Assert.Contains(configType!.Properties, p => p.Name == "BasinPlacementMode");
            Assert.Contains(locatorType!.Methods, m => m.Name == "TryLocateCoastalHarborBasin");
            Assert.Contains(locatorType.Methods, m => m.Name == "TryLocateOpenWorldCoastNear");
            Assert.Contains(basinType!.Properties, p => p.Name == "ActiveBasinOrigin");
            Assert.Contains(basinType.Methods, m => m.Name == "GetAvailableBasinNames");

            MethodDefinition? surgeMethod = waterType!.Methods.FirstOrDefault(m => m.Name == "ApplyCoastalWaterVolumeSurge");
            MethodDefinition? restoreMethod = waterType.Methods.FirstOrDefault(m => m.Name == "RestoreModifiedWaterVolumes");
            Assert.NotNull(surgeMethod);
            Assert.NotNull(restoreMethod);

            Assert.Contains(surgeMethod!.Body.Instructions, i =>
                i.Operand is FieldReference fr && fr.Name == "m_surfaceOffset");
            Assert.Contains(restoreMethod!.Body.Instructions, i =>
                i.Operand is FieldReference fr && fr.Name == "m_surfaceOffset");
        }

        // =================================================================
        // 6. !ZoneHasLocation 3x3 Exclusion & Build-Bay Clutter Bounds
        // =================================================================

        [Fact]
        public void ZoneHasLocationExclusion_RejectsAnyLocationIn3x3GridAndAllowsOutside()
        {
            const int cx = -64;
            const int cz = 68;

            // All 9 zones clear -> accepted
            Assert.True(CoastalHarborMath.IsZoneGridClearOfLocations(cx, cz, (_, _) => false));

            // Null predicate -> accepted safely
            Assert.True(CoastalHarborMath.IsZoneGridClearOfLocations(cx, cz, null!));

            // Location anywhere in the 3x3 grid (center, edges, corners) -> rejected
            for (int dx = -1; dx <= 1; dx++)
            {
                for (int dz = -1; dz <= 1; dz++)
                {
                    int blockedX = cx + dx;
                    int blockedZ = cz + dz;
                    Assert.False(
                        CoastalHarborMath.IsZoneGridClearOfLocations(cx, cz, (zx, zz) => zx == blockedX && zz == blockedZ),
                        $"Expected 3x3 zone check to reject protected location at offset ({dx}, {dz}).");
                }
            }

            // Locations outside the 3x3 grid (distance >= 2 zones) do not block the candidate
            Assert.True(CoastalHarborMath.IsZoneGridClearOfLocations(cx, cz, (zx, zz) => zx == cx + 2 && zz == cz));
            Assert.True(CoastalHarborMath.IsZoneGridClearOfLocations(cx, cz, (zx, zz) => zx == cx && zz == cz - 2));
            Assert.True(CoastalHarborMath.IsZoneGridClearOfLocations(cx, cz, (zx, zz) => zx == cx - 2 && zz == cz + 2));
        }

        [Fact]
        public void BuildBayClutterBounds_MatchesStrictlyInsideAllFourTenByTenBays()
        {
            const float ox = -3840f;
            const float oz = 4224f;

            Assert.Equal(22.0f, CoastalHarborMath.BuildBayCenterOffsetXZ, precision: 3);
            Assert.Equal(5.0f, CoastalHarborMath.BuildBayClutterHalfExtentMeters, precision: 3);

            // All 4 (±22, ±22) bay centers and exact 10m x 10m (±5m) corners must match
            float[] baySigns = { -1f, 1f };
            float[] cornerOffsets = { -5.0f, 0.0f, 5.0f };
            foreach (float sx in baySigns)
            {
                foreach (float sz in baySigns)
                {
                    float bx = ox + sx * 22.0f;
                    float bz = oz + sz * 22.0f;
                    foreach (float dx in cornerOffsets)
                    {
                        foreach (float dz in cornerOffsets)
                        {
                            Assert.True(
                                CoastalHarborMath.IsInsideAnyBuildBayClutterBounds(ox, oz, bx + dx, bz + dz),
                                $"Expected ({bx + dx}, {bz + dz}) inside 10x10m bay at ({bx}, {bz}).");
                        }
                    }

                    // Just outside the 10x10m bay (±5.1m) must be excluded so shoreline scenery stays intact
                    Assert.False(CoastalHarborMath.IsInsideAnyBuildBayClutterBounds(ox, oz, bx + 5.1f, bz));
                    Assert.False(CoastalHarborMath.IsInsideAnyBuildBayClutterBounds(ox, oz, bx - 5.1f, bz));
                    Assert.False(CoastalHarborMath.IsInsideAnyBuildBayClutterBounds(ox, oz, bx, bz + 5.1f));
                    Assert.False(CoastalHarborMath.IsInsideAnyBuildBayClutterBounds(ox, oz, bx, bz - 5.1f));
                }
            }

            // Center water channel, inter-bay gaps, and outer shoreline hills must never be hidden
            Assert.False(CoastalHarborMath.IsInsideAnyBuildBayClutterBounds(ox, oz, ox, oz));
            Assert.False(CoastalHarborMath.IsInsideAnyBuildBayClutterBounds(ox, oz, ox, oz + 22.0f));
            Assert.False(CoastalHarborMath.IsInsideAnyBuildBayClutterBounds(ox, oz, ox + 22.0f, oz));
            Assert.False(CoastalHarborMath.IsInsideAnyBuildBayClutterBounds(ox, oz, ox + 35.0f, oz + 35.0f));
            Assert.False(CoastalHarborMath.IsInsideAnyBuildBayClutterBounds(ox, oz, float.NaN, oz + 22.0f));
        }

        [Fact]
        public void CompiledModAssembly_WiresZoneHasLocationInstanceHygieneClutterSweepAndCloneStripping()
        {
            var (modPath, managedDir) = HookCheckTests.LocateArtifacts();
            using var resolver = new DefaultAssemblyResolver();
            resolver.AddSearchDirectory(managedDir);
            resolver.AddSearchDirectory(Path.GetDirectoryName(modPath)!);

            using var modAssembly = AssemblyDefinition.ReadAssembly(
                modPath,
                new ReaderParameters { AssemblyResolver = resolver, ReadSymbols = false });

            TypeDefinition? locatorType = modAssembly.MainModule.GetType("ValheimFlood.Arena.OceanLocatorService");
            TypeDefinition? basinType = modAssembly.MainModule.GetType("ValheimFlood.Arena.FloodBasinManager");
            TypeDefinition? waterType = modAssembly.MainModule.GetType("ValheimFlood.Arena.DynamicWaterController");
            TypeDefinition? audioType = modAssembly.MainModule.GetType("ValheimFlood.Audio.FloodSpatialAudioVfx");
            TypeDefinition? snapshotType = modAssembly.MainModule.GetType("ValheimFlood.Combat.CharacterSnapshotService");

            Assert.NotNull(locatorType);
            Assert.NotNull(basinType);
            Assert.NotNull(waterType);
            Assert.NotNull(audioType);
            Assert.NotNull(snapshotType);

            // OceanLocatorService checks ZoneSystem.ZoneHasLocation across the 3x3 zone grid
            Assert.Contains(
                locatorType!.Methods.Where(m => m.HasBody).SelectMany(m => m.Body.Instructions),
                i => i.Operand is MethodReference mr &&
                     mr.DeclaringType.Name == "ZoneSystem" &&
                     mr.Name == "ZoneHasLocation");

            // CharacterSnapshotService.WarpPlayerImmediate syncs ZDO.SetPosition
            MethodDefinition? warpImmediate = snapshotType!.Methods.FirstOrDefault(m => m.Name == "WarpPlayerImmediate");
            Assert.NotNull(warpImmediate);
            Assert.Contains(
                warpImmediate!.Body.Instructions,
                i => i.Operand is MethodReference mr &&
                     mr.DeclaringType.Name == "ZDO" &&
                     mr.Name == "SetPosition");

            // FloodBasinManager detaches ZNetScene.m_instances cleanly before DestroyZDO
            MethodDefinition? detachDestroy = basinType!.Methods.FirstOrDefault(m => m.Name == "DestroyZdoAndDetachInstance");
            Assert.NotNull(detachDestroy);
            Assert.Contains(detachDestroy!.Body.Instructions, i => i.Operand is FieldReference fr && fr.Name == "m_instances");
            Assert.Contains(detachDestroy.Body.Instructions, i => i.Operand is MethodReference mr && mr.Name == "DestroyZDO");

            // DynamicWaterController and FloodSpatialAudioVfx strip MaterialVariation & StaticPhysics
            var waterTypeRefs = waterType!.Methods.Where(m => m.HasBody)
                .SelectMany(m => m.Body.Instructions)
                .Select(i => i.Operand)
                .OfType<GenericInstanceMethod>()
                .SelectMany(g => g.GenericArguments)
                .Select(t => t.Name)
                .ToHashSet(StringComparer.Ordinal);
            Assert.Contains("MaterialVariation", waterTypeRefs);
            Assert.Contains("StaticPhysics", waterTypeRefs);

            var audioTypeRefs = audioType!.Methods.Where(m => m.HasBody)
                .SelectMany(m => m.Body.Instructions)
                .Select(i => i.Operand)
                .OfType<GenericInstanceMethod>()
                .SelectMany(g => g.GenericArguments)
                .Select(t => t.Name)
                .ToHashSet(StringComparer.Ordinal);
            Assert.Contains("MaterialVariation", audioTypeRefs);
            Assert.Contains("StaticPhysics", audioTypeRefs);
        }

        // =================================================================
        // 7. Shoreline Viking Campfire Spectator Overlook & Harbor Dressing
        // =================================================================

        [Fact]
        public void ShorelineOverlookMath_SelectsDryBluffFacingHarborAndRejectsOceanAndSteepCliffs()
        {
            const float ox = -3840f;
            const float oz = 4224f;

            // Open ocean everywhere -> returns false cleanly (keeps sky/balcony fallback)
            Assert.False(CoastalHarborMath.TrySelectShorelineOverlookPoint(
                ox,
                oz,
                (_, _) => 22.0f,
                out _,
                out _,
                out _,
                out _));

            // Steep sheer cliffs (> 44m) everywhere -> rejected
            Assert.False(CoastalHarborMath.TrySelectShorelineOverlookPoint(
                ox,
                oz,
                (_, _) => 46.5f,
                out _,
                out _,
                out _,
                out _));

            // Mixed coast: deep ocean south/east, steep >44m cliff north, dry 35.5m bluff west at ~48m
            bool found = CoastalHarborMath.TrySelectShorelineOverlookPoint(
                ox,
                oz,
                (x, z) =>
                {
                    float dx = x - ox;
                    float dz = z - oz;
                    if (dz > 30f) return 49.0f; // steep cliff north (> 44m)
                    if (dx < -40f && Math.Abs(dz) < 12f) return 35.5f; // ideal dry bluff west
                    if (dx > 55f && Math.Abs(dz) < 12f) return 32.0f; // lower farther beach east
                    return 21.0f; // deep ocean
                },
                out float overlookX,
                out float overlookY,
                out float overlookZ,
                out float lookYawDeg);

            Assert.True(found);
            Assert.InRange(overlookY, CoastalHarborMath.ShorelineOverlookMinGroundY, CoastalHarborMath.ShorelineOverlookMaxGroundY);
            Assert.Equal(35.5f, overlookY, precision: 3);
            Assert.True(overlookX < ox - 45f, $"Expected dry bluff to the west of basin, got overlookX={overlookX}");
            Assert.InRange(Math.Abs(overlookZ - oz), 0f, 12f);

            // Facing back east toward harbor (+X direction -> yaw ~90 deg)
            Assert.InRange(lookYawDeg, 75f, 105f);

            // Verify boundary thresholds: 31.39f rejected, 44.01f rejected, exact 31.4f & 44.0f accepted
            Assert.False(CoastalHarborMath.TrySelectShorelineOverlookPoint(ox, oz, (_, _) => 31.39f, out _, out _, out _, out _));
            Assert.False(CoastalHarborMath.TrySelectShorelineOverlookPoint(ox, oz, (_, _) => 44.01f, out _, out _, out _, out _));
            Assert.True(CoastalHarborMath.TrySelectShorelineOverlookPoint(ox, oz, (_, _) => 31.4f, out _, out float minY, out _, out _));
            Assert.Equal(31.4f, minY, precision: 3);
            Assert.True(CoastalHarborMath.TrySelectShorelineOverlookPoint(ox, oz, (_, _) => 44.0f, out _, out float maxY, out _, out _));
            Assert.Equal(44.0f, maxY, precision: 3);
        }

        [Fact]
        public void CompiledModAssembly_ShorelineDressingStripsEffectAreaRandomMaterialValuesAndPreservesZeroQueue()
        {
            var (modPath, managedDir) = HookCheckTests.LocateArtifacts();
            using var resolver = new DefaultAssemblyResolver();
            resolver.AddSearchDirectory(managedDir);
            resolver.AddSearchDirectory(Path.GetDirectoryName(modPath)!);

            using var modAssembly = AssemblyDefinition.ReadAssembly(
                modPath,
                new ReaderParameters { AssemblyResolver = resolver, ReadSymbols = false });

            TypeDefinition? basinType = modAssembly.MainModule.GetType("ValheimFlood.Arena.FloodBasinManager");
            TypeDefinition? locatorType = modAssembly.MainModule.GetType("ValheimFlood.Arena.OceanLocatorService");
            TypeDefinition? smType = modAssembly.MainModule.GetType("ValheimFlood.Match.FloodStateMachine");

            Assert.NotNull(basinType);
            Assert.NotNull(locatorType);
            Assert.NotNull(smType);

            // OceanLocatorService exposes live shoreline perch wrapper
            Assert.Contains(locatorType!.Methods, m => m.Name == "TryResolveShorelineSpectatorPerch");

            // FloodStateMachine spectator warp wires TryResolveShorelineSpectatorPerch
            MethodDefinition? warpSpec = smType!.Methods.FirstOrDefault(m => m.Name == "WarpLocalPlayerToSpectatorBalcony");
            Assert.NotNull(warpSpec);
            Assert.Contains(
                warpSpec!.Body.Instructions,
                i => i.Operand is MethodReference mr && mr.Name == "TryResolveShorelineSpectatorPerch");

            // FloodBasinManager shoreline/dockyard dressing exists and sets ZNetView.m_forceDisableInit + strips required components
            MethodDefinition? spawnDressing = basinType!.Methods.FirstOrDefault(m => m.Name == "SpawnCoastalHarborDressingClient");
            MethodDefinition? clearDressing = basinType.Methods.FirstOrDefault(m => m.Name == "ClearCoastalHarborDressing");
            MethodDefinition? stripMethod = basinType.Methods.FirstOrDefault(m => m.Name == "StripZeroZdoDecorativeComponents");
            MethodDefinition? instantiateHelper = basinType.Methods.FirstOrDefault(m => m.Name == "InstantiateZeroZdoDecorativeVisual");

            Assert.NotNull(spawnDressing);
            Assert.NotNull(clearDressing);
            Assert.NotNull(stripMethod);
            Assert.NotNull(instantiateHelper);

            Assert.Contains(
                instantiateHelper!.Body.Instructions,
                i => i.Operand is FieldReference fr && fr.Name == "m_forceDisableInit");

            var strippedTypes = stripMethod!.Body.Instructions
                .Select(i => i.Operand)
                .OfType<GenericInstanceMethod>()
                .SelectMany(g => g.GenericArguments)
                .Select(t => t.Name)
                .ToHashSet(StringComparer.Ordinal);

            string[] requiredStripped =
            {
                "EffectArea",
                "RandomMaterialValues",
                "MaterialVariation",
                "StaticPhysics",
                "Fireplace",
                "SmokeSpawner",
                "Piece",
                "WearNTear",
                "ZNetView",
                "Collider",
                "Rigidbody"
            };
            foreach (string req in requiredStripped)
            {
                Assert.Contains(req, strippedTypes);
            }

            // Confirm zero System.Collections.Generic.Queue<T> references across the entire mod assembly
            foreach (TypeDefinition type in modAssembly.MainModule.GetTypes())
            {
                foreach (FieldDefinition f in type.Fields)
                {
                    Assert.DoesNotContain("System.Collections.Generic.Queue", f.FieldType.FullName, StringComparison.Ordinal);
                }

                foreach (MethodDefinition m in type.Methods)
                {
                    if (!m.HasBody) continue;
                    foreach (VariableDefinition v in m.Body.Variables)
                    {
                        Assert.DoesNotContain("System.Collections.Generic.Queue", v.VariableType.FullName, StringComparison.Ordinal);
                    }

                    foreach (Instruction instr in m.Body.Instructions)
                    {
                        if (instr.Operand is MemberReference mr && mr.DeclaringType != null)
                        {
                            Assert.DoesNotContain("System.Collections.Generic.Queue", mr.DeclaringType.FullName, StringComparison.Ordinal);
                        }
                    }
                }
            }
        }

        // =================================================================
        // 8. Milestone M4 UX-FLOOD: Live Coast Readiness Strip & Objective Cues
        // =================================================================

        [Fact]
        public void LiveCoastReadinessLine_FormatsNearbyCoastInlandAndSanitizesInputs()
        {
            string readyLine = CoastalHarborMath.FormatLiveCoastReadinessLine(
                biomeName: "Meadows",
                elevationY: 32.4f,
                hasNearbyCoast: true,
                nearestCoastDistMeters: 48.2f,
                placementMode: "CoastalOcean");

            Assert.Contains("Meadows", readyLine, StringComparison.Ordinal);
            Assert.Contains("32.4m", readyLine, StringComparison.Ordinal);
            Assert.Contains("48m", readyLine, StringComparison.Ordinal);
            Assert.Contains("Play Here Ready", readyLine, StringComparison.Ordinal);
            Assert.Contains("CoastalOcean", readyLine, StringComparison.Ordinal);
            Assert.DoesNotContain("\n", readyLine, StringComparison.Ordinal);
            Assert.DoesNotContain("\r", readyLine, StringComparison.Ordinal);

            string inlandLine = CoastalHarborMath.FormatLiveCoastReadinessLine(
                biomeName: "Mountain",
                elevationY: 118.6f,
                hasNearbyCoast: false,
                nearestCoastDistMeters: 2450f,
                placementMode: "OpenWorldCoast");

            Assert.Contains("Mountain", inlandLine, StringComparison.Ordinal);
            Assert.Contains("118.6m", inlandLine, StringComparison.Ordinal);
            Assert.Contains("Inland", inlandLine, StringComparison.Ordinal);
            Assert.Contains("NW Harbor", inlandLine, StringComparison.Ordinal);
            Assert.Contains("OpenWorldCoast", inlandLine, StringComparison.Ordinal);
            Assert.DoesNotContain("\n", inlandLine, StringComparison.Ordinal);

            string skyLine = CoastalHarborMath.FormatLiveCoastReadinessLine(
                biomeName: "BlackForest",
                elevationY: 34.0f,
                hasNearbyCoast: true,
                nearestCoastDistMeters: 19.7f,
                placementMode: "SkyBasinFallback");

            Assert.Contains("BlackForest", skyLine, StringComparison.Ordinal);
            Assert.Contains("20m", skyLine, StringComparison.Ordinal);
            Assert.Contains("SkyBasinFallback", skyLine, StringComparison.Ordinal);

            // Non-finite, negative, and null/whitespace inputs degrade cleanly without throwing
            string sanitized = CoastalHarborMath.FormatLiveCoastReadinessLine(
                biomeName: "   ",
                elevationY: float.NaN,
                hasNearbyCoast: true,
                nearestCoastDistMeters: -12f,
                placementMode: string.Empty);

            Assert.Contains("Unknown", sanitized, StringComparison.Ordinal);
            Assert.Contains("0.0m", sanitized, StringComparison.Ordinal);
            Assert.Contains("0m", sanitized, StringComparison.Ordinal);
            Assert.Contains("CoastalOcean", sanitized, StringComparison.Ordinal);
            Assert.DoesNotContain("NaN", sanitized, StringComparison.Ordinal);
        }

        [Fact]
        public void PhaseObjectiveCue_CoversAllModesAndPhasesWithCrispOneLineNewcomerGuidance()
        {
            FloodGameMode[] allModes =
            {
                FloodGameMode.ClassicFlood,
                FloodGameMode.TeamFlood,
                FloodGameMode.PracticeDockyard,
                FloodGameMode.DrakkarWars,
                FloodGameMode.RagnarokArmada
            };

            FloodPhase[] allPhases =
            {
                FloodPhase.Idle,
                FloodPhase.Lobby,
                FloodPhase.Build,
                FloodPhase.FloodRise,
                FloodPhase.Fight,
                FloodPhase.RoundEnd,
                FloodPhase.MatchOver
            };

            foreach (FloodGameMode mode in allModes)
            {
                foreach (FloodPhase phase in allPhases)
                {
                    string cue = FloodHudObjectiveHelper.FormatPhaseObjectiveCue(mode, phase);
                    Assert.False(string.IsNullOrWhiteSpace(cue), $"Empty cue for {mode}/{phase}");
                    Assert.DoesNotContain("\n", cue, StringComparison.Ordinal);
                    Assert.DoesNotContain("\r", cue, StringComparison.Ordinal);
                    Assert.InRange(cue.Length, 24, 145);

                    bool hasActionableHint =
                        cue.Contains("[N]", StringComparison.Ordinal) ||
                        cue.Contains("[P]", StringComparison.Ordinal) ||
                        cue.Contains("[O]", StringComparison.Ordinal) ||
                        cue.Contains("[F7]", StringComparison.Ordinal) ||
                        cue.Contains("Catapult", StringComparison.OrdinalIgnoreCase) ||
                        cue.Contains("broadside", StringComparison.OrdinalIgnoreCase);
                    Assert.True(hasActionableHint, $"Expected actionable hotkey or naval role cue for {mode}/{phase}: '{cue}'");
                }
            }

            // Spot-check key newcomer clarity cues for Build, FloodRise, Fight, Lobby across modes
            string classicBuild = FloodHudObjectiveHelper.FormatPhaseObjectiveCue(FloodGameMode.ClassicFlood, FloodPhase.Build);
            Assert.Contains("Hammer", classicBuild, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("[N]", classicBuild, StringComparison.Ordinal);

            string classicFight = FloodHudObjectiveHelper.FormatPhaseObjectiveCue(FloodGameMode.ClassicFlood, FloodPhase.Fight);
            Assert.Contains("raft", classicFight, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("[P]", classicFight, StringComparison.Ordinal);
            Assert.Contains("Flotsam", classicFight, StringComparison.OrdinalIgnoreCase);

            string teamBuild = FloodHudObjectiveHelper.FormatPhaseObjectiveCue(FloodGameMode.TeamFlood, FloodPhase.Build);
            Assert.Contains("team", teamBuild, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("[N]", teamBuild, StringComparison.Ordinal);

            string practiceFight = FloodHudObjectiveHelper.FormatPhaseObjectiveCue(FloodGameMode.PracticeDockyard, FloodPhase.Fight);
            Assert.Contains("bot", practiceFight, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("[P]", practiceFight, StringComparison.Ordinal);

            string drakkarFight = FloodHudObjectiveHelper.FormatPhaseObjectiveCue(FloodGameMode.DrakkarWars, FloodPhase.Fight);
            Assert.Contains("Catapult", drakkarFight, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Powder Keg", drakkarFight, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("[P]", drakkarFight, StringComparison.Ordinal);

            string armadaFight = FloodHudObjectiveHelper.FormatPhaseObjectiveCue(FloodGameMode.RagnarokArmada, FloodPhase.Fight);
            Assert.Contains("5-Wave", armadaFight, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Catapult", armadaFight, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Flagship", armadaFight, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("[P]", armadaFight, StringComparison.Ordinal);

            // Unknown enum values degrade safely to valid 1-line guidance
            string unknownFallback = FloodHudObjectiveHelper.FormatPhaseObjectiveCue((FloodGameMode)999, (FloodPhase)999);
            Assert.False(string.IsNullOrWhiteSpace(unknownFallback));
            Assert.DoesNotContain("\n", unknownFallback, StringComparison.Ordinal);
        }

        [Fact]
        public void CompiledModAssembly_WiresLiveCoastReadinessObjectiveCueAndFiveUiSuppressionGates()
        {
            var (modPath, managedDir) = HookCheckTests.LocateArtifacts();
            using var resolver = new DefaultAssemblyResolver();
            resolver.AddSearchDirectory(managedDir);
            resolver.AddSearchDirectory(Path.GetDirectoryName(modPath)!);

            using var modAssembly = AssemblyDefinition.ReadAssembly(
                modPath,
                new ReaderParameters { AssemblyResolver = resolver, ReadSymbols = false });

            TypeDefinition? hostModalType = modAssembly.MainModule.GetType("ValheimFlood.UI.FloodHostMenuModal");
            TypeDefinition? hudOverlayType = modAssembly.MainModule.GetType("ValheimFlood.UI.FloodHudOverlay");

            Assert.NotNull(hostModalType);
            Assert.NotNull(hudOverlayType);

            // FloodHostMenuModal wires throttled (Time.unscaledTime) TryLocateOpenWorldCoastNear + FormatLiveCoastReadinessLine
            var hostCalls = hostModalType!.Methods
                .Where(m => m.HasBody)
                .SelectMany(m => m.Body.Instructions)
                .Select(i => i.Operand)
                .OfType<MethodReference>()
                .Select(mr => $"{mr.DeclaringType.Name}.{mr.Name}")
                .ToHashSet(StringComparer.Ordinal);

            Assert.Contains("CoastalHarborMath.FormatLiveCoastReadinessLine", hostCalls);
            Assert.Contains("OceanLocatorService.TryLocateOpenWorldCoastNear", hostCalls);
            Assert.Contains("Time.get_unscaledTime", hostCalls);
            Assert.Contains("FloodHudOverlay.IsExternalUiCapturingInput", hostCalls);

            // FloodHudOverlay wires FormatPhaseObjectiveCue and checks all 5 Valheim UI suppression gates
            var hudCalls = hudOverlayType!.Methods
                .Where(m => m.HasBody)
                .SelectMany(m => m.Body.Instructions)
                .Select(i => i.Operand)
                .OfType<MethodReference>()
                .Select(mr => $"{mr.DeclaringType.Name}.{mr.Name}")
                .ToHashSet(StringComparer.Ordinal);

            Assert.Contains("FloodHudObjectiveHelper.FormatPhaseObjectiveCue", hudCalls);

            MethodDefinition? uiGateMethod = hudOverlayType.Methods.FirstOrDefault(m => m.Name == "IsExternalUiCapturingInput");
            Assert.NotNull(uiGateMethod);
            var gateCalls = uiGateMethod!.Body.Instructions
                .Select(i => i.Operand)
                .OfType<MethodReference>()
                .Select(mr => $"{mr.DeclaringType.Name}.{mr.Name}")
                .ToHashSet(StringComparer.Ordinal);

            Assert.Contains("Console.IsVisible", gateCalls);
            Assert.Contains("Chat.HasFocus", gateCalls);
            Assert.Contains("TextInput.IsVisible", gateCalls);
            Assert.Contains("Minimap.IsOpen", gateCalls);
            Assert.Contains("Menu.IsVisible", gateCalls);
        }

        private static byte[] BuildPacketWithTrailingOrigin(int baseLen, float ox, float oy, float oz)
        {
            using var ms = new MemoryStream(baseLen + 12);
            using (var bw = new BinaryWriter(ms, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                bw.Write(new byte[baseLen]);
                bw.Write(ox);
                bw.Write(oy);
                bw.Write(oz);
            }

            return ms.ToArray();
        }
    }
}
