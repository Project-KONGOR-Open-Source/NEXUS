namespace ASPIRE.Tests.KONGOR.MasterServer.Tests.Statistics;

/// <summary>
///     Integration tests for the season statistics which the development seed gives the staff accounts.
/// </summary>
public sealed class StaffAccountSeedTests_Integration(KONGORIntegrationWebApplicationFactory webApplicationFactory)
{
    private static readonly string CompletedPlacementMatches = new ('1', AccountStatistics.ExpectedPlacementMatchCount);

    [Before(HookType.Test)]
    public Task Before_Each_Test()
        => webApplicationFactory.WithSQLServerContainer().WithDistributedCacheContainer().InitialiseAsync();

    [Test]
    public async Task Every_Seeded_Staff_Account_Has_Won_All_The_Placement_Matches_Of_Both_Seasons()
    {
        List<AccountStatistics> staffStatistics = await SeedStaffStatistics();

        List<string?> seasonPlacementMatches = [.. staffStatistics
            .Where(statistics => statistics.Type is AccountStatisticsType.Matchmaking or AccountStatisticsType.MatchmakingCasual)
            .Select(statistics => statistics.PlacementMatchesData)];

        using (Assert.Multiple())
        {
            await Assert.That(seasonPlacementMatches).IsNotEmpty();
            await Assert.That(seasonPlacementMatches.Distinct()).IsEquivalentTo(new string?[] { CompletedPlacementMatches });
        }
    }

    [Test]
    public async Task No_Seeded_Staff_Account_Has_Placement_Matches_In_A_Game_Type_Without_A_Season()
    {
        List<AccountStatistics> staffStatistics = await SeedStaffStatistics();

        List<string?> otherPlacementMatches = [.. staffStatistics
            .Where(statistics => statistics.Type is not (AccountStatisticsType.Matchmaking or AccountStatisticsType.MatchmakingCasual))
            .Select(statistics => statistics.PlacementMatchesData)];

        using (Assert.Multiple())
        {
            await Assert.That(otherPlacementMatches).IsNotEmpty();
            await Assert.That(otherPlacementMatches.Distinct()).IsEquivalentTo(new string?[] { null });
        }
    }

    /// <summary>
    ///     Runs the seed handlers which create the accounts, in the order the database initialiser runs them, and returns every statistics row of the staff accounts.
    /// </summary>
    private async Task<List<AccountStatistics>> SeedStaffStatistics()
    {
        using IServiceScope scope = webApplicationFactory.Services.CreateScope();

        MerrickContext databaseContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

        await SeedDataHandlers.SeedUsers(databaseContext, CancellationToken.None, NullLogger.Instance);
        await SeedDataHandlers.SeedClans(databaseContext, CancellationToken.None, NullLogger.Instance);
        await SeedDataHandlers.SeedAccounts(databaseContext, CancellationToken.None, NullLogger.Instance);

        return await databaseContext.AccountStatistics.Where(statistics => statistics.Account.Type == AccountType.Staff).ToListAsync();
    }
}
