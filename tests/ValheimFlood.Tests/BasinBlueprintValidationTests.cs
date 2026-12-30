#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Mono.Cecil;
using ValheimFlood.Arena;
using Xunit;

namespace ValheimFlood.Tests
{
    public class BasinBlueprintValidationTests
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

        [Theory]
        [InlineData("MeadhallBasin")]
        [InlineData("DvergrAtoll")]
        [InlineData("AshlandsCaldera")]
        [InlineData("DeepNorthIceFjord")]
        [InlineData("SunkenSwampCrypts")]
        [InlineData("PlainsFulingLagoon")]
        public void SourceBlueprintFile_ParsesAndValidatesWithZeroErrors(string basinName)
        {
            string repoRoot = HookCheckTests.FindRepoRoot();
            string path = Path.Combine(repoRoot, "src", "ValheimFlood", "Arena", "DefaultArenas", basinName + ".blueprint");
            Assert.True(File.Exists(path), $"Missing built-in basin blueprint: {path}");

            string raw = File.ReadAllText(path, Encoding.UTF8);
            BasinBlueprintData data = BasinBlueprintParser.Parse(raw, basinName);

            Assert.Equal(basinName, data.Name);
            Assert.True(
                data.Pieces.Count >= BasinBlueprintParser.MinimumPieceCount,
                $"Basin '{basinName}' has {data.Pieces.Count} pieces (minimum {BasinBlueprintParser.MinimumPieceCount}).");

            bool valid = BasinBlueprintParser.ValidateBlueprint(data, out List<string> errors);
            Assert.True(valid, $"Blueprint '{basinName}' failed validation:\n" + string.Join("\n", errors));
            Assert.Empty(errors);
        }

        [Fact]
        public void CompiledModAssembly_EmbedsAllSixValidatedBasinBlueprints()
        {
            Assert.Equal(6, BuiltInBasinNames.Length);
            string repoRoot = HookCheckTests.FindRepoRoot();
            var (modPath, _) = HookCheckTests.LocateArtifacts();

            using var modAssembly = AssemblyDefinition.ReadAssembly(modPath, new ReaderParameters { ReadSymbols = false });
            var embeddedResources = modAssembly.MainModule.Resources
                .OfType<EmbeddedResource>()
                .ToList();

            foreach (string basinName in BuiltInBasinNames)
            {
                string suffix = $".{basinName}.blueprint";
                EmbeddedResource? res = embeddedResources.FirstOrDefault(r =>
                    r.Name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
                Assert.True(
                    res != null,
                    $"ValheimFlood.dll is missing EmbeddedResource ending with '{suffix}'. Found: [{string.Join(", ", embeddedResources.Select(r => r.Name))}]");

                byte[] embeddedBytes = res!.GetResourceData();
                string embeddedText = Encoding.UTF8.GetString(embeddedBytes);

                BasinBlueprintData parsed = BasinBlueprintParser.Parse(embeddedText, basinName);
                Assert.Equal(basinName, parsed.Name);
                bool valid = BasinBlueprintParser.ValidateBlueprint(parsed, out List<string> errors);
                Assert.True(valid, $"Embedded blueprint '{basinName}' failed validation:\n" + string.Join("\n", errors));
                Assert.Empty(errors);

                // Verify embedded bytes match the source .blueprint on disk verbatim
                string diskPath = Path.Combine(repoRoot, "src", "ValheimFlood", "Arena", "DefaultArenas", basinName + ".blueprint");
                byte[] diskBytes = File.ReadAllBytes(diskPath);
                Assert.Equal(diskBytes, embeddedBytes);
            }
        }

        [Theory]
        [InlineData("grausten_floor_2x2", "Piece_grausten_floor_2x2")]
        [InlineData("grausten_wall_2x2", "Piece_grausten_wall_2x2")]
        [InlineData("grausten_pillar_medium", "Piece_grausten_pillarbase_medium")]
        [InlineData("wood_wall", "woodwall")]
        [InlineData("stone_floor", "stone_floor_2x2")]
        [InlineData("Piece_grausten_floor_2x2", "Piece_grausten_floor_2x2")]
        [InlineData("woodwall", "woodwall")]
        [InlineData("piece_icecube", "piece_icecube")]
        public void ResolveStaticPrefabName_MapsValheim10CaseSensitiveAliasesCorrectly(string input, string expected)
        {
            string resolved = BasinBlueprintParser.ResolveStaticPrefabName(input);
            Assert.Equal(expected, resolved);
            Assert.True(
                BasinBlueprintParser.AllowedStaticPrefabs.Contains(resolved),
                $"Canonical Valheim 1.0 prefab '{resolved}' must be present in BasinBlueprintParser.AllowedStaticPrefabs.");
        }

        [Theory]
        [InlineData("MeadhallBasin")]
        [InlineData("DvergrAtoll")]
        [InlineData("AshlandsCaldera")]
        [InlineData("DeepNorthIceFjord")]
        [InlineData("SunkenSwampCrypts")]
        [InlineData("PlainsFulingLagoon")]
        public void BuiltInBasin_AllPiecePrefabsResolveToAllowedCanonicalIds(string basinName)
        {
            string repoRoot = HookCheckTests.FindRepoRoot();
            string path = Path.Combine(repoRoot, "src", "ValheimFlood", "Arena", "DefaultArenas", basinName + ".blueprint");
            BasinBlueprintData parsed = BasinBlueprintParser.Parse(File.ReadAllText(path, Encoding.UTF8), basinName);

            Assert.NotEmpty(parsed.Pieces);
            foreach (BlueprintPieceEntry entry in parsed.Pieces)
            {
                string canonical = BasinBlueprintParser.ResolveStaticPrefabName(entry.PrefabName);
                Assert.False(string.IsNullOrWhiteSpace(canonical));
                Assert.True(
                    BasinBlueprintParser.AllowedStaticPrefabs.Contains(canonical),
                    $"Basin '{basinName}' piece '{entry.PrefabName}' resolved to '{canonical}' which is not in AllowedStaticPrefabs.");
            }
        }

        [Fact]
        public void AllowedStaticPrefabs_IncludesPhase3BiomeAndCanonicalPrefabs()
        {
            string[] required =
            {
                "piece_icecube",
                "piece_groundtorch_blue",
                "iron_grate",
                "Piece_grausten_floor_2x2",
                "Piece_grausten_wall_2x2",
                "Piece_grausten_pillarbase_medium",
                "woodwall",
                "stone_floor_2x2"
            };

            foreach (string prefab in required)
            {
                Assert.Contains(prefab, BasinBlueprintParser.AllowedStaticPrefabs);
            }
        }

        [Fact]
        public void Validator_RejectsDisallowedPrefabs_OutOfBounds_AndBuildBayIntrusions()
        {
            var sb = new StringBuilder();
            sb.AppendLine("#Name:InvalidTestBasin");
            sb.AppendLine("#PIECES");
            // 20 valid perimeter pieces first
            for (int i = 0; i < 20; i++)
            {
                sb.AppendLine($"stone_pillar;Building;{-40 + i * 4};2;-40;0;0;0;1");
            }
            // Disallowed prefab
            sb.AppendLine("guard_stone;Building;0;2;0;0;0;0;1");
            // Unknown non-allowlisted prefab
            sb.AppendLine("piece_workbench;Building;2;2;0;0;0;0;1");
            // Out of +/-46m footprint
            sb.AppendLine("stone_pillar;Building;50;2;0;0;0;0;1");
            // Intruding directly onto Build Bay #1 (-22, -22)
            sb.AppendLine("wood_floor;Building;-22;5.5;-22;0;0;0;1");

            BasinBlueprintData parsed = BasinBlueprintParser.Parse(sb.ToString(), "InvalidTestBasin");
            bool valid = BasinBlueprintParser.ValidateBlueprint(parsed, out List<string> errors);

            Assert.False(valid);
            Assert.Contains(errors, e => e.Contains("guard_stone", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(errors, e => e.Contains("piece_workbench", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(errors, e => e.Contains("exceeds", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(errors, e => e.Contains("build bay #1", StringComparison.OrdinalIgnoreCase));
        }

        [Fact]
        public void Validator_RejectsTooFewPieces()
        {
            string tiny = "#Name:TinyBasin\n#PIECES\nstone_pillar;Building;-40;2;-40;0;0;0;1\n";
            BasinBlueprintData parsed = BasinBlueprintParser.Parse(tiny, "TinyBasin");

            bool valid = BasinBlueprintParser.ValidateBlueprint(parsed, out List<string> errors);
            Assert.False(valid);
            Assert.Contains(errors, e => e.Contains("minimum", StringComparison.OrdinalIgnoreCase));
        }
    }
}
