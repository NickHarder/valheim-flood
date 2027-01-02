#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using ValheimFlood.Core;
using Xunit;

namespace ValheimFlood.Tests
{
    /// <summary>
    /// Deterministic unit &amp; progression suite for RagnarokArmadaDirector:
    /// 5-wave escalation, verified Valheim 1.0 creature prefabs, bounties, hazards,
    /// dynamic crew-size scaling, co-op victory, flagship-sink &amp; crew-wipe defeats,
    /// and PartyHubBridge co-op payload emission.
    /// </summary>
    public class RagnarokArmadaTests
    {
        private static readonly HashSet<string> VerifiedValheim10ArmadaPrefabs = new HashSet<string>(StringComparer.Ordinal)
        {
            "Serpent",
            "Skeleton",
            "Draugr",
            "Draugr_Ranged",
            "BonemawSerpent",
            "Charred_Archer",
            "Charred_Melee",
            "Gjall",
            "FallenValkyrie"
        };

        [Theory]
        [InlineData(1, 150, 75, 2, (byte)0)]
        [InlineData(2, 200, 100, 0, ArmadaWaveSyncData.HazardSquall)]
        [InlineData(3, 250, 125, 0, (byte)0)]
        [InlineData(4, 300, 150, 0, ArmadaWaveSyncData.HazardMaelstrom)]
        [InlineData(5, 400, 200, 0, (byte)(ArmadaWaveSyncData.HazardLeviathan | ArmadaWaveSyncData.HazardSquall))]
        public void BuildWaveSpec_HasExactBountiesHazardsAndVerifiedValheim10Prefabs(
            int waveNumber,
            int expectedTeamBounty,
            int expectedPersonalBounty,
            int expectedFlotsam,
            byte expectedHazardMask)
        {
            ArmadaWaveSpec spec = RagnarokArmadaDirector.BuildWaveSpec(waveNumber, crewSize: 4);

            Assert.Equal(waveNumber, spec.WaveNumber);
            Assert.False(string.IsNullOrWhiteSpace(spec.Title));
            Assert.Equal(expectedTeamBounty, spec.TeamGoldBounty);
            Assert.Equal(expectedPersonalBounty, spec.PersonalGoldBounty);
            Assert.Equal(expectedFlotsam, spec.FlotsamCrateCount);
            Assert.Equal(expectedHazardMask, spec.HazardBitmask);
            Assert.NotEmpty(spec.Spawns);
            Assert.True(spec.TotalEnemyCount > 0);

            foreach (ArmadaSpawnEntry spawn in spec.Spawns)
            {
                Assert.True(spawn.Count > 0);
                Assert.Contains(spawn.PrefabName, VerifiedValheim10ArmadaPrefabs);
            }
        }

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(4)]
        [InlineData(6)]
        [InlineData(8)]
        [InlineData(16)]
        public void BuildWaveSpec_DynamicCrewScaling_RespectsCapsAndPositiveCounts(int crewSize)
        {
            ArmadaWaveSpec w1 = RagnarokArmadaDirector.BuildWaveSpec(1, crewSize);
            ArmadaWaveSpec w2 = RagnarokArmadaDirector.BuildWaveSpec(2, crewSize);
            ArmadaWaveSpec w3 = RagnarokArmadaDirector.BuildWaveSpec(3, crewSize);
            ArmadaWaveSpec w4 = RagnarokArmadaDirector.BuildWaveSpec(4, crewSize);
            ArmadaWaveSpec w5 = RagnarokArmadaDirector.BuildWaveSpec(5, crewSize);

            int serpents = w1.Spawns.Single(s => s.PrefabName == "Serpent").Count;
            Assert.InRange(serpents, 2, 5);

            int draugr = w2.Spawns.Single(s => s.PrefabName == "Draugr").Count;
            int draugrRanged = w2.Spawns.Single(s => s.PrefabName == "Draugr_Ranged").Count;
            Assert.InRange(draugr, 4, 8);
            Assert.InRange(draugrRanged, 2, 5);

            Assert.Equal(1, w3.Spawns.Single(s => s.PrefabName == "BonemawSerpent").Count);
            Assert.InRange(w3.Spawns.Single(s => s.PrefabName == "Charred_Archer").Count, 2, 4);
            Assert.InRange(w3.Spawns.Single(s => s.PrefabName == "Charred_Melee").Count, 2, 5);

            int gjalls = w4.Spawns.Single(s => s.PrefabName == "Gjall").Count;
            Assert.Equal(crewSize >= 6 ? 3 : 2, gjalls);

            int valkyries = w5.Spawns.Single(s => s.PrefabName == "FallenValkyrie").Count;
            Assert.Equal(crewSize >= 6 ? 2 : 1, valkyries);
        }

        [Fact]
        public void FullFiveWaveCampaign_ClearingAllWaves_PaysEscalatingBountiesAndTriggersCoopVictory()
        {
            var director = new RagnarokArmadaDirector();
            director.StartMatch(crewSize: 4, prepDurationSec: 10f, intermissionDurationSec: 5f, wave5SurviveCountsAsWin: true);
            Assert.Equal(ArmadaPhase.Prep, director.Phase);
            Assert.False(director.IsFinished);

            // Tick through Prep -> Wave 1 starts
            ArmadaTickResult start1 = director.Tick(10.5f, flagshipSunk: false, allHumansDead: false);
            Assert.True(start1.WaveStarted);
            Assert.Equal(1, director.CurrentWave);
            Assert.Equal(ArmadaPhase.WaveActive, director.Phase);

            int cumulativeTeamBounty = 0;
            int cumulativePersonalBounty = 0;
            int expectedKills = 0;

            for (int wave = 1; wave <= RagnarokArmadaDirector.TotalWaves; wave++)
            {
                Assert.Equal(wave, director.CurrentWave);
                Assert.Equal(ArmadaPhase.WaveActive, director.Phase);
                int enemies = director.ActiveEnemiesRemaining;
                Assert.True(enemies > 0);

                // Kill all but last enemy: wave must remain active
                if (enemies > 1)
                {
                    ArmadaTickResult partial = director.RecordEnemyKilled(enemies - 1);
                    Assert.False(partial.WaveCleared);
                    Assert.Equal(1, director.ActiveEnemiesRemaining);
                }

                // Kill final enemy -> clears wave
                ArmadaTickResult clear = director.RecordEnemyKilled(1);
                expectedKills += enemies;
                Assert.True(clear.WaveCleared);
                Assert.Equal(wave, clear.ClearedWaveNumber);
                cumulativeTeamBounty += clear.ClearedTeamBounty;
                cumulativePersonalBounty += clear.ClearedPersonalBounty;

                if (wave < RagnarokArmadaDirector.TotalWaves)
                {
                    Assert.Equal(ArmadaPhase.WaveIntermission, director.Phase);
                    Assert.False(clear.TriggeredVictory);

                    // Advance intermission -> next wave starts
                    ArmadaTickResult next = director.Tick(5.5f, flagshipSunk: false, allHumansDead: false);
                    Assert.True(next.WaveStarted);
                    Assert.Equal(wave + 1, director.CurrentWave);
                }
                else
                {
                    Assert.True(clear.TriggeredVictory);
                    Assert.Equal(ArmadaPhase.Victory, director.Phase);
                    Assert.True(director.IsFinished);
                    Assert.Equal(5, director.WavesCleared);
                    Assert.False(string.IsNullOrWhiteSpace(clear.OutcomeBanner));
                }
            }

            Assert.Equal(expectedKills, director.TotalKills);
            Assert.Equal(150 + 200 + 250 + 300 + 400, cumulativeTeamBounty);
            Assert.Equal(75 + 100 + 125 + 150 + 200, cumulativePersonalBounty);
        }

        [Fact]
        public void SkipPrep_ImmediatelyLaunchesWave1AndIsNoOpOnceActive()
        {
            var director = new RagnarokArmadaDirector();
            director.StartMatch(crewSize: 2, prepDurationSec: 18f);

            ArmadaTickResult skipped = director.SkipPrep();
            Assert.True(skipped.WaveStarted);
            Assert.Equal(1, director.CurrentWave);
            Assert.Equal(ArmadaPhase.WaveActive, director.Phase);

            // Second SkipPrep during active wave is a clean no-op
            ArmadaTickResult noop = director.SkipPrep();
            Assert.False(noop.WaveStarted);
            Assert.Equal(1, director.CurrentWave);
        }

        [Fact]
        public void FlagshipSunk_TriggersImmediateDefeatAndHaltsFurtherTicks()
        {
            var director = new RagnarokArmadaDirector();
            director.StartMatch(crewSize: 3);
            director.SkipPrep();

            ArmadaTickResult sunk = director.Tick(0.25f, flagshipSunk: true, allHumansDead: false);
            Assert.True(sunk.TriggeredDefeat);
            Assert.False(sunk.TriggeredVictory);
            Assert.Equal(ArmadaPhase.Defeat, director.Phase);
            Assert.True(director.IsFinished);
            Assert.Contains("sank", sunk.OutcomeBanner, StringComparison.OrdinalIgnoreCase);

            // Subsequent ticks/kills after defeat are no-ops
            ArmadaTickResult post = director.RecordEnemyKilled(10);
            Assert.False(post.WaveCleared);
            Assert.False(post.TriggeredVictory);
            Assert.Equal(ArmadaPhase.Defeat, director.Phase);
        }

        [Fact]
        public void AllCrewEliminated_TriggersImmediateTeamWipeDefeat()
        {
            var director = new RagnarokArmadaDirector();
            director.StartMatch(crewSize: 4);
            director.SkipPrep();

            ArmadaTickResult wipe = director.Tick(0.25f, flagshipSunk: false, allHumansDead: true);
            Assert.True(wipe.TriggeredDefeat);
            Assert.Equal(ArmadaPhase.Defeat, director.Phase);
            Assert.True(director.IsFinished);
            Assert.Contains("fell", wipe.OutcomeBanner, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void Wave5TimerExpiry_RespectsWave5SurviveCountsAsWinFlag()
        {
            // Case 1: Wave5SurviveCountsAsWin = true -> surviving 90s triggers co-op Victory
            var surviveWin = new RagnarokArmadaDirector();
            surviveWin.StartMatch(crewSize: 2, prepDurationSec: 5f, intermissionDurationSec: 3f, wave5SurviveCountsAsWin: true);
            AdvanceToWave5(surviveWin);

            ArmadaTickResult resWin = surviveWin.Tick(95f, flagshipSunk: false, allHumansDead: false);
            Assert.True(resWin.TriggeredVictory);
            Assert.Equal(ArmadaPhase.Victory, surviveWin.Phase);

            // Case 2: Wave5SurviveCountsAsWin = false -> must kill bosses even after timer hits 0
            var bossKillOnly = new RagnarokArmadaDirector();
            bossKillOnly.StartMatch(crewSize: 2, prepDurationSec: 5f, intermissionDurationSec: 3f, wave5SurviveCountsAsWin: false);
            AdvanceToWave5(bossKillOnly);

            ArmadaTickResult resHold = bossKillOnly.Tick(95f, flagshipSunk: false, allHumansDead: false);
            Assert.False(resHold.TriggeredVictory);
            Assert.Equal(ArmadaPhase.WaveActive, bossKillOnly.Phase);
            Assert.Equal(0f, bossKillOnly.StateRemainingSec);

            // Killing remaining Wave 5 bosses completes Victory
            ArmadaTickResult resClear = bossKillOnly.RecordEnemyKilled(bossKillOnly.ActiveEnemiesRemaining);
            Assert.True(resClear.TriggeredVictory);
            Assert.Equal(ArmadaPhase.Victory, bossKillOnly.Phase);
        }

        [Fact]
        public void SyncLiveEnemyCount_AndBuildSyncData_TrackKillsRepairsAndClampHullPct()
        {
            var director = new RagnarokArmadaDirector();
            director.StartMatch(crewSize: 4);
            director.SkipPrep();
            director.ReportSpawnedEnemyCount(4);

            director.RecordRepairCompleted();
            director.RecordRepairCompleted();
            Assert.Equal(2, director.TotalRepairs);

            ArmadaTickResult sync1 = director.SyncLiveEnemyCount(2);
            Assert.False(sync1.WaveCleared);
            Assert.Equal(2, director.TotalKills);
            Assert.Equal(2, director.ActiveEnemiesRemaining);

            ArmadaWaveSyncData snap = director.BuildSyncData(flagshipHullPct: 1.45f);
            Assert.Equal(1, snap.WaveNumber);
            Assert.Equal(5, snap.TotalWaves);
            Assert.Equal(2, snap.EnemiesRemaining);
            Assert.Equal(2, snap.TotalKills);
            Assert.Equal(2, snap.TotalRepairs);
            Assert.Equal(1.0f, snap.FlagshipHullPct, precision: 3);
            Assert.False(snap.IsIntermission);

            ArmadaWaveSyncData nanSnap = director.BuildSyncData(flagshipHullPct: float.NaN);
            Assert.Equal(1.0f, nanSnap.FlagshipHullPct, precision: 3);

            ArmadaTickResult syncClear = director.SyncLiveEnemyCount(0);
            Assert.True(syncClear.WaveCleared);
            Assert.Equal(4, director.TotalKills);
            Assert.Equal(ArmadaPhase.WaveIntermission, director.Phase);
        }

        [Fact]
        public void PartyHubBridge_EmitsRagnarokArmadaSubModeAndHumanOnlyCoopPlayers()
        {
            var p1 = PartyHubBridge.BuildPlayerEntry(
                "76561198000011111",
                "Captain Erik",
                wonRound: true,
                placement: 1,
                rawScore: 2450f,
                isMvp: true,
                mvpTitle: "Kraken Slayer");
            var p2 = PartyHubBridge.BuildPlayerEntry(
                "Steam_76561198000022222",
                "Shipwright Astrid",
                wonRound: true,
                placement: 1,
                rawScore: 1980f,
                isMvp: false,
                mvpTitle: "Master Shipwright");

            IDictionary<string, object> payload = PartyHubBridge.BuildRoundCompletedPayload(
                FloodGameMode.RagnarokArmada.ToString(),
                FloodShipClass.Drakkar.ToString(),
                roundIndex: 1,
                targetRounds: 1,
                isLegComplete: true,
                players: new List<IDictionary<string, object>> { p1, p2 });

            Assert.Equal("Flood", payload["ModId"]);
            Assert.Equal("RagnarokArmada", payload["SubMode"]);
            Assert.Equal("Drakkar", payload["Arena"]);
            var list = payload["Players"] as IList<IDictionary<string, object>>;
            Assert.NotNull(list);
            Assert.Equal(2, list!.Count);
            Assert.All(list, row => Assert.True((bool)row["WonRound"]));
            Assert.Equal("Steam_76561198000011111", list[0]["SteamId"]);
        }

        private static void AdvanceToWave5(RagnarokArmadaDirector director)
        {
            director.SkipPrep();
            for (int w = 1; w <= 4; w++)
            {
                director.RecordEnemyKilled(director.ActiveEnemiesRemaining);
                director.Tick(10f, flagshipSunk: false, allHumansDead: false);
            }

            Assert.Equal(5, director.CurrentWave);
            Assert.Equal(ArmadaPhase.WaveActive, director.Phase);
        }
    }
}
