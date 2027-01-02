#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using Jotunn.Managers;
using UnityEngine;
using UnityEngine.Rendering;
using ValheimFlood.Audio;
using ValheimFlood.Core;

namespace ValheimFlood.Combat
{
    /// <summary>
    /// Zero-ZDO custom 3D model builder for ValheimFlood (all 7 embedded Unity Left-Handed OBJ models):
    /// <list type="bullet">
    /// <item><c>flood_dragon_prow</c> — harbor pier mooring post figurehead (amber rune eyes)</item>
    /// <item><c>flood_viking_barge_hull</c> — custom sailing Raft Viking dragon-prow barge superstructure (amber rune eyes)</item>
    /// <item><c>flood_viking_square_sail</c> — billowing crimson-and-cream 5-stripe wool square sail (no emission)</item>
    /// <item><c>flood_deck_ballista</c> — Shipwright foredeck oak-and-iron Viking deck ballista</item>
    /// <item><c>flood_runic_ward_pylon</c> — Shipwright mid-deck glowing azure runic ward pylon + point light + translucent UV-sphere dome</item>
    /// <item><c>flood_barrel_pontoon_cluster</c> — 3 iron-hooped oak mead barrels lashed under pine planks for GMod-style barrel rafts</item>
    /// <item><c>flood_painted_gunwale_shield</c> — painted Norse pinwheel round shield with forged iron boss/rim (+X outward)</item>
    /// </list>
    /// Strictly headless-gated via <see cref="GUIManager.IsHeadless"/>, tagged with
    /// <see cref="HideFlags.HideAndDontSave"/>, zero colliders on ship visuals, zero <c>Queue&lt;T&gt;</c>,
    /// and zero <c>GameObject.CreatePrimitive</c>.
    /// </summary>
    public static class FloodCustomModelBuilder
    {
        public const string DragonProwObjectName = "ValheimFlood_DragonProwFigurehead";
        public const string VikingBargeHullObjectName = "ValheimFlood_VikingBargeHull";
        public const string BargeSteeringRudderObjectName = "ValheimFlood_BargeSteeringRudder";
        public const string VikingSquareSailObjectName = "ValheimFlood_VikingSquareSail";
        public const string DeckBallistaObjectName = "ValheimFlood_DeckBallista";
        public const string BallistaCarriageObjectName = "BallistaTurretCarriage";
        public const string DeckBallistaPedestalObjectName = "ValheimFlood_DeckBallistaPedestal";
        public const float ProximityHighlightDistanceMeters = 3.8f;
        public const float BallistaSplitCentroidY = 0.56f;
        public const float BallistaSwivelPivotY = 0.64f;
        public const string RunicWardPylonObjectName = "ValheimFlood_RunicWardPylon";
        public const string RunicWardDomeObjectName = "ValheimFlood_RunicWardDome";
        public const string RunicWardFresnelRimObjectName = "ValheimFlood_RunicWardFresnelRim";
        public const string RunicWardRuneRingObjectName = "ValheimFlood_RunicWardRuneRing";
        public const string RunicWardDeckRingObjectName = "ValheimFlood_RunicWardDeckRing";
        public const string BarrelPontoonClusterObjectName = "ValheimFlood_BarrelPontoonCluster";
        public const string PaintedGunwaleShieldObjectName = "ValheimFlood_PaintedGunwaleShield";

        public const string DragonProwObjResource = "ValheimFlood.Assets.CustomModels.flood_dragon_prow.obj";
        public const string DragonProwAlbedoResource = "ValheimFlood.Assets.CustomModels.flood_dragon_prow_albedo.png";
        public const string DragonProwNormalResource = "ValheimFlood.Assets.CustomModels.flood_dragon_prow_normal.png";
        public const string DragonProwEmissionResource = "ValheimFlood.Assets.CustomModels.flood_dragon_prow_emission.png";

        public const string VikingBargeHullObjResource = "ValheimFlood.Assets.CustomModels.flood_viking_barge_hull.obj";
        public const string VikingBargeHullAlbedoResource = "ValheimFlood.Assets.CustomModels.flood_viking_barge_hull_albedo.png";
        public const string VikingBargeHullNormalResource = "ValheimFlood.Assets.CustomModels.flood_viking_barge_hull_normal.png";
        public const string VikingBargeHullEmissionResource = "ValheimFlood.Assets.CustomModels.flood_viking_barge_hull_emission.png";

        public const string VikingSquareSailObjResource = "ValheimFlood.Assets.CustomModels.flood_viking_square_sail.obj";
        public const string VikingSquareSailAlbedoResource = "ValheimFlood.Assets.CustomModels.flood_viking_square_sail_albedo.png";
        public const string VikingSquareSailNormalResource = "ValheimFlood.Assets.CustomModels.flood_viking_square_sail_normal.png";
        public const string VikingSquareSailEmissionResource = "ValheimFlood.Assets.CustomModels.flood_viking_square_sail_emission.png";

        public const string DeckBallistaObjResource = "ValheimFlood.Assets.CustomModels.flood_deck_ballista.obj";
        public const string DeckBallistaAlbedoResource = "ValheimFlood.Assets.CustomModels.flood_deck_ballista_albedo.png";
        public const string DeckBallistaNormalResource = "ValheimFlood.Assets.CustomModels.flood_deck_ballista_normal.png";
        public const string DeckBallistaEmissionResource = "ValheimFlood.Assets.CustomModels.flood_deck_ballista_emission.png";

        public const string RunicWardPylonObjResource = "ValheimFlood.Assets.CustomModels.flood_runic_ward_pylon.obj";
        public const string RunicWardPylonAlbedoResource = "ValheimFlood.Assets.CustomModels.flood_runic_ward_pylon_albedo.png";
        public const string RunicWardPylonNormalResource = "ValheimFlood.Assets.CustomModels.flood_runic_ward_pylon_normal.png";
        public const string RunicWardPylonEmissionResource = "ValheimFlood.Assets.CustomModels.flood_runic_ward_pylon_emission.png";

        public const string BarrelPontoonClusterObjResource = "ValheimFlood.Assets.CustomModels.flood_barrel_pontoon_cluster.obj";
        public const string BarrelPontoonClusterAlbedoResource = "ValheimFlood.Assets.CustomModels.flood_barrel_pontoon_cluster_albedo.png";
        public const string BarrelPontoonClusterNormalResource = "ValheimFlood.Assets.CustomModels.flood_barrel_pontoon_cluster_normal.png";
        public const string BarrelPontoonClusterEmissionResource = "ValheimFlood.Assets.CustomModels.flood_barrel_pontoon_cluster_emission.png";

        public const string PaintedGunwaleShieldObjResource = "ValheimFlood.Assets.CustomModels.flood_painted_gunwale_shield.obj";
        public const string PaintedGunwaleShieldAlbedoResource = "ValheimFlood.Assets.CustomModels.flood_painted_gunwale_shield_albedo.png";
        public const string PaintedGunwaleShieldNormalResource = "ValheimFlood.Assets.CustomModels.flood_painted_gunwale_shield_normal.png";
        public const string PaintedGunwaleShieldEmissionResource = "ValheimFlood.Assets.CustomModels.flood_painted_gunwale_shield_emission.png";

        public static readonly Vector3 CustomRaftBowLocalOffset = new Vector3(0f, 0.45f, 2.35f);
        // Raised +0.13m (from 0.18f -> 0.31f) so the upper half of the bound timber logs and 3D braided
        // hemp rope lashings ride dry and proud above coastal waves while keeping the keel seated cleanly.
        public static readonly Vector3 BargeHullLocalOffset = new Vector3(0f, 0.31f, 0f);
        public static readonly Vector3 SquareSailLocalOffset = new Vector3(0f, 0.31f, 0.10f);
        public const float RunicWardDomeRadius = 2.35f;

        private static readonly Color AmberRuneEmissionTint = new Color(1.0f, 0.72f, 0.20f, 1.0f) * 1.75f;
        private static readonly Color AzureRuneEmissionTint = new Color(0.26f, 0.86f, 1.0f, 1.0f) * 2.1f;
        private static readonly Color SailWarmAmbientEmissionTint = new Color(0.11f, 0.10f, 0.09f, 1.0f);
        private static readonly Color DefaultWardLightColor = new Color(0.26f, 0.86f, 1.0f, 1.0f);
        private static readonly Color ShipWardLightColor = new Color(0.24f, 0.84f, 1.0f, 1.0f);
        private static readonly Color WardDomeMaterialTint = new Color(0.65f, 0.94f, 1.0f, 1.0f);
        private static readonly Color WardFresnelRimInnerColor = new Color(0.45f, 0.91f, 1.0f, 1.0f);
        private static readonly Color WardFresnelRimPeakColor = new Color(140f / 255f, 246f / 255f, 255f / 255f, 1.0f); // #8CF6FF
        private const float WardDomeInteriorAlphaBase = 0.045f;
        private const float WardDomeInteriorAlphaFacetBoost = 0.022f;
        private const float WardFresnelRimPeakAlpha = 0.42f;
        private const float WardFresnelRimInnerFraction = 0.78f;
        private const float WardFresnelRimOuterFraction = 1.015f;

        private sealed class CustomModelAsset
        {
            public readonly string AssetKey;
            public readonly string ObjResource;
            public readonly string AlbedoResource;
            public readonly string NormalResource;
            public readonly string EmissionResource;
            public readonly string PrimarySourcePrefab;
            public readonly string SecondarySourcePrefab;
            public readonly float BumpScale;
            public readonly bool EnableEmission;
            public readonly Color EmissionTint;
            public readonly bool UseAlbedoAsEmission;
            public readonly float Metallic;
            public readonly float Glossiness;
            public readonly Color AlbedoTint;

            public Mesh Mesh;
            public Texture2D AlbedoTex;
            public Texture2D NormalTex;
            public Texture2D EmissionTex;
            public Material Material;
            public bool MaterialBuiltFromValheimPrefab;

            public CustomModelAsset(
                string assetKey,
                string objResource,
                string albedoResource,
                string normalResource,
                string emissionResource,
                string primarySourcePrefab,
                string secondarySourcePrefab,
                float bumpScale,
                bool enableEmission,
                Color emissionTint,
                bool useAlbedoAsEmission = false,
                float metallic = 0.0f,
                float glossiness = 0.18f,
                Color? albedoTint = null)
            {
                AssetKey = assetKey;
                ObjResource = objResource;
                AlbedoResource = albedoResource;
                NormalResource = normalResource;
                EmissionResource = emissionResource;
                PrimarySourcePrefab = primarySourcePrefab;
                SecondarySourcePrefab = secondarySourcePrefab;
                BumpScale = bumpScale;
                EnableEmission = enableEmission;
                EmissionTint = emissionTint;
                UseAlbedoAsEmission = useAlbedoAsEmission;
                Metallic = metallic;
                Glossiness = glossiness;
                AlbedoTint = albedoTint ?? Color.white;
            }

            public void Dispose()
            {
                if (Material != null)
                {
                    UnityEngine.Object.Destroy(Material);
                    Material = null;
                }

                MaterialBuiltFromValheimPrefab = false;

                if (AlbedoTex != null)
                {
                    UnityEngine.Object.Destroy(AlbedoTex);
                    AlbedoTex = null;
                }

                if (NormalTex != null)
                {
                    UnityEngine.Object.Destroy(NormalTex);
                    NormalTex = null;
                }

                if (EmissionTex != null)
                {
                    UnityEngine.Object.Destroy(EmissionTex);
                    EmissionTex = null;
                }

                if (Mesh != null)
                {
                    UnityEngine.Object.Destroy(Mesh);
                    Mesh = null;
                }
            }
        }

        private static readonly CustomModelAsset DragonProwAsset = new CustomModelAsset(
            "DragonProw",
            DragonProwObjResource,
            DragonProwAlbedoResource,
            DragonProwNormalResource,
            DragonProwEmissionResource,
            "wood_pole_log_4",
            "stone_wall_2x1",
            bumpScale: 1.35f,
            enableEmission: true,
            emissionTint: AmberRuneEmissionTint);

        private static readonly CustomModelAsset VikingBargeHullAsset = new CustomModelAsset(
            "VikingBargeHull",
            VikingBargeHullObjResource,
            VikingBargeHullAlbedoResource,
            VikingBargeHullNormalResource,
            VikingBargeHullEmissionResource,
            "wood_pole_log_4",
            "stone_wall_2x1",
            bumpScale: 1.30f,
            enableEmission: true,
            emissionTint: AmberRuneEmissionTint);

        private static readonly CustomModelAsset VikingSquareSailAsset = new CustomModelAsset(
            "VikingSquareSail",
            VikingSquareSailObjResource,
            VikingSquareSailAlbedoResource,
            VikingSquareSailNormalResource,
            VikingSquareSailEmissionResource,
            "wood_pole_log_4",
            "stone_wall_2x1",
            bumpScale: 1.15f,
            enableEmission: true,
            emissionTint: SailWarmAmbientEmissionTint,
            useAlbedoAsEmission: true);

        private static readonly CustomModelAsset DeckBallistaAsset = new CustomModelAsset(
            "DeckBallista",
            DeckBallistaObjResource,
            DeckBallistaAlbedoResource,
            DeckBallistaNormalResource,
            DeckBallistaEmissionResource,
            "wood_pole_log_4",
            "stone_wall_2x1",
            bumpScale: 1.48f,
            enableEmission: false,
            emissionTint: Color.black,
            useAlbedoAsEmission: false,
            metallic: 0.28f,
            glossiness: 0.44f,
            albedoTint: new Color(1.06f, 0.98f, 0.87f, 1.0f));

        private static readonly CustomModelAsset RunicWardPylonAsset = new CustomModelAsset(
            "RunicWardPylon",
            RunicWardPylonObjResource,
            RunicWardPylonAlbedoResource,
            RunicWardPylonNormalResource,
            RunicWardPylonEmissionResource,
            "stone_wall_2x1",
            "wood_pole_log_4",
            bumpScale: 1.30f,
            enableEmission: true,
            emissionTint: AzureRuneEmissionTint);

        private static readonly CustomModelAsset BarrelPontoonClusterAsset = new CustomModelAsset(
            "BarrelPontoonCluster",
            BarrelPontoonClusterObjResource,
            BarrelPontoonClusterAlbedoResource,
            BarrelPontoonClusterNormalResource,
            BarrelPontoonClusterEmissionResource,
            "wood_pole_log_4",
            "stone_wall_2x1",
            bumpScale: 1.25f,
            enableEmission: false,
            emissionTint: Color.black);

        private static readonly CustomModelAsset PaintedGunwaleShieldAsset = new CustomModelAsset(
            "PaintedGunwaleShield",
            PaintedGunwaleShieldObjResource,
            PaintedGunwaleShieldAlbedoResource,
            PaintedGunwaleShieldNormalResource,
            PaintedGunwaleShieldEmissionResource,
            "wood_pole_log_4",
            "stone_wall_2x1",
            bumpScale: 1.20f,
            enableEmission: false,
            emissionTint: Color.black);

        private static readonly CustomModelAsset[] AllAssets =
        {
            DragonProwAsset,
            VikingBargeHullAsset,
            VikingSquareSailAsset,
            DeckBallistaAsset,
            RunicWardPylonAsset,
            BarrelPontoonClusterAsset,
            PaintedGunwaleShieldAsset
        };

        private static Mesh _runicWardDomeMesh;
        private static Texture2D _runicWardDomeTexture;
        private static Material _runicWardDomeMaterial;
        private static Mesh _runicWardRimMesh;
        private static Texture2D _runicWardRimTexture;
        private static Material _runicWardRimMaterial;
        private static Mesh _runicWardRuneRingMesh;
        private static Texture2D _runicWardRuneRingTexture;
        private static Material _runicWardRuneRingMaterial;
        private static Mesh _runicWardDeckRingMesh;
        private static Texture2D _runicWardDeckRingTexture;
        private static Material _runicWardDeckRingMaterial;
        private static Mesh _ballistaPedestalMesh;
        private static Material _ballistaPedestalMaterial;
        private static Mesh _ballistaBaseMesh;
        private static Mesh _ballistaCarriageMesh;
        private static Mesh _bargeRudderMesh;
        private static Material _bargeRudderMaterial;
        private static readonly HashSet<int> _hiddenVanillaRaftShipIds = new HashSet<int>();

        /// <summary>
        /// Optional callback wired by FloodStateMachine / DrakkarShipEngine so manual [E] ballista
        /// clicks route authoritative damage on server. Args: (ship, worldMuzzlePos, worldTargetPos).
        /// </summary>
        public static Action<Ship, Vector3, Vector3> OnManualBallistaFireRequested;

        internal static void InvalidateHiddenRaftChassisCache(Ship ship)
        {
            if (ship != null)
            {
                _hiddenVanillaRaftShipIds.Remove(ship.GetInstanceID());
            }
        }

        internal static void ClearHiddenRaftChassisCache()
        {
            _hiddenVanillaRaftShipIds.Clear();
        }

        private readonly struct ObjVertexKey : IEquatable<ObjVertexKey>
        {
            public readonly int PosIndex;
            public readonly int UvIndex;
            public readonly int NormIndex;

            public ObjVertexKey(int posIndex, int uvIndex, int normIndex)
            {
                PosIndex = posIndex;
                UvIndex = uvIndex;
                NormIndex = normIndex;
            }

            public bool Equals(ObjVertexKey other)
            {
                return PosIndex == other.PosIndex &&
                       UvIndex == other.UvIndex &&
                       NormIndex == other.NormIndex;
            }

            public override bool Equals(object obj)
            {
                return obj is ObjVertexKey other && Equals(other);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = PosIndex;
                    hash = (hash * 397) ^ UvIndex;
                    hash = (hash * 397) ^ NormIndex;
                    return hash;
                }
            }
        }

        // -----------------------------------------------------------------
        // 1. Dragon Prow Figurehead (Harbor Mooring Posts & Legacy Helper)
        // -----------------------------------------------------------------

        public static GameObject EnsureDragonProwMountedOnShip(Ship ship)
        {
            if (GUIManager.IsHeadless() || ship == null)
            {
                return null;
            }

            Transform existing = ship.transform.Find(DragonProwObjectName);
            if (existing != null)
            {
                return existing.gameObject;
            }

            GameObject go = CreateDragonProwInstance(DragonProwObjectName);
            if (go == null)
            {
                return null;
            }

            go.transform.SetParent(ship.transform, false);
            go.transform.localPosition = CustomRaftBowLocalOffset;
            go.transform.localRotation = Quaternion.identity;
            go.transform.localScale = Vector3.one;
            return go;
        }

        public static GameObject CreateHarborPierDragonProw(
            Vector3 worldPos,
            Quaternion worldRot,
            Transform parent,
            string objectName)
        {
            if (GUIManager.IsHeadless())
            {
                return null;
            }

            GameObject go = CreateDragonProwInstance(
                string.IsNullOrWhiteSpace(objectName) ? DragonProwObjectName : objectName);
            if (go == null)
            {
                return null;
            }

            go.transform.SetPositionAndRotation(worldPos, worldRot);
            go.transform.localScale = Vector3.one;
            if (parent != null)
            {
                go.transform.SetParent(parent, true);
            }

            return go;
        }

        public static GameObject CreateDragonProwInstance(string objectName = DragonProwObjectName)
        {
            return CreateAssetInstance(
                DragonProwAsset,
                parent: null,
                localPos: Vector3.zero,
                localRot: Quaternion.identity,
                objectName: string.IsNullOrWhiteSpace(objectName) ? DragonProwObjectName : objectName);
        }

        // -----------------------------------------------------------------
        // 2. Viking Barge Hull (Custom Sailing Raft Superstructure)
        // -----------------------------------------------------------------

        public static GameObject CreateVikingBargeHullInstance(
            Transform parent = null,
            Vector3? localPos = null,
            Quaternion? localRot = null,
            string objectName = VikingBargeHullObjectName)
        {
            GameObject hullGo = CreateAssetInstance(
                VikingBargeHullAsset,
                parent,
                localPos ?? Vector3.zero,
                localRot ?? Quaternion.identity,
                string.IsNullOrWhiteSpace(objectName) ? VikingBargeHullObjectName : objectName);

            if (hullGo != null)
            {
                EnsureBargeSteeringRudderChild(hullGo.transform);
            }

            return hullGo;
        }

        private static GameObject EnsureBargeSteeringRudderChild(Transform hullParent)
        {
            if (GUIManager.IsHeadless() || hullParent == null)
            {
                return null;
            }

            Transform existing = hullParent.Find(BargeSteeringRudderObjectName);
            if (existing != null)
            {
                return existing.gameObject;
            }

            Mesh rudderMesh = GetOrBuildBargeRudderMesh();
            Material rudderMat = GetOrBuildBargeRudderMaterial();
            if (rudderMesh == null || rudderMat == null)
            {
                return null;
            }

            var rudderGo = new GameObject(BargeSteeringRudderObjectName)
            {
                hideFlags = HideFlags.HideAndDontSave
            };
            rudderGo.layer = ResolvePieceLayer();
            rudderGo.transform.SetParent(hullParent, false);
            rudderGo.transform.localPosition = new Vector3(0f, 0.36f, -1.98f);
            rudderGo.transform.localRotation = Quaternion.identity;
            rudderGo.transform.localScale = Vector3.one;

            MeshFilter mf = rudderGo.AddComponent<MeshFilter>();
            mf.sharedMesh = rudderMesh;

            MeshRenderer mr = rudderGo.AddComponent<MeshRenderer>();
            mr.sharedMaterial = rudderMat;
            mr.shadowCastingMode = ShadowCastingMode.On;
            mr.receiveShadows = true;

            BoxCollider col = rudderGo.AddComponent<BoxCollider>();
            col.center = new Vector3(0f, 0.12f, -0.18f);
            col.size = new Vector3(0.42f, 0.78f, 1.35f);
            col.isTrigger = true;

            FloodBargeRudderBehaviour rudderBehaviour = rudderGo.AddComponent<FloodBargeRudderBehaviour>();
            rudderBehaviour.Initialize(mr);

            return rudderGo;
        }

        private static Mesh GetOrBuildBargeRudderMesh()
        {
            if (_bargeRudderMesh != null)
            {
                return _bargeRudderMesh;
            }

            var vertices = new List<Vector3>(168);
            var normals = new List<Vector3>(168);
            var uvs = new List<Vector2>(168);
            var triangles = new List<int>(252);

            // Stern oak rudder post & swivel socket
            AddPedestalTimberBox(vertices, normals, uvs, triangles, new Vector3(0f, 0.12f, 0.02f), new Vector3(0.18f, 0.42f, 0.18f));
            // Forward tiller handle bar extending over the stern deck for the helmsman (+Z)
            AddPedestalTimberBox(vertices, normals, uvs, triangles, new Vector3(0f, 0.36f, 0.46f), new Vector3(0.09f, 0.09f, 0.96f));
            // Iron-banded grip pommel
            AddPedestalTimberBox(vertices, normals, uvs, triangles, new Vector3(0f, 0.36f, 0.94f), new Vector3(0.12f, 0.12f, 0.12f));
            // Aft rudder oar loom sloping down behind the transom (-Z, -Y)
            AddPedestalTimberBox(vertices, normals, uvs, triangles, new Vector3(0f, -0.12f, -0.42f), new Vector3(0.09f, 0.14f, 0.88f));
            // Wide dark-oak steering oar blade dipping into the wake
            AddPedestalTimberBox(vertices, normals, uvs, triangles, new Vector3(0f, -0.48f, -0.92f), new Vector3(0.07f, 0.72f, 0.46f));

            var mesh = new Mesh
            {
                name = "ValheimFlood_BargeSteeringRudderMesh",
                hideFlags = HideFlags.HideAndDontSave
            };
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateBounds();
            mesh.RecalculateTangents();
            _bargeRudderMesh = mesh;
            return _bargeRudderMesh;
        }

        private static Material GetOrBuildBargeRudderMaterial()
        {
            if (_bargeRudderMaterial != null)
            {
                return _bargeRudderMaterial;
            }

            Material baseMat = GetOrBuildBallistaTimberPedestalMaterial();
            if (baseMat == null)
            {
                return null;
            }

            var mat = new Material(baseMat)
            {
                name = "ValheimFlood_BargeSteeringRudderMat",
                hideFlags = HideFlags.HideAndDontSave
            };
            if (mat.HasProperty("_Color"))
            {
                mat.SetColor("_Color", new Color(0.54f, 0.38f, 0.24f, 1.0f));
            }

            _bargeRudderMaterial = mat;
            return _bargeRudderMaterial;
        }

        public static GameObject EnsureVikingBargeHullMountedOnShip(Ship ship)
        {
            if (GUIManager.IsHeadless() || ship == null)
            {
                return null;
            }

            HideVanillaRaftChassisRenderers(ship);

            // Replace any legacy standalone dragon prow so it never duplicates on top of the barge hull.
            Transform legacyProw = ship.transform.Find(DragonProwObjectName);
            if (legacyProw != null)
            {
                UnityEngine.Object.Destroy(legacyProw.gameObject);
            }

            Transform existing = ship.transform.Find(VikingBargeHullObjectName);
            if (existing != null)
            {
                existing.localPosition = BargeHullLocalOffset;
                existing.localRotation = Quaternion.identity;
                existing.localScale = Vector3.one;
                return existing.gameObject;
            }

            return CreateVikingBargeHullInstance(
                ship.transform,
                BargeHullLocalOffset,
                Quaternion.identity,
                VikingBargeHullObjectName);
        }

        // -----------------------------------------------------------------
        // 3. Viking Square Sail (Billowing Red-and-White Wool Sail)
        // -----------------------------------------------------------------

        public static GameObject CreateVikingSquareSailInstance(
            Transform parent = null,
            Vector3? localPos = null,
            Quaternion? localRot = null,
            string objectName = VikingSquareSailObjectName)
        {
            GameObject sailGo = CreateAssetInstance(
                VikingSquareSailAsset,
                parent,
                localPos ?? Vector3.zero,
                localRot ?? Quaternion.identity,
                string.IsNullOrWhiteSpace(objectName) ? VikingSquareSailObjectName : objectName);

            if (sailGo != null && sailGo.GetComponent<FloodSailWindAnimator>() == null)
            {
                sailGo.AddComponent<FloodSailWindAnimator>();
            }

            return sailGo;
        }

        public static GameObject EnsureVikingSquareSailMountedOnShip(Ship ship)
        {
            if (GUIManager.IsHeadless() || ship == null)
            {
                return null;
            }

            HideVanillaRaftChassisRenderers(ship);

            Transform existing = ship.transform.Find(VikingSquareSailObjectName);
            if (existing != null)
            {
                existing.localPosition = SquareSailLocalOffset;
                existing.localRotation = Quaternion.identity;
                existing.localScale = Vector3.one;
                return existing.gameObject;
            }

            return CreateVikingSquareSailInstance(
                ship.transform,
                SquareSailLocalOffset,
                Quaternion.identity,
                VikingSquareSailObjectName);
        }

        /// <summary>
        /// Disables visual rendering (<c>.enabled = false</c>) on all vanilla Valheim <c>Raft</c>
        /// <see cref="Renderer"/> components (<see cref="MeshRenderer"/>, <see cref="SkinnedMeshRenderer"/>,
        /// <see cref="LineRenderer"/>, <see cref="TrailRenderer"/>, <see cref="SpriteRenderer"/>, and any
        /// untextured/non-wake <see cref="ParticleSystemRenderer"/>) plus <c>Cloth</c> components without
        /// ever calling <c>SetActive(false)</c> on physics/rudder/collider transforms and without touching
        /// our own <c>ValheimFlood_*</c> children or anchored custom raft pieces.
        /// </summary>
        public static void HideVanillaRaftChassisRenderers(Ship ship)
        {
            if (GUIManager.IsHeadless() || ship == null)
            {
                return;
            }

            if (string.IsNullOrEmpty(ship.name) ||
                !ship.name.StartsWith("Raft", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            int shipId = ship.GetInstanceID();
            if (_hiddenVanillaRaftShipIds.Contains(shipId))
            {
                return;
            }

            Transform shipRoot = ship.transform;

            Renderer[] renderers = ship.GetComponentsInChildren<Renderer>(true);
            if (renderers != null)
            {
                for (int i = 0; i < renderers.Length; i++)
                {
                    Renderer r = renderers[i];
                    if (r == null || IsProtectedFloodOrAnchoredChild(r.transform, shipRoot, ship.m_nview))
                    {
                        continue;
                    }

                    if (r is ParticleSystemRenderer psr)
                    {
                        if (IsCleanWaterWakeParticle(psr))
                        {
                            continue;
                        }

                        if (psr.enabled)
                        {
                            psr.enabled = false;
                        }

                        ParticleSystem ps = psr.GetComponent<ParticleSystem>();
                        if (ps != null && ps.isPlaying)
                        {
                            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                        }

                        continue;
                    }

                    if (r.enabled)
                    {
                        r.enabled = false;
                    }
                }
            }

            // Cloth derives from Behaviour in UnityEngine.ClothModule; check by type name so we avoid an extra DLL ref.
            Behaviour[] behaviours = ship.GetComponentsInChildren<Behaviour>(true);
            if (behaviours != null)
            {
                for (int i = 0; i < behaviours.Length; i++)
                {
                    Behaviour b = behaviours[i];
                    if (b == null || !b.enabled)
                    {
                        continue;
                    }

                    if (string.Equals(b.GetType().Name, "Cloth", StringComparison.Ordinal) &&
                        !IsProtectedFloodOrAnchoredChild(b.transform, shipRoot, ship.m_nview))
                    {
                        b.enabled = false;
                    }
                }
            }

            _hiddenVanillaRaftShipIds.Add(shipId);
        }

        private static bool IsCleanWaterWakeParticle(ParticleSystemRenderer psr)
        {
            if (psr == null || psr.sharedMaterial == null)
            {
                return false;
            }

            Material mat = psr.sharedMaterial;
            Texture mainTex = mat.HasProperty("_MainTex") ? mat.GetTexture("_MainTex") : null;
            if (mainTex == null)
            {
                return false;
            }

            Transform t = psr.transform;
            for (int depth = 0; depth < 3 && t != null; depth++, t = t.parent)
            {
                string name = t.name;
                if (!string.IsNullOrEmpty(name) &&
                    (name.IndexOf("wake", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     name.IndexOf("splash", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     name.IndexOf("foam", StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsProtectedFloodOrAnchoredChild(Transform target, Transform shipRoot, ZNetView shipView)
        {
            Transform current = target;
            while (current != null && current != shipRoot)
            {
                if (!string.IsNullOrEmpty(current.name) &&
                    current.name.StartsWith("ValheimFlood_", StringComparison.Ordinal))
                {
                    return true;
                }

                ZNetView childView = current.GetComponent<ZNetView>();
                if (childView != null && childView != shipView)
                {
                    return true;
                }

                if (current.GetComponent<Piece>() != null)
                {
                    return true;
                }

                current = current.parent;
            }

            return false;
        }

        // -----------------------------------------------------------------
        // 4. Shipwright Deck Ballista (Oak & Iron Foredeck Siege Weapon)
        // -----------------------------------------------------------------

        public static GameObject CreateDeckBallistaInstance(
            Transform parent = null,
            Vector3? localPos = null,
            Quaternion? localRot = null,
            string objectName = DeckBallistaObjectName)
        {
            if (GUIManager.IsHeadless())
            {
                return null;
            }

            EnsureDeckBallistaPartitionedMeshes();
            Material mat = GetOrBuildAssetMaterial(DeckBallistaAsset);
            Mesh baseMesh = _ballistaBaseMesh != null ? _ballistaBaseMesh : GetOrBuildAssetMesh(DeckBallistaAsset);
            if (baseMesh == null || mat == null)
            {
                return null;
            }

            var rootGo = new GameObject(string.IsNullOrWhiteSpace(objectName) ? DeckBallistaObjectName : objectName)
            {
                hideFlags = HideFlags.HideAndDontSave
            };
            rootGo.layer = ResolvePieceLayer();

            MeshFilter rootMf = rootGo.AddComponent<MeshFilter>();
            rootMf.sharedMesh = baseMesh;

            MeshRenderer rootMr = rootGo.AddComponent<MeshRenderer>();
            rootMr.sharedMaterial = mat;
            rootMr.shadowCastingMode = ShadowCastingMode.On;
            rootMr.receiveShadows = true;

            if (parent != null)
            {
                rootGo.transform.SetParent(parent, false);
                rootGo.transform.localPosition = localPos ?? Vector3.zero;
                rootGo.transform.localRotation = localRot ?? Quaternion.identity;
                rootGo.transform.localScale = Vector3.one;
            }
            else
            {
                rootGo.transform.SetPositionAndRotation(localPos ?? Vector3.zero, localRot ?? Quaternion.identity);
                rootGo.transform.localScale = Vector3.one;
            }

            Transform carriageTransform = null;
            MeshRenderer carriageMr = null;
            if (_ballistaCarriageMesh != null)
            {
                var carriageGo = new GameObject(BallistaCarriageObjectName)
                {
                    hideFlags = HideFlags.HideAndDontSave
                };
                carriageGo.layer = ResolvePieceLayer();
                carriageGo.transform.SetParent(rootGo.transform, false);
                carriageGo.transform.localPosition = new Vector3(0f, BallistaSwivelPivotY, 0f);
                carriageGo.transform.localRotation = Quaternion.identity;
                carriageGo.transform.localScale = Vector3.one;

                MeshFilter carriageMf = carriageGo.AddComponent<MeshFilter>();
                carriageMf.sharedMesh = _ballistaCarriageMesh;

                carriageMr = carriageGo.AddComponent<MeshRenderer>();
                carriageMr.sharedMaterial = mat;
                carriageMr.shadowCastingMode = ShadowCastingMode.On;
                carriageMr.receiveShadows = true;

                carriageTransform = carriageGo.transform;
            }

            BoxCollider hoverCol = rootGo.AddComponent<BoxCollider>();
            hoverCol.center = new Vector3(0f, 0.72f, 0f);
            hoverCol.size = new Vector3(1.15f, 1.25f, 1.35f);
            hoverCol.isTrigger = true;

            FloodDeckBallistaAnimator animator = rootGo.AddComponent<FloodDeckBallistaAnimator>();
            animator.Initialize(carriageTransform, new Vector3(0f, BallistaSwivelPivotY, 0f));

            FloodBallistaHoverable hoverable = rootGo.AddComponent<FloodBallistaHoverable>();
            hoverable.Initialize(animator, rootMr, carriageMr);

            return rootGo;
        }

        private static void EnsureDeckBallistaPartitionedMeshes()
        {
            if (GUIManager.IsHeadless() || (_ballistaBaseMesh != null && _ballistaCarriageMesh != null))
            {
                return;
            }

            string objText = ReadEmbeddedText(DeckBallistaAsset.ObjResource);
            if (string.IsNullOrWhiteSpace(objText))
            {
                return;
            }

            PartitionObjTrianglesByCentroidY(
                objText,
                BallistaSplitCentroidY,
                new Vector3(0f, -BallistaSwivelPivotY, 0f),
                "ValheimFlood_DeckBallistaBaseMesh",
                "ValheimFlood_DeckBallistaCarriageMesh",
                out _ballistaBaseMesh,
                out _ballistaCarriageMesh);
        }

        private static void PartitionObjTrianglesByCentroidY(
            string objText,
            float splitCentroidY,
            Vector3 upperVertexOffset,
            string lowerMeshName,
            string upperMeshName,
            out Mesh lowerMesh,
            out Mesh upperMesh)
        {
            lowerMesh = null;
            upperMesh = null;

            var rawPositions = new List<Vector3>(1024);
            var rawUvs = new List<Vector2>(512);
            var rawNormals = new List<Vector3>(1024);

            var lowPos = new List<Vector3>(1024);
            var lowUv = new List<Vector2>(1024);
            var lowNorm = new List<Vector3>(1024);
            var lowTris = new List<int>(3072);
            var lowMap = new Dictionary<ObjVertexKey, int>(1024);

            var highPos = new List<Vector3>(1024);
            var highUv = new List<Vector2>(1024);
            var highNorm = new List<Vector3>(1024);
            var highTris = new List<int>(3072);
            var highMap = new Dictionary<ObjVertexKey, int>(1024);

            var faceKeys = new List<ObjVertexKey>(8);
            bool anyNormal = false;
            char[] wsSplit = { ' ', '\t' };

            using (var reader = new StringReader(objText))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (line.Length < 2)
                    {
                        continue;
                    }

                    int start = 0;
                    while (start < line.Length && (line[start] == ' ' || line[start] == '\t'))
                    {
                        start++;
                    }

                    if (start >= line.Length || line[start] == '#')
                    {
                        continue;
                    }

                    string trimmed = start == 0 ? line : line.Substring(start);
                    if (trimmed.StartsWith("v ", StringComparison.Ordinal))
                    {
                        string[] parts = trimmed.Split(wsSplit, StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length >= 4 &&
                            TryParseFloat(parts[1], out float x) &&
                            TryParseFloat(parts[2], out float y) &&
                            TryParseFloat(parts[3], out float z))
                        {
                            rawPositions.Add(new Vector3(x, y, z));
                        }
                    }
                    else if (trimmed.StartsWith("vt ", StringComparison.Ordinal))
                    {
                        string[] parts = trimmed.Split(wsSplit, StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length >= 3 &&
                            TryParseFloat(parts[1], out float u) &&
                            TryParseFloat(parts[2], out float v))
                        {
                            rawUvs.Add(new Vector2(u, v));
                        }
                    }
                    else if (trimmed.StartsWith("vn ", StringComparison.Ordinal))
                    {
                        string[] parts = trimmed.Split(wsSplit, StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length >= 4 &&
                            TryParseFloat(parts[1], out float nx) &&
                            TryParseFloat(parts[2], out float ny) &&
                            TryParseFloat(parts[3], out float nz))
                        {
                            rawNormals.Add(new Vector3(nx, ny, nz));
                        }
                    }
                    else if (trimmed.StartsWith("f ", StringComparison.Ordinal))
                    {
                        string[] parts = trimmed.Split(wsSplit, StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length < 4)
                        {
                            continue;
                        }

                        faceKeys.Clear();
                        for (int p = 1; p < parts.Length; p++)
                        {
                            if (TryParseFaceCorner(
                                    parts[p],
                                    rawPositions.Count,
                                    rawUvs.Count,
                                    rawNormals.Count,
                                    out int vIdx,
                                    out int vtIdx,
                                    out int vnIdx))
                            {
                                if (vnIdx >= 0)
                                {
                                    anyNormal = true;
                                }

                                faceKeys.Add(new ObjVertexKey(vIdx, vtIdx, vnIdx));
                            }
                        }

                        for (int k = 1; k + 1 < faceKeys.Count; k++)
                        {
                            ObjVertexKey k0 = faceKeys[0];
                            ObjVertexKey k1 = faceKeys[k];
                            ObjVertexKey k2 = faceKeys[k + 1];

                            float cy = (rawPositions[k0.PosIndex].y +
                                        rawPositions[k1.PosIndex].y +
                                        rawPositions[k2.PosIndex].y) / 3.0f;

                            if (cy <= splitCentroidY)
                            {
                                lowTris.Add(AddPartitionVertex(k0, rawPositions, rawUvs, rawNormals, Vector3.zero, lowMap, lowPos, lowUv, lowNorm));
                                lowTris.Add(AddPartitionVertex(k1, rawPositions, rawUvs, rawNormals, Vector3.zero, lowMap, lowPos, lowUv, lowNorm));
                                lowTris.Add(AddPartitionVertex(k2, rawPositions, rawUvs, rawNormals, Vector3.zero, lowMap, lowPos, lowUv, lowNorm));
                            }
                            else
                            {
                                highTris.Add(AddPartitionVertex(k0, rawPositions, rawUvs, rawNormals, upperVertexOffset, highMap, highPos, highUv, highNorm));
                                highTris.Add(AddPartitionVertex(k1, rawPositions, rawUvs, rawNormals, upperVertexOffset, highMap, highPos, highUv, highNorm));
                                highTris.Add(AddPartitionVertex(k2, rawPositions, rawUvs, rawNormals, upperVertexOffset, highMap, highPos, highUv, highNorm));
                            }
                        }
                    }
                }
            }

            if (lowPos.Count > 0 && lowTris.Count >= 3)
            {
                lowerMesh = BuildPartitionSubMesh(lowerMeshName, lowPos, lowUv, lowNorm, lowTris, anyNormal);
            }

            if (highPos.Count > 0 && highTris.Count >= 3)
            {
                upperMesh = BuildPartitionSubMesh(upperMeshName, highPos, highUv, highNorm, highTris, anyNormal);
            }
        }

        private static int AddPartitionVertex(
            ObjVertexKey key,
            List<Vector3> rawPositions,
            List<Vector2> rawUvs,
            List<Vector3> rawNormals,
            Vector3 offset,
            Dictionary<ObjVertexKey, int> map,
            List<Vector3> outPos,
            List<Vector2> outUv,
            List<Vector3> outNorm)
        {
            if (map.TryGetValue(key, out int idx))
            {
                return idx;
            }

            idx = outPos.Count;
            map.Add(key, idx);
            outPos.Add(rawPositions[key.PosIndex] + offset);
            outUv.Add(key.UvIndex >= 0 ? rawUvs[key.UvIndex] : Vector2.zero);
            outNorm.Add(key.NormIndex >= 0 ? rawNormals[key.NormIndex] : Vector3.up);
            return idx;
        }

        private static Mesh BuildPartitionSubMesh(
            string meshName,
            List<Vector3> positions,
            List<Vector2> uvs,
            List<Vector3> normals,
            List<int> triangles,
            bool hasNormals)
        {
            var mesh = new Mesh
            {
                name = meshName,
                hideFlags = HideFlags.HideAndDontSave
            };
            if (positions.Count > 65535)
            {
                mesh.indexFormat = IndexFormat.UInt32;
            }

            mesh.SetVertices(positions);
            mesh.SetUVs(0, uvs);
            if (hasNormals)
            {
                mesh.SetNormals(normals);
            }

            mesh.SetTriangles(triangles, 0);
            if (!hasNormals)
            {
                mesh.RecalculateNormals();
            }

            mesh.RecalculateBounds();
            mesh.RecalculateTangents();
            return mesh;
        }

        internal static int ResolvePieceLayer()
        {
            int layer = LayerMask.NameToLayer("piece");
            return layer >= 0 ? layer : 10;
        }

        public static Vector3 GetDeckBallistaLocalOffset(FloodShipClass shipClass)
        {
            switch (shipClass)
            {
                case FloodShipClass.Raft:
                    return new Vector3(0f, 0.65f, 1.2f);
                case FloodShipClass.Karve:
                    return new Vector3(0f, 0.85f, 1.6f);
                case FloodShipClass.Longship:
                    // Raised +0.35m onto a visible timber pedestal so bow crossbow arms clear the gunwale silhouette.
                    return new Vector3(0f, 1.50f, 4.10f);
                default:
                    return new Vector3(0f, 1.92f, 4.2f);
            }
        }

        public static GameObject EnsureDeckBallistaMountedOnShip(Ship ship, FloodShipClass shipClass)
        {
            if (GUIManager.IsHeadless() || ship == null)
            {
                return null;
            }

            Vector3 localPos = GetDeckBallistaLocalOffset(shipClass);
            Transform existing = ship.transform.Find(DeckBallistaObjectName);
            GameObject ballistaGo;
            if (existing != null)
            {
                existing.localPosition = localPos;
                existing.localRotation = Quaternion.identity;
                existing.localScale = Vector3.one;
                ballistaGo = existing.gameObject;
            }
            else
            {
                ballistaGo = CreateDeckBallistaInstance(
                    ship.transform,
                    localPos,
                    Quaternion.identity,
                    DeckBallistaObjectName);
            }

            if (ballistaGo != null && shipClass == FloodShipClass.Longship)
            {
                EnsureBallistaTimberPedestalChild(ballistaGo.transform);
            }

            return ballistaGo;
        }

        private static GameObject EnsureBallistaTimberPedestalChild(Transform ballistaParent)
        {
            if (GUIManager.IsHeadless() || ballistaParent == null)
            {
                return null;
            }

            Transform existing = ballistaParent.Find(DeckBallistaPedestalObjectName);
            if (existing != null)
            {
                return existing.gameObject;
            }

            Mesh pedestalMesh = GetOrBuildBallistaTimberPedestalMesh();
            Material pedestalMat = GetOrBuildBallistaTimberPedestalMaterial();
            if (pedestalMesh == null || pedestalMat == null)
            {
                return null;
            }

            var pedestalGo = new GameObject(DeckBallistaPedestalObjectName)
            {
                hideFlags = HideFlags.HideAndDontSave
            };
            pedestalGo.transform.SetParent(ballistaParent, false);
            pedestalGo.transform.localPosition = Vector3.zero;
            pedestalGo.transform.localRotation = Quaternion.identity;
            pedestalGo.transform.localScale = Vector3.one;

            MeshFilter mf = pedestalGo.AddComponent<MeshFilter>();
            mf.sharedMesh = pedestalMesh;

            MeshRenderer mr = pedestalGo.AddComponent<MeshRenderer>();
            mr.sharedMaterial = pedestalMat;
            mr.shadowCastingMode = ShadowCastingMode.On;
            mr.receiveShadows = true;

            return pedestalGo;
        }

        private static Mesh GetOrBuildBallistaTimberPedestalMesh()
        {
            if (_ballistaPedestalMesh != null)
            {
                return _ballistaPedestalMesh;
            }

            var vertices = new List<Vector3>(168);
            var normals = new List<Vector3>(168);
            var uvs = new List<Vector2>(168);
            var triangles = new List<int>(252);

            // Solid oak foredeck sill planted cleanly into Longship bow planks (y = -0.52 .. -0.34).
            AddPedestalTimberBox(vertices, normals, uvs, triangles, new Vector3(0f, -0.43f, 0f), new Vector3(1.14f, 0.18f, 1.24f));
            // Stout central oak plinth (y = -0.35 .. -0.05).
            AddPedestalTimberBox(vertices, normals, uvs, triangles, new Vector3(0f, -0.20f, 0f), new Vector3(0.84f, 0.30f, 0.92f));
            // Upper oak mounting platform directly supporting the ballista carriage (y = -0.06 .. +0.04).
            AddPedestalTimberBox(vertices, normals, uvs, triangles, new Vector3(0f, -0.01f, 0f), new Vector3(1.04f, 0.10f, 1.12f));
            // Four Norse corner timber knee posts anchoring sill to platform.
            AddPedestalTimberBox(vertices, normals, uvs, triangles, new Vector3(0.44f, -0.22f, 0.48f), new Vector3(0.16f, 0.36f, 0.16f));
            AddPedestalTimberBox(vertices, normals, uvs, triangles, new Vector3(-0.44f, -0.22f, 0.48f), new Vector3(0.16f, 0.36f, 0.16f));
            AddPedestalTimberBox(vertices, normals, uvs, triangles, new Vector3(0.44f, -0.22f, -0.48f), new Vector3(0.16f, 0.36f, 0.16f));
            AddPedestalTimberBox(vertices, normals, uvs, triangles, new Vector3(-0.44f, -0.22f, -0.48f), new Vector3(0.16f, 0.36f, 0.16f));

            var mesh = new Mesh
            {
                name = "ValheimFlood_BallistaTimberPedestalMesh",
                hideFlags = HideFlags.HideAndDontSave
            };
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateBounds();
            mesh.RecalculateTangents();
            _ballistaPedestalMesh = mesh;
            return _ballistaPedestalMesh;
        }

        private static void AddPedestalTimberBox(
            List<Vector3> verts,
            List<Vector3> norms,
            List<Vector2> uvs,
            List<int> tris,
            Vector3 center,
            Vector3 size)
        {
            Vector3 half = size * 0.5f;
            float uvScale = 1.15f;

            // +Y top (Cross(+Z, +X) = +Y)
            AddPedestalQuad(verts, norms, uvs, tris,
                center + new Vector3(-half.x, half.y, -half.z),
                new Vector3(size.x, 0f, 0f),
                new Vector3(0f, 0f, size.z),
                Vector3.up, size.x * uvScale, size.z * uvScale);

            // -Y bottom (Cross(-Z, +X) = -Y)
            AddPedestalQuad(verts, norms, uvs, tris,
                center + new Vector3(-half.x, -half.y, half.z),
                new Vector3(size.x, 0f, 0f),
                new Vector3(0f, 0f, -size.z),
                Vector3.down, size.x * uvScale, size.z * uvScale);

            // +X starboard (Cross(+Y, +Z) = +X)
            AddPedestalQuad(verts, norms, uvs, tris,
                center + new Vector3(half.x, -half.y, -half.z),
                new Vector3(0f, 0f, size.z),
                new Vector3(0f, size.y, 0f),
                Vector3.right, size.z * uvScale, size.y * uvScale);

            // -X port (Cross(+Y, -Z) = -X)
            AddPedestalQuad(verts, norms, uvs, tris,
                center + new Vector3(-half.x, -half.y, half.z),
                new Vector3(0f, 0f, -size.z),
                new Vector3(0f, size.y, 0f),
                Vector3.left, size.z * uvScale, size.y * uvScale);

            // +Z bow/front (Cross(+Y, -X) = +Z)
            AddPedestalQuad(verts, norms, uvs, tris,
                center + new Vector3(half.x, -half.y, half.z),
                new Vector3(-size.x, 0f, 0f),
                new Vector3(0f, size.y, 0f),
                Vector3.forward, size.x * uvScale, size.y * uvScale);

            // -Z stern/back (Cross(+Y, +X) = -Z)
            AddPedestalQuad(verts, norms, uvs, tris,
                center + new Vector3(-half.x, -half.y, -half.z),
                new Vector3(size.x, 0f, 0f),
                new Vector3(0f, size.y, 0f),
                Vector3.back, size.x * uvScale, size.y * uvScale);
        }

        private static void AddPedestalQuad(
            List<Vector3> verts,
            List<Vector3> norms,
            List<Vector2> uvs,
            List<int> tris,
            Vector3 origin,
            Vector3 rightEdge,
            Vector3 upEdge,
            Vector3 normal,
            float uMax,
            float vMax)
        {
            int i0 = verts.Count;
            verts.Add(origin);
            verts.Add(origin + rightEdge);
            verts.Add(origin + rightEdge + upEdge);
            verts.Add(origin + upEdge);

            norms.Add(normal);
            norms.Add(normal);
            norms.Add(normal);
            norms.Add(normal);

            uvs.Add(new Vector2(0f, 0f));
            uvs.Add(new Vector2(uMax, 0f));
            uvs.Add(new Vector2(uMax, vMax));
            uvs.Add(new Vector2(0f, vMax));

            // Unity LH outward CW winding: Cross(up, right) == +normal
            tris.Add(i0);
            tris.Add(i0 + 3);
            tris.Add(i0 + 2);

            tris.Add(i0);
            tris.Add(i0 + 2);
            tris.Add(i0 + 1);
        }

        private static Material GetOrBuildBallistaTimberPedestalMaterial()
        {
            if (_ballistaPedestalMaterial != null)
            {
                return _ballistaPedestalMaterial;
            }

            GameObject liveWood = ResolveLiveMaterialPrefab("darkwood_beam", "wood_beam")
                ?? ResolveLiveMaterialPrefab("wood_pole_log_4", "wood_wall");

            Material sourceMat = null;
            if (liveWood != null)
            {
                MeshRenderer[] renderers = liveWood.GetComponentsInChildren<MeshRenderer>(false);
                if (renderers != null)
                {
                    for (int i = 0; i < renderers.Length; i++)
                    {
                        if (renderers[i] != null && renderers[i].sharedMaterial != null)
                        {
                            sourceMat = renderers[i].sharedMaterial;
                            break;
                        }
                    }
                }
            }

            if (sourceMat != null)
            {
                var mat = new Material(sourceMat)
                {
                    name = "ValheimFlood_BallistaTimberPedestalMat",
                    hideFlags = HideFlags.HideAndDontSave
                };
                if (mat.HasProperty("_Color"))
                {
                    mat.SetColor("_Color", new Color(0.90f, 0.78f, 0.62f, 1.0f));
                }

                if (mat.HasProperty("_Glossiness"))
                {
                    mat.SetFloat("_Glossiness", 0.28f);
                }

                if (mat.HasProperty("_Smoothness"))
                {
                    mat.SetFloat("_Smoothness", 0.28f);
                }

                _ballistaPedestalMaterial = mat;
                return _ballistaPedestalMaterial;
            }

            return GetOrBuildAssetMaterial(DeckBallistaAsset);
        }

        // -----------------------------------------------------------------
        // 5. Shipwright Runic Ward Pylon (Glowing Azure Crystal + Point Light)
        // -----------------------------------------------------------------

        public static GameObject CreateRunicWardPylonInstance(
            Transform parent = null,
            Vector3? localPos = null,
            Quaternion? localRot = null,
            string objectName = RunicWardPylonObjectName,
            float lightRange = 2.6f,
            float lightIntensity = 1.25f,
            Color? lightColor = null)
        {
            GameObject go = CreateAssetInstance(
                RunicWardPylonAsset,
                parent,
                localPos ?? Vector3.zero,
                localRot ?? Quaternion.identity,
                string.IsNullOrWhiteSpace(objectName) ? RunicWardPylonObjectName : objectName);

            if (go == null)
            {
                return null;
            }

            var lightHolder = new GameObject("WardCrystalPointLight")
            {
                hideFlags = HideFlags.HideAndDontSave
            };
            lightHolder.transform.SetParent(go.transform, false);
            // Raised +0.45m to crystal crown height so tight range illuminates the glacial quartz crystal
            // and upper ward pylon cleanly without projecting a neon-cyan streak onto water below the keel.
            lightHolder.transform.localPosition = new Vector3(0f, 1.60f, 0f);

            Light point = lightHolder.AddComponent<Light>();
            point.type = LightType.Point;
            point.color = lightColor ?? DefaultWardLightColor;
            point.range = lightRange;
            point.intensity = lightIntensity;

            go.layer = ResolvePieceLayer();
            BoxCollider wardCol = go.AddComponent<BoxCollider>();
            wardCol.center = new Vector3(0f, 0.95f, 0f);
            wardCol.size = new Vector3(0.85f, 1.85f, 0.85f);
            wardCol.isTrigger = true;

            MeshRenderer pylonMr = go.GetComponent<MeshRenderer>();
            FloodRunicWardHoverable wardHover = go.AddComponent<FloodRunicWardHoverable>();
            wardHover.Initialize(pylonMr, point, AzureRuneEmissionTint, lightIntensity);

            CreateRunicWardDomeChild(go.transform, RunicWardDomeRadius);

            return go;
        }

        /// <summary>
        /// Replaces a Hammer-placed <c>piece_shieldgenerator</c> visual with our glowing Dvergr
        /// <c>ValheimFlood_RunicWardPylon</c> + Fresnel dome while preserving its gameplay projectile barrier.
        /// </summary>
        public static GameObject EnsureRunicWardVisualOnPiece(GameObject pieceRoot)
        {
            if (GUIManager.IsHeadless() || pieceRoot == null)
            {
                return null;
            }

            DrakkarShipEngine.HideVanillaShieldGeneratorVisualsForWard(pieceRoot);

            Transform existing = pieceRoot.transform.Find(RunicWardPylonObjectName);
            if (existing != null)
            {
                return existing.gameObject;
            }

            return CreateRunicWardPylonInstance(
                pieceRoot.transform,
                Vector3.zero,
                Quaternion.identity,
                RunicWardPylonObjectName,
                lightRange: 2.6f,
                lightIntensity: 1.30f,
                lightColor: ShipWardLightColor);
        }

        private static GameObject CreateRunicWardDomeChild(Transform pylonParent, float radius)
        {
            if (GUIManager.IsHeadless() || pylonParent == null)
            {
                return null;
            }

            Mesh domeMesh = GetOrBuildRunicWardDomeMesh(radius);
            Material domeMat = GetOrBuildRunicWardDomeMaterial();
            if (domeMesh == null || domeMat == null)
            {
                return null;
            }

            var domeGo = new GameObject(RunicWardDomeObjectName)
            {
                hideFlags = HideFlags.HideAndDontSave
            };
            domeGo.transform.SetParent(pylonParent, false);
            domeGo.transform.localPosition = new Vector3(0f, 1.35f, 0f);
            domeGo.transform.localRotation = Quaternion.identity;
            domeGo.transform.localScale = Vector3.one;

            MeshFilter mf = domeGo.AddComponent<MeshFilter>();
            mf.sharedMesh = domeMesh;

            MeshRenderer mr = domeGo.AddComponent<MeshRenderer>();
            mr.sharedMaterial = domeMat;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;

            // Delicate concentric etched-rune equatorial shimmer ring nestled inside the crystal-clear dome
            // (reuses the same lightweight unlit alpha-blend shader — zero extra shaders, zero milky haze).
            Transform runeRingTransform = null;
            Mesh runeRingMesh = GetOrBuildRunicWardRuneRingMesh(radius);
            Material runeRingMat = GetOrBuildRunicWardRuneRingMaterial();
            if (runeRingMesh != null && runeRingMat != null)
            {
                var runeRingGo = new GameObject(RunicWardRuneRingObjectName)
                {
                    hideFlags = HideFlags.HideAndDontSave
                };
                runeRingGo.transform.SetParent(domeGo.transform, false);
                runeRingGo.transform.localPosition = Vector3.zero;
                runeRingGo.transform.localRotation = Quaternion.Euler(4.5f, 0f, -2.5f);
                runeRingGo.transform.localScale = Vector3.one;

                MeshFilter runeMf = runeRingGo.AddComponent<MeshFilter>();
                runeMf.sharedMesh = runeRingMesh;

                MeshRenderer runeMr = runeRingGo.AddComponent<MeshRenderer>();
                runeMr.sharedMaterial = runeRingMat;
                runeMr.shadowCastingMode = ShadowCastingMode.Off;
                runeMr.receiveShadows = false;
                runeRingTransform = runeRingGo.transform;
            }

            // Subtle glowing cyan deck contact rune ring resting flat at deck height (y = +0.05m above pylon base)
            // so the translucent Fresnel Runic Ward visually grounds onto the War Longship's wooden deck planks.
            Transform deckRingTransform = null;
            Mesh deckRingMesh = GetOrBuildRunicWardDeckRingMesh(radius);
            Material deckRingMat = GetOrBuildRunicWardDeckRingMaterial();
            if (deckRingMesh != null && deckRingMat != null)
            {
                var deckRingGo = new GameObject(RunicWardDeckRingObjectName)
                {
                    hideFlags = HideFlags.HideAndDontSave
                };
                deckRingGo.transform.SetParent(domeGo.transform, false);
                deckRingGo.transform.localPosition = new Vector3(0f, -1.30f, 0f);
                deckRingGo.transform.localRotation = Quaternion.identity;
                deckRingGo.transform.localScale = Vector3.one;

                MeshFilter deckMf = deckRingGo.AddComponent<MeshFilter>();
                deckMf.sharedMesh = deckRingMesh;

                MeshRenderer deckMr = deckRingGo.AddComponent<MeshRenderer>();
                deckMr.sharedMaterial = deckRingMat;
                deckMr.shadowCastingMode = ShadowCastingMode.Off;
                deckMr.receiveShadows = false;
                deckRingTransform = deckRingGo.transform;
            }

            // Dedicated view-aligned billboard Fresnel silhouette halo ring (#8CF6FF, peak alpha 0.42)
            // framing the crystal-clear 5%-opacity glass bubble — 100% immune to Unity 6 vertex-alpha quirks.
            Mesh rimMesh = GetOrBuildRunicWardRimMesh();
            Material rimMat = GetOrBuildRunicWardRimMaterial();
            if (rimMesh != null && rimMat != null)
            {
                var rimGo = new GameObject(RunicWardFresnelRimObjectName)
                {
                    hideFlags = HideFlags.HideAndDontSave
                };
                rimGo.transform.SetParent(domeGo.transform, false);
                rimGo.transform.localPosition = Vector3.zero;
                rimGo.transform.localRotation = Quaternion.identity;
                rimGo.transform.localScale = Vector3.one * radius;

                MeshFilter rimMf = rimGo.AddComponent<MeshFilter>();
                rimMf.sharedMesh = rimMesh;

                MeshRenderer rimMr = rimGo.AddComponent<MeshRenderer>();
                rimMr.sharedMaterial = rimMat;
                rimMr.shadowCastingMode = ShadowCastingMode.Off;
                rimMr.receiveShadows = false;

                RunicWardFresnelDomeBehaviour fresnel = domeGo.AddComponent<RunicWardFresnelDomeBehaviour>();
                fresnel.Initialize(rimGo.transform, rimMr, runeRingTransform, deckRingTransform, radius);
            }
            else if (runeRingTransform != null || deckRingTransform != null)
            {
                RunicWardFresnelDomeBehaviour fresnel = domeGo.AddComponent<RunicWardFresnelDomeBehaviour>();
                fresnel.Initialize(null, null, runeRingTransform, deckRingTransform, radius);
            }

            return domeGo;
        }

        private sealed class RunicWardFresnelDomeBehaviour : MonoBehaviour
        {
            private Transform _rimTransform;
            private MeshRenderer _rimRenderer;
            private Transform _runeRingTransform;
            private Transform _deckRingTransform;
            private float _radius = RunicWardDomeRadius;

            public void Initialize(
                Transform rimTransform,
                MeshRenderer rimRenderer,
                Transform runeRingTransform,
                Transform deckRingTransform,
                float radius)
            {
                _rimTransform = rimTransform;
                _rimRenderer = rimRenderer;
                _runeRingTransform = runeRingTransform;
                _deckRingTransform = deckRingTransform;
                _radius = radius > 0.1f ? radius : RunicWardDomeRadius;
                UpdateFresnelSilhouetteRim();
            }

            private void LateUpdate()
            {
                UpdateFresnelSilhouetteRim();
            }

            private void UpdateFresnelSilhouetteRim()
            {
                if (GUIManager.IsHeadless())
                {
                    return;
                }

                if (_runeRingTransform != null)
                {
                    float runeYawDeg = (Time.unscaledTime * 8.5f) % 360f;
                    _runeRingTransform.localRotation = Quaternion.Euler(4.5f, runeYawDeg, -2.5f);
                }

                if (_deckRingTransform != null)
                {
                    float deckYawDeg = (-Time.unscaledTime * 4.5f) % 360f;
                    _deckRingTransform.localRotation = Quaternion.Euler(0f, deckYawDeg, 0f);
                }

                if (_rimTransform == null || _rimRenderer == null)
                {
                    return;
                }

                Transform camTransform = null;
                Camera mainCam = Camera.main;
                if (mainCam != null)
                {
                    camTransform = mainCam.transform;
                }
                else if (GameCamera.instance != null)
                {
                    camTransform = GameCamera.instance.transform;
                }

                if (camTransform == null)
                {
                    return;
                }

                Vector3 center = transform.position;
                Vector3 toCam = camTransform.position - center;
                float dist = toCam.magnitude;

                // Hide the outer silhouette ring when the camera is inside or right on the glass shell.
                if (dist <= _radius * 1.15f)
                {
                    if (_rimRenderer.enabled)
                    {
                        _rimRenderer.enabled = false;
                    }

                    return;
                }

                if (!_rimRenderer.enabled)
                {
                    _rimRenderer.enabled = true;
                }

                Vector3 dirToCam = toCam / dist;

                // Exact perspective tangent circle of a sphere of radius R viewed from distance d:
                // tangent plane shifts toward camera by R^2 / d with apparent radius R * sqrt(1 - (R/d)^2).
                float ratio = _radius / dist;
                float tangentShift = _radius * ratio;
                float silhouetteRadius = _radius * Mathf.Sqrt(Mathf.Max(0.05f, 1f - (ratio * ratio)));

                // Gentle breathing shimmer spin along the outer Fresnel silhouette halo.
                float spinDeg = (Time.unscaledTime * 7.5f) % 360f;
                Quaternion facing = Quaternion.LookRotation(-dirToCam, camTransform.up);

                _rimTransform.position = center + (dirToCam * tangentShift);
                _rimTransform.rotation = facing * Quaternion.Euler(0f, 0f, spinDeg);
                _rimTransform.localScale = Vector3.one * silhouetteRadius;
            }
        }

        private static Mesh GetOrBuildRunicWardDomeMesh(float radius)
        {
            if (_runicWardDomeMesh != null)
            {
                return _runicWardDomeMesh;
            }

            const int lonSegments = 36;
            const int latSegments = 20;
            int vertCount = (latSegments + 1) * (lonSegments + 1);

            var vertices = new Vector3[vertCount];
            var normals = new Vector3[vertCount];
            var uvs = new Vector2[vertCount];
            var colors = new Color[vertCount];
            var triangles = new int[latSegments * lonSegments * 6];

            int vIdx = 0;
            for (int lat = 0; lat <= latSegments; lat++)
            {
                float vFrac = (float)lat / latSegments;
                float phi = vFrac * Mathf.PI; // 0 = north pole (+Y), PI = south pole (-Y)
                float sinPhi = Mathf.Sin(phi);
                float cosPhi = Mathf.Cos(phi);

                for (int lon = 0; lon <= lonSegments; lon++)
                {
                    float uFrac = (float)lon / lonSegments;
                    float theta = uFrac * Mathf.PI * 2f;
                    float sinTheta = Mathf.Sin(theta);
                    float cosTheta = Mathf.Cos(theta);

                    Vector3 normal = new Vector3(sinPhi * cosTheta, cosPhi, sinPhi * sinTheta);
                    vertices[vIdx] = normal * radius;
                    normals[vIdx] = normal;
                    uvs[vIdx] = new Vector2(uFrac, vFrac);
                    colors[vIdx] = Color.white;
                    vIdx++;
                }
            }

            int tIdx = 0;
            int stride = lonSegments + 1;
            for (int lat = 0; lat < latSegments; lat++)
            {
                for (int lon = 0; lon < lonSegments; lon++)
                {
                    int i0 = (lat * stride) + lon;
                    int i1 = i0 + 1;
                    int i2 = i0 + stride;
                    int i3 = i2 + 1;

                    // Unity LH outward-facing CW triangles
                    triangles[tIdx++] = i0;
                    triangles[tIdx++] = i1;
                    triangles[tIdx++] = i2;

                    triangles[tIdx++] = i1;
                    triangles[tIdx++] = i3;
                    triangles[tIdx++] = i2;
                }
            }

            var mesh = new Mesh
            {
                name = "ValheimFlood_RunicWardDomeMesh",
                hideFlags = HideFlags.HideAndDontSave
            };
            mesh.vertices = vertices;
            mesh.normals = normals;
            mesh.uv = uvs;
            mesh.colors = colors;
            mesh.triangles = triangles;
            mesh.RecalculateBounds();
            _runicWardDomeMesh = mesh;
            return _runicWardDomeMesh;
        }

        private static Texture2D GetOrBuildRunicWardDomeTexture()
        {
            if (_runicWardDomeTexture != null)
            {
                return _runicWardDomeTexture;
            }

            const int width = 128;
            const int height = 128;
            var tex = new Texture2D(width, height, TextureFormat.RGBA32, mipChain: false, linear: false)
            {
                name = "ValheimFlood_RunicWardDomeTex",
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };

            var pixels = new Color[width * height];
            Color crystalBase = new Color(0.76f, 0.96f, 1.0f, 1.0f);
            Color crystalFacet = new Color(0.96f, 1.0f, 1.0f, 1.0f);

            // Razor-thin crystal-clear glass bubble: baked pixel alpha stays strictly in 0.045–0.067
            // across the glass interior, with a delicate double-hairline equatorial shimmer gleam.
            for (int y = 0; y < height; y++)
            {
                float v = (float)y / (height - 1);
                float sinLat = Mathf.Sin(v * Mathf.PI);

                // Whisper-subtle concentric equatorial Fresnel accent lines framing the inner rune band.
                float eqDistUpper = Mathf.Abs(v - 0.478f);
                float eqDistLower = Mathf.Abs(v - 0.522f);
                float eqFilament = Mathf.Max(
                    Mathf.Exp(-(eqDistUpper * eqDistUpper) / 0.000045f),
                    Mathf.Exp(-(eqDistLower * eqDistLower) / 0.000045f));

                for (int x = 0; x < width; x++)
                {
                    float u = (float)x / (width - 1);

                    // Ultra-delicate crystalline diamond micro-shimmer across the glass shell.
                    float diagA = Mathf.Abs(Mathf.Sin(((u * 8f) + (v * 6f)) * Mathf.PI));
                    float diagB = Mathf.Abs(Mathf.Sin(((u * 8f) - (v * 6f)) * Mathf.PI));
                    float facet = Mathf.Pow(Mathf.Min(diagA, diagB), 10f) * sinLat;
                    float eqShimmer = eqFilament * (0.78f + (0.22f * Mathf.Sin(u * Mathf.PI * 2f * 16f)));

                    Color c = Color.Lerp(crystalBase, crystalFacet, Mathf.Clamp01(facet + (eqShimmer * 0.75f)));
                    float baseAlpha = WardDomeInteriorAlphaBase + (facet * WardDomeInteriorAlphaFacetBoost);
                    c.a = Mathf.Clamp(baseAlpha + (eqShimmer * 0.038f), 0.04f, 0.105f);
                    pixels[(y * width) + x] = c;
                }
            }

            tex.SetPixels(pixels);
            tex.Apply(updateMipmaps: false, makeNoLongerReadable: true);
            _runicWardDomeTexture = tex;
            return _runicWardDomeTexture;
        }

        private static Material GetOrBuildRunicWardDomeMaterial()
        {
            if (_runicWardDomeMaterial != null)
            {
                return _runicWardDomeMaterial;
            }

            Shader shader = Shader.Find("Particles/Standard Unlit")
                ?? Shader.Find("Sprites/Default")
                ?? Shader.Find("UI/Default");
            if (shader == null)
            {
                return null;
            }

            var mat = new Material(shader)
            {
                name = "ValheimFlood_RunicWardDomeMat",
                hideFlags = HideFlags.HideAndDontSave,
                renderQueue = 3000
            };

            Texture2D domeTex = GetOrBuildRunicWardDomeTexture();
            if (domeTex != null && mat.HasProperty("_MainTex"))
            {
                mat.SetTexture("_MainTex", domeTex);
            }

            if (mat.HasProperty("_Color"))
            {
                mat.SetColor("_Color", WardDomeMaterialTint);
            }

            if (mat.HasProperty("_ColorMode"))
            {
                mat.SetFloat("_ColorMode", 0f);
            }

            if (mat.HasProperty("_Mode"))
            {
                mat.SetFloat("_Mode", 2f);
            }

            if (mat.HasProperty("_SrcBlend"))
            {
                mat.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
            }

            if (mat.HasProperty("_DstBlend"))
            {
                mat.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
            }

            if (mat.HasProperty("_ZWrite"))
            {
                mat.SetInt("_ZWrite", 0);
            }

            // Front-face only so front & back sphere hemispheres never double-blend into milky fog.
            if (mat.HasProperty("_Cull"))
            {
                mat.SetInt("_Cull", (int)CullMode.Back);
            }

            mat.DisableKeyword("_ALPHATEST_ON");
            mat.EnableKeyword("_ALPHABLEND_ON");
            mat.DisableKeyword("_ALPHAPREMULTIPLY_ON");

            _runicWardDomeMaterial = mat;
            return _runicWardDomeMaterial;
        }

        private static Mesh GetOrBuildRunicWardRimMesh()
        {
            if (_runicWardRimMesh != null)
            {
                return _runicWardRimMesh;
            }

            const int segments = 64;
            int vertCount = (segments + 1) * 2;
            var vertices = new Vector3[vertCount];
            var normals = new Vector3[vertCount];
            var uvs = new Vector2[vertCount];
            var colors = new Color[vertCount];
            var triangles = new int[segments * 6];

            for (int i = 0; i <= segments; i++)
            {
                float u = (float)i / segments;
                float angle = u * Mathf.PI * 2f;
                float cosA = Mathf.Cos(angle);
                float sinA = Mathf.Sin(angle);

                int innerIdx = i * 2;
                int outerIdx = innerIdx + 1;

                vertices[innerIdx] = new Vector3(cosA * WardFresnelRimInnerFraction, sinA * WardFresnelRimInnerFraction, 0f);
                vertices[outerIdx] = new Vector3(cosA * WardFresnelRimOuterFraction, sinA * WardFresnelRimOuterFraction, 0f);

                normals[innerIdx] = Vector3.back;
                normals[outerIdx] = Vector3.back;

                uvs[innerIdx] = new Vector2(u, 0f);
                uvs[outerIdx] = new Vector2(u, 1f);

                colors[innerIdx] = Color.white;
                colors[outerIdx] = Color.white;
            }

            int tIdx = 0;
            for (int i = 0; i < segments; i++)
            {
                int in0 = i * 2;
                int out0 = in0 + 1;
                int in1 = in0 + 2;
                int out1 = in0 + 3;

                // Unity LH front-facing CW when viewed from -Z toward +Z
                triangles[tIdx++] = in0;
                triangles[tIdx++] = out1;
                triangles[tIdx++] = out0;

                triangles[tIdx++] = in0;
                triangles[tIdx++] = in1;
                triangles[tIdx++] = out1;
            }

            var mesh = new Mesh
            {
                name = "ValheimFlood_RunicWardFresnelRimMesh",
                hideFlags = HideFlags.HideAndDontSave
            };
            mesh.vertices = vertices;
            mesh.normals = normals;
            mesh.uv = uvs;
            mesh.colors = colors;
            mesh.triangles = triangles;
            mesh.RecalculateBounds();
            _runicWardRimMesh = mesh;
            return _runicWardRimMesh;
        }

        private static Texture2D GetOrBuildRunicWardRimTexture()
        {
            if (_runicWardRimTexture != null)
            {
                return _runicWardRimTexture;
            }

            const int width = 128;
            const int height = 64;
            var tex = new Texture2D(width, height, TextureFormat.RGBA32, mipChain: false, linear: false)
            {
                name = "ValheimFlood_RunicWardFresnelRimTex",
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Bilinear,
                wrapModeU = TextureWrapMode.Repeat,
                wrapModeV = TextureWrapMode.Clamp
            };

            var pixels = new Color[width * height];
            const float peakV = 0.88f;

            for (int y = 0; y < height; y++)
            {
                float v = (float)y / (height - 1);

                // Steep Fresnel rise over the outer ~12% of the sphere radius peaking at r ~= R,
                // then silky anti-aliased outer halo fade to 0.0 alpha at v = 1.0.
                float radialMask;
                if (v <= peakV)
                {
                    float innerT = v / peakV;
                    radialMask = Mathf.Pow(innerT, 3.2f);
                }
                else
                {
                    float outerT = (1f - v) / (1f - peakV);
                    radialMask = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(outerT));
                }

                // Guarantee exact 0 alpha at both texture clamp boundaries to prevent edge seams.
                if (y == 0 || y == height - 1)
                {
                    radialMask = 0f;
                }

                // Subtle secondary inner Fresnel refraction echo at v ~= 0.60 for etched glass depth.
                float innerEchoDist = v - 0.60f;
                float innerEcho = (y > 0 && y < height - 1)
                    ? Mathf.Exp(-(innerEchoDist * innerEchoDist) / 0.00055f) * 0.20f
                    : 0f;
                float combinedMask = Mathf.Clamp01(radialMask + innerEcho);

                Color baseRimColor = Color.Lerp(WardFresnelRimInnerColor, WardFresnelRimPeakColor, Mathf.Pow(combinedMask, 0.65f));

                for (int x = 0; x < width; x++)
                {
                    float u = (float)x / width;
                    float shimmer = 0.90f + (0.10f * Mathf.Sin(u * Mathf.PI * 2f * 8f));
                    Color c = baseRimColor;
                    c.a = Mathf.Clamp01(combinedMask * WardFresnelRimPeakAlpha * shimmer);
                    pixels[(y * width) + x] = c;
                }
            }

            tex.SetPixels(pixels);
            tex.Apply(updateMipmaps: false, makeNoLongerReadable: true);
            _runicWardRimTexture = tex;
            return _runicWardRimTexture;
        }

        private static Material GetOrBuildRunicWardRimMaterial()
        {
            if (_runicWardRimMaterial != null)
            {
                return _runicWardRimMaterial;
            }

            Shader shader = Shader.Find("Particles/Standard Unlit")
                ?? Shader.Find("Sprites/Default")
                ?? Shader.Find("UI/Default");
            if (shader == null)
            {
                return null;
            }

            var mat = new Material(shader)
            {
                name = "ValheimFlood_RunicWardFresnelRimMat",
                hideFlags = HideFlags.HideAndDontSave,
                renderQueue = 3001
            };

            Texture2D rimTex = GetOrBuildRunicWardRimTexture();
            if (rimTex != null && mat.HasProperty("_MainTex"))
            {
                mat.SetTexture("_MainTex", rimTex);
            }

            if (mat.HasProperty("_Color"))
            {
                mat.SetColor("_Color", Color.white);
            }

            if (mat.HasProperty("_ColorMode"))
            {
                mat.SetFloat("_ColorMode", 0f);
            }

            if (mat.HasProperty("_Mode"))
            {
                mat.SetFloat("_Mode", 2f);
            }

            if (mat.HasProperty("_SrcBlend"))
            {
                mat.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
            }

            if (mat.HasProperty("_DstBlend"))
            {
                mat.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
            }

            if (mat.HasProperty("_ZWrite"))
            {
                mat.SetInt("_ZWrite", 0);
            }

            if (mat.HasProperty("_Cull"))
            {
                mat.SetInt("_Cull", (int)CullMode.Off);
            }

            mat.DisableKeyword("_ALPHATEST_ON");
            mat.EnableKeyword("_ALPHABLEND_ON");
            mat.DisableKeyword("_ALPHAPREMULTIPLY_ON");

            _runicWardRimMaterial = mat;
            return _runicWardRimMaterial;
        }

        private static Mesh GetOrBuildRunicWardRuneRingMesh(float radius)
        {
            if (_runicWardRuneRingMesh != null)
            {
                return _runicWardRuneRingMesh;
            }

            const int segments = 64;
            float bandRadius = radius * 0.955f;
            float bandHalfH = 0.145f;
            float innerFilamentR0 = radius * 0.855f;
            float innerFilamentR1 = radius * 0.915f;

            // Part 1: vertical cylindrical equatorial etched-rune band (verts 0 .. (segments+1)*2 - 1)
            // Part 2: delicate concentric horizontal inner halo ring (verts offset .. offset + (segments+1)*2 - 1)
            int partVertCount = (segments + 1) * 2;
            var vertices = new Vector3[partVertCount * 2];
            var normals = new Vector3[partVertCount * 2];
            var uvs = new Vector2[partVertCount * 2];
            var colors = new Color[partVertCount * 2];
            var triangles = new int[segments * 12];

            for (int i = 0; i <= segments; i++)
            {
                float u = (float)i / segments;
                float angle = u * Mathf.PI * 2f;
                float cosA = Mathf.Cos(angle);
                float sinA = Mathf.Sin(angle);
                Vector3 radial = new Vector3(cosA, 0f, sinA);

                int b0 = i * 2;
                int b1 = b0 + 1;
                vertices[b0] = new Vector3(cosA * bandRadius, -bandHalfH, sinA * bandRadius);
                vertices[b1] = new Vector3(cosA * bandRadius, bandHalfH, sinA * bandRadius);
                normals[b0] = radial;
                normals[b1] = radial;
                uvs[b0] = new Vector2(u, 0f);
                uvs[b1] = new Vector2(u, 1f);
                colors[b0] = Color.white;
                colors[b1] = Color.white;

                int r0 = partVertCount + (i * 2);
                int r1 = r0 + 1;
                vertices[r0] = new Vector3(cosA * innerFilamentR0, 0f, sinA * innerFilamentR0);
                vertices[r1] = new Vector3(cosA * innerFilamentR1, 0f, sinA * innerFilamentR1);
                normals[r0] = Vector3.up;
                normals[r1] = Vector3.up;
                // Sample the crisp double-hairline concentric border strip near v = 0.03..0.18
                uvs[r0] = new Vector2(u, 0.03f);
                uvs[r1] = new Vector2(u, 0.18f);
                colors[r0] = Color.white;
                colors[r1] = Color.white;
            }

            int tIdx = 0;
            for (int i = 0; i < segments; i++)
            {
                int b0 = i * 2;
                int b1 = b0 + 1;
                int b2 = b0 + 2;
                int b3 = b0 + 3;

                triangles[tIdx++] = b0;
                triangles[tIdx++] = b1;
                triangles[tIdx++] = b2;

                triangles[tIdx++] = b1;
                triangles[tIdx++] = b3;
                triangles[tIdx++] = b2;

                int r0 = partVertCount + (i * 2);
                int r1 = r0 + 1;
                int r2 = r0 + 2;
                int r3 = r0 + 3;

                triangles[tIdx++] = r0;
                triangles[tIdx++] = r1;
                triangles[tIdx++] = r2;

                triangles[tIdx++] = r1;
                triangles[tIdx++] = r3;
                triangles[tIdx++] = r2;
            }

            var mesh = new Mesh
            {
                name = "ValheimFlood_RunicWardRuneRingMesh",
                hideFlags = HideFlags.HideAndDontSave
            };
            mesh.vertices = vertices;
            mesh.normals = normals;
            mesh.uv = uvs;
            mesh.colors = colors;
            mesh.triangles = triangles;
            mesh.RecalculateBounds();
            _runicWardRuneRingMesh = mesh;
            return _runicWardRuneRingMesh;
        }

        private static Texture2D GetOrBuildRunicWardRuneRingTexture()
        {
            if (_runicWardRuneRingTexture != null)
            {
                return _runicWardRuneRingTexture;
            }

            const int width = 256;
            const int height = 64;
            var tex = new Texture2D(width, height, TextureFormat.RGBA32, mipChain: false, linear: false)
            {
                name = "ValheimFlood_RunicWardRuneRingTex",
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Bilinear,
                wrapModeU = TextureWrapMode.Repeat,
                wrapModeV = TextureWrapMode.Clamp
            };

            var pixels = new Color[width * height];
            Color runeIceColor = new Color(0.68f, 0.97f, 1.0f, 1.0f);
            Color runeCoreColor = new Color(0.88f, 1.0f, 1.0f, 1.0f);

            // Start 100% transparent so the crystal-clear dome never loses visibility between rune strokes.
            for (int i = 0; i < pixels.Length; i++)
            {
                pixels[i] = new Color(runeIceColor.r, runeIceColor.g, runeIceColor.b, 0f);
            }

            // Delicate concentric hairline border filaments along top & bottom of the rune band.
            for (int x = 0; x < width; x++)
            {
                float u = (float)x / width;
                float pulse = 0.82f + (0.18f * Mathf.Sin(u * Mathf.PI * 2f * 16f));
                BlendRunePixel(pixels, width, height, x, 5, runeIceColor, 0.08f * pulse);
                BlendRunePixel(pixels, width, height, x, 8, runeCoreColor, 0.19f * pulse);
                BlendRunePixel(pixels, width, height, x, 9, runeIceColor, 0.09f * pulse);

                BlendRunePixel(pixels, width, height, x, 54, runeIceColor, 0.09f * pulse);
                BlendRunePixel(pixels, width, height, x, 55, runeCoreColor, 0.19f * pulse);
                BlendRunePixel(pixels, width, height, x, 58, runeIceColor, 0.08f * pulse);
            }

            // 16 Elder Futhark-inspired etched Norse glyphs evenly spaced around the equatorial band.
            const int runeSlots = 16;
            const float cellW = (float)width / runeSlots;
            const float yBot = 16f;
            const float yMid = 32f;
            const float yTop = 48f;
            const float strokeW = 1.15f;
            const float runeAlpha = 0.28f;

            for (int slot = 0; slot < runeSlots; slot++)
            {
                float cx = (slot + 0.5f) * cellW;
                float xL = cx - 4.0f;
                float xR = cx + 4.0f;

                // Subtle diamond divider dot between adjacent runes
                float sepX = slot * cellW;
                DrawRuneSegment(pixels, width, height, sepX, yMid - 1.5f, sepX, yMid + 1.5f, 1.0f, runeIceColor, 0.18f);

                switch (slot % 8)
                {
                    case 0: // Algiz (protection ward rune)
                        DrawRuneSegment(pixels, width, height, cx, yBot, cx, yTop, strokeW, runeCoreColor, runeAlpha);
                        DrawRuneSegment(pixels, width, height, cx, yMid + 2f, xL, yTop - 1f, strokeW, runeCoreColor, runeAlpha);
                        DrawRuneSegment(pixels, width, height, cx, yMid + 2f, xR, yTop - 1f, strokeW, runeCoreColor, runeAlpha);
                        break;
                    case 1: // Ansuz
                        DrawRuneSegment(pixels, width, height, xL + 1f, yBot, xL + 1f, yTop, strokeW, runeCoreColor, runeAlpha);
                        DrawRuneSegment(pixels, width, height, xL + 1f, yTop - 1f, xR, yMid + 5f, strokeW, runeCoreColor, runeAlpha);
                        DrawRuneSegment(pixels, width, height, xL + 1f, yMid + 4f, xR, yMid - 4f, strokeW, runeCoreColor, runeAlpha);
                        break;
                    case 2: // Tiwaz
                        DrawRuneSegment(pixels, width, height, cx, yBot, cx, yTop, strokeW, runeCoreColor, runeAlpha);
                        DrawRuneSegment(pixels, width, height, xL, yTop - 7f, cx, yTop, strokeW, runeCoreColor, runeAlpha);
                        DrawRuneSegment(pixels, width, height, xR, yTop - 7f, cx, yTop, strokeW, runeCoreColor, runeAlpha);
                        break;
                    case 3: // Gebo
                        DrawRuneSegment(pixels, width, height, xL, yBot + 2f, xR, yTop - 2f, strokeW, runeCoreColor, runeAlpha);
                        DrawRuneSegment(pixels, width, height, xL, yTop - 2f, xR, yBot + 2f, strokeW, runeCoreColor, runeAlpha);
                        break;
                    case 4: // Othala
                        DrawRuneSegment(pixels, width, height, xL, yBot, cx, yMid, strokeW, runeCoreColor, runeAlpha);
                        DrawRuneSegment(pixels, width, height, xR, yBot, cx, yMid, strokeW, runeCoreColor, runeAlpha);
                        DrawRuneSegment(pixels, width, height, cx, yMid, xL, yMid + 8f, strokeW, runeCoreColor, runeAlpha);
                        DrawRuneSegment(pixels, width, height, cx, yMid, xR, yMid + 8f, strokeW, runeCoreColor, runeAlpha);
                        DrawRuneSegment(pixels, width, height, xL, yMid + 8f, cx, yTop, strokeW, runeCoreColor, runeAlpha);
                        DrawRuneSegment(pixels, width, height, xR, yMid + 8f, cx, yTop, strokeW, runeCoreColor, runeAlpha);
                        break;
                    case 5: // Raidho
                        DrawRuneSegment(pixels, width, height, xL + 1f, yBot, xL + 1f, yTop, strokeW, runeCoreColor, runeAlpha);
                        DrawRuneSegment(pixels, width, height, xL + 1f, yTop, xR, yMid + 6f, strokeW, runeCoreColor, runeAlpha);
                        DrawRuneSegment(pixels, width, height, xR, yMid + 6f, xL + 1f, yMid, strokeW, runeCoreColor, runeAlpha);
                        DrawRuneSegment(pixels, width, height, xL + 1f, yMid, xR, yBot, strokeW, runeCoreColor, runeAlpha);
                        break;
                    case 6: // Sowilo
                        DrawRuneSegment(pixels, width, height, xR, yTop, xL, yMid + 3f, strokeW, runeCoreColor, runeAlpha);
                        DrawRuneSegment(pixels, width, height, xL, yMid + 3f, xR, yMid - 3f, strokeW, runeCoreColor, runeAlpha);
                        DrawRuneSegment(pixels, width, height, xR, yMid - 3f, xL, yBot, strokeW, runeCoreColor, runeAlpha);
                        break;
                    default: // Eihwaz
                        DrawRuneSegment(pixels, width, height, cx, yBot, cx, yTop, strokeW, runeCoreColor, runeAlpha);
                        DrawRuneSegment(pixels, width, height, cx, yTop, xR, yTop - 6f, strokeW, runeCoreColor, runeAlpha);
                        DrawRuneSegment(pixels, width, height, cx, yBot, xL, yBot + 6f, strokeW, runeCoreColor, runeAlpha);
                        break;
                }
            }

            tex.SetPixels(pixels);
            tex.Apply(updateMipmaps: false, makeNoLongerReadable: true);
            _runicWardRuneRingTexture = tex;
            return _runicWardRuneRingTexture;
        }

        private static void DrawRuneSegment(
            Color[] pixels,
            int width,
            int height,
            float x0,
            float y0,
            float x1,
            float y1,
            float halfThickness,
            Color color,
            float peakAlpha)
        {
            int minX = Mathf.FloorToInt(Mathf.Min(x0, x1) - halfThickness - 1.5f);
            int maxX = Mathf.CeilToInt(Mathf.Max(x0, x1) + halfThickness + 1.5f);
            int minY = Mathf.Max(2, Mathf.FloorToInt(Mathf.Min(y0, y1) - halfThickness - 1.5f));
            int maxY = Mathf.Min(height - 3, Mathf.CeilToInt(Mathf.Max(y0, y1) + halfThickness + 1.5f));

            float vx = x1 - x0;
            float vy = y1 - y0;
            float lenSq = (vx * vx) + (vy * vy);

            for (int y = minY; y <= maxY; y++)
            {
                for (int x = minX; x <= maxX; x++)
                {
                    float wx = x - x0;
                    float wy = y - y0;
                    float t = lenSq > 0.0001f ? Mathf.Clamp01(((wx * vx) + (wy * vy)) / lenSq) : 0f;
                    float dx = wx - (t * vx);
                    float dy = wy - (t * vy);
                    float dist = Mathf.Sqrt((dx * dx) + (dy * dy));
                    if (dist > halfThickness + 1.0f)
                    {
                        continue;
                    }

                    float coverage = 1f - Mathf.SmoothStep(halfThickness * 0.45f, halfThickness + 1.0f, dist);
                    if (coverage > 0.001f)
                    {
                        BlendRunePixel(pixels, width, height, x, y, color, coverage * peakAlpha);
                    }
                }
            }
        }

        private static void BlendRunePixel(Color[] pixels, int width, int height, int x, int y, Color color, float alpha)
        {
            if (y <= 0 || y >= height - 1)
            {
                return;
            }

            int wrappedX = ((x % width) + width) % width;
            int idx = (y * width) + wrappedX;
            if (alpha > pixels[idx].a)
            {
                pixels[idx] = new Color(color.r, color.g, color.b, Mathf.Clamp01(alpha));
            }
        }

        private static Material GetOrBuildRunicWardRuneRingMaterial()
        {
            if (_runicWardRuneRingMaterial != null)
            {
                return _runicWardRuneRingMaterial;
            }

            Shader shader = Shader.Find("Particles/Standard Unlit")
                ?? Shader.Find("Sprites/Default")
                ?? Shader.Find("UI/Default");
            if (shader == null)
            {
                return null;
            }

            var mat = new Material(shader)
            {
                name = "ValheimFlood_RunicWardRuneRingMat",
                hideFlags = HideFlags.HideAndDontSave,
                renderQueue = 3002
            };

            Texture2D runeTex = GetOrBuildRunicWardRuneRingTexture();
            if (runeTex != null && mat.HasProperty("_MainTex"))
            {
                mat.SetTexture("_MainTex", runeTex);
            }

            if (mat.HasProperty("_Color"))
            {
                mat.SetColor("_Color", Color.white);
            }

            if (mat.HasProperty("_ColorMode"))
            {
                mat.SetFloat("_ColorMode", 0f);
            }

            if (mat.HasProperty("_Mode"))
            {
                mat.SetFloat("_Mode", 2f);
            }

            if (mat.HasProperty("_SrcBlend"))
            {
                mat.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
            }

            if (mat.HasProperty("_DstBlend"))
            {
                mat.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
            }

            if (mat.HasProperty("_ZWrite"))
            {
                mat.SetInt("_ZWrite", 0);
            }

            if (mat.HasProperty("_Cull"))
            {
                mat.SetInt("_Cull", (int)CullMode.Off);
            }

            mat.DisableKeyword("_ALPHATEST_ON");
            mat.EnableKeyword("_ALPHABLEND_ON");
            mat.DisableKeyword("_ALPHAPREMULTIPLY_ON");

            _runicWardRuneRingMaterial = mat;
            return _runicWardRuneRingMaterial;
        }

        private static Mesh GetOrBuildRunicWardDeckRingMesh(float radius)
        {
            if (_runicWardDeckRingMesh != null)
            {
                return _runicWardDeckRingMesh;
            }

            const int segments = 64;
            float innerR = radius * 0.54f;
            float outerR = radius * 0.78f;
            int vertCount = (segments + 1) * 2;

            var vertices = new Vector3[vertCount];
            var normals = new Vector3[vertCount];
            var uvs = new Vector2[vertCount];
            var colors = new Color[vertCount];
            var triangles = new int[segments * 6];

            for (int i = 0; i <= segments; i++)
            {
                float u = (float)i / segments;
                float angle = u * Mathf.PI * 2f;
                float cosA = Mathf.Cos(angle);
                float sinA = Mathf.Sin(angle);

                int v0 = i * 2;
                int v1 = v0 + 1;
                vertices[v0] = new Vector3(cosA * innerR, 0f, sinA * innerR);
                vertices[v1] = new Vector3(cosA * outerR, 0f, sinA * outerR);
                normals[v0] = Vector3.up;
                normals[v1] = Vector3.up;
                uvs[v0] = new Vector2(u, 0f);
                uvs[v1] = new Vector2(u, 1f);
                colors[v0] = Color.white;
                colors[v1] = Color.white;
            }

            int tIdx = 0;
            for (int i = 0; i < segments; i++)
            {
                int in0 = i * 2;
                int out0 = in0 + 1;
                int in1 = in0 + 2;
                int out1 = in0 + 3;

                // Unity LH upward-facing CW triangles (Cross(+Z, +X) = +Y)
                triangles[tIdx++] = in0;
                triangles[tIdx++] = in1;
                triangles[tIdx++] = out0;

                triangles[tIdx++] = in1;
                triangles[tIdx++] = out1;
                triangles[tIdx++] = out0;
            }

            var mesh = new Mesh
            {
                name = "ValheimFlood_RunicWardDeckRingMesh",
                hideFlags = HideFlags.HideAndDontSave
            };
            mesh.vertices = vertices;
            mesh.normals = normals;
            mesh.uv = uvs;
            mesh.colors = colors;
            mesh.triangles = triangles;
            mesh.RecalculateBounds();
            _runicWardDeckRingMesh = mesh;
            return _runicWardDeckRingMesh;
        }

        private static Texture2D GetOrBuildRunicWardDeckRingTexture()
        {
            if (_runicWardDeckRingTexture != null)
            {
                return _runicWardDeckRingTexture;
            }

            const int width = 256;
            const int height = 64;
            var tex = new Texture2D(width, height, TextureFormat.RGBA32, mipChain: false, linear: false)
            {
                name = "ValheimFlood_RunicWardDeckRingTex",
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Bilinear,
                wrapModeU = TextureWrapMode.Repeat,
                wrapModeV = TextureWrapMode.Clamp
            };

            var pixels = new Color[width * height];
            Color cyanSoft = new Color(0.32f, 0.88f, 1.0f, 1.0f);
            Color cyanCore = new Color(0.76f, 0.98f, 1.0f, 1.0f);

            for (int y = 0; y < height; y++)
            {
                float v = (float)y / (height - 1);
                // Soft deck contact halo peaking around v = 0.56 with exact 0 alpha at inner/outer edges
                float edgeFade = (y == 0 || y == height - 1)
                    ? 0f
                    : Mathf.Sin(v * Mathf.PI);
                float contactBand = Mathf.Exp(-((v - 0.56f) * (v - 0.56f)) / 0.032f) * 0.20f * edgeFade;
                float innerLine = Mathf.Exp(-((v - 0.22f) * (v - 0.22f)) / 0.0010f) * 0.34f * edgeFade;
                float outerLine = Mathf.Exp(-((v - 0.82f) * (v - 0.82f)) / 0.0009f) * 0.42f * edgeFade;

                for (int x = 0; x < width; x++)
                {
                    float u = (float)x / width;
                    float shimmer = 0.86f + (0.14f * Mathf.Sin(u * Mathf.PI * 2f * 16f));
                    float alpha = Mathf.Clamp01((contactBand + innerLine + outerLine) * shimmer);
                    Color c = Color.Lerp(cyanSoft, cyanCore, Mathf.Clamp01((innerLine + outerLine) * 1.9f));
                    c.a = alpha;
                    pixels[(y * width) + x] = c;
                }
            }

            // 16 etched cyan deck contact rune chevrons bridging inner & outer magic circle rings
            const int runeSlots = 16;
            const float cellW = (float)width / runeSlots;
            for (int slot = 0; slot < runeSlots; slot++)
            {
                float cx = (slot + 0.5f) * cellW;
                float xL = cx - 3.5f;
                float xR = cx + 3.5f;
                DrawRuneSegment(pixels, width, height, cx, 19f, cx, 46f, 1.0f, cyanCore, 0.42f);
                if ((slot & 1) == 0)
                {
                    DrawRuneSegment(pixels, width, height, xL, 38f, cx, 46f, 0.9f, cyanCore, 0.38f);
                    DrawRuneSegment(pixels, width, height, xR, 38f, cx, 46f, 0.9f, cyanCore, 0.38f);
                }
                else
                {
                    DrawRuneSegment(pixels, width, height, xL, 26f, xR, 39f, 0.9f, cyanCore, 0.36f);
                }
            }

            tex.SetPixels(pixels);
            tex.Apply(updateMipmaps: false, makeNoLongerReadable: true);
            _runicWardDeckRingTexture = tex;
            return _runicWardDeckRingTexture;
        }

        private static Material GetOrBuildRunicWardDeckRingMaterial()
        {
            if (_runicWardDeckRingMaterial != null)
            {
                return _runicWardDeckRingMaterial;
            }

            Shader shader = Shader.Find("Particles/Standard Unlit")
                ?? Shader.Find("Sprites/Default")
                ?? Shader.Find("UI/Default");
            if (shader == null)
            {
                return null;
            }

            var mat = new Material(shader)
            {
                name = "ValheimFlood_RunicWardDeckRingMat",
                hideFlags = HideFlags.HideAndDontSave,
                renderQueue = 3001
            };

            Texture2D deckTex = GetOrBuildRunicWardDeckRingTexture();
            if (deckTex != null && mat.HasProperty("_MainTex"))
            {
                mat.SetTexture("_MainTex", deckTex);
            }

            if (mat.HasProperty("_Color"))
            {
                mat.SetColor("_Color", Color.white);
            }

            if (mat.HasProperty("_ColorMode"))
            {
                mat.SetFloat("_ColorMode", 0f);
            }

            if (mat.HasProperty("_Mode"))
            {
                mat.SetFloat("_Mode", 2f);
            }

            if (mat.HasProperty("_SrcBlend"))
            {
                mat.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
            }

            if (mat.HasProperty("_DstBlend"))
            {
                mat.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
            }

            if (mat.HasProperty("_ZWrite"))
            {
                mat.SetInt("_ZWrite", 0);
            }

            if (mat.HasProperty("_Cull"))
            {
                mat.SetInt("_Cull", (int)CullMode.Off);
            }

            mat.DisableKeyword("_ALPHATEST_ON");
            mat.EnableKeyword("_ALPHABLEND_ON");
            mat.DisableKeyword("_ALPHAPREMULTIPLY_ON");

            _runicWardDeckRingMaterial = mat;
            return _runicWardDeckRingMaterial;
        }

        // -----------------------------------------------------------------
        // 6. Mead-Barrel Float Pontoon Cluster (GMod-Style Barrel Rafts)
        // -----------------------------------------------------------------

        public static GameObject CreateBarrelPontoonClusterInstance(
            Transform parent = null,
            Vector3? localPos = null,
            Quaternion? localRot = null,
            string objectName = BarrelPontoonClusterObjectName)
        {
            return CreateAssetInstance(
                BarrelPontoonClusterAsset,
                parent,
                localPos ?? Vector3.zero,
                localRot ?? Quaternion.identity,
                string.IsNullOrWhiteSpace(objectName) ? BarrelPontoonClusterObjectName : objectName);
        }

        /// <summary>
        /// Replaces a placed <c>fermenter</c> raft piece's visual with our Blender-sculpted
        /// 3-barrel pontoon cluster and silences vanilla Fermenter interactable prompts.
        /// </summary>
        public static GameObject EnsureBarrelPontoonVisualOnPiece(GameObject pieceRoot)
        {
            if (GUIManager.IsHeadless() || pieceRoot == null)
            {
                return null;
            }

            Fermenter[] fermenters = pieceRoot.GetComponentsInChildren<Fermenter>(true);
            if (fermenters != null)
            {
                for (int i = 0; i < fermenters.Length; i++)
                {
                    if (fermenters[i] != null)
                    {
                        fermenters[i].enabled = false;
                    }
                }
            }

            Switch[] switches = pieceRoot.GetComponentsInChildren<Switch>(true);
            if (switches != null)
            {
                for (int i = 0; i < switches.Length; i++)
                {
                    if (switches[i] != null)
                    {
                        switches[i].enabled = false;
                    }
                }
            }

            Renderer[] renderers = pieceRoot.GetComponentsInChildren<Renderer>(true);
            if (renderers != null)
            {
                for (int i = 0; i < renderers.Length; i++)
                {
                    Renderer r = renderers[i];
                    if (r != null && r.gameObject != null &&
                        !r.gameObject.name.StartsWith("ValheimFlood_", StringComparison.Ordinal))
                    {
                        r.enabled = false;
                    }
                }
            }

            Transform existing = pieceRoot.transform.Find(BarrelPontoonClusterObjectName);
            if (existing != null)
            {
                return existing.gameObject;
            }

            return CreateBarrelPontoonClusterInstance(
                pieceRoot.transform,
                Vector3.zero,
                Quaternion.identity,
                BarrelPontoonClusterObjectName);
        }

        // -----------------------------------------------------------------
        // 7. Painted Viking Gunwale Shield (+X Outward, +Y Up)
        // -----------------------------------------------------------------

        public static GameObject CreatePaintedGunwaleShieldInstance(
            Transform parent = null,
            Vector3? localPos = null,
            Quaternion? localRot = null,
            string objectName = PaintedGunwaleShieldObjectName)
        {
            return CreateAssetInstance(
                PaintedGunwaleShieldAsset,
                parent,
                localPos ?? Vector3.zero,
                localRot ?? Quaternion.identity,
                string.IsNullOrWhiteSpace(objectName) ? PaintedGunwaleShieldObjectName : objectName);
        }

        public static Vector3 GetRunicWardPylonLocalOffset(FloodShipClass shipClass)
        {
            switch (shipClass)
            {
                case FloodShipClass.Raft:
                    return new Vector3(0f, 0.62f, -0.8f);
                case FloodShipClass.Karve:
                    return new Vector3(0f, 0.80f, -0.6f);
                case FloodShipClass.Longship:
                    return new Vector3(0f, 1.00f, -1.1f);
                default:
                    return new Vector3(0f, 1.90f, -1.75f);
            }
        }

        public static GameObject EnsureRunicWardPylonMountedOnShip(Ship ship, FloodShipClass shipClass)
        {
            if (GUIManager.IsHeadless() || ship == null)
            {
                return null;
            }

            Vector3 localPos = GetRunicWardPylonLocalOffset(shipClass);
            Transform existing = ship.transform.Find(RunicWardPylonObjectName);
            if (existing != null)
            {
                existing.localPosition = localPos;
                existing.localRotation = Quaternion.identity;
                existing.localScale = Vector3.one;
                return existing.gameObject;
            }

            return CreateRunicWardPylonInstance(
                ship.transform,
                localPos,
                Quaternion.identity,
                RunicWardPylonObjectName,
                lightRange: 2.6f,
                lightIntensity: 1.30f,
                lightColor: ShipWardLightColor);
        }

        // -----------------------------------------------------------------
        // Cleanup
        // -----------------------------------------------------------------

        public static void Dispose()
        {
            _hiddenVanillaRaftShipIds.Clear();
            DrakkarShipEngine.DisposeSharedAssets();

            for (int i = 0; i < AllAssets.Length; i++)
            {
                AllAssets[i].Dispose();
            }

            if (_runicWardDomeMaterial != null)
            {
                UnityEngine.Object.Destroy(_runicWardDomeMaterial);
                _runicWardDomeMaterial = null;
            }

            if (_runicWardDomeTexture != null)
            {
                UnityEngine.Object.Destroy(_runicWardDomeTexture);
                _runicWardDomeTexture = null;
            }

            if (_runicWardDomeMesh != null)
            {
                UnityEngine.Object.Destroy(_runicWardDomeMesh);
                _runicWardDomeMesh = null;
            }

            if (_runicWardRimMaterial != null)
            {
                UnityEngine.Object.Destroy(_runicWardRimMaterial);
                _runicWardRimMaterial = null;
            }

            if (_runicWardRimTexture != null)
            {
                UnityEngine.Object.Destroy(_runicWardRimTexture);
                _runicWardRimTexture = null;
            }

            if (_runicWardRimMesh != null)
            {
                UnityEngine.Object.Destroy(_runicWardRimMesh);
                _runicWardRimMesh = null;
            }

            if (_runicWardRuneRingMaterial != null)
            {
                UnityEngine.Object.Destroy(_runicWardRuneRingMaterial);
                _runicWardRuneRingMaterial = null;
            }

            if (_runicWardRuneRingTexture != null)
            {
                UnityEngine.Object.Destroy(_runicWardRuneRingTexture);
                _runicWardRuneRingTexture = null;
            }

            if (_runicWardRuneRingMesh != null)
            {
                UnityEngine.Object.Destroy(_runicWardRuneRingMesh);
                _runicWardRuneRingMesh = null;
            }

            if (_runicWardDeckRingMaterial != null)
            {
                UnityEngine.Object.Destroy(_runicWardDeckRingMaterial);
                _runicWardDeckRingMaterial = null;
            }

            if (_runicWardDeckRingTexture != null)
            {
                UnityEngine.Object.Destroy(_runicWardDeckRingTexture);
                _runicWardDeckRingTexture = null;
            }

            if (_runicWardDeckRingMesh != null)
            {
                UnityEngine.Object.Destroy(_runicWardDeckRingMesh);
                _runicWardDeckRingMesh = null;
            }

            if (_ballistaPedestalMaterial != null)
            {
                UnityEngine.Object.Destroy(_ballistaPedestalMaterial);
                _ballistaPedestalMaterial = null;
            }

            if (_ballistaPedestalMesh != null)
            {
                UnityEngine.Object.Destroy(_ballistaPedestalMesh);
                _ballistaPedestalMesh = null;
            }

            if (_ballistaBaseMesh != null)
            {
                UnityEngine.Object.Destroy(_ballistaBaseMesh);
                _ballistaBaseMesh = null;
            }

            if (_ballistaCarriageMesh != null)
            {
                UnityEngine.Object.Destroy(_ballistaCarriageMesh);
                _ballistaCarriageMesh = null;
            }

            if (_bargeRudderMaterial != null)
            {
                UnityEngine.Object.Destroy(_bargeRudderMaterial);
                _bargeRudderMaterial = null;
            }

            if (_bargeRudderMesh != null)
            {
                UnityEngine.Object.Destroy(_bargeRudderMesh);
                _bargeRudderMesh = null;
            }
        }

        // -----------------------------------------------------------------
        // Shared Zero-ZDO Mesh/Material Instantiation & Unity LH OBJ Parser
        // -----------------------------------------------------------------

        private static GameObject CreateAssetInstance(
            CustomModelAsset asset,
            Transform parent,
            Vector3 localPos,
            Quaternion localRot,
            string objectName)
        {
            if (GUIManager.IsHeadless() || asset == null)
            {
                return null;
            }

            Mesh mesh = GetOrBuildAssetMesh(asset);
            Material mat = GetOrBuildAssetMaterial(asset);
            if (mesh == null || mat == null)
            {
                return null;
            }

            var go = new GameObject(objectName)
            {
                hideFlags = HideFlags.HideAndDontSave
            };

            MeshFilter mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = mesh;

            MeshRenderer mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = ShadowCastingMode.On;
            mr.receiveShadows = true;

            if (parent != null)
            {
                go.transform.SetParent(parent, false);
                go.transform.localPosition = localPos;
                go.transform.localRotation = localRot;
                go.transform.localScale = Vector3.one;
            }
            else
            {
                go.transform.SetPositionAndRotation(localPos, localRot);
                go.transform.localScale = Vector3.one;
            }

            return go;
        }

        private static Mesh GetOrBuildAssetMesh(CustomModelAsset asset)
        {
            if (GUIManager.IsHeadless() || asset == null)
            {
                return null;
            }

            if (asset.Mesh != null)
            {
                return asset.Mesh;
            }

            string objText = ReadEmbeddedText(asset.ObjResource);
            if (string.IsNullOrWhiteSpace(objText))
            {
                Jotunn.Logger.LogWarning($"[FloodCustomModelBuilder] Missing embedded OBJ resource '{asset.ObjResource}'.");
                return null;
            }

            asset.Mesh = BuildMeshFromUnityLeftHandedObj(objText, $"ValheimFlood_{asset.AssetKey}Mesh");
            return asset.Mesh;
        }

        private static Material GetOrBuildAssetMaterial(CustomModelAsset asset)
        {
            if (GUIManager.IsHeadless() || asset == null)
            {
                return null;
            }

            GameObject livePrefab = ResolveLiveMaterialPrefab(asset.PrimarySourcePrefab, asset.SecondarySourcePrefab);
            bool hasLivePrefab = livePrefab != null;

            if (asset.Material != null && (asset.MaterialBuiltFromValheimPrefab || !hasLivePrefab))
            {
                return asset.Material;
            }

            if (asset.AlbedoTex == null)
            {
                asset.AlbedoTex = LoadEmbeddedTexture(asset.AlbedoResource, linear: false, $"ValheimFlood_{asset.AssetKey}Albedo");
            }

            if (asset.NormalTex == null)
            {
                asset.NormalTex = LoadEmbeddedTexture(asset.NormalResource, linear: true, $"ValheimFlood_{asset.AssetKey}Normal");
            }

            if (asset.EnableEmission && !asset.UseAlbedoAsEmission && asset.EmissionTex == null && !string.IsNullOrEmpty(asset.EmissionResource))
            {
                asset.EmissionTex = LoadEmbeddedTexture(
                    asset.EmissionResource,
                    linear: false,
                    $"ValheimFlood_{asset.AssetKey}Emission",
                    skipIfPureBlack: true);
            }

            Material sourceMat = null;
            if (livePrefab != null)
            {
                MeshRenderer[] activeRenderers = livePrefab.GetComponentsInChildren<MeshRenderer>(false);
                for (int r = 0; r < activeRenderers.Length; r++)
                {
                    MeshRenderer mr = activeRenderers[r];
                    if (mr == null || mr.sharedMaterial == null)
                    {
                        continue;
                    }

                    if (sourceMat == null)
                    {
                        sourceMat = mr.sharedMaterial;
                    }

                    if (mr.sharedMaterial.shader != null &&
                        mr.sharedMaterial.shader.name.IndexOf("Piece", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        sourceMat = mr.sharedMaterial;
                        break;
                    }
                }
            }

            Material mat;
            if (sourceMat != null)
            {
                mat = new Material(sourceMat);
                asset.MaterialBuiltFromValheimPrefab = true;
            }
            else
            {
                Shader shader = Shader.Find("Custom/Piece") ?? Shader.Find("Standard");
                if (shader == null)
                {
                    Jotunn.Logger.LogWarning($"[FloodCustomModelBuilder] Unable to resolve Custom/Piece or Standard shader for '{asset.AssetKey}'.");
                    return null;
                }

                mat = new Material(shader);
                asset.MaterialBuiltFromValheimPrefab = false;
            }

            mat.name = $"ValheimFlood_{asset.AssetKey}Mat";
            mat.hideFlags = HideFlags.HideAndDontSave;

            if (asset.AlbedoTex != null && mat.HasProperty("_MainTex"))
            {
                mat.SetTexture("_MainTex", asset.AlbedoTex);
                mat.mainTextureScale = Vector2.one;
                mat.mainTextureOffset = Vector2.zero;
                if (mat.HasProperty("_MainTex_ST"))
                {
                    mat.SetVector("_MainTex_ST", new Vector4(1f, 1f, 0f, 0f));
                }
            }

            if (mat.HasProperty("_MetalTex"))
            {
                mat.SetTexture("_MetalTex", null);
            }

            if (mat.HasProperty("_MetallicGlossMap"))
            {
                mat.SetTexture("_MetallicGlossMap", null);
            }

            mat.DisableKeyword("_METALLICGLOSSMAP");

            if (mat.HasProperty("_Metallic"))
            {
                mat.SetFloat("_Metallic", asset.Metallic);
            }

            if (mat.HasProperty("_Glossiness"))
            {
                mat.SetFloat("_Glossiness", asset.Glossiness);
            }

            if (mat.HasProperty("_Smoothness"))
            {
                mat.SetFloat("_Smoothness", asset.Glossiness);
            }

            if (mat.HasProperty("_Color"))
            {
                mat.SetColor("_Color", asset.AlbedoTint);
            }

            if (asset.NormalTex != null && mat.HasProperty("_BumpMap"))
            {
                mat.SetTexture("_BumpMap", asset.NormalTex);
                mat.EnableKeyword("_NORMALMAP");
            }

            if (mat.HasProperty("_BumpScale"))
            {
                mat.SetFloat("_BumpScale", asset.BumpScale);
            }

            if (mat.HasProperty("_RippleDistance"))
            {
                mat.SetFloat("_RippleDistance", 0f);
            }

            if (mat.HasProperty("_ValueNoise"))
            {
                mat.SetFloat("_ValueNoise", 0f);
            }

            if (asset.EnableEmission)
            {
                Texture2D emissionTex = asset.UseAlbedoAsEmission ? asset.AlbedoTex : asset.EmissionTex;
                if (emissionTex != null && mat.HasProperty("_EmissionMap"))
                {
                    mat.SetTexture("_EmissionMap", emissionTex);
                }

                if (mat.HasProperty("_EmissionColor"))
                {
                    mat.SetColor("_EmissionColor", asset.EmissionTint);
                }

                mat.EnableKeyword("_EMISSION");
            }
            else
            {
                if (mat.HasProperty("_EmissionMap"))
                {
                    mat.SetTexture("_EmissionMap", null);
                }

                if (mat.HasProperty("_EmissionColor"))
                {
                    mat.SetColor("_EmissionColor", Color.black);
                }

                mat.DisableKeyword("_EMISSION");
            }

            if (asset.Material != null)
            {
                UnityEngine.Object.Destroy(asset.Material);
            }

            asset.Material = mat;
            return asset.Material;
        }

        private static GameObject ResolveLiveMaterialPrefab(string primaryName, string secondaryName)
        {
            ZNetScene scene = ZNetScene.instance;
            if (scene == null)
            {
                return null;
            }

            if (!string.IsNullOrEmpty(primaryName))
            {
                GameObject primary = scene.GetPrefab(primaryName);
                if (primary != null)
                {
                    return primary;
                }
            }

            if (!string.IsNullOrEmpty(secondaryName))
            {
                GameObject secondary = scene.GetPrefab(secondaryName);
                if (secondary != null)
                {
                    return secondary;
                }
            }

            return null;
        }

        /// <summary>
        /// Parses an OBJ already authored in Unity Left-Handed coordinate space verbatim
        /// (NO X-negation, NO triangle winding reversal), welding identical (v, vt, vn) tuples.
        /// </summary>
        private static Mesh BuildMeshFromUnityLeftHandedObj(string objText, string meshName)
        {
            var rawPositions = new List<Vector3>(1536);
            var rawUvs = new List<Vector2>(512);
            var rawNormals = new List<Vector3>(1536);

            var weldedPositions = new List<Vector3>(2048);
            var weldedUvs = new List<Vector2>(2048);
            var weldedNormals = new List<Vector3>(2048);
            var triangles = new List<int>(6144);
            var vertexMap = new Dictionary<ObjVertexKey, int>(2048);
            var faceCornerIndices = new List<int>(8);

            bool anyNormalSupplied = false;
            char[] wsSplit = { ' ', '\t' };

            using (var reader = new StringReader(objText))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (line.Length < 2)
                    {
                        continue;
                    }

                    int start = 0;
                    while (start < line.Length && (line[start] == ' ' || line[start] == '\t'))
                    {
                        start++;
                    }

                    if (start >= line.Length || line[start] == '#')
                    {
                        continue;
                    }

                    string trimmed = start == 0 ? line : line.Substring(start);
                    if (trimmed.StartsWith("v ", StringComparison.Ordinal))
                    {
                        string[] parts = trimmed.Split(wsSplit, StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length >= 4 &&
                            TryParseFloat(parts[1], out float x) &&
                            TryParseFloat(parts[2], out float y) &&
                            TryParseFloat(parts[3], out float z))
                        {
                            // Verbatim Unity Left-Handed coordinates (do NOT negate X).
                            rawPositions.Add(new Vector3(x, y, z));
                        }
                    }
                    else if (trimmed.StartsWith("vt ", StringComparison.Ordinal))
                    {
                        string[] parts = trimmed.Split(wsSplit, StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length >= 3 &&
                            TryParseFloat(parts[1], out float u) &&
                            TryParseFloat(parts[2], out float v))
                        {
                            rawUvs.Add(new Vector2(u, v));
                        }
                    }
                    else if (trimmed.StartsWith("vn ", StringComparison.Ordinal))
                    {
                        string[] parts = trimmed.Split(wsSplit, StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length >= 4 &&
                            TryParseFloat(parts[1], out float nx) &&
                            TryParseFloat(parts[2], out float ny) &&
                            TryParseFloat(parts[3], out float nz))
                        {
                            // Verbatim Unity Left-Handed normal (do NOT negate X).
                            rawNormals.Add(new Vector3(nx, ny, nz));
                        }
                    }
                    else if (trimmed.StartsWith("f ", StringComparison.Ordinal))
                    {
                        string[] parts = trimmed.Split(wsSplit, StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length < 4)
                        {
                            continue;
                        }

                        faceCornerIndices.Clear();
                        for (int p = 1; p < parts.Length; p++)
                        {
                            if (!TryParseFaceCorner(
                                    parts[p],
                                    rawPositions.Count,
                                    rawUvs.Count,
                                    rawNormals.Count,
                                    out int vIdx,
                                    out int vtIdx,
                                    out int vnIdx))
                            {
                                continue;
                            }

                            var key = new ObjVertexKey(vIdx, vtIdx, vnIdx);
                            if (!vertexMap.TryGetValue(key, out int weldedIdx))
                            {
                                weldedIdx = weldedPositions.Count;
                                vertexMap.Add(key, weldedIdx);

                                weldedPositions.Add(rawPositions[vIdx]);
                                weldedUvs.Add(vtIdx >= 0 ? rawUvs[vtIdx] : Vector2.zero);
                                if (vnIdx >= 0)
                                {
                                    weldedNormals.Add(rawNormals[vnIdx]);
                                    anyNormalSupplied = true;
                                }
                                else
                                {
                                    weldedNormals.Add(Vector3.up);
                                }
                            }

                            faceCornerIndices.Add(weldedIdx);
                        }

                        // Preserve exact (i0, i1, i2) clockwise Unity LH winding order verbatim.
                        for (int k = 1; k + 1 < faceCornerIndices.Count; k++)
                        {
                            triangles.Add(faceCornerIndices[0]);
                            triangles.Add(faceCornerIndices[k]);
                            triangles.Add(faceCornerIndices[k + 1]);
                        }
                    }
                }
            }

            if (weldedPositions.Count == 0 || triangles.Count < 3)
            {
                Jotunn.Logger.LogWarning($"[FloodCustomModelBuilder] Parsed empty mesh from '{meshName}'.");
                return null;
            }

            var mesh = new Mesh
            {
                name = meshName,
                hideFlags = HideFlags.HideAndDontSave
            };

            if (weldedPositions.Count > 65535)
            {
                mesh.indexFormat = IndexFormat.UInt32;
            }

            mesh.SetVertices(weldedPositions);
            mesh.SetUVs(0, weldedUvs);
            if (anyNormalSupplied)
            {
                mesh.SetNormals(weldedNormals);
            }

            mesh.SetTriangles(triangles, 0);
            if (!anyNormalSupplied)
            {
                mesh.RecalculateNormals();
            }

            mesh.RecalculateBounds();
            mesh.RecalculateTangents();
            return mesh;
        }

        private static bool TryParseFaceCorner(
            string token,
            int posCount,
            int uvCount,
            int normCount,
            out int vIdx,
            out int vtIdx,
            out int vnIdx)
        {
            vIdx = -1;
            vtIdx = -1;
            vnIdx = -1;

            if (string.IsNullOrEmpty(token))
            {
                return false;
            }

            int slash1 = token.IndexOf('/');
            string sV;
            string sVt = string.Empty;
            string sVn = string.Empty;

            if (slash1 < 0)
            {
                sV = token;
            }
            else
            {
                sV = token.Substring(0, slash1);
                int slash2 = token.IndexOf('/', slash1 + 1);
                if (slash2 < 0)
                {
                    sVt = token.Substring(slash1 + 1);
                }
                else
                {
                    sVt = token.Substring(slash1 + 1, slash2 - slash1 - 1);
                    sVn = token.Substring(slash2 + 1);
                }
            }

            vIdx = ResolveObjIndex(sV, posCount);
            if (vIdx < 0)
            {
                return false;
            }

            if (sVt.Length > 0)
            {
                vtIdx = ResolveObjIndex(sVt, uvCount);
            }

            if (sVn.Length > 0)
            {
                vnIdx = ResolveObjIndex(sVn, normCount);
            }

            return true;
        }

        private static int ResolveObjIndex(string raw, int count)
        {
            if (count <= 0 || !int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx) || idx == 0)
            {
                return -1;
            }

            int zeroBased = idx > 0 ? (idx - 1) : (count + idx);
            return zeroBased >= 0 && zeroBased < count ? zeroBased : -1;
        }

        private static bool TryParseFloat(string raw, out float value)
        {
            return float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        private static Texture2D LoadEmbeddedTexture(
            string resourceName,
            bool linear,
            string texName,
            bool skipIfPureBlack = false)
        {
            byte[] pngBytes = ReadEmbeddedBytes(resourceName);
            if (pngBytes == null || pngBytes.Length == 0)
            {
                Jotunn.Logger.LogWarning($"[FloodCustomModelBuilder] Missing embedded texture resource '{resourceName}'.");
                return null;
            }

            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, true, linear)
            {
                name = texName,
                hideFlags = HideFlags.HideAndDontSave
            };

            if (!ImageConversion.LoadImage(tex, pngBytes, false))
            {
                UnityEngine.Object.Destroy(tex);
                Jotunn.Logger.LogWarning($"[FloodCustomModelBuilder] ImageConversion.LoadImage failed for '{resourceName}'.");
                return null;
            }

            if (skipIfPureBlack && IsTexturePureBlack(tex))
            {
                UnityEngine.Object.Destroy(tex);
                return null;
            }

            tex.filterMode = FilterMode.Trilinear;
            tex.anisoLevel = 4;
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.Apply(updateMipmaps: true, makeNoLongerReadable: true);
            return tex;
        }

        private static bool IsTexturePureBlack(Texture2D tex)
        {
            if (tex == null)
            {
                return true;
            }

            Color32[] pixels = tex.GetPixels32();
            if (pixels == null || pixels.Length == 0)
            {
                return true;
            }

            for (int i = 0; i < pixels.Length; i++)
            {
                Color32 c = pixels[i];
                if (c.r > 2 || c.g > 2 || c.b > 2)
                {
                    return false;
                }
            }

            return true;
        }

        private static string ReadEmbeddedText(string resourceName)
        {
            Assembly asm = typeof(FloodCustomModelBuilder).Assembly;
            using (Stream stream = OpenManifestStream(asm, resourceName))
            {
                if (stream == null)
                {
                    return string.Empty;
                }

                using (var reader = new StreamReader(stream))
                {
                    return reader.ReadToEnd();
                }
            }
        }

        private static byte[] ReadEmbeddedBytes(string resourceName)
        {
            Assembly asm = typeof(FloodCustomModelBuilder).Assembly;
            using (Stream stream = OpenManifestStream(asm, resourceName))
            {
                if (stream == null)
                {
                    return null;
                }

                using (var ms = new MemoryStream())
                {
                    stream.CopyTo(ms);
                    return ms.ToArray();
                }
            }
        }

        private static Stream OpenManifestStream(Assembly asm, string expectedName)
        {
            Stream direct = asm.GetManifestResourceStream(expectedName);
            if (direct != null)
            {
                return direct;
            }

            string[] names = asm.GetManifestResourceNames();
            for (int i = 0; i < names.Length; i++)
            {
                if (string.Equals(names[i], expectedName, StringComparison.OrdinalIgnoreCase))
                {
                    return asm.GetManifestResourceStream(names[i]);
                }
            }

            return null;
        }
    }

    /// <summary>
    /// Animates the upper <c>BallistaTurretCarriage</c> swivel on <c>ValheimFlood_DeckBallista</c>:
    /// smooth ±42°/s yaw tracking toward the nearest rival ship/raft/Armada monster,
    /// crisp 3-phase -0.24m carriage recoil slide (0.05s kickback, 0.08s hold, 0.42s return)
    /// with 6.5° upward muzzle pitch kick + 0.90x bow-limb tension-release X-snap, and
    /// unmistakable harpoon bolt tracer + muzzle release dust puff + bowstring twang SFX.
    /// </summary>
    public sealed class FloodDeckBallistaAnimator : MonoBehaviour
    {
        public const float YawTrackSpeedDegPerSec = 42.0f;
        public const float RecoilKickbackMeters = FloodShipwrightMath.BallistaRecoilKickbackMeters;
        public const float RecoilKickbackDurationSec = FloodShipwrightMath.BallistaRecoilKickbackSec;
        public const float RecoilHoldDurationSec = FloodShipwrightMath.BallistaRecoilHoldSec;
        public const float RecoilReturnDurationSec = FloodShipwrightMath.BallistaRecoilReturnSec;
        public const float RecoilDurationSec = FloodShipwrightMath.BallistaRecoilTotalDurationSec;
        public const float RecoilMuzzlePitchKickDeg = FloodShipwrightMath.BallistaRecoilMuzzlePitchKickDeg;
        public const float RecoilBowLimbSnapScaleX = FloodShipwrightMath.BallistaRecoilBowLimbScaleX;
        public const float FireCooldownSec = 3.2f;

        private Transform _carriage;
        private Vector3 _carriageRestLocalPos = new Vector3(0f, FloodCustomModelBuilder.BallistaSwivelPivotY, 0f);
        private Ship _parentShip;
        private float _currentLocalYawDeg;
        private bool _recoilActive;
        private float _recoilElapsed;
        private float _cooldownRemaining;
        private float _targetScanTimer;
        private bool _hasTarget;
        private Vector3 _trackedTargetWorldPos;

        public float CooldownRemaining => _cooldownRemaining;
        public bool IsReady => _cooldownRemaining <= 0.05f;
        public bool HasTrackedTarget => _hasTarget;
        public Vector3 TrackedTargetWorldPos => _trackedTargetWorldPos;

        public void Initialize(Transform carriage, Vector3 carriageRestLocalPos)
        {
            _carriage = carriage;
            _carriageRestLocalPos = carriageRestLocalPos;
            _parentShip = GetComponentInParent<Ship>();
        }

        public Vector3 GetMuzzleWorldPosition()
        {
            Transform pivot = _carriage != null ? _carriage : transform;
            return pivot.TransformPoint(new Vector3(0f, 0.24f, 0.85f));
        }

        public void TriggerFireRecoil(Vector3 targetWorldPos, float cooldownSec = FireCooldownSec)
        {
            _recoilActive = true;
            _recoilElapsed = 0f;
            _cooldownRemaining = Mathf.Max(0.25f, cooldownSec);
            _trackedTargetWorldPos = targetWorldPos;
            _hasTarget = true;
            _targetScanTimer = Mathf.Max(_targetScanTimer, RecoilDurationSec + 0.20f);

            Vector3 localDir = transform.InverseTransformPoint(targetWorldPos);
            localDir.y = 0f;
            if (localDir.sqrMagnitude > 0.01f)
            {
                _currentLocalYawDeg = Mathf.Atan2(localDir.x, localDir.z) * Mathf.Rad2Deg;
                if (_carriage != null)
                {
                    _carriage.localPosition = _carriageRestLocalPos;
                    _carriage.localRotation = Quaternion.Euler(0f, _currentLocalYawDeg, 0f);
                    _carriage.localScale = Vector3.one;
                }
            }

            if (!GUIManager.IsHeadless())
            {
                FloodSpatialAudioVfx.PlayBallistaBoltLaunch(GetMuzzleWorldPosition(), targetWorldPos, this);
            }
        }

        public bool TryManualFire(Player user)
        {
            if (user == null || !IsReady)
            {
                return false;
            }

            Vector3 muzzle = GetMuzzleWorldPosition();
            Vector3 targetPos;
            if (_hasTarget && (_trackedTargetWorldPos - muzzle).sqrMagnitude <= 90f * 90f)
            {
                targetPos = _trackedTargetWorldPos;
            }
            else
            {
                Vector3 lookDir = user.GetLookDir();
                if (lookDir.sqrMagnitude < 0.001f)
                {
                    lookDir = transform.forward;
                }

                targetPos = muzzle + (lookDir.normalized * 48f);
            }

            TriggerFireRecoil(targetPos, FireCooldownSec);
            FloodCustomModelBuilder.OnManualBallistaFireRequested?.Invoke(
                _parentShip != null ? _parentShip : GetComponentInParent<Ship>(),
                muzzle,
                targetPos);
            return true;
        }

        private void Update()
        {
            if (GUIManager.IsHeadless())
            {
                return;
            }

            float dt = Time.deltaTime;
            if (dt <= 0f)
            {
                return;
            }

            if (_cooldownRemaining > 0f)
            {
                _cooldownRemaining = Mathf.Max(0f, _cooldownRemaining - dt);
            }

            if (_parentShip == null)
            {
                _parentShip = GetComponentInParent<Ship>();
            }

            _targetScanTimer -= dt;
            if (_targetScanTimer <= 0f)
            {
                _targetScanTimer = 0.25f;
                _hasTarget = DrakkarShipEngine.TryFindNearestBallistaTargetClient(
                    _parentShip,
                    transform.position,
                    78f,
                    out _trackedTargetWorldPos);
            }

            if (_carriage == null)
            {
                return;
            }

            float desiredYawDeg = 0f;
            if (_hasTarget)
            {
                Vector3 localTarget = transform.InverseTransformPoint(_trackedTargetWorldPos);
                localTarget.y = 0f;
                if (localTarget.sqrMagnitude > 0.04f)
                {
                    desiredYawDeg = Mathf.Atan2(localTarget.x, localTarget.z) * Mathf.Rad2Deg;
                }
            }
            else
            {
                // Subtle alert idle sweep along foredeck arc when no hostile target is in range.
                desiredYawDeg = Mathf.Sin(Time.time * 0.45f) * 14.0f;
            }

            _currentLocalYawDeg = Mathf.MoveTowardsAngle(_currentLocalYawDeg, desiredYawDeg, YawTrackSpeedDegPerSec * dt);
            Quaternion yawRot = Quaternion.Euler(0f, _currentLocalYawDeg, 0f);

            if (_recoilActive)
            {
                _recoilElapsed += dt;
                if (_recoilElapsed >= RecoilDurationSec)
                {
                    _recoilActive = false;
                    _recoilElapsed = 0f;
                    _carriage.localPosition = _carriageRestLocalPos;
                    _carriage.localRotation = yawRot;
                    _carriage.localScale = Vector3.one;
                }
                else
                {
                    FloodShipwrightMath.ComputeBallistaRecoilProfile(
                        _recoilElapsed,
                        out float kickMeters,
                        out float pitchKickDeg,
                        out float bowLimbScaleX);

                    Vector3 recoilOffset = yawRot * new Vector3(0f, 0f, -kickMeters);
                    _carriage.localPosition = _carriageRestLocalPos + recoilOffset;
                    _carriage.localRotation = yawRot * Quaternion.Euler(-pitchKickDeg, 0f, 0f);
                    _carriage.localScale = new Vector3(bowLimbScaleX, 1.0f, 1.0f);
                }
            }
            else
            {
                _carriage.localPosition = _carriageRestLocalPos;
                _carriage.localRotation = yawRot;
                _carriage.localScale = Vector3.one;
            }
        }
    }

    /// <summary>
    /// Valheim 1.0 3-method Hoverable + Interactable station for <c>ValheimFlood_DeckBallista</c>
    /// with 3.8m MaterialPropertyBlock proximity highlight and manual broadside bolt firing.
    /// </summary>
    public sealed class FloodBallistaHoverable : MonoBehaviour, Hoverable, Interactable
    {
        private static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");

        private FloodDeckBallistaAnimator _animator;
        private MeshRenderer _baseRenderer;
        private MeshRenderer _carriageRenderer;
        private MaterialPropertyBlock _mpb;
        private bool _highlighted;

        public void Initialize(
            FloodDeckBallistaAnimator animator,
            MeshRenderer baseRenderer,
            MeshRenderer carriageRenderer)
        {
            _animator = animator;
            _baseRenderer = baseRenderer;
            _carriageRenderer = carriageRenderer;
            _mpb = new MaterialPropertyBlock();
        }

        public string GetHoverText()
        {
            if (_animator != null && !_animator.IsReady)
            {
                return $"Viking Deck Ballista — Reloading {_animator.CooldownRemaining:F1}s";
            }

            const string raw = "Viking Deck Ballista — Tracking Hulls — READY\n[<color=yellow><b>$KEY_Use</b></color>] Fire Manual Broadside Bolt";
            return Localization.instance != null ? Localization.instance.Localize(raw) : raw.Replace("$KEY_Use", "E");
        }

        public string GetHoverName()
        {
            return "Viking Deck Ballista";
        }

        public float GetHoverOffset() => 0.55f;

        public bool Interact(Humanoid user, bool hold, bool alt)
        {
            if (hold || !(user is Player player) || _animator == null)
            {
                return false;
            }

            return _animator.TryManualFire(player);
        }

        public bool UseItem(Humanoid user, ItemDrop.ItemData item)
        {
            return false;
        }

        private void Update()
        {
            if (GUIManager.IsHeadless() || _mpb == null)
            {
                return;
            }

            Player local = Player.m_localPlayer;
            bool inRange = local != null &&
                           !local.IsDead() &&
                           (local.transform.position - transform.position).sqrMagnitude <=
                           FloodCustomModelBuilder.ProximityHighlightDistanceMeters * FloodCustomModelBuilder.ProximityHighlightDistanceMeters;

            if (!inRange && !_highlighted)
            {
                return;
            }

            _highlighted = inRange;
            Color glow = inRange
                ? new Color(0.22f, 0.16f, 0.06f, 1.0f) * (0.85f + 0.15f * Mathf.Sin(Time.time * 3.8f))
                : Color.black;

            ApplyHighlightToRenderer(_baseRenderer, glow, inRange);
            ApplyHighlightToRenderer(_carriageRenderer, glow, inRange);
        }

        private void ApplyHighlightToRenderer(MeshRenderer mr, Color emission, bool active)
        {
            if (mr == null)
            {
                return;
            }

            mr.GetPropertyBlock(_mpb);
            if (active)
            {
                _mpb.SetColor(EmissionColorId, emission);
            }
            else
            {
                _mpb.Clear();
            }

            mr.SetPropertyBlock(_mpb);
        }
    }

    /// <summary>
    /// Drives living wind-aligned yardarm trim (±18°–22°), pronounced active sailing Z-billow
    /// (1.0f -> 1.18f under <see cref="Ship.Speed.Full"/>), gentle idle breeze breathing when stopped,
    /// and full tall <c>1.0f</c> unfurled height when stopped or sailing on <c>ValheimFlood_VikingSquareSail</c>.
    /// ONLY reefs down when <c>MastStagesRemaining == 0</c>.
    /// </summary>
    public sealed class FloodSailWindAnimator : MonoBehaviour
    {
        private Ship _ship;
        private float _currentYardYawDeg;
        private float _currentScaleY = FloodShipwrightMath.SailUnfurledScaleY;
        private float _currentBillowZ = 1.0f;

        private void LateUpdate()
        {
            if (GUIManager.IsHeadless())
            {
                return;
            }

            if (_ship == null)
            {
                _ship = GetComponentInParent<Ship>();
            }

            float dt = Mathf.Min(Time.deltaTime, 0.1f);
            bool isStopped = false;
            bool isFullSpeed = false;
            int mastStages = 3;
            float windSignedDeg = Mathf.Sin(Time.time * 0.7f) * 14.0f;
            float rudderValue = 0f;

            if (_ship != null)
            {
                isStopped = _ship.m_speed == Ship.Speed.Stop;
                isFullSpeed = _ship.m_speed == Ship.Speed.Full;
                rudderValue = _ship.m_rudderValue;
                if (DrakkarShipEngine.TryGetTeamMastStagesForShip(_ship, out int trackedStages))
                {
                    mastStages = trackedStages;
                }

                if (EnvMan.instance != null)
                {
                    Vector3 windDir = EnvMan.instance.GetWindDir();
                    windDir.y = 0f;
                    if (windDir.sqrMagnitude > 0.001f)
                    {
                        Vector3 localWind = _ship.transform.InverseTransformDirection(windDir.normalized);
                        windSignedDeg = Mathf.Atan2(localWind.x, Mathf.Abs(localWind.z) + 0.35f) * Mathf.Rad2Deg;
                    }
                }
            }

            bool isDemasted = mastStages <= 0;
            float targetY = FloodShipwrightMath.ComputeSailTargetScaleY(isStopped, mastStages);
            float billowAmp = FloodShipwrightMath.ComputeSailBillowAmplitude(isStopped, mastStages);
            float desiredYardYaw = FloodShipwrightMath.ComputeSailYardarmTrimDeg(
                isStopped,
                isFullSpeed,
                mastStages,
                windSignedDeg,
                rudderValue);

            float targetBillowZ;
            if (isDemasted || isStopped)
            {
                targetBillowZ = 1.0f + (billowAmp * (0.5f + (0.5f * Mathf.Sin(Time.time * 2.25f))));
            }
            else
            {
                float speedScale = isFullSpeed ? 1.0f : 0.62f;
                float gust = 0.94f + (0.06f * Mathf.Sin(Time.time * 3.2f));
                targetBillowZ = 1.0f + (billowAmp * speedScale * gust);
            }

            _currentScaleY = Mathf.Lerp(_currentScaleY, targetY, Mathf.Clamp01(dt * 4.5f));
            _currentYardYawDeg = Mathf.Lerp(_currentYardYawDeg, desiredYardYaw, Mathf.Clamp01(dt * 6.5f));
            _currentBillowZ = Mathf.Lerp(_currentBillowZ, targetBillowZ, Mathf.Clamp01(dt * 7.5f));

            transform.localRotation = Quaternion.Euler(0f, _currentYardYawDeg, 0f);
            transform.localScale = new Vector3(1.0f, _currentScaleY, _currentBillowZ);
        }
    }

    /// <summary>
    /// Visible dark-oak stern steering oar on <c>ValheimFlood_VikingBargeHull</c>:
    /// sweeps ±28° from <see cref="Ship.m_rudderValue"/>, implements all 3 Valheim 1.0 Hoverable methods +
    /// Interactable forwarding to <see cref="Ship.m_shipControlls"/>, and glows softly within 3.8m.
    /// </summary>
    public sealed class FloodBargeRudderBehaviour : MonoBehaviour, Hoverable, Interactable
    {
        private static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");

        private Ship _ship;
        private MeshRenderer _renderer;
        private MaterialPropertyBlock _mpb;
        private float _currentSweepDeg;
        private bool _highlighted;

        public void Initialize(MeshRenderer mr)
        {
            _renderer = mr;
            _mpb = new MaterialPropertyBlock();
            _ship = GetComponentInParent<Ship>();
        }

        public string GetHoverText()
        {
            const string raw = "Barge Steering Oar\n[<color=yellow><b>$KEY_Use</b></color>] Take Rudder Helm";
            return Localization.instance != null ? Localization.instance.Localize(raw) : raw.Replace("$KEY_Use", "E");
        }

        public string GetHoverName()
        {
            return "Barge Steering Oar";
        }

        public float GetHoverOffset() => 0.35f;

        public bool Interact(Humanoid user, bool hold, bool alt)
        {
            if (hold || user == null)
            {
                return false;
            }

            if (_ship == null)
            {
                _ship = GetComponentInParent<Ship>();
            }

            if (_ship != null && _ship.m_shipControlls != null)
            {
                return _ship.m_shipControlls.Interact(user, hold, alt);
            }

            return false;
        }

        public bool UseItem(Humanoid user, ItemDrop.ItemData item)
        {
            return false;
        }

        private void LateUpdate()
        {
            if (GUIManager.IsHeadless())
            {
                return;
            }

            if (_ship == null)
            {
                _ship = GetComponentInParent<Ship>();
            }

            float targetSweep = _ship != null ? Mathf.Clamp(_ship.m_rudderValue, -1f, 1f) * 28.0f : 0f;
            _currentSweepDeg = Mathf.Lerp(_currentSweepDeg, targetSweep, Mathf.Clamp01(Time.deltaTime * 8.0f));
            transform.localRotation = Quaternion.Euler(0f, _currentSweepDeg, 0f);

            if (_renderer != null && _mpb != null)
            {
                Player local = Player.m_localPlayer;
                bool inRange = local != null &&
                               !local.IsDead() &&
                               (local.transform.position - transform.position).sqrMagnitude <=
                               FloodCustomModelBuilder.ProximityHighlightDistanceMeters * FloodCustomModelBuilder.ProximityHighlightDistanceMeters;
                if (inRange || _highlighted)
                {
                    _highlighted = inRange;
                    _renderer.GetPropertyBlock(_mpb);
                    if (inRange)
                    {
                        _mpb.SetColor(EmissionColorId, new Color(0.24f, 0.17f, 0.06f, 1.0f));
                    }
                    else
                    {
                        _mpb.Clear();
                    }

                    _renderer.SetPropertyBlock(_mpb);
                }
            }
        }
    }

    /// <summary>
    /// Valheim 1.0 3-method Hoverable + gentle crystal emission pulse &amp; 3.8m proximity highlight
    /// on <c>ValheimFlood_RunicWardPylon</c>.
    /// </summary>
    public sealed class FloodRunicWardHoverable : MonoBehaviour, Hoverable
    {
        private static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");

        private MeshRenderer _renderer;
        private Light _crystalLight;
        private Color _baseEmission = new Color(0.26f, 0.86f, 1.0f, 1.0f) * 2.1f;
        private float _baseLightIntensity = 1.25f;
        private MaterialPropertyBlock _mpb;

        public void Initialize(MeshRenderer mr, Light crystalLight, Color baseEmission, float baseLightIntensity)
        {
            _renderer = mr;
            _crystalLight = crystalLight;
            _baseEmission = baseEmission;
            _baseLightIntensity = baseLightIntensity > 0.1f ? baseLightIntensity : 1.25f;
            _mpb = new MaterialPropertyBlock();
        }

        public string GetHoverText()
        {
            return "Dvergr Runic Ward\nDeflects Incoming Enemy Bolts & Catapult Shots";
        }

        public string GetHoverName()
        {
            return "Dvergr Runic Ward";
        }

        public float GetHoverOffset() => 0.65f;

        private void Update()
        {
            if (GUIManager.IsHeadless() || _renderer == null || _mpb == null)
            {
                return;
            }

            float pulse = 0.86f + (0.18f * Mathf.Sin(Time.time * 2.4f));
            Player local = Player.m_localPlayer;
            bool inRange = local != null &&
                           !local.IsDead() &&
                           (local.transform.position - transform.position).sqrMagnitude <=
                           FloodCustomModelBuilder.ProximityHighlightDistanceMeters * FloodCustomModelBuilder.ProximityHighlightDistanceMeters;
            if (inRange)
            {
                pulse += 0.24f;
            }

            _renderer.GetPropertyBlock(_mpb);
            _mpb.SetColor(EmissionColorId, _baseEmission * pulse);
            _renderer.SetPropertyBlock(_mpb);

            if (_crystalLight != null)
            {
                _crystalLight.intensity = _baseLightIntensity * pulse;
            }
        }
    }
}
