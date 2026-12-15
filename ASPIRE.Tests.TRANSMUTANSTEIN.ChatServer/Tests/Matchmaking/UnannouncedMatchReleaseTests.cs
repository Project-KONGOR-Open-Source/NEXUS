namespace ASPIRE.Tests.TRANSMUTANSTEIN.ChatServer.Tests.Matchmaking;

/// <summary>
///     Tests for releasing a match which its match server was given but never announced, once the match server's process is gone: a new process of the match server connects, or the match server's registration is removed.
///     Every waiting player is told that the match server could not be joined, which takes their game client off the "match found" screen, and a party is shown its group again after that.
///     A match server which only connects again keeps the match, because it can still announce it.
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
    ///     What ends a match server's process before it announces its match, and shows the chat server that it is gone.
    /// </summary>
    public enum ProcessEnd
    {
        Respawn,
        Killed,
        Shutdown,
        ReapedWhileMissing,
        ReapedWhileSilent
    }

    [Test]
    [Arguments(ProcessEnd.Respawn, 1)]
    [Arguments(ProcessEnd.Respawn, 2)]
    [Arguments(ProcessEnd.Killed, 1)]
    [Arguments(ProcessEnd.Killed, 2)]
    [Arguments(ProcessEnd.Shutdown, 1)]
    [Arguments(ProcessEnd.Shutdown, 2)]
    [Arguments(ProcessEnd.ReapedWhileMissing, 1)]
    [Arguments(ProcessEnd.ReapedWhileMissing, 2)]
    [Arguments(ProcessEnd.ReapedWhileSilent, 1)]
    [Arguments(ProcessEnd.ReapedWhileSilent, 2)]
    public async Task A_Match_Server_Whose_Process_Is_Gone_Releases_The_Match_It_Never_Announced(ProcessEnd processEnd, int memberCount)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        // The Master Server Purges Every Session Cookie When It Starts, So It Starts Before The Players Are Seeded
        await using MasterServerHost? masterServer = processEnd is ProcessEnd.Shutdown ? MasterServerHost.Start(host) : null;

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount, ChatProtocol.TMMType.TMM_TYPE_COOP);

        await using SpawnedMatch match = await SpawnedMatch.Spawn(host, party);

        await EndProcess(host, masterServer, match, processEnd);

        foreach (ConnectedPlayer player in party.Players)
            await AssertReleased(player, match.Match, inParty: memberCount > 1);

        using (Assert.Multiple())
        {
            await Assert.That(MatchmakingService.ActiveMatches.ContainsKey(match.Match.GUID)).IsFalse();
            await Assert.That(party.Group.MatchedUp).IsFalse();
            await Assert.That(party.Group.AssignedMatchGUID).IsNull();
            await Assert.That(party.Group.Members.Any(member => member.IsInGame)).IsFalse();
        }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task A_Match_Server_Which_Connects_Again_Still_Announces_Its_Match(bool renewsSession)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2, ChatProtocol.TMMType.TMM_TYPE_COOP);

        await using SpawnedMatch match = await SpawnedMatch.Spawn(host, party, renewsSession);

        await match.Reconnect();

        // A Failure To Send Any Player To The Match Within The Timeout Throws
        await match.Announce(party.Players);

        await Assert.That(MatchmakingService.ActiveMatches.ContainsKey(match.Match.GUID)).IsTrue();
    }

    [Test]
    public async Task A_New_Process_Leaves_A_Match_Which_Was_Announced_To_The_Status_It_Reports()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2, ChatProtocol.TMMType.TMM_TYPE_COOP);

        await using SpawnedMatch match = await SpawnedMatch.Spawn(host, party);

        await match.Announce(party.Players);

        await match.Respawn();

        List<(ushort Command, ChatBuffer Frame)> frames = await ChatTestProtocol.ReadCommandsUntil(party.Players[0].Stream, ChatProtocol.Command.CHAT_CMD_SERVER_NOT_IDLE, QuietPeriod);

        using (Assert.Multiple())
        {
            await Assert.That(frames.Any(frame => frame.Command is ChatProtocol.Command.CHAT_CMD_SERVER_NOT_IDLE)).IsFalse();
            await Assert.That(MatchmakingService.ActiveMatches.ContainsKey(match.Match.GUID)).IsTrue();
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

        await match.Respawn();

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
    ///     Ends the match server's process in the given way, as far as the chat server can see it.
    /// </summary>
    private static async Task EndProcess(ChatServerHost host, MasterServerHost? masterServer, SpawnedMatch match, ProcessEnd processEnd)
    {
        StaleHostReaper staleHostReaper = new (host.Services.GetRequiredService<IDatabase>(), NullLogger<StaleHostReaper>.Instance);

        DateTimeOffset now = DateTimeOffset.UtcNow;

        switch (processEnd)
        {
            case ProcessEnd.Respawn:
                await match.Respawn();
                break;

            case ProcessEnd.Killed:
                await match.ReportKilled();
                break;

            case ProcessEnd.Shutdown:
                (await (masterServer ?? throw new InvalidOperationException("No Master Server Was Started")).ShutDownMatchServer(match.SessionCookie)).EnsureSuccessStatusCode();
                break;

            case ProcessEnd.ReapedWhileMissing:
                match.Disconnect();

                if (await ChatTestProtocol.WaitUntil(() => Context.MatchServerChatSessions.ContainsKey(match.Match.AssignedServerID ?? 0) is false, FrameTimeout) is false)
                    throw new InvalidOperationException("The Match Server Session Was Not Removed Within The Timeout");

                await staleHostReaper.Sweep(now);
                await staleHostReaper.Sweep(now + StaleHostReaper.StaleGracePeriod);
                break;

            case ProcessEnd.ReapedWhileSilent:
                await staleHostReaper.Sweep(now + StaleHostReaper.MatchServerSessionStaleStateThreshold + StaleHostReaper.MatchServerSessionStaleStateThreshold);
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(processEnd), processEnd, "Unsupported Process End");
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
