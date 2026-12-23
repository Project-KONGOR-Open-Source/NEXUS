namespace ASPIRE.Tests.KONGOR.MasterServer.Tests.Statistics;

/// <summary>
///     Integration tests for the recent matches lookup of the client-requester endpoint, which backs the recent games search of the match replays screen and the latest match lookup of the match statistics screen.
/// </summary>
public sealed class MatchHistoryTests_Integration(KONGORIntegrationWebApplicationFactory webApplicationFactory)
{
    private const string ClientRequesterRoute = "client_requester.php";

    [Before(HookType.Test)]
    public Task Before_Each_Test()
        => webApplicationFactory.WithSQLServerContainer().WithDistributedCacheContainer().InitialiseAsync();

    [Test]
    public async Task Grab_Last_Matches_From_Nick_Without_A_Cookie_Returns_The_Most_Recent_Matches_First()
    {
        SRPAuthenticationService service = new (webApplicationFactory);

        (Account account, string _) = await service.CreateAccountWithSRPCredentials("recent.matches@kongor.com", "RecentMatches", "DoesNotMatter123!");

        // Match IDs Are Not Chronological, So The Older Match Is Given The Larger Match ID
        await SeedMatch(account, matchID: 2000, timestampRecorded: DateTimeOffset.UtcNow - TimeSpan.FromHours(2));
        await SeedMatch(account, matchID: 1000, timestampRecorded: DateTimeOffset.UtcNow - TimeSpan.FromHours(1));

        HttpClient client = webApplicationFactory.CreateClient();

        // The Client Submits This Request As A Form Without A Session Cookie
        HttpResponseMessage response = await client.PostAsync(ClientRequesterRoute, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["f"]        = "grab_last_matches_from_nick",
            ["nickname"] = "RecentMatches",
            ["hosttime"] = "123456"
        }));

        await Assert.That(response.IsSuccessStatusCode).IsTrue();

        IDictionary<object, object> body = await PlinkoTestsHelper.DeserialisePhpResponse(response);

        List<int> matchIDs = PlinkoTestsHelper.EnumeratePHPArrayValues(body["last_stats"]).Select(Convert.ToInt32).ToList();

        using (Assert.Multiple())
        {
            await Assert.That(matchIDs).IsEquivalentTo([1000, 2000], TUnit.Assertions.Enums.CollectionOrdering.Matching);
            await Assert.That(Convert.ToString(body["hosttime"])).IsEqualTo("123456");
        }
    }

    [Test]
    [Arguments("campaign",        new[] { 6, 1 })]
    [Arguments("campaign_casual", new[] { 2 })]
    [Arguments("player",          new[] { 3 })]
    [Arguments("other",           new[] { 5, 4 })]
    public async Task The_Match_History_Overview_Lists_The_Matches_Of_The_Requested_Kind(string table, int[] expectedMatchIDs)
    {
        string cookie = await SeedMatchesOfEveryKind("overview.kind@kongor.com", "OverviewKind");

        await Assert.That(await GetMatchHistoryOverview(cookie, "OverviewKind", table, limit: 100)).IsEquivalentTo(expectedMatchIDs, TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task The_Match_History_Overview_Fills_Its_Limit_With_Matches_Of_The_Requested_Kind()
    {
        string cookie = await SeedMatchesOfEveryKind("overview.limit@kongor.com", "OverviewLimit");

        using (Assert.Multiple())
        {
            await Assert.That(await GetMatchHistoryOverview(cookie, "OverviewLimit", "campaign", limit: 1)).IsEquivalentTo([6]);
            await Assert.That(await GetMatchHistoryOverview(cookie, "OverviewLimit", "campaign_casual", limit: 1)).IsEquivalentTo([2]);
        }
    }

    /// <summary>
    ///     Seeds one match of each kind, and a second normal one, of which each is newer than the one before, and returns the cookie of the player's session.
    /// </summary>
    private async Task<string> SeedMatchesOfEveryKind(string emailAddress, string accountName)
    {
        SRPAuthenticationService service = new (webApplicationFactory);

        (Account account, string _) = await service.CreateAccountWithSRPCredentials(emailAddress, accountName, "DoesNotMatter123!");

        MatchInformation[] matches =
        [
            MatchDataHelper.BuildMatchInformation(MatchType.AM_MATCHMAKING),
            MatchDataHelper.BuildMatchInformation(MatchType.AM_MATCHMAKING, isCasual: true),
            MatchDataHelper.BuildMatchInformation(MatchType.AM_PUBLIC),
            MatchDataHelper.BuildMatchInformation(MatchType.AM_MATCHMAKING_MIDWARS, map: "midwars"),
            MatchDataHelper.BuildMatchInformation(MatchType.AM_MATCHMAKING_BOTMATCH),
            MatchDataHelper.BuildMatchInformation(MatchType.AM_MATCHMAKING)
        ];

        for (int index = 0; index < matches.Length; index++)
            await SeedMatch(account, matchID: index + 1, timestampRecorded: DateTimeOffset.UtcNow - TimeSpan.FromHours(matches.Length - index), matches[index]);

        string cookie = Guid.NewGuid().ToString("N");

        await webApplicationFactory.Services.GetRequiredService<IDatabase>().SetAccountNameForSessionCookie(cookie, accountName);

        return cookie;
    }

    private async Task<List<int>> GetMatchHistoryOverview(string cookie, string accountName, string table, int limit)
    {
        HttpResponseMessage response = await webApplicationFactory.CreateClient().PostAsync(ClientRequesterRoute, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["f"]        = "match_history_overview",
            ["cookie"]   = cookie,
            ["nickname"] = accountName,
            ["table"]    = table,
            ["num"]      = $"{limit}"
        }));

        await Assert.That(response.IsSuccessStatusCode).IsTrue();

        IDictionary<object, object> body = await PlinkoTestsHelper.DeserialisePhpResponse(response);

        return [.. body.Where(entry => entry.Key is string key && Regex.IsMatch(key, "^m[0-9]+$"))
            .Select(entry => Convert.ToInt32(((IDictionary<object, object>) entry.Value)["match_id"]))];
    }

    private async Task SeedMatch(Account account, int matchID, DateTimeOffset timestampRecorded, MatchInformation? matchInformation = null)
    {
        using IServiceScope scope = webApplicationFactory.Services.CreateScope();

        MerrickContext databaseContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

        MatchStatistics matchStatistics = MatchDataHelper.BuildMatchStatistics(matchID);

        matchStatistics.TimestampRecorded = timestampRecorded;
        matchStatistics.MatchInformationSnapshot = matchInformation is null ? null : System.Text.Json.JsonSerializer.Serialize(matchInformation);

        MatchParticipantStatistics participant = MatchDataHelper.BuildParticipant(account.ID, account.Name, groupNumber: 1, win: 1, matchID: matchID, publicMatch: 1, rankedMatch: 0);

        await databaseContext.MatchStatistics.AddAsync(matchStatistics);
        await databaseContext.MatchParticipantStatistics.AddAsync(participant);

        Account trackedAccount = await databaseContext.Accounts.Include(candidate => candidate.User).SingleAsync(candidate => candidate.ID == account.ID);

        await MatchCompletionRewardsHandler.Apply(databaseContext, NullLogger.Instance, trackedAccount, matchInformation, matchStatistics, participant, groupSize: 1);

        await databaseContext.SaveChangesAsync();
    }
}
