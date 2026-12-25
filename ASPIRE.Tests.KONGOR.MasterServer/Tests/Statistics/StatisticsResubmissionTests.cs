namespace ASPIRE.Tests.KONGOR.MasterServer.Tests.Statistics;

/// <summary>
///     Tests for the statistics of a match which the host account of its match server resubmits, after the match server could not submit them itself.
/// </summary>
public sealed class StatisticsResubmissionTests(KONGORIntegrationWebApplicationFactory webApplicationFactory)
{
    private IDatabase DistributedCache => webApplicationFactory.Services.GetRequiredService<IDatabase>();

    [Before(Test)]
    public async Task InitialiseFactory()
    {
        await webApplicationFactory.WithSQLServerContainer().WithDistributedCacheContainer().InitialiseAsync();
    }

    [Test]
    public async Task A_Resubmission_Of_A_Cooperative_Match_Counts_The_Result_Against_The_Statistics_Which_Counted_The_Leave()
    {
        const string hostAccountName = "RESUBMIT-HOST";
        const string hostPassword = "HOST-PASSWORD";

        SRPAuthenticationService service = new (webApplicationFactory);

        await service.CreateAccountWithSRPCredentials("resubmit-host@kongor.test", hostAccountName, hostPassword);

        (Account player, string _) = await service.CreateAccountWithSRPCredentials("resubmit-leaver@kongor.test", "ResubmitLeaver", "DoesNotMatter123!");

        MatchInformation matchInformation = MatchDataHelper.BuildMatchInformation(MatchType.AM_MATCHMAKING_BOTMATCH);

        await DistributedCache.SetMatchInformation(matchInformation);

        // The Match Server's Report Records The Leave Against The Kind Of Match Which The Match Information Gives, Which The Submitted Flags And Map Cannot Tell
        using (IServiceScope scope = webApplicationFactory.Services.CreateScope())
        {
            MerrickContext merrickContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

            await MatchCompletionRewardsHandler.ApplyReportedLeave(merrickContext, player.ID, matchInformation.MatchID, MatchCompletionRewardsHandler.ResolveAccountStatisticsType(matchInformation));

            await merrickContext.SaveChangesAsync();
        }

        Dictionary<string, string> resubmission = StatisticsSubmissionTestsHelper.BuildResubmission(hostAccountName, hostPassword, matchInformation.ServerID, matchInformation.MatchID);

        StatisticsSubmissionTestsHelper.AddLosingPlayer(resubmission, position: 0, player.Name, leaver: true);

        HttpResponseMessage response = await webApplicationFactory.CreateClient().PostAsync("stats_requester.php", new FormUrlEncodedContent(resubmission));

        using IServiceScope readScope = webApplicationFactory.Services.CreateScope();

        MerrickContext databaseContext = readScope.ServiceProvider.GetRequiredService<MerrickContext>();

        AccountStatistics cooperativeStatistics = await databaseContext.AccountStatistics.SingleAsync(record => record.AccountID == player.ID && record.Type == AccountStatisticsType.Cooperative);
        AccountStatistics publicStatistics = await databaseContext.AccountStatistics.SingleAsync(record => record.AccountID == player.ID && record.Type == AccountStatisticsType.Public);
        MatchStatistics? matchStatistics = await databaseContext.MatchStatistics.SingleOrDefaultAsync(statistics => statistics.MatchID == matchInformation.MatchID);

        using (Assert.Multiple())
        {
            await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);

            await Assert.That(cooperativeStatistics.MatchesPlayed).IsEqualTo(1);
            await Assert.That(cooperativeStatistics.MatchesDisconnected).IsEqualTo(1);
            await Assert.That(cooperativeStatistics.MatchesLost).IsEqualTo(1);

            await Assert.That(publicStatistics.MatchesPlayed).IsEqualTo(0);
            await Assert.That(publicStatistics.MatchesLost).IsEqualTo(0);

            // The Stored Snapshot Takes The Place Of The Match Information, As It Does For Statistics Which The Match Server Submits
            await Assert.That(matchStatistics?.MatchInformationSnapshot).IsNotNull();
            await Assert.That(await DistributedCache.GetMatchInformation(matchInformation.MatchID)).IsNull();
        }
    }

    [Test]
    [Arguments(MatchType.AM_MATCHMAKING, new int[] { 2, 1, 3 })]
    [Arguments(MatchType.AM_PUBLIC,      new int[] { 1, 1, 1 })]
    public async Task Every_Player_Is_Rewarded_By_The_Size_Of_Their_Group(MatchType matchType, int[] rewardedGroupSizes)
    {
        const string hostAccountName = "GROUPS-HOST";
        const string hostPassword = "HOST-PASSWORD";

        SRPAuthenticationService service = new (webApplicationFactory);

        await service.CreateAccountWithSRPCredentials("groups-host@kongor.test", hostAccountName, hostPassword);

        MatchInformation matchInformation = MatchDataHelper.BuildMatchInformation(matchType);

        await DistributedCache.SetMatchInformation(matchInformation);

        Dictionary<string, string> resubmission = StatisticsSubmissionTestsHelper.BuildResubmission(hostAccountName, hostPassword, matchInformation.ServerID, matchInformation.MatchID);

        // The Chat Server Numbers The Groups Of A Match From 0, Whatever Their Sizes, And A Match Server Which Goes On To Host A Public Match Still Sends The Numbers Of Its Last Matchmaking Match
        int[] groupSizes = [ 2, 1, 3 ];

        List<(int AccountID, int GroupSize)> players = [];

        for (int groupNumber = 0; groupNumber < groupSizes.Length; groupNumber++)
        {
            for (int member = 0; member < groupSizes[groupNumber]; member++)
            {
                (Account player, string _) = await service.CreateAccountWithSRPCredentials($"group-{groupNumber}-{member}@kongor.test", $"Group{groupNumber}{member}", "DoesNotMatter123!");

                StatisticsSubmissionTestsHelper.AddLosingPlayer(resubmission, position: players.Count, player.Name, leaver: false, groupNumber: groupNumber);

                players.Add((player.ID, rewardedGroupSizes[groupNumber]));
            }
        }

        HttpResponseMessage response = await webApplicationFactory.CreateClient().PostAsync("stats_requester.php", new FormUrlEncodedContent(resubmission));

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);

        MatchRewards rewards = JSONConfiguration.EconomyConfiguration.MatchRewards;

        Dictionary<int, Loss> rewardsByGroupSize = new () { [1] = rewards.Solo.Loss, [2] = rewards.TwoPersonGroup.Loss, [3] = rewards.ThreePersonGroup.Loss };

        using IServiceScope scope = webApplicationFactory.Services.CreateScope();

        MerrickContext databaseContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

        using (Assert.Multiple())
        {
            foreach ((int accountID, int groupSize) in players)
            {
                User user = await databaseContext.Accounts.Where(account => account.ID == accountID).Select(account => account.User).SingleAsync();

                await Assert.That(user.SilverCoins).IsEqualTo(rewardsByGroupSize[groupSize].SilverCoins + JSONConfiguration.EconomyConfiguration.EventRewards.PostSignupBonus.SilverCoins).Because($"The Player Is Rewarded For A Group Of {groupSize}");
            }
        }
    }
}
