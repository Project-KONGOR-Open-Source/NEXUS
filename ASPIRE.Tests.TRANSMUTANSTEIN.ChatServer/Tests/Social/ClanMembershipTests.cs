namespace ASPIRE.Tests.TRANSMUTANSTEIN.ChatServer.Tests.Social;

/// <summary>
///     Tests for creating a clan and for joining one, neither of which may take an account out of the clan which it is already in, because that clan could lose its leader.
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
        {
            frame.Frame.ReadString(); // Channel Name
            frame.Frame.ReadInt32();  // Channel ID
            frame.Frame.ReadInt8();   // Channel Flags
            frame.Frame.ReadString(); // Channel Topic

            int administratorCount = frame.Frame.ReadInt32();

            for (int index = 0; index < administratorCount; index++)
            {
                frame.Frame.ReadInt32(); // Administrator Account ID
                frame.Frame.ReadInt8();  // Channel Administrator Level
            }

            int memberCount = frame.Frame.ReadInt32();

            for (int index = 0; index < memberCount; index++)
            {
                frame.Frame.ReadString(); // Member Account Name

                accountIDs.Add(frame.Frame.ReadInt32());

                frame.Frame.ReadInt8();   // Connection Status
                frame.Frame.ReadInt8();   // Channel Administrator Level
                frame.Frame.ReadString(); // Chat Symbol
                frame.Frame.ReadString(); // Name Colour
                frame.Frame.ReadString(); // Account Icon
                frame.Frame.ReadInt32();  // Ascension Level
            }
        }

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

    private static async Task<Account> ReadAccount(ChatServerHost host, int accountID)
    {
        await using AsyncServiceScope scope = host.Services.CreateAsyncScope();

        MerrickContext databaseContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

        return await databaseContext.Accounts.AsNoTracking().Include(account => account.Clan).SingleAsync(account => account.ID == accountID);
    }
}
