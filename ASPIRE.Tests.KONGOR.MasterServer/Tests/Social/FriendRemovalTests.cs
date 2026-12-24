namespace ASPIRE.Tests.KONGOR.MasterServer.Tests.Social;

/// <summary>
///     Integration tests for the "remove_buddy2" client requester command, which ends a friendship on both sides.
///     The game client takes the friend out of its list on every answer without an error, and only tells the chat server of the removal when the answer holds a notification ("CChatManager::ProcessRemoveBuddySuccess").
/// </summary>
public sealed class FriendRemovalTests(KONGORIntegrationWebApplicationFactory webApplicationFactory)
{
    private const string RemoveFriendRoute = "/client_requester.php?f=remove_buddy2";

    [Before(HookType.Test)]
    public Task Before_Each_Test()
        => webApplicationFactory.WithSQLServerContainer().WithDistributedCacheContainer().InitialiseAsync();

    [Test]
    [Arguments(true, true)]
    [Arguments(true, false)]
    [Arguments(false, true)]
    [Arguments(false, false)]
    public async Task A_Friendship_Is_Removed_From_Whichever_Side_Has_It(bool requesterHasFriend, bool friendHasRequester)
    {
        (string cookie, int requesterID) = await SeedSession("removal.requester@kongor.com", "RemovalAsker");
        (string _, int friendID) = await SeedSession("removal.friend@kongor.com", "RemovalFriend");
        (string _, int otherFriendID) = await SeedSession("removal.other@kongor.com", "RemovalOther");

        await AddFriends(requesterID, requesterHasFriend ? [friendID, otherFriendID] : [otherFriendID]);
        await AddFriends(friendID, friendHasRequester ? [requesterID, otherFriendID] : [otherFriendID]);

        IDictionary<object, object> body = await RemoveFriend(cookie, friendID);

        using (Assert.Multiple())
        {
            await Assert.That(body["remove_buddy"]).IsEqualTo("OK");
            await Assert.That(body.ContainsKey("notification")).IsEqualTo(requesterHasFriend || friendHasRequester);
            await Assert.That(await ReadFriendIDs(requesterID)).IsEquivalentTo([otherFriendID]);
            await Assert.That(await ReadFriendIDs(friendID)).IsEquivalentTo([otherFriendID]);
        }
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task A_Friendship_Which_Another_Service_Saves_During_A_Removal_Is_Kept(bool onTheSideOfTheRequester)
    {
        (string cookie, int requesterID) = await SeedSession("meeting.requester@kongor.com", "MeetingAsker");
        (string _, int friendID) = await SeedSession("meeting.friend@kongor.com", "MeetingFriend");
        (string _, int newFriendID) = await SeedSession("meeting.new@kongor.com", "MeetingNew");

        await AddFriends(requesterID, [friendID]);
        await AddFriends(friendID, [requesterID]);

        int changedAccountID = onTheSideOfTheRequester ? requesterID : friendID;

        await using AsyncServiceScope scope = webApplicationFactory.Services.CreateAsyncScope();

        MerrickContext databaseContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

        IDictionary<object, object> body = await databaseContext.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using IDbContextTransaction transaction = await databaseContext.Database.BeginTransactionAsync();

            // The Account Can Still Be Read, So The Removal Is Only Held Back Once It Wants To Change The Account
            await databaseContext.Database.SqlQuery<int>($"SELECT [ID] AS [Value] FROM [core].[Accounts] WITH (UPDLOCK) WHERE [ID] = {changedAccountID}").ToListAsync();

            Task<IDictionary<object, object>> removal = RemoveFriend(cookie, friendID);

            await Assert.That(await databaseContext.WaitUntilBlocking(TimeSpan.FromSeconds(30))).IsTrue();

            Account changedAccount = await databaseContext.Accounts.SingleAsync(account => account.ID == changedAccountID);

            changedAccount.FriendedPeers.Add(await CreateFriend(databaseContext, newFriendID));

            await databaseContext.SaveChangesAsync();

            await transaction.CommitAsync();

            return await removal;
        });

        using (Assert.Multiple())
        {
            await Assert.That(body["remove_buddy"]).IsEqualTo("OK");
            await Assert.That(await ReadFriendIDs(changedAccountID)).IsEquivalentTo([newFriendID]);
            await Assert.That(await ReadFriendIDs(onTheSideOfTheRequester ? friendID : requesterID)).IsEmpty();
        }
    }

    private async Task<IDictionary<object, object>> RemoveFriend(string cookie, int friendID)
    {
        HttpResponseMessage response = await PlinkoTestsHelper.PostForm(webApplicationFactory, RemoveFriendRoute, new () { ["cookie"] = cookie, ["buddy_id"] = friendID.ToString() });

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);

        return await PlinkoTestsHelper.DeserialisePhpResponse(response);
    }

    private async Task<(string Cookie, int AccountID)> SeedSession(string emailAddress, string accountName)
    {
        SRPAuthenticationService service = new (webApplicationFactory);

        (Account account, string _) = await service.CreateAccountWithSRPCredentials(emailAddress, accountName, "DoesNotMatter123!");

        string cookie = Guid.CreateVersion7().ToString();

        await webApplicationFactory.Services.GetRequiredService<IDatabase>().SetAccountNameForSessionCookie(cookie, accountName);

        return (cookie, account.ID);
    }

    /// <summary>
    ///     Adds the friends to the account's own list only, which is one side of each friendship.
    /// </summary>
    private async Task AddFriends(int accountID, params int[] friendIDs)
    {
        await using AsyncServiceScope scope = webApplicationFactory.Services.CreateAsyncScope();

        MerrickContext databaseContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

        Account account = await databaseContext.Accounts.SingleAsync(record => record.ID == accountID);

        foreach (int friendID in friendIDs)
            account.FriendedPeers.Add(await CreateFriend(databaseContext, friendID));

        await databaseContext.SaveChangesAsync();
    }

    private static async Task<FriendedPeer> CreateFriend(MerrickContext databaseContext, int friendID)
    {
        Account friend = await databaseContext.Accounts.SingleAsync(record => record.ID == friendID);

        return new FriendedPeer { ID = friend.ID, Name = friend.Name, ClanTag = null, FriendGroup = "DEFAULT" };
    }

    private async Task<List<int>> ReadFriendIDs(int accountID)
    {
        await using AsyncServiceScope scope = webApplicationFactory.Services.CreateAsyncScope();

        MerrickContext databaseContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

        Account account = await databaseContext.Accounts.SingleAsync(record => record.ID == accountID);

        return [.. account.FriendedPeers.Select(friend => friend.ID)];
    }
}
