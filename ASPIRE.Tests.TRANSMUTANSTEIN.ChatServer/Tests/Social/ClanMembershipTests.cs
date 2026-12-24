namespace ASPIRE.Tests.TRANSMUTANSTEIN.ChatServer.Tests.Social;

/// <summary>
///     Tests for creating a clan and for joining one, neither of which may take an account out of the clan which it is already in, because that clan could lose its leader.
///     They also cover who hears from a clan, which is whoever is in it at that moment, no matter who was in it when the sender connected.
/// </summary>
[NotInParallel(nameof(ChatServerHost))]
public sealed class ClanMembershipTests(ServiceContainerContext containerContext)
{
    /// <summary>
    ///     How long a frame which is expected to arrive is awaited.
    /// </summary>
    private static readonly TimeSpan FrameTimeout = TimeSpan.FromSeconds(10);

    [Test]
    public async Task A_New_Clan_Is_Led_By_Its_Founder()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        List<ConnectedPlayer> players = await ConnectPlayers(host, count: 5);

        try
        {
            string clanTag = NewClanTag();

            await RequestClan(players[0], clanTag, [.. players.Skip(1).Select(player => player.AccountName)]);
            await WaitForInvites(players.Skip(1));
            await AcceptInvites(players.Skip(1));

            ChatBuffer? complete = await ChatTestProtocol.ReadUntilCommand(players[0].Stream, ChatProtocol.Command.CHAT_CMD_CLAN_CREATE_COMPLETE, FrameTimeout);

            await Assert.That(complete).IsNotNull();

            // The Last Members Accept At The Same Time, And Only One Of Them May Create The Clan, Because A Second Attempt Fails And Tells The Founder So
            await ChatTestProtocol.WriteFrame(players[0].Stream, ChatTestProtocol.BuildPing());

            List<(ushort Command, ChatBuffer Frame)> frames = await ChatTestProtocol.ReadCommandsUntil(players[0].Stream, ChatProtocol.Bidirectional.NET_CHAT_PONG, FrameTimeout);

            await Assert.That(frames.Any(frame => frame.Command is ChatProtocol.Command.CHAT_CMD_CLAN_CREATE_FAIL_CLAN)).IsFalse();

            List<Account> members = await ReadClanMembers(host, clanTag);

            using (Assert.Multiple())
            {
                await Assert.That(members.Count).IsEqualTo(5);
                await Assert.That(members.Single(member => member.ClanTier is ClanTier.Leader).ID).IsEqualTo(players[0].AccountID);
                await Assert.That(members.Count(member => member.ClanTier is ClanTier.Officer)).IsEqualTo(4);
                await Assert.That(players[0].Session.Account.Clan?.Members.Count).IsEqualTo(5);
            }
        }

        finally
        {
            Disconnect(players);
        }
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task A_Clan_Cannot_Be_Requested_With_The_Same_Founding_Member_Twice(bool repeatsFounder)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        List<ConnectedPlayer> players = await ConnectPlayers(host, count: 4);

        try
        {
            // The Game Client Accepts Names In Any Letter Case
            string repeatedName = players[repeatsFounder ? 0 : 1].AccountName.ToLowerInvariant();

            await RequestClan(players[0], NewClanTag(), [.. players.Skip(1).Select(player => player.AccountName), repeatedName]);

            ChatBuffer? failure = await ChatTestProtocol.ReadUntilCommand(players[0].Stream, ChatProtocol.Command.CHAT_CMD_CLAN_CREATE_FAIL_DUPE, FrameTimeout);

            using (Assert.Multiple())
            {
                await Assert.That(failure).IsNotNull();
                await Assert.That(PendingClan.Creations.ContainsKey(players[0].AccountID)).IsFalse();
            }
        }

        finally
        {
            Disconnect(players);
        }
    }

    [Test]
    [Arguments(0)]
    [Arguments(1)]
    public async Task A_Clan_Is_Not_Created_If_One_Of_Its_Founders_Is_In_A_Clan_By_Then(int playerIndex)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        List<ConnectedPlayer> players = await ConnectPlayers(host, count: 5);

        try
        {
            string clanTag = NewClanTag();

            await RequestClan(players[0], clanTag, [.. players.Skip(1).Select(player => player.AccountName)]);
            await WaitForInvites(players.Skip(1));

            await ChatTestData.SeedClanMember(host.Services, players[playerIndex].AccountID);

            await AcceptInvites(players.Skip(1));

            ChatBuffer? failure = await ChatTestProtocol.ReadUntilCommand(players[0].Stream, ChatProtocol.Command.CHAT_CMD_CLAN_CREATE_FAIL_CLAN, FrameTimeout);

            await Assert.That(failure).IsNotNull();

            using (Assert.Multiple())
            {
                await Assert.That(failure?.ReadString()).IsEqualTo(players[playerIndex].AccountName);
                await Assert.That(await ReadClanMembers(host, clanTag)).IsEmpty();
                await Assert.That((await ReadAccount(host, players[playerIndex].AccountID)).ClanTier).IsEqualTo(ClanTier.Leader);
            }
        }

        finally
        {
            Disconnect(players);
        }
    }

    [Test]
    [Arguments(true,  ChatProtocol.Command.CHAT_CMD_CLAN_CREATE_FAIL_NAME)]
    [Arguments(false, ChatProtocol.Command.CHAT_CMD_CLAN_CREATE_FAIL_TAG)]
    public async Task The_Founder_Is_Told_If_Another_Clan_Takes_The_Name_Or_The_Tag_At_The_Same_Time(bool takesName, ushort expectedFailure)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        List<ConnectedPlayer> players = await ConnectPlayers(host, count: 5);

        try
        {
            (_, int otherFounderID, _, _) = await ChatTestData.SeedPlayer(host);

            string clanTag = NewClanTag();

            await RequestClan(players[0], clanTag, [.. players.Skip(1).Select(player => player.AccountName)]);

            await WaitForInvites(players.Skip(1));

            await using AsyncServiceScope scope = host.Services.CreateAsyncScope();

            MerrickContext databaseContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

            await databaseContext.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                await using IDbContextTransaction transaction = await databaseContext.Database.BeginTransactionAsync();

                Account otherFounder = await databaseContext.Accounts.SingleAsync(account => account.ID == otherFounderID);

                otherFounder.Clan = new Clan { Name = takesName ? $"Clan {clanTag}" : $"Other {clanTag}", Tag = takesName ? NewClanTag() : clanTag };
                otherFounder.ClanTier = ClanTier.Leader;

                await databaseContext.SaveChangesAsync();

                await AcceptInvites(players.Skip(1));

                await Assert.That(await databaseContext.WaitUntilBlocking(FrameTimeout)).IsTrue();

                await transaction.CommitAsync();
            });

            await Assert.That(await ChatTestProtocol.ReadUntilCommand(players[0].Stream, expectedFailure, FrameTimeout)).IsNotNull();
            await Assert.That((await ReadAccount(host, players[0].AccountID)).Clan).IsNull();
        }

        finally
        {
            Disconnect(players);
        }
    }

    [Test]
    public async Task An_Invite_Accepted_By_The_Leader_Of_Another_Clan_Changes_Nothing_And_The_Inviter_Is_Told()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        ConnectedPlayer inviter = await ConnectClanLeader(host);
        ConnectedPlayer invitee = (await ConnectPlayers(host, count: 1)).Single();

        try
        {
            await ChatTestProtocol.WriteFrame(inviter.Stream, ChatTestProtocol.BuildClanInvite(invitee.AccountName));

            await Assert.That(await ChatTestProtocol.ReadUntilCommand(invitee.Stream, ChatProtocol.Command.CHAT_CMD_CLAN_ADD_MEMBER, FrameTimeout)).IsNotNull();

            await ChatTestData.SeedClanMember(host.Services, invitee.AccountID);

            Account before = await ReadAccount(host, invitee.AccountID);

            await AcceptInvites([invitee]);

            ChatBuffer? failure = await ChatTestProtocol.ReadUntilCommand(inviter.Stream, ChatProtocol.Command.CHAT_CMD_CLAN_ADD_FAIL_CLAN, FrameTimeout);

            Account after = await ReadAccount(host, invitee.AccountID);

            using (Assert.Multiple())
            {
                await Assert.That(failure).IsNotNull();
                await Assert.That(after.Clan?.ID).IsEqualTo(before.Clan?.ID);
                await Assert.That(after.ClanTier).IsEqualTo(ClanTier.Leader);
            }
        }

        finally
        {
            Disconnect([inviter, invitee]);
        }
    }

    [Test]
    public async Task An_Accepted_Invite_Makes_The_Player_A_Member()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        ConnectedPlayer inviter = await ConnectClanLeader(host);
        ConnectedPlayer invitee = (await ConnectPlayers(host, count: 1)).Single();

        try
        {
            await JoinClan(inviter, invitee);

            await Assert.That(await ChatTestProtocol.ReadUntilCommand(inviter.Stream, ChatProtocol.Command.CHAT_CMD_NEW_CLAN_MEMBER, FrameTimeout)).IsNotNull();

            Account account = await ReadAccount(host, invitee.AccountID);

            using (Assert.Multiple())
            {
                await Assert.That(account.Clan?.ID).IsEqualTo(inviter.Session.Account.Clan?.ID);
                await Assert.That(account.ClanTier).IsEqualTo(ClanTier.Member);
            }
        }

        finally
        {
            Disconnect([inviter, invitee]);
        }
    }

    [Test]
    public async Task A_Player_Who_Joins_A_Clan_Is_Told_Which_Clan_They_Joined()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        ConnectedPlayer inviter = await ConnectClanLeader(host);
        ConnectedPlayer invitee = (await ConnectPlayers(host, count: 1)).Single();

        try
        {
            await JoinClan(inviter, invitee);

            ChatBuffer? notification = await ChatTestProtocol.ReadUntilCommand(invitee.Stream, ChatProtocol.Command.CHAT_CMD_NEW_CLAN_MEMBER, FrameTimeout);

            await AssertTellsPlayerTheirClan(notification, invitee, inviter.Session.Account.Clan);
        }

        finally
        {
            Disconnect([inviter, invitee]);
        }
    }

    [Test]
    public async Task The_Other_Members_Of_A_Clan_Know_A_New_Member_Before_They_Are_Told_Who_Joined()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        ConnectedPlayer inviter = await ConnectClanLeader(host);
        ConnectedPlayer invitee = (await ConnectPlayers(host, count: 1)).Single();

        try
        {
            // The Game Client Joins The Channel Of Its Player's Clan After It Connects
            await ChatTestProtocol.WriteFrame(inviter.Stream, ChatTestProtocol.BuildJoinChannel($"{inviter.Session.Account.Clan?.GetChatChannelName()}"));

            await Assert.That(await ChatTestProtocol.ReadUntilCommand(inviter.Stream, ChatProtocol.Command.CHAT_CMD_CHANGED_CHANNEL, FrameTimeout)).IsNotNull();

            await JoinClan(inviter, invitee);

            List<(ushort Command, ChatBuffer Frame)> frames = await ChatTestProtocol.ReadCommandsUntil(inviter.Stream, ChatProtocol.Command.CHAT_CMD_NEW_CLAN_MEMBER, FrameTimeout);

            (ushort lastCommand, ChatBuffer notification) = frames.Last();

            using (Assert.Multiple())
            {
                await Assert.That(lastCommand).IsEqualTo(ChatProtocol.Command.CHAT_CMD_NEW_CLAN_MEMBER);
                await Assert.That(notification.ReadInt32()).IsEqualTo(invitee.AccountID);

                // The Game Client Takes Anything Behind The Account's ID For The Next Command, And Disconnects If There Is No Such Command
                await Assert.That(notification.Size - notification.Offset).IsEqualTo(0);

                await Assert.That(frames.SelectMany(ReadPlayersInChannel)).Contains(invitee.AccountID);
            }
        }

        finally
        {
            Disconnect([inviter, invitee]);
        }
    }

    [Test]
    public async Task The_Founders_Of_A_Clan_Know_Each_Other_Before_They_Are_Told_Which_Clan_They_Joined()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        List<ConnectedPlayer> players = await ConnectPlayers(host, count: 5);

        try
        {
            await RequestClan(players[0], NewClanTag(), [.. players.Skip(1).Select(player => player.AccountName)]);
            await WaitForInvites(players.Skip(1));
            await AcceptInvites(players.Skip(1));

            foreach (ConnectedPlayer player in players)
            {
                bool isFounder = player == players[0];

                List<(ushort Command, ChatBuffer Frame)> frames = await ChatTestProtocol.ReadCommandsUntil(player.Stream,
                    isFounder ? ChatProtocol.Command.CHAT_CMD_CLAN_CREATE_COMPLETE : ChatProtocol.Command.CHAT_CMD_NEW_CLAN_MEMBER, FrameTimeout);

                ChatBuffer notification = frames.Last().Frame;

                // The Founder Gets Both Commands In One Frame
                if (isFounder)
                    await Assert.That((ushort) notification.ReadInt16()).IsEqualTo(ChatProtocol.Command.CHAT_CMD_NEW_CLAN_MEMBER);

                await AssertTellsPlayerTheirClan(notification, player, players[0].Session.Account.Clan);

                await Assert.That(frames.SelectMany(ReadPlayersInChannel).Distinct()).IsEquivalentTo(players.Select(founder => founder.AccountID));
            }
        }

        finally
        {
            Disconnect(players);
        }
    }

    [Test]
    public async Task A_Player_Who_Is_In_Too_Many_Channels_For_The_Clans_Channel_Still_Joins_The_Clan()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        ConnectedPlayer inviter = await ConnectClanLeader(host);
        ConnectedPlayer invitee = (await ConnectPlayers(host, count: 1)).Single();

        try
        {
            for (int index = 0; index < ChatProtocol.MAX_CHANNELS_PER_CLIENT; index++)
                await ChatTestProtocol.WriteFrame(invitee.Stream, ChatTestProtocol.BuildJoinChannel($"Occupied Channel {index}"));

            await ReadPendingFrames(invitee);

            await Assert.That(invitee.Session.CurrentChannels.Count).IsEqualTo((int) ChatProtocol.MAX_CHANNELS_PER_CLIENT);

            await JoinClan(inviter, invitee);

            List<(ushort Command, ChatBuffer Frame)> frames = await ChatTestProtocol.ReadCommandsUntil(invitee.Stream, ChatProtocol.Command.CHAT_CMD_NEW_CLAN_MEMBER, FrameTimeout);

            await Assert.That(frames.Select(frame => frame.Command)).Contains(ChatProtocol.Command.CHAT_CMD_MAX_CHANNELS);

            await AssertTellsPlayerTheirClan(frames.Last().Frame, invitee, inviter.Session.Account.Clan);

            ChatBuffer? notification = await ChatTestProtocol.ReadUntilCommand(inviter.Stream, ChatProtocol.Command.CHAT_CMD_NEW_CLAN_MEMBER, FrameTimeout);

            await Assert.That(notification?.ReadInt32()).IsEqualTo(invitee.AccountID);

            // Both Players Are Still Connected
            await ReadPendingFrames(invitee);
            await ReadPendingFrames(inviter);
        }

        finally
        {
            Disconnect([inviter, invitee]);
        }
    }

    [Test]
    public async Task A_Message_To_The_Clan_Reaches_A_Player_Who_Joined_After_The_Sender_Connected()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        List<ConnectedPlayer> players = await ConnectClan(host, memberCount: 1);

        try
        {
            await ChatTestProtocol.WriteFrame(players[0].Stream, ChatTestProtocol.BuildClanWhisper("Welcome"));

            ChatBuffer? message = await ChatTestProtocol.ReadUntilCommand(players[1].Stream, ChatProtocol.Command.CHAT_CMD_CLAN_WHISPER, FrameTimeout);

            await Assert.That(message).IsNotNull();

            using (Assert.Multiple())
            {
                await Assert.That(message?.ReadInt32()).IsEqualTo(players[0].AccountID);
                await Assert.That(message?.ReadString()).IsEqualTo("Welcome");
            }
        }

        finally
        {
            Disconnect(players);
        }
    }

    [Test]
    public async Task A_Removed_Player_Hears_Nothing_More_From_The_Clan()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        List<ConnectedPlayer> players = await ConnectClan(host, memberCount: 2);

        try
        {
            await RemoveFromClan(host, players[0], players[1]);

            await ChatTestProtocol.WriteFrame(players[2].Stream, ChatTestProtocol.BuildClanWhisper("Among Us"));

            await ReadPendingFrames(players[2]);

            Disconnect([players[2]]);

            // The Session Ends Once Its Last Change Of Status Has Been Sent
            await Assert.That(await ChatTestProtocol.WaitUntil(() => Context.ClientChatSessions.ContainsKey(players[2].AccountName) is false, FrameTimeout)).IsTrue();

            List<ushort> commandsToMember = [.. (await ReadPendingFrames(players[0])).Select(frame => frame.Command)];
            List<ushort> commandsToRemovedPlayer = [.. (await ReadPendingFrames(players[1])).Select(frame => frame.Command)];

            using (Assert.Multiple())
            {
                await Assert.That(commandsToMember).Contains(ChatProtocol.Command.CHAT_CMD_CLAN_WHISPER);
                await Assert.That(commandsToMember).Contains(ChatProtocol.Command.CHAT_CMD_UPDATE_STATUS);
                await Assert.That(commandsToRemovedPlayer).DoesNotContain(ChatProtocol.Command.CHAT_CMD_CLAN_WHISPER);
                await Assert.That(commandsToRemovedPlayer).DoesNotContain(ChatProtocol.Command.CHAT_CMD_UPDATE_STATUS);
            }
        }

        finally
        {
            Disconnect(players);
        }
    }

    [Test]
    [Arguments(ClanTier.Officer)]
    [Arguments(ClanTier.Member)]
    [Arguments(ClanTier.None)]
    public async Task A_Change_Of_Rank_Reaches_The_Players_Who_Joined_After_The_Leader_Connected(ClanTier tier)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        List<ConnectedPlayer> players = await ConnectClan(host, memberCount: 2);

        try
        {
            ChatBuffer request = tier switch
            {
                ClanTier.Officer => ChatTestProtocol.BuildClanPromoteNotify(players[1].AccountID),
                ClanTier.Member  => ChatTestProtocol.BuildClanDemoteNotify(players[1].AccountID),
                _                => ChatTestProtocol.BuildClanRemoveNotify(players[1].AccountID)
            };

            if (tier is ClanTier.None)
                await SaveClanMemberships(host, (players[1].AccountID, null, tier));

            await ChatTestProtocol.WriteFrame(players[0].Stream, request);

            // The Player Whose Rank Changes Is Told As Well, Also When They Are Removed
            foreach (ConnectedPlayer player in players)
                await AssertIsToldOfRank(player, players[1], tier, changer: players[0]);
        }

        finally
        {
            Disconnect(players);
        }
    }

    /// <summary>
    ///     The game client takes a player's rank from the last channel in which it saw the player join, so an old rank there would undo the change of which it was told.
    /// </summary>
    [Test]
    [Arguments(ClanTier.Leader, (int) ChatProtocol.ChatClientType.CHAT_CLIENT_IS_CLAN_LEADER)]
    [Arguments(ClanTier.Officer, (int) ChatProtocol.ChatClientType.CHAT_CLIENT_IS_OFFICER)]
    [Arguments(ClanTier.Member, 0)]
    [Arguments(ClanTier.None, 0)]
    public async Task A_Player_Joins_A_Channel_With_The_Rank_Which_They_Were_Given_Last(ClanTier tier, int expectedFlags)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        List<ConnectedPlayer> players = await ConnectClan(host, memberCount: 1);

        try
        {
            ConnectedPlayer leader = players[0];
            ConnectedPlayer player = players[1];

            // The Player Is An Officer First, So That Every Other Rank Is A Change
            await ChatTestProtocol.WriteFrame(leader.Stream, ChatTestProtocol.BuildClanPromoteNotify(player.AccountID));

            if (tier is ClanTier.Member)
                await ChatTestProtocol.WriteFrame(leader.Stream, ChatTestProtocol.BuildClanDemoteNotify(player.AccountID));

            if (tier is ClanTier.None)
                await RemoveFromClan(host, remover: leader, target: player);

            // The Leader Hands The Clan Over By Leaving It
            if (tier is ClanTier.Leader)
            {
                await SaveClanMemberships(host, (leader.AccountID, null, ClanTier.None), (player.AccountID, player.Session.Account.Clan?.ID, ClanTier.Leader));

                await ChatTestProtocol.WriteFrame(leader.Stream, ChatTestProtocol.BuildClanRemoveNotify(leader.AccountID));
            }

            await ReadPendingFrames(leader);

            await JoinChannel($"Ranks {Guid.CreateVersion7()}", players);

            ChatBuffer? joined = await ChatTestProtocol.ReadUntilCommand(leader.Stream, ChatProtocol.Command.CHAT_CMD_JOINED_CHANNEL, FrameTimeout);

            await Assert.That(joined).IsNotNull();

            joined!.ReadInt32(); // Channel ID
            joined.ReadString(); // Member Account Name

            await Assert.That(joined.ReadInt32()).IsEqualTo(player.AccountID);

            joined.ReadInt8();   // Connection Status

            await Assert.That((ChatProtocol.ChatClientType) joined.ReadInt8()).IsEqualTo((ChatProtocol.ChatClientType) expectedFlags);
        }

        finally
        {
            Disconnect(players);
        }
    }

    [Test]
    public async Task A_Departure_Reaches_A_Player_Who_Joined_After_The_One_Who_Leaves()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        List<ConnectedPlayer> players = await ConnectClan(host, memberCount: 2);

        try
        {
            await SaveClanMemberships(host, (players[1].AccountID, null, ClanTier.None));

            await ChatTestProtocol.WriteFrame(players[1].Stream, ChatTestProtocol.BuildClanRemoveNotify(players[1].AccountID));

            foreach (ConnectedPlayer player in players)
                await AssertIsToldOfRank(player, players[1], ClanTier.None, changer: players[1]);
        }

        finally
        {
            Disconnect(players);
        }
    }

    [Test]
    public async Task A_Removal_Which_The_Master_Server_Has_Not_Saved_Changes_Nothing()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        List<ConnectedPlayer> players = await ConnectClan(host, memberCount: 1);

        try
        {
            await ChatTestProtocol.WriteFrame(players[0].Stream, ChatTestProtocol.BuildClanRemoveNotify(players[1].AccountID));

            foreach (ConnectedPlayer player in players)
                await Assert.That((await ReadPendingFrames(player)).Select(frame => frame.Command)).DoesNotContain(ChatProtocol.Command.CHAT_CMD_CLAN_RANK_CHANGE);

            await Assert.That(players[1].Session.Account.Clan).IsNotNull();
        }

        finally
        {
            Disconnect(players);
        }
    }

    [Test]
    [Arguments("Member")]
    [Arguments("Former Member")]
    [Arguments("Outsider")]
    public async Task A_Saved_Removal_Counts_Whichever_Player_Tells_The_Chat_Server_Of_It(string messenger)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        List<ConnectedPlayer> players = await ConnectClan(host, memberCount: 3);

        Dictionary<string, ConnectedPlayer> messengers = new () { ["Member"] = players[1], ["Former Member"] = players[2], ["Outsider"] = await ConnectClanLeader(host) };

        try
        {
            ConnectedPlayer target = players[3];

            await SaveClanMemberships(host, (target.AccountID, null, ClanTier.None));

            // A Remover Can Leave The Clan, Or Be Removed From It, Before The Chat Server Hears Of The Removal Which They Made
            await RemoveFromClan(host, players[0], messengers["Former Member"]);

            foreach (ConnectedPlayer player in new[] { players[0], target })
                await ReadPendingFrames(player);

            await ChatTestProtocol.WriteFrame(messengers[messenger].Stream, ChatTestProtocol.BuildClanRemoveNotify(target.AccountID));

            await ReadPendingFrames(messengers[messenger]);

            await Assert.That(target.Session.Account.Clan).IsNull();

            foreach (ConnectedPlayer player in new[] { players[0], target })
                await AssertIsToldOfRank(player, target, ClanTier.None, changer: messengers[messenger]);
        }

        finally
        {
            Disconnect([.. players, messengers["Outsider"]]);
        }
    }

    [Test]
    public async Task The_Players_Who_Joined_After_The_Leader_Connected_Are_Told_Who_Leads_The_Clan_Once_The_Leader_Leaves()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        List<ConnectedPlayer> players = await ConnectClan(host, memberCount: 2);

        try
        {
            // The Master Server Saves The New Leader Before The Game Client Tells The Chat Server
            await SaveClanMemberships(host, (players[0].AccountID, null, ClanTier.None), (players[1].AccountID, players[1].Session.Account.Clan?.ID, ClanTier.Leader));

            await ChatTestProtocol.WriteFrame(players[0].Stream, ChatTestProtocol.BuildClanRemoveNotify(players[0].AccountID));

            foreach (ConnectedPlayer player in players)
                await AssertIsToldOfRank(player, players[0], ClanTier.None, changer: players[0]);

            foreach (ConnectedPlayer player in players.Skip(1))
                await AssertIsToldOfRank(player, players[1], ClanTier.Leader, changer: players[0]);

            // The Player Who Left Is Not Told Who Leads The Clan Now
            await Assert.That((await ReadPendingFrames(players[0])).Select(frame => frame.Command)).DoesNotContain(ChatProtocol.Command.CHAT_CMD_CLAN_RANK_CHANGE);
        }

        finally
        {
            Disconnect(players);
        }
    }

    [Test]
    [Arguments(0, 1)]
    [Arguments(1, 0)]
    public async Task A_Change_Of_Status_Passes_Between_A_New_Member_And_An_Old_One(int senderIndex, int recipientIndex)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        List<ConnectedPlayer> players = await ConnectClan(host, memberCount: 1);

        try
        {
            Disconnect([players[senderIndex]]);

            ChatBuffer? update = await ChatTestProtocol.ReadUntilCommand(players[recipientIndex].Stream, ChatProtocol.Command.CHAT_CMD_UPDATE_STATUS, FrameTimeout);

            await Assert.That(update).IsNotNull();

            using (Assert.Multiple())
            {
                await Assert.That(update?.ReadInt32()).IsEqualTo(players[senderIndex].AccountID);
                await Assert.That(update?.ReadInt8()).IsEqualTo(Convert.ToByte(ChatProtocol.ChatClientStatus.CHAT_CLIENT_STATUS_DISCONNECTED));
            }
        }

        finally
        {
            Disconnect(players);
        }
    }

    [Test]
    public async Task A_Full_Group_Update_Marks_The_Friends_And_The_Present_Clan_Members_Of_Its_Recipient()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        Dictionary<string, ConnectedPlayer> players = await ConnectPlayerWithPeers(host);

        MatchmakingGroup group = MatchmakingTestBuilder.BuildGroup([players["Player"].Session, players["Friend"].Session, players["Clan Member"].Session, players["Stranger"].Session],
            MatchmakingTestBuilder.Information(gameType: ChatProtocol.TMMGameType.TMM_GAME_TYPE_CAMPAIGN_NORMAL));

        try
        {
            await AssertMarks(group, players, recipient: "Player", "Friend");
            await AssertMarks(group, players, recipient: "Friend", "Player");
            await AssertMarks(group, players, recipient: "Stranger");

            await JoinClan(players["Clan Member"], players["Player"]);

            await Assert.That(await ChatTestProtocol.ReadUntilCommand(players["Player"].Stream, ChatProtocol.Command.CHAT_CMD_NEW_CLAN_MEMBER, FrameTimeout)).IsNotNull();

            // A Player Who Is In A Clan Is Among Its Members
            await AssertMarks(group, players, recipient: "Player", "Player", "Friend", "Clan Member");
            await AssertMarks(group, players, recipient: "Clan Member", "Player", "Clan Member");
            await AssertMarks(group, players, recipient: "Stranger");

            await RemoveFromClan(host, players["Clan Member"], players["Player"]);

            await AssertMarks(group, players, recipient: "Player", "Friend");
            await AssertMarks(group, players, recipient: "Clan Member", "Clan Member");
        }

        finally
        {
            LeaveGroup(players["Player"], players["Group Member"]);
            Disconnect(players.Values);
        }
    }

    [Test]
    public async Task Everybody_Who_Sees_A_Player_Is_Told_Once_Of_The_Tag_Which_They_Get_By_Joining_A_Clan()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        Dictionary<string, ConnectedPlayer> players = await ConnectPlayerWithPeers(host);

        try
        {
            await JoinClan(players["Clan Member"], players["Player"]);

            await Assert.That(await ReadWhoIsToldOfName(players, actor: players["Player"], $"[{players["Clan Member"].Session.Account.Clan?.Tag}]{players["Player"].AccountName}"))
                .IsEquivalentTo(["Clan Member", "Friend", "Friend In The Channel", "Channel Mate", "Group Member"]);
        }

        finally
        {
            LeaveGroup(players["Player"], players["Group Member"]);

            Disconnect(players.Values);
        }
    }

    [Test]
    [Arguments("Clan Member")]
    [Arguments("Player")]
    public async Task Everybody_Who_Sees_A_Player_Is_Told_Once_That_Their_Tag_Is_Gone_When_They_Are_Out_Of_The_Clan(string remover)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        Dictionary<string, ConnectedPlayer> players = await ConnectPlayerWithPeers(host);

        try
        {
            await JoinClan(players["Clan Member"], players["Player"]);

            await ReadPendingFrames(players["Player"]);

            foreach (ConnectedPlayer player in players.Values)
                await ReadPendingFrames(player);

            await SaveClanMemberships(host, (players["Player"].AccountID, null, ClanTier.None));

            await ChatTestProtocol.WriteFrame(players[remover].Stream, ChatTestProtocol.BuildClanRemoveNotify(players["Player"].AccountID));

            await Assert.That(await ReadWhoIsToldOfName(players, actor: players[remover], players["Player"].AccountName))
                .IsEquivalentTo(["Clan Member", "Friend", "Friend In The Channel", "Channel Mate", "Group Member"]);
        }

        finally
        {
            LeaveGroup(players["Player"], players["Group Member"]);

            Disconnect(players.Values);
        }
    }

    [Test]
    public async Task The_Founders_Of_A_Clan_And_Their_Peers_Are_Told_Once_Of_Every_Other_Founders_Tag()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        List<ConnectedPlayer> founders = await ConnectPlayers(host, count: 5);
        ConnectedPlayer channelMate = (await ConnectPlayers(host, count: 1)).Single();

        try
        {
            await JoinChannel("Founders' Meeting", [founders[0], founders[4], channelMate]);

            await RequestClan(founders[0], NewClanTag(), [.. founders.Skip(1).Select(founder => founder.AccountName)]);
            await WaitForInvites(founders.Skip(1));
            await AcceptInvites(founders.Skip(1));

            List<List<int>> renamedPlayers = [];

            foreach (ConnectedPlayer founder in founders)
                renamedPlayers.Add(await ReadRenamedPlayers(founder));

            // Whoever Accepts Last Founds The Clan, So Only Now Has Everything Been Sent, And What Came After A Founder Was Read Is Still Missing
            for (int index = 0; index < founders.Count; index++)
                renamedPlayers[index].AddRange(await ReadRenamedPlayers(founders[index]));

            for (int index = 0; index < founders.Count; index++)
                await Assert.That(renamedPlayers[index]).IsEquivalentTo(founders.Where(other => other != founders[index]).Select(other => other.AccountID));

            await Assert.That(await ReadRenamedPlayers(channelMate)).IsEquivalentTo([founders[0].AccountID, founders[4].AccountID]);
        }

        finally
        {
            Disconnect([.. founders, channelMate]);
        }
    }

    /// <summary>
    ///     Reads the notification in the shape in which the game client reads the one about its own player ("CChatManager::HandleNewClanMember").
    /// </summary>
    private static async Task AssertTellsPlayerTheirClan(ChatBuffer? notification, ConnectedPlayer player, Clan? clan)
    {
        await Assert.That(notification).IsNotNull();
        await Assert.That(clan).IsNotNull();

        using (Assert.Multiple())
        {
            await Assert.That(notification?.ReadInt32()).IsEqualTo(player.AccountID);
            await Assert.That(notification?.ReadInt32()).IsEqualTo(clan?.ID);
            await Assert.That(notification?.ReadString()).IsEqualTo(clan?.Name);
            await Assert.That(notification?.ReadString()).IsEqualTo(clan?.Tag);
            await Assert.That(notification?.Size - notification?.Offset).IsEqualTo(0);
        }
    }

    /// <summary>
    ///     Reads the account IDs of the players whom a frame makes known to the game client, because they are in a channel which its player joins, or join one which its player is in.
    /// </summary>
    private static List<int> ReadPlayersInChannel((ushort Command, ChatBuffer Frame) frame)
    {
        List<int> accountIDs = [];

        if (frame.Command is ChatProtocol.Command.CHAT_CMD_JOINED_CHANNEL)
        {
            frame.Frame.ReadInt32();  // Channel ID
            frame.Frame.ReadString(); // Member Account Name

            accountIDs.Add(frame.Frame.ReadInt32());
        }

        if (frame.Command is ChatProtocol.Command.CHAT_CMD_CHANGED_CHANNEL)
            accountIDs.AddRange(ChatTestProtocol.ParseChannelStateMembers(frame.Frame));

        return accountIDs;
    }

    /// <summary>
    ///     Connects a new player who leads a clan, which has to exist before they connect, because the handshake loads it.
    /// </summary>
    private static async Task<ConnectedPlayer> ConnectClanLeader(ChatServerHost host)
    {
        (_, int accountID, string accountName, string cookie) = await ChatTestData.SeedPlayer(host);

        await ChatTestData.SeedClanMember(host.Services, accountID);

        return new ConnectedPlayer(accountID, accountName, await host.ConnectAndAuthenticateClientAsync(accountID, accountName, cookie, "127.0.0.1"));
    }

    /// <summary>
    ///     Connects the leader of a clan and the given number of players, who then join the clan one after the other, so that everyone was connected before the players behind them joined.
    /// </summary>
    private static async Task<List<ConnectedPlayer>> ConnectClan(ChatServerHost host, int memberCount)
    {
        ConnectedPlayer leader = await ConnectClanLeader(host);

        List<ConnectedPlayer> members = await ConnectPlayers(host, memberCount);

        foreach (ConnectedPlayer member in members)
        {
            await JoinClan(leader, member);

            await Assert.That(await ChatTestProtocol.ReadUntilCommand(member.Stream, ChatProtocol.Command.CHAT_CMD_NEW_CLAN_MEMBER, FrameTimeout)).IsNotNull();
        }

        List<ConnectedPlayer> players = [leader, .. members];

        // What Came With Connecting And Joining, Such As A Player's Own Status, Is Not What The Tests Await
        foreach (ConnectedPlayer player in players)
            await ReadPendingFrames(player);

        return players;
    }

    /// <summary>
    ///     Saves that the target is out of the clan, tells the chat server that the remover has removed them, and waits until it has carried that out.
    /// </summary>
    private static async Task RemoveFromClan(ChatServerHost host, ConnectedPlayer remover, ConnectedPlayer target)
    {
        await SaveClanMemberships(host, (target.AccountID, null, ClanTier.None));

        await ChatTestProtocol.WriteFrame(remover.Stream, ChatTestProtocol.BuildClanRemoveNotify(target.AccountID));

        await ReadPendingFrames(remover);

        await Assert.That(target.Session.Account.Clan).IsNull();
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

    private static async Task AssertIsToldOfRank(ConnectedPlayer player, ConnectedPlayer target, ClanTier tier, ConnectedPlayer changer)
    {
        ChatBuffer? notification = await ChatTestProtocol.ReadUntilCommand(player.Stream, ChatProtocol.Command.CHAT_CMD_CLAN_RANK_CHANGE, FrameTimeout);

        await Assert.That(notification).IsNotNull();

        using (Assert.Multiple())
        {
            await Assert.That(notification?.ReadInt32()).IsEqualTo(target.AccountID);
            await Assert.That(notification?.ReadInt8()).IsEqualTo(Convert.ToByte(tier));
            await Assert.That(notification?.ReadInt32()).IsEqualTo(changer.AccountID);
        }
    }

    /// <summary>
    ///     Connects a player who is in no clan, one player for each way in which others see that player, the leader of a clan which the player can join, and a stranger.
    /// </summary>
    private static async Task<Dictionary<string, ConnectedPlayer>> ConnectPlayerWithPeers(ChatServerHost host)
    {
        Dictionary<string, (int AccountID, string AccountName, string Cookie)> accounts = [];

        foreach (string name in new[] { "Player", "Friend", "Friend In The Channel", "Channel Mate", "Group Member", "Stranger" })
        {
            (_, int accountID, string accountName, string cookie) = await ChatTestData.SeedPlayer(host);

            accounts[name] = (accountID, accountName, cookie);
        }

        // The Handshake Loads The Friends
        foreach (string friend in new[] { "Friend", "Friend In The Channel" })
            await ChatTestData.SeedFriendship(host.Services, (accounts["Player"].AccountID, accounts["Player"].AccountName), (accounts[friend].AccountID, accounts[friend].AccountName));

        Dictionary<string, ConnectedPlayer> players = new () { ["Clan Member"] = await ConnectClanLeader(host) };

        foreach ((string name, (int accountID, string accountName, string cookie)) in accounts)
            players[name] = new ConnectedPlayer(accountID, accountName, await host.ConnectAndAuthenticateClientAsync(accountID, accountName, cookie, "127.0.0.1"));

        await JoinChannel("Peers' Channel", [players["Player"], players["Friend In The Channel"], players["Channel Mate"]]);

        MatchmakingService.Groups[players["Player"].AccountID] = MatchmakingTestBuilder.BuildGroup([players["Player"].Session, players["Group Member"].Session],
            MatchmakingTestBuilder.Information(gameType: ChatProtocol.TMMGameType.TMM_GAME_TYPE_CAMPAIGN_NORMAL));

        return players;
    }

    private static async Task JoinChannel(string channelName, List<ConnectedPlayer> players)
    {
        foreach (ConnectedPlayer player in players)
        {
            await ChatTestProtocol.WriteFrame(player.Stream, ChatTestProtocol.BuildJoinChannel(channelName));

            await Assert.That(await ChatTestProtocol.ReadUntilCommand(player.Stream, ChatProtocol.Command.CHAT_CMD_CHANGED_CHANNEL, FrameTimeout)).IsNotNull();
        }
    }

    /// <summary>
    ///     Takes the players out of their matchmaking group, because every chat server host shares the matchmaking group registry.
    /// </summary>
    private static void LeaveGroup(params ConnectedPlayer[] players)
    {
        foreach (ConnectedPlayer player in players)
            MatchmakingService.GetMatchmakingGroup(player.AccountID)?.RemoveMember(player.AccountID);
    }

    /// <summary>
    ///     Reads which players are told of the name of the one who is called "Player", with one entry for each time, once the actor's last request has been carried out.
    /// </summary>
    private static async Task<List<string>> ReadWhoIsToldOfName(Dictionary<string, ConnectedPlayer> players, ConnectedPlayer actor, string expectedName)
    {
        List<string> toldPlayers = [];

        // The Answer To The Actor's Ping Shows That The Request Has Been Carried Out, So The Actor's Frames Are Read First
        foreach ((string name, ConnectedPlayer player) in players.OrderByDescending(entry => entry.Value == actor))
        {
            foreach ((ushort _, ChatBuffer nameChange) in (await ReadPendingFrames(player)).Where(frame => frame.Command is ChatProtocol.Command.CHAT_CMD_NAME_CHANGE))
            {
                using (Assert.Multiple())
                {
                    await Assert.That(nameChange.ReadInt32()).IsEqualTo(players["Player"].AccountID);
                    await Assert.That(nameChange.ReadString()).IsEqualTo(expectedName);
                    await Assert.That(nameChange.Size - nameChange.Offset).IsEqualTo(0);
                }

                toldPlayers.Add(name);
            }
        }

        return toldPlayers;
    }

    /// <summary>
    ///     Reads the account IDs of the players of whose changed names the player is told, with one entry for each time.
    /// </summary>
    private static async Task<List<int>> ReadRenamedPlayers(ConnectedPlayer player)
        => [.. (await ReadPendingFrames(player)).Where(frame => frame.Command is ChatProtocol.Command.CHAT_CMD_NAME_CHANGE).Select(frame => frame.Frame.ReadInt32())];

    /// <summary>
    ///     Sends the group to its members, and checks that the recipient is told of exactly the expected ones that they are their friends or clan members.
    /// </summary>
    private static async Task AssertMarks(MatchmakingGroup group, Dictionary<string, ConnectedPlayer> players, string recipient, params string[] expectedPlayers)
    {
        await ReadPendingFrames(players[recipient]);

        group.MulticastUpdate(players[recipient].AccountID, ChatProtocol.TMMUpdateType.TMM_FULL_GROUP_UPDATE);

        ChatBuffer update = await ChatTestProtocol.ReadUntilCommand(players[recipient].Stream, ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_UPDATE, FrameTimeout)
            ?? throw new InvalidOperationException(@$"Account ""{players[recipient].AccountName}"" Got No Group Update Within The Timeout");

        IEnumerable<string> markedNames = ChatTestProtocol.ParseGroupUpdateFriends(update).Where(member => member.Value).Select(member => member.Key);

        await Assert.That(markedNames).IsEquivalentTo(expectedPlayers.Select(player => players[player].Session.Account.NameWithClanTag));
    }

    /// <summary>
    ///     Invites the invitee to the inviter's clan, and accepts the invite.
    /// </summary>
    private static async Task JoinClan(ConnectedPlayer inviter, ConnectedPlayer invitee)
    {
        await ChatTestProtocol.WriteFrame(inviter.Stream, ChatTestProtocol.BuildClanInvite(invitee.AccountName));

        await WaitForInvites([invitee]);
        await AcceptInvites([invitee]);
    }

    private static async Task<List<ConnectedPlayer>> ConnectPlayers(ChatServerHost host, int count)
    {
        List<ConnectedPlayer> players = [];

        for (int index = 0; index < count; index++)
        {
            (_, int accountID, string accountName, string cookie) = await ChatTestData.SeedPlayer(host);

            players.Add(new ConnectedPlayer(accountID, accountName, await host.ConnectAndAuthenticateClientAsync(accountID, accountName, cookie, "127.0.0.1")));
        }

        return players;
    }

    private static void Disconnect(IEnumerable<ConnectedPlayer> players)
    {
        foreach (ConnectedPlayer player in players)
            player.Client.Dispose();
    }

    private static int _clanTagCount;

    /// <summary>
    ///     A tag which no other clan of the shared database has, because its characters are outside the ones which seeded clans use.
    /// </summary>
    private static string NewClanTag() => Interlocked.Increment(ref _clanTagCount).ToString("D4");

    private static async Task RequestClan(ConnectedPlayer founder, string clanTag, string[] memberNames)
        => await ChatTestProtocol.WriteFrame(founder.Stream, ChatTestProtocol.BuildClanCreate($"Clan {clanTag}", clanTag, memberNames));

    /// <summary>
    ///     Waits until every player has been invited, because the chat server ignores a player who accepts before the clan has been requested.
    /// </summary>
    private static async Task WaitForInvites(IEnumerable<ConnectedPlayer> players)
    {
        foreach (ConnectedPlayer player in players)
            await Assert.That(await ChatTestProtocol.ReadUntilCommand(player.Stream, ChatProtocol.Command.CHAT_CMD_CLAN_ADD_MEMBER, FrameTimeout)).IsNotNull();
    }

    private static async Task AcceptInvites(IEnumerable<ConnectedPlayer> players)
    {
        foreach (ConnectedPlayer player in players)
            await ChatTestProtocol.WriteFrame(player.Stream, ChatTestProtocol.BuildClanInviteAccepted());
    }

    private static async Task<List<Account>> ReadClanMembers(ChatServerHost host, string clanTag)
    {
        await using AsyncServiceScope scope = host.Services.CreateAsyncScope();

        MerrickContext databaseContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

        return await databaseContext.Accounts.AsNoTracking().Where(account => account.Clan != null && account.Clan.Tag == clanTag).ToListAsync();
    }

    /// <summary>
    ///     Saves the clans and the ranks of the accounts together, as the master server does before the game client tells the chat server.
    /// </summary>
    private static async Task SaveClanMemberships(ChatServerHost host, params (int AccountID, int? ClanID, ClanTier Tier)[] memberships)
    {
        await using AsyncServiceScope scope = host.Services.CreateAsyncScope();

        MerrickContext databaseContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

        foreach ((int accountID, int? clanID, ClanTier tier) in memberships)
        {
            Account account = await databaseContext.Accounts.Include(account => account.Clan).SingleAsync(account => account.ID == accountID);

            account.Clan = await databaseContext.Clans.SingleOrDefaultAsync(clan => clan.ID == clanID);
            account.ClanTier = tier;
        }

        await databaseContext.SaveChangesAsync();
    }

    private static async Task<Account> ReadAccount(ChatServerHost host, int accountID)
    {
        await using AsyncServiceScope scope = host.Services.CreateAsyncScope();

        MerrickContext databaseContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

        return await databaseContext.Accounts.AsNoTracking().Include(account => account.Clan).SingleAsync(account => account.ID == accountID);
    }
}
