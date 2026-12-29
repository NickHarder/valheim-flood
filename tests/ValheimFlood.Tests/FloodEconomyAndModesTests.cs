#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using ValheimFlood.Config;
using ValheimFlood.Core;
using Xunit;

namespace ValheimFlood.Tests
{
    public class FloodEconomyAndModesTests
    {
        [Fact]
        public void Economy_StartingGold_DamageRemainderCarry_Survival_WinBonus_AndFloor()
        {
            var econ = new FloodEconomyEngine();
            econ.InitializeMatch(FloodGameMode.ClassicFlood, new FloodBalanceData());

            PlayerMatchState p1 = econ.RegisterPlayer("76561198000000001", "Bjorn", teamId: 1);
            PlayerMatchState p2 = econ.RegisterPlayer("Steam_76561198000000002", "Astrid", teamId: 2);

            Assert.Equal("Steam_76561198000000001", p1.PeerId);
            Assert.Equal(500, p1.PersonalGold);
            Assert.Equal(500, p2.PersonalGold);

            // Fractional damage carry (+1g per 3 dmg): 1 + 1 + 1 = 3 -> 1g; then 2.5 + 2.5 + 1.0 = 6 -> 2g
            Assert.Equal(0, econ.AwardDamageGold("76561198000000001", 1.0f));
            Assert.Equal(0, econ.AwardDamageGold("Steam_76561198000000001", 1.0f));
            Assert.Equal(1, econ.AwardDamageGold("76561198000000001", 1.0f));
            Assert.Equal(0, econ.AwardDamageGold("76561198000000001", 2.5f));
            Assert.Equal(1, econ.AwardDamageGold("76561198000000001", 2.5f)); // total rem 5.0 -> 1g, rem 2.0
            Assert.Equal(1, econ.AwardDamageGold("76561198000000001", 1.0f)); // total rem 3.0 -> 1g, rem 0.0
            Assert.Equal(503, econ.GetPersonalGold(p1.PeerId));
            Assert.Equal(9.0f, p1.DamageDealt, precision: 3);

            // Survival ticks (+15g alive, 0g dead)
            Assert.Equal(15, econ.AwardSurvivalTick(p1.PeerId));
            Assert.Equal(518, econ.GetPersonalGold(p1.PeerId));

            p2.IsAlive = false;
            Assert.Equal(0, econ.AwardSurvivalTick(p2.PeerId));

            // Drain p2 below participation floor (< 200g)
            Assert.True(econ.TrySpendForBuildPiece(p2.PeerId, teamId: 2, costGold: 400, out _));
            Assert.Equal(100, p2.PersonalGold);

            // Round end payouts: p1 wins (+200g), p2 gets participation floor (+75g)
            econ.AwardRoundEndPayouts(winningTeamId: 1, winningPeerId: p1.PeerId);
            Assert.Equal(718, p1.PersonalGold);
            Assert.Equal(1, p1.RoundsWon);
            Assert.Equal(175, p2.PersonalGold);
            Assert.Equal(0, p2.RoundsWon);
        }

        [Fact]
        public void Economy_TeamFlood_7030Split_TreasurySpend_AndBuildRefund()
        {
            var econ = new FloodEconomyEngine();
            econ.InitializeMatch(FloodGameMode.TeamFlood, new FloodBalanceData());

            PlayerMatchState p1 = econ.RegisterPlayer("Steam_1001", "Erik", teamId: 1);
            PlayerMatchState p2 = econ.RegisterPlayer("Steam_1002", "Freya", teamId: 1);

            // 300 damage => 100g earned => 70g Team Treasury, 30g Erik Personal
            int gold = econ.AwardDamageGold(p1.PeerId, 300f);
            Assert.Equal(100, gold);
            Assert.Equal(70, econ.GetTeamGold(1));
            Assert.Equal(530, econ.GetPersonalGold(p1.PeerId));
            Assert.Equal(500, econ.GetPersonalGold(p2.PeerId));

            // Freya spends 100g on a raft piece: drains 70g from Team Treasury + 30g from Freya's personal gold
            Assert.True(econ.TrySpendForBuildPiece(p2.PeerId, teamId: 1, costGold: 100, out _));
            Assert.Equal(0, econ.GetTeamGold(1));
            Assert.Equal(470, econ.GetPersonalGold(p2.PeerId));

            // Build-phase dismantle 100% refund goes back to Team Treasury in TeamFlood
            econ.RefundBuildPiece(p2.PeerId, teamId: 1, costGold: 100);
            Assert.Equal(100, econ.GetTeamGold(1));

            // Overspending fails cleanly without mutating balances
            Assert.False(econ.TrySpendForBuildPiece(p2.PeerId, teamId: 1, costGold: 1000, out string reason));
            Assert.False(string.IsNullOrEmpty(reason));
            Assert.Equal(100, econ.GetTeamGold(1));
            Assert.Equal(470, econ.GetPersonalGold(p2.PeerId));
        }

        [Fact]
        public void Economy_ClassicFlood_DismantleRefund_AndShopUnlocks()
        {
            var econ = new FloodEconomyEngine();
            econ.InitializeMatch(FloodGameMode.ClassicFlood, new FloodBalanceData());
            PlayerMatchState p = econ.RegisterPlayer("Steam_2001", "Sigurd", teamId: 1);

            // Build spend & 100% dismantle refund in ClassicFlood
            Assert.True(econ.TrySpendForBuildPiece(p.PeerId, 1, 140, out _));
            Assert.Equal(360, p.PersonalGold);
            econ.RefundBuildPiece(p.PeerId, 1, 140);
            Assert.Equal(500, p.PersonalGold);

            // Buy Huntsman Bow (220g) -> succeeds, duplicate purchase rejected
            Assert.True(econ.TryPurchaseShopItem(p.PeerId, "bow_huntsman", out ShopItemSpec bow, out _));
            Assert.Equal("BowHuntsman", bow.PrefabName);
            Assert.Equal(280, p.PersonalGold);
            Assert.Contains("bow_huntsman", p.UnlockedShopItems);

            Assert.False(econ.TryPurchaseShopItem(p.PeerId, "bow_huntsman", out _, out _));

            // Buy consumable Basalt Bomb Refill (150g) -> increments charges
            Assert.Equal(1, p.BasaltBombCharges);
            Assert.True(econ.TryPurchaseShopItem(p.PeerId, "bomb_lava_refill", out _, out _));
            Assert.Equal(2, p.BasaltBombCharges);
            Assert.Equal(130, p.PersonalGold);

            // Cannot afford Arbalest (520g)
            Assert.False(econ.TryPurchaseShopItem(p.PeerId, "crossbow_arbalest", out _, out _));
            Assert.Equal(130, p.PersonalGold);

            // Mode gating in DrakkarWars rejects Flood-only StaffFireball / BombLava
            econ.InitializeMatch(FloodGameMode.DrakkarWars, new FloodBalanceData { StartingGold = 2000 });
            PlayerMatchState sailor = econ.RegisterPlayer("Steam_2002", "Ragnar", teamId: 1);
            Assert.False(econ.TryPurchaseShopItem(sailor.PeerId, "staff_fireball", out _, out _));
            Assert.False(econ.TryPurchaseShopItem(sailor.PeerId, "bomb_lava_refill", out _, out _));
            Assert.True(econ.TryPurchaseShopItem(sailor.PeerId, "spear_harpoon", out _, out _));
        }

        [Fact]
        public void ShipZoneState_MastSpeedCaps_RudderMultipliers_PowderKeg_AndPlankRepair()
        {
            ShipZoneState drakkar = ShipZoneState.CreateDefault(teamId: 1, FloodShipClass.Drakkar);
            Assert.Equal(2500f, drakkar.HullHp);
            Assert.Equal(2, drakkar.GetMaxAllowedSpeedStage()); // Full
            Assert.Equal(1.0f, drakkar.GetRudderMultiplier());

            // Destroy Mast Stage 1 (600 HP) -> Half speed (1)
            drakkar.ApplyZoneDamage(FloodShipZone.Mast, 600f, out _, out bool sunk1);
            Assert.False(sunk1);
            Assert.Equal(1, drakkar.MastStagesRemaining);
            Assert.Equal(1, drakkar.GetMaxAllowedSpeedStage());

            // Destroy Mast Stage 2 (600 HP) -> Slow speed (0)
            drakkar.ApplyZoneDamage(FloodShipZone.Mast, 600f, out _, out _);
            Assert.Equal(0, drakkar.MastStagesRemaining);
            Assert.Equal(0, drakkar.GetMaxAllowedSpeedStage());

            // Rudder below 50% (450 -> 200 HP) -> 0.5x; at 0% -> 0.25x
            drakkar.ApplyZoneDamage(FloodShipZone.Rudder, 250f, out _, out _);
            Assert.Equal(0.50f, drakkar.GetRudderMultiplier());
            drakkar.ApplyZoneDamage(FloodShipZone.Rudder, 200f, out _, out _);
            Assert.Equal(0.25f, drakkar.GetRudderMultiplier());

            // Powder Keg sabotage detonation: -40% Max Hull HP (-1000 HP on Drakkar: 2500 -> 1500)
            float kegApplied = drakkar.ApplyZoneDamage(FloodShipZone.PowderKeg, 200f, out bool kegBoom, out bool sunkKeg);
            Assert.True(kegBoom);
            Assert.False(sunkKeg);
            Assert.False(drakkar.PowderKegIntact);
            Assert.Equal(1200f, kegApplied, precision: 3); // 200 keg + 1000 hull
            Assert.Equal(1500f, drakkar.HullHp, precision: 3);

            // Second hit on already-detonated Powder Keg does 0 damage
            float secondKeg = drakkar.ApplyZoneDamage(FloodShipZone.PowderKeg, 500f, out bool kegBoom2, out _);
            Assert.False(kegBoom2);
            Assert.Equal(0f, secondKeg);

            // [P] Deck Plank Repair while Hull > 30% restores +12% Hull (+300 -> 1800), +20% Rudder (+90), and +1 Mast Stage!
            drakkar.ApplyPlankRepair(0.12f, 0.20f);
            Assert.Equal(1800f, drakkar.HullHp, precision: 3);
            Assert.Equal(90f, drakkar.RudderHp, precision: 3);
            Assert.Equal(1, drakkar.MastStagesRemaining);
            Assert.Equal(1, drakkar.GetMaxAllowedSpeedStage());

            // Karve Powder Keg lethal finish when Hull <= 40%
            ShipZoneState karve = ShipZoneState.CreateDefault(teamId: 2, FloodShipClass.Karve);
            Assert.Equal(1200f, karve.HullHp);
            karve.ApplyZoneDamage(FloodShipZone.Hull, 800f, out _, out bool sunkBefore); // 400 HP left (33.3%)
            Assert.False(sunkBefore);
            karve.ApplyZoneDamage(FloodShipZone.PowderKeg, 150f, out bool karveKegBoom, out bool karveSunk); // -480 Hull => 0
            Assert.True(karveKegBoom);
            Assert.True(karveSunk);
            Assert.True(karve.IsSunk);
            Assert.Equal(0f, karve.HullHp);

            // Plank repair cannot revive a sunk ship
            karve.ApplyPlankRepair(0.12f, 0.20f);
            Assert.Equal(0f, karve.HullHp);
        }

        [Fact]
        public void BalanceConfig_JsonRoundTrip_AndSanitization()
        {
            var custom = new FloodBalanceData
            {
                BuildDurationSec = 75f,
                WaterHazardDps = 35f,
                StartingGold = 750,
                DamagePerGold = 2,
                DrakkarHullHp = 3200f,
                PowderKegHullDamageFraction = 0.45f
            };

            string json = FloodBalanceConfig.SerializeJson(custom);
            Assert.True(FloodBalanceConfig.TryDeserializeJson(json, out FloodBalanceData parsed, out string err), err);
            Assert.Equal(75f, parsed.BuildDurationSec, precision: 3);
            Assert.Equal(35f, parsed.WaterHazardDps, precision: 3);
            Assert.Equal(750, parsed.StartingGold);
            Assert.Equal(2, parsed.DamagePerGold);
            Assert.Equal(3200f, parsed.DrakkarHullHp, precision: 3);
            Assert.Equal(0.45f, parsed.PowderKegHullDamageFraction, precision: 3);

            // Sanitize extreme/invalid values
            var broken = new FloodBalanceData
            {
                BuildDurationSec = float.NaN,
                WaterHazardDps = -50f,
                DamagePerGold = 0,
                StartingGold = -999,
                PowderKegHullDamageFraction = 5.0f,
                MaxPiecesPerTeam = 9999
            };
            FloodBalanceData clean = FloodBalanceConfig.Sanitize(broken);
            Assert.Equal(90f, clean.BuildDurationSec);
            Assert.Equal(1f, clean.WaterHazardDps);
            Assert.Equal(1, clean.DamagePerGold);
            Assert.Equal(0, clean.StartingGold);
            Assert.Equal(1.0f, clean.PowderKegHullDamageFraction);
            Assert.Equal(250, clean.MaxPiecesPerTeam);
        }

        [Fact]
        public void ProfileManager_BuiltInPresets_AndCustomSaveLoadDelete()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), "vf-tests-" + Guid.NewGuid().ToString("N"));
            try
            {
                List<string> initial = FloodProfileManager.ListProfiles(tempRoot);
                Assert.Contains("classic_default", initial);
                Assert.Contains("turbo_chaos", initial);
                Assert.Contains("ironclad_siege", initial);

                Assert.True(FloodProfileManager.TryLoadProfile("turbo_chaos", out FloodBalanceData turbo, out _, tempRoot));
                Assert.Equal(45f, turbo.BuildDurationSec);
                Assert.Equal(800, turbo.StartingGold);

                Assert.True(FloodProfileManager.TryLoadProfile("ironclad_siege", out FloodBalanceData siege, out _, tempRoot));
                Assert.Equal(3800f, siege.DrakkarHullHp);
                Assert.Equal(1000, siege.StartingGold);

                // Path-traversal characters are stripped by sanitizer
                Assert.Equal("my_custom-1", FloodProfileManager.SanitizeProfileName("../my_custom-1!"));

                var custom = new FloodBalanceData { StartingGold = 1234, WaterHazardDps = 42f };
                Assert.True(FloodProfileManager.SaveProfile("friday_night", custom, out _, tempRoot));

                List<string> afterSave = FloodProfileManager.ListProfiles(tempRoot);
                Assert.Contains("friday_night", afterSave);

                Assert.True(FloodProfileManager.TryLoadProfile("friday_night", out FloodBalanceData loaded, out _, tempRoot));
                Assert.Equal(1234, loaded.StartingGold);
                Assert.Equal(42f, loaded.WaterHazardDps);

                Assert.True(FloodProfileManager.DeleteProfile("friday_night", out _, tempRoot));
                Assert.False(FloodProfileManager.TryLoadProfile("friday_night", out _, out _, tempRoot));
            }
            finally
            {
                if (Directory.Exists(tempRoot))
                {
                    Directory.Delete(tempRoot, recursive: true);
                }
            }
        }

        [Fact]
        public void CrossModMutex_Acquire_RejectsActiveSiblingMod_AndReleasesOnlyWhenOwned()
        {
            object? previous = AppDomain.CurrentDomain.GetData(FloodConstants.CrossModMutexKey);
            try
            {
                AppDomain.CurrentDomain.SetData(FloodConstants.CrossModMutexKey, null);
                Assert.False(FloodCrossModMutex.IsOwnedByFlood());
                Assert.False(FloodCrossModMutex.IsOtherModActive(out _));

                // Acquire when free
                Assert.True(FloodCrossModMutex.TryAcquire(out string blocking1));
                Assert.Equal(string.Empty, blocking1);
                Assert.True(FloodCrossModMutex.IsOwnedByFlood());

                // Re-acquiring while already owned by Flood succeeds
                Assert.True(FloodCrossModMutex.TryAcquire(out _));

                // Release clears key
                FloodCrossModMutex.ReleaseIfOwned();
                Assert.False(FloodCrossModMutex.IsOwnedByFlood());
                Assert.Null(AppDomain.CurrentDomain.GetData(FloodConstants.CrossModMutexKey));

                // Sibling mod ("PropHunt") holds mutex -> Flood MUST reject and MUST NOT clear sibling's lock
                AppDomain.CurrentDomain.SetData(FloodConstants.CrossModMutexKey, "PropHunt");
                Assert.True(FloodCrossModMutex.IsOtherModActive(out string other));
                Assert.Equal("PropHunt", other);

                Assert.False(FloodCrossModMutex.TryAcquire(out string blocking2));
                Assert.Equal("PropHunt", blocking2);

                FloodCrossModMutex.ReleaseIfOwned();
                Assert.Equal("PropHunt", AppDomain.CurrentDomain.GetData(FloodConstants.CrossModMutexKey));
            }
            finally
            {
                AppDomain.CurrentDomain.SetData(FloodConstants.CrossModMutexKey, previous);
            }
        }

        [Fact]
        public void PeerIdHelper_NormalizesPlatformUserIdAndBareSteam64Consistently()
        {
            Assert.Equal("Steam_76561198012345678", FloodPeerIdHelper.NormalizePeerId("76561198012345678"));
            Assert.Equal("Steam_76561198012345678", FloodPeerIdHelper.NormalizePeerId("Steam_76561198012345678"));
            Assert.Equal("Steam_76561198012345678", FloodPeerIdHelper.NormalizePeerId("steam_76561198012345678"));
            Assert.True(FloodPeerIdHelper.AreSamePeer("76561198012345678", "Steam_76561198012345678"));
            Assert.Equal("76561198012345678", FloodPeerIdHelper.ExtractNumericId("Steam_76561198012345678"));
        }
    }
}
