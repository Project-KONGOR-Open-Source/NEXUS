namespace ASPIRE.Tests.TRANSMUTANSTEIN.ChatServer.Tests.Communication;

/// <summary>
///     Covers channel moderation through the moderation command processors (<see cref="SetChannelPassword"/>, <see cref="SilenceChannelMember"/>, and <see cref="KickFromChannel"/>) and the channel operations behind them.
/// </summary>
public sealed class ChatChannelModerationTests
{
    [Test]
    public async Task Setting_The_Password_Of_A_Channel_The_Client_Is_Not_In_Is_Ignored()
    {
        (ChatChannel channel, ClientChatSession _) = CreateChannelWithMember("Non-Member Password Channel", "PasswordMember");

        ClientChatSession nonMemberSession = CreateSession("PasswordNonMember");

        ChatBuffer request = new ();

        request.WriteCommand(ChatProtocol.Command.CHAT_CMD_CHANNEL_SET_PASSWORD);
        request.WriteInt32(channel.ID);
        request.WriteString("Password");

        new SetChannelPassword().Process(nonMemberSession, request);

        await Assert.That(channel.Password).IsNull();
    }

    [Test]
    public async Task Silencing_A_Member_Of_A_Channel_The_Client_Is_Not_In_Is_Ignored()
    {
        (ChatChannel channel, ClientChatSession memberSession) = CreateChannelWithMember("Non-Member Silence Channel", "SilenceMember");

        ClientChatSession nonMemberSession = CreateSession("SilenceNonMember");

        ChatBuffer request = new ();

        request.WriteCommand(ChatProtocol.Command.CHAT_CMD_CHANNEL_SILENCE_USER);
        request.WriteInt32(channel.ID);
        request.WriteString(memberSession.Account.Name);
        request.WriteInt32(60_000);

        new SilenceChannelMember().Process(nonMemberSession, request);

        await Assert.That(channel.IsSilenced(memberSession)).IsFalse();
    }

    [Test]
    public async Task Kicking_A_Member_From_A_Channel_The_Client_Is_Not_In_Is_Ignored()
    {
        (ChatChannel channel, ClientChatSession memberSession) = CreateChannelWithMember("Non-Member Kick Channel", "KickMember");

        ClientChatSession nonMemberSession = CreateSession("KickNonMember");

        ChatBuffer request = new ();

        request.WriteCommand(ChatProtocol.Command.CHAT_CMD_CHANNEL_KICK);
        request.WriteInt32(channel.ID);
        request.WriteInt32(memberSession.Account.ID);

        new KickFromChannel().Process(nonMemberSession, request);

        using (Assert.Multiple())
        {
            await Assert.That(channel.Members.ContainsKey(memberSession.Account.Name)).IsTrue();
            await Assert.That(memberSession.CurrentChannels).Contains(channel.ID);
        }
    }

    [Test]
    public async Task A_Silence_Survives_The_Silenced_Member_Leaving_And_Rejoining_The_Channel()
    {
        Account moderatorAccount = CreateAccount("SilencingModerator");

        moderatorAccount.Type = AccountType.Staff;

        await using RunningClientSession moderator = RunningClientSession.Start(moderatorAccount);
        await using RunningClientSession target = RunningClientSession.Start(CreateAccount("SilenceEvader"));

        ChatChannel channel = ChatChannel.GetOrCreate(moderator.Session, "Silence Evasion Channel");

        channel.Join(moderator.Session);
        channel.Join(target.Session);

        channel.Silence(moderator.Session, target.Session, 60_000);

        channel.Leave(target.Session);
        channel.Join(target.Session);

        using (Assert.Multiple())
        {
            await Assert.That(channel.Members.ContainsKey(target.Session.Account.Name)).IsTrue();
            await Assert.That(channel.IsSilenced(target.Session)).IsTrue();
        }
    }

    [Test]
    public async Task Silencing_A_Player_Who_Is_Not_In_The_Channel_Silences_Them_Once_They_Join_And_Notifies_The_Requester()
    {
        Account moderatorAccount = CreateAccount("AbsentSilenceModerator");

        moderatorAccount.Type = AccountType.Staff;

        await using RunningClientSession moderator = RunningClientSession.Start(moderatorAccount);
        await using RunningClientSession target = RunningClientSession.Start(CreateAccount("AbsentSilenceTarget"));

        ChatChannel channel = ChatChannel.GetOrCreate(moderator.Session, "Absent Silence Channel");

        channel.Join(moderator.Session);

        channel.Silence(moderator.Session, target.Session, 60_000);

        channel.Join(target.Session);

        using (Assert.Multiple())
        {
            await Assert.That(channel.IsSilenced(target.Session)).IsTrue();
            await Assert.That(await moderator.ReadCommand()).IsEqualTo((ushort) ChatProtocol.Command.CHAT_CMD_CHANGED_CHANNEL);
            await Assert.That((await moderator.ReadNotice()).Message).IsEqualTo("That Player Will Be Silenced Upon Joining This Channel");
        }
    }

    [Test]
    public async Task Silencing_A_Player_Named_With_Their_Clan_Tag_Silences_That_Player()
    {
        Account moderatorAccount = CreateAccount("TagSilenceModerator");

        moderatorAccount.Type = AccountType.Staff;

        Account targetAccount = CreateAccount("TaggedSilenceTarget");

        targetAccount.Clan = new Clan { Name = "Tagged Clan", Tag = "TAG" };

        await using RunningClientSession moderator = RunningClientSession.Start(moderatorAccount);
        await using RunningClientSession target = RunningClientSession.Start(targetAccount);

        ChatChannel channel = ChatChannel.GetOrCreate(moderator.Session, "Tagged Silence Channel");

        channel.Join(moderator.Session);
        channel.Join(target.Session);

        // The Silence Is Resolved Against The Online Sessions, Which Only The Client Handshake Otherwise Registers
        Context.ClientChatSessions.TryAdd(targetAccount.Name, target.Session);

        try
        {
            ChatBuffer request = new ();

            request.WriteCommand(ChatProtocol.Command.CHAT_CMD_CHANNEL_SILENCE_USER);
            request.WriteInt32(channel.ID);
            request.WriteString(targetAccount.NameWithClanTag);
            request.WriteInt32(60_000);

            new SilenceChannelMember().Process(moderator.Session, request);

            await Assert.That(channel.IsSilenced(target.Session)).IsTrue();
        }

        finally
        {
            Context.ClientChatSessions.TryRemove(targetAccount.Name, out _);
        }
    }

    [Test]
    public async Task Silencing_A_Player_Who_Is_Not_Online_Notifies_The_Requester()
    {
        Account moderatorAccount = CreateAccount("OfflineSilenceModerator");

        moderatorAccount.Type = AccountType.Staff;

        await using RunningClientSession moderator = RunningClientSession.Start(moderatorAccount);

        ChatChannel channel = ChatChannel.GetOrCreate(moderator.Session, "Offline Silence Channel");

        channel.Join(moderator.Session);

        ChatBuffer request = new ();

        request.WriteCommand(ChatProtocol.Command.CHAT_CMD_CHANNEL_SILENCE_USER);
        request.WriteInt32(channel.ID);
        request.WriteString("NobodyOnline");
        request.WriteInt32(60_000);

        new SilenceChannelMember().Process(moderator.Session, request);

        using (Assert.Multiple())
        {
            await Assert.That(await moderator.ReadCommand()).IsEqualTo((ushort) ChatProtocol.Command.CHAT_CMD_CHANGED_CHANNEL);
            await Assert.That((await moderator.ReadNotice()).Message).IsEqualTo("No Player Named NobodyOnline Is Online");
        }
    }

    [Test]
    public async Task A_Silenced_Member_Is_Told_When_The_Silence_Is_Lifted()
    {
        Account moderatorAccount = CreateAccount("LiftingModerator");

        moderatorAccount.Type = AccountType.Staff;

        await using RunningClientSession moderator = RunningClientSession.Start(moderatorAccount);
        await using RunningClientSession target = RunningClientSession.Start(CreateAccount("LiftedTarget"));

        ChatChannel channel = ChatChannel.GetOrCreate(moderator.Session, "Lifted Silence Channel");

        channel.Join(moderator.Session);
        channel.Join(target.Session);

        channel.Silence(moderator.Session, target.Session, 100);

        // The Silence Lifted Notice Follows The Channel Announcements And The Silence Placed Notice
        while (await target.ReadCommand() != ChatProtocol.Command.CHAT_CMD_CHANNEL_SILENCE_LIFTED) { }

        using (Assert.Multiple())
        {
            await Assert.That(channel.IsSilenced(target.Session)).IsFalse();
            await Assert.That(channel.SilencedAccounts.ContainsKey(target.Session.Account.ID)).IsFalse();
        }
    }

    [Test]
    public async Task A_Later_Silence_Is_Not_Lifted_When_An_Earlier_Silence_It_Replaced_Expires()
    {
        Account moderatorAccount = CreateAccount("ReplacingModerator");

        moderatorAccount.Type = AccountType.Staff;

        await using RunningClientSession moderator = RunningClientSession.Start(moderatorAccount);
        await using RunningClientSession target = RunningClientSession.Start(CreateAccount("ResilencedTarget"));

        ChatChannel channel = ChatChannel.GetOrCreate(moderator.Session, "Replaced Silence Channel");

        channel.Join(moderator.Session);
        channel.Join(target.Session);

        channel.Silence(moderator.Session, target.Session, 100);
        channel.Silence(moderator.Session, target.Session, 60_000);

        await Task.Delay(TimeSpan.FromMilliseconds(500));

        await Assert.That(channel.IsSilenced(target.Session)).IsTrue();
    }

    [Test]
    public async Task Kicking_A_Player_Who_Is_Not_In_The_Channel_Is_Ignored()
    {
        Account moderatorAccount = CreateAccount("AbsentKickModerator");

        moderatorAccount.Type = AccountType.Staff;

        await using RunningClientSession moderator = RunningClientSession.Start(moderatorAccount);

        ChatChannel channel = ChatChannel.GetOrCreate(moderator.Session, "Absent Kick Channel");

        channel.Join(moderator.Session);

        channel.Kick(moderator.Session, CreateAccount("AbsentKickTarget").ID);

        using (Assert.Multiple())
        {
            await Assert.That(channel.Members.Count).IsEqualTo(1);
            await Assert.That(channel.Members.ContainsKey(moderatorAccount.Name)).IsTrue();
        }
    }

    [Test]
    public async Task Kicking_A_Member_Removes_Them_From_The_Channel()
    {
        Account moderatorAccount = CreateAccount("KickingModerator");

        moderatorAccount.Type = AccountType.Staff;

        await using RunningClientSession moderator = RunningClientSession.Start(moderatorAccount);
        await using RunningClientSession target = RunningClientSession.Start(CreateAccount("KickedMember"));

        ChatChannel channel = ChatChannel.GetOrCreate(moderator.Session, "Member Kick Channel");

        channel.Join(moderator.Session);
        channel.Join(target.Session);

        channel.Kick(moderator.Session, target.Session.Account.ID);

        using (Assert.Multiple())
        {
            await Assert.That(channel.Members.ContainsKey(target.Session.Account.Name)).IsFalse();
            await Assert.That(target.Session.CurrentChannels).DoesNotContain(channel.ID);
        }
    }

    [Test]
    public async Task The_Names_Which_Two_Moderators_Authenticate_And_Remove_At_The_Same_Time_Are_All_Accounted_For()
    {
        Account firstAccount = CreateAccount("FirstAuthenticator");
        Account secondAccount = CreateAccount("SecondAuthenticator");
        Account readerAccount = CreateAccount("AuthenticationReader");

        foreach (Account account in new[] { firstAccount, secondAccount, readerAccount })
            account.Type = AccountType.Staff;

        await using RunningClientSession first = RunningClientSession.Start(firstAccount);
        await using RunningClientSession second = RunningClientSession.Start(secondAccount);
        await using RunningClientSession reader = RunningClientSession.Start(readerAccount);

        ChatChannel channel = ChatChannel.GetOrCreate(first.Session, "Authenticated Channel");

        foreach (RunningClientSession moderator in new[] { first, second, reader })
            channel.Join(moderator.Session);

        List<string> expectedNames = [];

        for (int round = 0; round < 100; round++)
        {
            List<string> firstNames = [.. Enumerable.Range(0, 10).Select(index => $"first{round}x{index}")];
            List<string> secondNames = [.. Enumerable.Range(0, 10).Select(index => $"second{round}x{index}")];

            await Task.WhenAll
            (
                Task.Run(() => AddAllAndRemoveHalf(first.Session, firstNames)),
                Task.Run(() => AddAllAndRemoveHalf(second.Session, secondNames)),
                Task.Run(() => channel.SendAuthenticatedUserList(reader.Session))
            );

            // The First List Was Read While The Names Were Changing, So Only Its Shape Is Certain
            await ReadAuthenticatedNames(reader);

            expectedNames.AddRange([.. firstNames.Skip(5), .. secondNames.Skip(5)]);

            channel.SendAuthenticatedUserList(reader.Session);

            await Assert.That(await ReadAuthenticatedNames(reader)).IsEquivalentTo(expectedNames);
        }

        void AddAllAndRemoveHalf(ClientChatSession moderatorSession, List<string> names)
        {
            foreach (string name in names)
                channel.AddAuthenticatedUser(moderatorSession, name);

            foreach (string name in names.Take(5))
                channel.RemoveAuthenticatedUser(moderatorSession, name);
        }
    }

    [Test]
    public async Task The_Players_Whom_Two_Moderators_Ban_And_Unban_At_The_Same_Time_Are_All_Accounted_For()
    {
        Account firstAccount = CreateAccount("FirstBanner");
        Account secondAccount = CreateAccount("SecondBanner");

        foreach (Account account in new[] { firstAccount, secondAccount })
            account.Type = AccountType.Staff;

        await using RunningClientSession first = RunningClientSession.Start(firstAccount);
        await using RunningClientSession second = RunningClientSession.Start(secondAccount);

        ChatChannel channel = ChatChannel.GetOrCreate(first.Session, "Banning Channel");

        channel.Join(first.Session);
        channel.Join(second.Session);

        List<RunningClientSession> players = [.. Enumerable.Range(0, 20).Select(index => RunningClientSession.Start(CreateAccount($"Banned{index}")))];

        try
        {
            foreach (RunningClientSession player in players)
                Context.ClientChatSessions[player.Session.Account.Name] = player.Session;

            for (int round = 0; round < 100; round++)
            {
                await ModerateAtTheSameTime(channel.Ban);

                await Assert.That(PlayersWhoCanJoin()).IsEmpty();

                await ModerateAtTheSameTime(channel.LiftBan);

                await Assert.That(PlayersWhoCanJoin()).IsEquivalentTo(players.Select(player => player.Session.Account.Name));
            }
        }

        finally
        {
            foreach (RunningClientSession player in players)
            {
                Context.ClientChatSessions.TryRemove(player.Session.Account.Name, out _);

                await player.DisposeAsync();
            }
        }

        async Task ModerateAtTheSameTime(Action<ClientChatSession, string> moderate)
        {
            await Task.WhenAll
            (
                Task.Run(() => players.Take(10).ToList().ForEach(player => moderate(first.Session, player.Session.Account.Name))),
                Task.Run(() => players.Skip(10).ToList().ForEach(player => moderate(second.Session, player.Session.Account.Name)))
            );
        }

        List<string> PlayersWhoCanJoin()
        {
            foreach (RunningClientSession player in players)
                channel.Join(player.Session);

            List<RunningClientSession> joinedPlayers = [.. players.Where(player => channel.Members.ContainsKey(player.Session.Account.Name))];

            // Banning A Player Who Is Not In The Channel Takes Less Time, So The Changes Of The Two Moderators Meet More Often
            foreach (RunningClientSession player in joinedPlayers)
                channel.Leave(player.Session);

            return [.. joinedPlayers.Select(player => player.Session.Account.Name)];
        }
    }

    /// <summary>
    ///     Reads the names of the next list of authenticated users, which has to end behind the last name which it counts.
    /// </summary>
    private static async Task<List<string>> ReadAuthenticatedNames(RunningClientSession client)
    {
        ChatBuffer frame = await client.ReadUntilCommand(ChatProtocol.Command.CHAT_CMD_CHANNEL_LIST_AUTH);

        frame.ReadInt32(); // Channel ID

        int count = frame.ReadInt32();

        List<string> names = [.. Enumerable.Range(0, count).Select(_ => frame.ReadString())];

        await Assert.That(frame.Size - frame.Offset).IsEqualTo(0);

        return names;
    }

    private static (ChatChannel Channel, ClientChatSession MemberSession) CreateChannelWithMember(string channelName, string memberAccountName)
    {
        ClientChatSession memberSession = CreateSession(memberAccountName);

        ChatChannel channel = ChatChannel.GetOrCreate(memberSession, channelName);

        channel.Members.TryAdd(memberSession.Account.Name, new ChatChannelMember(memberSession, channel));
        memberSession.CurrentChannels.Add(channel.ID);

        return (channel, memberSession);
    }

    /// <summary>
    ///     Constructs a stand-in <see cref="ClientChatSession"/> that bypasses the production constructor, populating only the account and channel-tracking state that the moderation requests read on the paths that do not send to the client.
    /// </summary>
    private static ClientChatSession CreateSession(string accountName)
    {
        ClientChatSession session = (ClientChatSession) RuntimeHelpers.GetUninitializedObject(typeof(ClientChatSession));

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
