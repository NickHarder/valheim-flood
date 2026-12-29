#nullable disable
using System;
using System.Collections.Generic;

namespace ValheimFlood.Core
{
    public sealed class StarterRaftPieceOffset
    {
        public string PrefabName { get; set; } = string.Empty;
        public float OffsetX { get; set; }
        public float OffsetY { get; set; }
        public float OffsetZ { get; set; }
        public float YawDeg { get; set; }

        public StarterRaftPieceOffset()
        {
        }

        public StarterRaftPieceOffset(string prefabName, float offsetX, float offsetY, float offsetZ, float yawDeg = 0f)
        {
            PrefabName = prefabName ?? string.Empty;
            OffsetX = offsetX;
            OffsetY = offsetY;
            OffsetZ = offsetZ;
            YawDeg = yawDeg;
        }
    }

    public sealed class StarterRaftTemplate
    {
        public string Id { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public int CostGold { get; set; }
        public int MinRound { get; set; } = 1;
        public bool IsEmergencyAuto { get; set; }
        public IReadOnlyList<StarterRaftPieceOffset> Pieces { get; set; } = Array.Empty<StarterRaftPieceOffset>();
    }

    /// <summary>
    /// Pure-C# catalog of 1-click pre-built starter raft blueprints and the automatic 80g emergency life-raft.
    /// Every template forms a single buoyant connected component centered on the team dry-dock bay origin.
    /// </summary>
    public static class StarterRaftCatalog
    {
        private static readonly StarterRaftTemplate PineSkiffTemplate = new StarterRaftTemplate
        {
            Id = "pine_skiff",
            DisplayName = "Pine Skiff",
            Description = "Fast 2x2 float deck with front and side pine gunwales.",
            CostGold = 250,
            MinRound = 1,
            IsEmergencyAuto = false,
            Pieces = new[]
            {
                new StarterRaftPieceOffset("wood_floor", -1.0f, 0.0f, -1.0f, 0f),
                new StarterRaftPieceOffset("wood_floor",  1.0f, 0.0f, -1.0f, 0f),
                new StarterRaftPieceOffset("wood_floor", -1.0f, 0.0f,  1.0f, 0f),
                new StarterRaftPieceOffset("wood_floor",  1.0f, 0.0f,  1.0f, 0f),
                new StarterRaftPieceOffset("wood_wall",   0.0f, 1.0f,  2.0f, 0f),
                new StarterRaftPieceOffset("wood_wall",  -2.0f, 1.0f,  0.0f, 90f),
                new StarterRaftPieceOffset("wood_wall",   2.0f, 1.0f,  0.0f, 90f)
            }
        };

        private static readonly StarterRaftTemplate CorewoodBargeTemplate = new StarterRaftTemplate
        {
            Id = "corewood_barge",
            DisplayName = "Corewood Bulwark Barge",
            Description = "Sturdy 2x2 pine hull ringed with corewood log bulwarks and a central timber crossbeam.",
            CostGold = 440,
            MinRound = 1,
            IsEmergencyAuto = false,
            Pieces = new[]
            {
                new StarterRaftPieceOffset("wood_floor",   -1.0f, 0.0f, -1.0f, 0f),
                new StarterRaftPieceOffset("wood_floor",    1.0f, 0.0f, -1.0f, 0f),
                new StarterRaftPieceOffset("wood_floor",   -1.0f, 0.0f,  1.0f, 0f),
                new StarterRaftPieceOffset("wood_floor",    1.0f, 0.0f,  1.0f, 0f),
                new StarterRaftPieceOffset("wood_logwall",  0.0f, 0.5f,  2.0f, 0f),
                new StarterRaftPieceOffset("wood_logwall",  0.0f, 0.5f, -2.0f, 0f),
                new StarterRaftPieceOffset("wood_logwall", -2.0f, 0.5f,  0.0f, 90f),
                new StarterRaftPieceOffset("wood_logwall",  2.0f, 0.5f,  0.0f, 90f),
                new StarterRaftPieceOffset("wood_beam",     0.0f, 0.2f,  0.0f, 0f)
            }
        };

        private static readonly StarterRaftTemplate MarbleCitadelTemplate = new StarterRaftTemplate
        {
            Id = "marble_citadel",
            DisplayName = "Marble Citadel",
            Description = "Boiling-tide-immune black marble core with 4 pine outriggers, a stone bunker wall, and timber bracing.",
            CostGold = 760,
            MinRound = 2,
            IsEmergencyAuto = false,
            Pieces = new[]
            {
                new StarterRaftPieceOffset("blackmarble_floor", -1.0f, 0.0f,  0.0f, 0f),
                new StarterRaftPieceOffset("blackmarble_floor",  1.0f, 0.0f,  0.0f, 0f),
                new StarterRaftPieceOffset("wood_floor",        -1.0f, 0.0f, -2.0f, 0f),
                new StarterRaftPieceOffset("wood_floor",         1.0f, 0.0f, -2.0f, 0f),
                new StarterRaftPieceOffset("wood_floor",        -1.0f, 0.0f,  2.0f, 0f),
                new StarterRaftPieceOffset("wood_floor",         1.0f, 0.0f,  2.0f, 0f),
                new StarterRaftPieceOffset("stone_wall_2x1",     0.0f, 1.0f,  1.5f, 0f),
                new StarterRaftPieceOffset("wood_beam",         -1.0f, 0.2f, -1.0f, 0f),
                new StarterRaftPieceOffset("wood_beam",          1.0f, 0.2f,  1.0f, 0f)
            }
        };

        private static readonly StarterRaftTemplate EmergencyLifeRaftTemplate = new StarterRaftTemplate
        {
            Id = "emergency_liferaft",
            DisplayName = "Emergency Life-Raft",
            Description = "Automatic 2-tile pine safety raft deployed at flood start if your bay is empty.",
            CostGold = 80,
            MinRound = 1,
            IsEmergencyAuto = true,
            Pieces = new[]
            {
                new StarterRaftPieceOffset("wood_floor", -1.0f, 0.0f, 0.0f, 0f),
                new StarterRaftPieceOffset("wood_floor",  1.0f, 0.0f, 0.0f, 0f)
            }
        };

        private static readonly StarterRaftTemplate[] AllTemplatesArray =
        {
            PineSkiffTemplate,
            CorewoodBargeTemplate,
            MarbleCitadelTemplate,
            EmergencyLifeRaftTemplate
        };

        private static readonly StarterRaftTemplate[] ShopTemplatesArray =
        {
            PineSkiffTemplate,
            CorewoodBargeTemplate,
            MarbleCitadelTemplate
        };

        private static readonly Dictionary<string, StarterRaftTemplate> TemplatesById;

        static StarterRaftCatalog()
        {
            TemplatesById = new Dictionary<string, StarterRaftTemplate>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < AllTemplatesArray.Length; i++)
            {
                TemplatesById[AllTemplatesArray[i].Id] = AllTemplatesArray[i];
            }
        }

        public static IReadOnlyList<StarterRaftTemplate> AllTemplates => AllTemplatesArray;
        public static IReadOnlyList<StarterRaftTemplate> ShopTemplates => ShopTemplatesArray;
        public static StarterRaftTemplate EmergencyLifeRaft => EmergencyLifeRaftTemplate;

        public static bool TryGetTemplate(string id, out StarterRaftTemplate template)
        {
            template = null;
            if (string.IsNullOrWhiteSpace(id))
            {
                return false;
            }

            return TemplatesById.TryGetValue(id.Trim(), out template);
        }
    }
}
