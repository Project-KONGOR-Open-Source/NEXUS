namespace ASPIRE.Tests.TRANSMUTANSTEIN.ChatServer.Tests.Matchmaking;

/// <summary>
///     Tests for what a match leaves of the groups which it was made of: a party may search again as soon as its match has started, and the end of the match returns to the menu only a group which still belongs to it.
///     The match is a bot match, which binds its players with no match lock, so that they may search again while it runs.
/// </summary>
[NotInParallel(nameof(ChatServerHost))]
public sealed class MatchmakingGroupReleaseTests(ServiceContainerContext containerContext)
{
    /// <summary>
    ///     How long a frame or a change of the group which is expected is awaited.
    /// </summary>
    private static readonly TimeSpan FrameTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    ///     How long the frames which a player receives are collected, so that a frame which must not arrive would be seen.
    /// </summary>
    private static readonly TimeSpan QuietPeriod = TimeSpan.FromSeconds(2);

    [Test]
    public async Task A_Party_Queues_Again_While_The_Match_Which_It_Left_Still_Runs()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2, ChatProtocol.TMMType.TMM_TYPE_COOP);

        await using SpawnedMatch match = await SpawnedMatch.Spawn(host, party);

        await match.Announce(party.Players);

        bool matchedUpOnceStarted = party.Group.MatchedUp;

        bool queued = await QueueAgain(party);

        using (Assert.Multiple())
        {
            await Assert.That(matchedUpOnceStarted).IsFalse();
            await Assert.That(queued).IsTrue();
            await Assert.That(party.Group.AssignedMatchGUID).IsNull();
            await Assert.That(party.Group.AssignedTeamGUID).IsNull();
            await Assert.That(party.Group.Members.Any(member => member.IsInGame)).IsFalse();
        }
    }

    [Test]
    public async Task The_End_Of_A_Match_Leaves_A_Party_Which_Has_Queued_Again_In_The_Queue()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2, ChatProtocol.TMMType.TMM_TYPE_COOP);

        await using SpawnedMatch match = await SpawnedMatch.Spawn(host, party);

        await match.Announce(party.Players);

        bool queued = await QueueAgain(party);

        // The Frames Of The New Search Are Read First, So That Only What The End Of The Match Sends Remains
        await ReadQuietly(party.Players[0]);

        await match.End();

        List<ushort> commands = await ReadQuietly(party.Players[0]);

        using (Assert.Multiple())
        {
            await Assert.That(queued).IsTrue();
            await Assert.That(commands.Contains(ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_UPDATE)).IsFalse();
            await Assert.That(party.Group.IsQueued).IsTrue();
            await Assert.That(party.Group.Members.All(member => member.IsReady && member.LoadingPercent is 100)).IsTrue();
        }
    }

    [Test]
    public async Task The_End_Of_A_Match_Leaves_A_Party_Which_Is_Committed_To_Another_Match_Committed()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2, ChatProtocol.TMMType.TMM_TYPE_COOP);

        await using SpawnedMatch match = await SpawnedMatch.Spawn(host, party);

        await match.Announce(party.Players);

        MatchmakingMatch nextMatch = MatchmakingMatch.FromBotGroup(party.Group);

        await match.End();

        using (Assert.Multiple())
        {
            await Assert.That(party.Group.MatchedUp).IsTrue();
            await Assert.That(party.Group.AssignedMatchGUID).IsEqualTo(nextMatch.GUID);
            await Assert.That(party.Group.AssignedTeamGUID).IsEqualTo(nextMatch.LegionTeam.GUID);
        }
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task The_End_Of_A_Match_Returns_Its_Party_To_The_Menu(bool announced)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2, ChatProtocol.TMMType.TMM_TYPE_COOP);

        await using SpawnedMatch match = await SpawnedMatch.Spawn(host, party);

        if (announced)
            await match.Announce(party.Players);

        foreach (ConnectedPlayer player in party.Players)
            await ReadQuietly(player);

        await match.End();

        using (Assert.Multiple())
        {
            foreach (ConnectedPlayer player in party.Players)
                await Assert.That(await ChatTestProtocol.ReadUntilCommand(player.Stream, ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_UPDATE, FrameTimeout)).IsNotNull();

            await Assert.That(MatchmakingService.GetMatchmakingGroup(party.Players[0].AccountID)).IsEqualTo(party.Group);
            await Assert.That(party.Group.MatchedUp).IsFalse();
            await Assert.That(party.Group.AssignedMatchGUID).IsNull();
            await Assert.That(party.Group.Members.Any(member => member.IsInGame)).IsFalse();
        }
    }

    [Test]
    public async Task The_End_Of_A_Match_Keeps_The_New_Group_Of_A_Player_Who_Queued_Alone()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 1, ChatProtocol.TMMType.TMM_TYPE_COOP);

        ConnectedPlayer player = party.Players[0];

        await using SpawnedMatch match = await SpawnedMatch.Spawn(host, party);

        await match.Announce(player);

        MatchmakingGroup? groupOnceStarted = MatchmakingService.GetMatchmakingGroup(player.AccountID);

        await ChatTestProtocol.WriteFrame(player.Stream, ChatTestProtocol.BuildGroupCreate(ChatProtocol.TMMType.TMM_TYPE_PVP));

        await ChatTestProtocol.WaitUntil(() => MatchmakingService.GetMatchmakingGroup(player.AccountID) is not null, FrameTimeout);

        MatchmakingGroup? newGroup = MatchmakingService.GetMatchmakingGroup(player.AccountID);

        await match.End();

        using (Assert.Multiple())
        {
            await Assert.That(groupOnceStarted).IsNull();
            await Assert.That(newGroup).IsNotNull();
            await Assert.That(MatchmakingService.GetMatchmakingGroup(player.AccountID)).IsEqualTo(newGroup);
        }
    }

    [Test]
    public async Task The_End_Of_A_Match_Keeps_And_Updates_A_Party_Which_Shrank_To_One_Member_During_It()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2, ChatProtocol.TMMType.TMM_TYPE_COOP);

        await using SpawnedMatch match = await SpawnedMatch.Spawn(host, party);

        await match.Announce(party.Players);

        party.Group.RemoveMember(party.Players[1].AccountID);

        await ReadQuietly(party.Players[0]);

        await match.End();

        bool updated = await ChatTestProtocol.ReadUntilCommand(party.Players[0].Stream, ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_UPDATE, FrameTimeout) is not null;

        using (Assert.Multiple())
        {
            await Assert.That(updated).IsTrue();
            await Assert.That(MatchmakingService.GetMatchmakingGroup(party.Players[0].AccountID)).IsEqualTo(party.Group);
            await Assert.That(party.Group.Leader.IsInGame).IsFalse();
        }
    }

    [Test]
    public async Task A_Party_Which_Shrank_To_One_Member_Before_Its_Match_Started_Is_Dropped_When_The_Member_Is_Sent_To_It()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2, ChatProtocol.TMMType.TMM_TYPE_COOP);

        await using SpawnedMatch match = await SpawnedMatch.Spawn(host, party);

        party.Group.RemoveMember(party.Players[1].AccountID);

        MatchmakingGroup? groupBeforeTheStart = MatchmakingService.GetMatchmakingGroup(party.Players[0].AccountID);

        // The Game Client Deletes A Group In Which It Is Alone When It Is Sent To A Match ("CChatManager::MatchmakingConnect")
        await match.Announce(party.Players[0]);

        using (Assert.Multiple())
        {
            await Assert.That(groupBeforeTheStart).IsEqualTo(party.Group);
            await Assert.That(MatchmakingService.GetMatchmakingGroup(party.Players[0].AccountID)).IsNull();
        }
    }

    [Test]
    public async Task Releasing_The_Loading_Screens_Of_A_Group_Which_Was_Sent_To_Its_Match_Sends_Nothing()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 1, ChatProtocol.TMMType.TMM_TYPE_COOP);

        party.Group.Unregister();

        bool released = party.Group.ReleaseLoadingScreens();

        // The Game Client Deleted The Group When It Was Sent To The Match, And A Group Update Would Put It Back Into A Group Which The Chat Server Has Dropped
        List<ushort> commands = await ReadQuietly(party.Players[0]);

        using (Assert.Multiple())
        {
            await Assert.That(released).IsFalse();
            await Assert.That(commands.Contains(ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_UPDATE)).IsFalse();
        }
    }

    /// <summary>
    ///     Searches again with the party for a match of players, for which it waits in the queue, and returns whether it was queued.
    /// </summary>
    private static async Task<bool> QueueAgain(ConnectedParty party)
    {
        party.Group.Information = MatchmakingTestBuilder.Information(gameType: ChatProtocol.TMMGameType.TMM_GAME_TYPE_CAMPAIGN_NORMAL);

        await party.StartSearch();

        await party.FinishLoading(FrameTimeout);

        return await ChatTestProtocol.WaitUntil(() => party.Group.IsQueued, FrameTimeout);
    }

    /// <summary>
    ///     Reads the commands of every frame which the player receives within the quiet period.
    /// </summary>
    private static async Task<List<ushort>> ReadQuietly(ConnectedPlayer player)
        => [.. (await ChatTestProtocol.ReadCommandsUntil(player.Stream, ChatProtocol.Command.CHAT_CMD_MESSAGE_ALL, QuietPeriod)).Select(frame => frame.Command)];
}
