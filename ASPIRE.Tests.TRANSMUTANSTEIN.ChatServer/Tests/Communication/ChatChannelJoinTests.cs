namespace ASPIRE.Tests.TRANSMUTANSTEIN.ChatServer.Tests.Communication;

/// <summary>
///     Covers the join validation on <see cref="ChatChannel.Join"/>: a channel flagged <see cref="ChatProtocol.ChatChannelType.CHAT_CHANNEL_FLAG_UNJOINABLE"/> and a full channel both reject a manual join and notify the requesting client, while the internal member additions used to populate matchmaking group and match channels are still accepted.
///     It also covers join requests by name, which <see cref="ChatChannel.TryGetOrCreateForJoinRequest"/> resolves so that reserved channels are only joined by the clients entitled to them and the general channel names are routed through the load balancing.
///     The notifying paths run the session over an in-memory connection so the test reads the actual notice frame back off the wire, confirming it is genuinely sent rather than discarded.
/// </summary>
public sealed class ChatChannelJoinTests
{
    [Test]
    public async Task Manual_Join_Of_An_Unjoinable_Channel_Is_Rejected_And_Notifies_The_Client()
    {
        ChatChannel channel = ChatChannel.GetOrCreateGroupChannel(900_001);

        await using RunningClientSession client = RunningClientSession.Start(CreateAccount("UnjoinableJoiner"));

        channel.Join(client.Session);

        (ushort command, string message) = await client.ReadNotice();

        using (Assert.Multiple())
        {
            await Assert.That(channel.Members.ContainsKey(client.Session.Account.Name)).IsFalse();
            await Assert.That(client.Session.CurrentChannels.Count).IsEqualTo(0);
            await Assert.That(command).IsEqualTo((ushort) ChatProtocol.Command.CHAT_CMD_MESSAGE_ALL);
            await Assert.That(message).IsEqualTo("This Channel Cannot Be Joined");
        }
    }

    [Test]
    public async Task An_Unjoinable_Channel_Still_Accepts_Internal_Member_Additions()
    {
        ChatChannel channel = ChatChannel.GetOrCreateGroupChannel(900_002);

        ClientChatSession session = CreateSession("InternalJoiner");

        ChatChannelMember member = new (session, channel);

        bool added = channel.Members.TryAdd(session.Account.Name, member);

        await Assert.That(added).IsTrue();
        await Assert.That(channel.Members.ContainsKey(session.Account.Name)).IsTrue();
    }

    [Test]
    public async Task Manual_Join_Of_A_Full_Channel_Is_Rejected_And_Notifies_The_Client()
    {
        ChatChannel channel = ChatChannel.GetOrCreate(CreateSession("FullChannelCreator"), "Full Channel Test");

        // Fill The Channel To Its Member Cap Via The Internal Path, Which Bypasses Join
        for (int memberIndex = 0; memberIndex < ChatProtocol.MAX_USERS_PER_CHANNEL; memberIndex++)
        {
            ClientChatSession existingSession = CreateSession($"FullChannelMember{memberIndex}");

            channel.Members.TryAdd(existingSession.Account.Name, new ChatChannelMember(existingSession, channel));
        }

        await using RunningClientSession client = RunningClientSession.Start(CreateAccount("LateJoiner"));

        channel.Join(client.Session);

        (ushort command, string message) = await client.ReadNotice();

        using (Assert.Multiple())
        {
            await Assert.That(channel.Members.ContainsKey(client.Session.Account.Name)).IsFalse();
            await Assert.That(command).IsEqualTo((ushort) ChatProtocol.Command.CHAT_CMD_MESSAGE_ALL);
            await Assert.That(message).IsEqualTo("This Channel Is Full");
        }
    }

    [Test]
    public async Task A_Channels_State_Lists_As_Many_Members_As_It_Counts_While_Another_Member_Comes_And_Goes()
    {
        await using RunningClientSession client = RunningClientSession.Start(CreateAccount("CountedJoiner"));
        await using RunningClientSession restlessClient = RunningClientSession.Start(CreateAccount("RestlessMember"));

        ChatChannel channel = ChatChannel.GetOrCreate(client.Session, "Restless Channel Test");

        ChatChannelMember restlessMember = new (restlessClient.Session, channel);

        using CancellationTokenSource enough = new ();

        Task comingAndGoing = Task.Run(() =>
        {
            while (enough.IsCancellationRequested is false)
            {
                channel.Members.TryAdd(restlessClient.Session.Account.Name, restlessMember);
                channel.Members.TryRemove(restlessClient.Session.Account.Name, out _);
            }
        });

        try
        {
            for (int join = 0; join < 1000; join++)
            {
                channel.Join(client.Session);

                ChatBuffer state = await client.ReadUntilCommand(ChatProtocol.Command.CHAT_CMD_CHANGED_CHANNEL);

                // The Game Client Takes Anything Behind The Last Member For The Next Command, And Disconnects If There Is No Such Command
                await Assert.That(ChatTestProtocol.ParseChannelStateMembers(state)).Contains(client.Session.Account.ID);
                await Assert.That(state.Size - state.Offset).IsEqualTo(0);

                channel.Leave(client.Session);
            }
        }

        finally
        {
            await enough.CancelAsync();
            await comingAndGoing;
        }
    }

    /// <summary>
    ///     The game client keeps the byte behind a member's status as the flags of the account, which decide who can invite players to a clan, and whose name has the colour of the staff.
    ///     It reads the rights in the channel from the list of administrators alone ("CChatManager::HandleChannelChange" and "CChatManager::HandleChannelJoin").
    /// </summary>
    [Test]
    [Arguments(ClanTier.Leader, AccountType.Normal, false, (int) ChatProtocol.ChatClientType.CHAT_CLIENT_IS_CLAN_LEADER, null)]
    [Arguments(ClanTier.Leader, AccountType.Normal, true, (int) ChatProtocol.ChatClientType.CHAT_CLIENT_IS_CLAN_LEADER, ChatProtocol.AdminLevel.CHAT_CLIENT_ADMIN_LEADER)]
    [Arguments(ClanTier.Officer, AccountType.Normal, false, (int) ChatProtocol.ChatClientType.CHAT_CLIENT_IS_OFFICER, null)]
    [Arguments(ClanTier.Officer, AccountType.Normal, true, (int) ChatProtocol.ChatClientType.CHAT_CLIENT_IS_OFFICER, ChatProtocol.AdminLevel.CHAT_CLIENT_ADMIN_OFFICER)]
    [Arguments(ClanTier.Leader, AccountType.Staff, true, (int) (ChatProtocol.ChatClientType.CHAT_CLIENT_IS_CLAN_LEADER | ChatProtocol.ChatClientType.CHAT_CLIENT_IS_STAFF), ChatProtocol.AdminLevel.CHAT_CLIENT_ADMIN_STAFF)]
    [Arguments(ClanTier.None, AccountType.Staff, false, (int) ChatProtocol.ChatClientType.CHAT_CLIENT_IS_STAFF, ChatProtocol.AdminLevel.CHAT_CLIENT_ADMIN_STAFF)]
    [Arguments(ClanTier.None, AccountType.Normal, false, 0, null)]
    public async Task A_Member_Is_Announced_With_The_Flags_Of_Their_Account_And_Not_With_Their_Level_In_The_Channel(ClanTier clanTier, AccountType accountType, bool isClanChannel, int expectedFlags, ChatProtocol.AdminLevel? expectedLevel)
    {
        Clan clan = new () { Name = $"Flags {Guid.CreateVersion7()}", Tag = "FLAG" };

        Account account = CreateAccount("FlaggedMember");

        account.Type = accountType;
        account.Clan = clanTier is ClanTier.None ? null : clan;
        account.ClanTier = clanTier;

        await using RunningClientSession witness = RunningClientSession.Start(CreateAccount("FlagsWitness"));
        await using RunningClientSession member = RunningClientSession.Start(account);

        ChatChannel channel = ChatChannel.GetOrCreate(witness.Session, isClanChannel ? clan.GetChatChannelName() : clan.Name);

        channel.Join(witness.Session);
        channel.Join(member.Session);

        ChatBuffer joined = await witness.ReadUntilCommand(ChatProtocol.Command.CHAT_CMD_JOINED_CHANNEL);

        joined.ReadInt32();  // Channel ID
        joined.ReadString(); // Member Account Name
        joined.ReadInt32();  // Member Account ID
        joined.ReadInt8();   // Connection Status

        (List<(int AccountID, ChatProtocol.AdminLevel Level)> administrators, List<(int AccountID, ChatProtocol.ChatClientType Flags)> members)
            = ChatTestProtocol.ParseChannelState(await member.ReadUntilCommand(ChatProtocol.Command.CHAT_CMD_CHANGED_CHANNEL));

        using (Assert.Multiple())
        {
            await Assert.That((ChatProtocol.ChatClientType) joined.ReadInt8()).IsEqualTo((ChatProtocol.ChatClientType) expectedFlags);
            await Assert.That(members.Single(entry => entry.AccountID == account.ID).Flags).IsEqualTo((ChatProtocol.ChatClientType) expectedFlags);
            await Assert.That(administrators.Where(entry => entry.AccountID == account.ID).Select(entry => (ChatProtocol.AdminLevel?) entry.Level).SingleOrDefault()).IsEqualTo(expectedLevel);
        }
    }

    [Test]
    public async Task A_Clan_Channel_Is_Never_Full()
    {
        ClientChatSession creatorSession = CreateSession("UncappedClanCreator");

        creatorSession.Account.Clan = new Clan { Name = "Uncapped Clan", Tag = "UNCP" };

        ChatChannel channel = ChatChannel.GetOrCreate(creatorSession, creatorSession.Account.Clan.GetChatChannelName());

        // Fill The Channel Beyond The Member Cap Via The Internal Path, Which Bypasses Join
        for (int memberIndex = 0; memberIndex <= ChatProtocol.MAX_USERS_PER_CHANNEL; memberIndex++)
        {
            ClientChatSession existingSession = CreateSession($"UncappedClanMember{memberIndex}");

            channel.Members.TryAdd(existingSession.Account.Name, new ChatChannelMember(existingSession, channel));
        }

        using (Assert.Multiple())
        {
            await Assert.That(channel.IsClanChannel).IsTrue();
            await Assert.That(channel.IsFull).IsFalse();
        }
    }

    [Test]
    [Arguments("TERMINAL")]
    [Arguments("VIP")]
    public async Task Joining_A_Role_Channel_Without_The_Role_Is_Rejected_And_Notifies_The_Client(string channelName)
    {
        await using RunningClientSession client = RunningClientSession.Start(CreateAccount("RoleOutsider"));

        new JoinChannel().Process(client.Session, ChatTestProtocol.BuildJoinChannel(channelName));

        (ushort command, string message) = await client.ReadNotice();

        using (Assert.Multiple())
        {
            await Assert.That(command).IsEqualTo((ushort) ChatProtocol.Command.CHAT_CMD_MESSAGE_ALL);
            await Assert.That(message).IsEqualTo("This Channel Cannot Be Joined");
            await Assert.That(client.Session.CurrentChannels).IsEmpty();
        }
    }

    [Test]
    public async Task A_Join_Request_For_A_Role_Channel_With_The_Role_Resolves_To_The_Channel_Under_Its_Canonical_Name()
    {
        ClientChatSession session = CreateSession("RoleInsider");

        session.Account.Type = AccountType.VIP;

        bool resolved = ChatChannel.TryGetOrCreateForJoinRequest(session, "vip", out ChatChannel? channel);

        using (Assert.Multiple())
        {
            await Assert.That(resolved).IsTrue();
            await Assert.That(channel?.Name).IsEqualTo("VIP");
            await Assert.That(Context.ChatChannels.ContainsKey("vip")).IsFalse();
        }
    }

    [Test]
    public async Task A_Join_Request_For_The_Hosts_Channel_Resolves_For_An_Account_Whose_User_Owns_A_Host_Account()
    {
        ClientChatSession session = CreateSession("HostingPlayer");

        session.Account.User.Accounts = [session.Account, new Account { Name = "HostingPlayerHost", User = session.Account.User, IsMain = false, Type = AccountType.ServerHost }];

        bool resolved = ChatChannel.TryGetOrCreateForJoinRequest(session, "HOSTS", out ChatChannel? channel);

        using (Assert.Multiple())
        {
            await Assert.That(resolved).IsTrue();
            await Assert.That(channel?.Name).IsEqualTo("HOSTS");
        }
    }

    [Test]
    public async Task Joining_The_Channel_Of_Another_Clan_Is_Rejected_Without_Creating_It()
    {
        await using RunningClientSession client = RunningClientSession.Start(CreateAccount("ClanOutsider"));

        new JoinChannel().Process(client.Session, ChatTestProtocol.BuildJoinChannel("Clan Someone Else"));

        (ushort command, string message) = await client.ReadNotice();

        using (Assert.Multiple())
        {
            await Assert.That(command).IsEqualTo((ushort) ChatProtocol.Command.CHAT_CMD_MESSAGE_ALL);
            await Assert.That(message).IsEqualTo("Only Clan Members Can Join This Channel");
            await Assert.That(Context.ChatChannels.ContainsKey("Clan Someone Else")).IsFalse();
        }
    }

    [Test]
    [Arguments("Match 424242")]
    [Arguments("TMM Group 424242")]
    public async Task Joining_A_Match_Or_Matchmaking_Group_Channel_By_Name_Is_Rejected_Without_Creating_It(string channelName)
    {
        await using RunningClientSession client = RunningClientSession.Start(CreateAccount("SystemChannelOutsider"));

        new JoinChannel().Process(client.Session, ChatTestProtocol.BuildJoinChannel(channelName));

        (ushort command, string message) = await client.ReadNotice();

        using (Assert.Multiple())
        {
            await Assert.That(command).IsEqualTo((ushort) ChatProtocol.Command.CHAT_CMD_MESSAGE_ALL);
            await Assert.That(message).IsEqualTo("This Channel Cannot Be Joined");
            await Assert.That(Context.ChatChannels.ContainsKey(channelName)).IsFalse();
        }
    }

    [Test]
    public async Task A_Join_Request_For_A_Numbered_General_Channel_Resolves_Through_The_Load_Balancing()
    {
        string channelName = $"{ChatProtocol.CHAT_CHANNEL_BASE_NAME} 7";

        bool resolved = ChatChannel.TryGetOrCreateForJoinRequest(CreateSession("GeneralJoiner"), channelName, out ChatChannel? channel);

        using (Assert.Multiple())
        {
            await Assert.That(resolved).IsTrue();
            await Assert.That(channel?.IsGeneralChannel).IsTrue();
            await Assert.That(Context.ChatChannels.ContainsKey(channelName)).IsFalse();
        }
    }

    /// <summary>
    ///     Constructs a stand-in <see cref="ClientChatSession"/> that bypasses the production constructor, populating only the account and channel-tracking state that <see cref="ChatChannel.Join"/> reads on the paths that do not send to the client.
    /// </summary>
    private static ClientChatSession CreateSession(string accountName)
    {
        ClientChatSession session = (ClientChatSession)RuntimeHelpers.GetUninitializedObject(typeof(ClientChatSession));

        session.Account = CreateAccount(accountName);
        session.CurrentChannels = [];

        return session;
    }

    private static Account CreateAccount(string accountName)
    {
        Role role = new () { Name = "Player" };

        User user = new ()
        {
            EmailAddress    = $"{accountName}@test.local",
            Role            = role,
            SRPPasswordSalt = string.Empty,
            SRPPasswordHash = string.Empty
        };

        return new Account
        {
            ID     = Math.Abs(Guid.NewGuid().GetHashCode()),
            Name   = accountName,
            User   = user,
            IsMain = true,
            Type   = AccountType.Normal
        };
    }
}
