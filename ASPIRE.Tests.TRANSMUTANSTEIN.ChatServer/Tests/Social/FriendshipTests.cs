namespace ASPIRE.Tests.TRANSMUTANSTEIN.ChatServer.Tests.Social;

/// <summary>
///     Tests for who counts as a player's friend while they are online, which decides who is told of the player's status and name.
///     A session loads the player's friends when they log in, and friendships begin and end while it lasts.
/// </summary>
[NotInParallel(nameof(ChatServerHost))]
public sealed class FriendshipTests(ServiceContainerContext containerContext)
{
    /// <summary>
    ///     How long the answer to a command is awaited.
    /// </summary>
    private static readonly TimeSpan FrameTimeout = TimeSpan.FromSeconds(10);

    [Test]
    [Arguments(true, 0)]
    [Arguments(true, 1)]
    [Arguments(false, 0)]
    [Arguments(false, 1)]
    public async Task Players_Who_Become_Friends_While_Online_Are_Told_Of_Each_Others_Status(bool approves, int leaverIndex)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        List<ConnectedPlayer> players = await ConnectPlayers(host, areFriends: false);

        try
        {
            await Send(players[0], ChatTestProtocol.BuildFriendAdd(players[1].AccountName));

            // Two Players Who Have Asked Each Other Are Friends Without An Approval
            await Send(players[1], approves ? ChatTestProtocol.BuildFriendApprove(players[0].AccountName) : ChatTestProtocol.BuildFriendAdd(players[0].AccountName));

            await Assert.That(await IsToldOfDisconnection(players[1 - leaverIndex], players[leaverIndex])).IsTrue();
        }

        finally
        {
            Disconnect(players);
        }
    }

    [Test]
    [Arguments(0)]
    [Arguments(1)]
    public async Task Players_Who_Stop_Being_Friends_While_Online_Are_Not_Told_Of_Each_Others_Status(int leaverIndex)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        List<ConnectedPlayer> players = await ConnectPlayers(host, areFriends: true);

        try
        {
            // The Master Server Saves The Removal On Both Sides Before The Game Client Tells The Chat Server
            await SaveNoFriends(host, players);

            await Send(players[0], ChatTestProtocol.BuildFriendRemoveNotify(players[1].AccountID));

            await Assert.That(await IsToldOfDisconnection(players[1 - leaverIndex], players[leaverIndex])).IsFalse();
        }

        finally
        {
            Disconnect(players);
        }
    }

    [Test]
    public async Task A_Removal_Which_Is_Not_Saved_Ends_No_Friendship()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        List<ConnectedPlayer> players = await ConnectPlayers(host, areFriends: true);

        try
        {
            await Send(players[0], ChatTestProtocol.BuildFriendRemoveNotify(players[1].AccountID));

            await Assert.That(await IsToldOfDisconnection(players[1], players[0])).IsTrue();
        }

        finally
        {
            Disconnect(players);
        }
    }

    private static async Task<List<ConnectedPlayer>> ConnectPlayers(ChatServerHost host, bool areFriends)
    {
        (_, int firstAccountID, string firstAccountName, string firstCookie) = await ChatTestData.SeedPlayer(host);
        (_, int secondAccountID, string secondAccountName, string secondCookie) = await ChatTestData.SeedPlayer(host);

        if (areFriends)
            await ChatTestData.SeedFriendship(host.Services, (firstAccountID, firstAccountName), (secondAccountID, secondAccountName));

        return
        [
            new ConnectedPlayer(firstAccountID, firstAccountName, await host.ConnectAndAuthenticateClientAsync(firstAccountID, firstAccountName, firstCookie, "127.0.0.1")),
            new ConnectedPlayer(secondAccountID, secondAccountName, await host.ConnectAndAuthenticateClientAsync(secondAccountID, secondAccountName, secondCookie, "127.0.0.1"))
        ];
    }

    /// <summary>
    ///     Sends a request, and waits until the chat server has carried it out.
    /// </summary>
    private static async Task Send(ConnectedPlayer player, ChatBuffer request)
    {
        await ChatTestProtocol.WriteFrame(player.Stream, request);

        await ReadPendingFrames(player);
    }

    /// <summary>
    ///     Reads every frame up to the answer to a ping, by when the chat server has carried out everything which the player sent before.
    /// </summary>
    private static async Task<List<(ushort Command, ChatBuffer Frame)>> ReadPendingFrames(ConnectedPlayer player)
    {
        await ChatTestProtocol.WriteFrame(player.Stream, ChatTestProtocol.BuildPing());

        List<(ushort Command, ChatBuffer Frame)> frames = await ChatTestProtocol.ReadCommandsUntil(player.Stream, ChatProtocol.Bidirectional.NET_CHAT_PONG, FrameTimeout);

        await Assert.That(frames.LastOrDefault().Command).IsEqualTo(ChatProtocol.Bidirectional.NET_CHAT_PONG);

        return frames;
    }

    /// <summary>
    ///     Disconnects the leaver, and returns whether the witness is told of it.
    /// </summary>
    private static async Task<bool> IsToldOfDisconnection(ConnectedPlayer witness, ConnectedPlayer leaver)
    {
        await ReadPendingFrames(witness);

        leaver.Client.Dispose();

        // A Session Which Ends Tells The Player's Friends Before It Is Removed
        await Assert.That(await ChatTestProtocol.WaitUntil(() => Context.ClientChatSessions.ContainsKey(leaver.AccountName) is false, FrameTimeout)).IsTrue();

        return (await ReadPendingFrames(witness))
            .Any(frame => frame.Command is ChatProtocol.Command.CHAT_CMD_UPDATE_STATUS && frame.Frame.ReadInt32() == leaver.AccountID);
    }

    /// <summary>
    ///     Saves that the players have no friends any more, as the master server does on both sides when one of two friends removes the other.
    /// </summary>
    private static async Task SaveNoFriends(ChatServerHost host, List<ConnectedPlayer> players)
    {
        await using AsyncServiceScope scope = host.Services.CreateAsyncScope();

        MerrickContext databaseContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

        List<int> accountIDs = [.. players.Select(player => player.AccountID)];

        foreach (Account account in await databaseContext.Accounts.Where(account => accountIDs.Contains(account.ID)).ToListAsync())
            account.FriendedPeers.Clear();

        await databaseContext.SaveChangesAsync();
    }

    private static void Disconnect(List<ConnectedPlayer> players)
    {
        foreach (ConnectedPlayer player in players)
            player.Client.Dispose();
    }
}
