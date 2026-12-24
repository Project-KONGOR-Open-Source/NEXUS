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

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task A_Friendship_Which_Begins_Or_Ends_During_A_Log_In_Counts_For_The_New_Session(bool begins)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        List<ConnectedPlayer> players = await ConnectPlayers(host, areFriends: begins is false);

        try
        {
            ConnectedPlayer friend = players[0];

            await ReadPendingFrames(friend);

            ConnectedPlayer player = await ConnectAgain(host, players[1], async () =>
            {
                if (begins)
                    await ChatTestData.SeedFriendship(host.Services, (players[0].AccountID, players[0].AccountName), (players[1].AccountID, players[1].AccountName));

                else
                    await SaveNoFriends(host, players);
            });

            players.Add(player);

            await ReadPendingFrames(player);

            List<ChatProtocol.ChatClientStatus> statuses = await ReadStatuses(witness: friend, player);

            using (Assert.Multiple())
            {
                await Assert.That(player.Session.IsFriendOrClanMember(friend.Session)).IsEqualTo(begins);
                await Assert.That(statuses.Contains(ChatProtocol.ChatClientStatus.CHAT_CLIENT_STATUS_CONNECTED)).IsEqualTo(begins);
            }
        }

        finally
        {
            Disconnect(players);
        }
    }

    [Test]
    public async Task A_Player_Whose_Session_Is_Ended_During_Its_Log_In_Is_Not_Announced_As_Connected()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        // A Database Context Of Its Own, Because The Host's Database Contexts Retry Failed Commands, Which Rules Out A Transaction Begun Outside Them
        await using MerrickContext databaseContext = new (new DbContextOptionsBuilder<MerrickContext>().UseSqlServer(host.DatabaseConnectionString).Options);

        List<ConnectedPlayer> players = await ConnectPlayers(host, areFriends: true);

        // Its Own Context Is Used First, So That The Observer Only Follows Those Of The Host
        await databaseContext.Database.OpenConnectionAsync();

        using DatabaseContextObserver databaseContextObserver = new (host.DatabaseConnectionString);

        try
        {
            IDbContextTransaction? transaction = null;

            ConnectedPlayer player = await ConnectAgain(host, players[1], async () =>
            {
                transaction = await databaseContext.Database.BeginTransactionAsync();

                // A Change Of The Accounts Table's Schema, Which Is Rolled Back, Holds Back Every Query For An Account
                await databaseContext.Database.ExecuteSqlRawAsync("ALTER TABLE [core].[Accounts] ADD [HeldByTest] INT NULL");
            },
            waitUntilOnline: false);

            players.Add(player);

            await Assert.That(await databaseContext.WaitUntilBlocking(FrameTimeout)).IsTrue();

            // Another Log-In Of The Same User Ends The Session In This Way
            await player.Session.Terminate();

            await transaction!.DisposeAsync();

            // The Log-In Releases Its Database Context Once It Has Been Carried Out
            await Assert.That(await ChatTestProtocol.WaitUntil(() => databaseContextObserver.LiveContextsCount is 0, FrameTimeout)).IsTrue();

            List<ChatProtocol.ChatClientStatus> statuses = await ReadStatuses(witness: players[0], player);

            await Assert.That(statuses.LastOrDefault()).IsEqualTo(ChatProtocol.ChatClientStatus.CHAT_CLIENT_STATUS_DISCONNECTED);
        }

        finally
        {
            Disconnect(players);
        }
    }

    [Test]
    public async Task A_Session_Is_Not_Given_Friends_Which_Were_Read_Before_Those_Which_It_Has()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        HeldReading reading = new ();

        await using MerrickContext heldContext = new (new DbContextOptionsBuilder<MerrickContext>().UseSqlServer(host.DatabaseConnectionString).AddInterceptors(reading).Options);
        await using AsyncServiceScope scope = host.Services.CreateAsyncScope();

        List<ConnectedPlayer> players = await ConnectPlayers(host, areFriends: true);

        try
        {
            Task earlierUpdate = Friend.UpdateSessions(heldContext, players[0].AccountID);

            await reading.HasRead.Task.WaitAsync(FrameTimeout);

            await SaveNoFriends(host, players);

            Task laterUpdate = Friend.UpdateSessions(scope.ServiceProvider.GetRequiredService<MerrickContext>(), players[0].AccountID);

            // The Later Update Overtakes The Earlier One Here, Unless It Has To Wait For It
            await Task.WhenAny(laterUpdate, Task.Delay(TimeSpan.FromMilliseconds(500)));

            reading.MayGoOn.SetResult();

            await Task.WhenAll(earlierUpdate, laterUpdate);

            await Assert.That(players[0].Session.Account.FriendedPeers).IsEmpty();
        }

        finally
        {
            Disconnect(players);
        }
    }

    [Test]
    public async Task Many_Friendships_Which_Begin_At_The_Same_Time_Are_All_Kept()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        List<ConnectedPlayer> players = await ConnectPlayers(host, areFriends: false, count: 9);

        try
        {
            for (int round = 0; round < 10; round++)
            {
                await SaveNoFriends(host, players);

                foreach (ConnectedPlayer friend in players.Skip(1))
                    await Send(players[0], ChatTestProtocol.BuildFriendAdd(friend.AccountName));

                await Task.WhenAll(players.Skip(1).Select(friend => Send(friend, ChatTestProtocol.BuildFriendApprove(players[0].AccountName))));

                using (Assert.Multiple())
                {
                    await Assert.That(await ReadSavedFriendIDs(host, players[0])).IsEquivalentTo(players.Skip(1).Select(friend => friend.AccountID));
                    await Assert.That(players[0].Session.Account.FriendedPeers.Select(friend => friend.ID)).IsEquivalentTo(players.Skip(1).Select(friend => friend.AccountID));
                }
            }
        }

        finally
        {
            Disconnect(players);
        }
    }

    private static async Task<List<ConnectedPlayer>> ConnectPlayers(ChatServerHost host, bool areFriends, int count = 2)
    {
        List<(int AccountID, string AccountName, string Cookie)> seededPlayers = [];

        for (int index = 0; index < count; index++)
        {
            (_, int accountID, string accountName, string cookie) = await ChatTestData.SeedPlayer(host);

            seededPlayers.Add((accountID, accountName, cookie));
        }

        if (areFriends)
            await ChatTestData.SeedFriendship(host.Services, (seededPlayers[0].AccountID, seededPlayers[0].AccountName), (seededPlayers[1].AccountID, seededPlayers[1].AccountName));

        List<ConnectedPlayer> players = [];

        foreach ((int accountID, string accountName, string cookie) in seededPlayers)
            players.Add(new ConnectedPlayer(accountID, accountName, await host.ConnectAndAuthenticateClientAsync(accountID, accountName, cookie, "127.0.0.1")));

        return players;
    }

    /// <summary>
    ///     Connects the player once more, and runs the action after the log-in has loaded the player's account and before it registers the new session.
    ///     An earlier session, whose game client has stopped reading, holds the log-in up in between, because the log-in ends that session first and waits for what it still has to send.
    /// </summary>
    private static async Task<ConnectedPlayer> ConnectAgain(ChatServerHost host, ConnectedPlayer player, Func<Task> action, bool waitUntilOnline = true)
    {
        Account account = player.Session.Account;

        player.Client.Dispose();

        await Assert.That(await ChatTestProtocol.WaitUntil(() => Context.ClientChatSessions.ContainsKey(player.AccountName) is false, FrameTimeout)).IsTrue();

        await using RunningClientSession earlierSession = RunningClientSession.Start(account);

        // More Than The Connection Holds While Nobody Reads From It
        for (int notice = 0; notice < 200; notice++)
            earlierSession.Session.SendNotice("Test", new string('-', 1000));

        Context.ClientChatSessions[player.AccountName] = earlierSession.Session;

        string cookie = Guid.CreateVersion7().ToString();

        await ChatTestData.SeedClientSessionCookie(host.Services, cookie, player.AccountName);

        Task<TcpClient> connecting = host.ConnectAndAuthenticateClientAsync(player.AccountID, player.AccountName, cookie, "127.0.0.1", waitUntilOnline);

        await Assert.That(await ChatTestProtocol.WaitUntil(() => Context.ClientChatSessions.ContainsKey(player.AccountName) is false, FrameTimeout)).IsTrue();

        await action();

        await earlierSession.ReadUntilCommand(ChatProtocol.Command.CHAT_CMD_LOGOUT);

        return player with { Client = await connecting };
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
    ///     Reads every change of the player's status which the witness has been told of and has not read yet.
    /// </summary>
    private static async Task<List<ChatProtocol.ChatClientStatus>> ReadStatuses(ConnectedPlayer witness, ConnectedPlayer player)
        => [.. (await ReadPendingFrames(witness))
            .Where(frame => frame.Command is ChatProtocol.Command.CHAT_CMD_UPDATE_STATUS && frame.Frame.ReadInt32() == player.AccountID)
            .Select(frame => (ChatProtocol.ChatClientStatus) frame.Frame.ReadInt8())];

    private static async Task<List<int>> ReadSavedFriendIDs(ChatServerHost host, ConnectedPlayer player)
    {
        await using AsyncServiceScope scope = host.Services.CreateAsyncScope();

        MerrickContext databaseContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

        Account account = await databaseContext.Accounts.SingleAsync(account => account.ID == player.AccountID);

        return [.. account.FriendedPeers.Select(friend => friend.ID)];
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

/// <summary>
///     Holds the first query of a database context back after it has been carried out, and before its rows are handed over.
/// </summary>
file sealed class HeldReading : DbCommandInterceptor
{
    public TaskCompletionSource HasRead { get; } = new (TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource MayGoOn { get; } = new (TaskCreationOptions.RunContinuationsAsynchronously);

    public override async ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
    {
        HasRead.TrySetResult();

        await MayGoOn.Task;

        return result;
    }
}
