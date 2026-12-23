namespace ASPIRE.Tests.KONGOR.MasterServer.Tests.Statistics;

/// <summary>
///     Integration tests for the position of an Immortal player on the leaderboard of their season, which is counted by the database.
/// </summary>
public sealed class LeaderboardPositionTests_Integration(KONGORIntegrationWebApplicationFactory webApplicationFactory)
{
    private const string CompletedPlacementMatches = "110101";

    [Before(HookType.Test)]
    public Task Before_Each_Test()
        => webApplicationFactory.WithSQLServerContainer().WithDistributedCacheContainer().InitialiseAsync();

    [Test]
    public async Task A_Placed_Player_At_The_Immortal_Threshold_Who_Is_Alone_Is_First()
    {
        AccountStatistics statistics = await SeedStatistics("Leaderboard1", AccountStatisticsType.Matchmaking, 1950, CompletedPlacementMatches);

        await Assert.That(await GetLeaderboardPosition(statistics)).IsEqualTo(1);
    }

    [Test]
    public async Task Players_With_The_Same_Rating_Share_A_Position_And_The_Player_Below_Them_Counts_Both()
    {
        AccountStatistics first = await SeedStatistics("Leaderboard1", AccountStatisticsType.Matchmaking, 2000, CompletedPlacementMatches);
        AccountStatistics second = await SeedStatistics("Leaderboard2", AccountStatisticsType.Matchmaking, 2000, CompletedPlacementMatches);
        AccountStatistics third = await SeedStatistics("Leaderboard3", AccountStatisticsType.Matchmaking, 1960, CompletedPlacementMatches);

        using (Assert.Multiple())
        {
            await Assert.That(await GetLeaderboardPosition(first)).IsEqualTo(1);
            await Assert.That(await GetLeaderboardPosition(second)).IsEqualTo(1);
            await Assert.That(await GetLeaderboardPosition(third)).IsEqualTo(3);
        }
    }

    [Test]
    public async Task A_Player_Who_Was_Not_Placed_Has_No_Position_And_Is_Not_Counted()
    {
        AccountStatistics unplaced = await SeedStatistics("Leaderboard1", AccountStatisticsType.Matchmaking, 2100, "11010");
        AccountStatistics placed = await SeedStatistics("Leaderboard2", AccountStatisticsType.Matchmaking, 1950, CompletedPlacementMatches);

        using (Assert.Multiple())
        {
            await Assert.That(await GetLeaderboardPosition(unplaced)).IsNull();
            await Assert.That(await GetLeaderboardPosition(placed)).IsEqualTo(1);
        }
    }

    [Test]
    public async Task A_Placed_Player_Below_The_Immortal_Threshold_Has_No_Position()
    {
        AccountStatistics statistics = await SeedStatistics("Leaderboard1", AccountStatisticsType.Matchmaking, 1949, CompletedPlacementMatches);

        await Assert.That(await GetLeaderboardPosition(statistics)).IsNull();
    }

    [Test]
    public async Task Players_Of_The_Other_Season_Are_Not_Counted()
    {
        await SeedStatistics("Leaderboard1", AccountStatisticsType.MatchmakingCasual, 2100, CompletedPlacementMatches);

        AccountStatistics statistics = await SeedStatistics("Leaderboard2", AccountStatisticsType.Matchmaking, 1950, CompletedPlacementMatches);

        await Assert.That(await GetLeaderboardPosition(statistics)).IsEqualTo(1);
    }

    [Test]
    public async Task A_Disabled_Account_Is_Not_Counted()
    {
        await SeedStatistics("Leaderboard1", AccountStatisticsType.Matchmaking, 2100, CompletedPlacementMatches, AccountType.Disabled);

        AccountStatistics statistics = await SeedStatistics("Leaderboard2", AccountStatisticsType.Matchmaking, 1950, CompletedPlacementMatches);

        await Assert.That(await GetLeaderboardPosition(statistics)).IsEqualTo(1);
    }

    [Test]
    [Arguments(AccountStatisticsType.Public)]
    [Arguments(AccountStatisticsType.MidWars)]
    public async Task A_Player_Of_A_Game_Type_Without_A_Season_Has_No_Position(AccountStatisticsType type)
    {
        // Game Types Without A Season Have No Placement Matches, So Their Rows Are Never In The Placement Phase
        AccountStatistics statistics = await SeedStatistics("Leaderboard1", type, 2000, placementMatchesData: null);

        await Assert.That(await GetLeaderboardPosition(statistics)).IsNull();
    }

    /// <summary>
    ///     Seeds an account of the given account type whose statistics row of the given type has the given rating and placement match results, and returns that row.
    /// </summary>
    private async Task<AccountStatistics> SeedStatistics(string accountName, AccountStatisticsType type, double skillRating, string? placementMatchesData, AccountType accountType = AccountType.Legacy)
    {
        using IServiceScope scope = webApplicationFactory.Services.CreateScope();

        MerrickContext databaseContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

        Role role = await databaseContext.Roles.SingleAsync(candidate => candidate.Name.Equals(UserRoles.User));

        User user = new ()
        {
            EmailAddress = $"{accountName.ToLowerInvariant()}@kongor.com",
            Role = role,
            SRPPasswordSalt = new string('0', 64),
            SRPPasswordHash = new string('0', 64),
            PBKDF2PasswordHash = new string('0', 84)
        };

        Account account = new () { Name = accountName, Type = accountType, User = user, IsMain = true };

        user.Accounts.Add(account);

        await databaseContext.Users.AddAsync(user);
        await databaseContext.SaveChangesAsync();

        AccountStatistics statistics = await databaseContext.AccountStatistics.SingleAsync(candidate => candidate.AccountID == account.ID && candidate.Type == type);

        statistics.SkillRating = skillRating;
        statistics.PlacementMatchesData = placementMatchesData;

        await databaseContext.SaveChangesAsync();

        return statistics;
    }

    private async Task<int?> GetLeaderboardPosition(AccountStatistics statistics)
    {
        using IServiceScope scope = webApplicationFactory.Services.CreateScope();

        MerrickContext databaseContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

        return await databaseContext.GetLeaderboardPositionAsync(statistics, CancellationToken.None);
    }
}
