namespace ASPIRE.Tests.KONGOR.MasterServer.Tests.Statistics;

/// <summary>
///     Integration tests for the season statistics which the development seed gives the staff accounts.
/// </summary>
public sealed class StaffAccountSeedTests_Integration(KONGORIntegrationWebApplicationFactory webApplicationFactory)
{
    [Before(HookType.Test)]
    public Task Before_Each_Test()
        => webApplicationFactory.WithSQLServerContainer().WithDistributedCacheContainer().InitialiseAsync();

    [Test]
    public async Task No_Seeded_Staff_Account_Is_In_The_Placement_Phase_Of_Either_Season()
    {
        using IServiceScope scope = webApplicationFactory.Services.CreateScope();

        MerrickContext databaseContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

        await SeedDataHandlers.SeedUsers(databaseContext, CancellationToken.None, NullLogger.Instance);
        await SeedDataHandlers.SeedClans(databaseContext, CancellationToken.None, NullLogger.Instance);
        await SeedDataHandlers.SeedAccounts(databaseContext, CancellationToken.None, NullLogger.Instance);

        List<AccountStatistics> seasonStatistics = await databaseContext.AccountStatistics
            .Where(statistics => statistics.Account.Type == AccountType.Staff)
            .Where(statistics => statistics.Type == AccountStatisticsType.Matchmaking || statistics.Type == AccountStatisticsType.MatchmakingCasual)
            .ToListAsync();

        using (Assert.Multiple())
        {
            await Assert.That(seasonStatistics).IsNotEmpty();
            await Assert.That(seasonStatistics.Where(statistics => statistics.IsInPlacementPhase)).IsEmpty();
        }
    }
}
