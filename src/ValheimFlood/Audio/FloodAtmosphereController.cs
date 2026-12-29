using System;
using HarmonyLib;
using Jotunn.Managers;
using UnityEngine;
using ValheimFlood.Core;

namespace ValheimFlood.Audio
{
    /// <summary>
    /// Client-side dynamic Valheim 1.0 atmosphere controller for ValheimFlood:
    /// suppresses high-altitude sky wind roar via <see cref="AudioMan.SetIndoor"/>
    /// inside Sky Basin matches (Y &gt;= 5400m, never in open-ocean DrakkarWars)
    /// and drives authentic vanilla <see cref="MusicMan"/> orchestral cues during
    /// DrakkarWars sailing combat and Sudden Tide Overtime.
    /// </summary>
    public static class FloodAtmosphereController
    {
        public const float SkyBasinWindSuppressMinY = 5400f;
        public const string CombatTrackKey = "combat";
        public const string DrakkarAshlandsTrackKey = "sailing_ashlands";
        public const string DrakkarFallbackTrackKey = "sailing";

        private const float MusicRefreshIntervalSec = 6.0f;

        private static bool _indoorOverrideActive;
        private static bool _priorIndoorState;
        private static bool _isInternalAudioCall;

        private static bool _musicOverrideActive;
        private static string _activeTrackKey = string.Empty;
        private static float _musicRefreshAccum;

        public static bool IsIndoorOverrideActive => _indoorOverrideActive;

        public static bool IsMusicOverrideActive => _musicOverrideActive;

        public static string ActiveMusicTrack => _activeTrackKey;

        /// <summary>
        /// Pure decision helper returning the desired Valheim 1.0 <see cref="MusicMan"/> track key
        /// for the current match state, or <see cref="string.Empty"/> when vanilla music should resume.
        /// </summary>
        public static string ResolveDesiredMusicTrack(
            bool isMatchActive,
            FloodGameMode mode,
            FloodPhase phase,
            bool isSuddenTideOvertime)
        {
            if (!isMatchActive || phase != FloodPhase.Fight)
            {
                return string.Empty;
            }

            if (isSuddenTideOvertime)
            {
                return CombatTrackKey;
            }

            if (mode == FloodGameMode.DrakkarWars)
            {
                return DrakkarAshlandsTrackKey;
            }

            return string.Empty;
        }

        /// <summary>
        /// Pure decision helper determining whether high-altitude sky-basin wind suppression
        /// should be active. Never suppresses ocean wind during open-sea DrakkarWars (Y ~ 30m).
        /// </summary>
        public static bool ShouldSuppressSkyWind(
            bool isMatchActive,
            FloodGameMode mode,
            float localPlayerY)
        {
            return isMatchActive &&
                   mode != FloodGameMode.DrakkarWars &&
                   localPlayerY >= SkyBasinWindSuppressMinY;
        }

        public static void UpdateAtmosphere(
            float dt,
            bool isMatchActive,
            FloodGameMode mode,
            FloodPhase phase,
            bool isSuddenTideOvertime,
            bool enabled)
        {
            if (GUIManager.IsHeadless())
            {
                return;
            }

            if (!isMatchActive || !enabled)
            {
                if (_indoorOverrideActive || _musicOverrideActive)
                {
                    Reset();
                }

                return;
            }

            // 1. Suppress high-altitude sky wind roar ONLY in Sky Basin matches (Y >= 5400m, never DrakkarWars).
            Player local = Player.m_localPlayer;
            bool shouldSuppressWind = local != null &&
                                      ShouldSuppressSkyWind(isMatchActive, mode, local.transform.position.y);

            if (shouldSuppressWind)
            {
                ApplyIndoorWindSuppression(true);
            }
            else if (_indoorOverrideActive)
            {
                ApplyIndoorWindSuppression(false);
            }

            // 2. Drive MusicMan cues for Sudden Tide Overtime ("combat") and DrakkarWars Fight ("sailing_ashlands" -> "sailing").
            string desiredTrack = ResolveDesiredMusicTrack(isMatchActive, mode, phase, isSuddenTideOvertime);
            if (!string.IsNullOrEmpty(desiredTrack))
            {
                MusicMan music = MusicMan.instance;
                if (music != null)
                {
                    string runtimeTrack = ResolveRuntimeTrackKey(music, desiredTrack);
                    if (!_musicOverrideActive || !string.Equals(_activeTrackKey, runtimeTrack, StringComparison.Ordinal))
                    {
                        _musicOverrideActive = true;
                        _activeTrackKey = runtimeTrack;
                        _musicRefreshAccum = 0f;
                        music.LocationMusic(runtimeTrack);
                        music.TriggerMusic(runtimeTrack);
                        if (string.Equals(runtimeTrack, CombatTrackKey, StringComparison.Ordinal))
                        {
                            music.ResetCombatTimer();
                        }
                    }
                    else
                    {
                        _musicRefreshAccum += dt > 0f ? dt : 0f;
                        if (_musicRefreshAccum >= MusicRefreshIntervalSec)
                        {
                            _musicRefreshAccum = 0f;
                            if (string.Equals(runtimeTrack, CombatTrackKey, StringComparison.Ordinal))
                            {
                                music.ResetCombatTimer();
                            }

                            music.TriggerMusic(runtimeTrack);
                        }
                    }
                }
            }
            else if (_musicOverrideActive)
            {
                ClearMusicOverride();
            }
        }

        public static void Reset()
        {
            if (GUIManager.IsHeadless())
            {
                _indoorOverrideActive = false;
                _priorIndoorState = false;
                _musicOverrideActive = false;
                _activeTrackKey = string.Empty;
                _musicRefreshAccum = 0f;
                return;
            }

            if (_indoorOverrideActive)
            {
                ApplyIndoorWindSuppression(false);
            }

            if (_musicOverrideActive)
            {
                ClearMusicOverride();
            }
        }

        private static string ResolveRuntimeTrackKey(MusicMan music, string desiredTrack)
        {
            if (string.Equals(desiredTrack, DrakkarAshlandsTrackKey, StringComparison.Ordinal))
            {
                return music.FindMusic(DrakkarAshlandsTrackKey) != null
                    ? DrakkarAshlandsTrackKey
                    : DrakkarFallbackTrackKey;
            }

            return desiredTrack;
        }

        private static void ApplyIndoorWindSuppression(bool suppress)
        {
            AudioMan audio = AudioMan.instance;

            if (suppress)
            {
                if (!_indoorOverrideActive && audio != null)
                {
                    _priorIndoorState = audio.m_indoor;
                }

                _indoorOverrideActive = true;
                if (audio == null || audio.m_indoor)
                {
                    return;
                }

                _isInternalAudioCall = true;
                try
                {
                    audio.SetIndoor(true);
                }
                finally
                {
                    _isInternalAudioCall = false;
                }

                return;
            }

            bool restoreIndoor = _priorIndoorState;
            _indoorOverrideActive = false;
            _priorIndoorState = false;

            if (audio == null)
            {
                return;
            }

            _isInternalAudioCall = true;
            try
            {
                audio.SetIndoor(restoreIndoor);
            }
            finally
            {
                _isInternalAudioCall = false;
            }
        }

        private static void ClearMusicOverride()
        {
            _musicOverrideActive = false;
            _activeTrackKey = string.Empty;
            _musicRefreshAccum = 0f;

            MusicMan music = MusicMan.instance;
            if (music == null)
            {
                return;
            }

            music.LocationMusic(string.Empty);
            music.Reset();
        }

        [HarmonyPatch(typeof(AudioMan), nameof(AudioMan.SetIndoor), new[] { typeof(bool) })]
        private static class AudioManSetIndoorPatch
        {
            private static void Prefix([HarmonyArgument(0)] ref bool indoor)
            {
                if (!_isInternalAudioCall && _indoorOverrideActive && !indoor)
                {
                    indoor = true;
                }
            }
        }
    }
}
