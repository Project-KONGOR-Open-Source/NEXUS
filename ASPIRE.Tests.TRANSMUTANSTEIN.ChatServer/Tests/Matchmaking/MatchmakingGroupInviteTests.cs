namespace ASPIRE.Tests.TRANSMUTANSTEIN.ChatServer.Tests.Matchmaking;

/// <summary>
///     Tests for inviting players to a matchmaking group.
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
}
