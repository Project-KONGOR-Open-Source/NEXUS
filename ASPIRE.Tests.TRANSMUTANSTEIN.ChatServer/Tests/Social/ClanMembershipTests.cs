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
            await AcceptInvites(players.Skip(1));

            ChatBuffer? complete = await ChatTestProtocol.ReadUntilCommand(players[0].Stream, ChatProtocol.Command.CHAT_CMD_CLAN_CREATE_COMPLETE, FrameTimeout);

            await Assert.That(complete).IsNotNull();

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
            await ChatTestProtocol.ReadUntilCommand(players[1].Stream, ChatProtocol.Command.CHAT_CMD_CLAN_ADD_MEMBER, FrameTimeout);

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
    public async Task An_Invite_Accepted_By_The_Leader_Of_Another_Clan_Changes_Nothing_And_The_Inviter_Is_Told()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        (_, int inviterID, string inviterName, string inviterCookie) = await ChatTestData.SeedPlayer(host);

        await ChatTestData.SeedClanMember(host.Services, inviterID);

        ConnectedPlayer inviter = new (inviterID, inviterName, await host.ConnectAndAuthenticateClientAsync(inviterID, inviterName, inviterCookie, "127.0.0.1"));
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

        (_, int inviterID, string inviterName, string inviterCookie) = await ChatTestData.SeedPlayer(host);

        await ChatTestData.SeedClanMember(host.Services, inviterID);

        ConnectedPlayer inviter = new (inviterID, inviterName, await host.ConnectAndAuthenticateClientAsync(inviterID, inviterName, inviterCookie, "127.0.0.1"));
        ConnectedPlayer invitee = (await ConnectPlayers(host, count: 1)).Single();

        try
        {
            await ChatTestProtocol.WriteFrame(inviter.Stream, ChatTestProtocol.BuildClanInvite(invitee.AccountName));

            await Assert.That(await ChatTestProtocol.ReadUntilCommand(invitee.Stream, ChatProtocol.Command.CHAT_CMD_CLAN_ADD_MEMBER, FrameTimeout)).IsNotNull();

            await AcceptInvites([invitee]);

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

    /// <summary>
    ///     A tag which no other clan of the shared database has, because its characters are outside the ones which seeded clans use.
    /// </summary>
    private static string NewClanTag() => Random.Shared.Next(0, 10_000).ToString("D4");

    private static async Task RequestClan(ConnectedPlayer founder, string clanTag, string[] memberNames)
        => await ChatTestProtocol.WriteFrame(founder.Stream, ChatTestProtocol.BuildClanCreate($"Clan {clanTag}", clanTag, memberNames));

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
