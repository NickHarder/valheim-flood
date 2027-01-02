using System;
using System.Collections.Generic;
using HarmonyLib;
using Jotunn.Managers;
using UnityEngine;
using UnityEngine.UI;

namespace ValheimFlood.UI
{
    /// <summary>
    /// Pure value-type tactical radar marker passed into <see cref="FloodTacticalRadar.UpdateRadar"/>.
    /// Kind legend: 0=Local, 1=Team1Red, 2=Team2Blue, 3=Team3Gold, 4=Team4Green,
    /// 5=Leviathan, 6=Flotsam, 7=MaelstromEye, 8=Bot.
    /// </summary>
    public struct RadarBlip
    {
        public const byte KindLocal = 0;
        public const byte KindTeam1Red = 1;
        public const byte KindTeam2Blue = 2;
        public const byte KindTeam3Gold = 3;
        public const byte KindTeam4Green = 4;
        public const byte KindLeviathan = 5;
        public const byte KindFlotsam = 6;
        public const byte KindMaelstromEye = 7;
        public const byte KindBot = 8;

        public float WorldX;
        public float WorldZ;
        public byte Kind;

        public RadarBlip(float worldX, float worldZ, byte kind)
        {
            WorldX = worldX;
            WorldZ = worldZ;
            Kind = kind;
        }
    }

    /// <summary>
    /// Zero-allocation 4 Hz 128x128 tactical minimap radar swapped onto
    /// <see cref="Minimap.m_mapImageSmall"/> during active ValheimFlood and DrakkarWars matches.
    /// Blocks vanilla <see cref="Minimap.UpdateExplore"/> while active to prevent survival fog-of-war pollution.
    /// </summary>
    public static class FloodTacticalRadar
    {
        public const int RadarTextureSize = 128;
        public const float DefaultRadarHalfSpanMeters = 55f;

        private const float UpdateIntervalSec = 0.25f; // 4 Hz
        private const float RadarCenterCoord = 63.5f;
        private const float RadarUsableRadiusPx = 58f;
        private const float RadarOuterRadiusPx = 63.2f;
        private const float RadarBezelOuterPx = 62.2f;
        private const float RadarBezelMidPx = 60.0f;
        private const float RadarBezelInnerPx = 58.0f;
        private const float RadarMaskRadiusSq = 57.6f * 57.6f;
        private const int TerrainGridSize = 32;
        private const float ShorelineWaterHeight = 29.8f;

        private struct SavedImageState
        {
            public Image Image;
            public bool WasEnabled;
        }

        private struct SavedMaskState
        {
            public Mask Mask;
            public bool WasShowMaskGraphic;
        }

        private static readonly Color32 OuterCornerObsidianOakColor = new Color32(0, 0, 0, 0);
        private static readonly Color32 BezelOuterDarkBronzeColor = new Color32(72, 50, 24, 255);
        private static readonly Color32 BezelHammeredBronzeColor = new Color32(158, 122, 62, 255);
        private static readonly Color32 BezelBrightBrassColor = new Color32(198, 162, 92, 255);
        private static readonly Color32 BezelInnerGrooveColor = new Color32(84, 62, 32, 252);
        private static readonly Color32 DeepFjordTealCenterColor = new Color32(18, 48, 64, 242);
        private static readonly Color32 DeepFjordTealEdgeColor = new Color32(10, 28, 40, 248);
        private static readonly Color32 ShallowShoalTealColor = new Color32(34, 78, 90, 246);
        private static readonly Color32 ShorelineInkColor = new Color32(38, 42, 34, 250);
        private static readonly Color32 CoastalOliveLowColor = new Color32(94, 96, 70, 248);
        private static readonly Color32 CoastalOliveMidColor = new Color32(76, 84, 60, 248);
        private static readonly Color32 CoastalStoneHighColor = new Color32(108, 102, 88, 248);
        private static readonly Color32 RangeRingColor = new Color32(66, 106, 122, 240);
        private static readonly Color32 RhumbLineColor = new Color32(52, 84, 98, 238);
        private static readonly Color32 CompassRoseGoldColor = new Color32(178, 148, 86, 242);
        private static readonly Color32 NorthTickColor = new Color32(248, 222, 136, 255);
        private static readonly Color32 CardinalTickColor = new Color32(232, 200, 118, 255);
        private static readonly Color32 DarkOutlineColor = new Color32(10, 14, 20, 248);

        private static readonly Color32 LocalPlayerWhiteColor = new Color32(255, 255, 255, 255);
        private static readonly Color32 Team1RedColor = new Color32(255, 68, 58, 255);
        private static readonly Color32 Team2BlueColor = new Color32(68, 160, 255, 255);
        private static readonly Color32 Team3GoldColor = new Color32(255, 212, 64, 255);
        private static readonly Color32 Team4GreenColor = new Color32(72, 238, 114, 255);
        private static readonly Color32 LeviathanAmberColor = new Color32(255, 162, 42, 255);
        private static readonly Color32 LeviathanCoreColor = new Color32(255, 228, 132, 255);
        private static readonly Color32 FlotsamGoldColor = new Color32(255, 226, 92, 255);
        private static readonly Color32 MaelstromOuterCyanColor = new Color32(64, 206, 248, 240);
        private static readonly Color32 MaelstromEyeBlueColor = new Color32(22, 92, 168, 245);
        private static readonly Color32 BotVioletColor = new Color32(198, 124, 255, 255);
        private static readonly Color32 WindVectorCyanColor = new Color32(128, 236, 255, 255);

        private static readonly Color32[] PixelBuffer = new Color32[RadarTextureSize * RadarTextureSize];
        private static readonly Color32[] BackgroundTemplate = BuildBackgroundTemplate();
        private static readonly Color32[] CachedChartBuffer = new Color32[RadarTextureSize * RadarTextureSize];
        private static readonly float[] TerrainHeightGrid = new float[TerrainGridSize * TerrainGridSize];
        private static readonly List<SavedImageState> SavedSmallMapImages = new List<SavedImageState>(12);
        private static readonly List<SavedMaskState> SavedSmallMapMasks = new List<SavedMaskState>(4);
        private static readonly Rect FullUvRect = new Rect(0f, 0f, 1f, 1f);

        private static Texture2D _radarTex;
        private static Texture _originalSmallMapTex;
        private static Material _originalSmallMapMat;
        private static Rect _originalSmallMapUvRect = new Rect(0f, 0f, 1f, 1f);
        private static bool _hasSavedBiomeTextState;
        private static bool _originalBiomeTextActive;
        private static bool _hasSavedPinRootSmallState;
        private static bool _originalPinRootSmallActive;
        private static bool _hasSavedPinNameRootSmallState;
        private static bool _originalPinNameRootSmallActive;
        private static bool _hasSavedWindMarkerState;
        private static bool _originalWindMarkerActive;
        private static bool _hasSavedSmallMapImages;
        private static bool _chartCacheValid;
        private static bool _cachedHasWorldGen;
        private static float _cachedCenterX;
        private static float _cachedCenterZ;
        private static float _cachedHalfSpan;
        private static bool _isSwapped;
        private static bool _suppressWorldMapExplore;
        private static float _accumSec;

        public static bool IsRadarActive => _isSwapped;

        /// <summary>
        /// Pure north-up projection from world (X, Z) to clamped 128x128 pixel coordinates [0..127].
        /// </summary>
        public static void WorldToPixel(
            float worldX,
            float worldZ,
            float centerX,
            float centerZ,
            float halfSpanMeters,
            out int px,
            out int py)
        {
            float safeSpan = halfSpanMeters > 1f ? halfSpanMeters : DefaultRadarHalfSpanMeters;
            float normX = (worldX - centerX) / safeSpan;
            float normZ = (worldZ - centerZ) / safeSpan;

            float rawX = RadarCenterCoord + normX * RadarUsableRadiusPx;
            float rawY = RadarCenterCoord + normZ * RadarUsableRadiusPx;

            px = ClampPixel((int)Math.Round(rawX));
            py = ClampPixel((int)Math.Round(rawY));
        }

        /// <summary>
        /// Vector3 convenience overload for north-up world (X, Z) projection to [0..127].
        /// </summary>
        public static void WorldToPixel(
            Vector3 worldPos,
            Vector3 centerPos,
            float halfSpanMeters,
            out int px,
            out int py)
        {
            WorldToPixel(worldPos.x, worldPos.z, centerPos.x, centerPos.z, halfSpanMeters, out px, out py);
        }

        public static void UpdateRadar(
            float dt,
            bool isActive,
            bool enabled,
            Vector3 arenaCenter,
            float halfSpanMeters,
            Vector3 localPlayerPos,
            float localYawDeg,
            IReadOnlyList<RadarBlip> blips)
        {
            if (GUIManager.IsHeadless())
            {
                _suppressWorldMapExplore = false;
                return;
            }

            _suppressWorldMapExplore = isActive;

            bool shouldRun =
                isActive &&
                enabled &&
                Minimap.instance != null &&
                Minimap.instance.m_mapImageSmall != null;

            if (!shouldRun)
            {
                if (_isSwapped)
                {
                    RestoreOriginalMap();
                }

                return;
            }

            bool justSwapped = EnsureRadarTextureAndSwap(Minimap.instance.m_mapImageSmall);
            SuppressVanillaBiomeText(Minimap.instance);

            _accumSec += dt > 0f ? dt : 0f;
            if (!justSwapped && _accumSec < UpdateIntervalSec)
            {
                return;
            }

            _accumSec = justSwapped ? 0f : (_accumSec % UpdateIntervalSec);
            RenderRadarFrame(arenaCenter, halfSpanMeters, localPlayerPos, localYawDeg, blips);
        }

        public static void RestoreOriginalMap()
        {
            _accumSec = 0f;

            if (!_isSwapped)
            {
                return;
            }

            if (!GUIManager.IsHeadless() &&
                Minimap.instance != null)
            {
                if (Minimap.instance.m_mapImageSmall != null)
                {
                    RawImage smallMapImage = Minimap.instance.m_mapImageSmall;
                    if (_originalSmallMapTex != null && smallMapImage.texture == _radarTex)
                    {
                        smallMapImage.texture = _originalSmallMapTex;
                    }

                    smallMapImage.material = _originalSmallMapMat;
                    smallMapImage.uvRect = _originalSmallMapUvRect;
                }

                if (_hasSavedBiomeTextState && Minimap.instance.m_biomeNameSmall != null)
                {
                    Minimap.instance.m_biomeNameSmall.gameObject.SetActive(_originalBiomeTextActive);
                }

                if (_hasSavedPinRootSmallState && Minimap.instance.m_pinRootSmall != null)
                {
                    Minimap.instance.m_pinRootSmall.gameObject.SetActive(_originalPinRootSmallActive);
                }

                if (_hasSavedPinNameRootSmallState && Minimap.instance.m_pinNameRootSmall != null)
                {
                    Minimap.instance.m_pinNameRootSmall.gameObject.SetActive(_originalPinNameRootSmallActive);
                }

                if (_hasSavedWindMarkerState && Minimap.instance.m_windMarker != null)
                {
                    Minimap.instance.m_windMarker.gameObject.SetActive(_originalWindMarkerActive);
                }
            }

            if (_hasSavedSmallMapImages)
            {
                for (int i = 0; i < SavedSmallMapImages.Count; i++)
                {
                    SavedImageState entry = SavedSmallMapImages[i];
                    if (entry.Image != null)
                    {
                        entry.Image.enabled = entry.WasEnabled;
                    }
                }

                for (int i = 0; i < SavedSmallMapMasks.Count; i++)
                {
                    SavedMaskState entry = SavedSmallMapMasks[i];
                    if (entry.Mask != null)
                    {
                        entry.Mask.showMaskGraphic = entry.WasShowMaskGraphic;
                    }
                }

                SavedSmallMapImages.Clear();
                SavedSmallMapMasks.Clear();
                _hasSavedSmallMapImages = false;
            }

            _isSwapped = false;
            _hasSavedBiomeTextState = false;
            _originalBiomeTextActive = false;
            _hasSavedPinRootSmallState = false;
            _originalPinRootSmallActive = false;
            _hasSavedPinNameRootSmallState = false;
            _originalPinNameRootSmallActive = false;
            _hasSavedWindMarkerState = false;
            _originalWindMarkerActive = false;
            _chartCacheValid = false;
            _cachedHasWorldGen = false;
            _originalSmallMapTex = null;
            _originalSmallMapMat = null;
            _originalSmallMapUvRect = FullUvRect;
        }

        public static void Dispose()
        {
            _suppressWorldMapExplore = false;
            RestoreOriginalMap();

            if (!GUIManager.IsHeadless() && _radarTex != null)
            {
                UnityEngine.Object.Destroy(_radarTex);
                _radarTex = null;
            }
        }

        private static bool EnsureRadarTextureAndSwap(RawImage smallMapImage)
        {
            if (_radarTex == null)
            {
                _radarTex = new Texture2D(RadarTextureSize, RadarTextureSize, TextureFormat.RGBA32, false)
                {
                    name = "ValheimFlood_TacticalRadarTex",
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp
                };
            }

            bool swappedNow = false;
            if (!_isSwapped)
            {
                if (smallMapImage.texture != _radarTex)
                {
                    _originalSmallMapTex = smallMapImage.texture;
                }

                _originalSmallMapMat = smallMapImage.material;
                _originalSmallMapUvRect = smallMapImage.uvRect;
                _isSwapped = true;
                swappedNow = true;
            }
            else if (smallMapImage.texture != _radarTex)
            {
                _originalSmallMapTex = smallMapImage.texture;
                swappedNow = true;
            }

            EnforceRadarRawImageLock(smallMapImage);
            SuppressVanillaBiomeText(Minimap.instance);
            return swappedNow;
        }

        private static void SuppressVanillaBiomeText(Minimap minimap)
        {
            if (minimap == null)
            {
                return;
            }

            if (minimap.m_biomeNameSmall != null)
            {
                GameObject biomeGo = minimap.m_biomeNameSmall.gameObject;
                if (biomeGo != null)
                {
                    if (!_hasSavedBiomeTextState)
                    {
                        _originalBiomeTextActive = biomeGo.activeSelf;
                        _hasSavedBiomeTextState = true;
                    }

                    if (biomeGo.activeSelf)
                    {
                        biomeGo.SetActive(false);
                    }
                }
            }

            if (minimap.m_pinRootSmall != null)
            {
                GameObject pinRootGo = minimap.m_pinRootSmall.gameObject;
                if (pinRootGo != null)
                {
                    if (!_hasSavedPinRootSmallState)
                    {
                        _originalPinRootSmallActive = pinRootGo.activeSelf;
                        _hasSavedPinRootSmallState = true;
                    }

                    if (pinRootGo.activeSelf)
                    {
                        pinRootGo.SetActive(false);
                    }
                }
            }

            if (minimap.m_pinNameRootSmall != null)
            {
                GameObject pinNameGo = minimap.m_pinNameRootSmall.gameObject;
                if (pinNameGo != null)
                {
                    if (!_hasSavedPinNameRootSmallState)
                    {
                        _originalPinNameRootSmallActive = pinNameGo.activeSelf;
                        _hasSavedPinNameRootSmallState = true;
                    }

                    if (pinNameGo.activeSelf)
                    {
                        pinNameGo.SetActive(false);
                    }
                }
            }

            if (minimap.m_windMarker != null)
            {
                GameObject windGo = minimap.m_windMarker.gameObject;
                if (windGo != null)
                {
                    if (!_hasSavedWindMarkerState)
                    {
                        _originalWindMarkerActive = windGo.activeSelf;
                        _hasSavedWindMarkerState = true;
                    }

                    if (windGo.activeSelf)
                    {
                        windGo.SetActive(false);
                    }
                }
            }

            SuppressSmallMapSquareBackgroundImages(minimap);
        }

        private static void SuppressSmallMapSquareBackgroundImages(Minimap minimap)
        {
            if (minimap == null || (minimap.m_mapSmall == null && minimap.m_smallRoot == null))
            {
                return;
            }

            if (!_hasSavedSmallMapImages)
            {
                SavedSmallMapImages.Clear();
                SavedSmallMapMasks.Clear();

                GameObject mapImageGo = minimap.m_mapImageSmall != null ? minimap.m_mapImageSmall.gameObject : null;
                CollectSmallMapSquareBackgroundsUnder(minimap.m_mapSmall, mapImageGo);
                if (minimap.m_smallRoot != null && minimap.m_smallRoot != minimap.m_mapSmall)
                {
                    CollectSmallMapSquareBackgroundsUnder(minimap.m_smallRoot, mapImageGo);
                }

                _hasSavedSmallMapImages = true;
                return;
            }

            for (int i = 0; i < SavedSmallMapImages.Count; i++)
            {
                Image img = SavedSmallMapImages[i].Image;
                if (img != null && img.enabled)
                {
                    img.enabled = false;
                }
            }

            for (int i = 0; i < SavedSmallMapMasks.Count; i++)
            {
                Mask mask = SavedSmallMapMasks[i].Mask;
                if (mask != null && mask.showMaskGraphic)
                {
                    mask.showMaskGraphic = false;
                }
            }
        }

        private static void CollectSmallMapSquareBackgroundsUnder(GameObject container, GameObject mapImageGo)
        {
            if (container == null)
            {
                return;
            }

            Image[] images = container.GetComponentsInChildren<Image>(true);
            if (images != null)
            {
                for (int i = 0; i < images.Length; i++)
                {
                    Image img = images[i];
                    if (img == null)
                    {
                        continue;
                    }

                    if (mapImageGo != null && img.gameObject == mapImageGo)
                    {
                        continue;
                    }

                    Mask mask = img.GetComponent<Mask>();
                    RectMask2D rectMask = img.GetComponent<RectMask2D>();
                    if (mask != null || rectMask != null)
                    {
                        if (mask != null)
                        {
                            TrackAndSuppressMaskGraphic(mask);
                        }

                        continue;
                    }

                    TrackAndDisableImage(img);
                }
            }

            Mask[] masks = container.GetComponentsInChildren<Mask>(true);
            if (masks != null)
            {
                for (int i = 0; i < masks.Length; i++)
                {
                    Mask mask = masks[i];
                    if (mask != null)
                    {
                        TrackAndSuppressMaskGraphic(mask);
                    }
                }
            }
        }

        private static void TrackAndDisableImage(Image img)
        {
            for (int i = 0; i < SavedSmallMapImages.Count; i++)
            {
                if (SavedSmallMapImages[i].Image == img)
                {
                    if (img.enabled)
                    {
                        img.enabled = false;
                    }

                    return;
                }
            }

            SavedSmallMapImages.Add(new SavedImageState
            {
                Image = img,
                WasEnabled = img.enabled
            });

            if (img.enabled)
            {
                img.enabled = false;
            }
        }

        private static void TrackAndSuppressMaskGraphic(Mask mask)
        {
            for (int i = 0; i < SavedSmallMapMasks.Count; i++)
            {
                if (SavedSmallMapMasks[i].Mask == mask)
                {
                    if (mask.showMaskGraphic)
                    {
                        mask.showMaskGraphic = false;
                    }

                    return;
                }
            }

            SavedSmallMapMasks.Add(new SavedMaskState
            {
                Mask = mask,
                WasShowMaskGraphic = mask.showMaskGraphic
            });

            if (mask.showMaskGraphic)
            {
                mask.showMaskGraphic = false;
            }
        }

        private static void EnforceRadarRawImageLock(RawImage smallMapImage)
        {
            if (smallMapImage == null)
            {
                return;
            }

            if (_radarTex != null && smallMapImage.texture != _radarTex)
            {
                smallMapImage.texture = _radarTex;
            }

            smallMapImage.material = null;
            if (smallMapImage.uvRect != FullUvRect)
            {
                smallMapImage.uvRect = FullUvRect;
            }
        }

        private static void RenderRadarFrame(
            Vector3 arenaCenter,
            float halfSpanMeters,
            Vector3 localPlayerPos,
            float localYawDeg,
            IReadOnlyList<RadarBlip> blips)
        {
            if (_radarTex == null)
            {
                return;
            }

            float safeSpan = halfSpanMeters > 1f ? halfSpanMeters : DefaultRadarHalfSpanMeters;
            EnsureCachedSeaChart(arenaCenter, safeSpan);
            Array.Copy(CachedChartBuffer, PixelBuffer, PixelBuffer.Length);

            // Pass 1: Background environmental hazards (Maelstrom whirlpool rings)
            if (blips != null)
            {
                int count = blips.Count;
                for (int i = 0; i < count; i++)
                {
                    RadarBlip blip = blips[i];
                    if (blip.Kind != RadarBlip.KindMaelstromEye || !IsValidCoord(blip.WorldX, blip.WorldZ))
                    {
                        continue;
                    }

                    WorldToPixel(blip.WorldX, blip.WorldZ, arenaCenter.x, arenaCenter.z, safeSpan, out int mx, out int my);
                    DrawRing(mx, my, 12, MaelstromOuterCyanColor);
                    DrawRing(mx, my, 7, MaelstromOuterCyanColor);
                    DrawDisc(mx, my, 4, DarkOutlineColor);
                    DrawDisc(mx, my, 3, MaelstromEyeBlueColor);
                }

                // Pass 2: Neutral world POIs (Leviathan & Flotsam)
                for (int i = 0; i < count; i++)
                {
                    RadarBlip blip = blips[i];
                    if (!IsValidCoord(blip.WorldX, blip.WorldZ))
                    {
                        continue;
                    }

                    if (blip.Kind == RadarBlip.KindLeviathan)
                    {
                        WorldToPixel(blip.WorldX, blip.WorldZ, arenaCenter.x, arenaCenter.z, safeSpan, out int lx, out int ly);
                        DrawDisc(lx, ly, 4, DarkOutlineColor);
                        DrawDiamond(lx, ly, 3, LeviathanAmberColor);
                        SetPixelMasked(lx, ly, LeviathanCoreColor);
                    }
                    else if (blip.Kind == RadarBlip.KindFlotsam)
                    {
                        WorldToPixel(blip.WorldX, blip.WorldZ, arenaCenter.x, arenaCenter.z, safeSpan, out int fx, out int fy);
                        DrawSquare(fx, fy, 2, DarkOutlineColor);
                        DrawSquare(fx, fy, 1, FlotsamGoldColor);
                    }
                }

                // Pass 3: Teams & Bots
                for (int i = 0; i < count; i++)
                {
                    RadarBlip blip = blips[i];
                    if (!IsValidCoord(blip.WorldX, blip.WorldZ))
                    {
                        continue;
                    }

                    if (blip.Kind >= RadarBlip.KindTeam1Red && blip.Kind <= RadarBlip.KindTeam4Green)
                    {
                        WorldToPixel(blip.WorldX, blip.WorldZ, arenaCenter.x, arenaCenter.z, safeSpan, out int tx, out int ty);
                        Color32 teamColor = ResolveTeamColor(blip.Kind);
                        DrawDisc(tx, ty, 3, DarkOutlineColor);
                        DrawDisc(tx, ty, 2, teamColor);
                    }
                    else if (blip.Kind == RadarBlip.KindBot)
                    {
                        WorldToPixel(blip.WorldX, blip.WorldZ, arenaCenter.x, arenaCenter.z, safeSpan, out int bx, out int by);
                        DrawDisc(bx, by, 3, DarkOutlineColor);
                        DrawDiamond(bx, by, 2, BotVioletColor);
                    }
                }
            }

            // Pass 4: EnvMan wind vector arrow in top-right compass quadrant
            DrawWindVectorOverlay();

            // Pass 5: Local player directional white chevron (always on top)
            if (IsValidCoord(localPlayerPos.x, localPlayerPos.z))
            {
                WorldToPixel(localPlayerPos.x, localPlayerPos.z, arenaCenter.x, arenaCenter.z, safeSpan, out int lpx, out int lpy);
                DrawLocalPlayerArrow(lpx, lpy, localYawDeg);
            }

            _radarTex.SetPixels32(PixelBuffer);
            _radarTex.Apply(false, false);
        }

        private static Color32 ResolveTeamColor(byte kind)
        {
            switch (kind)
            {
                case RadarBlip.KindTeam1Red:
                    return Team1RedColor;
                case RadarBlip.KindTeam2Blue:
                    return Team2BlueColor;
                case RadarBlip.KindTeam3Gold:
                    return Team3GoldColor;
                case RadarBlip.KindTeam4Green:
                    return Team4GreenColor;
                default:
                    return LocalPlayerWhiteColor;
            }
        }

        private static void DrawWindVectorOverlay()
        {
            EnvMan env = EnvMan.instance;
            if (env == null)
            {
                return;
            }

            Vector3 windDir = env.GetWindDir();
            float wx = windDir.x;
            float wz = windDir.z;
            float mag = Mathf.Sqrt(wx * wx + wz * wz);
            if (mag < 0.001f)
            {
                return;
            }

            wx /= mag;
            wz /= mag;

            float intensity = Mathf.Clamp01(env.GetWindIntensity());
            float len = Mathf.Lerp(4.5f, 8.5f, intensity);

            const int cx = 96;
            const int cy = 96;
            int tipX = Mathf.RoundToInt(cx + wx * len);
            int tipY = Mathf.RoundToInt(cy + wz * len);
            int tailX = Mathf.RoundToInt(cx - wx * (len * 0.45f));
            int tailY = Mathf.RoundToInt(cy - wz * (len * 0.45f));

            float rx = wz;
            float ry = -wx;
            int wingLX = Mathf.RoundToInt(tipX - wx * 2.6f - rx * 2.2f);
            int wingLY = Mathf.RoundToInt(tipY - wz * 2.6f - ry * 2.2f);
            int wingRX = Mathf.RoundToInt(tipX - wx * 2.6f + rx * 2.2f);
            int wingRY = Mathf.RoundToInt(tipY - wz * 2.6f + ry * 2.2f);

            DrawDisc(cx, cy, 2, DarkOutlineColor);
            DrawLine(tailX, tailY, tipX, tipY, WindVectorCyanColor);
            DrawLine(tipX, tipY, wingLX, wingLY, WindVectorCyanColor);
            DrawLine(tipX, tipY, wingRX, wingRY, WindVectorCyanColor);
        }

        private static void EnsureCachedSeaChart(Vector3 arenaCenter, float safeSpan)
        {
            WorldGenerator wg = WorldGenerator.instance;
            bool hasWg = wg != null;

            if (_chartCacheValid &&
                _cachedHasWorldGen == hasWg &&
                Math.Abs(arenaCenter.x - _cachedCenterX) <= 1.5f &&
                Math.Abs(arenaCenter.z - _cachedCenterZ) <= 1.5f &&
                Math.Abs(safeSpan - _cachedHalfSpan) <= 0.5f)
            {
                return;
            }

            _chartCacheValid = true;
            _cachedHasWorldGen = hasWg;
            _cachedCenterX = arenaCenter.x;
            _cachedCenterZ = arenaCenter.z;
            _cachedHalfSpan = safeSpan;

            Array.Copy(BackgroundTemplate, CachedChartBuffer, CachedChartBuffer.Length);
            if (!hasWg)
            {
                return;
            }

            // Sample Valheim's procedural terrain height once per arena/center change onto a coarse 32x32 grid
            // (zero per-frame allocations) and bilinearly tint coastal shoreline/landmass vs deep fjord teal water.
            float gridStep = (safeSpan * 2f) / (TerrainGridSize - 1);
            float minWorldX = arenaCenter.x - safeSpan;
            float minWorldZ = arenaCenter.z - safeSpan;
            for (int gy = 0; gy < TerrainGridSize; gy++)
            {
                float wz = minWorldZ + (gy * gridStep);
                int rowOffset = gy * TerrainGridSize;
                for (int gx = 0; gx < TerrainGridSize; gx++)
                {
                    float wx = minWorldX + (gx * gridStep);
                    TerrainHeightGrid[rowOffset + gx] = wg.GetHeight(wx, wz);
                }
            }

            float invUsableRadius = 1f / RadarUsableRadiusPx;
            for (int y = 0; y < RadarTextureSize; y++)
            {
                float dy = y - RadarCenterCoord;
                int rowOffset = y * RadarTextureSize;
                for (int x = 0; x < RadarTextureSize; x++)
                {
                    float dx = x - RadarCenterCoord;
                    float distSq = (dx * dx) + (dy * dy);
                    if (distSq >= RadarBezelInnerPx * RadarBezelInnerPx)
                    {
                        continue;
                    }

                    float dist = (float)Math.Sqrt(distSq);
                    float u = Mathf.Clamp01(((dx * invUsableRadius) + 1f) * 0.5f);
                    float v = Mathf.Clamp01(((dy * invUsableRadius) + 1f) * 0.5f);
                    float height = SampleBilinearTerrainHeight(u, v);

                    Color32 baseSea = EvaluateSeaChartTerrainColor(height, dist);
                    Color32 overlay = EvaluateSeaChartInkOverlay(dx, dy, dist, baseSea);
                    CachedChartBuffer[rowOffset + x] = overlay;
                }
            }
        }

        private static float SampleBilinearTerrainHeight(float u, float v)
        {
            float fx = u * (TerrainGridSize - 1);
            float fy = v * (TerrainGridSize - 1);
            int x0 = (int)fx;
            int y0 = (int)fy;
            int x1 = x0 < TerrainGridSize - 1 ? x0 + 1 : TerrainGridSize - 1;
            int y1 = y0 < TerrainGridSize - 1 ? y0 + 1 : TerrainGridSize - 1;
            float tx = fx - x0;
            float ty = fy - y0;

            float h00 = TerrainHeightGrid[(y0 * TerrainGridSize) + x0];
            float h10 = TerrainHeightGrid[(y0 * TerrainGridSize) + x1];
            float h01 = TerrainHeightGrid[(y1 * TerrainGridSize) + x0];
            float h11 = TerrainHeightGrid[(y1 * TerrainGridSize) + x1];

            float hx0 = h00 + ((h10 - h00) * tx);
            float hx1 = h01 + ((h11 - h01) * tx);
            return hx0 + ((hx1 - hx0) * ty);
        }

        private static Color32 EvaluateSeaChartTerrainColor(float height, float dist)
        {
            float radialT = Mathf.Clamp01(dist / RadarBezelInnerPx);
            Color32 deepWater = Color32.Lerp(DeepFjordTealCenterColor, DeepFjordTealEdgeColor, radialT);

            if (height <= 26.8f)
            {
                return deepWater;
            }

            if (height <= ShorelineWaterHeight)
            {
                float shoalT = Mathf.Clamp01((height - 26.8f) / (ShorelineWaterHeight - 26.8f));
                Color32 water = Color32.Lerp(deepWater, ShallowShoalTealColor, shoalT * 0.85f);
                if (height >= ShorelineWaterHeight - 0.55f)
                {
                    float edgeT = Mathf.Clamp01((height - (ShorelineWaterHeight - 0.55f)) / 0.55f);
                    water = Color32.Lerp(water, ShorelineInkColor, edgeT * 0.45f);
                }

                return water;
            }

            // Coastal shoreline / landmass (height > 29.8f): warm muted olive-stone topography
            Color32 land;
            if (height <= 33.5f)
            {
                float shoreT = Mathf.Clamp01((height - ShorelineWaterHeight) / 3.7f);
                land = Color32.Lerp(CoastalOliveLowColor, CoastalOliveMidColor, shoreT);
            }
            else
            {
                float cragT = Mathf.Clamp01((height - 33.5f) / 14.0f);
                land = Color32.Lerp(CoastalOliveMidColor, CoastalStoneHighColor, cragT);
            }

            if (height <= ShorelineWaterHeight + 0.55f)
            {
                float inkT = 1f - Mathf.Clamp01((height - ShorelineWaterHeight) / 0.55f);
                land = Color32.Lerp(land, ShorelineInkColor, inkT * 0.42f);
            }

            // Subtle nautical vignette near inner bronze bezel
            if (radialT > 0.78f)
            {
                float vigT = (radialT - 0.78f) / 0.22f;
                land = Color32.Lerp(land, DeepFjordTealEdgeColor, vigT * 0.25f);
            }

            return land;
        }

        private static Color32 EvaluateSeaChartInkOverlay(float dx, float dy, float dist, Color32 baseColor)
        {
            Color32 result = baseColor;

            // Concentric nautical bathymetry rings (r = 16, 32, 46px)
            float ringDist16 = Math.Abs(dist - 16.0f);
            float ringDist32 = Math.Abs(dist - 32.0f);
            float ringDist46 = Math.Abs(dist - 46.0f);
            float minRingDist = Math.Min(ringDist16, Math.Min(ringDist32, ringDist46));
            if (minRingDist < 0.85f)
            {
                float ringBlend = (1f - (minRingDist / 0.85f)) * 0.34f;
                result = Color32.Lerp(result, RangeRingColor, ringBlend);
            }

            // Subtle 8-point nautical rhumb lines radiating across the sea-chart
            float adx = Math.Abs(dx);
            float ady = Math.Abs(dy);
            float cardinalLineDist = Math.Min(adx, ady);
            float diagLineDist = Math.Abs(adx - ady) * 0.70710678f;
            if (dist >= 7.5f && dist <= 55.5f)
            {
                if (cardinalLineDist < 0.75f)
                {
                    float lineBlend = (1f - (cardinalLineDist / 0.75f)) * 0.26f;
                    result = Color32.Lerp(result, RhumbLineColor, lineBlend);
                }
                else if (diagLineDist < 0.70f)
                {
                    float diagBlend = (1f - (diagLineDist / 0.70f)) * 0.16f;
                    result = Color32.Lerp(result, RhumbLineColor, diagBlend);
                }
            }

            // Subtle center Norse compass rose (4-point elongated star + small intercardinal points)
            if (dist <= 11.5f)
            {
                float starCardinal = (adx * 0.35f) + (ady * 1.15f);
                float starCardinalAlt = (ady * 0.35f) + (adx * 1.15f);
                float minStar = Math.Min(starCardinal, starCardinalAlt);
                if (minStar <= 3.6f && dist <= 10.5f)
                {
                    float roseStrength = Mathf.Clamp01(1f - (minStar / 3.6f)) * 0.42f;
                    result = Color32.Lerp(result, CompassRoseGoldColor, roseStrength);
                }
                else if (Math.Abs(dist - 5.5f) <= 0.65f)
                {
                    result = Color32.Lerp(result, CompassRoseGoldColor, 0.28f);
                }
            }

            return result;
        }

        private static Color32[] BuildBackgroundTemplate()
        {
            var buf = new Color32[RadarTextureSize * RadarTextureSize];
            for (int y = 0; y < RadarTextureSize; y++)
            {
                float dy = y - RadarCenterCoord;
                int rowOffset = y * RadarTextureSize;
                for (int x = 0; x < RadarTextureSize; x++)
                {
                    float dx = x - RadarCenterCoord;
                    float distSq = (dx * dx) + (dy * dy);
                    int idx = rowOffset + x;

                    if (distSq > RadarOuterRadiusPx * RadarOuterRadiusPx)
                    {
                        buf[idx] = OuterCornerObsidianOakColor;
                        continue;
                    }

                    float dist = (float)Math.Sqrt(distSq);
                    if (dist >= RadarBezelInnerPx)
                    {
                        buf[idx] = EvaluateCompassBezelPixel(dx, dy, dist);
                    }
                    else
                    {
                        float radialT = Mathf.Clamp01(dist / RadarBezelInnerPx);
                        Color32 water = Color32.Lerp(DeepFjordTealCenterColor, DeepFjordTealEdgeColor, radialT);
                        buf[idx] = EvaluateSeaChartInkOverlay(dx, dy, dist, water);
                    }
                }
            }

            // Crisp N / E / S / W cardinal gold ticks & prominent North chevron pointer on the circular bezel
            StampCardinalCompassTicks(buf);
            return buf;
        }

        private static Color32 EvaluateCompassBezelPixel(float dx, float dy, float dist)
        {
            float angle = (float)Math.Atan2(dy, dx);
            // Warm directional top-left sheen + subtle hammered bronze metalwork ripples
            float lightDot = ((-dx * 0.65f) + (dy * 0.76f)) / (dist > 0.001f ? dist : 1f);
            float hammered = (0.5f + (0.5f * (float)Math.Sin((angle * 18f) + (dist * 0.8f)))) * 0.16f;
            float sheen = Mathf.Clamp01(0.45f + (lightDot * 0.38f) + hammered);

            Color32 bronze;
            if (dist > RadarBezelOuterPx)
            {
                // Anti-aliased outer bronze bevel fading smoothly to transparent alpha = 0 at r = 63.2px
                float edgeAlpha = Mathf.Clamp01((RadarOuterRadiusPx - dist) / (RadarOuterRadiusPx - RadarBezelOuterPx));
                bronze = Color32.Lerp(BezelOuterDarkBronzeColor, BezelHammeredBronzeColor, sheen * 0.45f);
                bronze.a = (byte)Mathf.RoundToInt(edgeAlpha * 255f);
                return bronze;
            }

            if (dist >= RadarBezelMidPx)
            {
                // Main hammered-bronze compass medallion body (r = 60.0..62.2px)
                float midRidge = 1f - Math.Abs(((dist - RadarBezelMidPx) / (RadarBezelOuterPx - RadarBezelMidPx)) - 0.5f) * 2f;
                bronze = Color32.Lerp(BezelHammeredBronzeColor, BezelBrightBrassColor, Mathf.Clamp01((sheen * 0.65f) + (midRidge * 0.35f)));
                bronze.a = 255;
                return bronze;
            }

            if (dist >= 59.0f)
            {
                // Fine raised inner brass lip (r = 59.0..60.0px)
                bronze = Color32.Lerp(BezelHammeredBronzeColor, BezelBrightBrassColor, 0.35f + (sheen * 0.50f));
                bronze.a = 255;
                return bronze;
            }

            // Recessed inner bevel shadow groove framing the circular sea chart (r = 58.0..59.0px)
            float grooveT = Mathf.Clamp01((dist - RadarBezelInnerPx) / 1.0f);
            bronze = Color32.Lerp(BezelInnerGrooveColor, BezelOuterDarkBronzeColor, grooveT);
            bronze.a = 252;
            return bronze;
        }

        private static void StampCardinalCompassTicks(Color32[] buf)
        {
            // North prominent symmetric gold chevron tick (top of circular bezel, centered on x = 63.5)
            buf[(125 * RadarTextureSize) + 63] = NorthTickColor;
            buf[(125 * RadarTextureSize) + 64] = NorthTickColor;
            for (int y = 120; y <= 124; y++)
            {
                buf[(y * RadarTextureSize) + 62] = BezelOuterDarkBronzeColor;
                buf[(y * RadarTextureSize) + 63] = NorthTickColor;
                buf[(y * RadarTextureSize) + 64] = NorthTickColor;
                buf[(y * RadarTextureSize) + 65] = BezelOuterDarkBronzeColor;
            }

            buf[(119 * RadarTextureSize) + 63] = NorthTickColor;
            buf[(119 * RadarTextureSize) + 64] = NorthTickColor;

            // South cardinal gold tick (bottom, y = 2..7)
            for (int y = 2; y <= 7; y++)
            {
                buf[(y * RadarTextureSize) + 63] = CardinalTickColor;
                buf[(y * RadarTextureSize) + 64] = CardinalTickColor;
            }

            // East cardinal gold tick (right, x = 120..125)
            for (int x = 120; x <= 125; x++)
            {
                buf[(63 * RadarTextureSize) + x] = CardinalTickColor;
                buf[(64 * RadarTextureSize) + x] = CardinalTickColor;
            }

            // West cardinal gold tick (left, x = 2..7)
            for (int x = 2; x <= 7; x++)
            {
                buf[(63 * RadarTextureSize) + x] = CardinalTickColor;
                buf[(64 * RadarTextureSize) + x] = CardinalTickColor;
            }

            // Subtle 45-degree intercardinal gold pips (NE, NW, SE, SW) on the hammered-bronze bezel
            const float diagDir = 0.70710678f;
            for (int s = 0; s < 4; s++)
            {
                float sx = (s == 0 || s == 3) ? diagDir : -diagDir;
                float sy = (s == 0 || s == 1) ? diagDir : -diagDir;
                for (float r = 59.0f; r <= 61.5f; r += 0.8f)
                {
                    int px = ClampPixel((int)Math.Round(RadarCenterCoord + (sx * r)));
                    int py = ClampPixel((int)Math.Round(RadarCenterCoord + (sy * r)));
                    buf[(py * RadarTextureSize) + px] = CardinalTickColor;
                }
            }
        }

        private static void DrawLocalPlayerArrow(int cx, int cy, float yawDeg)
        {
            float rad = yawDeg * Mathf.Deg2Rad;
            float fx = Mathf.Sin(rad);
            float fy = Mathf.Cos(rad);
            float rx = fy;
            float ry = -fx;

            int tipX = Mathf.RoundToInt(cx + fx * 5.0f);
            int tipY = Mathf.RoundToInt(cy + fy * 5.0f);
            int leftX = Mathf.RoundToInt(cx - fx * 3.0f - rx * 3.2f);
            int leftY = Mathf.RoundToInt(cy - fy * 3.0f - ry * 3.2f);
            int rightX = Mathf.RoundToInt(cx - fx * 3.0f + rx * 3.2f);
            int rightY = Mathf.RoundToInt(cy - fy * 3.0f + ry * 3.2f);

            DrawDisc(cx, cy, 3, DarkOutlineColor);
            DrawLine(cx, cy, tipX, tipY, LocalPlayerWhiteColor);
            DrawLine(tipX, tipY, leftX, leftY, LocalPlayerWhiteColor);
            DrawLine(tipX, tipY, rightX, rightY, LocalPlayerWhiteColor);
            DrawDisc(cx, cy, 1, LocalPlayerWhiteColor);
        }

        private static void DrawSquare(int cx, int cy, int halfSize, Color32 color)
        {
            for (int dy = -halfSize; dy <= halfSize; dy++)
            {
                int py = cy + dy;
                if (py < 0 || py >= RadarTextureSize)
                {
                    continue;
                }

                for (int dx = -halfSize; dx <= halfSize; dx++)
                {
                    SetPixelMasked(cx + dx, py, color);
                }
            }
        }

        private static void DrawDisc(int cx, int cy, int radius, Color32 color)
        {
            int rSq = radius * radius;
            for (int dy = -radius; dy <= radius; dy++)
            {
                int py = cy + dy;
                if (py < 0 || py >= RadarTextureSize)
                {
                    continue;
                }

                for (int dx = -radius; dx <= radius; dx++)
                {
                    if (dx * dx + dy * dy > rSq)
                    {
                        continue;
                    }

                    SetPixelMasked(cx + dx, py, color);
                }
            }
        }

        private static void DrawDiamond(int cx, int cy, int radius, Color32 color)
        {
            for (int dy = -radius; dy <= radius; dy++)
            {
                int rem = radius - Math.Abs(dy);
                for (int dx = -rem; dx <= rem; dx++)
                {
                    SetPixelMasked(cx + dx, cy + dy, color);
                }
            }
        }

        private static void DrawRing(int cx, int cy, int radius, Color32 color)
        {
            if (radius <= 0)
            {
                SetPixelMasked(cx, cy, color);
                return;
            }

            int x = radius;
            int y = 0;
            int err = 1 - x;
            while (x >= y)
            {
                SetPixelMasked(cx + x, cy + y, color);
                SetPixelMasked(cx + y, cy + x, color);
                SetPixelMasked(cx - y, cy + x, color);
                SetPixelMasked(cx - x, cy + y, color);
                SetPixelMasked(cx - x, cy - y, color);
                SetPixelMasked(cx - y, cy - x, color);
                SetPixelMasked(cx + y, cy - x, color);
                SetPixelMasked(cx + x, cy - y, color);

                y++;
                if (err < 0)
                {
                    err += 2 * y + 1;
                }
                else
                {
                    x--;
                    err += 2 * (y - x + 1);
                }
            }
        }

        private static void DrawLine(int x0, int y0, int x1, int y1, Color32 color)
        {
            int dx = Math.Abs(x1 - x0);
            int sx = x0 < x1 ? 1 : -1;
            int dy = -Math.Abs(y1 - y0);
            int sy = y0 < y1 ? 1 : -1;
            int err = dx + dy;

            for (int steps = 0; steps < 64; steps++)
            {
                SetPixelMasked(x0, y0, color);
                if (x0 == x1 && y0 == y1)
                {
                    break;
                }

                int e2 = 2 * err;
                if (e2 >= dy)
                {
                    err += dy;
                    x0 += sx;
                }

                if (e2 <= dx)
                {
                    err += dx;
                    y0 += sy;
                }
            }
        }

        private static void SetPixelMasked(int x, int y, Color32 color)
        {
            if (x < 0 || x >= RadarTextureSize || y < 0 || y >= RadarTextureSize)
            {
                return;
            }

            float dx = x - RadarCenterCoord;
            float dy = y - RadarCenterCoord;
            if (dx * dx + dy * dy > RadarMaskRadiusSq)
            {
                return;
            }

            PixelBuffer[y * RadarTextureSize + x] = color;
        }

        private static int ClampPixel(int p)
        {
            if (p < 0) return 0;
            if (p >= RadarTextureSize) return RadarTextureSize - 1;
            return p;
        }

        private static bool IsValidCoord(float x, float z)
        {
            return !float.IsNaN(x) &&
                   !float.IsNaN(z) &&
                   !float.IsInfinity(x) &&
                   !float.IsInfinity(z);
        }

        [HarmonyPatch(typeof(Minimap), nameof(Minimap.UpdateExplore), new[] { typeof(float), typeof(Player) })]
        private static class MinimapUpdateExploreGuardPatch
        {
            private static bool Prefix()
            {
                return !_suppressWorldMapExplore;
            }
        }

        [HarmonyPatch(typeof(Minimap), nameof(Minimap.CenterMap), new[] { typeof(Vector3) })]
        private static class MinimapCenterMapRadarLockPatch
        {
            [HarmonyPostfix]
            private static void Postfix(Minimap __instance)
            {
                if (!_isSwapped || __instance == null || __instance.m_mapImageSmall == null)
                {
                    return;
                }

                EnforceRadarRawImageLock(__instance.m_mapImageSmall);
                SuppressVanillaBiomeText(__instance);
            }
        }
    }
}
