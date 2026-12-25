namespace ASPIRE.Tests.TRANSMUTANSTEIN.ChatServer.Tests.Matchmaking;

/// <summary>
///     Tests for the names by which a group update and an invite call a player who is in a clan.
///     The game client takes the names of a group update over into its list of users, in which the chat channels have named the same players with their clan's tag, so a group update names them with it too.
///     The game client answers an invite with the name which the invite carries, and the chat server finds the inviter's group by the name without the tag, so an invite carries that one.
/// </summary>
[NotInParallel(nameof(ChatServerHost))]
public sealed class MatchmakingGroupMemberNameTests(ServiceContainerContext containerContext)
{
    /// <summary>
    ///     How long the answer to a command is awaited.
    /// </summary>
    private static readonly TimeSpan FrameTimeout = TimeSpan.FromSeconds(10);

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task A_Group_Update_Names_Only_A_Member_Who_Is_In_A_Clan_With_A_Tag(bool leaderIsInClan)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 1, playersAreInClans: leaderIsInClan);
        using ConnectedParty joiningParty = await ConnectedParty.Seed(host, memberCount: 1, playersAreInClans: leaderIsInClan is false);

        ConnectedPlayer leader = party.Players[0];
        ConnectedPlayer member = joiningParty.Players[0];

        await ChatTestProtocol.WriteFrame(member.Stream, ChatTestProtocol.BuildGroupJoin(leader.AccountName));

        List<string> expectedNames = leaderIsInClan
            ? [NameWithClanTag(leader), member.AccountName]
            : [leader.AccountName, NameWithClanTag(member)];

        using (Assert.Multiple())
        {
            await Assert.That(await ReadGroupUpdateNames(leader)).IsEquivalentTo(expectedNames);
            await Assert.That(await ReadGroupUpdateNames(member)).IsEquivalentTo(expectedNames);
        }
    }

    [Test]
    public async Task An_Invite_From_A_Player_Who_Is_In_A_Clan_Can_Be_Accepted_With_The_Name_Which_It_Carries()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 1, playersAreInClans: true);
        using ConnectedParty receiverParty = await ConnectedParty.Seed(host, memberCount: 1);

        ConnectedPlayer receiver = receiverParty.Players[0];

        string inviterName = await InviteAndReadInviterName(party.Players[0], receiver);

        await ChatTestProtocol.WriteFrame(receiver.Stream, ChatTestProtocol.BuildGroupJoin(inviterName));

        bool joined = await ChatTestProtocol.WaitUntil(() => party.Group.Members.Any(member => member.Account.ID == receiver.AccountID), FrameTimeout);

        using (Assert.Multiple())
        {
            await Assert.That(inviterName).IsEqualTo(party.Players[0].AccountName);
            await Assert.That(joined).IsTrue();
        }
    }

    [Test]
    public async Task An_Invite_From_A_Player_Who_Is_In_A_Clan_Can_Be_Rejected_With_The_Name_Which_It_Carries()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 1, playersAreInClans: true);
        using ConnectedParty receiverParty = await ConnectedParty.Seed(host, memberCount: 1);

        ConnectedPlayer receiver = receiverParty.Players[0];

        string inviterName = await InviteAndReadInviterName(party.Players[0], receiver);

        await ChatTestProtocol.WriteFrame(receiver.Stream, ChatTestProtocol.BuildGroupRejectInvite(inviterName));

        await Assert.That(await ChatTestProtocol.ReadUntilCommand(party.Players[0].Stream, ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_REJECT_INVITE, FrameTimeout)).IsNotNull();
    }

    [Test]
    public async Task A_Leader_Can_Kick_A_Member_Who_Is_In_A_Clan()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2, playersAreInClans: true);

        ConnectedPlayer leader = party.Players[0];
        ConnectedPlayer member = party.Players[1];

        await ChatTestProtocol.WriteFrame(leader.Stream, ChatTestProtocol.BuildGroupKick(party.Group.Members.Single(groupMember => groupMember.Account.ID == member.AccountID).Slot));

        bool kicked = await ChatTestProtocol.WaitUntil(() => MatchmakingService.GetMatchmakingGroup(member.AccountID) is null, FrameTimeout);

        using (Assert.Multiple())
        {
            await Assert.That(kicked).IsTrue();

            // The First Update Is About The Kick And Still Lists The Member, And The Second Shows The Leader The Group Which Is Left
            await Assert.That(await ReadGroupUpdateNames(leader)).IsEquivalentTo([NameWithClanTag(leader), NameWithClanTag(member)]);
            await Assert.That(await ReadGroupUpdateNames(leader)).IsEquivalentTo([NameWithClanTag(leader)]);
        }
    }

    /// <summary>
    ///     The name which the chat channels show for a player who is in a clan.
    /// </summary>
    private static string NameWithClanTag(ConnectedPlayer player)
        => $"[{player.Session.Account.Clan?.Tag}]{player.AccountName}";

    /// <summary>
    ///     Reads the player's frames up to the next group update, and returns the names of the members in it.
    /// </summary>
    private static async Task<List<string>> ReadGroupUpdateNames(ConnectedPlayer player)
    {
        ChatBuffer update = await ChatTestProtocol.ReadUntilCommand(player.Stream, ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_UPDATE, FrameTimeout)
            ?? throw new InvalidOperationException(@$"Account ""{player.AccountName}"" Got No Group Update Within The Timeout");

        return [.. ChatTestProtocol.ParseGroupUpdateMembers(update).Select(member => member.AccountName).OfType<string>()];
    }

    /// <summary>
    ///     Invites the receiver to the inviter's group, and returns the name of the inviter which the invite carries.
    /// </summary>
    private static async Task<string> InviteAndReadInviterName(ConnectedPlayer inviter, ConnectedPlayer receiver)
    {
        await ChatTestProtocol.WriteFrame(inviter.Stream, ChatTestProtocol.BuildGroupInvite(receiver.AccountName));

        ChatBuffer invite = await ChatTestProtocol.ReadUntilCommand(receiver.Stream, ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_INVITE, FrameTimeout)
            ?? throw new InvalidOperationException(@$"Account ""{receiver.AccountName}"" Got No Invite Within The Timeout");

        return invite.ReadString();
    }
}
