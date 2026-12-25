namespace ASPIRE.Tests.KONGOR.MasterServer.Tests.Statistics;

/// <summary>
///     Pure-logic tests for the seasonal campaign progression block ("campaign_info") attached to each match stats player row.
///     Only ranked matchmaking matches participate in the seasonal campaign, so the block must be empty for every other match type, and the medal and placement values must come from the statistics row matching the match type that was actually played.
/// </summary>
public sealed class SeasonProgressTests_Unit
{
    private static User BuildUser() => new ()
    {
        EmailAddress = "season.tests@kongor.com",
        Role = new Role { Name = UserRoles.User },
        SRPPasswordSalt = "salt",
        SRPPasswordHash = "hash",
        OwnedStoreItems = []
    };

    private static Account BuildAccount() => new () { Name = "SeasonTester", User = BuildUser(), IsMain = true };

    private static AccountStatistics BuildStatistics(AccountStatisticsType type, double skillRating, string? placementMatchesData) => new ()
    {
        Account = BuildAccount(),
        Type = type,
        SkillRating = skillRating,
        MatchesPlayed = placementMatchesData?.Length ?? 0,
        PlacementMatchesData = placementMatchesData
    };

    private static MatchPlayerStatistics BuildPlayerRow(MatchType matchType, string map, AccountStatistics currentMatchTypeStatistics, AccountStatistics matchmakingStatistics, bool isCasual = false, int? leaderboardPosition = null)
    {
        MatchInformation matchInformation = MatchDataHelper.BuildMatchInformation(matchType, isCasual, map);

        MatchParticipantStatistics participant = MatchDataHelper.BuildParticipant(accountID: 1, accountName: "SeasonTester", groupNumber: 1);

        AccountStatistics publicStatistics = BuildStatistics(AccountStatisticsType.Public, 1500, null);

        return new MatchPlayerStatistics(matchInformation, BuildAccount(), participant, currentMatchTypeStatistics, publicStatistics, matchmakingStatistics, leaderboardPosition) { HeroIdentifier = participant.HeroIdentifier };
    }

    [Test]
    public async Task Campaign_Info_Is_Populated_For_A_Ranked_Matchmaking_Match()
    {
        AccountStatistics matchmakingStatistics = BuildStatistics(AccountStatisticsType.Matchmaking, 1600, "110101");

        MatchPlayerStatistics playerRow = BuildPlayerRow(MatchType.AM_MATCHMAKING, "caldavar", matchmakingStatistics, matchmakingStatistics);

        using (Assert.Multiple())
        {
            await Assert.That(playerRow.SeasonProgress.PlacementMatches).IsEqualTo(AccountStatistics.ExpectedPlacementMatchCount);
            await Assert.That(playerRow.SeasonProgress.PlacementWins).IsEqualTo("110101");
            await Assert.That(playerRow.SeasonProgress.MMRAfter).IsEqualTo("1600");
            await Assert.That(playerRow.SeasonProgress.MedalAfter).IsNotEqualTo("0");
        }
    }

    [Test]
    [Arguments("11", 2)]
    [Arguments("110101", 6)]
    [Arguments("", 0)]
    [Arguments(null, 0)]
    public async Task Campaign_Info_Reports_One_Placement_Match_For_Each_Recorded_Placement_Result(string? placementMatchesData, int expectedPlacementMatches)
    {
        AccountStatistics matchmakingStatistics = BuildStatistics(AccountStatisticsType.Matchmaking, 1600, placementMatchesData);

        MatchPlayerStatistics playerRow = BuildPlayerRow(MatchType.AM_MATCHMAKING, "caldavar", matchmakingStatistics, matchmakingStatistics);

        // The Client Animates One Placement Icon Per Placement Match And Reads Each Result From The Placement Wins, So Reporting More Placement Matches Than Results Breaks The Match Stats Screen
        using (Assert.Multiple())
        {
            await Assert.That(playerRow.SeasonProgress.PlacementMatches).IsEqualTo(expectedPlacementMatches);
            await Assert.That(playerRow.SeasonProgress.PlacementWins.Length).IsEqualTo(expectedPlacementMatches);
        }
    }

    /// <summary>
    ///     Each player won the match and reached a rating of 1505 (Silver 2) from 1495 (Silver 3), or disconnected from it at 1505 without a rating change.
    ///     The client shows the placement matches up to the sixth match and the rank moving from the seventh on, so the number of the match must agree with the medals.
    /// </summary>
    [Test]
    [Arguments("11010", 5, 0, 0, 5, Rank.NO_MEDAL, Rank.NO_MEDAL)]
    [Arguments("11010", 6, 1, 1, 5, Rank.NO_MEDAL, Rank.NO_MEDAL)]
    [Arguments("110101", 6, 0, 0, 6, Rank.NO_MEDAL, Rank.SILVER_2)]
    [Arguments("110101", 8, 2, 0, 6, Rank.NO_MEDAL, Rank.SILVER_2)]
    [Arguments("110101", 7, 0, 0, 7, Rank.SILVER_3, Rank.SILVER_2)]
    [Arguments("110101", 7, 1, 1, 7, Rank.SILVER_2, Rank.SILVER_2)]
    [Arguments("110101", 12, 2, 0, 10, Rank.SILVER_3, Rank.SILVER_2)]
    public async Task Campaign_Info_Reports_The_Number_Of_The_Match_In_The_Season_And_The_Medals_Around_It(string placementMatchesData, int matchesPlayed, int matchesDisconnected, int disconnected, int matchNumber, Rank medalBefore, Rank medalAfter)
    {
        AccountStatistics statistics = BuildStatistics(AccountStatisticsType.Matchmaking, 1505, placementMatchesData);

        statistics.MatchesPlayed = matchesPlayed;
        statistics.MatchesDisconnected = matchesDisconnected;

        MatchParticipantStatistics participant = MatchDataHelper.BuildParticipant(accountID: 1, accountName: "SeasonTester", groupNumber: 1, rankedMatch: 1, rankedSkillRatingChange: disconnected is 1 ? 0 : 10, disconnected: disconnected);

        SeasonProgress seasonProgress = new (MatchDataHelper.BuildMatchInformation(MatchType.AM_MATCHMAKING, isCasual: false, "caldavar"), participant, statistics, leaderboardPosition: null);

        using (Assert.Multiple())
        {
            await Assert.That(seasonProgress.PlacementMatches).IsEqualTo(matchNumber);
            await Assert.That(seasonProgress.PlacementWins).IsEqualTo(placementMatchesData);
            await Assert.That(seasonProgress.MedalBefore).IsEqualTo(((int) medalBefore).ToString());
            await Assert.That(seasonProgress.MedalAfter).IsEqualTo(((int) medalAfter).ToString());
        }
    }

    [Test]
    public async Task Campaign_Info_Reports_No_Placement_Matches_For_Statistics_Which_Track_None()
    {
        AccountStatistics statistics = BuildStatistics(AccountStatisticsType.Matchmaking, 1505, placementMatchesData: null);

        statistics.MatchesPlayed = 12;

        MatchPlayerStatistics playerRow = BuildPlayerRow(MatchType.AM_MATCHMAKING, "caldavar", statistics, statistics);

        await Assert.That(playerRow.SeasonProgress.PlacementMatches).IsEqualTo(0);
    }

    [Test]
    public async Task Campaign_Info_Is_Empty_For_A_MidWars_Match()
    {
        AccountStatistics midWarsStatistics = BuildStatistics(AccountStatisticsType.MidWars, 1669, null);

        // The Ranked Row Is Mid-Placement, Which Previously Leaked A Placement Progress Block Into MidWars Match Stats
        AccountStatistics matchmakingStatistics = BuildStatistics(AccountStatisticsType.Matchmaking, 1600, "110");

        MatchPlayerStatistics playerRow = BuildPlayerRow(MatchType.AM_MATCHMAKING_MIDWARS, "midwars", midWarsStatistics, matchmakingStatistics, leaderboardPosition: 1);

        using (Assert.Multiple())
        {
            await Assert.That(playerRow.SeasonProgress.PlacementMatches).IsEqualTo(0);
            await Assert.That(playerRow.SeasonProgress.PlacementWins).IsEqualTo(string.Empty);
            await Assert.That(playerRow.SeasonProgress.MMRAfter).IsEqualTo("0");
            await Assert.That(playerRow.SeasonProgress.MedalAfter).IsEqualTo("0");
            await Assert.That(playerRow.SeasonProgress.Ranking).IsNull();
        }
    }

    [Test]
    [Arguments(1, "1")]
    [Arguments(100, "100")]
    [Arguments(101, null)]
    [Arguments(null, null)]
    public async Task Campaign_Info_Reports_The_Leaderboard_Position_Only_Within_The_Top_100(int? leaderboardPosition, string? expectedRanking)
    {
        AccountStatistics matchmakingStatistics = BuildStatistics(AccountStatisticsType.Matchmaking, 2000, "110101");

        MatchPlayerStatistics playerRow = BuildPlayerRow(MatchType.AM_MATCHMAKING, "caldavar", matchmakingStatistics, matchmakingStatistics, leaderboardPosition: leaderboardPosition);

        await Assert.That(playerRow.SeasonProgress.Ranking).IsEqualTo(expectedRanking);
    }

    [Test]
    public async Task Campaign_Info_For_A_Casual_Match_Uses_The_Casual_Statistics_Row()
    {
        AccountStatistics casualStatistics = BuildStatistics(AccountStatisticsType.MatchmakingCasual, 1700, "111111");

        AccountStatistics matchmakingStatistics = BuildStatistics(AccountStatisticsType.Matchmaking, 1500, "111111");

        MatchPlayerStatistics playerRow = BuildPlayerRow(MatchType.AM_MATCHMAKING, "caldavar_old", casualStatistics, matchmakingStatistics, isCasual: true);

        using (Assert.Multiple())
        {
            await Assert.That(playerRow.SeasonProgress.IsCasual).IsEqualTo("1");
            await Assert.That(playerRow.SeasonProgress.MMRAfter).IsEqualTo("1700");
        }
    }
}
