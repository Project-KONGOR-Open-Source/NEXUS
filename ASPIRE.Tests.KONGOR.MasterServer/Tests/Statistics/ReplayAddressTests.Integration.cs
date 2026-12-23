namespace ASPIRE.Tests.KONGOR.MasterServer.Tests.Statistics;

/// <summary>
///     Integration tests for the replay addresses in the statistics of a match, which the client downloads the replay from.
/// </summary>
public sealed class ReplayAddressTests_Integration(KONGORIntegrationWebApplicationFactory webApplicationFactory)
{
    private const string ClientRequesterRoute = "client_requester.php";

    [Before(HookType.Test)]
    public Task Before_Each_Test()
        => webApplicationFactory.WithSQLServerContainer().WithDistributedCacheContainer().InitialiseAsync();

    // The Gateway Ends HTTPS And Forwards The Request Over Plain HTTP, With The Scheme Which The Client Used In A Header
    [Test]
    [Arguments("http://localhost", null, "http")]
    [Arguments("https://localhost", null, "https")]
    [Arguments("http://localhost", "https", "https")]
    public async Task Get_Match_Stats_Names_Replay_Addresses_With_The_Scheme_Which_The_Client_Used(string requestedAddress, string? forwardedScheme, string expectedScheme)
    {
        (Account account, string _) = await new SRPAuthenticationService(webApplicationFactory).CreateAccountWithSRPCredentials("replay.address@kongor.com", "ReplayAddress", "DoesNotMatter123!");

        string cookie = Guid.NewGuid().ToString("N");

        await webApplicationFactory.Services.GetRequiredService<IDatabase>().SetAccountNameForSessionCookie(cookie, account.Name);

        MatchStatistics matchStatistics = await SeedMatch(account);

        webApplicationFactory.ClientOptions.BaseAddress = new Uri(requestedAddress);

        HttpClient httpClient = webApplicationFactory.CreateClient();

        if (forwardedScheme is not null)
            httpClient.DefaultRequestHeaders.Add("X-Forwarded-Proto", forwardedScheme);

        HttpResponseMessage response = await httpClient.PostAsync($"{ClientRequesterRoute}?f=get_match_stats", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["cookie"]   = cookie,
            ["match_id"] = $"{matchStatistics.MatchID}"
        }));

        await Assert.That(response.IsSuccessStatusCode).IsTrue();

        IDictionary<object, object> body = await PlinkoTestsHelper.DeserialisePhpResponse(response);

        IDictionary<object, object> matchSummary = (IDictionary<object, object>) PlinkoTestsHelper.EnumeratePHPArrayValues(body["match_summ"]).Single();

        string expectedAddress = $"{expectedScheme}://localhost/replays/{matchStatistics.ServerID}/M{matchStatistics.MatchID}.honreplay";

        using (Assert.Multiple())
        {
            await Assert.That(Convert.ToString(matchSummary["url"])).IsEqualTo(expectedAddress);
            await Assert.That(Convert.ToString(matchSummary["s3_url"])).IsEqualTo(expectedAddress);
        }
    }

    private async Task<MatchStatistics> SeedMatch(Account account)
    {
        using IServiceScope scope = webApplicationFactory.Services.CreateScope();

        MerrickContext databaseContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

        MatchStatistics matchStatistics = MatchDataHelper.BuildMatchStatistics();

        matchStatistics.MatchInformationSnapshot = System.Text.Json.JsonSerializer.Serialize(MatchDataHelper.BuildMatchInformation(MatchType.AM_PUBLIC));

        await databaseContext.MatchStatistics.AddAsync(matchStatistics);
        await databaseContext.MatchParticipantStatistics.AddAsync(MatchDataHelper.BuildParticipant(account.ID, account.Name, groupNumber: 1, win: 1));

        await databaseContext.SaveChangesAsync();

        return matchStatistics;
    }
}
