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
        private const float RadarOuterRadiusSq = 62.5f * 62.5f;
        private const float RadarMaskRadiusSq = 60.0f * 60.0f;

        private static readonly Color32 OuterCornerObsidianOakColor = new Color32(14, 10, 7, 252);
        private static readonly Color32 BezelColor = new Color32(138, 112, 58, 240);
        private static readonly Color32 BackgroundColor = new Color32(12, 22, 34, 232);
        private static readonly Color32 RangeRingColor = new Color32(28, 48, 68, 232);
        private static readonly Color32 CrosshairColor = new Color32(22, 38, 54, 232);
        private static readonly Color32 NorthTickColor = new Color32(236, 212, 134, 255);
        private static readonly Color32 DarkOutlineColor = new Color32(10, 14, 20, 244);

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
            }

            _isSwapped = false;
            _hasSavedBiomeTextState = false;
            _originalBiomeTextActive = false;
            _hasSavedPinRootSmallState = false;
            _originalPinRootSmallActive = false;
            _hasSavedPinNameRootSmallState = false;
            _originalPinNameRootSmallActive = false;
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
                    filterMode = FilterMode.Point,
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

            Array.Copy(BackgroundTemplate, PixelBuffer, PixelBuffer.Length);

            float safeSpan = halfSpanMeters > 1f ? halfSpanMeters : DefaultRadarHalfSpanMeters;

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

        private static Color32[] BuildBackgroundTemplate()
        {
            var buf = new Color32[RadarTextureSize * RadarTextureSize];
            for (int y = 0; y < RadarTextureSize; y++)
            {
                float dy = y - RadarCenterCoord;
                for (int x = 0; x < RadarTextureSize; x++)
                {
                    float dx = x - RadarCenterCoord;
                    float distSq = dx * dx + dy * dy;
                    int idx = y * RadarTextureSize + x;

                    if (distSq > RadarOuterRadiusSq)
                    {
                        buf[idx] = OuterCornerObsidianOakColor;
                        continue;
                    }

                    float dist = (float)Math.Sqrt(distSq);
                    if (dist >= 60.2f)
                    {
                        buf[idx] = BezelColor;
                    }
                    else if (Math.Abs(dist - 20f) <= 0.65f || Math.Abs(dist - 40f) <= 0.65f)
                    {
                        buf[idx] = RangeRingColor;
                    }
                    else if (x == 64 || y == 64)
                    {
                        buf[idx] = CrosshairColor;
                    }
                    else
                    {
                        buf[idx] = BackgroundColor;
                    }
                }
            }

            // North compass tick at top of circular bezel
            for (int y = 120; y <= 125; y++)
            {
                buf[y * RadarTextureSize + 63] = NorthTickColor;
                buf[y * RadarTextureSize + 64] = NorthTickColor;
            }

            return buf;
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
