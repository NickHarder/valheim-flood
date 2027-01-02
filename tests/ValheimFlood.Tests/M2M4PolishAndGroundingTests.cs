#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Mono.Cecil;
using Mono.Cecil.Cil;
using ValheimFlood.Arena;
using ValheimFlood.Core;
using Xunit;

namespace ValheimFlood.Tests
{
    /// <summary>
    /// Unit and Mono.Cecil 0.11.6 static tests for M2 + M4 + Shot 07 polish:
    /// - P0 Hoverable $KEY_Use localization & 3-method compliance
    /// - P0 Shot 07 Sail unfurled scale on Ship.Speed.Stop (only reefs on MastStagesRemaining == 0)
    /// - P0 Tightened ShouldHideOverlappingStarterDeckPlank (localY <= 0.48f) & integer seaworthiness display
    /// - M2 All-6-basins light grounding, CoastalOcean orphan pruning (DeepNorthIceFjord & AshlandsCaldera),
    ///   zero nonexistent piece_brazier_standing01, and dry-land / biome-matched Shoreline Overlook theming
    /// - M4 Dynamic keycap formatting, [F7] How to Play & Keybinds tab, FlotsamCrate 3.8m MaterialPropertyBlock
    ///   proximity glow, and zero Renderer.material/materials in Update/LateUpdate
    /// </summary>
    public class M2M4PolishAndGroundingTests
    {
        private static readonly string[] BuiltInBasinNames =
        {
            "MeadhallBasin",
            "DvergrAtoll",
            "AshlandsCaldera",
            "DeepNorthIceFjord",
            "SunkenSwampCrypts",
            "PlainsFulingLagoon"
        };

        // =================================================================
        // 1. P0 Shot 07 Sail Unfurled Scale & Barge Hull Polish
        // =================================================================

        [Fact]
        public void SailScaleMath_StaysUnfurledOnShipStopAndOnlyReefsWhenDemasted()
        {
            // Anchored/stopped vessels with intact masts NEVER squash to 0.42f!
            Assert.Equal(1.0f, FloodShipwrightMath.ComputeSailTargetScaleY(isShipStopped: true, mastStagesRemaining: 3), precision: 3);
            Assert.Equal(1.0f, FloodShipwrightMath.ComputeSailTargetScaleY(isShipStopped: true, mastStagesRemaining: 2), precision: 3);
            Assert.Equal(1.0f, FloodShipwrightMath.ComputeSailTargetScaleY(isShipStopped: true, mastStagesRemaining: 1), precision: 3);

            // Moving vessels with intact masts keep full 1.0f height
            Assert.Equal(1.0f, FloodShipwrightMath.ComputeSailTargetScaleY(isShipStopped: false, mastStagesRemaining: 3), precision: 3);
            Assert.Equal(1.0f, FloodShipwrightMath.ComputeSailTargetScaleY(isShipStopped: false, mastStagesRemaining: 1), precision: 3);

            // ONLY reefs down to 0.42f when MastStagesRemaining == 0
            Assert.Equal(0.42f, FloodShipwrightMath.ComputeSailTargetScaleY(isShipStopped: false, mastStagesRemaining: 0), precision: 3);
            Assert.Equal(0.42f, FloodShipwrightMath.ComputeSailTargetScaleY(isShipStopped: true, mastStagesRemaining: 0), precision: 3);

            // Gentle idle breeze billow when stopped vs full billow when sailing vs minimal when demasted
            float idleBillow = FloodShipwrightMath.ComputeSailBillowAmplitude(isShipStopped: true, mastStagesRemaining: 3);
            float sailBillow = FloodShipwrightMath.ComputeSailBillowAmplitude(isShipStopped: false, mastStagesRemaining: 3);
            float demastedBillow = FloodShipwrightMath.ComputeSailBillowAmplitude(isShipStopped: false, mastStagesRemaining: 0);

            Assert.True(idleBillow > demastedBillow, "Stopped intact sail must have gentle idle breeze billow.");
            Assert.True(sailBillow > idleBillow, "Sailing vessel must billow fuller than stopped vessel.");
            Assert.Equal(0.18f, sailBillow, precision: 3);

            // Amplified yardarm trim swings ±18°–22° under full sail while staying relaxed when stopped
            float stoppedTrim = Math.Abs(FloodShipwrightMath.ComputeSailYardarmTrimDeg(
                isShipStopped: true, isFullSpeed: false, mastStagesRemaining: 3, windSignedDeg: 25f, rudderValue: -0.95f));
            float fullStarboardTrim = FloodShipwrightMath.ComputeSailYardarmTrimDeg(
                isShipStopped: false, isFullSpeed: true, mastStagesRemaining: 3, windSignedDeg: 10f, rudderValue: 0.98f);
            float fullPortTrim = FloodShipwrightMath.ComputeSailYardarmTrimDeg(
                isShipStopped: false, isFullSpeed: true, mastStagesRemaining: 3, windSignedDeg: -10f, rudderValue: -0.98f);
            float demastedTrim = FloodShipwrightMath.ComputeSailYardarmTrimDeg(
                isShipStopped: false, isFullSpeed: true, mastStagesRemaining: 0, windSignedDeg: 30f, rudderValue: 1.0f);

            Assert.True(stoppedTrim <= 5.5f, $"Stopped yardarm trim should stay relaxed, got {stoppedTrim}");
            Assert.InRange(fullStarboardTrim, 18.0f, 22.0f);
            Assert.InRange(fullPortTrim, -22.0f, -18.0f);
            Assert.Equal(0.0f, demastedTrim, precision: 3);
        }

        [Fact]
        public void BallistaRecoilProfile_Hits024mPeakWith65DegPitchAnd090BowSnapThenSettlesCleanly()
        {
            // t=0 rest
            FloodShipwrightMath.ComputeBallistaRecoilProfile(0.0f, out float s0, out float p0, out float x0);
            Assert.Equal(0.0f, s0, precision: 3);
            Assert.Equal(0.0f, p0, precision: 3);
            Assert.Equal(1.0f, x0, precision: 3);

            // t=0.05s peak kickback
            FloodShipwrightMath.ComputeBallistaRecoilProfile(0.05f, out float sPeak, out float pPeak, out float xPeak);
            Assert.Equal(0.24f, sPeak, precision: 3);
            Assert.Equal(6.5f, pPeak, precision: 3);
            Assert.Equal(0.90f, xPeak, precision: 3);

            // t=0.06s..0.13s brief hold near peak
            FloodShipwrightMath.ComputeBallistaRecoilProfile(0.06f, out float sHold, out float pHold, out float xHold);
            Assert.InRange(sHold, 0.225f, 0.24f);
            Assert.InRange(pHold, 6.1f, 6.5f);
            Assert.InRange(xHold, 0.90f, 0.906f);

            // t=0.34s mid-return
            FloodShipwrightMath.ComputeBallistaRecoilProfile(0.34f, out float sMid, out float pMid, out float xMid);
            Assert.InRange(sMid, 0.08f, 0.16f);
            Assert.InRange(pMid, 2.0f, 4.5f);
            Assert.InRange(xMid, 0.93f, 0.97f);

            // t=0.55s cleanly returned to rest
            FloodShipwrightMath.ComputeBallistaRecoilProfile(0.55f, out float sEnd, out float pEnd, out float xEnd);
            Assert.Equal(0.0f, sEnd, precision: 3);
            Assert.Equal(0.0f, pEnd, precision: 3);
            Assert.Equal(1.0f, xEnd, precision: 3);
        }

        [Theory]
        [InlineData("wood_floor", 0.00f, true)]
        [InlineData("wood_floor", 0.25f, true)]
        [InlineData("wood_floor", 0.48f, true)]
        [InlineData("wood_floor", 0.49f, false)]
        [InlineData("wood_floor_1x1", 0.47f, true)]
        [InlineData("raft_floor", 0.48f, true)]
        [InlineData("wood_wall", 0.20f, false)]
        [InlineData("darkwood_wall", 0.45f, false)]
        [InlineData("wood_stair", 0.30f, false)]
        [InlineData("piece_chest_wood", 0.40f, false)]
        [InlineData("piece_turret", 0.40f, false)]
        public void ShouldHideOverlappingStarterDeckPlank_TightenedTo048mThreshold(
            string prefabName,
            float localY,
            bool expectedHide)
        {
            Assert.Equal(expectedHide, FloodShipwrightMath.ShouldHideOverlappingStarterDeckPlank(prefabName, localY));
        }

        [Theory]
        [InlineData(6, 205, true, "", "Seaworthy (+21)")]
        [InlineData(6, 125, true, "", "Seaworthy (+13)")]
        [InlineData(6, 100, true, "", "Seaworthy (+10)")]
        [InlineData(4, 0, true, "", "Seaworthy (0)")]
        [InlineData(4, -30, false, "", "Sinking (-3)")]
        [InlineData(4, -15, false, "", "Sinking (-2)")]
        [InlineData(0, 0, false, "War Longship", "War Longship (Seaworthy)")]
        [InlineData(0, 0, false, "", "No Raft Yet")]
        public void FormatFloodBuoyancyStatus_RoundsToCleanIntegerDisplay(
            int pieces,
            int netDeci,
            bool isAfloat,
            string hullName,
            string expected)
        {
            string actual = FloodHudObjectiveHelper.FormatFloodBuoyancyStatus(pieces, netDeci, isAfloat, hullName);
            Assert.Equal(expected, actual);
            Assert.DoesNotContain(".", actual, StringComparison.Ordinal);
        }

        // =================================================================
        // 2. M2 All-6-Basins Light Grounding & CoastalOcean Orphan Pruning
        // =================================================================

        [Theory]
        [InlineData("MeadhallBasin")]
        [InlineData("DvergrAtoll")]
        [InlineData("AshlandsCaldera")]
        [InlineData("DeepNorthIceFjord")]
        [InlineData("SunkenSwampCrypts")]
        [InlineData("PlainsFulingLagoon")]
        public void AllSixBasins_HaveZeroFloatingBalconyOrCornerLights(string basinName)
        {
            string repoRoot = HookCheckTests.FindRepoRoot();
            string path = Path.Combine(repoRoot, "src", "ValheimFlood", "Arena", "DefaultArenas", basinName + ".blueprint");
            BasinBlueprintData blueprint = BasinBlueprintParser.Parse(File.ReadAllText(path, Encoding.UTF8), basinName);

            bool valid = BasinBlueprintParser.ValidateBlueprint(blueprint, out List<string> errors);
            Assert.True(valid, $"Basin '{basinName}' validation failed: {string.Join("; ", errors)}");

            var lightPieces = blueprint.Pieces
                .Where(p => IsLightPrefab(p.PrefabName))
                .ToList();
            Assert.NotEmpty(lightPieces);

            var structuralPieces = blueprint.Pieces
                .Where(p => !IsLightPrefab(p.PrefabName))
                .ToList();

            foreach (BlueprintPieceEntry light in lightPieces)
            {
                bool hasDirectSupport = structuralPieces.Any(s =>
                {
                    float dx = Math.Abs(light.PosX - s.PosX);
                    float dz = Math.Abs(light.PosZ - s.PosZ);
                    float dy = light.PosY - s.PosY;
                    return dx <= 0.5f && dz <= 0.5f && dy >= -0.05f && dy <= 3.5f;
                });

                Assert.True(
                    hasDirectSupport,
                    $"Basin '{basinName}' has floating light '{light.PrefabName}' at ({light.PosX}, {light.PosY}, {light.PosZ}) with no structural support directly underneath.");
            }
        }

        [Fact]
        public void CoastalOceanBlueprintFilter_PrunesOrphanedDebrisInDeepNorthAndAshlandsWhilePreservingTruthTable()
        {
            // Verify truth-table invariant stays untouched
            Assert.False(CoastalHarborMath.ShouldSkipCoastalBlueprintPiece("stone_pillar", 35.5f));
            Assert.True(CoastalHarborMath.ShouldSkipCoastalBlueprintPiece("stone_pillar", 30.5f));
            Assert.False(CoastalHarborMath.ShouldSkipCoastalBlueprintPiece("wood_floor", 32.2f));
            Assert.True(CoastalHarborMath.ShouldSkipCoastalBlueprintPiece("wood_floor", 25.5f));

            string repoRoot = HookCheckTests.FindRepoRoot();
            const float ox = -3840f;
            const float oy = CoastalHarborMath.CoastalBasinOriginY; // 25.5m
            const float oz = 4224f;
            float DeepWaterSeabed(float _, float __) => 22.0f;

            // 1. DeepNorthIceFjord: zero floating icecubes, central beacons, or corner torches over water
            string icePath = Path.Combine(repoRoot, "src", "ValheimFlood", "Arena", "DefaultArenas", "DeepNorthIceFjord.blueprint");
            BasinBlueprintData iceBp = BasinBlueprintParser.Parse(File.ReadAllText(icePath, Encoding.UTF8), "DeepNorthIceFjord");
            List<BlueprintPieceEntry> iceCoastal = BasinBlueprintParser.FilterCoastalBlueprintPieces(iceBp, ox, oy, oz, DeepWaterSeabed);

            Assert.DoesNotContain(iceCoastal, p => p.PrefabName.Equals("piece_icecube", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(iceCoastal, p => Math.Abs(p.PosZ) < 28f); // zero orphaned central debris over water
            Assert.DoesNotContain(iceCoastal, p => Math.Abs(p.PosX) >= 38f); // zero orphaned corner spire beacons
            Assert.Contains(iceCoastal, p => p.PrefabName.Equals("stone_floor", StringComparison.OrdinalIgnoreCase) && Math.Abs(p.PosZ + 36f) < 0.1f);

            // 2. AshlandsCaldera: zero orphaned central darkwood_beams over water
            string ashPath = Path.Combine(repoRoot, "src", "ValheimFlood", "Arena", "DefaultArenas", "AshlandsCaldera.blueprint");
            BasinBlueprintData ashBp = BasinBlueprintParser.Parse(File.ReadAllText(ashPath, Encoding.UTF8), "AshlandsCaldera");
            List<BlueprintPieceEntry> ashCoastal = BasinBlueprintParser.FilterCoastalBlueprintPieces(ashBp, ox, oy, oz, DeepWaterSeabed);

            Assert.DoesNotContain(ashCoastal, p => p.PrefabName.Equals("darkwood_beam", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(ashCoastal, p => Math.Abs(p.PosZ) < 28f);
            Assert.Contains(ashCoastal, p => p.PrefabName.Equals("grausten_floor_2x2", StringComparison.OrdinalIgnoreCase) && Math.Abs(p.PosZ + 36f) < 0.1f);

            // 3. All 6 basins over open coastal water: every surviving piece is strictly on the piling-supported South balcony (z in [-37, -34])
            foreach (string basinName in BuiltInBasinNames)
            {
                string path = Path.Combine(repoRoot, "src", "ValheimFlood", "Arena", "DefaultArenas", basinName + ".blueprint");
                BasinBlueprintData bp = BasinBlueprintParser.Parse(File.ReadAllText(path, Encoding.UTF8), basinName);
                List<BlueprintPieceEntry> coastalPieces = BasinBlueprintParser.FilterCoastalBlueprintPieces(bp, ox, oy, oz, DeepWaterSeabed);

                Assert.NotEmpty(coastalPieces);
                foreach (BlueprintPieceEntry piece in coastalPieces)
                {
                    Assert.True(
                        piece.PosZ <= -34.5f && piece.PosZ >= -37.0f && Math.Abs(piece.PosX) <= 7.0f,
                        $"Basin '{basinName}' left orphaned CoastalOcean piece '{piece.PrefabName}' at ({piece.PosX}, {piece.PosY}, {piece.PosZ}) over open water.");
                }
            }
        }

        [Fact]
        public void ShorelineOverlookDryLandGuardAndBiomeTheming_PreventsUnderwaterAndMismatchedProps()
        {
            // Dry-land guard rejects submerged / wave-washed coordinates (< 30.5m) and NaN
            Assert.False(CoastalHarborMath.IsDryLandOverlookPropPosition(25.0f));
            Assert.False(CoastalHarborMath.IsDryLandOverlookPropPosition(30.0f));
            Assert.False(CoastalHarborMath.IsDryLandOverlookPropPosition(30.49f));
            Assert.False(CoastalHarborMath.IsDryLandOverlookPropPosition(float.NaN));
            Assert.True(CoastalHarborMath.IsDryLandOverlookPropPosition(30.5f));
            Assert.True(CoastalHarborMath.IsDryLandOverlookPropPosition(35.2f));

            // Biome-matched theming across all 6 basins with zero nonexistent piece_brazier_standing01
            CoastalOverlookTheme iceTheme = CoastalHarborMath.GetOverlookThemeForBasin("DeepNorthIceFjord");
            Assert.Equal("piece_groundtorch_blue", iceTheme.FirePrefabs[0]);
            Assert.DoesNotContain("fire_pit", iceTheme.FirePrefabs);
            Assert.Equal("stone_pillar", iceTheme.PostPrefabs[0]);

            CoastalOverlookTheme ashTheme = CoastalHarborMath.GetOverlookThemeForBasin("AshlandsCaldera");
            Assert.Equal("piece_brazierfloor01", ashTheme.FirePrefabs[0]);
            Assert.DoesNotContain("fire_pit", ashTheme.FirePrefabs);
            Assert.Equal("Piece_grausten_floor_2x2", ashTheme.BenchPrefabs[0]);
            Assert.Equal("Piece_grausten_pillarbase_medium", ashTheme.PostPrefabs[0]);

            CoastalOverlookTheme swampTheme = CoastalHarborMath.GetOverlookThemeForBasin("SunkenSwampCrypts");
            Assert.Equal("piece_groundtorch_green", swampTheme.FirePrefabs[0]);

            CoastalOverlookTheme dvergrTheme = CoastalHarborMath.GetOverlookThemeForBasin("DvergrAtoll");
            Assert.Equal("piece_dvergr_lantern", dvergrTheme.FirePrefabs[0]);

            foreach (string basinName in BuiltInBasinNames)
            {
                CoastalOverlookTheme theme = CoastalHarborMath.GetOverlookThemeForBasin(basinName);
                Assert.DoesNotContain("piece_brazier_standing01", theme.FirePrefabs);
                Assert.DoesNotContain("piece_brazier_standing01", theme.BenchPrefabs);
                Assert.DoesNotContain("piece_brazier_standing01", theme.BannerPrefabs);
                Assert.DoesNotContain("piece_brazier_standing01", theme.PostPrefabs);
            }
        }

        // =================================================================
        // 3. M4 Dynamic Keycap Formatting
        // =================================================================

        [Theory]
        [InlineData("F7", "F7")]
        [InlineData("N", "N")]
        [InlineData("None", "Unbound")]
        [InlineData("Escape", "Esc")]
        [InlineData("Return", "Enter")]
        [InlineData("KeypadEnter", "Num Enter")]
        [InlineData("LeftShift", "Shift")]
        [InlineData("RightControl", "Ctrl")]
        [InlineData("Mouse0", "LMB")]
        [InlineData("Mouse1", "RMB")]
        [InlineData("Mouse2", "MMB")]
        [InlineData("Alpha4", "4")]
        [InlineData("Keypad7", "Num 7")]
        [InlineData("BackQuote", "`")]
        public void DynamicKeycapFormatter_FormatsKeyCodeNamesCleanly(string rawKeyName, string expected)
        {
            Assert.Equal(expected, FloodKeycapFormatter.FormatKeyCodeName(rawKeyName));
            Assert.Equal("[" + expected + "]", FloodKeycapFormatter.FormatKeyBracket(rawKeyName));
        }

        [Fact]
        public void DynamicKeycapFormatter_ReplacesAndSwapsKeyTokensWithoutCollision()
        {
            string cue = FloodHudObjectiveHelper.FormatPhaseObjectiveCue(
                FloodGameMode.RagnarokArmada,
                FloodPhase.Fight,
                menuKeyLabel: "F8",
                shopKeyLabel: "B",
                scoreboardKeyLabel: "Tab",
                utilityKeyLabel: "G");

            Assert.Contains("[G]", cue, StringComparison.Ordinal);
            Assert.DoesNotContain("[P]", cue, StringComparison.Ordinal);

            // Key swap N <-> P must not collide
            string swapped = FloodKeycapFormatter.ApplyDynamicKeycaps(
                "Press [F7] Menu, [N] Shop, [O] Standings, [P] Repair",
                menuKeyLabel: "F9",
                shopKeyLabel: "P",
                scoreboardKeyLabel: "Tab",
                utilityKeyLabel: "N");

            Assert.Equal("Press [F9] Menu, [P] Shop, [Tab] Standings, [N] Repair", swapped);
        }

        // =================================================================
        // 4. Mono.Cecil 0.11.6 Static Audits on Compiled ValheimFlood.dll
        // =================================================================

        [Fact]
        public void CompiledModAssembly_ZeroNonexistentBrazier_LocalizedHoverables_SailFix_GuideTab_AndZeroMaterialLeaks()
        {
            var (modPath, managedDir) = HookCheckTests.LocateArtifacts();
            using var resolver = new DefaultAssemblyResolver();
            resolver.AddSearchDirectory(managedDir);
            resolver.AddSearchDirectory(Path.GetDirectoryName(modPath)!);

            using var modAssembly = AssemblyDefinition.ReadAssembly(
                modPath,
                new ReaderParameters { AssemblyResolver = resolver, ReadSymbols = false });

            var allTypes = EnumerateAllTypes(modAssembly.MainModule.Types).ToList();

            // 1. ZERO occurrences of nonexistent "piece_brazier_standing01" anywhere in ValheimFlood.dll
            var staleBrazierHits = new List<string>();
            foreach (TypeDefinition type in allTypes)
            {
                foreach (MethodDefinition method in type.Methods)
                {
                    if (!method.HasBody) continue;
                    foreach (Instruction instr in method.Body.Instructions)
                    {
                        if (instr.Operand is string s &&
                            s.IndexOf("piece_brazier_standing01", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            staleBrazierHits.Add($"{type.FullName}.{method.Name}: '{s}'");
                        }
                    }
                }
            }
            Assert.Empty(staleBrazierHits);

            // 2. Every Hoverable using "$KEY_Use" wraps it with Localization.Localize + fallback Replace("$KEY_Use", "E")
            string[] useKeyHoverables =
            {
                "ValheimFlood.Combat.FloodCatapultOverlayHoverable",
                "ValheimFlood.Combat.FloodBallistaHoverable",
                "ValheimFlood.Combat.FloodBargeRudderBehaviour",
                "ValheimFlood.Combat.FlotsamCrateInteractable"
            };

            foreach (string typeName in useKeyHoverables)
            {
                TypeDefinition? t = modAssembly.MainModule.GetType(typeName);
                Assert.NotNull(t);
                Assert.Contains(t!.Interfaces, i => i.InterfaceType.Name == "Hoverable");

                MethodDefinition? getHoverText = t.Methods.FirstOrDefault(m => m.Name == "GetHoverText" && m.Parameters.Count == 0);
                Assert.NotNull(getHoverText);
                Assert.True(getHoverText!.HasBody);

                var calls = getHoverText.Body.Instructions
                    .Select(i => i.Operand)
                    .OfType<MethodReference>()
                    .ToList();

                Assert.Contains(calls, mr => mr.DeclaringType.Name == "Localization" && mr.Name == "Localize");
                Assert.Contains(calls, mr => mr.DeclaringType.FullName == "System.String" && mr.Name == "Replace");
            }

            // 2b. No Hoverable.GetHoverText() anywhere returns raw "$KEY_Use" without calling Localization.Localize
            foreach (TypeDefinition type in allTypes)
            {
                if (type.IsInterface || type.IsAbstract) continue;
                if (!type.Interfaces.Any(i => i.InterfaceType.Name == "Hoverable")) continue;

                MethodDefinition? getHoverText = type.Methods.FirstOrDefault(m => m.Name == "GetHoverText" && m.Parameters.Count == 0);
                Assert.NotNull(getHoverText);
                if (!getHoverText!.HasBody) continue;

                bool mentionsKeyUse = getHoverText.Body.Instructions.Any(i =>
                    i.Operand is string s && s.Contains("$KEY_Use", StringComparison.Ordinal));
                if (mentionsKeyUse)
                {
                    bool localizes = getHoverText.Body.Instructions.Any(i =>
                        i.Operand is MethodReference mr &&
                        mr.DeclaringType.Name == "Localization" &&
                        mr.Name == "Localize");
                    Assert.True(localizes, $"{type.FullName}.GetHoverText() mentions '$KEY_Use' without calling Localization.Localize!");
                }
            }

            // 3. FloodSailWindAnimator delegates to FloodShipwrightMath.ComputeSailTargetScaleY & ComputeSailYardarmTrimDeg (never squashes stopped ship to 0.42f)
            TypeDefinition? sailAnimType = modAssembly.MainModule.GetType("ValheimFlood.Combat.FloodSailWindAnimator");
            Assert.NotNull(sailAnimType);
            MethodDefinition? sailLateUpdate = sailAnimType!.Methods.FirstOrDefault(m => m.Name == "LateUpdate");
            Assert.NotNull(sailLateUpdate);
            Assert.Contains(
                sailLateUpdate!.Body.Instructions,
                i => i.Operand is MethodReference mr &&
                     mr.DeclaringType.Name == "FloodShipwrightMath" &&
                     mr.Name == "ComputeSailTargetScaleY");
            Assert.Contains(
                sailLateUpdate.Body.Instructions,
                i => i.Operand is MethodReference mr &&
                     mr.DeclaringType.Name == "FloodShipwrightMath" &&
                     mr.Name == "ComputeSailYardarmTrimDeg");
            Assert.DoesNotContain(
                sailLateUpdate.Body.Instructions,
                i => i.OpCode == OpCodes.Ldc_R4 && i.Operand is float f && Math.Abs(f - 0.42f) < 0.001f);

            // 3b. FloodDeckBallistaAnimator delegates to ComputeBallistaRecoilProfile, and PlayShipCapsizeSinkAnimation
            //     attaches & hides anchored superstructure so zero detached deck slabs float on capsize
            TypeDefinition? ballistaAnimType = modAssembly.MainModule.GetType("ValheimFlood.Combat.FloodDeckBallistaAnimator");
            Assert.NotNull(ballistaAnimType);
            MethodDefinition? ballistaUpdate = ballistaAnimType!.Methods.FirstOrDefault(m => m.Name == "Update");
            Assert.NotNull(ballistaUpdate);
            Assert.Contains(
                ballistaUpdate!.Body.Instructions,
                i => i.Operand is MethodReference mr &&
                     mr.DeclaringType.Name == "FloodShipwrightMath" &&
                     mr.Name == "ComputeBallistaRecoilProfile");

            TypeDefinition? sfxType = modAssembly.MainModule.GetType("ValheimFlood.Audio.FloodSpatialAudioVfx");
            Assert.NotNull(sfxType);
            MethodDefinition? capsizeMethod = sfxType!.Methods.FirstOrDefault(m => m.Name == "PlayShipCapsizeSinkAnimation");
            Assert.NotNull(capsizeMethod);
            Assert.Contains(
                capsizeMethod!.Body.Instructions,
                i => i.Operand is MethodReference mr &&
                     mr.DeclaringType.Name == "DrakkarShipEngine" &&
                     mr.Name == "AttachAndHideCapsizeSuperstructure");

            TypeDefinition? drakkarType = modAssembly.MainModule.GetType("ValheimFlood.Combat.DrakkarShipEngine");
            Assert.NotNull(drakkarType);
            Assert.Contains(drakkarType!.Methods, m => m.Name == "AttachAndHideCapsizeSuperstructure");

            // 4. FlotsamCrateInteractable wires 3.8m zero-leak MaterialPropertyBlock proximity highlight in Update()
            TypeDefinition? flotsamType = modAssembly.MainModule.GetType("ValheimFlood.Combat.FlotsamCrateInteractable");
            Assert.NotNull(flotsamType);
            MethodDefinition? flotsamUpdate = flotsamType!.Methods.FirstOrDefault(m => m.Name == "Update");
            Assert.NotNull(flotsamUpdate);
            Assert.Contains(
                flotsamUpdate!.Body.Instructions,
                i => i.Operand is MethodReference mr && mr.Name == "SetPropertyBlock");
            Assert.Contains(
                flotsamUpdate.Body.Instructions,
                i => i.Operand is MethodReference mr && mr.Name == "GetPropertyBlock");

            // 5. FloodConfig exposes FormatKeyCode(KeyCode) and keeps EXACTLY 4 ConfigEntry<KeyCode> properties
            TypeDefinition? configType = modAssembly.MainModule.GetType("ValheimFlood.Config.FloodConfig");
            Assert.NotNull(configType);
            Assert.Contains(
                configType!.Methods,
                m => m.Name == "FormatKeyCode" &&
                     m.Parameters.Count == 1 &&
                     m.Parameters[0].ParameterType.Name == "KeyCode");
            int keyCodeEntries = configType.Properties.Count(p =>
                p.PropertyType is GenericInstanceType git &&
                git.ElementType.Name.StartsWith("ConfigEntry", StringComparison.Ordinal) &&
                git.GenericArguments.Count == 1 &&
                git.GenericArguments[0].Name == "KeyCode");
            Assert.Equal(4, keyCodeEntries);

            // 6. FloodHostMenuModal defines How to Play & Keybinds tab covering all 5 required topics
            TypeDefinition? hostModalType = modAssembly.MainModule.GetType("ValheimFlood.UI.FloodHostMenuModal");
            Assert.NotNull(hostModalType);
            MethodDefinition? guideTab = hostModalType!.Methods.FirstOrDefault(m => m.Name == "DrawHowToPlayAndKeybindsTab");
            Assert.NotNull(guideTab);
            string guideText = string.Join(" ", guideTab!.Body.Instructions.Where(i => i.Operand is string).Select(i => (string)i.Operand));
            Assert.Contains("RAFT BUILDING", guideText, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("SEAWORTHINESS", guideText, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("BALLISTA", guideText, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("CATAPULT", guideText, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("PLANK REPAIR", guideText, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("TEAM TREASURY", guideText, StringComparison.OrdinalIgnoreCase);

            // 7. ZERO Renderer.material / Renderer.materials calls inside any Update or LateUpdate method
            var materialLeaks = new List<string>();
            foreach (TypeDefinition type in allTypes)
            {
                foreach (MethodDefinition method in type.Methods)
                {
                    if (!method.HasBody) continue;
                    if (!string.Equals(method.Name, "Update", StringComparison.Ordinal) &&
                        !string.Equals(method.Name, "LateUpdate", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    foreach (Instruction instr in method.Body.Instructions)
                    {
                        if (instr.Operand is MethodReference mr &&
                            (mr.Name == "get_material" || mr.Name == "set_material" ||
                             mr.Name == "get_materials" || mr.Name == "set_materials") &&
                            mr.DeclaringType != null &&
                            mr.DeclaringType.Name.EndsWith("Renderer", StringComparison.Ordinal))
                        {
                            materialLeaks.Add($"{type.FullName}.{method.Name} -> {mr.FullName}");
                        }
                    }
                }
            }
            Assert.Empty(materialLeaks);
        }

        private static bool IsLightPrefab(string prefabName)
        {
            if (string.IsNullOrWhiteSpace(prefabName))
            {
                return false;
            }

            string lower = prefabName.ToLowerInvariant();
            return lower.Contains("torch") || lower.Contains("brazier") || lower.Contains("lantern");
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
    }
}
