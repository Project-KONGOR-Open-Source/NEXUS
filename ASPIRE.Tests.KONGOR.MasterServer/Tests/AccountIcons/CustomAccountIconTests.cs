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
    public async Task Every_Seeded_Account_Which_Selects_A_Custom_Icon_Has_A_Picture()
    {
        await SeedAccounts();

        List<Account> accounts = [.. (await QueryAccounts(account => true)).Where(account => account.SelectedStoreItems.Contains("ai.custom_icon:1"))];

        await Assert.That(accounts.Select(account => account.Name)).Contains("KONGOR").And.Contains("MODERATOR").And.Contains("GUEST-01");

        HttpClient httpClient = webApplicationFactory.CreateClient();

        using (Assert.Multiple())
        {
            foreach (Account account in accounts)
            {
                using HttpResponseMessage response = await httpClient.GetAsync(BuildIconPath(account.ID, slotID: 1));

                PictureInformation? picture = PictureFormat.Read(await response.Content.ReadAsByteArrayAsync());

                await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK).Because(account.Name);
                await Assert.That(picture).IsEqualTo(new PictureInformation("image/png", 128, 128)).Because(account.Name);
            }
        }
    }

    [Test]
    public async Task An_Icon_Which_The_Account_Does_Not_Select_Is_Not_Found()
    {
        await SeedAccounts();

        Account accountWithIcon = (await QueryAccounts(account => account.Name == "KONGOR")).Single();
        Account accountWithoutIcon = (await QueryAccounts(account => account.Name == "HOST")).Single();

        HttpClient httpClient = webApplicationFactory.CreateClient();

        using HttpResponseMessage otherSlotResponse = await httpClient.GetAsync(BuildIconPath(accountWithIcon.ID, slotID: 2));
        using HttpResponseMessage noIconResponse = await httpClient.GetAsync(BuildIconPath(accountWithoutIcon.ID, slotID: 1));

        using (Assert.Multiple())
        {
            await Assert.That(otherSlotResponse.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
            await Assert.That(noIconResponse.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        }
    }

    [Test]
    public async Task The_Seeded_Host_Accounts_Do_Not_Select_A_Custom_Icon()
    {
        await SeedAccounts();

        List<Account> hostAccounts = await QueryAccounts(account => account.Type == AccountType.ServerHost);

        using (Assert.Multiple())
        {
            await Assert.That(hostAccounts).IsNotEmpty();
            await Assert.That(hostAccounts.SelectMany(account => account.SelectedStoreItems).Where(item => item.StartsWith("ai.custom_icon"))).IsEmpty();
        }
    }

    [Test]
    public async Task A_Log_In_Sends_The_Address_Which_The_Client_Used_As_The_Address_Of_The_Icons()
    {
        SRPAuthenticationData authentication = await new SRPAuthenticationService(webApplicationFactory).AuthenticateWithSRP("icons@kongor.net", "IconViewer", "MyP@ssw0rd!");

        await Assert.That(authentication.CustomIconAddress).IsEqualTo(webApplicationFactory.CreateClient().BaseAddress?.GetLeftPart(UriPartial.Authority));
    }

    /// <summary>
    ///     Builds the path of an icon in the same way as the game client does.
    /// </summary>
    private static string BuildIconPath(int accountID, int slotID)
        => $"/icons/{accountID / 1_000_000}/{accountID % 1_000_000 / 1_000}/{accountID}/{slotID}.cai";

    private async Task SeedAccounts()
    {
        using IServiceScope scope = webApplicationFactory.Services.CreateScope();

        MerrickContext databaseContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

        await SeedDataHandlers.SeedUsers(databaseContext, CancellationToken.None, NullLogger.Instance);
        await SeedDataHandlers.SeedAccountsAndClans(databaseContext, CancellationToken.None, NullLogger.Instance);
    }

    private async Task<List<Account>> QueryAccounts(Expression<Func<Account, bool>> predicate)
    {
        using IServiceScope scope = webApplicationFactory.Services.CreateScope();

        return await scope.ServiceProvider.GetRequiredService<MerrickContext>().Accounts.Where(predicate).ToListAsync();
    }
}
