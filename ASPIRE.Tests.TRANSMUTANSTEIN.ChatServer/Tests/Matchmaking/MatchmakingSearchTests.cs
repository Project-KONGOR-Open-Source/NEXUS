namespace ASPIRE.Tests.TRANSMUTANSTEIN.ChatServer.Tests.Matchmaking;

/// <summary>
///     Tests for when a group may search for a match: not while one of its members is in a game, which the order to load would take the member out of, not while it waits for a match which it has been matched into, and not while the ratings of its members are too far apart.
///     A refused search must release the matchmaking loading screen of every member, which the game client shows while every member is ready and the group is not in the queue, and which only a group update with an unready leader hides.
///     Every test disposes its party, because every chat server host shares the matchmaking group registry.
/// </summary>
[NotInParallel(nameof(ChatServerHost))]
public sealed class MatchmakingSearchTests(ServiceContainerContext containerContext)
{
    /// <summary>
    ///     The address of a match server which hosts a game that no match lock covers, such as a public game.
    /// </summary>
    private const string GameServerAddress = "127.0.0.1:11235";

    /// <summary>
    ///     How long a frame or a change of the group which is expected is awaited.
    /// </summary>
    private static readonly TimeSpan FrameTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    ///     How long the frames which follow the awaited one are collected, so that a frame which must not arrive would be seen.
    /// </summary>
    private static readonly TimeSpan QuietPeriod = TimeSpan.FromSeconds(2);

    [Test]
    [Arguments(ChatProtocol.TMMType.TMM_TYPE_PVP, false)]
    [Arguments(ChatProtocol.TMMType.TMM_TYPE_PVP, true)]
    [Arguments(ChatProtocol.TMMType.TMM_TYPE_COOP, false)]
    public async Task Starting_A_Search_While_A_Member_Is_In_A_Game_Loads_Nothing_And_Tells_Every_Member(ChatProtocol.TMMType groupType, bool leaderInGame)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2, groupType);

        ConnectedPlayer playerInGame = party.Players[leaderInGame ? 0 : 1];

        await ReportJoiningGame(playerInGame);

        await party.StartSearch();

        List<(ushort Command, ChatBuffer Frame)> leaderFrames = await ReadThroughNotice(party.Players[0]);
        List<(ushort Command, ChatBuffer Frame)> memberFrames = await ReadThroughNotice(party.Players[1]);

        string memberInGameMessage = MatchmakingGroup.MemberInGameMessage(playerInGame.AccountName);

        using (Assert.Multiple())
        {
            await Assert.That(OrdersLoading(leaderFrames)).IsFalse();
            await Assert.That(OrdersLoading(memberFrames)).IsFalse();
            await Assert.That(UpdatesGroup(leaderFrames)).IsTrue();
            await Assert.That(UpdatesGroup(memberFrames)).IsTrue();
            await Assert.That(Notices(leaderFrames)).IsEquivalentTo([memberInGameMessage]);
            await Assert.That(Notices(memberFrames)).IsEquivalentTo([memberInGameMessage]);
            await Assert.That(party.Group.Leader.IsReady).IsFalse();
        }
    }

    [Test]
    public async Task Starting_A_Search_While_A_Solo_Player_Is_In_A_Game_Loads_Nothing_And_Tells_The_Player()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 1);

        await ReportJoiningGame(party.Players[0]);

        await party.StartSearch();

        List<(ushort Command, ChatBuffer Frame)> frames = await ReadThroughNotice(party.Players[0]);

        using (Assert.Multiple())
        {
            await Assert.That(OrdersLoading(frames)).IsFalse();
            await Assert.That(Notices(frames)).IsEquivalentTo([MatchmakingGroup.MemberInGameMessage(party.Players[0].AccountName)]);
            await Assert.That(party.Group.Leader.IsReady).IsFalse();
        }
    }

    [Test]
    public async Task Starting_A_Search_Once_Every_Member_Has_Left_Their_Game_Loads()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2);

        await ReportJoiningGame(party.Players[1]);

        await ChatTestProtocol.WriteFrame(party.Players[1].Stream, ChatTestProtocol.BuildLeftGame());

        bool leftGame = await ChatTestProtocol.WaitUntil(() => party.Players[1].Session.ReportedJoiningGame is false, FrameTimeout);

        await party.StartSearch();

        using (Assert.Multiple())
        {
            await Assert.That(leftGame).IsTrue();

            foreach (ConnectedPlayer player in party.Players)
                await Assert.That(await ChatTestProtocol.ReadUntilCommand(player.Stream, ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_START_LOADING, FrameTimeout)).IsNotNull();

            await Assert.That(party.Group.Leader.IsReady).IsTrue();
        }
    }

    [Test]
    public async Task Reaching_Full_Loading_While_A_Member_Is_In_A_Game_Does_Not_Queue_And_Releases_The_Loading_Screens()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2);

        // The Member Finished Loading And Then Joined A Game, While The Leader Was Still Loading
        await ReportJoiningGame(party.Players[1]);

        party.Group.Leader.IsReady = true;
        party.Group.Members[1].LoadingPercent = 100;

        await ChatTestProtocol.WriteFrame(party.Players[0].Stream, ChatTestProtocol.BuildGroupPlayerLoadingStatus(100));

        List<(ushort Command, ChatBuffer Frame)> leaderFrames = await ReadThroughNotice(party.Players[0]);
        List<(ushort Command, ChatBuffer Frame)> memberFrames = await ReadThroughNotice(party.Players[1]);

        string memberInGameMessage = MatchmakingGroup.MemberInGameMessage(party.Players[1].AccountName);

        using (Assert.Multiple())
        {
            await Assert.That(Notices(leaderFrames)).IsEquivalentTo([memberInGameMessage]);
            await Assert.That(Notices(memberFrames)).IsEquivalentTo([memberInGameMessage]);
            await Assert.That(LastGroupUpdateReleasesLoadingScreen(leaderFrames)).IsTrue();
            await Assert.That(LastGroupUpdateReleasesLoadingScreen(memberFrames)).IsTrue();
            await Assert.That(party.Group.Members.All(member => member.LoadingPercent is 0)).IsTrue();
            await Assert.That(party.Group.QueueStartTime).IsNull();
        }
    }

    [Test]
    public async Task Joining_A_Game_While_The_Party_Loads_Releases_The_Loading_Screens()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2);

        // A Game Client Which Is Still Connecting To A Match Server Has Not Reported A Game Yet, So The Search Starts, But The Game Client Ignores The Order To Load
        await party.StartSearch();

        bool loading = await ChatTestProtocol.ReadUntilCommand(party.Players[0].Stream, ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_START_LOADING, FrameTimeout) is not null;

        await ChatTestProtocol.ReadUntilCommand(party.Players[1].Stream, ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_START_LOADING, FrameTimeout);

        await ReportJoiningGame(party.Players[1]);

        List<(ushort Command, ChatBuffer Frame)> leaderFrames = await ReadThroughNotice(party.Players[0]);
        List<(ushort Command, ChatBuffer Frame)> memberFrames = await ReadThroughNotice(party.Players[1]);

        string memberInGameMessage = MatchmakingGroup.MemberInGameMessage(party.Players[1].AccountName);

        using (Assert.Multiple())
        {
            await Assert.That(loading).IsTrue();
            await Assert.That(Notices(leaderFrames)).IsEquivalentTo([memberInGameMessage]);
            await Assert.That(Notices(memberFrames)).IsEquivalentTo([memberInGameMessage]);
            await Assert.That(LastGroupUpdateReleasesLoadingScreen(leaderFrames)).IsTrue();
            await Assert.That(LastGroupUpdateReleasesLoadingScreen(memberFrames)).IsTrue();
            await Assert.That(party.Group.Leader.IsReady).IsFalse();
        }
    }

    [Test]
    public async Task Joining_Their_Own_Match_Leaves_A_Party_Undisturbed()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2, ChatProtocol.TMMType.TMM_TYPE_COOP);

        await using SpawnedMatch match = await SpawnedMatch.Spawn(host, party);

        await match.Announce(party.Players);

        // The Broker Unreadies A Party Once It Is Matched, So A Party Which Joins Its Own Match Is Not Loading
        await ReportJoiningGame(party.Players[0]);
        await ReportJoiningGame(party.Players[1]);

        foreach (ConnectedPlayer player in party.Players)
        {
            List<(ushort Command, ChatBuffer Frame)> frames = await ChatTestProtocol.ReadCommandsUntil(player.Stream, ChatProtocol.Command.CHAT_CMD_MESSAGE_ALL, QuietPeriod);

            using (Assert.Multiple())
            {
                await Assert.That(UpdatesGroup(frames)).IsFalse();
                await Assert.That(Notices(frames)).IsEmpty();
            }
        }
    }

    [Test]
    public async Task Starting_A_Search_While_The_Party_Waits_For_Its_Match_To_Start_Loads_Nothing_And_Tells_Every_Member()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2, ChatProtocol.TMMType.TMM_TYPE_COOP);

        await using SpawnedMatch match = await SpawnedMatch.Spawn(host, party);

        // A Game Client Which Is Loading Ignores The Send To Its Match, So A Search Must Not Start Between The Two
        await party.StartSearch();

        List<(ushort Command, ChatBuffer Frame)> leaderFrames = await ReadThroughNotice(party.Players[0]);
        List<(ushort Command, ChatBuffer Frame)> memberFrames = await ReadThroughNotice(party.Players[1]);

        using (Assert.Multiple())
        {
            await Assert.That(OrdersLoading(leaderFrames)).IsFalse();
            await Assert.That(OrdersLoading(memberFrames)).IsFalse();
            await Assert.That(Notices(leaderFrames)).IsEquivalentTo([MatchmakingGroup.MatchAboutToStartMessage]);
            await Assert.That(Notices(memberFrames)).IsEquivalentTo([MatchmakingGroup.MatchAboutToStartMessage]);
            await Assert.That(party.Group.Leader.IsReady).IsFalse();
            await Assert.That(party.Group.AssignedMatchGUID).IsEqualTo(match.Match.GUID);
        }
    }

    [Test]
    public async Task A_Search_Which_Starts_While_The_Party_Is_Sent_To_Its_Match_Loads_Only_After_Every_Member_Was_Sent()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2, ChatProtocol.TMMType.TMM_TYPE_COOP);

        MatchmakingMatch match = MatchmakingMatch.FromBotGroup(party.Group);

        Task? search = null;

        party.Group.StartMatch(match.GUID, (member, _) =>
        {
            // The Leader Clicks Play Before Anybody Is Sent, And The Search Gets Every Chance To Overtake The Sends
            search ??= Task.Run(() => party.Group.SendPlayerReadinessStatusUpdate(party.Players[0].Session, party.Group.Information.GameType, host.Services.GetRequiredService<MatchLockService>()));

            search.Wait(QuietPeriod);

            member.Session.SendAutoMatchConnect(match.ArrangedMatchType, Random.Shared.Next(1_000_000, int.MaxValue), "127.0.0.1", 11235, reminder: false);
        });

        if (search is not null)
            await search;

        foreach (ConnectedPlayer player in party.Players)
        {
            List<(ushort Command, ChatBuffer Frame)> frames = await ChatTestProtocol.ReadCommandsUntil(player.Stream, ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_START_LOADING, FrameTimeout);

            // A Game Client Which Is Loading Ignores The Send To Its Match, While One Which Is Connecting To Its Match Ignores The Order To Load
            using (Assert.Multiple())
            {
                await Assert.That(OrdersLoading(frames)).IsTrue();
                await Assert.That(frames.Any(frame => frame.Command is ChatProtocol.Command.CHAT_CMD_AUTO_MATCH_CONNECT)).IsTrue();
            }
        }
    }

    [Test]
    public async Task Queueing_With_An_Excessive_Rating_Disparity_Releases_The_Loading_Screens_And_Tells_Every_Member()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2);

        await SeedRating(host, party.Players[1].AccountID, party.Group.Information.StatisticsType, MatchmakingTestBuilder.OutlierHighTMR);

        await party.StartSearch();

        await party.FinishLoading(FrameTimeout);

        List<(ushort Command, ChatBuffer Frame)> leaderFrames = await ReadThroughNotice(party.Players[0]);
        List<(ushort Command, ChatBuffer Frame)> memberFrames = await ReadThroughNotice(party.Players[1]);

        using (Assert.Multiple())
        {
            await Assert.That(Notices(leaderFrames)).IsEquivalentTo([MatchmakingGroup.ExcessiveRatingDisparityMessage]);
            await Assert.That(Notices(memberFrames)).IsEquivalentTo([MatchmakingGroup.ExcessiveRatingDisparityMessage]);
            await Assert.That(LastGroupUpdateReleasesLoadingScreen(leaderFrames)).IsTrue();
            await Assert.That(LastGroupUpdateReleasesLoadingScreen(memberFrames)).IsTrue();
            await Assert.That(party.Group.Members.All(member => member.LoadingPercent is 0)).IsTrue();
            await Assert.That(party.Group.QueueStartTime).IsNull();
        }
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Racing_Requests_To_Queue_Are_Answered_Once(bool refused)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2);

        if (refused)
            await SeedRating(host, party.Players[1].AccountID, party.Group.Information.StatisticsType, MatchmakingTestBuilder.OutlierHighTMR);

        foreach (MatchmakingGroupMember member in party.Group.Members)
        {
            member.IsReady = true;
            member.LoadingPercent = 100;
        }

        // Players Who Finish Loading At The Same Moment Each Queue The Party, Because Their Connections Are Served At The Same Time
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => RequestQueue(host, party.Group)));

        foreach (ConnectedPlayer player in party.Players)
        {
            List<(ushort Command, ChatBuffer Frame)> frames = refused ? await ReadThroughNotice(player) : await ChatTestProtocol.ReadCommandsUntil(player.Stream, ChatProtocol.Command.CHAT_CMD_MESSAGE_ALL, QuietPeriod);

            using (Assert.Multiple())
            {
                await Assert.That(frames.Count(frame => frame.Command is ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_JOIN_QUEUE)).IsEqualTo(refused ? 0 : 1);
                await Assert.That(frames.Count(frame => frame.Command is ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_UPDATE)).IsEqualTo(refused ? 1 : 0);
                await Assert.That(Notices(frames).Count).IsEqualTo(refused ? 1 : 0);
            }
        }

        using (Assert.Multiple())
        {
            await Assert.That(party.Group.IsQueued).IsEqualTo(refused is false);
            await Assert.That(party.Group.Leader.IsReady).IsEqualTo(refused is false);
        }
    }

    [Test]
    public async Task A_Second_Request_Leaves_A_Queued_Party_Undisturbed()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2);

        await party.StartSearch();

        await party.FinishLoading(FrameTimeout);

        bool queued = await ChatTestProtocol.WaitUntil(() => party.Group.IsQueued, FrameTimeout);

        DateTimeOffset? queueStartTime = party.Group.QueueStartTime;

        // The Frames Of The Search Are Read First, So That Only What The Second Requests Cause Remains
        await ChatTestProtocol.ReadCommandsUntil(party.Players[0].Stream, ChatProtocol.Command.CHAT_CMD_MESSAGE_ALL, QuietPeriod);

        // A Player In A Game Would Have A New Search Refused, But The Party Has Its Place In The Queue Already
        await ReportJoiningGame(party.Players[1]);

        await ChatTestProtocol.WriteFrame(party.Players[0].Stream, ChatTestProtocol.BuildGroupJoinQueue());
        await party.StartSearch();

        List<(ushort Command, ChatBuffer Frame)> leaderFrames = await ChatTestProtocol.ReadCommandsUntil(party.Players[0].Stream, ChatProtocol.Command.CHAT_CMD_MESSAGE_ALL, QuietPeriod);

        using (Assert.Multiple())
        {
            await Assert.That(queued).IsTrue();
            await Assert.That(OrdersLoading(leaderFrames)).IsFalse();
            await Assert.That(UpdatesGroup(leaderFrames)).IsFalse();
            await Assert.That(Notices(leaderFrames)).IsEmpty();
            await Assert.That(party.Group.QueueStartTime).IsEqualTo(queueStartTime);
            await Assert.That(party.Group.Members.All(member => member.IsReady && member.LoadingPercent is 100)).IsTrue();
        }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task A_Party_Which_Is_Queued_Or_Matched_While_Its_Members_Are_Checked_Is_Not_Ordered_To_Load(bool matched)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2);

        // The Request Waits For The Distributed Cache To Say Whether A Member Is Locked, So The Party Changes While It Waits
        Task search = party.Group.SendPlayerReadinessStatusUpdate(party.Players[0].Session, party.Group.Information.GameType, host.Services.GetRequiredService<MatchLockService>());

        if (matched)
            _ = MatchmakingMatch.FromBotGroup(party.Group);

        else
            party.Group.QueueStartTime = DateTimeOffset.UtcNow;

        await search;

        List<(ushort Command, ChatBuffer Frame)> frames = await ChatTestProtocol.ReadCommandsUntil(party.Players[1].Stream, ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_START_LOADING, QuietPeriod);

        using (Assert.Multiple())
        {
            await Assert.That(OrdersLoading(frames)).IsFalse();
            await Assert.That(UpdatesGroup(frames)).IsFalse();
            await Assert.That(party.Group.Leader.IsReady).IsFalse();
        }
    }

    /// <summary>
    ///     Requests the queue for the group with services of its own, as the command of each player's connection does.
    /// </summary>
    private static async Task RequestQueue(ChatServerHost host, MatchmakingGroup group)
    {
        await using AsyncServiceScope scope = host.Services.CreateAsyncScope();

        await group.JoinQueue(scope.ServiceProvider.GetRequiredService<MerrickContext>(), scope.ServiceProvider.GetRequiredService<MatchLockService>());
    }

    /// <summary>
    ///     Gives an account a rating in the given statistics type, in the statistics which every account has from its creation.
    /// </summary>
    private static async Task SeedRating(ChatServerHost host, int accountID, AccountStatisticsType statisticsType, double rating)
    {
        await using AsyncServiceScope scope = host.Services.CreateAsyncScope();

        MerrickContext databaseContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

        AccountStatistics statistics = await databaseContext.AccountStatistics.SingleAsync(candidate => candidate.AccountID == accountID && candidate.Type == statisticsType);

        statistics.SkillRating = rating;

        await databaseContext.SaveChangesAsync();
    }

    /// <summary>
    ///     Reports that the player's game client is joining a game, and returns once the chat server knows.
    /// </summary>
    private static async Task ReportJoiningGame(ConnectedPlayer player)
    {
        await ChatTestProtocol.WriteFrame(player.Stream, ChatTestProtocol.BuildJoiningGame(GameServerAddress));

        if (await ChatTestProtocol.WaitUntil(() => player.Session.ReportedJoiningGame, FrameTimeout) is false)
            throw new InvalidOperationException(@$"The Game Of Account ""{player.AccountName}"" Was Not Reported Within The Timeout");
    }

    /// <summary>
    ///     Reads every frame up to and including the player's first notice, and every frame which follows it within the quiet period.
    /// </summary>
    private static async Task<List<(ushort Command, ChatBuffer Frame)>> ReadThroughNotice(ConnectedPlayer player)
    {
        List<(ushort Command, ChatBuffer Frame)> frames = await ChatTestProtocol.ReadCommandsUntil(player.Stream, ChatProtocol.Command.CHAT_CMD_MESSAGE_ALL, FrameTimeout);

        frames.AddRange(await ChatTestProtocol.ReadCommandsUntil(player.Stream, ChatProtocol.Command.CHAT_CMD_MESSAGE_ALL, QuietPeriod));

        return frames;
    }

    private static bool OrdersLoading(List<(ushort Command, ChatBuffer Frame)> frames)
        => frames.Any(frame => frame.Command is ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_START_LOADING);

    private static bool UpdatesGroup(List<(ushort Command, ChatBuffer Frame)> frames)
        => frames.Any(frame => frame.Command is ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_UPDATE);

    /// <summary>
    ///     Returns the messages of the matchmaking notices among the frames, in the order in which they arrived.
    ///     Reading a notice moves its frame past it, so it is called once for each list of frames.
    /// </summary>
    private static List<string> Notices(List<(ushort Command, ChatBuffer Frame)> frames)
        => [.. frames.Where(frame => frame.Command is ChatProtocol.Command.CHAT_CMD_MESSAGE_ALL).Select(frame => ChatTestProtocol.ParseNotice(frame.Frame))
            .Where(notice => notice.SenderName is MatchmakingGroup.MessageSenderName).Select(notice => notice.Message)];

    /// <summary>
    ///     Decides whether the last group update among the frames leaves a member unready, so that the game client hides its matchmaking loading screen ("CChatManager::HandleTMMPlayerUpdates").
    ///     Reading a group update moves its frame, so it is called once for each list of frames.
    /// </summary>
    private static bool LastGroupUpdateReleasesLoadingScreen(List<(ushort Command, ChatBuffer Frame)> frames)
    {
        ChatBuffer? lastUpdate = frames.LastOrDefault(frame => frame.Command is ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_UPDATE).Frame;

        return lastUpdate is not null && ChatTestProtocol.ParseGroupUpdateReadiness(lastUpdate).Any(isReady => isReady is false);
    }
}
