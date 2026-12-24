namespace ASPIRE.Tests.TRANSMUTANSTEIN.ChatServer.Tests.Matchmaking;

/// <summary>
///     Tests for what a matchmaking group is told when one of its players leaves it.
///     The game client leaves its group by itself before it asks the chat server to, which it also does before it connects to a match to spectate or to mentor, and it reports an update which names its own leader as the one who left as a disbanded group.
///     Every other update puts it back into the group, so the last update which a player is sent decides whether their game client shows a group.
/// </summary>
[NotInParallel(nameof(ChatServerHost))]
public sealed class MatchmakingGroupLeaveTests(ServiceContainerContext containerContext)
{
    /// <summary>
    ///     How long the answer to a command is awaited.
    /// </summary>
    private static readonly TimeSpan FrameTimeout = TimeSpan.FromSeconds(10);

    [Test]
    [Arguments(ChatProtocol.TMMUpdateType.TMM_PARTIAL_GROUP_UPDATE)]
    [Arguments(ChatProtocol.TMMUpdateType.TMM_FULL_GROUP_UPDATE)]
    public async Task An_Update_Lists_As_Many_Members_As_It_Counts_While_A_Member_Leaves(ChatProtocol.TMMUpdateType updateType)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2);

        ConnectedPlayer leader = party.Players[0];

        // A Join And A Removal Replace The List Of Members, So An Update Is Only Right When It Reads The List Once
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
                party.Group.MulticastUpdate(leader.AccountID, updateType);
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

            int memberCount = updateType is ChatProtocol.TMMUpdateType.TMM_FULL_GROUP_UPDATE
                ? ChatTestProtocol.ParseGroupUpdateFriends(frame).Count
                : ChatTestProtocol.ParseGroupUpdateMembers(frame).Count;

            // The Game Client Takes Anything Behind The Last Entry For The Next Command, And Disconnects If There Is No Such Command
            await Assert.That(memberCount).IsBetween(leaderAlone.Count, everyMember.Count);
            await Assert.That(frame.Size - frame.Offset).IsEqualTo(0);
        }
    }

    [Test]
    [Arguments(1, 0)]
    [Arguments(2, 0)]
    [Arguments(2, 1)]
    public async Task A_Player_Who_Leaves_Is_Told_So_Without_A_Disbanded_Group_And_The_Others_Are_Told(int memberCount, int leaverIndex)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount);

        ConnectedPlayer leaver = party.Players[leaverIndex];

        // A Player's Commands Are Handled In Order, So Every Frame Which The Leave Sends To The Leaver Arrives Before The Answer To The Ping
        await ChatTestProtocol.WriteFrame(leaver.Stream, ChatTestProtocol.BuildGroupLeave());
        await ChatTestProtocol.WriteFrame(leaver.Stream, ChatTestProtocol.BuildPing());

        List<(ushort Command, ChatBuffer Frame)> frames = await ChatTestProtocol.ReadCommandsUntil(leaver.Stream, ChatProtocol.Bidirectional.NET_CHAT_PONG, FrameTimeout);

        List<ChatBuffer> updates = [.. frames.Where(frame => frame.Command is ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_UPDATE).Select(frame => frame.Frame)];

        await Assert.That(updates.Count).IsEqualTo(1);

        ChatBuffer update = updates.Single();

        // The Subject Is Read From A Copy, Because Both Readings Start Behind The Command Bytes
        ChatBuffer copy = new (update.Data[(int) update.Offset..(int) update.Size]);

        (ChatProtocol.TMMUpdateType updateType, int accountID, byte count, int leaderAccountID) = ChatTestProtocol.ParseGroupUpdateSubject(copy);

        using (Assert.Multiple())
        {
            await Assert.That(updateType).IsEqualTo(ChatProtocol.TMMUpdateType.TMM_PLAYER_LEFT_GROUP);
            await Assert.That(accountID).IsEqualTo(leaver.AccountID);
            await Assert.That(leaderAccountID).IsNotEqualTo(leaver.AccountID);
            await Assert.That(count).IsEqualTo((byte) 0);
            await Assert.That(ChatTestProtocol.ParseGroupUpdateMembers(update)).IsEmpty();
            await Assert.That(update.Size - update.Offset).IsEqualTo(0);
            await Assert.That(MatchmakingService.GetMatchmakingGroup(leaver.AccountID)).IsNull();

            foreach (ConnectedPlayer player in party.Players.Except([leaver]))
                await Assert.That(await ChatTestProtocol.ReadUntilCommand(player.Stream, ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_UPDATE, FrameTimeout)).IsNotNull();
        }
    }

    /// <summary>
    ///     The new interface leaves the group by itself when the leader leaves, and a player can press the button at the same moment, so the updates about the leader's departure are on their way to every member who asks to leave here.
    /// </summary>
    [Test]
    [Arguments(2)]
    [Arguments(3)]
    public async Task Members_Who_Leave_After_Their_Leader_Are_Not_Left_With_A_Group(int memberCount)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount);

        foreach (ConnectedPlayer player in party.Players)
        {
            await ChatTestProtocol.WriteFrame(player.Stream, ChatTestProtocol.BuildGroupLeave());

            bool showsGroup = await ShowsGroup(player);

            using (Assert.Multiple())
            {
                await Assert.That(showsGroup).IsFalse();
                await Assert.That(MatchmakingService.GetMatchmakingGroup(player.AccountID)).IsNull();
            }
        }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task An_Update_Which_Is_On_Its_Way_When_A_Player_Leaves_Or_Is_Kicked_Does_Not_Put_Them_Back_Into_The_Group(bool isKicked)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2);
        using ManualResetEventSlim isOnItsWay = new ();
        using ManualResetEventSlim hasLeft = new ();

        ConnectedPlayer leaver = party.Players[1];

        // The Update Is Held Back Until The Player Has Left, Or For A Moment When The Leave Itself Waits For The Update
        Task updating = Task.Run(() => party.Group.MulticastUpdate(party.Players[0].AccountID, ChatProtocol.TMMUpdateType.TMM_PARTIAL_GROUP_UPDATE, isRecipient: member =>
        {
            if (member.Account.ID == leaver.AccountID)
            {
                isOnItsWay.Set();
                hasLeft.Wait(TimeSpan.FromMilliseconds(500));
            }

            return true;
        }));

        await Assert.That(isOnItsWay.Wait(FrameTimeout)).IsTrue();

        if (isKicked)
            party.Group.KickMember(leaver.AccountID);

        else
            MatchmakingService.LeaveGroup(leaver.AccountID);

        hasLeft.Set();

        await updating;

        await Assert.That(await ShowsGroup(leaver)).IsFalse();
    }

    [Test]
    [Arguments(ChatProtocol.TMMUpdateType.TMM_PARTIAL_GROUP_UPDATE)]
    [Arguments(ChatProtocol.TMMUpdateType.TMM_FULL_GROUP_UPDATE)]
    public async Task An_Update_For_A_Group_Which_Everybody_Has_Left_Is_Sent_To_Nobody(ChatProtocol.TMMUpdateType updateType)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 1);

        ConnectedPlayer leaver = party.Players[0];

        MatchmakingService.LeaveGroup(leaver.AccountID);

        // A Player Who Rejects An Invite Finds The Inviter's Group Before The Inviter Leaves It, And Sends The Update Afterwards
        await Assert.That(() => party.Group.MulticastUpdate(leaver.AccountID, updateType)).ThrowsNothing();

        await Assert.That(await ShowsGroup(leaver)).IsFalse();
    }

    [Test]
    public async Task A_Group_Which_Everybody_Has_Left_Does_Not_Join_The_Queue()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 1);

        MatchmakingService.LeaveGroup(party.Players[0].AccountID);

        await using AsyncServiceScope scope = host.Services.CreateAsyncScope();

        // The Last Member Can Leave While Their Report That They Have Loaded Is Being Carried Out
        await party.Group.JoinQueue(scope.ServiceProvider.GetRequiredService<MerrickContext>(), scope.ServiceProvider.GetRequiredService<MatchLockService>());

        await Assert.That(party.Group.QueueStartTime).IsNull();
    }

    [Test]
    public async Task An_Update_For_A_Group_Which_Has_Members_But_No_Leader_Fails()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2);

        MatchmakingGroupMember leader = party.Group.Leader;

        leader.IsLeader = false;

        try
        {
            await Assert.That(() => party.Group.MulticastUpdate(party.Players[0].AccountID, ChatProtocol.TMMUpdateType.TMM_PARTIAL_GROUP_UPDATE)).Throws<InvalidOperationException>();
        }

        // The Players Of The Party Leave The Group When The Test Ends, Which Needs A Leader
        finally
        {
            leader.IsLeader = true;
        }
    }

    [Test]
    public async Task An_Update_Which_Is_Sent_While_The_Leader_Leaves_Finds_A_Leader()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 3);

        ConnectedPlayer leader = party.Players[0];

        for (int round = 0; round < 50; round++)
        {
            // The Group Is Queued, So That Its Members Hear That It Leaves The Queue While The Leader Is Being Removed
            MatchmakingGroup group = MatchmakingTestBuilder.BuildGroup([.. party.Players.Select(player => player.Session)], party.Group.Information);

            // The Round Before Has Left The Group To Another Player
            foreach (ConnectedPlayer player in party.Players)
                MatchmakingService.Groups.TryRemove(player.AccountID, out _);

            MatchmakingService.Groups[leader.AccountID] = group;

            using CancellationTokenSource enough = new ();
            using ManualResetEventSlim hasStarted = new ();

            Task updating = Task.Run(() =>
            {
                while (enough.IsCancellationRequested is false)
                {
                    group.MulticastUpdate(group.Leader.Account.ID, ChatProtocol.TMMUpdateType.TMM_PARTIAL_GROUP_UPDATE);

                    hasStarted.Set();
                }
            });

            try
            {
                await Assert.That(hasStarted.Wait(FrameTimeout)).IsTrue();

                MatchmakingService.LeaveGroup(leader.AccountID);
            }

            finally
            {
                await enough.CancelAsync();
            }

            // An Update Which Found No Leader Has Ended The Task With Its Exception
            await updating;

            await Assert.That(await ShowsGroup(leader)).IsFalse();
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

    /// <summary>
    ///     Whether the game client of a player who has asked to leave shows a group, once it has read everything which the chat server has sent the player until now, as "CChatManager::HandleTMMPlayerUpdates" decides it.
    /// </summary>
    private static async Task<bool> ShowsGroup(ConnectedPlayer player)
    {
        await ChatTestProtocol.WriteFrame(player.Stream, ChatTestProtocol.BuildPing());

        List<(ushort Command, ChatBuffer Frame)> frames = await ChatTestProtocol.ReadCommandsUntil(player.Stream, ChatProtocol.Bidirectional.NET_CHAT_PONG, FrameTimeout);

        await Assert.That(frames.Any(frame => frame.Command is ChatProtocol.Bidirectional.NET_CHAT_PONG)).IsTrue();

        bool showsGroup = false;

        foreach ((ushort command, ChatBuffer frame) in frames)
        {
            if (command is not ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_UPDATE)
                continue;

            (ChatProtocol.TMMUpdateType updateType, int accountID, _, int leaderAccountID) = ChatTestProtocol.ParseGroupUpdateSubject(frame);

            showsGroup = updateType switch
            {
                ChatProtocol.TMMUpdateType.TMM_PLAYER_LEFT_GROUP        => showsGroup && accountID != player.AccountID && accountID != leaderAccountID,
                ChatProtocol.TMMUpdateType.TMM_PLAYER_KICKED_FROM_GROUP => showsGroup && accountID != player.AccountID,
                _                                                       => true
            };
        }

        return showsGroup;
    }
}
