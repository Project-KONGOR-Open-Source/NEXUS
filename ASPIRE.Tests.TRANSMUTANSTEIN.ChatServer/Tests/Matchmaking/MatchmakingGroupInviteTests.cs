namespace ASPIRE.Tests.TRANSMUTANSTEIN.ChatServer.Tests.Matchmaking;

/// <summary>
///     Tests for inviting players to a matchmaking group, and for the fields which the invites to a matchmaking group and to a game carry.
/// </summary>
[NotInParallel(nameof(ChatServerHost))]
public sealed class MatchmakingGroupInviteTests(ServiceContainerContext containerContext)
{
    /// <summary>
    ///     How long the frames which a player receives are collected, so that a frame which must not arrive would be seen.
    /// </summary>
    private static readonly TimeSpan QuietPeriod = TimeSpan.FromSeconds(2);

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Inviting_A_Player_Who_Is_Not_Online_Does_Nothing(bool accountExists)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 1);

        string receiverAccountName = "TEST:NoSuchAccount";

        if (accountExists)
            (_, receiverAccountName) = await ChatTestData.SeedAccount(host.Services, AccountType.Normal);

        await using AsyncServiceScope scope = host.Services.CreateAsyncScope();

        MerrickContext databaseContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

        // A Command Processor Which Throws Is Logged As A Bug, So The Invite Must Not
        await Assert.That(() => party.Group.Invite(party.Players[0].Session, databaseContext, receiverAccountName)).ThrowsNothing();

        List<(ushort Command, ChatBuffer Frame)> frames = await ChatTestProtocol.ReadCommandsUntil(party.Players[0].Stream, ChatProtocol.Command.CHAT_CMD_MESSAGE_ALL, QuietPeriod);

        await Assert.That(frames.Any(frame => frame.Command is ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_INVITE_BROADCAST)).IsFalse();
    }

    [Test]
    public async Task Inviting_A_Player_Who_Is_Online_Invites_The_Player_And_Tells_The_Group()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 1);
        using ConnectedParty receiverParty = await ConnectedParty.Seed(host, memberCount: 1);

        await ChatTestProtocol.WriteFrame(party.Players[0].Stream, ChatTestProtocol.BuildGroupInvite(receiverParty.Players[0].AccountName));

        using (Assert.Multiple())
        {
            await Assert.That(await ChatTestProtocol.ReadUntilCommand(receiverParty.Players[0].Stream, ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_INVITE, TimeSpan.FromSeconds(10))).IsNotNull();
            await Assert.That(await ChatTestProtocol.ReadUntilCommand(party.Players[0].Stream, ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_INVITE_BROADCAST, TimeSpan.FromSeconds(10))).IsNotNull();
        }
    }

    [Test]
    public async Task An_Invite_To_A_Group_Carries_The_Fields_Which_The_Game_Client_Reads()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 1);
        using ConnectedParty receiverParty = await ConnectedParty.Seed(host, memberCount: 1);

        Account inviter = party.Players[0].Session.Account;

        inviter.AscensionLevel = 666;

        await ChatTestProtocol.WriteFrame(party.Players[0].Stream, ChatTestProtocol.BuildGroupInvite(receiverParty.Players[0].AccountName));

        ChatBuffer? invite = await ChatTestProtocol.ReadUntilCommand(receiverParty.Players[0].Stream, ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_INVITE, TimeSpan.FromSeconds(10));

        await Assert.That(invite).IsNotNull();

        if (invite is null)
            return;

        using (Assert.Multiple())
        {
            await AssertInviter(invite, inviter, ChatProtocol.ChatClientStatus.CHAT_CLIENT_STATUS_CONNECTED);

            await Assert.That(invite.ReadInt32()).IsEqualTo(inviter.AscensionLevel);
            await Assert.That(invite.ReadString()).IsEqualTo(party.Group.Information.MapName);
            await Assert.That(invite.ReadInt8()).IsEqualTo(Convert.ToByte(party.Group.Information.GameType));
            await Assert.That(invite.ReadString()).IsEqualTo(string.Join('|', party.Group.Information.GameModes));
            await Assert.That(invite.ReadString()).IsEqualTo(string.Join('|', party.Group.Information.GameRegions));
            await Assert.That(invite.Size - invite.Offset).IsEqualTo(0);
        }
    }

    [Test]
    [Arguments(ChatProtocol.ChatClientStatus.CHAT_CLIENT_STATUS_JOINING_GAME, true)]
    [Arguments(ChatProtocol.ChatClientStatus.CHAT_CLIENT_STATUS_JOINING_GAME, false)]
    [Arguments(ChatProtocol.ChatClientStatus.CHAT_CLIENT_STATUS_IN_GAME, true)]
    [Arguments(ChatProtocol.ChatClientStatus.CHAT_CLIENT_STATUS_IN_GAME, false)]
    public async Task An_Invite_To_A_Game_Carries_The_Fields_Which_The_Game_Client_Reads(ChatProtocol.ChatClientStatus status, bool matchServerIsKnown)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 1);
        using ConnectedParty receiverParty = await ConnectedParty.Seed(host, memberCount: 1);

        ClientChatSession inviterSession = party.Players[0].Session;
        ClientChatSession receiverSession = receiverParty.Players[0].Session;

        // A Session Becomes Connected Only After Its Handshake Is Accepted, Which Would Undo The Status Below, And A Receiver Who Is Not Connected Is Not Invited
        bool connected = await ChatTestProtocol.WaitUntil(() => inviterSession.Metadata.LastKnownClientState is ChatProtocol.ChatClientStatus.CHAT_CLIENT_STATUS_CONNECTED
            && receiverSession.Metadata.LastKnownClientState is ChatProtocol.ChatClientStatus.CHAT_CLIENT_STATUS_CONNECTED, TimeSpan.FromSeconds(10));

        await Assert.That(connected).IsTrue();

        inviterSession.Account.AscensionLevel = 666;
        inviterSession.Metadata.LastKnownClientState = status;

        inviterSession.Metadata.MatchServerConnectedTo = matchServerIsKnown is false ? null : new MatchServer
        {
            ID = ChatTestData.NextSeededServerID(),
            HostAccountID = 0,
            HostAccountName = "HOST",
            Name = "SERVER",
            MatchServerManagerID = null,
            Instance = 1,
            IPAddress = "127.0.0.1",
            Port = 11235,
            Location = "USE",
            Description = string.Empty
        };

        MatchInvite.Send(inviterSession, receiverSession);

        ChatBuffer? invite = await ChatTestProtocol.ReadUntilCommand(receiverParty.Players[0].Stream, ChatProtocol.Command.CHAT_CMD_INVITED_TO_SERVER, TimeSpan.FromSeconds(10));

        await Assert.That(invite).IsNotNull();

        if (invite is null)
            return;

        using (Assert.Multiple())
        {
            await AssertInviter(invite, inviterSession.Account, status);

            await Assert.That(invite.ReadString()).IsEqualTo(matchServerIsKnown ? "127.0.0.1:11235" : string.Empty);

            if (status is ChatProtocol.ChatClientStatus.CHAT_CLIENT_STATUS_IN_GAME)
            {
                await Assert.That(invite.ReadString()).IsEqualTo(string.Empty);
                await Assert.That(invite.ReadInt32()).IsEqualTo(0);
            }

            // The Game Client Closes Its Chat Connection When It Reads Past The End Of A Message, So Every Field Which It Reads Must Be There
            await Assert.That(invite.Size - invite.Offset).IsEqualTo(sizeof(int));
            await Assert.That(invite.ReadInt32()).IsEqualTo(inviterSession.Account.AscensionLevel);
        }
    }

    /// <summary>
    ///     Asserts the inviter's fields with which an invite starts, up to and including the account icon, in the order in which the game client reads them.
    /// </summary>
    private static async Task AssertInviter(ChatBuffer invite, Account inviter, ChatProtocol.ChatClientStatus status)
    {
        await Assert.That(invite.ReadString()).IsEqualTo(inviter.Name);
        await Assert.That(invite.ReadInt32()).IsEqualTo(inviter.ID);
        await Assert.That(invite.ReadInt8()).IsEqualTo(Convert.ToByte(status));
        await Assert.That(invite.ReadInt8()).IsEqualTo(inviter.GetChatClientFlags());
        await Assert.That(invite.ReadString()).IsEqualTo(inviter.NameColourNoPrefixCode);
        await Assert.That(invite.ReadString()).IsEqualTo(inviter.IconNoPrefixCode);
    }
}
