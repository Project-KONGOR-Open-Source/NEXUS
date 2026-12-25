namespace ASPIRE.Tests.TRANSMUTANSTEIN.ChatServer.Tests.Matchmaking;

/// <summary>
///     Tests for sending every player who was committed to a match to it once it is announced, whether they are still with their group or not, because the match server keeps their places and waits for them.
///     A player who has pressed Leave since the match was given to its match server, and who has entered no other group since, is the only one who is not sent, although they are locked to the match like everybody else.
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
    ///     How a player comes to be without the group for which a match was found, other than by leaving it and staying out of any group.
    /// </summary>
    public enum Departure
    {
        JoinedAnotherParty,
        JoinedAndLeftAnotherParty,
        JoinedAndKickedFromAnotherParty,
        JoinedAndLostTheLeaderOfAnotherParty,
        JoinedAnotherPartyAndReconnected,
        CreatedGroup,
        Kicked,
        ChatReconnected
    }

    /// <summary>
    ///     A player who enters another group after they have pressed Leave still wants to play, whatever becomes of that group.
    /// </summary>
    [Test]
    [Arguments(Departure.JoinedAnotherParty, 2, false)]
    [Arguments(Departure.JoinedAnotherParty, 2, true)]
    [Arguments(Departure.JoinedAnotherParty, 1, false)]
    [Arguments(Departure.JoinedAnotherParty, 1, true)]
    [Arguments(Departure.JoinedAndLeftAnotherParty, 2, false)]
    [Arguments(Departure.JoinedAndLeftAnotherParty, 1, false)]
    [Arguments(Departure.JoinedAndKickedFromAnotherParty, 2, true)]
    [Arguments(Departure.JoinedAndKickedFromAnotherParty, 1, false)]
    [Arguments(Departure.JoinedAndLostTheLeaderOfAnotherParty, 2, true)]
    [Arguments(Departure.JoinedAndLostTheLeaderOfAnotherParty, 1, false)]
    [Arguments(Departure.JoinedAnotherPartyAndReconnected, 2, true)]
    [Arguments(Departure.JoinedAnotherPartyAndReconnected, 1, true)]
    [Arguments(Departure.CreatedGroup, 2, false)]
    [Arguments(Departure.CreatedGroup, 2, true)]
    [Arguments(Departure.CreatedGroup, 1, false)]
    [Arguments(Departure.Kicked, 2, false)]
    [Arguments(Departure.ChatReconnected, 2, false)]
    [Arguments(Departure.ChatReconnected, 1, false)]
    public async Task A_Player_Who_Is_Not_With_Their_Group_At_The_Announcement_Is_Locked_And_Sent_Once(Departure departure, int memberCount, bool pressesLeaveFirst)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount);
        using ConnectedParty opponents = await ConnectedParty.Seed(host, memberCount);
        using ConnectedParty otherParty = await ConnectedParty.Seed(host, memberCount: 1);

        await using CommittedMatch match = await CommittedMatch.Give(host, party, opponents);

        if (pressesLeaveFirst)
            await PressLeave(party.Players[^1]);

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

    /// <summary>
    ///     The match server cancels the match for everybody once it has waited for the player.
    ///     When a leader leaves, the game clients of the other members leave by themselves, which is no wish of those players.
    /// </summary>
    [Test]
    [Arguments(2, false)]
    [Arguments(3, true)]
    [Arguments(1, true)]
    public async Task A_Player_Who_Pressed_Leave_Before_The_Announcement_Is_Locked_And_Is_The_Only_One_Who_Is_Not_Sent(int memberCount, bool isLeader)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount);
        using ConnectedParty opponents = await ConnectedParty.Seed(host, memberCount);

        await using CommittedMatch match = await CommittedMatch.Give(host, party, opponents);

        ConnectedPlayer player = isLeader ? party.Players[0] : party.Players[^1];

        List<ConnectedPlayer> otherMembers = [.. party.Players.Where(member => member.AccountID != player.AccountID)];

        await PressLeave(player);

        if (isLeader)
            foreach (ConnectedPlayer member in otherMembers)
                await PressLeave(member);

        await match.Announce();

        List<(ushort Command, ChatBuffer Frame)> frames = await ReadFrames(player);

        using (Assert.Multiple())
        {
            await Assert.That(MatchesSentTo(frames)).IsEmpty();
            await Assert.That(Notices(frames)).IsEmpty();
            await Assert.That(await match.GetLockedAccountID(player)).IsEqualTo(player.AccountID);
            await Assert.That(player.Session.PendingMatchLockReturn).IsNull();
        }

        await AssertSentOnce(match.MatchID, otherMembers.Concat(opponents.Players));
    }

    /// <summary>
    ///     A player whom no other party took in has entered no other group, so nothing takes their leave back.
    /// </summary>
    [Test]
    public async Task A_Player_Who_Pressed_Leave_And_Was_Refused_By_Another_Party_Is_Not_Sent()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2);
        using ConnectedParty opponents = await ConnectedParty.Seed(host, memberCount: 2);
        using ConnectedParty otherParty = await ConnectedParty.Seed(host, memberCount: 1);

        await using CommittedMatch match = await CommittedMatch.Give(host, party, opponents);

        ConnectedPlayer player = party.Players[1];

        await PressLeave(player);

        // A Party Whose Members Are All Ready Is Loading, And Takes Nobody In
        otherParty.Group.Leader.IsReady = true;

        await ChatTestProtocol.WriteFrame(player.Stream, ChatTestProtocol.BuildGroupJoin(otherParty.Players[0].AccountName));

        ChatBuffer? refusal = await ChatTestProtocol.ReadUntilCommand(player.Stream, ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_FAILED_TO_JOIN, FrameTimeout);

        await match.Announce();

        using (Assert.Multiple())
        {
            await Assert.That(refusal).IsNotNull();
            await Assert.That(MatchesSentTo(await ReadFrames(player))).IsEmpty();
        }

        await AssertSentOnce(match.MatchID, opponents.Players.Prepend(party.Players[0]));
    }

    /// <summary>
    ///     The players are locked after those who are still with their groups were sent, and before the others are, so the match was announced long before.
    /// </summary>
    [Test]
    [Arguments(Departure.JoinedAndLeftAnotherParty)]
    [Arguments(Departure.JoinedAndKickedFromAnotherParty)]
    [Arguments(Departure.JoinedAnotherPartyAndReconnected)]
    public async Task A_Player_Who_Loses_The_Party_Which_They_Joined_While_The_Players_Are_Being_Locked_Is_Sent_Once(Departure departure)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2);
        using ConnectedParty opponents = await ConnectedParty.Seed(host, memberCount: 2);
        using ConnectedParty otherParty = await ConnectedParty.Seed(host, memberCount: 1);

        await using CommittedMatch match = await CommittedMatch.Give(host, party, opponents);

        await PressLeave(party.Players[1]);

        ConnectedPlayer player = await Depart(host, party, otherParty, Departure.JoinedAnotherParty);

        await match.ProcessInterruptedAnnouncement(host, async () => player = await LoseOtherParty(host, player, otherParty, departure));

        using TcpClient client = player.Client;

        await AssertSentOnce(match.MatchID, opponents.Players.Prepend(party.Players[0]).Prepend(player));
    }

    /// <summary>
    ///     Whether a player gave the match up is settled once it is announced, so a party which they join after that does not bring them back.
    /// </summary>
    [Test]
    public async Task A_Player_Who_Pressed_Leave_And_Joins_A_Party_While_The_Players_Are_Being_Locked_Is_Not_Sent()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2);
        using ConnectedParty opponents = await ConnectedParty.Seed(host, memberCount: 2);
        using ConnectedParty otherParty = await ConnectedParty.Seed(host, memberCount: 1);

        await using CommittedMatch match = await CommittedMatch.Give(host, party, opponents);

        ConnectedPlayer player = party.Players[1];

        await PressLeave(player);

        await match.ProcessInterruptedAnnouncement(host, async () => await Depart(host, party, otherParty, Departure.JoinedAnotherParty));

        await Assert.That(MatchesSentTo(await ReadFrames(player))).IsEmpty();

        await AssertSentOnce(match.MatchID, opponents.Players.Prepend(party.Players[0]));
    }

    /// <summary>
    ///     A player is never in two registered groups, but an error in that must not cost the other players their match.
    /// </summary>
    [Test]
    public async Task A_Player_Who_Is_Found_In_Two_Other_Parties_Is_Sent_Once_And_So_Is_Everybody_Else()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 1);
        using ConnectedParty opponents = await ConnectedParty.Seed(host, memberCount: 1);
        using ConnectedParty otherParty = await ConnectedParty.Seed(host, memberCount: 1);
        using ConnectedParty anotherParty = await ConnectedParty.Seed(host, memberCount: 1);

        await using CommittedMatch match = await CommittedMatch.Give(host, party, opponents);

        ConnectedPlayer player = await Depart(host, party, otherParty, Departure.JoinedAnotherParty);

        List<MatchmakingGroupMember> membersOfAnotherParty = anotherParty.Group.Members;

        anotherParty.Group.Members = [.. membersOfAnotherParty, otherParty.Group.Members.Single(member => member.Account.ID == player.AccountID)];

        try
        {
            await match.ProcessAnnouncement(host.Services.GetRequiredService<MatchLockService>());

            await AssertSentOnce(match.MatchID, opponents.Players.Prepend(player));
        }

        finally
        {
            anotherParty.Group.Members = membersOfAnotherParty;
        }
    }

    /// <summary>
    ///     The game clients of the other members leave by themselves once their leader is gone, so nobody has asked to leave.
    /// </summary>
    [Test]
    public async Task A_Party_Whose_Leader_Lost_Their_Connection_Before_The_Announcement_Is_Sent_Once()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 3);
        using ConnectedParty opponents = await ConnectedParty.Seed(host, memberCount: 3);

        await using CommittedMatch match = await CommittedMatch.Give(host, party, opponents);

        await Disconnect(party.Players[0]);

        foreach (ConnectedPlayer member in party.Players.Skip(1))
            await PressLeave(member);

        ConnectedPlayer leader = await Reconnect(host, party.Players[0]);

        using TcpClient client = leader.Client;

        await match.Announce();

        await AssertSentOnce(match.MatchID, party.Players.Skip(1).Concat(opponents.Players).Prepend(leader));
    }

    /// <summary>
    ///     The announcement comes first when a player leaves while the chat server handles it, and its locks and its sends follow the leave.
    /// </summary>
    [Test]
    [Arguments(2)]
    [Arguments(1)]
    public async Task A_Player_Who_Pressed_Leave_After_The_Announcement_Is_Sent_Once(int memberCount)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount);
        using ConnectedParty opponents = await ConnectedParty.Seed(host, memberCount);

        await using CommittedMatch match = await CommittedMatch.Give(host, party, opponents);

        match.BeginAnnouncement();

        await PressLeave(party.Players[^1]);

        await match.Announce();

        await AssertSentOnce(match.MatchID, party.Players.Concat(opponents.Players));
    }

    /// <summary>
    ///     The match server still waits for its players, so it has no time for any slot, and its match still has the player's place.
    /// </summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task A_Player_Who_Pressed_Leave_Is_Sent_To_The_Match_When_They_Join_A_Party_Or_Search(bool searches)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);
        await using FakeMatchServerGameSocket gameSocket = FakeMatchServerGameSocket.Start(slotTimeRemaining: 0);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2);
        using ConnectedParty opponents = await ConnectedParty.Seed(host, memberCount: 2);
        using ConnectedParty otherParty = await ConnectedParty.Seed(host, memberCount: 1);

        await using CommittedMatch match = await CommittedMatch.Give(host, party, opponents, gameSocket.Port);

        ConnectedPlayer player = party.Players[1];

        await PressLeave(player);

        await match.Announce();

        await Assert.That(MatchesSentTo(await ReadFrames(player))).IsEmpty();

        if (searches)
        {
            await ChatTestProtocol.WriteFrame(player.Stream, ChatTestProtocol.BuildGroupCreate(ChatProtocol.TMMType.TMM_TYPE_PVP));
            await ChatTestProtocol.WriteFrame(player.Stream, ChatTestProtocol.BuildGroupPlayerReadyStatus(party.Group.Information.GameType));
        }

        else await ChatTestProtocol.WriteFrame(player.Stream, ChatTestProtocol.BuildGroupJoin(otherParty.Players[0].AccountName));

        (byte ArrangedMatchType, int MatchID, string Address, short Port, int RandomInteger)? sentBack = await ChatTestProtocol.ReadAutoMatchConnect(player.Stream, FrameTimeout);

        using (Assert.Multiple())
        {
            await Assert.That(sentBack?.MatchID).IsEqualTo(match.MatchID);
            await Assert.That(otherParty.Group.Members.Count).IsEqualTo(1);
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
    public async Task A_Player_Who_Is_Not_With_Their_Group_Is_Sent_Although_Their_Lock_Could_Not_Be_Written()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2);
        using ConnectedParty opponents = await ConnectedParty.Seed(host, memberCount: 2);

        await using CommittedMatch match = await CommittedMatch.Give(host, party, opponents);

        ConnectedPlayer player = await Depart(host, party, opponents, Departure.CreatedGroup);

        MatchLockService matchLockService = new (DispatchProxy.Create<IDatabase, UnreachableDistributedCache>(), host.Services.GetRequiredService<MatchServerReconnectQuery>(), NullLogger<MatchLockService>.Instance);

        await Assert.That(async () => await match.ProcessAnnouncement(matchLockService)).Throws<RedisConnectionException>();

        foreach (ConnectedPlayer sentPlayer in party.Players.Concat(opponents.Players))
            await Assert.That(MatchesSentTo(await ReadFrames(sentPlayer))).IsEquivalentTo([match.MatchID]);

        await Assert.That(await match.GetLockedAccountID(player)).IsNull();
    }

    /// <summary>
    ///     A match which is given to its match server without one of its players starts short of them, or fails for everybody.
    /// </summary>
    [Test]
    [Arguments(1)]
    [Arguments(2)]
    public async Task A_Match_Which_A_Player_Leaves_While_Its_Match_Server_Is_Looked_For_Is_Not_Given_And_The_Other_Group_Stays_Queued(int memberCount)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount);
        using ConnectedParty opponents = await ConnectedParty.Seed(host, memberCount);

        IDatabase distributedCacheStore = host.Services.GetRequiredService<IDatabase>();

        (int hostAccountID, string hostAccountName) = await ChatTestData.SeedAccount(host.Services, AccountType.ServerHost);

        int serverID = ChatTestData.NextSeededServerID();
        string cookie = Guid.CreateVersion7().ToString();

        await ChatTestData.SeedMatchServer(host.Services, serverID, hostAccountID, hostAccountName, cookie);

        using TcpClient matchServer = await host.ConnectAndAuthenticateMatchServerAsync(serverID, cookie);

        // A Match Is Only Given To A Match Server Which Has Reported Being Idle Lately
        await ChatTestProtocol.WriteFrame(matchServer.GetStream(), ChatTestProtocol.BuildServerStatus(serverID, ChatProtocol.ServerStatus.SERVER_STATUS_IDLE, "IDLE"));

        bool idle = await ChatTestProtocol.WaitUntil(async () => await distributedCacheStore.GetMatchServerByID(serverID) is { Status: ChatProtocol.ServerStatus.SERVER_STATUS_IDLE }, FrameTimeout);

        MatchmakingMatch match = CommittedMatch.Match(party, opponents);

        IDatabase interleavedDistributedCacheStore = InterleavedDistributedCache.Wrap(distributedCacheStore,
            (method, arguments) => InterleavedDistributedCache.IsHashRead(method, arguments, "MATCH-SERVERS"),
            async _ => await PressLeave(party.Players[^1]));

        MatchmakingService matchmakingService = new (host.Services.GetRequiredService<IOptionsMonitor<MatchmakingSettings>>(), interleavedDistributedCacheStore, NullLogger<MatchmakingService>.Instance);

        try
        {
            bool spawned = await matchmakingService.TrySpawnMatch(match);

            List<(ushort Command, ChatBuffer Frame)> matchServerFrames = await ChatTestProtocol.ReadCommandsUntil(matchServer.GetStream(), ChatProtocol.ChatServerToGameServer.NET_CHAT_GS_CREATE_MATCH, QuietPeriod);

            using (Assert.Multiple())
            {
                await Assert.That(idle).IsTrue();
                await Assert.That(spawned).IsFalse();
                await Assert.That(matchServerFrames.Any(frame => frame.Command is ChatProtocol.ChatServerToGameServer.NET_CHAT_GS_CREATE_MATCH)).IsFalse();
                await Assert.That(MatchmakingService.ActiveMatches.ContainsKey(match.GUID)).IsFalse();
                await Assert.That(opponents.Group.IsQueued).IsTrue();
                await Assert.That(opponents.Group.MatchedUp).IsFalse();
            }

            foreach (ConnectedPlayer opponent in opponents.Players)
            {
                List<(ushort Command, ChatBuffer Frame)> frames = await ReadFrames(opponent);

                // The Queue Goes On Without A Word, So The Players Are Told Neither That They Left It Nor That No Match Server Was Found
                using (Assert.Multiple())
                {
                    await Assert.That(frames.Any(frame => frame.Command is ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_LEAVE_QUEUE)).IsFalse();
                    await Assert.That(frames.Any(frame => frame.Command is ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_QUEUE_UPDATE && frame.Frame.ReadInt8() == Convert.ToByte(ChatProtocol.TMMUpdateType.TMM_GROUP_NO_SERVERS_FOUND))).IsFalse();
                }
            }
        }

        finally
        {
            MatchmakingService.ActiveMatches.TryRemove(match.GUID, out _);

            await distributedCacheStore.RemoveMatchServerByID(serverID);
        }
    }

    /// <summary>
    ///     A game client which is told that no match server was found may stop searching, although its group stays in the queue, where the broker matches it again on a later cycle.
    /// </summary>
    [Test]
    public async Task A_Queued_Group_Without_An_Idle_Match_Server_Gets_No_Notice_And_Stays_Queued()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2);
        using ConnectedParty opponents = await ConnectedParty.Seed(host, memberCount: 2);

        MatchmakingMatch match = CommittedMatch.Match(party, opponents);

        bool spawned = await host.Services.GetServices<IHostedService>().OfType<MatchmakingService>().Single().TrySpawnMatch(match);

        await Assert.That(spawned).IsFalse();

        foreach (ConnectedPlayer player in party.Players.Concat(opponents.Players))
        {
            List<(ushort Command, ChatBuffer Frame)> frames = await ReadFrames(player);

            await Assert.That(frames.Any(frame => frame.Command is ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_QUEUE_UPDATE && frame.Frame.ReadInt8() == Convert.ToByte(ChatProtocol.TMMUpdateType.TMM_GROUP_NO_SERVERS_FOUND))).IsFalse();
        }

        using (Assert.Multiple())
        {
            foreach (MatchmakingGroup group in match.GetAllGroups())
            {
                await Assert.That(group.IsQueued).IsTrue();
                await Assert.That(group.MatchedUp).IsFalse();
            }
        }
    }

    /// <summary>
    ///     A co-op match locks nobody, but its match server waits for its players all the same.
    /// </summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task A_Player_Who_Is_Not_With_Their_Co_Op_Party_At_The_Announcement_Is_Sent_Once_Unless_They_Pressed_Leave(bool pressedLeave)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2, ChatProtocol.TMMType.TMM_TYPE_COOP);

        await using SpawnedMatch match = await SpawnedMatch.Spawn(host, party);

        ConnectedPlayer player = party.Players[1];

        if (pressedLeave)
            await PressLeave(player);

        else await Depart(host, party, party, Departure.CreatedGroup);

        await match.Announce(party.Players[0]);

        List<(ushort Command, ChatBuffer Frame)> frames = await ReadFrames(player);

        List<string> expectedNotices = pressedLeave ? [] : [MatchLockService.MatchStartedMessage];

        using (Assert.Multiple())
        {
            await Assert.That(MatchesSentTo(frames).Count).IsEqualTo(pressedLeave ? 0 : 1);
            await Assert.That(Notices(frames)).IsEquivalentTo(expectedNotices);
            await Assert.That(await host.Services.GetRequiredService<IDatabase>().GetMatchLock(player.Session.Account.User.ID)).IsNull();
        }
    }

    /// <summary>
    ///     A match which is found for the party would wait in vain for the player, who is in another match by then.
    /// </summary>
    [Test]
    [Arguments(2, false)]
    [Arguments(2, true)]
    [Arguments(1, false)]
    [Arguments(1, true)]
    public async Task A_Party_Which_Is_Queued_Leaves_The_Queue_When_A_Player_Who_Joined_It_Is_Sent_To_Another_Match(int memberCount, bool pressesLeaveFirst)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount);
        using ConnectedParty opponents = await ConnectedParty.Seed(host, memberCount);
        using ConnectedParty otherParty = await ConnectedParty.Seed(host, memberCount: 1);

        await using CommittedMatch match = await CommittedMatch.Give(host, party, opponents);

        if (pressesLeaveFirst)
            await PressLeave(party.Players[^1]);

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
    ///     Asserts that every given player is sent to the match exactly once.
    /// </summary>
    private static async Task AssertSentOnce(int matchID, IEnumerable<ConnectedPlayer> players)
    {
        foreach (ConnectedPlayer player in players)
            await Assert.That(MatchesSentTo(await ReadFrames(player))).IsEquivalentTo([matchID]);
    }

    /// <summary>
    ///     Asks to leave the player's group, as the game client does when the player presses Leave, and when it leaves by itself, and returns once the chat server has handled it.
    /// </summary>
    private static async Task PressLeave(ConnectedPlayer player)
    {
        // A Player's Commands Are Handled In Order, So The Answer To The Ping Which Follows Only Comes Once The Leave Has Been Handled
        await ChatTestProtocol.WriteFrame(player.Stream, ChatTestProtocol.BuildGroupLeave());
        await ChatTestProtocol.WriteFrame(player.Stream, ChatTestProtocol.BuildPing());

        if (await ChatTestProtocol.ReadUntilCommand(player.Stream, ChatProtocol.Bidirectional.NET_CHAT_PONG, FrameTimeout) is null)
            throw new InvalidOperationException(@$"The Leave Of Account ""{player.AccountName}"" Was Not Handled Within The Timeout");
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

            case Departure.JoinedAndLeftAnotherParty:
            case Departure.JoinedAndKickedFromAnotherParty:
            case Departure.JoinedAndLostTheLeaderOfAnotherParty:
            case Departure.JoinedAnotherPartyAndReconnected:
                return await LoseOtherParty(host, await Depart(host, party, otherParty, Departure.JoinedAnotherParty), otherParty, departure);

            case Departure.Kicked:
                party.Group.KickMember(player.AccountID);

                // The Game Client Of A Kicked Player Leaves By Itself
                await PressLeave(player);
                break;

            case Departure.CreatedGroup:
                await ChatTestProtocol.WriteFrame(player.Stream, ChatTestProtocol.BuildGroupCreate(ChatProtocol.TMMType.TMM_TYPE_PVP));
                break;

            case Departure.ChatReconnected:
                await Disconnect(player);

                return await Reconnect(host, player);

            default:
                throw new ArgumentOutOfRangeException(nameof(departure), departure, "Unknown Departure");
        }

        bool departed = await ChatTestProtocol.WaitUntil(() =>
        {
            MatchmakingGroup? group = MatchmakingService.GetMatchmakingGroup(player.AccountID);

            return departure is Departure.Kicked ? group is null : group is not null && group != party.Group;
        }, FrameTimeout);

        return departed ? player : throw new InvalidOperationException(@$"Account ""{player.AccountName}"" Did Not Leave Its Group Within The Timeout");
    }

    /// <summary>
    ///     Takes the player out of the other party, which they have joined, in the given way, and returns the player with the connection which they have then, once the chat server has handled it.
    /// </summary>
    private static async Task<ConnectedPlayer> LoseOtherParty(ChatServerHost host, ConnectedPlayer player, ConnectedParty otherParty, Departure departure)
    {
        switch (departure)
        {
            case Departure.JoinedAndLeftAnotherParty:
                await PressLeave(player);
                break;

            case Departure.JoinedAndKickedFromAnotherParty:
                otherParty.Group.KickMember(player.AccountID);

                // The Game Client Of A Kicked Player Leaves By Itself
                await PressLeave(player);
                break;

            case Departure.JoinedAndLostTheLeaderOfAnotherParty:
                await PressLeave(otherParty.Players[0]);

                // The Game Client Leaves By Itself Once The Leader Is Gone, And Once More On The Answer To That
                await PressLeave(player);
                await PressLeave(player);
                break;

            case Departure.JoinedAnotherPartyAndReconnected:
                await Disconnect(player);

                return await Reconnect(host, player);

            default:
                throw new ArgumentOutOfRangeException(nameof(departure), departure, "Unknown Departure");
        }

        return MatchmakingService.GetMatchmakingGroup(player.AccountID) is null ? player : throw new InvalidOperationException(@$"Account ""{player.AccountName}"" Is Still In A Group");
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
    ///     Connects a player whose session has ended again, and returns the player with their new connection.
    /// </summary>
    private static async Task<ConnectedPlayer> Reconnect(ChatServerHost host, ConnectedPlayer player)
    {
        string cookie = Guid.CreateVersion7().ToString();

        await ChatTestData.SeedClientSessionCookie(host.Services, cookie, player.AccountName);

        return player with { Client = await host.ConnectAndAuthenticateClientAsync(player.AccountID, player.AccountName, cookie, RemoteIP) };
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
    ///     The match server only answers questions about its slots when it is given the port of a game socket which does.
    /// </summary>
    public static async Task<CommittedMatch> Give(ChatServerHost host, ConnectedParty legionParty, ConnectedParty hellbourneParty, int? gamePort = null)
    {
        IDatabase distributedCacheStore = host.Services.GetRequiredService<IDatabase>();

        (int hostAccountID, string hostAccountName) = await ChatTestData.SeedAccount(host.Services, AccountType.ServerHost);

        int serverID = ChatTestData.NextSeededServerID();
        string cookie = Guid.CreateVersion7().ToString();

        await ChatTestData.SeedMatchServer(host.Services, serverID, hostAccountID, hostAccountName, cookie, gamePort);

        TcpClient matchServer = await host.ConnectAndAuthenticateMatchServerAsync(serverID, cookie);

        MatchServer registeredMatchServer = await distributedCacheStore.GetMatchServerByID(serverID)
            ?? throw new InvalidOperationException(@$"Match Server ID ""{serverID}"" Is Not Registered");

        MatchmakingMatch match = Match(legionParty, hellbourneParty);

        host.Services.GetServices<IHostedService>().OfType<MatchmakingService>().Single().SpawnMatchOnServer(match, registeredMatchServer, Context.MatchServerChatSessions[serverID]);

        return new CommittedMatch(distributedCacheStore, match, serverID, matchServer);
    }

    /// <summary>
    ///     Matches the two parties, as the match broker does with queued groups.
    /// </summary>
    public static MatchmakingMatch Match(ConnectedParty legionParty, ConnectedParty hellbourneParty)
    {
        MatchmakingMatch match = MatchmakingMatch.FromTeams
        (
            MatchmakingTeam.FromGroups([legionParty.Group], teamSize: legionParty.Players.Count),
            MatchmakingTeam.FromGroups([hellbourneParty.Group], teamSize: hellbourneParty.Players.Count)
        );

        match.GameType = legionParty.Group.Information.GameType;
        match.SelectedMap = legionParty.Group.Information.MapName;

        // The Groups Are Only Queued Once They Are Matched, So That The Broker Of The Host Does Not Match Them Too
        foreach (MatchmakingGroup group in match.GetAllGroups())
            group.QueueStartTime = DateTimeOffset.UtcNow;

        return match;
    }

    /// <summary>
    ///     Records the announcement of the match without sending anybody to it yet, as the chat server does first when it handles one.
    /// </summary>
    public void BeginAnnouncement()
    {
        if (match.TryAnnounce() is false)
            throw new InvalidOperationException("The Match Was Released Already");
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
    ///     Handles the announcement as <see cref="ProcessAnnouncement"/> does, and runs the interruption once the players who are still with their groups were sent, and before anybody is locked.
    /// </summary>
    public async Task ProcessInterruptedAnnouncement(ChatServerHost host, Func<Task> interruption)
    {
        IDatabase interruptedDistributedCacheStore = InterruptedDistributedCache.Wrap(distributedCacheStore, interruption);

        await ProcessAnnouncement(new MatchLockService(interruptedDistributedCacheStore, host.Services.GetRequiredService<MatchServerReconnectQuery>(), NullLogger<MatchLockService>.Instance));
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
///     A distributed cache which runs an interruption before the first transaction, which is how a match lock is written.
/// </summary>
file class InterruptedDistributedCache : DispatchProxy
{
    private IDatabase? DistributedCacheStore { get; set; }

    private Func<Task>? Interruption { get; set; }

    public static IDatabase Wrap(IDatabase distributedCacheStore, Func<Task> interruption)
    {
        IDatabase wrapped = Create<IDatabase, InterruptedDistributedCache>();

        InterruptedDistributedCache interrupted = (InterruptedDistributedCache) (object) wrapped;

        interrupted.DistributedCacheStore = distributedCacheStore;
        interrupted.Interruption = interruption;

        return wrapped;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod?.Name is nameof(IDatabase.CreateTransaction) && Interruption is { } interruption)
        {
            Interruption = null;

            // A Transaction Is Created Synchronously, So The Interruption Can Only Be Waited For
            interruption().GetAwaiter().GetResult();
        }

        return targetMethod?.Invoke(DistributedCacheStore, args);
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
