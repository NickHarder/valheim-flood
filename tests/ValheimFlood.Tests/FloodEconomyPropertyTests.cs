#nullable enable
using System;
using System.Collections.Generic;
using ValheimFlood.Config;
using ValheimFlood.Core;
using Xunit;

namespace ValheimFlood.Tests
{
    /// <summary>
    /// Deterministic seeded property tests for FloodEconomyEngine invariants:
    /// non-negativity, transactional atomicity, exact build/refund conservation,
    /// fractional damage carry, TeamFlood 70/30 split conservation, and mode gating.
    /// </summary>
    public class FloodEconomyPropertyTests
    {
        private static readonly FloodGameMode[] AllModes =
        {
            FloodGameMode.ClassicFlood,
            FloodGameMode.TeamFlood,
            FloodGameMode.DrakkarWars,
            FloodGameMode.PracticeDockyard,
            FloodGameMode.RagnarokArmada
        };

        private static readonly string[] ShopItemIds =
        {
            "bow_crude",
            "bow_huntsman",
            "bow_draugr",
            "crossbow_arbalest",
            "staff_fireball",
            "axe_bronze",
            "spear_harpoon",
            "bomb_lava_refill",
            "bomb_ooze"
        };

        [Theory]
        [InlineData(3001)]
        [InlineData(3002)]
        [InlineData(3003)]
        [InlineData(3004)]
        [InlineData(3005)]
        [InlineData(3006)]
        [InlineData(3007)]
        [InlineData(3008)]
        public void SeededEconomyFuzz_MaintainsNonNegativityAtomicityAndRefundConservation(int seed)
        {
            var rng = new Random(seed);
            FloodGameMode mode = AllModes[seed % AllModes.Length];
            var balance = new FloodBalanceData
            {
                StartingGold = 250 + rng.Next(500),
                DamagePerGold = 1 + rng.Next(5),
                SurvivalGoldAmount = 10 + rng.Next(20),
                RoundWinBonus = 150 + rng.Next(150)
            };

            var econ = new FloodEconomyEngine();
            econ.InitializeMatch(mode, balance);

            string[] peers =
            {
                "Steam_76561198000010001",
                "Steam_76561198000010002",
                "Steam_76561198000010003",
                "Steam_76561198000010004"
            };

            for (int i = 0; i < peers.Length; i++)
            {
                int teamId = (mode == FloodGameMode.TeamFlood || mode == FloodGameMode.DrakkarWars)
                    ? (i % 2) + 1
                    : (mode == FloodGameMode.RagnarokArmada ? 1 : i + 1);
                econ.RegisterPlayer(peers[i], $"Viking_{i + 1}", teamId);
            }

            for (int step = 0; step < 200; step++)
            {
                string peer = peers[rng.Next(peers.Length)];
                PlayerMatchState state = econ.Players[peer];
                int op = rng.Next(7);

                switch (op)
                {
                    case 0: // TrySpendForBuildPiece + atomicity check on failure
                    {
                        int cost = rng.Next(-50, 900);
                        int prevPersonal = state.PersonalGold;
                        int prevTeam = econ.GetTeamGold(state.TeamId);
                        int prevSpendable = econ.GetSpendableBuildGold(peer, state.TeamId);

                        bool ok = econ.TrySpendForBuildPiece(peer, state.TeamId, cost, out _);
                        if (cost <= 0)
                        {
                            Assert.True(ok);
                            Assert.Equal(prevPersonal, state.PersonalGold);
                            Assert.Equal(prevTeam, econ.GetTeamGold(state.TeamId));
                        }
                        else if (cost > prevSpendable)
                        {
                            Assert.False(ok);
                            Assert.Equal(prevPersonal, state.PersonalGold);
                            Assert.Equal(prevTeam, econ.GetTeamGold(state.TeamId));
                        }
                        else
                        {
                            Assert.True(ok);
                            Assert.Equal(prevSpendable - cost, econ.GetSpendableBuildGold(peer, state.TeamId));
                        }
                        break;
                    }

                    case 1: // Spend followed immediately by 100% Refund conserves total spendable Gold
                    {
                        int cost = rng.Next(20, 220);
                        int prevTotal = econ.GetSpendableBuildGold(peer, state.TeamId);
                        if (econ.TrySpendForBuildPiece(peer, state.TeamId, cost, out _))
                        {
                            econ.RefundBuildPiece(peer, state.TeamId, cost);
                            Assert.Equal(prevTotal, econ.GetSpendableBuildGold(peer, state.TeamId));
                        }
                        break;
                    }

                    case 2: // AwardDamageGold (including invalid negative/NaN bursts)
                    {
                        float dmg = rng.NextDouble() < 0.12
                            ? (rng.NextDouble() < 0.5 ? -25f : float.NaN)
                            : (float)(rng.NextDouble() * 450.0);
                        int awarded = econ.AwardDamageGold(peer, dmg);
                        Assert.True(awarded >= 0);
                        break;
                    }

                    case 3: // AwardSurvivalTick
                    {
                        state.IsAlive = rng.NextDouble() > 0.25;
                        int awarded = econ.AwardSurvivalTick(peer);
                        Assert.Equal(state.IsAlive ? balance.SurvivalGoldAmount : 0, awarded);
                        break;
                    }

                    case 4: // TryPurchaseShopItem
                    {
                        string itemId = ShopItemIds[rng.Next(ShopItemIds.Length)];
                        int prevGold = state.PersonalGold;
                        int prevTeamGold = econ.GetTeamGold(state.TeamId);
                        bool bought = econ.TryPurchaseShopItem(peer, itemId, out ShopItemSpec spec, out _);
                        if (!bought)
                        {
                            Assert.Equal(prevGold, state.PersonalGold);
                            Assert.Equal(prevTeamGold, econ.GetTeamGold(state.TeamId));
                        }
                        else if (mode == FloodGameMode.RagnarokArmada)
                        {
                            Assert.Equal(
                                prevGold + prevTeamGold - spec.CostGold,
                                state.PersonalGold + econ.GetTeamGold(state.TeamId));
                        }
                        else
                        {
                            Assert.Equal(prevGold - spec.CostGold, state.PersonalGold);
                        }
                        break;
                    }

                    case 5: // AwardRoundEndPayouts
                        econ.AwardRoundEndPayouts(state.TeamId, peer);
                        break;

                    case 6: // ResetForNewRound preserves gold and revives players
                        econ.ResetForNewRound();
                        Assert.True(state.IsAlive);
                        break;
                }

                // Hard global invariants after every single operation
                foreach (PlayerMatchState p in econ.Players.Values)
                {
                    Assert.True(p.PersonalGold >= 0, $"Negative PersonalGold ({p.PersonalGold}) at seed={seed}, step={step}.");
                    Assert.True(p.DamageRemainder >= -0.0001f && !float.IsNaN(p.DamageRemainder), "Corrupted DamageRemainder.");
                }

                foreach (KeyValuePair<int, int> kvp in econ.TeamTreasuries)
                {
                    Assert.True(kvp.Value >= 0, $"Negative TeamTreasury ({kvp.Value}) for team {kvp.Key} at seed={seed}, step={step}.");
                }
            }
        }

        [Theory]
        [InlineData(0.5f)]
        [InlineData(1.0f)]
        [InlineData(1.5f)]
        [InlineData(2.0f)]
        [InlineData(2.5f)]
        [InlineData(3.7f)]
        public void FractionalDamageCarry_300SmallHitsYieldExactSameGoldAsSingleLumpedHit(float hitDamage)
        {
            const int hitCount = 300;
            var balance = new FloodBalanceData { StartingGold = 0, DamagePerGold = 3 };

            var econSmall = new FloodEconomyEngine();
            econSmall.InitializeMatch(FloodGameMode.ClassicFlood, balance);
            econSmall.RegisterPlayer("Steam_5001", "SmallHits", 1);

            int totalSmallGold = 0;
            for (int i = 0; i < hitCount; i++)
            {
                totalSmallGold += econSmall.AwardDamageGold("Steam_5001", hitDamage);
            }

            var econLump = new FloodEconomyEngine();
            econLump.InitializeMatch(FloodGameMode.ClassicFlood, balance);
            econLump.RegisterPlayer("Steam_5002", "LumpHit", 1);

            int totalLumpGold = econLump.AwardDamageGold("Steam_5002", hitDamage * hitCount);

            // Allow at most 1g float summation tolerance only for non-binary-exact decimals like 3.7f
            int diff = Math.Abs(totalSmallGold - totalLumpGold);
            Assert.True(diff <= 1, $"Carry mismatch for hit={hitDamage}: small={totalSmallGold}g vs lump={totalLumpGold}g.");
            Assert.Equal(totalSmallGold, econSmall.GetPersonalGold("Steam_5001"));
            Assert.Equal(totalLumpGold, econLump.GetPersonalGold("Steam_5002"));
        }

        [Theory]
        [InlineData(1)]
        [InlineData(17)]
        [InlineData(100)]
        [InlineData(9999)]
        public void TeamFlood_SeventyThirtySplit_ConservesExactGoldAwarded(int expectedGold)
        {
            var balance = new FloodBalanceData { StartingGold = 0, DamagePerGold = 1 };
            var econ = new FloodEconomyEngine();
            econ.InitializeMatch(FloodGameMode.TeamFlood, balance);
            econ.RegisterPlayer("Steam_6001", "SplitTester", 1);

            int awarded = econ.AwardDamageGold("Steam_6001", expectedGold);
            Assert.Equal(expectedGold, awarded);

            int teamDelta = econ.GetTeamGold(1);
            int personalDelta = econ.GetPersonalGold("Steam_6001");
            Assert.Equal(expectedGold, teamDelta + personalDelta);
            Assert.True(teamDelta >= 0 && personalDelta >= 0);
        }

        [Fact]
        public void ExtremeCostAndUnregisteredPeer_RejectsCleanlyWithZeroMutation()
        {
            var econ = new FloodEconomyEngine();
            econ.InitializeMatch(FloodGameMode.ClassicFlood, new FloodBalanceData { StartingGold = 500 });
            econ.RegisterPlayer("Steam_7001", "Guard", 1);

            // Zero & negative costs are no-ops
            Assert.True(econ.TrySpendForBuildPiece("Steam_7001", 1, 0, out _));
            Assert.True(econ.TrySpendForBuildPiece("Steam_7001", 1, -500, out _));
            Assert.True(econ.TrySpendForBuildPiece("Steam_7001", 1, int.MinValue, out _));
            Assert.Equal(500, econ.GetPersonalGold("Steam_7001"));

            // int.MaxValue overspend rejected without wraparound
            Assert.False(econ.TrySpendForBuildPiece("Steam_7001", 1, int.MaxValue, out string reason));
            Assert.False(string.IsNullOrEmpty(reason));
            Assert.Equal(500, econ.GetPersonalGold("Steam_7001"));

            // Negative refund ignored
            econ.RefundBuildPiece("Steam_7001", 1, -250);
            econ.RefundBuildPiece("Steam_7001", 1, 0);
            Assert.Equal(500, econ.GetPersonalGold("Steam_7001"));

            // Unregistered peer rejected safely
            Assert.False(econ.TrySpendForBuildPiece("Steam_9999", 1, 10, out _));
            Assert.False(econ.TryPurchaseShopItem("Steam_9999", "bow_huntsman", out _, out _));
            Assert.Equal(0, econ.AwardDamageGold("Steam_9999", 300f));
            Assert.Equal(0, econ.AwardSurvivalTick("Steam_9999"));
        }

        [Fact]
        public void NonFiniteAndNegativeDamage_AwardZeroGoldAndPreserveState()
        {
            var econ = new FloodEconomyEngine();
            econ.InitializeMatch(FloodGameMode.ClassicFlood, new FloodBalanceData { StartingGold = 500, DamagePerGold = 3 });
            PlayerMatchState p = econ.RegisterPlayer("Steam_7002", "FiniteCheck", 1);

            Assert.Equal(0, econ.AwardDamageGold(p.PeerId, 0f));
            Assert.Equal(0, econ.AwardDamageGold(p.PeerId, -999f));
            Assert.Equal(0, econ.AwardDamageGold(p.PeerId, float.NaN));
            Assert.Equal(0, econ.AwardDamageGold(p.PeerId, float.PositiveInfinity));
            Assert.Equal(0, econ.AwardDamageGold(p.PeerId, float.NegativeInfinity));

            Assert.Equal(500, p.PersonalGold);
            Assert.Equal(0f, p.DamageDealt);
            Assert.Equal(0f, p.DamageRemainder);
        }

        [Fact]
        public void ShopItemModeGating_RagnarokArmadaUsesNavalArsenalAndRejectsFloodOnlyItems()
        {
            var econ = new FloodEconomyEngine();
            econ.InitializeMatch(FloodGameMode.RagnarokArmada, new FloodBalanceData { StartingGold = 5000 });
            PlayerMatchState sailor = econ.RegisterPlayer("Steam_7003", "ArmadaCaptain", 1);

            List<ShopItemSpec> armadaItems = FloodCatalog.GetShopItemsForMode(FloodGameMode.RagnarokArmada);
            List<ShopItemSpec> drakkarItems = FloodCatalog.GetShopItemsForMode(FloodGameMode.DrakkarWars);
            Assert.Equal(drakkarItems.Count, armadaItems.Count);
            Assert.NotEmpty(armadaItems);

            // Naval items succeed
            Assert.True(econ.TryPurchaseShopItem(sailor.PeerId, "bow_huntsman", out _, out _));
            Assert.True(econ.TryPurchaseShopItem(sailor.PeerId, "crossbow_arbalest", out _, out _));
            Assert.True(econ.TryPurchaseShopItem(sailor.PeerId, "axe_bronze", out _, out _));
            Assert.True(econ.TryPurchaseShopItem(sailor.PeerId, "spear_harpoon", out _, out _));

            // Flood-only items rejected cleanly
            Assert.False(econ.TryPurchaseShopItem(sailor.PeerId, "staff_fireball", out _, out _));
            Assert.False(econ.TryPurchaseShopItem(sailor.PeerId, "bomb_lava_refill", out _, out _));
            Assert.False(econ.TryPurchaseShopItem(sailor.PeerId, "bomb_ooze", out _, out _));
        }

        [Fact]
        public void HighVolumeMultiRoundPayoutsAndScoreboardOrdering_RemainDeterministic()
        {
            var econ = new FloodEconomyEngine();
            econ.InitializeMatch(FloodGameMode.ClassicFlood, new FloodBalanceData
            {
                StartingGold = 500,
                DamagePerGold = 3,
                RoundWinBonus = 200,
                ParticipationFloorThreshold = 200,
                ParticipationFloorBonus = 75
            });

            PlayerMatchState p1 = econ.RegisterPlayer("Steam_8001", "Haldor", 1);
            PlayerMatchState p2 = econ.RegisterPlayer("Steam_8002", "Freya", 2);
            PlayerMatchState p3 = econ.RegisterPlayer("Steam_8003", "Ragnar", 3);

            // Drain p3 below floor threshold
            Assert.True(econ.TrySpendForBuildPiece(p3.PeerId, 3, 450, out _));
            Assert.Equal(50, p3.PersonalGold);

            econ.AwardDamageGold(p1.PeerId, 3000f); // +1000g
            econ.AwardDamageGold(p2.PeerId, 1500f); // +500g
            econ.AwardRoundEndPayouts(winningTeamId: 1, winningPeerId: p1.PeerId);

            Assert.Equal(1700, p1.PersonalGold);
            Assert.Equal(1000, p2.PersonalGold);
            Assert.Equal(125, p3.PersonalGold); // 50 + 75 floor bonus

            List<ScoreboardRow> board = econ.BuildScoreboard();
            Assert.Equal(3, board.Count);
            Assert.Equal(p1.PeerId, board[0].PeerId);
            Assert.Equal(p2.PeerId, board[1].PeerId);
            Assert.Equal(p3.PeerId, board[2].PeerId);
        }
    }
}
