namespace ASPIRE.Tests.TRANSMUTANSTEIN.ChatServer.Tests.Matchmaking;

/// <summary>
///     Tests for releasing a match which its match server was given but never announced, once the chat session which was given the match loses its entry in the pool, or once the match server has refused or aborted the match.
///     Every waiting player is told that the match server could not be joined, which takes their game client off the "match found" screen, and a party is shown its group again after that.
///     A match whose chat session keeps its entry is kept, because the match server can still announce it, and so is a match which was announced.
/// </summary>
[NotInParallel(nameof(ChatServerHost))]
public sealed class UnannouncedMatchReleaseTests(ServiceContainerContext containerContext)
{
    /// <summary>
    ///     How long a frame or a change of the match which is expected is awaited.
    /// </summary>
    private static readonly TimeSpan FrameTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    ///     How long the frames which a player receives are collected, so that a frame which must not arrive would be seen.
    /// </summary>
    private static readonly TimeSpan QuietPeriod = TimeSpan.FromSeconds(2);

    /// <summary>
    ///     What makes a match server's chat session lose its entry in the pool.
    /// </summary>
    public enum SessionEnd
    {
        ConnectedAgain,
        Disconnected,
        ConnectionDropped,
        Killed,
        TerminatedWhileSilent
    }

    [Test]
    [Arguments(SessionEnd.ConnectedAgain, 1)]
    [Arguments(SessionEnd.ConnectedAgain, 2)]
    [Arguments(SessionEnd.Disconnected, 1)]
    [Arguments(SessionEnd.Disconnected, 2)]
    [Arguments(SessionEnd.ConnectionDropped, 1)]
    [Arguments(SessionEnd.ConnectionDropped, 2)]
    [Arguments(SessionEnd.Killed, 1)]
    [Arguments(SessionEnd.Killed, 2)]
    [Arguments(SessionEnd.TerminatedWhileSilent, 1)]
    [Arguments(SessionEnd.TerminatedWhileSilent, 2)]
    public async Task A_Match_Server_Whose_Session_Ends_Releases_The_Match_It_Never_Announced(SessionEnd sessionEnd, int memberCount)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount, ChatProtocol.TMMType.TMM_TYPE_COOP);

        await using SpawnedMatch match = await SpawnedMatch.Spawn(host, party);

        await EndSession(host, match, sessionEnd);

        foreach (ConnectedPlayer player in party.Players)
            await AssertReleased(player, match.Match, inParty: memberCount > 1);

        await AssertReadyToQueueAgain(party, match.Match);
    }

    /// <summary>
    ///     A session can end after the broker has chosen it and before the match is recorded, so nothing finds the match when the session ends.
    /// </summary>
    [Test]
    [Arguments(1)]
    [Arguments(2)]
    public async Task A_Match_Server_Whose_Session_Ended_While_It_Was_Being_Given_A_Match_Releases_It(int memberCount)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount, ChatProtocol.TMMType.TMM_TYPE_COOP);

        IDatabase distributedCacheStore = host.Services.GetRequiredService<IDatabase>();

        (int hostAccountID, string hostAccountName) = await ChatTestData.SeedAccount(host.Services, AccountType.ServerHost);

        int serverID = ChatTestData.NextSeededServerID();
        string cookie = Guid.CreateVersion7().ToString();

        await ChatTestData.SeedMatchServer(host.Services, serverID, hostAccountID, hostAccountName, cookie);

        TcpClient matchServer = await host.ConnectAndAuthenticateMatchServerAsync(serverID, cookie);

        MatchServerChatSession session = Context.MatchServerChatSessions[serverID];

        matchServer.Dispose();

        bool sessionEnded = await ChatTestProtocol.WaitUntil(() => Context.MatchServerChatSessions.ContainsKey(serverID) is false, FrameTimeout);

        MatchServer registeredMatchServer = await distributedCacheStore.GetMatchServerByID(serverID)
            ?? throw new InvalidOperationException(@$"Match Server ID ""{serverID}"" Is Not Registered");

        MatchmakingMatch match = MatchmakingMatch.FromBotGroup(party.Group);

        // The Group Is Only Queued Once It Is Matched, So That The Broker Of The Host Does Not Match It Too
        party.Group.QueueStartTime = DateTimeOffset.UtcNow;

        try
        {
            host.Services.GetServices<IHostedService>().OfType<MatchmakingService>().Single().SpawnMatchOnServer(match, registeredMatchServer, session);

            await Assert.That(sessionEnded).IsTrue();

            foreach (ConnectedPlayer player in party.Players)
                await AssertReleased(player, match, inParty: memberCount > 1);

            await AssertReadyToQueueAgain(party, match);
        }

        finally
        {
            MatchmakingService.ActiveMatches.TryRemove(match.GUID, out _);

            await distributedCacheStore.RemoveMatchServerByID(serverID);
        }
    }

    /// <summary>
    ///     A match server can be given its next match while it is still registered with the session cookie of its last one, which it replaces while it stays connected.
    /// </summary>
    [Test]
    public async Task A_Match_Server_Which_Only_Registers_Again_Still_Announces_Its_Match()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2, ChatProtocol.TMMType.TMM_TYPE_COOP);

        await using SpawnedMatch match = await SpawnedMatch.Spawn(host, party);

        await match.RenewRegistration();

        await CreateStaleHostReaper(host).Sweep(DateTimeOffset.UtcNow);

        // A Failure To Send Any Player To The Match Within The Timeout Throws
        await match.Announce(party.Players);

        await Assert.That(MatchmakingService.ActiveMatches.ContainsKey(match.Match.GUID)).IsTrue();
    }

    [Test]
    public async Task A_Connection_Which_Is_Refused_Leaves_The_Match_To_The_Session_Which_Was_Given_It()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2, ChatProtocol.TMMType.TMM_TYPE_COOP);

        await using SpawnedMatch match = await SpawnedMatch.Spawn(host, party);

        using TcpClient refusedConnection = await host.ConnectMatchServerAsync();

        await ChatTestProtocol.WriteFrame(refusedConnection.GetStream(), ChatTestProtocol.BuildServerHandshake(match.Match.AssignedServerID ?? 0, Guid.CreateVersion7().ToString()));

        ChatBuffer? reject = await ChatTestProtocol.ReadUntilCommand(refusedConnection.GetStream(), ChatProtocol.ChatServerToGameServer.NET_CHAT_GS_REJECT, FrameTimeout);

        bool closed = await ChatTestProtocol.WaitForClose(refusedConnection.GetStream(), FrameTimeout);

        // A Failure To Send Any Player To The Match Within The Timeout Throws
        await match.Announce(party.Players);

        using (Assert.Multiple())
        {
            await Assert.That(reject).IsNotNull();
            await Assert.That(closed).IsTrue();
            await Assert.That(MatchmakingService.ActiveMatches.ContainsKey(match.Match.GUID)).IsTrue();
        }
    }

    [Test]
    [Arguments(SessionEnd.ConnectedAgain)]
    [Arguments(SessionEnd.ConnectionDropped)]
    public async Task A_Match_Server_Whose_Session_Ends_Keeps_The_Match_It_Announced(SessionEnd sessionEnd)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2, ChatProtocol.TMMType.TMM_TYPE_COOP);

        await using SpawnedMatch match = await SpawnedMatch.Spawn(host, party);

        await match.Announce(party.Players);

        await EndSession(host, match, sessionEnd);

        List<(ushort Command, ChatBuffer Frame)> frames = await ChatTestProtocol.ReadCommandsUntil(party.Players[0].Stream, ChatProtocol.Command.CHAT_CMD_SERVER_NOT_IDLE, QuietPeriod);

        using (Assert.Multiple())
        {
            await Assert.That(frames.Any(frame => frame.Command is ChatProtocol.Command.CHAT_CMD_SERVER_NOT_IDLE)).IsFalse();
            await Assert.That(MatchmakingService.ActiveMatches.ContainsKey(match.Match.GUID)).IsTrue();
        }
    }

    [Test]
    public async Task A_Match_Which_Was_Released_Sends_Nobody_To_It_When_It_Is_Announced_After_All()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2, ChatProtocol.TMMType.TMM_TYPE_COOP);

        await using SpawnedMatch match = await SpawnedMatch.Spawn(host, party);

        await match.Reconnect();
        await match.Announce();

        List<(ushort Command, ChatBuffer Frame)> frames = await ChatTestProtocol.ReadCommandsUntil(party.Players[0].Stream, ChatProtocol.Command.CHAT_CMD_AUTO_MATCH_CONNECT, QuietPeriod);

        using (Assert.Multiple())
        {
            await Assert.That(frames.Any(frame => frame.Command is ChatProtocol.Command.CHAT_CMD_SERVER_NOT_IDLE)).IsTrue();
            await Assert.That(frames.Any(frame => frame.Command is ChatProtocol.Command.CHAT_CMD_AUTO_MATCH_CONNECT)).IsFalse();
        }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task A_Match_Is_Either_Announced_Or_Released(bool announcedFirst)
    {
        MatchmakingMatch match = MatchmakingMatch.FromBotGroup(MatchmakingTestBuilder.BuildSoloGroup(MatchmakingTestBuilder.BaselineTMR, information: MatchmakingTestBuilder.CoopInformation()));

        match.State = MatchmakingMatchState.WaitingForPlayers;

        bool first = announcedFirst ? match.TryAnnounce() : match.TryAbandonUnannounced();
        bool second = announcedFirst ? match.TryAbandonUnannounced() : match.TryAnnounce();

        using (Assert.Multiple())
        {
            await Assert.That(first).IsTrue();
            await Assert.That(second).IsFalse();
        }
    }

    [Test]
    [Arguments(1)]
    [Arguments(2)]
    public async Task A_Match_Server_Which_Aborts_A_Match_It_Never_Announced_Releases_Its_Players(int memberCount)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount, ChatProtocol.TMMType.TMM_TYPE_COOP);

        await using SpawnedMatch match = await SpawnedMatch.Spawn(host, party);

        await match.Abort();

        foreach (ConnectedPlayer player in party.Players)
            await AssertReleased(player, match.Match, inParty: memberCount > 1);
    }

    [Test]
    [Arguments(1)]
    [Arguments(2)]
    public async Task A_Match_Server_Which_Fails_To_Start_A_Match_Releases_Its_Players(int memberCount)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount, ChatProtocol.TMMType.TMM_TYPE_COOP);

        await using SpawnedMatch match = await SpawnedMatch.Spawn(host, party);

        await match.End(failed: true);

        foreach (ConnectedPlayer player in party.Players)
            await AssertReleased(player, match.Match, inParty: memberCount > 1);

        await AssertReadyToQueueAgain(party, match.Match);
    }

    [Test]
    [Arguments(1)]
    [Arguments(2)]
    public async Task A_Match_Server_Which_Refuses_A_Match_Because_It_Is_Not_Idle_Releases_Its_Players(int memberCount)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount, ChatProtocol.TMMType.TMM_TYPE_COOP);

        await using SpawnedMatch match = await SpawnedMatch.Spawn(host, party);

        await match.Refuse();

        foreach (ConnectedPlayer player in party.Players)
            await AssertReleased(player, match.Match, inParty: memberCount > 1);

        await AssertReadyToQueueAgain(party, match.Match);
    }

    /// <summary>
    ///     A match server sends the abort of a match after it has reported being idle, so it can have been given its next match by then.
    /// </summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task A_Match_Server_Which_Aborts_Or_Refuses_Another_Match_Still_Announces_Its_Match(bool refuses)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2, ChatProtocol.TMMType.TMM_TYPE_COOP);

        await using SpawnedMatch match = await SpawnedMatch.Spawn(host, party);

        int otherCorrelationID = match.Match.CorrelationID + 1;

        if (refuses)
            await match.Refuse(otherCorrelationID);

        else
            await match.Abort(otherCorrelationID);

        // A Failure To Send Any Player To The Match Within The Timeout Throws
        await match.Announce(party.Players);

        await Assert.That(MatchmakingService.ActiveMatches.ContainsKey(match.Match.GUID)).IsTrue();
    }

    [Test]
    public async Task A_Match_Server_Which_Ends_A_Match_It_Announced_Does_Not_Tell_Its_Players_That_It_Could_Not_Be_Joined()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2, ChatProtocol.TMMType.TMM_TYPE_COOP);

        await using SpawnedMatch match = await SpawnedMatch.Spawn(host, party);

        await match.Announce(party.Players);

        await match.End();

        List<(ushort Command, ChatBuffer Frame)> frames = await ChatTestProtocol.ReadCommandsUntil(party.Players[0].Stream, ChatProtocol.Command.CHAT_CMD_SERVER_NOT_IDLE, QuietPeriod);

        await Assert.That(frames.Any(frame => frame.Command is ChatProtocol.Command.CHAT_CMD_SERVER_NOT_IDLE)).IsFalse();
    }

    [Test]
    public async Task A_Player_Who_Has_Formed_A_New_Group_Since_Is_Left_In_It()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 1, ChatProtocol.TMMType.TMM_TYPE_COOP);

        await using SpawnedMatch match = await SpawnedMatch.Spawn(host, party);

        ConnectedPlayer player = party.Players[0];

        // A Group Which Queued Alone Is Dropped Once It Is Matched, So Its Player Can Form Another One
        await ChatTestProtocol.WriteFrame(player.Stream, ChatTestProtocol.BuildGroupCreate(ChatProtocol.TMMType.TMM_TYPE_CAMPAIGN));

        bool formed = await ChatTestProtocol.WaitUntil(() => MatchmakingService.GetMatchmakingGroup(player.AccountID) is not null, FrameTimeout);

        await match.Reconnect();

        bool released = await ChatTestProtocol.WaitUntil(() => MatchmakingService.ActiveMatches.ContainsKey(match.Match.GUID) is false, FrameTimeout);

        // The Game Client Leaves The Group Which It Is In When It Is Told That The Match Server Could Not Be Joined
        List<(ushort Command, ChatBuffer Frame)> frames = await ChatTestProtocol.ReadCommandsUntil(player.Stream, ChatProtocol.Command.CHAT_CMD_SERVER_NOT_IDLE, QuietPeriod);

        using (Assert.Multiple())
        {
            await Assert.That(formed).IsTrue();
            await Assert.That(released).IsTrue();
            await Assert.That(frames.Any(frame => frame.Command is ChatProtocol.Command.CHAT_CMD_SERVER_NOT_IDLE)).IsFalse();
            await Assert.That(MatchmakingService.GetMatchmakingGroup(player.AccountID)).IsNotNull();
        }
    }

    /// <summary>
    ///     Ends the chat session which was given the match in the given way, and returns once another session has its entry in the pool or none has.
    /// </summary>
    private static async Task EndSession(ChatServerHost host, SpawnedMatch match, SessionEnd sessionEnd)
    {
        int serverID = match.Match.AssignedServerID ?? throw new InvalidOperationException("The Match Has No Match Server");

        MatchServerChatSession session = Context.MatchServerChatSessions[serverID];

        switch (sessionEnd)
        {
            case SessionEnd.ConnectedAgain:
                await match.Reconnect();
                break;

            case SessionEnd.Disconnected:
                await match.Disconnect();
                break;

            case SessionEnd.ConnectionDropped:
                match.DropConnection();
                break;

            case SessionEnd.Killed:
                await match.ReportKilled();
                break;

            case SessionEnd.TerminatedWhileSilent:
                await CreateStaleHostReaper(host).Sweep(DateTimeOffset.UtcNow + StaleHostReaper.MatchServerSessionStaleStateThreshold * 2);
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(sessionEnd), sessionEnd, "Unsupported Session End");
        }

        if (await ChatTestProtocol.WaitUntil(() => Context.MatchServerChatSessions.GetValueOrDefault(serverID) != session, FrameTimeout) is false)
            throw new InvalidOperationException("The Match Server Session Did Not End Within The Timeout");
    }

    private static StaleHostReaper CreateStaleHostReaper(ChatServerHost host)
        => new (host.Services.GetRequiredService<IDatabase>(), NullLogger<StaleHostReaper>.Instance);

    /// <summary>
    ///     Asserts that the match is gone, and that the party does not belong to it any more.
    /// </summary>
    private static async Task AssertReadyToQueueAgain(ConnectedParty party, MatchmakingMatch match)
    {
        using (Assert.Multiple())
        {
            await Assert.That(MatchmakingService.ActiveMatches.ContainsKey(match.GUID)).IsFalse();
            await Assert.That(party.Group.MatchedUp).IsFalse();
            await Assert.That(party.Group.AssignedMatchGUID).IsNull();
            await Assert.That(party.Group.Members.Any(member => member.IsInGame)).IsFalse();
        }
    }

    /// <summary>
    ///     Asserts that the player is told that the match server of the given match could not be joined, in the form on which the game client acts, and that only a player in a party is shown a group again after that.
    /// </summary>
    private static async Task AssertReleased(ConnectedPlayer player, MatchmakingMatch match, bool inParty)
    {
        List<(ushort Command, ChatBuffer Frame)> frames = await ChatTestProtocol.ReadCommandsUntil(player.Stream, ChatProtocol.Command.CHAT_CMD_SERVER_NOT_IDLE, FrameTimeout);

        await Assert.That(frames.LastOrDefault().Command).IsEqualTo(ChatProtocol.Command.CHAT_CMD_SERVER_NOT_IDLE);

        ChatBuffer notice = frames[^1].Frame;

        (byte arrangedMatchType, int matchupID, string address, short port) = (notice.ReadInt8(), notice.ReadInt32(), notice.ReadString(), notice.ReadInt16());

        ChatBuffer? groupUpdate = await ChatTestProtocol.ReadUntilCommand(player.Stream, ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_UPDATE, QuietPeriod);

        using (Assert.Multiple())
        {
            await Assert.That(arrangedMatchType).IsEqualTo((byte) match.ArrangedMatchType);
            await Assert.That(matchupID).IsEqualTo(match.CorrelationID);
            await Assert.That(address).IsEqualTo(match.ServerAddress);
            await Assert.That((ushort?) unchecked((ushort) port)).IsEqualTo(match.ServerPort);
            await Assert.That(groupUpdate is not null).IsEqualTo(inParty);

            if (groupUpdate is not null)
                await Assert.That((ChatProtocol.TMMUpdateType) groupUpdate.ReadInt8()).IsEqualTo(ChatProtocol.TMMUpdateType.TMM_FULL_GROUP_UPDATE);
        }
    }
}
