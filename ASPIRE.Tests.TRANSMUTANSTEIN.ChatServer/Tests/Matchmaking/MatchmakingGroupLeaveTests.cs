namespace ASPIRE.Tests.TRANSMUTANSTEIN.ChatServer.Tests.Matchmaking;

/// <summary>
///     Tests for what a matchmaking group is told when one of its players leaves it.
///     The game client leaves its group by itself before it asks the chat server to, which it also does before it connects to a match to spectate or to mentor, and it reports an update which names its own leader as the one who left as a disbanded group.
/// </summary>
[NotInParallel(nameof(ChatServerHost))]
public sealed class MatchmakingGroupLeaveTests(ServiceContainerContext containerContext)
{
    /// <summary>
    ///     How long the answer to a command is awaited.
    /// </summary>
    private static readonly TimeSpan FrameTimeout = TimeSpan.FromSeconds(10);

    [Test]
    public async Task An_Update_Lists_As_Many_Members_As_It_Counts_While_A_Member_Leaves()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2);

        ConnectedPlayer leader = party.Players[0];

        // A Join And A Removal Replace The List Of Members, Which Not Every Sender Of An Update Waits For
        List<MatchmakingGroupMember> everyMember = party.Group.Members;
        List<MatchmakingGroupMember> leaderAlone = [party.Group.Leader];

        using CancellationTokenSource enough = new ();

        Task comingAndGoing = Task.Run(() =>
        {
            while (enough.IsCancellationRequested is false)
            {
                party.Group.Members = leaderAlone;
                party.Group.Members = everyMember;
            }
        });

        try
        {
            for (int update = 0; update < 1000; update++)
                party.Group.MulticastUpdate(leader.AccountID, ChatProtocol.TMMUpdateType.TMM_PARTIAL_GROUP_UPDATE);
        }

        finally
        {
            await enough.CancelAsync();
            await comingAndGoing;
        }

        for (int update = 0; update < 1000; update++)
        {
            ChatBuffer? frame = await ChatTestProtocol.ReadUntilCommand(leader.Stream, ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_UPDATE, FrameTimeout);

            await Assert.That(frame).IsNotNull();

            if (frame is null)
                return;

            // The Game Client Takes Anything Behind The Last Member For The Next Command, And Disconnects If There Is No Such Command
            await Assert.That(ChatTestProtocol.ParseGroupUpdateMembers(frame)).IsNotEmpty();
            await Assert.That(frame.Size - frame.Offset).IsEqualTo(0);
        }
    }

    [Test]
    [Arguments(1, 0)]
    [Arguments(2, 0)]
    [Arguments(2, 1)]
    public async Task A_Player_Who_Leaves_Is_Sent_No_Update_And_The_Others_Are_Told(int memberCount, int leaverIndex)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount);

        ConnectedPlayer leaver = party.Players[leaverIndex];

        // A Player's Commands Are Handled In Order, So Every Frame Which The Leave Sends To The Leaver Arrives Before The Answer To The Ping
        await ChatTestProtocol.WriteFrame(leaver.Stream, ChatTestProtocol.BuildGroupLeave());
        await ChatTestProtocol.WriteFrame(leaver.Stream, ChatTestProtocol.BuildPing());

        List<(ushort Command, ChatBuffer Frame)> frames = await ChatTestProtocol.ReadCommandsUntil(leaver.Stream, ChatProtocol.Bidirectional.NET_CHAT_PONG, FrameTimeout);

        using (Assert.Multiple())
        {
            await Assert.That(frames.Any(frame => frame.Command is ChatProtocol.Bidirectional.NET_CHAT_PONG)).IsTrue();
            await Assert.That(frames.Any(frame => frame.Command is ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_UPDATE)).IsFalse();
            await Assert.That(MatchmakingService.GetMatchmakingGroup(leaver.AccountID)).IsNull();

            foreach (ConnectedPlayer player in party.Players.Except([leaver]))
                await Assert.That(await ChatTestProtocol.ReadUntilCommand(player.Stream, ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_UPDATE, FrameTimeout)).IsNotNull();
        }
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task A_Leader_Who_Moves_To_Another_Group_Is_Not_Told_That_They_Left_Their_Own(bool createsGroup)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 1);
        using ConnectedParty otherParty = await ConnectedParty.Seed(host, memberCount: 1);

        ConnectedPlayer leader = party.Players[0];

        await ChatTestProtocol.WriteFrame(leader.Stream, createsGroup
            ? ChatTestProtocol.BuildGroupCreate(ChatProtocol.TMMType.TMM_TYPE_PVP)
            : ChatTestProtocol.BuildGroupJoin(otherParty.Players[0].AccountName));

        await ChatTestProtocol.WriteFrame(leader.Stream, ChatTestProtocol.BuildPing());

        List<(ushort Command, ChatBuffer Frame)> frames = await ChatTestProtocol.ReadCommandsUntil(leader.Stream, ChatProtocol.Bidirectional.NET_CHAT_PONG, FrameTimeout);

        List<ChatProtocol.TMMUpdateType> updates = [.. frames
            .Where(frame => frame.Command is ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_UPDATE)
            .Select(frame => (ChatProtocol.TMMUpdateType) frame.Frame.ReadInt8())];

        using (Assert.Multiple())
        {
            await Assert.That(updates).IsNotEmpty();
            await Assert.That(updates).DoesNotContain(ChatProtocol.TMMUpdateType.TMM_PLAYER_LEFT_GROUP);
            await Assert.That(MatchmakingService.GetMatchmakingGroup(leader.AccountID)).IsNotEqualTo(party.Group);
        }
    }
}
