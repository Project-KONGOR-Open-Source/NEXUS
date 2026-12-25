namespace ASPIRE.Tests.KONGOR.MasterServer.Tests.Social;

/// <summary>
///     Integration tests for the list of friends which the login response carries, from which the game client names a player's friends.
/// </summary>
public sealed class FriendListTests(KONGORIntegrationWebApplicationFactory webApplicationFactory)
{
    private const string Password = "SecurePassword123!";

    [Before(HookType.Test)]
    public Task Before_Each_Test()
        => webApplicationFactory.WithSQLServerContainer().WithDistributedCacheContainer().InitialiseAsync();

    [Test]
    [Arguments(null, "NEWT", "NEWT")]
    [Arguments("OLDT", "NEWT", "NEWT")]
    [Arguments("OLDT", null, "")]
    [Arguments("SAME", "SAME", "SAME")]
    public async Task A_Friend_Is_Listed_With_The_Tag_Of_The_Clan_Which_They_Are_In_Now(string? tagWhenBefriended, string? presentTag, string listedTag)
    {
        SRPAuthenticationService authentication = new (webApplicationFactory);

        (Account player, _) = await authentication.CreateAccountWithSRPCredentials("friend.player@kongor.com", "FriendPlayer", Password);
        (Account friend, _) = await authentication.CreateAccountWithSRPCredentials("friend.friend@kongor.com", "FriendFriend", Password);

        using (IServiceScope scope = webApplicationFactory.Services.CreateScope())
        {
            MerrickContext merrickContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

            Account savedPlayer = await merrickContext.Accounts.SingleAsync(account => account.ID == player.ID);

            savedPlayer.FriendedPeers = [new FriendedPeer { ID = friend.ID, Name = friend.Name, ClanTag = tagWhenBefriended, FriendGroup = "DEFAULT" }];

            if (presentTag is not null)
            {
                Account savedFriend = await merrickContext.Accounts.SingleAsync(account => account.ID == friend.ID);

                savedFriend.Clan = new Clan { Name = "Present Clan", Tag = presentTag };
                savedFriend.ClanTier = ClanTier.Leader;
            }

            await merrickContext.SaveChangesAsync();
        }

        SRPAuthenticationData login = await authentication.PerformFullAuthentication(player, Password);

        await Assert.That(login.Success).IsTrue();

        IDictionary<object, object>? listedFriend = login.Friends?.Values.Single() as IDictionary<object, object>;

        using (Assert.Multiple())
        {
            await Assert.That(listedFriend?["nickname"]).IsEqualTo(friend.Name);
            await Assert.That(listedFriend?["clan_tag"]).IsEqualTo(listedTag);
        }
    }
}
