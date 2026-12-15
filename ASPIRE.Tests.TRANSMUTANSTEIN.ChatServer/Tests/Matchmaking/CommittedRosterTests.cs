namespace ASPIRE.Tests.TRANSMUTANSTEIN.ChatServer.Tests.Matchmaking;

/// <summary>
///     Tests for sending every player who was committed to a match to it once it is announced, however they left their group since the match was given to its match server, because the match server keeps their places and waits for them.
///     Every match removes the locks which its announcement wrote, because every chat server host shares the unprefixed distributed cache while each host's database restarts its identifiers.
/// </summary>
[NotInParallel(nameof(ChatServerHost))]
public sealed class CommittedRosterTests(ServiceContainerContext containerContext)
{
    private const string RemoteIP = "127.0.0.1";

    /// <summary>
    ///     How long a frame or a change which is expected is awaited.
    /// </summary>
    private static readonly TimeSpan FrameTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    ///     How long the frames which a player receives are collected, which is shorter than <see cref="MatchLockService.ReturnResendInterval"/>, so that a reminder is never mistaken for a second send.
    /// </summary>
    private static readonly TimeSpan QuietPeriod = TimeSpan.FromSeconds(2);

    /// <summary>
    ///     How a player leaves their group after a match was found for it.
    /// </summary>
    public enum Departure
    {
        JoinedAnotherParty,
        Left,
        CreatedGroup,
        ChatReconnected
    }

    [Test]
    [Arguments(Departure.JoinedAnotherParty, 2)]
    [Arguments(Departure.Left, 2)]
    [Arguments(Departure.CreatedGroup, 2)]
    [Arguments(Departure.ChatReconnected, 2)]
    [Arguments(Departure.ChatReconnected, 1)]
    public async Task A_Player_Who_Left_Their_Group_Before_The_Announcement_Is_Locked_And_Sent_Once(Departure departure, int memberCount)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount);
        using ConnectedParty opponents = await ConnectedParty.Seed(host, memberCount);
        using ConnectedParty otherParty = await ConnectedParty.Seed(host, memberCount: 1);

        await using CommittedMatch match = await CommittedMatch.Give(host, party, opponents);

        ConnectedPlayer player = await Depart(host, party, otherParty, departure);

        using TcpClient client = player.Client;

        MatchmakingGroup? group = MatchmakingService.GetMatchmakingGroup(player.AccountID);

        await match.Announce();

        List<(ushort Command, ChatBuffer Frame)> frames = await ReadFrames(player);

        using (Assert.Multiple())
        {
            await Assert.That(MatchesSentTo(frames)).IsEquivalentTo([match.MatchID]);
            await Assert.That(Notices(frames)).IsEquivalentTo([MatchLockService.MatchStartedMessage]);
            await Assert.That(await match.GetLockedAccountID(player)).IsEqualTo(player.AccountID);

            // The Group Which The Player Is In By Now Is Kept, Because Their Game Client Has Not Acted On The Send Yet
            await Assert.That(MatchmakingService.GetMatchmakingGroup(player.AccountID)).IsEqualTo(group);
        }

        foreach (ConnectedPlayer otherPlayer in party.Players.Concat(opponents.Players).Where(otherPlayer => otherPlayer.AccountID != player.AccountID))
        {
            List<(ushort Command, ChatBuffer Frame)> otherFrames = await ReadFrames(otherPlayer);

            using (Assert.Multiple())
            {
                await Assert.That(MatchesSentTo(otherFrames)).IsEquivalentTo([match.MatchID]);
                await Assert.That(Notices(otherFrames)).IsEmpty();
                await Assert.That(await match.GetLockedAccountID(otherPlayer)).IsEqualTo(otherPlayer.AccountID);
            }
        }
    }

    [Test]
    public async Task A_Player_Who_Is_Offline_At_The_Announcement_Is_Locked_And_The_Others_Are_Sent()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2);
        using ConnectedParty opponents = await ConnectedParty.Seed(host, memberCount: 2);

        await using CommittedMatch match = await CommittedMatch.Give(host, party, opponents);

        await Disconnect(party.Players[1]);

        // An Error For The Player Who Is Offline Would Surface Here
        await match.ProcessAnnouncement(host.Services.GetRequiredService<MatchLockService>());

        await Assert.That(await match.GetLockedAccountID(party.Players[1])).IsEqualTo(party.Players[1].AccountID);

        foreach (ConnectedPlayer otherPlayer in opponents.Players.Prepend(party.Players[0]))
            await Assert.That(MatchesSentTo(await ReadFrames(otherPlayer))).IsEquivalentTo([match.MatchID]);
    }

    [Test]
    public async Task A_Player_Who_Left_Their_Group_Is_Sent_Although_Their_Lock_Could_Not_Be_Written()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2);
        using ConnectedParty opponents = await ConnectedParty.Seed(host, memberCount: 2);

        await using CommittedMatch match = await CommittedMatch.Give(host, party, opponents);

        ConnectedPlayer player = await Depart(host, party, opponents, Departure.Left);

        MatchLockService matchLockService = new (DispatchProxy.Create<IDatabase, UnreachableDistributedCache>(), host.Services.GetRequiredService<MatchServerReconnectQuery>(), NullLogger<MatchLockService>.Instance);

        await Assert.That(async () => await match.ProcessAnnouncement(matchLockService)).Throws<RedisConnectionException>();

        foreach (ConnectedPlayer sentPlayer in party.Players.Concat(opponents.Players))
            await Assert.That(MatchesSentTo(await ReadFrames(sentPlayer))).IsEquivalentTo([match.MatchID]);

        await Assert.That(await match.GetLockedAccountID(player)).IsNull();
    }

    /// <summary>
    ///     A co-op match locks nobody, but its match server waits for its players all the same.
    /// </summary>
    [Test]
    public async Task A_Player_Who_Left_A_Co_Op_Party_Before_The_Announcement_Is_Sent_Once()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2, ChatProtocol.TMMType.TMM_TYPE_COOP);

        await using SpawnedMatch match = await SpawnedMatch.Spawn(host, party);

        ConnectedPlayer player = await Depart(host, party, party, Departure.Left);

        await match.Announce();

        List<(ushort Command, ChatBuffer Frame)> frames = await ReadFrames(player);

        using (Assert.Multiple())
        {
            await Assert.That(MatchesSentTo(frames).Count).IsEqualTo(1);
            await Assert.That(Notices(frames)).IsEquivalentTo([MatchLockService.MatchStartedMessage]);
            await Assert.That(await host.Services.GetRequiredService<IDatabase>().GetMatchLock(player.Session.Account.User.ID)).IsNull();
        }
    }

    /// <summary>
    ///     A match which is found for the party would wait in vain for the player, who is in another match by then.
    /// </summary>
    [Test]
    public async Task A_Party_Which_Is_Queued_Leaves_The_Queue_When_A_Player_Who_Joined_It_Is_Sent_To_Another_Match()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2);
        using ConnectedParty opponents = await ConnectedParty.Seed(host, memberCount: 2);
        using ConnectedParty otherParty = await ConnectedParty.Seed(host, memberCount: 1);

        await using CommittedMatch match = await CommittedMatch.Give(host, party, opponents);

        ConnectedPlayer player = await Depart(host, party, otherParty, Departure.JoinedAnotherParty);

        foreach (MatchmakingGroupMember member in otherParty.Group.Members)
        {
            member.IsReady = true;
            member.LoadingPercent = 100;
        }

        otherParty.Group.QueueStartTime = DateTimeOffset.UtcNow;

        await match.Announce();

        List<(ushort Command, ChatBuffer Frame)> playerFrames = await ReadFrames(player);
        List<(ushort Command, ChatBuffer Frame)> leaderFrames = await ReadFrames(otherParty.Players[0]);

        using (Assert.Multiple())
        {
            await Assert.That(MatchesSentTo(playerFrames)).IsEquivalentTo([match.MatchID]);
            await Assert.That(leaderFrames.Any(frame => frame.Command is ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_LEAVE_QUEUE)).IsTrue();
            await Assert.That(Notices(leaderFrames)).IsEquivalentTo([MatchmakingGroup.MemberInGameMessage(player.Session.Account.NameWithClanTag)]);
            await Assert.That(otherParty.Group.IsQueued).IsFalse();
            await Assert.That(otherParty.Group.Leader.IsReady).IsFalse();
            await Assert.That(otherParty.Group.Members.Any(member => member.Account.ID == player.AccountID)).IsTrue();
        }
    }

    /// <summary>
    ///     Makes the last player of the party leave it in the given way, and returns the player with the connection which they have then, once the chat server has handled it.
    /// </summary>
    private static async Task<ConnectedPlayer> Depart(ChatServerHost host, ConnectedParty party, ConnectedParty otherParty, Departure departure)
    {
        ConnectedPlayer player = party.Players[^1];

        switch (departure)
        {
            case Departure.JoinedAnotherParty:
                await ChatTestProtocol.WriteFrame(player.Stream, ChatTestProtocol.BuildGroupJoin(otherParty.Players[0].AccountName));
                break;

            case Departure.Left:
                await ChatTestProtocol.WriteFrame(player.Stream, ChatTestProtocol.BuildGroupLeave());
                break;

            case Departure.CreatedGroup:
                await ChatTestProtocol.WriteFrame(player.Stream, ChatTestProtocol.BuildGroupCreate(ChatProtocol.TMMType.TMM_TYPE_PVP));
                break;

            case Departure.ChatReconnected:
                await Disconnect(player);

                string cookie = Guid.CreateVersion7().ToString();

                await ChatTestData.SeedClientSessionCookie(host.Services, cookie, player.AccountName);

                return player with { Client = await host.ConnectAndAuthenticateClientAsync(player.AccountID, player.AccountName, cookie, RemoteIP) };

            default:
                throw new ArgumentOutOfRangeException(nameof(departure), departure, "Unknown Departure");
        }

        bool departed = await ChatTestProtocol.WaitUntil(() =>
        {
            MatchmakingGroup? group = MatchmakingService.GetMatchmakingGroup(player.AccountID);

            return departure is Departure.Left ? group is null : group is not null && group != party.Group;
        }, FrameTimeout);

        return departed ? player : throw new InvalidOperationException(@$"Account ""{player.AccountName}"" Did Not Leave Its Group Within The Timeout");
    }

    /// <summary>
    ///     Closes the player's connection, and returns once the chat server has ended their session.
    /// </summary>
    private static async Task Disconnect(ConnectedPlayer player)
    {
        player.Client.Dispose();

        if (await ChatTestProtocol.WaitUntil(() => Context.ClientChatSessions.ContainsKey(player.AccountName) is false, FrameTimeout) is false)
            throw new InvalidOperationException(@$"The Session Of Account ""{player.AccountName}"" Did Not End Within The Timeout");
    }

    /// <summary>
    ///     Reads what the player receives for the length of <see cref="QuietPeriod"/>, or until the player is told that the match server could not be joined, which never happens once the match was announced.
    /// </summary>
    private static async Task<List<(ushort Command, ChatBuffer Frame)>> ReadFrames(ConnectedPlayer player)
        => await ChatTestProtocol.ReadCommandsUntil(player.Stream, ChatProtocol.Command.CHAT_CMD_SERVER_NOT_IDLE, QuietPeriod);

    /// <summary>
    ///     Returns the ID of the match of every send to a match among the frames.
    ///     Reading a frame moves it, so it is called once for each list of frames.
    /// </summary>
    private static List<int> MatchesSentTo(List<(ushort Command, ChatBuffer Frame)> frames)
        => [.. frames.Where(frame => frame.Command is ChatProtocol.Command.CHAT_CMD_AUTO_MATCH_CONNECT).Select(frame => ChatTestProtocol.ParseAutoMatchConnect(frame.Frame).MatchID)];

    /// <summary>
    ///     Returns the message of every notice among the frames.
    ///     Reading a frame moves it, so it is called once for each list of frames.
    /// </summary>
    private static List<string> Notices(List<(ushort Command, ChatBuffer Frame)> frames)
        => [.. frames.Where(frame => frame.Command is ChatProtocol.Command.CHAT_CMD_MESSAGE_ALL).Select(frame => ChatTestProtocol.ParseNotice(frame.Frame).Message)];
}

/// <summary>
///     A competitive match between two parties which was given to a match server of its own, and which the match server announces when the test makes it.
///     Disposing it removes the match, its locks, and the match server.
/// </summary>
file sealed class CommittedMatch(IDatabase distributedCacheStore, MatchmakingMatch match, int serverID, TcpClient matchServer) : IAsyncDisposable
{
    /// <summary>
    ///     How long the chat server may take to handle the announcement.
    /// </summary>
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <summary>
    ///     The ID which the match server announces the match with.
    /// </summary>
    public int MatchID { get; } = Random.Shared.Next(1_000_000, int.MaxValue);

    /// <summary>
    ///     Gives the match between the two parties to a new match server, as the match broker does once it has matched them.
    /// </summary>
    public static async Task<CommittedMatch> Give(ChatServerHost host, ConnectedParty legionParty, ConnectedParty hellbourneParty)
    {
        IDatabase distributedCacheStore = host.Services.GetRequiredService<IDatabase>();

        (int hostAccountID, string hostAccountName) = await ChatTestData.SeedAccount(host.Services, AccountType.ServerHost);

        int serverID = ChatTestData.NextSeededServerID();
        string cookie = Guid.CreateVersion7().ToString();

        await ChatTestData.SeedMatchServer(host.Services, serverID, hostAccountID, hostAccountName, cookie);

        TcpClient matchServer = await host.ConnectAndAuthenticateMatchServerAsync(serverID, cookie);

        MatchServer registeredMatchServer = await distributedCacheStore.GetMatchServerByID(serverID)
            ?? throw new InvalidOperationException(@$"Match Server ID ""{serverID}"" Is Not Registered");

        // The Groups Are Matched Without Being Queued, So That The Broker Of The Host Does Not Match Them Too
        MatchmakingMatch match = MatchmakingMatch.FromTeams
        (
            MatchmakingTeam.FromGroups([legionParty.Group], teamSize: legionParty.Players.Count),
            MatchmakingTeam.FromGroups([hellbourneParty.Group], teamSize: hellbourneParty.Players.Count)
        );

        match.GameType = legionParty.Group.Information.GameType;
        match.SelectedMap = legionParty.Group.Information.MapName;

        host.Services.GetServices<IHostedService>().OfType<MatchmakingService>().Single().SpawnMatchOnServer(match, registeredMatchServer, Context.MatchServerChatSessions[serverID]);

        return new CommittedMatch(distributedCacheStore, match, serverID, matchServer);
    }

    /// <summary>
    ///     Announces the match, as its match server does once it has set the match up, and returns once every committed player is locked to it.
    /// </summary>
    public async Task Announce()
    {
        await ChatTestProtocol.WriteFrame(matchServer.GetStream(), ChatTestProtocol.BuildAnnounceMatch(match.CorrelationID, MatchID));

        bool locked = await ChatTestProtocol.WaitUntil(async () =>
        {
            MatchLock?[] matchLocks = await Task.WhenAll(match.CommittedRoster.Select(member => distributedCacheStore.GetMatchLock(member.Account.User.ID)));

            return matchLocks.All(matchLock => matchLock?.MatchID == MatchID);
        }, Timeout);

        if (locked is false)
            throw new InvalidOperationException("The Committed Roster Was Not Locked Within The Timeout");
    }

    /// <summary>
    ///     Handles the announcement with the given match lock service outside the match server's connection, so that an error in handling it reaches the test.
    /// </summary>
    public async Task ProcessAnnouncement(MatchLockService matchLockService)
    {
        ChatBuffer announcement = ChatTestProtocol.BuildAnnounceMatch(match.CorrelationID, MatchID);

        await new MatchAnnounce(distributedCacheStore, matchLockService).Process(Context.MatchServerChatSessions[serverID], new ChatBuffer(announcement.Data[..(int) announcement.Size]));
    }

    /// <summary>
    ///     Returns the ID of the account which is locked to the match as the player's user, or <see langword="null"/> when none is.
    /// </summary>
    public async Task<int?> GetLockedAccountID(ConnectedPlayer player)
    {
        int userID = match.CommittedRoster.Single(member => member.Account.ID == player.AccountID).Account.User.ID;

        return await distributedCacheStore.GetMatchLock(userID) is { } matchLock && matchLock.MatchID == MatchID ? matchLock.AccountID : null;
    }

    public async ValueTask DisposeAsync()
    {
        MatchmakingService.ActiveMatches.TryRemove(match.GUID, out _);

        await distributedCacheStore.RemoveMatchInformation(MatchID);

        foreach (MatchmakingGroupMember member in match.CommittedRoster)
            await distributedCacheStore.RemoveMatchLock(member.Account.User.ID, MatchID);

        await distributedCacheStore.RemoveMatchServerByID(serverID);

        matchServer.Dispose();
    }
}

/// <summary>
///     A distributed cache which cannot be reached, so every command fails.
/// </summary>
file class UnreachableDistributedCache : DispatchProxy
{
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        => throw new RedisConnectionException(ConnectionFailureType.SocketFailure, CommandFlags.None, "The Distributed Cache Cannot Be Reached");
}
