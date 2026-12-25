namespace ASPIRE.Tests.KONGOR.MasterServer.Tests.Statistics;

/// <summary>
///     Integration tests for the seasonal rank reported by the statistics of the client-requester endpoint, which the client turns into the rank name and the rank icon of the player profile, and for the leaderboard position which the client shows beside the rank name of an Immortal player.
/// </summary>
public sealed class SeasonStatisticsTests_Integration(KONGORIntegrationWebApplicationFactory webApplicationFactory)
{
    private const string ClientRequesterRoute = "client_requester.php";

    private const double RankedSkillRating = 1800;

    private const string Password = "DoesNotMatter123!";

    [Before(HookType.Test)]
    public Task Before_Each_Test()
        => webApplicationFactory.WithSQLServerContainer().WithDistributedCacheContainer().InitialiseAsync();

    [Test]
    [Arguments("campaign", true)]
    [Arguments("campaign_casual", false)]
    public async Task Show_Stats_Reports_The_Season_Medal_As_The_Current_And_Highest_Level(string table, bool placementsCompleted)
    {
        (Account account, string cookie) = await SeedRankedAccount("season.stats@kongor.com", "SeasonStats");

        HttpResponseMessage response = await webApplicationFactory.CreateClient().PostAsync(ClientRequesterRoute, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["f"]        = "show_stats",
            ["nickname"] = account.Name,
            ["cookie"]   = cookie,
            ["table"]    = table
        }));

        await Assert.That(response.IsSuccessStatusCode).IsTrue();

        IDictionary<object, object> body = await PlinkoTestsHelper.DeserialisePhpResponse(response);

        // The Client Translates The Level Into A Rank Name ("player_compaign_level_name_S7_{Level}"), So It Must Be The Season Medal Rather Than The Account Level, And No Medal Is Awarded During Placements
        string expectedLevel = placementsCompleted ? ((int) RankExtensions.GetRank(RankedSkillRating)).ToString() : ((int) Rank.NO_MEDAL).ToString();

        using (Assert.Multiple())
        {
            await Assert.That(Convert.ToString(body["current_level"])).IsEqualTo(expectedLevel);
            await Assert.That(Convert.ToString(body["highest_level_current"])).IsEqualTo(expectedLevel);
        }
    }

    [Test]
    [Arguments("player")]
    [Arguments("ranked")]
    [Arguments("casual")]
    [Arguments("campaign")]
    [Arguments("campaign_casual")]
    public async Task Show_Stats_Reports_The_Matches_Of_Both_Seasons_Whichever_Kind_Is_Shown(string table)
    {
        (Account account, string cookie) = await SeedRankedAccount("season.both@kongor.com", "SeasonBoth");

        using (IServiceScope scope = webApplicationFactory.Services.CreateScope())
        {
            MerrickContext databaseContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

            await databaseContext.AccountStatistics.Where(statistics => statistics.AccountID == account.ID && statistics.Type == AccountStatisticsType.Matchmaking)
                .ExecuteUpdateAsync(statistics => statistics.SetProperty(row => row.MatchesPlayed, 31).SetProperty(row => row.MatchesDisconnected, 4));

            await databaseContext.AccountStatistics.Where(statistics => statistics.AccountID == account.ID && statistics.Type == AccountStatisticsType.MatchmakingCasual)
                .ExecuteUpdateAsync(statistics => statistics.SetProperty(row => row.MatchesPlayed, 27).SetProperty(row => row.MatchesDisconnected, 3));
        }

        HttpResponseMessage response = await webApplicationFactory.CreateClient().PostAsync(ClientRequesterRoute, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["f"]        = "show_stats",
            ["nickname"] = account.Name,
            ["cookie"]   = cookie,
            ["table"]    = table
        }));

        await Assert.That(response.IsSuccessStatusCode).IsTrue();

        IDictionary<object, object> body = await PlinkoTestsHelper.DeserialisePhpResponse(response);

        string? GetField(string name)
            => body.TryGetValue(name, out object? value) ? Convert.ToString(value) : null;

        using (Assert.Multiple())
        {
            await Assert.That(GetField("curr_season_cam_games_played")).IsEqualTo("31");
            await Assert.That(GetField("curr_season_cam_discos")).IsEqualTo("4");
            await Assert.That(GetField("curr_season_cam_cs_games_played")).IsEqualTo("27");
            await Assert.That(GetField("curr_season_cam_cs_discos")).IsEqualTo("3");
        }
    }

    [Test]
    public async Task Show_Stats_Reports_A_Highest_Medal_Above_The_Current_Medal_After_Rating_Losses()
    {
        (Account account, string cookie) = await SeedRankedAccount("season.highest@kongor.com", "SeasonHighest");

        using (IServiceScope scope = webApplicationFactory.Services.CreateScope())
        {
            MerrickContext databaseContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

            AccountStatistics rankedStatistics = await databaseContext.AccountStatistics.SingleAsync(statistics => statistics.AccountID == account.ID && statistics.Type == AccountStatisticsType.Matchmaking);

            rankedStatistics.HighestMedal = Rank.IMMORTAL;

            await databaseContext.SaveChangesAsync();
        }

        HttpResponseMessage response = await webApplicationFactory.CreateClient().PostAsync(ClientRequesterRoute, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["f"]        = "show_stats",
            ["nickname"] = account.Name,
            ["cookie"]   = cookie,
            ["table"]    = "campaign"
        }));

        await Assert.That(response.IsSuccessStatusCode).IsTrue();

        IDictionary<object, object> body = await PlinkoTestsHelper.DeserialisePhpResponse(response);

        using (Assert.Multiple())
        {
            await Assert.That(Convert.ToString(body["current_level"])).IsEqualTo(((int) RankExtensions.GetRank(RankedSkillRating)).ToString());
            await Assert.That(Convert.ToString(body["highest_level_current"])).IsEqualTo(((int) Rank.IMMORTAL).ToString());
        }
    }

    [Test]
    [Arguments("campaign", AccountStatisticsType.Matchmaking)]
    [Arguments("campaign_casual", AccountStatisticsType.MatchmakingCasual)]
    public async Task Show_Stats_Reports_The_Leaderboard_Position_As_The_Current_Ranking_And_No_Highest_Ranking(string table, AccountStatisticsType type)
    {
        (Account account, string cookie) = await SeedRankedAccount("season.ranking@kongor.com", "SeasonRanking");
        (Account higherAccount, string _) = await SeedRankedAccount("season.higher@kongor.com", "SeasonHigher");

        await SetSeasonStatistics(higherAccount, type, 2000);
        await SetSeasonStatistics(account, type, 1960);

        HttpResponseMessage response = await webApplicationFactory.CreateClient().PostAsync(ClientRequesterRoute, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["f"]        = "show_stats",
            ["nickname"] = account.Name,
            ["cookie"]   = cookie,
            ["table"]    = table
        }));

        await Assert.That(response.IsSuccessStatusCode).IsTrue();

        IDictionary<object, object> body = await PlinkoTestsHelper.DeserialisePhpResponse(response);

        using (Assert.Multiple())
        {
            await Assert.That(Convert.ToInt32(body["current_ranking"])).IsEqualTo(2);

            // Nothing Records The Best Position Of A Season
            await Assert.That(body["highest_ranking"]).IsNull();
        }
    }

    [Test]
    public async Task Get_Match_Stats_Reports_The_Leaderboard_Position_Of_An_Immortal_Player()
    {
        (Account account, string cookie) = await SeedRankedAccount("season.match@kongor.com", "SeasonMatch");
        (Account higherAccount, string _) = await SeedRankedAccount("season.top@kongor.com", "SeasonTop");

        await SetSeasonStatistics(higherAccount, AccountStatisticsType.Matchmaking, 2000);
        await SetSeasonStatistics(account, AccountStatisticsType.Matchmaking, 1960);

        await SeedRankedMatch(account, matchID: 1);

        HttpResponseMessage response = await webApplicationFactory.CreateClient().PostAsync($"{ClientRequesterRoute}?f=get_match_stats", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["cookie"]   = cookie,
            ["match_id"] = "1"
        }));

        await Assert.That(response.IsSuccessStatusCode).IsTrue();

        IDictionary<object, object> body = await PlinkoTestsHelper.DeserialisePhpResponse(response);

        IDictionary<object, object> playerRow = (IDictionary<object, object>) PlinkoTestsHelper.EnumeratePHPArrayValues(body["match_player_stats"]).Select(matchPlayers => PlinkoTestsHelper.EnumeratePHPArrayValues(matchPlayers).Single()).Single();

        IDictionary<object, object> campaignInformation = (IDictionary<object, object>) playerRow["campaign_info"];

        await Assert.That(Convert.ToString(campaignInformation["ranking"])).IsEqualTo("2");
    }

    [Test]
    public async Task Show_Simple_Stats_Reports_The_Season_Medal_As_The_Current_Level()
    {
        (Account account, string cookie) = await SeedRankedAccount("season.simple@kongor.com", "SeasonSimple");

        HttpResponseMessage response = await webApplicationFactory.CreateClient().PostAsync($"{ClientRequesterRoute}?f=show_simple_stats", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["cookie"]   = cookie,
            ["nickname"] = account.Name
        }));

        await Assert.That(response.IsSuccessStatusCode).IsTrue();

        IDictionary<object, object> body = await PlinkoTestsHelper.DeserialisePhpResponse(response);

        IDictionary<object, object> normalSeason = (IDictionary<object, object>) body["season_normal"];
        IDictionary<object, object> casualSeason = (IDictionary<object, object>) body["season_casual"];

        using (Assert.Multiple())
        {
            await Assert.That(Convert.ToInt32(normalSeason["current_level"])).IsEqualTo((int) RankExtensions.GetRank(RankedSkillRating));
            await Assert.That(Convert.ToInt32(casualSeason["current_level"])).IsEqualTo((int) Rank.NO_MEDAL);
        }
    }

    [Test]
    public async Task A_Login_Reports_The_Season_Medals()
    {
        (Account account, string _) = await SeedRankedAccount("season.login@kongor.com", "SeasonLogin", skillRating: 1500);

        SRPAuthenticationData login = await new SRPAuthenticationService(webApplicationFactory).PerformFullAuthentication(account, Password);

        IDictionary<object, object> accountInformation = login.AccountInformation ?? throw new InvalidOperationException("The Login Response Carries No Account Information");

        using (Assert.Multiple())
        {
            await Assert.That(Convert.ToInt32(accountInformation["campaign_normal_medal"])).IsEqualTo((int) Rank.SILVER_3);
            await Assert.That(Convert.ToInt32(accountInformation["campaign_casual_medal"])).IsEqualTo((int) Rank.NO_MEDAL);
        }
    }

    [Test]
    public async Task An_Account_Without_Season_Statistics_Has_No_Medals_And_Is_Still_In_Its_Placements()
    {
        (Account account, string _) = await SeedRankedAccount("season.missing@kongor.com", "SeasonMissing", skillRating: 1500);

        using (IServiceScope scope = webApplicationFactory.Services.CreateScope())
        {
            MerrickContext databaseContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

            await databaseContext.AccountStatistics.Where(statistics => statistics.AccountID == account.ID).ExecuteDeleteAsync();
        }

        SRPAuthenticationData login = await new SRPAuthenticationService(webApplicationFactory).PerformFullAuthentication(account, Password);

        IDictionary<object, object> accountInformation = login.AccountInformation ?? throw new InvalidOperationException("The Login Response Carries No Account Information");

        HttpResponseMessage response = await webApplicationFactory.CreateClient().PostAsync($"{ClientRequesterRoute}?f=show_simple_stats", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["cookie"]   = login.Cookie ?? string.Empty,
            ["nickname"] = account.Name
        }));

        await Assert.That(response.IsSuccessStatusCode).IsTrue();

        IDictionary<object, object> body = await PlinkoTestsHelper.DeserialisePhpResponse(response);

        using (Assert.Multiple())
        {
            await Assert.That(Convert.ToInt32(accountInformation["campaign_normal_medal"])).IsEqualTo((int) Rank.NO_MEDAL);
            await Assert.That(Convert.ToInt32(accountInformation["campaign_casual_medal"])).IsEqualTo((int) Rank.NO_MEDAL);

            foreach (IDictionary<object, object> season in new[] { body["season_normal"], body["season_casual"] }.Cast<IDictionary<object, object>>())
            {
                await Assert.That(Convert.ToInt32(season["is_placement"])).IsEqualTo(1);
                await Assert.That(Convert.ToInt32(season["current_level"])).IsEqualTo((int) Rank.NO_MEDAL);
            }
        }
    }

    [Test]
    public async Task Show_Simple_Stats_Logs_A_Missing_Season_Statistics_Row_As_A_Bug()
    {
        (Account account, string cookie) = await SeedRankedAccount("season.bug@kongor.com", "SeasonBug");

        using (IServiceScope scope = webApplicationFactory.Services.CreateScope())
        {
            MerrickContext databaseContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

            await databaseContext.AccountStatistics.Where(statistics => statistics.AccountID == account.ID && statistics.Type == AccountStatisticsType.Matchmaking).ExecuteDeleteAsync();
        }

        RecordingLogger<ClientRequesterController> logger = new ();

        await using WebApplicationFactory<KONGORAssemblyMarker> factory = webApplicationFactory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.AddSingleton<ILogger<ClientRequesterController>>(logger)));

        HttpResponseMessage response = await factory.CreateClient().PostAsync($"{ClientRequesterRoute}?f=show_simple_stats", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["cookie"]   = cookie,
            ["nickname"] = account.Name
        }));

        await Assert.That(response.IsSuccessStatusCode).IsTrue();

        List<string> errors = [.. logger.Entries.Where(entry => entry.Level is LogLevel.Error).Select(entry => entry.Message)];

        await Assert.That(errors).IsEquivalentTo([$"[BUG] No Matchmaking Statistics Found For Account ID {account.ID}"]);
    }

    /// <summary>
    ///     Seeds an account that has completed its ranked placement matches but is still in its casual placement matches, with an authenticated session.
    /// </summary>
    private async Task<(Account Account, string Cookie)> SeedRankedAccount(string emailAddress, string accountName, double skillRating = RankedSkillRating)
    {
        SRPAuthenticationService service = new (webApplicationFactory);

        (Account account, string _) = await service.CreateAccountWithSRPCredentials(emailAddress, accountName, Password);

        string cookie = Guid.NewGuid().ToString("N");

        await webApplicationFactory.Services.GetRequiredService<IDatabase>().SetAccountNameForSessionCookie(cookie, account.Name);

        using IServiceScope scope = webApplicationFactory.Services.CreateScope();

        MerrickContext databaseContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

        AccountStatistics rankedStatistics = await databaseContext.AccountStatistics.SingleAsync(statistics => statistics.AccountID == account.ID && statistics.Type == AccountStatisticsType.Matchmaking);
        AccountStatistics casualStatistics = await databaseContext.AccountStatistics.SingleAsync(statistics => statistics.AccountID == account.ID && statistics.Type == AccountStatisticsType.MatchmakingCasual);

        rankedStatistics.SkillRating = skillRating;
        rankedStatistics.PlacementMatchesData = "110101";

        casualStatistics.SkillRating = skillRating;
        casualStatistics.PlacementMatchesData = "11";

        // Statistics Submission Never Leaves The Highest Medal Below The Current Medal
        rankedStatistics.HighestMedal = rankedStatistics.CurrentMedal();
        casualStatistics.HighestMedal = casualStatistics.CurrentMedal();

        // An Account Level That Is Not A Valid Medal Distinguishes The Season Medal From The Account Level
        User user = await databaseContext.Users.SingleAsync(candidate => candidate.ID == account.User.ID);

        user.TotalExperience = 22_211_000;

        await databaseContext.SaveChangesAsync();

        return (account, cookie);
    }

    /// <summary>
    ///     Gives the account's statistics row of the given type the given rating, with its placement matches completed.
    /// </summary>
    private async Task SetSeasonStatistics(Account account, AccountStatisticsType type, double skillRating)
    {
        using IServiceScope scope = webApplicationFactory.Services.CreateScope();

        MerrickContext databaseContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

        AccountStatistics statistics = await databaseContext.AccountStatistics.SingleAsync(candidate => candidate.AccountID == account.ID && candidate.Type == type);

        statistics.SkillRating = skillRating;
        statistics.PlacementMatchesData = "110101";

        await databaseContext.SaveChangesAsync();
    }

    /// <summary>
    ///     Seeds a ranked match which the account played, with the match information snapshot which the match statistics are built from.
    /// </summary>
    private async Task SeedRankedMatch(Account account, int matchID)
    {
        using IServiceScope scope = webApplicationFactory.Services.CreateScope();

        MerrickContext databaseContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

        MatchStatistics matchStatistics = MatchDataHelper.BuildMatchStatistics(matchID);

        matchStatistics.MatchInformationSnapshot = System.Text.Json.JsonSerializer.Serialize(MatchDataHelper.BuildMatchInformation(MatchType.AM_MATCHMAKING));

        await databaseContext.MatchStatistics.AddAsync(matchStatistics);
        await databaseContext.MatchParticipantStatistics.AddAsync(MatchDataHelper.BuildParticipant(account.ID, account.Name, groupNumber: 1, win: 1, matchID: matchID, publicMatch: 0, rankedMatch: 1));

        await databaseContext.SaveChangesAsync();
    }
}
