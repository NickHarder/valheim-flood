#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using Jotunn.Managers;
using UnityEngine;
using UnityEngine.Rendering;
using ValheimFlood.Core;

namespace ValheimFlood.Combat
{
    /// <summary>
    /// Zero-ZDO custom 3D model builder for ValheimFlood (all 5 embedded Unity Left-Handed OBJ models):
    /// <list type="bullet">
    /// <item><c>flood_dragon_prow</c> — harbor pier mooring post figurehead (amber rune eyes)</item>
    /// <item><c>flood_viking_barge_hull</c> — custom sailing Raft Viking dragon-prow barge superstructure (amber rune eyes)</item>
    /// <item><c>flood_viking_square_sail</c> — billowing red-and-white striped wool square sail (no emission)</item>
    /// <item><c>flood_deck_ballista</c> — Shipwright foredeck oak-and-iron Viking deck ballista</item>
    /// <item><c>flood_runic_ward_pylon</c> — Shipwright mid-deck glowing azure runic ward pylon + point light</item>
    /// </list>
    /// Strictly headless-gated via <see cref="GUIManager.IsHeadless"/>, tagged with
    /// <see cref="HideFlags.HideAndDontSave"/>, zero colliders on ship visuals, zero <c>Queue&lt;T&gt;</c>,
    /// and zero <c>GameObject.CreatePrimitive</c>.
    /// </summary>
    public static class FloodCustomModelBuilder
    {
        public const string DragonProwObjectName = "ValheimFlood_DragonProwFigurehead";
        public const string VikingBargeHullObjectName = "ValheimFlood_VikingBargeHull";
        public const string VikingSquareSailObjectName = "ValheimFlood_VikingSquareSail";
        public const string DeckBallistaObjectName = "ValheimFlood_DeckBallista";
        public const string RunicWardPylonObjectName = "ValheimFlood_RunicWardPylon";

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

        public static readonly Vector3 CustomRaftBowLocalOffset = new Vector3(0f, 0.45f, 2.35f);
        public static readonly Vector3 BargeHullLocalOffset = new Vector3(0f, 0.08f, 0f);
        public static readonly Vector3 SquareSailLocalOffset = new Vector3(0f, 0.10f, 0.15f);

        private static readonly Color AmberRuneEmissionTint = new Color(1.0f, 0.72f, 0.20f, 1.0f) * 1.75f;
        private static readonly Color AzureRuneEmissionTint = new Color(0.26f, 0.86f, 1.0f, 1.0f) * 2.1f;
        private static readonly Color DefaultWardLightColor = new Color(0.26f, 0.86f, 1.0f, 1.0f);
        private static readonly Color ShipWardLightColor = new Color(0.24f, 0.84f, 1.0f, 1.0f);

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
                Color emissionTint)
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
            enableEmission: false,
            emissionTint: Color.black);

        private static readonly CustomModelAsset DeckBallistaAsset = new CustomModelAsset(
            "DeckBallista",
            DeckBallistaObjResource,
            DeckBallistaAlbedoResource,
            DeckBallistaNormalResource,
            DeckBallistaEmissionResource,
            "wood_pole_log_4",
            "stone_wall_2x1",
            bumpScale: 1.25f,
            enableEmission: false,
            emissionTint: Color.black);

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

        private static readonly CustomModelAsset[] AllAssets =
        {
            DragonProwAsset,
            VikingBargeHullAsset,
            VikingSquareSailAsset,
            DeckBallistaAsset,
            RunicWardPylonAsset
        };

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
            return CreateAssetInstance(
                VikingBargeHullAsset,
                parent,
                localPos ?? Vector3.zero,
                localRot ?? Quaternion.identity,
                string.IsNullOrWhiteSpace(objectName) ? VikingBargeHullObjectName : objectName);
        }

        public static GameObject EnsureVikingBargeHullMountedOnShip(Ship ship)
        {
            if (GUIManager.IsHeadless() || ship == null)
            {
                return null;
            }

            // Replace any legacy standalone dragon prow so it never duplicates on top of the barge hull.
            Transform legacyProw = ship.transform.Find(DragonProwObjectName);
            if (legacyProw != null)
            {
                UnityEngine.Object.Destroy(legacyProw.gameObject);
            }

            Transform existing = ship.transform.Find(VikingBargeHullObjectName);
            if (existing != null)
            {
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
            return CreateAssetInstance(
                VikingSquareSailAsset,
                parent,
                localPos ?? Vector3.zero,
                localRot ?? Quaternion.identity,
                string.IsNullOrWhiteSpace(objectName) ? VikingSquareSailObjectName : objectName);
        }

        public static GameObject EnsureVikingSquareSailMountedOnShip(Ship ship)
        {
            if (GUIManager.IsHeadless() || ship == null)
            {
                return null;
            }

            Transform existing = ship.transform.Find(VikingSquareSailObjectName);
            if (existing != null)
            {
                return existing.gameObject;
            }

            HideOverlappingVanillaRaftSailRenderers(ship);

            return CreateVikingSquareSailInstance(
                ship.transform,
                SquareSailLocalOffset,
                Quaternion.identity,
                VikingSquareSailObjectName);
        }

        private static void HideOverlappingVanillaRaftSailRenderers(Ship ship)
        {
            if (ship == null)
            {
                return;
            }

            Renderer[] renderers = ship.GetComponentsInChildren<Renderer>(true);
            if (renderers == null)
            {
                return;
            }

            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer r = renderers[i];
                if (r == null || r.gameObject == null)
                {
                    continue;
                }

                if (string.Equals(r.gameObject.name, VikingSquareSailObjectName, StringComparison.Ordinal))
                {
                    continue;
                }

                string lowerName = r.gameObject.name.ToLowerInvariant();
                string parentLower = r.transform.parent != null
                    ? r.transform.parent.name.ToLowerInvariant()
                    : string.Empty;

                if (lowerName.Contains("sail") ||
                    parentLower.Contains("sail_full") ||
                    parentLower.Contains("sail_half") ||
                    parentLower.Contains("sail_off") ||
                    string.Equals(parentLower, "sail", StringComparison.Ordinal))
                {
                    r.enabled = false;
                }
            }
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
            return CreateAssetInstance(
                DeckBallistaAsset,
                parent,
                localPos ?? Vector3.zero,
                localRot ?? Quaternion.identity,
                string.IsNullOrWhiteSpace(objectName) ? DeckBallistaObjectName : objectName);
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
                    return new Vector3(0f, 1.05f, 3.2f);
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
            if (existing != null)
            {
                existing.localPosition = localPos;
                existing.localRotation = Quaternion.identity;
                existing.localScale = Vector3.one;
                return existing.gameObject;
            }

            return CreateDeckBallistaInstance(
                ship.transform,
                localPos,
                Quaternion.identity,
                DeckBallistaObjectName);
        }

        // -----------------------------------------------------------------
        // 5. Shipwright Runic Ward Pylon (Glowing Azure Crystal + Point Light)
        // -----------------------------------------------------------------

        public static GameObject CreateRunicWardPylonInstance(
            Transform parent = null,
            Vector3? localPos = null,
            Quaternion? localRot = null,
            string objectName = RunicWardPylonObjectName,
            float lightRange = 7f,
            float lightIntensity = 1.8f,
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
            lightHolder.transform.localPosition = new Vector3(0f, 1.15f, 0f);

            Light point = lightHolder.AddComponent<Light>();
            point.type = LightType.Point;
            point.color = lightColor ?? DefaultWardLightColor;
            point.range = lightRange;
            point.intensity = lightIntensity;

            return go;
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
                lightRange: 9f,
                lightIntensity: 2.2f,
                lightColor: ShipWardLightColor);
        }

        // -----------------------------------------------------------------
        // Cleanup
        // -----------------------------------------------------------------

        public static void Dispose()
        {
            for (int i = 0; i < AllAssets.Length; i++)
            {
                AllAssets[i].Dispose();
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

            if (asset.EnableEmission && asset.EmissionTex == null && !string.IsNullOrEmpty(asset.EmissionResource))
            {
                asset.EmissionTex = LoadEmbeddedTexture(asset.EmissionResource, linear: false, $"ValheimFlood_{asset.AssetKey}Emission");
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
            }

            if (mat.HasProperty("_MetalTex"))
            {
                mat.SetTexture("_MetalTex", null);
            }

            if (mat.HasProperty("_MetallicGlossMap"))
            {
                mat.SetTexture("_MetallicGlossMap", null);
            }

            if (mat.HasProperty("_Metallic"))
            {
                mat.SetFloat("_Metallic", 0.05f);
            }

            if (mat.HasProperty("_Glossiness"))
            {
                mat.SetFloat("_Glossiness", 0.18f);
            }

            if (mat.HasProperty("_Color"))
            {
                mat.SetColor("_Color", Color.white);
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
                if (asset.EmissionTex != null && mat.HasProperty("_EmissionMap"))
                {
                    mat.SetTexture("_EmissionMap", asset.EmissionTex);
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

        private static Texture2D LoadEmbeddedTexture(string resourceName, bool linear, string texName)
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

            tex.filterMode = FilterMode.Point;
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.Apply(updateMipmaps: true, makeNoLongerReadable: true);
            return tex;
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
}
