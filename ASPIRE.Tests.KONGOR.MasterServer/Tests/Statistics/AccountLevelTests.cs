namespace ASPIRE.Tests.KONGOR.MasterServer.Tests.Statistics;

/// <summary>
///     Tests for account levels, covering the level which each amount of experience reaches, the experience which each kind of match awards, and the progress which the post-match screen is given.
/// </summary>
public sealed class AccountLevelTests(KONGORIntegrationWebApplicationFactory webApplicationFactory)
{
    private const string ClientRequesterRoute = "client_requester.php";

    [Before(HookType.Test)]
    public Task Before_Each_Test()
        => webApplicationFactory.WithSQLServerContainer().WithDistributedCacheContainer().InitialiseAsync();

    // The Game Client Derives The Same Levels From The Experience, To Draw The Progress Towards The Next Level
    [Test]
    [Arguments(00_000_000, 001)]
    [Arguments(00_000_199, 001)]
    [Arguments(00_000_200, 002)]
    [Arguments(00_000_499, 002)]
    [Arguments(00_000_500, 003)]
    [Arguments(00_005_399, 009)]
    [Arguments(00_005_400, 010)]
    [Arguments(22_210_999, 665)]
    [Arguments(22_211_000, 666)]
    public async Task The_Level_Follows_From_The_Experience(int experience, int expectedLevel)
    {
        User user = new ()
        {
            EmailAddress = "account.level@kongor.com",
            Role = new Role { Name = UserRoles.User },
            SRPPasswordSalt = "salt",
            SRPPasswordHash = "hash",
            TotalExperience = experience
        };

        await Assert.That(user.TotalLevel).IsEqualTo(expectedLevel);
    }

    [Test]
    [Arguments(MatchType.AM_MATCHMAKING,          false, "caldavar", 750)]
    [Arguments(MatchType.AM_MATCHMAKING,          true,  "caldavar", 375)]
    [Arguments(MatchType.AM_MATCHMAKING_MIDWARS,  false, "midwars",  375)]
    [Arguments(MatchType.AM_MATCHMAKING_RIFTWARS, false, "riftwars", 000)]
    [Arguments(MatchType.AM_MATCHMAKING_BOTMATCH, false, "caldavar", 000)]
    [Arguments(MatchType.AM_PUBLIC,               false, "caldavar", 000)]
    public async Task A_Match_Awards_Account_Experience_By_Its_Kind(MatchType matchType, bool isCasual, string map, int expectedExperience)
    {
        (Account account, string _) = await SeedAuthenticatedAccount($"level.{matchType}.{isCasual}@kongor.com", "LevelByKind");

        await RecordMatch(account, matchID: 1, experience: 15_000, matchType, isCasual, map);

        User user = await LoadUser(account);

        await Assert.That(user.TotalExperience).IsEqualTo(expectedExperience);
    }

    [Test]
    public async Task The_Post_Match_Screen_Is_Given_The_Level_And_Experience_Before_The_Match_And_The_Experience_Awarded()
    {
        (Account account, string cookie) = await SeedAuthenticatedAccount("level.progress@kongor.com", "LevelProgress");

        await RecordMatch(account, matchID: 1, experience: 6_000);
        await RecordMatch(account, matchID: 2, experience: 15_000);

        IDictionary<object, object> earlierMatch = await GetMatchPerformance(cookie, matchID: 1);
        IDictionary<object, object> latestMatch = await GetMatchPerformance(cookie, matchID: 2);

        using (Assert.Multiple())
        {
            // The First Match Takes The Account From Nothing To 300, Which Is Level 2
            await Assert.That(earlierMatch["perf_level"]).IsEqualTo("1");
            await Assert.That(earlierMatch["perf_level_exp"]).IsEqualTo("0");
            await Assert.That(earlierMatch["perf_level_delta"]).IsEqualTo("300");

            await Assert.That(latestMatch["perf_level"]).IsEqualTo("2");
            await Assert.That(latestMatch["perf_level_exp"]).IsEqualTo("300");
            await Assert.That(latestMatch["perf_level_delta"]).IsEqualTo("750");
        }
    }

    [Test]
    public async Task The_Post_Match_Screen_Of_A_Match_Without_Account_Experience_Is_Given_No_Progress()
    {
        (Account account, string cookie) = await SeedAuthenticatedAccount("level.none@kongor.com", "LevelNone");

        await RecordMatch(account, matchID: 1, experience: 6_000);
        await RecordMatch(account, matchID: 2, experience: 15_000, MatchType.AM_PUBLIC);

        IDictionary<object, object> match = await GetMatchPerformance(cookie, matchID: 2);

        using (Assert.Multiple())
        {
            await Assert.That(match["perf_level"]).IsEqualTo("2");
            await Assert.That(match["perf_level_exp"]).IsEqualTo("300");
            await Assert.That(match["perf_level_delta"]).IsEqualTo("0");
        }
    }

    [Test]
    public async Task Matches_Which_End_At_The_Same_Time_Both_Award_Their_Experience_To_The_User_Of_Both_Accounts()
    {
        const string hostAccountName = "LEVEL-HOST";
        const string hostPassword = "HOST-PASSWORD";

        SRPAuthenticationService service = new (webApplicationFactory);

        await service.CreateAccountWithSRPCredentials("level.host@kongor.com", hostAccountName, hostPassword);

        (Account account, string _) = await service.CreateAccountWithSRPCredentials("level.shared@kongor.com", "LevelShared", "DoesNotMatter123!");

        MatchInformation matchInformation = MatchDataHelper.BuildMatchInformation(MatchType.AM_MATCHMAKING);

        await webApplicationFactory.Services.GetRequiredService<IDatabase>().SetMatchInformation(matchInformation);

        Dictionary<string, string> submission = StatisticsSubmissionTestsHelper.BuildResubmission(hostAccountName, hostPassword, matchInformation.ServerID, matchInformation.MatchID);

        StatisticsSubmissionTestsHelper.AddLosingPlayer(submission, position: 0, account.Name, leaver: false, experience: 6_000);

        HttpClient httpClient = webApplicationFactory.CreateClient();

        using IServiceScope scope = webApplicationFactory.Services.CreateScope();
        using IServiceScope otherScope = webApplicationFactory.Services.CreateScope();

        MerrickContext databaseContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();
        MerrickContext otherDatabaseContext = otherScope.ServiceProvider.GetRequiredService<MerrickContext>();

        HttpResponseMessage response = await databaseContext.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            // The Statistics Of The Account Are Held Back, Which Stops The Submission After It Has Read The User And Before It Saves The User
            await using IDbContextTransaction transaction = await databaseContext.Database.BeginTransactionAsync();

            await databaseContext.AccountStatistics.Where(statistics => statistics.AccountID == account.ID)
                .ExecuteUpdateAsync(statistics => statistics.SetProperty(row => row.MatchesPlayed, row => row.MatchesPlayed));

            Task<HttpResponseMessage> submissionTask = httpClient.PostAsync("stats_requester.php", new FormUrlEncodedContent(submission));

            await Assert.That(await databaseContext.WaitUntilBlocking(TimeSpan.FromSeconds(30))).IsTrue();

            // The Match Of Another Account Of The User Awards Its Experience Meanwhile, Or Waits For The Submission To Do So First
            Task<int> otherAwardTask = otherDatabaseContext.Users.Where(user => user.ID == account.User.ID)
                .ExecuteUpdateAsync(user => user.SetProperty(row => row.TotalExperience, row => row.TotalExperience + 100));

            while (otherAwardTask.IsCompleted is false && await databaseContext.WaitUntilBlocking(TimeSpan.FromMilliseconds(100), requestCount: 2) is false) { }

            await transaction.CommitAsync();
            await otherAwardTask;

            return await submissionTask;
        });

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That((await LoadUser(account)).TotalExperience).IsEqualTo(400);
    }

    private async Task<(Account Account, string Cookie)> SeedAuthenticatedAccount(string emailAddress, string accountName)
    {
        SRPAuthenticationService service = new (webApplicationFactory);

        (Account account, string _) = await service.CreateAccountWithSRPCredentials(emailAddress, accountName, "DoesNotMatter123!");

        string cookie = Guid.NewGuid().ToString("N");

        IDatabase distributedCache = webApplicationFactory.Services.GetRequiredService<IDatabase>();

        await distributedCache.SetAccountNameForSessionCookie(cookie, accountName);

        return (account, cookie);
    }

    /// <summary>
    ///     Records a won match and applies its rewards, as statistics submission does.
    /// </summary>
    private async Task RecordMatch(Account account, int matchID, int experience, MatchType matchType = MatchType.AM_MATCHMAKING, bool isCasual = false, string map = "caldavar")
    {
        using IServiceScope scope = webApplicationFactory.Services.CreateScope();

        MerrickContext databaseContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

        Account trackedAccount = await databaseContext.Accounts.Include(candidate => candidate.User).SingleAsync(candidate => candidate.ID == account.ID);

        MatchInformation matchInformation = MatchDataHelper.BuildMatchInformation(matchType, isCasual, map);

        MatchStatistics matchStatistics = MatchDataHelper.BuildMatchStatistics(matchID, map);

        matchStatistics.MatchInformationSnapshot = System.Text.Json.JsonSerializer.Serialize(matchInformation);

        MatchParticipantStatistics participant = MatchDataHelper.BuildParticipant(account.ID, account.Name, groupNumber: 1, win: 1, matchID: matchID);

        participant.HeroIdentifier = "Hero_Accursed";
        participant.Experience = experience;

        await databaseContext.MatchStatistics.AddAsync(matchStatistics);
        await databaseContext.MatchParticipantStatistics.AddAsync(participant);

        await MatchCompletionRewardsHandler.Apply(databaseContext, NullLogger.Instance, trackedAccount, matchInformation, matchStatistics, participant, groupSize: 1);

        await databaseContext.SaveChangesAsync();
    }

    private async Task<User> LoadUser(Account account)
    {
        using IServiceScope scope = webApplicationFactory.Services.CreateScope();

        MerrickContext databaseContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

        return await databaseContext.Users.SingleAsync(candidate => candidate.ID == account.User.ID);
    }

    private async Task<IDictionary<object, object>> GetMatchPerformance(string cookie, int matchID)
    {
        HttpClient client = webApplicationFactory.CreateClient();

        HttpResponseMessage response = await client.PostAsync($"{ClientRequesterRoute}?f=get_match_stats", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["cookie"]   = cookie,
            ["match_id"] = matchID.ToString()
        }));

        await Assert.That(response.IsSuccessStatusCode).IsTrue();

        IDictionary<object, object> body = await PlinkoTestsHelper.DeserialisePhpResponse(response);

        // The Match And Its Only Participant Are Each Keyed By ID, And An Array With Consecutive Integer Keys Is Deserialised As A List
        List<object> matches = (List<object>) body["match_player_stats"];
        List<object> participants = (List<object>) matches.Single();

        return (IDictionary<object, object>) participants.Single();
    }
}
