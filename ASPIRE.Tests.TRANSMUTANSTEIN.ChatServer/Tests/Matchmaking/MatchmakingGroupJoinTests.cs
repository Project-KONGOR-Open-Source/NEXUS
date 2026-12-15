namespace ASPIRE.Tests.TRANSMUTANSTEIN.ChatServer.Tests.Matchmaking;

/// <summary>
///     Tests for refusing to join a matchmaking group which is full or already queued, whose failure reply carries its reason and nothing after it, because the game client reads a value after the reason only for a ban.
///     Every test disposes the groups which it created, because every chat server host shares the matchmaking group registry.
/// </summary>
[NotInParallel(nameof(ChatServerHost))]
public sealed class MatchmakingGroupJoinTests(ServiceContainerContext containerContext)
{
    private const string RemoteIP = "127.0.0.1";

    /// <summary>
    ///     How long a frame or a change of the group which is expected is awaited.
    /// </summary>
    private static readonly TimeSpan FrameTimeout = TimeSpan.FromSeconds(10);

    [Test]
    public async Task Joining_A_Full_Group_Is_Refused_With_Nothing_After_The_Reason()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        (_, int leaderAccountID, string leaderAccountName, string leaderCookie) = await ChatTestData.SeedPlayer(host);
        (_, int accountID, string accountName, string cookie) = await ChatTestData.SeedPlayer(host);

        using TcpClient leaderClient = await host.ConnectAndAuthenticateClientAsync(leaderAccountID, leaderAccountName, leaderCookie, RemoteIP);
        using TcpClient client = await host.ConnectAndAuthenticateClientAsync(accountID, accountName, cookie, RemoteIP);

        NetworkStream stream = client.GetStream();

        List<TcpClient> memberClients = [];
        List<int> accountIDs = [leaderAccountID, accountID];

        try
        {
            MatchmakingGroup group = await CreateGroup(leaderClient.GetStream(), leaderAccountID);

            // Members Join One At A Time, Because Each Join Reads Whether The Group Is Full
            while (group.IsFull is false)
            {
                (_, int memberAccountID, string memberAccountName, string memberCookie) = await ChatTestData.SeedPlayer(host);

                TcpClient memberClient = await host.ConnectAndAuthenticateClientAsync(memberAccountID, memberAccountName, memberCookie, RemoteIP);

                memberClients.Add(memberClient);
                accountIDs.Add(memberAccountID);

                int memberCount = group.Members.Count;

                await ChatTestProtocol.WriteFrame(memberClient.GetStream(), ChatTestProtocol.BuildGroupJoin(leaderAccountName));

                if (await ChatTestProtocol.WaitUntil(() => group.Members.Count > memberCount, FrameTimeout) is false)
                    throw new InvalidOperationException(@$"Account ID ""{memberAccountID}"" Did Not Join The Group Within The Timeout");
            }

            await ChatTestProtocol.WriteFrame(stream, ChatTestProtocol.BuildGroupJoin(leaderAccountName));

            (ChatProtocol.TMMFailedToJoinReason Reason, long BytesAfterReason)? failure = await ChatTestProtocol.ReadMatchmakingFailure(stream, FrameTimeout);

            using (Assert.Multiple())
            {
                await Assert.That(failure?.Reason).IsEqualTo(ChatProtocol.TMMFailedToJoinReason.TMMFTJR_GROUP_FULL);
                await Assert.That(failure?.BytesAfterReason).IsEqualTo(0);
                await Assert.That(group.Members.Any(member => member.Account.ID == accountID)).IsFalse();
            }
        }

        finally
        {
            DisbandGroups([.. accountIDs]);

            foreach (TcpClient memberClient in memberClients)
                memberClient.Dispose();
        }
    }

    [Test]
    public async Task Joining_A_Queued_Group_Is_Refused_With_Nothing_After_The_Reason()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        (_, int leaderAccountID, string leaderAccountName, string leaderCookie) = await ChatTestData.SeedPlayer(host);
        (_, int accountID, string accountName, string cookie) = await ChatTestData.SeedPlayer(host);

        using TcpClient leaderClient = await host.ConnectAndAuthenticateClientAsync(leaderAccountID, leaderAccountName, leaderCookie, RemoteIP);
        using TcpClient client = await host.ConnectAndAuthenticateClientAsync(accountID, accountName, cookie, RemoteIP);

        NetworkStream leaderStream = leaderClient.GetStream();
        NetworkStream stream = client.GetStream();

        try
        {
            MatchmakingGroup group = await CreateGroup(leaderStream, leaderAccountID);

            group.Leader.IsReady = true;
            group.Leader.LoadingPercent = 100;

            await ChatTestProtocol.WriteFrame(leaderStream, ChatTestProtocol.BuildGroupJoinQueue());

            bool queued = await ChatTestProtocol.WaitUntil(() => group.IsQueued, FrameTimeout);

            await ChatTestProtocol.WriteFrame(stream, ChatTestProtocol.BuildGroupJoin(leaderAccountName));

            (ChatProtocol.TMMFailedToJoinReason Reason, long BytesAfterReason)? failure = await ChatTestProtocol.ReadMatchmakingFailure(stream, FrameTimeout);

            using (Assert.Multiple())
            {
                await Assert.That(queued).IsTrue();
                await Assert.That(failure?.Reason).IsEqualTo(ChatProtocol.TMMFailedToJoinReason.TMMFTJR_ALREADY_QUEUED);
                await Assert.That(failure?.BytesAfterReason).IsEqualTo(0);
                await Assert.That(group.Members.Select(member => member.Account.ID)).IsEquivalentTo([leaderAccountID]);
            }
        }

        finally
        {
            DisbandGroups(leaderAccountID, accountID);
        }
    }

    [Test]
    public async Task Joining_A_Party_Leaves_The_List_Which_Another_Thread_Is_Reading_Unchanged()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2);
        using ConnectedParty joiner = await ConnectedParty.Seed(host, memberCount: 1);

        // The Start Of A Match Enumerates The Members Without The Membership Lock, And Would Throw If The List Changed Under It
        List<MatchmakingGroupMember> membersBeforeTheJoin = party.Group.Members;

        await ChatTestProtocol.WriteFrame(joiner.Players[0].Stream, ChatTestProtocol.BuildGroupJoin(party.Players[0].AccountName));

        bool joined = await ChatTestProtocol.WaitUntil(() => party.Group.Members.Any(member => member.Account.ID == joiner.Players[0].AccountID), FrameTimeout);

        using (Assert.Multiple())
        {
            await Assert.That(joined).IsTrue();
            await Assert.That(membersBeforeTheJoin.Count).IsEqualTo(2);
        }
    }

    /// <summary>
    ///     Creates a player-versus-player group led by the account, and returns it once the chat server has sent the new group to its leader.
    /// </summary>
    private static async Task<MatchmakingGroup> CreateGroup(NetworkStream stream, int accountID)
    {
        await ChatTestProtocol.WriteFrame(stream, ChatTestProtocol.BuildGroupCreate(ChatProtocol.TMMType.TMM_TYPE_PVP));

        if (await ChatTestProtocol.ReadUntilCommand(stream, ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_UPDATE, FrameTimeout) is null)
            throw new InvalidOperationException(@$"The Group Of Account ID ""{accountID}"" Was Not Created Within The Timeout");

        return MatchmakingService.GetMatchmakingGroup(accountID)
            ?? throw new InvalidOperationException(@$"No Group Was Found For Account ID ""{accountID}""");
    }

    /// <summary>
    ///     Removes each account from its matchmaking group, as the chat server does when the account's session ends, so that the last account to leave a group disbands it.
    /// </summary>
    private static void DisbandGroups(params int[] accountIDs)
    {
        foreach (int accountID in accountIDs)
            MatchmakingService.GetMatchmakingGroup(accountID)?.RemoveMember(accountID);
    }
}
