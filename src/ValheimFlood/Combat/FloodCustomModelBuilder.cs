#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using Jotunn.Managers;
using UnityEngine;
using UnityEngine.Rendering;

namespace ValheimFlood.Combat
{
    /// <summary>
    /// Zero-ZDO custom 3D figurehead builder for ValheimFlood.
    /// Loads the embedded Unity Left-Handed <c>flood_dragon_prow</c> OBJ mesh and PBR textures
    /// (albedo, DXT5nm normal, amber-gold rune emission) onto a cloned Valheim <c>Custom/Piece</c>
    /// material, strictly gated behind <see cref="GUIManager.IsHeadless"/> and tagged with
    /// <see cref="HideFlags.HideAndDontSave"/> so zero world ZDOs or save artifacts are ever created.
    /// Uses zero <c>Queue&lt;T&gt;</c> and zero <c>GameObject.CreatePrimitive</c>.
    /// </summary>
    public static class FloodCustomModelBuilder
    {
        public const string DragonProwObjectName = "ValheimFlood_DragonProwFigurehead";
        public const string DragonProwObjResource = "ValheimFlood.Assets.CustomModels.flood_dragon_prow.obj";
        public const string DragonProwAlbedoResource = "ValheimFlood.Assets.CustomModels.flood_dragon_prow_albedo.png";
        public const string DragonProwNormalResource = "ValheimFlood.Assets.CustomModels.flood_dragon_prow_normal.png";
        public const string DragonProwEmissionResource = "ValheimFlood.Assets.CustomModels.flood_dragon_prow_emission.png";

        public static readonly Vector3 CustomRaftBowLocalOffset = new Vector3(0f, 0.45f, 2.35f);
        private static readonly Color DragonProwEmissionTint = new Color(1.0f, 0.72f, 0.20f, 1.0f) * 1.75f;

        private static Mesh _dragonProwMesh;
        private static Texture2D _albedoTex;
        private static Texture2D _normalTex;
        private static Texture2D _emissionTex;
        private static Material _dragonProwMaterial;
        private static bool _materialBuiltFromValheimPrefab;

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

        /// <summary>
        /// Ensures a zero-ZDO <c>flood_dragon_prow</c> figurehead is mounted cleanly at the bow
        /// of a custom sailing Raft chassis, parented directly to the Ship transform so it bobs
        /// and turns naturally with the vessel.
        /// </summary>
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

        /// <summary>
        /// Creates a standalone zero-ZDO <c>flood_dragon_prow</c> visual ornament at the given world
        /// pose (e.g., atop a CoastalOcean Shipwright harbor pier head mooring piling).
        /// </summary>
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

        /// <summary>
        /// Instantiates a zero-ZDO, collider-free <c>flood_dragon_prow</c> GameObject sharing the
        /// cached Unity LH mesh and cloned <c>Custom/Piece</c> material.
        /// </summary>
        public static GameObject CreateDragonProwInstance(string objectName = DragonProwObjectName)
        {
            if (GUIManager.IsHeadless())
            {
                return null;
            }

            Mesh mesh = GetOrBuildDragonProwMesh();
            Material mat = GetOrBuildDragonProwMaterial();
            if (mesh == null || mat == null)
            {
                return null;
            }

            var go = new GameObject(string.IsNullOrWhiteSpace(objectName) ? DragonProwObjectName : objectName)
            {
                hideFlags = HideFlags.HideAndDontSave
            };

            MeshFilter mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = mesh;

            MeshRenderer mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = ShadowCastingMode.On;
            mr.receiveShadows = true;

            return go;
        }

        public static void Dispose()
        {
            if (_dragonProwMaterial != null)
            {
                UnityEngine.Object.Destroy(_dragonProwMaterial);
                _dragonProwMaterial = null;
            }

            _materialBuiltFromValheimPrefab = false;

            if (_albedoTex != null)
            {
                UnityEngine.Object.Destroy(_albedoTex);
                _albedoTex = null;
            }

            if (_normalTex != null)
            {
                UnityEngine.Object.Destroy(_normalTex);
                _normalTex = null;
            }

            if (_emissionTex != null)
            {
                UnityEngine.Object.Destroy(_emissionTex);
                _emissionTex = null;
            }

            if (_dragonProwMesh != null)
            {
                UnityEngine.Object.Destroy(_dragonProwMesh);
                _dragonProwMesh = null;
            }
        }

        private static Mesh GetOrBuildDragonProwMesh()
        {
            if (GUIManager.IsHeadless())
            {
                return null;
            }

            if (_dragonProwMesh != null)
            {
                return _dragonProwMesh;
            }

            string objText = ReadEmbeddedText(DragonProwObjResource);
            if (string.IsNullOrWhiteSpace(objText))
            {
                Jotunn.Logger.LogWarning($"[FloodCustomModelBuilder] Missing embedded OBJ resource '{DragonProwObjResource}'.");
                return null;
            }

            _dragonProwMesh = BuildMeshFromUnityLeftHandedObj(objText, "ValheimFlood_DragonProwMesh");
            return _dragonProwMesh;
        }

        private static Material GetOrBuildDragonProwMaterial()
        {
            if (GUIManager.IsHeadless())
            {
                return null;
            }

            bool hasLivePolePrefab = ZNetScene.instance != null &&
                                     ZNetScene.instance.GetPrefab("wood_pole_log_4") != null;

            if (_dragonProwMaterial != null && (_materialBuiltFromValheimPrefab || !hasLivePolePrefab))
            {
                return _dragonProwMaterial;
            }

            if (_albedoTex == null)
            {
                _albedoTex = LoadEmbeddedTexture(DragonProwAlbedoResource, linear: false, "ValheimFlood_DragonProwAlbedo");
            }

            if (_normalTex == null)
            {
                _normalTex = LoadEmbeddedTexture(DragonProwNormalResource, linear: true, "ValheimFlood_DragonProwNormal");
            }

            if (_emissionTex == null)
            {
                _emissionTex = LoadEmbeddedTexture(DragonProwEmissionResource, linear: false, "ValheimFlood_DragonProwEmission");
            }

            Material sourceMat = null;
            GameObject polePrefab = ZNetScene.instance != null
                ? ZNetScene.instance.GetPrefab("wood_pole_log_4")
                : null;
            if (polePrefab != null)
            {
                Renderer rend = polePrefab.GetComponentInChildren<Renderer>(true);
                if (rend != null && rend.sharedMaterial != null)
                {
                    sourceMat = rend.sharedMaterial;
                }
            }

            Material mat;
            if (sourceMat != null)
            {
                mat = new Material(sourceMat);
                _materialBuiltFromValheimPrefab = true;
            }
            else
            {
                Shader shader = Shader.Find("Custom/Piece") ?? Shader.Find("Standard");
                if (shader == null)
                {
                    Jotunn.Logger.LogWarning("[FloodCustomModelBuilder] Unable to resolve Custom/Piece or Standard shader.");
                    return null;
                }

                mat = new Material(shader);
                _materialBuiltFromValheimPrefab = false;
            }

            mat.name = "ValheimFlood_DragonProwMat";
            mat.hideFlags = HideFlags.HideAndDontSave;

            if (_albedoTex != null && mat.HasProperty("_MainTex"))
            {
                mat.SetTexture("_MainTex", _albedoTex);
            }

            if (mat.HasProperty("_Color"))
            {
                mat.SetColor("_Color", Color.white);
            }

            if (_normalTex != null && mat.HasProperty("_BumpMap"))
            {
                mat.SetTexture("_BumpMap", _normalTex);
                mat.EnableKeyword("_NORMALMAP");
            }

            if (mat.HasProperty("_BumpScale"))
            {
                mat.SetFloat("_BumpScale", 1.35f);
            }

            if (mat.HasProperty("_RippleDistance"))
            {
                mat.SetFloat("_RippleDistance", 0f);
            }

            if (mat.HasProperty("_ValueNoise"))
            {
                mat.SetFloat("_ValueNoise", 0f);
            }

            if (_emissionTex != null && mat.HasProperty("_EmissionMap"))
            {
                mat.SetTexture("_EmissionMap", _emissionTex);
            }

            if (mat.HasProperty("_EmissionColor"))
            {
                mat.SetColor("_EmissionColor", DragonProwEmissionTint);
            }

            mat.EnableKeyword("_EMISSION");

            if (_dragonProwMaterial != null)
            {
                UnityEngine.Object.Destroy(_dragonProwMaterial);
            }

            _dragonProwMaterial = mat;
            return _dragonProwMaterial;
        }

        /// <summary>
        /// Parses an OBJ already authored in Unity Left-Handed coordinate space verbatim
        /// (NO X-negation, NO triangle winding reversal), welding identical (v, vt, vn) tuples.
        /// </summary>
        private static Mesh BuildMeshFromUnityLeftHandedObj(string objText, string meshName)
        {
            var rawPositions = new List<Vector3>(1024);
            var rawUvs = new List<Vector2>(256);
            var rawNormals = new List<Vector3>(1024);

            var weldedPositions = new List<Vector3>(1536);
            var weldedUvs = new List<Vector2>(1536);
            var weldedNormals = new List<Vector3>(1536);
            var triangles = new List<int>(4096);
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
