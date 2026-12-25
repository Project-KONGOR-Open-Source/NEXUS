namespace ASPIRE.Tests.KONGOR.MasterServer.Tests.AccountIcons;

/// <summary>
///     Tests for the custom account icons, which the game client downloads from the address it receives when it logs in.
/// </summary>
public sealed class CustomAccountIconTests(KONGORIntegrationWebApplicationFactory webApplicationFactory)
{
    [Before(HookType.Test)]
    public Task Before_Each_Test()
        => webApplicationFactory.WithSQLServerContainer().WithDistributedCacheContainer().InitialiseAsync();

    [Test]
    public async Task Every_Seeded_Account_Shows_The_Picture_Of_Its_Kind()
    {
        await SeedAccounts();

        List<Account> accounts = await QueryAccounts(account => true);

        HttpClient httpClient = webApplicationFactory.CreateClient();

        Dictionary<string, List<string>> accountNamesByPicture = [];

        using (Assert.Multiple())
        {
            foreach (Account account in accounts)
            {
                using HttpResponseMessage response = await httpClient.GetAsync(BuildIconPath(account.ID, GetSelectedSlotID(account)));

                byte[] content = await response.Content.ReadAsByteArrayAsync();

                await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK).Because(account.Name);
                await Assert.That(PictureFormat.Read(content)).IsEqualTo(new PictureInformation("image/png", 128, 128)).Because(account.Name);

                string picture = Convert.ToHexString(SHA256.HashData(content));

                if (accountNamesByPicture.TryAdd(picture, [account.Name]) is false)
                    accountNamesByPicture[picture].Add(account.Name);
            }
        }

        IEnumerable<string> guestAccountNames = Enumerable.Range(1, 50).Select(number => $"GUEST-{number:D2}");

        string[] expectedGroups = [ "KONGOR, ONGOR", "GOPO", "HOST", "SERVER", "MODERATOR", string.Join(", ", guestAccountNames), "OPERATOR" ];

        await Assert.That(accountNamesByPicture.Values.Select(names => string.Join(", ", names.Order(StringComparer.Ordinal)))).IsEquivalentTo(expectedGroups);
    }

    [Test]
    public async Task An_Icon_Is_Found_When_The_User_Owns_It_And_Not_Otherwise()
    {
        await SeedAccounts();

        Account account = (await QueryAccounts(account => account.Name == "GOPO")).Single();
        Account accountOfTheSameUser = (await QueryAccounts(account => account.Name == "KONGOR")).Single();
        Account accountOfAnotherUser = (await QueryAccounts(account => account.Name == "GUEST-01")).Single();

        HttpClient httpClient = webApplicationFactory.CreateClient();

        // The Vault Shows Every Icon Which The User Owns, Whichever Of Them The Account Selects
        using HttpResponseMessage ownedResponse = await httpClient.GetAsync(BuildIconPath(account.ID, GetSelectedSlotID(accountOfTheSameUser)));
        using HttpResponseMessage notOwnedResponse = await httpClient.GetAsync(BuildIconPath(account.ID, GetSelectedSlotID(accountOfAnotherUser)));
        using HttpResponseMessage noAccountResponse = await httpClient.GetAsync(BuildIconPath(accountID: 1_002_003, GetSelectedSlotID(account)));

        using (Assert.Multiple())
        {
            await Assert.That(ownedResponse.StatusCode).IsEqualTo(HttpStatusCode.OK);
            await Assert.That(notOwnedResponse.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
            await Assert.That(noAccountResponse.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        }
    }

    // The Gateway Ends HTTPS And Forwards The Request Over Plain HTTP, With The Scheme Which The Client Used In A Header
    [Test]
    [Arguments("http://localhost", null, "http://localhost")]
    [Arguments("https://localhost", null, "https://localhost")]
    [Arguments("http://localhost", "https", "https://localhost")]
    public async Task A_Log_In_Sends_The_Address_Which_The_Client_Used_As_The_Address_Of_The_Icons(string requestedAddress, string? forwardedScheme, string expectedAddress)
    {
        webApplicationFactory.ClientOptions.BaseAddress = new Uri(requestedAddress);

        SRPAuthenticationData authentication = await new SRPAuthenticationService(webApplicationFactory).AuthenticateWithSRP("icons@kongor.net", "IconViewer", "MyP@ssw0rd!", forwardedScheme: forwardedScheme);

        await Assert.That(authentication.CustomIconAddress).IsEqualTo(expectedAddress);
    }

    /// <summary>
    ///     Builds the path of an icon in the same way as the game client does.
    /// </summary>
    private static string BuildIconPath(int accountID, int slotID)
        => $"/icons/{accountID / 1_000_000}/{accountID % 1_000_000 / 1_000}/{accountID}/{slotID}.cai";

    /// <summary>
    ///     Returns the slot of the custom icon which the account selects, or 0 when it selects none, as the game client reads it.
    /// </summary>
    private static int GetSelectedSlotID(Account account)
        => account.Icon.StartsWith("ai.custom_icon:") ? int.Parse(account.Icon.Split(':').Last()) : 0;

    private async Task SeedAccounts()
    {
        using IServiceScope scope = webApplicationFactory.Services.CreateScope();

        MerrickContext databaseContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

        await SeedDataHandlers.SeedUsers(databaseContext, CancellationToken.None, NullLogger.Instance);
        await SeedDataHandlers.SeedAccountsAndClans(databaseContext, CancellationToken.None, NullLogger.Instance);
        await SeedDataHandlers.SeedOperator(databaseContext, CancellationToken.None, NullLogger.Instance);
    }

    private async Task<List<Account>> QueryAccounts(Expression<Func<Account, bool>> predicate)
    {
        using IServiceScope scope = webApplicationFactory.Services.CreateScope();

        return await scope.ServiceProvider.GetRequiredService<MerrickContext>().Accounts.Where(predicate).ToListAsync();
    }
}
