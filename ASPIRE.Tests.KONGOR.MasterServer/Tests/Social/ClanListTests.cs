namespace ASPIRE.Tests.KONGOR.MasterServer.Tests.Social;

/// <summary>
///     Integration tests for the "clan_list" client requester command, from whose answer the game client fills its clan list once its player has joined a clan.
///     The game client sends the request without a session cookie, so none of these requests carry one.
/// </summary>
public sealed class ClanListTests(KONGORIntegrationWebApplicationFactory webApplicationFactory)
{
    private const string ClanListRoute = "/client_requester.php?f=clan_list";

    [Before(HookType.Test)]
    public Task Before_Each_Test()
        => webApplicationFactory.WithSQLServerContainer().WithDistributedCacheContainer().InitialiseAsync();

    [Test]
    public async Task Every_Member_Of_The_Clan_Is_Listed_With_Their_Rank_And_Nothing_Else()
    {
        int leaderID = await SeedAccount("list.leader@kongor.com", "ListLeader");
        int officerID = await SeedAccount("list.officer@kongor.com", "ListOfficer");
        int memberID = await SeedAccount("list.member@kongor.com", "ListMember");
        int outsiderID = await SeedAccount("list.outsider@kongor.com", "ListOutsider");

        int clanID = await CreateClan("Listed Clan", "LIST", (leaderID, ClanTier.Leader), (officerID, ClanTier.Officer), (memberID, ClanTier.Member));

        await CreateClan("Other Clan", "OTHR", (outsiderID, ClanTier.Leader));

        HttpResponseMessage response = await RequestClanList(new () { ["clan_id"] = clanID.ToString() });

        IDictionary<object, object> body = await PlinkoTestsHelper.DeserialisePhpResponse(response);

        List<string> members = [.. PlinkoTestsHelper.EnumeratePHPArrayValues(body["clan_roster"])
            .Select(member => string.Join(", ", ((IDictionary<object, object>) member).Select(field => $"{field.Key}={field.Value}")))];

        using (Assert.Multiple())
        {
            await Assert.That(body.Keys).IsEquivalentTo(new object[] { "clan_roster" });

            await Assert.That(members).IsEquivalentTo(
            [
                $"rank=Leader, nickname=ListLeader, account_id={leaderID}",
                $"rank=Officer, nickname=ListOfficer, account_id={officerID}",
                $"rank=Member, nickname=ListMember, account_id={memberID}"
            ]);
        }
    }

    [Test]
    public async Task The_Members_Are_Numbered_From_0_As_The_Game_Client_Reads_Them()
    {
        int leaderID = await SeedAccount("keys.leader@kongor.com", "KeysLeader");
        int memberID = await SeedAccount("keys.member@kongor.com", "KeysMember");

        int clanID = await CreateClan("Keys Clan", "KEYS", (leaderID, ClanTier.Leader), (memberID, ClanTier.Member));

        HttpResponseMessage response = await RequestClanList(new () { ["clan_id"] = clanID.ToString() });

        string body = await response.Content.ReadAsStringAsync();

        // The Game Client Asks For One Number After The Other, And Stops At The First One Which Is Missing ("CChatManager::ProcessClanUpdateSuccess")
        using (Assert.Multiple())
        {
            await Assert.That(body).StartsWith(@"a:1:{s:11:""clan_roster"";a:2:{i:0;a:3:{s:4:""rank"";s:");
            await Assert.That(body).Contains(@"}i:1;a:3:{s:4:""rank"";s:");
        }
    }

    [Test]
    public async Task A_Disbanded_Clan_Has_No_List()
    {
        int leaderID = await SeedAccount("gone.leader@kongor.com", "GoneLeader");

        int clanID = await CreateClan("Gone Clan", "GONE", (leaderID, ClanTier.Leader));

        await DisbandClan(clanID);

        await AssertHasNoList(new () { ["clan_id"] = clanID.ToString() });
    }

    [Test]
    [Arguments("2147483647")]
    [Arguments("0")]
    [Arguments("-1")]
    [Arguments("99999999999999999999")]
    [Arguments("clan")]
    [Arguments("")]
    public async Task An_Unknown_Or_Malformed_Clan_Has_No_List(string clanID)
        => await AssertHasNoList(new () { ["clan_id"] = clanID });

    [Test]
    public async Task A_Request_Without_A_Clan_Has_No_List()
        => await AssertHasNoList(new () { ["another_field"] = "1" });

    /// <summary>
    ///     The game client leaves its clan list as it is when the answer holds an error.
    /// </summary>
    private async Task AssertHasNoList(Dictionary<string, string> fields)
    {
        HttpResponseMessage response = await RequestClanList(fields);

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);

        IDictionary<object, object> body = await PlinkoTestsHelper.DeserialisePhpResponse(response);

        await Assert.That(body.Keys).IsEquivalentTo(new object[] { "error" });
    }

    private async Task<HttpResponseMessage> RequestClanList(Dictionary<string, string> fields)
        => await PlinkoTestsHelper.PostForm(webApplicationFactory, ClanListRoute, fields);

    private async Task<int> SeedAccount(string emailAddress, string accountName)
    {
        SRPAuthenticationService service = new (webApplicationFactory);

        (Account account, string _) = await service.CreateAccountWithSRPCredentials(emailAddress, accountName, "DoesNotMatter123!");

        return account.ID;
    }

    private async Task<int> CreateClan(string clanName, string clanTag, params (int AccountID, ClanTier Tier)[] members)
    {
        await using AsyncServiceScope scope = webApplicationFactory.Services.CreateAsyncScope();

        MerrickContext databaseContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

        Clan clan = new () { Name = clanName, Tag = clanTag };

        await databaseContext.Clans.AddAsync(clan);

        foreach ((int accountID, ClanTier tier) in members)
        {
            Account account = await databaseContext.Accounts.SingleAsync(record => record.ID == accountID);

            account.Clan = clan;
            account.ClanTier = tier;
        }

        await databaseContext.SaveChangesAsync();

        return clan.ID;
    }

    private async Task DisbandClan(int clanID)
    {
        await using AsyncServiceScope scope = webApplicationFactory.Services.CreateAsyncScope();

        MerrickContext databaseContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

        Clan clan = await databaseContext.Clans.Include(clan => clan.Members).SingleAsync(clan => clan.ID == clanID);

        foreach (Account member in clan.Members.ToList())
        {
            member.Clan = null;
            member.ClanTier = ClanTier.None;
        }

        databaseContext.Clans.Remove(clan);

        await databaseContext.SaveChangesAsync();
    }
}
