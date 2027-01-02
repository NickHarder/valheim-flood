#nullable disable
using System;
using System.Collections.Generic;
using ValheimFlood.Config;

namespace ValheimFlood.Core
{
    /// <summary>
    /// Server-authoritative integer-exact Haldor Gold economy engine for ValheimFlood.
    /// Pure C# with zero Unity/BepInEx runtime dependencies.
    /// </summary>
    public sealed class FloodEconomyEngine
    {
        public Dictionary<string, PlayerMatchState> Players { get; } =
            new Dictionary<string, PlayerMatchState>(StringComparer.OrdinalIgnoreCase);

        public Dictionary<int, int> TeamTreasuries { get; } = new Dictionary<int, int>();

        public FloodGameMode CurrentMode { get; private set; } = FloodGameMode.ClassicFlood;
        public FloodBalanceData Balance { get; private set; } = FloodBalanceConfig.Sanitize(new FloodBalanceData());

        public void InitializeMatch(FloodGameMode mode, FloodBalanceData balance)
        {
            Players.Clear();
            TeamTreasuries.Clear();
            CurrentMode = mode;
            Balance = balance != null
                ? FloodBalanceConfig.Sanitize(balance)
                : FloodBalanceConfig.Sanitize(new FloodBalanceData());
        }

        public PlayerMatchState RegisterPlayer(string peerId, string name, int teamId, bool isBot = false)
        {
            string normalized = FloodPeerIdHelper.NormalizePeerId(peerId);
            if (string.IsNullOrEmpty(normalized))
            {
                return null;
            }

            if (Players.TryGetValue(normalized, out PlayerMatchState existing))
            {
                if (!string.IsNullOrWhiteSpace(name))
                {
                    existing.DisplayName = name.Trim();
                }

                existing.TeamId = teamId;
                existing.IsBot = isBot;
                EnsureTeamTreasuryExists(teamId);
                return existing;
            }

            var state = new PlayerMatchState
            {
                PeerId = normalized,
                DisplayName = string.IsNullOrWhiteSpace(name) ? normalized : name.Trim(),
                TeamId = teamId,
                IsAlive = true,
                IsBot = isBot,
                PersonalGold = Math.Max(0, Balance.StartingGold),
                DamageRemainder = 0f,
                DamageDealt = 0f,
                RoundsWon = 0,
                BasaltBombCharges = 1,
                LastUtilityUseTime = -999f
            };

            Players[normalized] = state;
            EnsureTeamTreasuryExists(teamId);
            return state;
        }

        public void ResetForNewRound()
        {
            foreach (PlayerMatchState player in Players.Values)
            {
                player.IsAlive = true;
                player.BasaltBombCharges = 1;
                player.LastUtilityUseTime = -999f;
            }
        }

        public bool TrySpendForBuildPiece(string peerId, int teamId, int costGold, out string reason)
        {
            reason = string.Empty;
            string normalized = FloodPeerIdHelper.NormalizePeerId(peerId);
            if (!Players.TryGetValue(normalized, out PlayerMatchState player))
            {
                reason = "Player not registered in economy.";
                return false;
            }

            if (costGold <= 0)
            {
                return true;
            }

            if (CurrentMode == FloodGameMode.TeamFlood)
            {
                int teamGold = GetTeamGold(teamId);
                long totalSpendable = (long)teamGold + player.PersonalGold;
                if (totalSpendable < costGold)
                {
                    reason = $"Not enough Gold (need {costGold}g, available {totalSpendable}g).";
                    return false;
                }

                int fromTeam = Math.Min(teamGold, costGold);
                int fromPersonal = costGold - fromTeam;

                TeamTreasuries[teamId] = teamGold - fromTeam;
                player.PersonalGold -= fromPersonal;
                return true;
            }

            if (player.PersonalGold < costGold)
            {
                reason = $"Not enough Gold (need {costGold}g, have {player.PersonalGold}g).";
                return false;
            }

            player.PersonalGold -= costGold;
            return true;
        }

        public void RefundBuildPiece(string peerId, int teamId, int costGold)
        {
            if (costGold <= 0)
            {
                return;
            }

            if (CurrentMode == FloodGameMode.TeamFlood)
            {
                TeamTreasuries[teamId] = GetTeamGold(teamId) + costGold;
                return;
            }

            string normalized = FloodPeerIdHelper.NormalizePeerId(peerId);
            if (Players.TryGetValue(normalized, out PlayerMatchState player))
            {
                player.PersonalGold += costGold;
            }
        }

        /// <summary>
        /// Credits structural damage Gold using an exact carry remainder so fractional hits never lose Gold.
        /// In TeamFlood, splits earned Gold 70% TeamTreasury / 30% PersonalGold.
        /// </summary>
        public int AwardDamageGold(string attackerPeerId, float damageDealt)
        {
            if (damageDealt <= 0f || float.IsNaN(damageDealt) || float.IsInfinity(damageDealt))
            {
                return 0;
            }

            string normalized = FloodPeerIdHelper.NormalizePeerId(attackerPeerId);
            if (!Players.TryGetValue(normalized, out PlayerMatchState player))
            {
                return 0;
            }

            player.DamageDealt += damageDealt;

            int dmgPerGold = Math.Max(1, Balance.DamagePerGold);
            float accumulated = player.DamageRemainder + damageDealt;
            int goldEarned = (int)Math.Floor(accumulated / dmgPerGold);
            player.DamageRemainder = accumulated - (goldEarned * dmgPerGold);

            if (goldEarned > 0)
            {
                CreditRewardGold(player, goldEarned);
            }

            return goldEarned;
        }

        public int AwardSurvivalTick(string peerId)
        {
            string normalized = FloodPeerIdHelper.NormalizePeerId(peerId);
            if (!Players.TryGetValue(normalized, out PlayerMatchState player) || !player.IsAlive)
            {
                return 0;
            }

            int reward = Math.Max(0, Balance.SurvivalGoldAmount);
            if (reward > 0)
            {
                CreditRewardGold(player, reward);
            }

            return reward;
        }

        public void AwardRoundEndPayouts(int winningTeamId, string winningPeerId)
        {
            string normalizedWinnerPeer = FloodPeerIdHelper.NormalizePeerId(winningPeerId);
            int winBonus = Math.Max(0, Balance.RoundWinBonus);
            int floorThreshold = Math.Max(0, Balance.ParticipationFloorThreshold);
            int floorBonus = Math.Max(0, Balance.ParticipationFloorBonus);

            foreach (PlayerMatchState player in Players.Values)
            {
                bool isWinner = false;
                if (!string.IsNullOrEmpty(normalizedWinnerPeer))
                {
                    isWinner = string.Equals(player.PeerId, normalizedWinnerPeer, StringComparison.OrdinalIgnoreCase);
                }
                else if (winningTeamId > 0)
                {
                    isWinner = player.TeamId == winningTeamId;
                }

                if (isWinner)
                {
                    player.RoundsWon++;
                    if (winBonus > 0)
                    {
                        CreditRewardGold(player, winBonus);
                    }
                }

                if (player.PersonalGold < floorThreshold && floorBonus > 0)
                {
                    player.PersonalGold += floorBonus;
                }
            }
        }

        public bool TryPurchaseShopItem(string peerId, string itemId, out ShopItemSpec item, out string reason)
        {
            item = null;
            reason = string.Empty;

            if (!FloodCatalog.TryGetShopItem(itemId, out item))
            {
                reason = $"Unknown Haldor Shop item '{itemId}'.";
                return false;
            }

            string normalized = FloodPeerIdHelper.NormalizePeerId(peerId);
            if (!Players.TryGetValue(normalized, out PlayerMatchState player))
            {
                reason = "Player not registered in economy.";
                return false;
            }

            if (!item.IsAllowedInMode(CurrentMode))
            {
                reason = $"'{item.DisplayName}' is not available in {CurrentMode}.";
                return false;
            }

            if (!item.IsConsumable && player.UnlockedShopItems.Contains(item.ItemId))
            {
                reason = $"'{item.DisplayName}' is already unlocked.";
                return false;
            }

            int teamTreasury = CurrentMode == FloodGameMode.RagnarokArmada
                ? GetTeamGold(player.TeamId)
                : 0;
            long totalSpendable = (long)player.PersonalGold + teamTreasury;
            if (totalSpendable < item.CostGold)
            {
                reason = $"Insufficient Gold for '{item.DisplayName}' (need {item.CostGold}g, have {totalSpendable}g).";
                return false;
            }

            int fromPersonal = Math.Min(player.PersonalGold, item.CostGold);
            int fromTeam = item.CostGold - fromPersonal;
            player.PersonalGold -= fromPersonal;
            if (fromTeam > 0)
            {
                TeamTreasuries[player.TeamId] = teamTreasury - fromTeam;
            }

            if (item.IsConsumable)
            {
                if (string.Equals(item.ItemId, "bomb_lava_refill", StringComparison.OrdinalIgnoreCase))
                {
                    player.BasaltBombCharges += Math.Max(1, item.AmmoCount);
                }
            }
            else
            {
                player.UnlockedShopItems.Add(item.ItemId);
            }

            return true;
        }

        public int GetSpendableBuildGold(string peerId, int teamId)
        {
            int personal = GetPersonalGold(peerId);
            if (CurrentMode == FloodGameMode.TeamFlood)
            {
                return GetTeamGold(teamId) + personal;
            }

            return personal;
        }

        public int GetPersonalGold(string peerId)
        {
            string normalized = FloodPeerIdHelper.NormalizePeerId(peerId);
            if (Players.TryGetValue(normalized, out PlayerMatchState player))
            {
                return player.PersonalGold;
            }

            return 0;
        }

        public int GetTeamGold(int teamId)
        {
            return TeamTreasuries.TryGetValue(teamId, out int gold) ? gold : 0;
        }

        public List<ScoreboardRow> BuildScoreboard()
        {
            var rows = new List<ScoreboardRow>(Players.Count);
            foreach (PlayerMatchState p in Players.Values)
            {
                rows.Add(new ScoreboardRow
                {
                    PeerId = p.PeerId,
                    DisplayName = p.DisplayName,
                    TeamId = p.TeamId,
                    Gold = p.PersonalGold,
                    DamageDealt = p.DamageDealt,
                    RoundsWon = p.RoundsWon,
                    IsAlive = p.IsAlive
                });
            }

            rows.Sort((a, b) =>
            {
                int cmp = b.RoundsWon.CompareTo(a.RoundsWon);
                if (cmp != 0) return cmp;
                cmp = b.Gold.CompareTo(a.Gold);
                if (cmp != 0) return cmp;
                cmp = b.DamageDealt.CompareTo(a.DamageDealt);
                if (cmp != 0) return cmp;
                return string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase);
            });

            return rows;
        }

        /// <summary>
        /// Credits a Naval Twist reward (Wave 1 Flotsam salvage or Wave 5 Leviathan barnacle harvest)
        /// with exact integer-conserved Team Treasury payouts in <see cref="FloodGameMode.RagnarokArmada"/>
        /// and <see cref="FloodGameMode.TeamFlood"/>. Returns the exact Gold added to <c>TeamTreasuries[teamId]</c>.
        /// </summary>
        public int AwardTwistTeamReward(int teamId, int goldBonus, int basaltBonus = 0)
        {
            return AwardTwistTeamReward(teamId, goldBonus, basaltBonus, out _);
        }

        public int AwardTwistTeamReward(int teamId, int goldBonus, int basaltBonus, out int personalPerMember)
        {
            personalPerMember = 0;
            if (teamId <= 0)
            {
                return 0;
            }

            EnsureTeamTreasuryExists(teamId);

            var teamMembers = new List<PlayerMatchState>();
            foreach (PlayerMatchState p in Players.Values)
            {
                if (p != null && p.TeamId == teamId)
                {
                    teamMembers.Add(p);
                    if (basaltBonus > 0)
                    {
                        p.BasaltBombCharges += basaltBonus;
                    }
                }
            }

            if (goldBonus <= 0)
            {
                return 0;
            }

            if (CurrentMode == FloodGameMode.RagnarokArmada)
            {
                // Co-op Armada: 100% of Wave 1 Flotsam & Wave 5 Leviathan salvage goes directly
                // into the shared Team Treasury so the whole crew can spend it in Haldor Shop!
                TeamTreasuries[teamId] = GetTeamGold(teamId) + goldBonus;
                personalPerMember = 0;
                return goldBonus;
            }

            if (CurrentMode == FloodGameMode.TeamFlood)
            {
                // Exact 70/30 integer conservation: any division remainder rolls into Team Treasury.
                int teamShare = (int)(((goldBonus * 70L) + 50L) / 100L);
                if (teamShare > goldBonus)
                {
                    teamShare = goldBonus;
                }

                int personalPool = goldBonus - teamShare;
                int memberCount = teamMembers.Count;
                int eachMember = memberCount > 0 ? (personalPool / memberCount) : 0;
                int remainder = personalPool - (eachMember * memberCount);
                int totalTeamCredit = teamShare + remainder;

                TeamTreasuries[teamId] = GetTeamGold(teamId) + totalTeamCredit;
                for (int i = 0; i < memberCount; i++)
                {
                    teamMembers[i].PersonalGold += eachMember;
                }

                personalPerMember = eachMember;
                return totalTeamCredit;
            }

            for (int i = 0; i < teamMembers.Count; i++)
            {
                teamMembers[i].PersonalGold += goldBonus;
            }

            personalPerMember = goldBonus;
            return 0;
        }

        /// <summary>
        /// Credits RagnarokArmada enemy-kill gold split cleanly between Team Treasury and living/active humans.
        /// </summary>
        public void AwardArmadaKillGold(int teamId, int killCount, int goldPerKill, out int teamShare, out int perHumanPersonal)
        {
            teamShare = 0;
            perHumanPersonal = 0;
            if (teamId <= 0 || killCount <= 0 || goldPerKill <= 0)
            {
                return;
            }

            EnsureTeamTreasuryExists(teamId);
            long totalGoldLong = (long)killCount * goldPerKill;
            int totalGold = totalGoldLong > int.MaxValue ? int.MaxValue : (int)totalGoldLong;
            teamShare = totalGold / 2;
            int personalPool = totalGold - teamShare;
            TeamTreasuries[teamId] = GetTeamGold(teamId) + teamShare;

            int humanCount = 0;
            foreach (PlayerMatchState p in Players.Values)
            {
                if (p != null && !p.IsBot && p.TeamId == teamId)
                {
                    humanCount++;
                }
            }

            int denom = Math.Max(1, humanCount);
            perHumanPersonal = Math.Max(10, personalPool / denom);

            foreach (PlayerMatchState p in Players.Values)
            {
                if (p != null && !p.IsBot && p.TeamId == teamId)
                {
                    p.PersonalGold += perHumanPersonal;
                }
            }
        }

        private void CreditRewardGold(PlayerMatchState player, int goldAmount)
        {
            if (goldAmount <= 0)
            {
                return;
            }

            if (CurrentMode == FloodGameMode.TeamFlood)
            {
                int teamShare = (int)(((goldAmount * 70L) + 50L) / 100L);
                if (teamShare > goldAmount)
                {
                    teamShare = goldAmount;
                }

                int personalShare = goldAmount - teamShare;
                TeamTreasuries[player.TeamId] = GetTeamGold(player.TeamId) + teamShare;
                player.PersonalGold += personalShare;
                return;
            }

            player.PersonalGold += goldAmount;
        }

        private void EnsureTeamTreasuryExists(int teamId)
        {
            if (!TeamTreasuries.ContainsKey(teamId))
            {
                TeamTreasuries[teamId] = 0;
            }
        }
    }
}
