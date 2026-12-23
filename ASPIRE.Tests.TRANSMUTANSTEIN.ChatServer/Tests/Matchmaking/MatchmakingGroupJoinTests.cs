namespace ASPIRE.Tests.TRANSMUTANSTEIN.ChatServer.Tests.Matchmaking;

/// <summary>
///     Tests for refusing to join a matchmaking group which is gone, is full, or is searching for a match, from when its leader starts the search until its match starts, because a player who joins a search which is under way never loads with the group.
///     The failure reply carries its reason and nothing after it, because the game client reads a value after the reason only for a ban.
///     Every test disposes the groups which it created, because every chat server host shares the matchmaking group registry.
/// </summary>
[NotInParallel(nameof(ChatServerHost))]
public sealed class MatchmakingGroupJoinTests(ServiceContainerContext containerContext)
{
    private const string RemoteIP = "127.0.0.1";

    /// <summary>
    ///     The address of a match server which hosts a game that no match lock covers, such as a public game.
    /// </summary>
    private const string GameServerAddress = "127.0.0.1:11235";

    /// <summary>
    ///     How long a frame or a change of the group which is expected is awaited.
    /// </summary>
    private static readonly TimeSpan FrameTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    ///     How long a frame which must not arrive is awaited.
    /// </summary>
    private static readonly TimeSpan QuietPeriod = TimeSpan.FromSeconds(2);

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

    [Test]
    public async Task Joining_A_Loading_Party_Is_Refused_And_Its_Search_Still_Queues()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2);
        using ConnectedParty joiner = await ConnectedParty.Seed(host, memberCount: 1);

        await StartLoading(party);

        await RequestJoin(joiner.Players[0], party);

        (ChatProtocol.TMMFailedToJoinReason Reason, long BytesAfterReason)? failure = await ChatTestProtocol.ReadMatchmakingFailure(joiner.Players[0].Stream, FrameTimeout);

        await party.FinishLoading(FrameTimeout);

        using (Assert.Multiple())
        {
            await Assert.That(failure?.Reason).IsEqualTo(ChatProtocol.TMMFailedToJoinReason.TMMFTJR_ALREADY_QUEUED);
            await Assert.That(failure?.BytesAfterReason).IsEqualTo(0);
            await Assert.That(await ChatTestProtocol.WaitUntil(() => party.Group.IsQueued, FrameTimeout)).IsTrue();
            await Assert.That(party.Group.Members.Select(member => member.Account.ID)).IsEquivalentTo(party.Players.Select(player => player.AccountID));
        }
    }

    [Test]
    public async Task Joining_A_Party_Which_Awaits_Its_Match_Is_Refused_And_The_Party_Is_Still_Sent_To_It()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2, ChatProtocol.TMMType.TMM_TYPE_COOP);
        using ConnectedParty joiner = await ConnectedParty.Seed(host, memberCount: 1);

        await using SpawnedMatch match = await SpawnedMatch.Spawn(host, party);

        await RequestJoin(joiner.Players[0], party);

        (ChatProtocol.TMMFailedToJoinReason Reason, long BytesAfterReason)? failure = await ChatTestProtocol.ReadMatchmakingFailure(joiner.Players[0].Stream, FrameTimeout);

        // Announcing Throws Unless Every Player Of The Party Is Sent To The Match
        await match.Announce(party.Players);

        using (Assert.Multiple())
        {
            await Assert.That(failure?.Reason).IsEqualTo(ChatProtocol.TMMFailedToJoinReason.TMMFTJR_ALREADY_QUEUED);
            await Assert.That(party.Group.Members.Select(member => member.Account.ID)).IsEquivalentTo(party.Players.Select(player => player.AccountID));
        }
    }

    [Test]
    [Arguments(SearchEnding.MemberLeftWhileLoading)]
    [Arguments(SearchEnding.MemberJoinedGameWhileLoading)]
    [Arguments(SearchEnding.QueueLeft)]
    [Arguments(SearchEnding.MatchStarted)]
    [Arguments(SearchEnding.MatchEnded)]
    [Arguments(SearchEnding.MatchAborted)]
    public async Task A_Party_Can_Be_Joined_Again_Once_Its_Search_Is_Over(SearchEnding ending)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        bool spawnsMatch = ending is SearchEnding.MatchStarted or SearchEnding.MatchEnded or SearchEnding.MatchAborted;

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2, spawnsMatch ? ChatProtocol.TMMType.TMM_TYPE_COOP : ChatProtocol.TMMType.TMM_TYPE_PVP);
        using ConnectedParty joiner = await ConnectedParty.Seed(host, memberCount: 1);

        await using SpawnedMatch? match = spawnsMatch ? await SpawnedMatch.Spawn(host, party) : null;

        if (match is null)
            await StartLoading(party);

        switch (ending)
        {
            case SearchEnding.MemberLeftWhileLoading:
            {
                await ChatTestProtocol.WriteFrame(party.Players[1].Stream, ChatTestProtocol.BuildGroupLeave());

                break;
            }

            case SearchEnding.MemberJoinedGameWhileLoading:
            {
                await ChatTestProtocol.WriteFrame(party.Players[1].Stream, ChatTestProtocol.BuildJoiningGame(GameServerAddress));

                break;
            }

            case SearchEnding.QueueLeft:
            {
                await party.FinishLoading(FrameTimeout);

                await ChatTestProtocol.ReadUntilCommand(party.Players[0].Stream, ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_JOIN_QUEUE, FrameTimeout);

                await ChatTestProtocol.WriteFrame(party.Players[0].Stream, ChatTestProtocol.BuildGroupLeaveQueue());

                break;
            }

            default:
            {
                if (match is null)
                    throw new InvalidOperationException(@$"No Match Was Spawned For ""{ending}""");

                if (ending is SearchEnding.MatchAborted)
                    await match.Abort();

                else
                    await match.Announce(party.Players);

                if (ending is SearchEnding.MatchEnded)
                    await match.End();

                break;
            }
        }

        bool searchOver = await ChatTestProtocol.WaitUntil(() => party.Group.Leader.IsReady is false && party.Group.IsQueued is false && party.Group.MatchedUp is false, FrameTimeout);

        await RequestJoin(joiner.Players[0], party);

        using (Assert.Multiple())
        {
            await Assert.That(searchOver).IsTrue();
            await Assert.That(await ChatTestProtocol.WaitUntil(() => IsMember(party, joiner.Players[0]), FrameTimeout)).IsTrue();
        }
    }

    [Test]
    public async Task A_Player_Whose_Join_Comes_Before_The_Search_Loads_With_The_Party()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2);
        using ConnectedParty joiner = await ConnectedParty.Seed(host, memberCount: 1);

        await RequestJoin(joiner.Players[0], party);

        bool joined = await ChatTestProtocol.WaitUntil(() => IsMember(party, joiner.Players[0]), FrameTimeout);

        await StartLoading(party);

        using (Assert.Multiple())
        {
            await Assert.That(joined).IsTrue();

            // The Game Client Loads The Map Which The Group Update Named, So The Update Must Come First
            await Assert.That(await ReadJoinAnswer(joiner.Players[0])).IsEquivalentTo([ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_UPDATE, ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_START_LOADING]);
        }
    }

    [Test]
    public async Task A_Player_Whose_Join_Is_Overtaken_By_The_Search_Is_Refused()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2);
        using ConnectedParty joiner = await ConnectedParty.Seed(host, memberCount: 1);

        // A Join Reads The Players' Statistics After It Has Found That The Party Can Be Joined, And Before It Adds The Player
        await using MerrickContext databaseContext = CreateDatabaseContext(host, afterFirstRead: async () => await StartLoading(party));

        await party.Group.Join(joiner.Players[0].Session, databaseContext);

        (ChatProtocol.TMMFailedToJoinReason Reason, long BytesAfterReason)? failure = await ChatTestProtocol.ReadMatchmakingFailure(joiner.Players[0].Stream, FrameTimeout);

        using (Assert.Multiple())
        {
            await Assert.That(failure?.Reason).IsEqualTo(ChatProtocol.TMMFailedToJoinReason.TMMFTJR_ALREADY_QUEUED);
            await Assert.That(failure?.BytesAfterReason).IsEqualTo(0);
            await Assert.That(party.Group.Members.Select(member => member.Account.ID)).IsEquivalentTo(party.Players.Select(player => player.AccountID));
        }
    }

    [Test]
    public async Task Accepting_An_Invite_Whose_Party_Is_Gone_Is_Refused_And_Leaves_The_Previous_Party()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 1);
        using ConnectedParty previousParty = await ConnectedParty.Seed(host, memberCount: 2);

        ConnectedPlayer player = previousParty.Players[0];

        await ChatTestProtocol.WriteFrame(party.Players[0].Stream, ChatTestProtocol.BuildGroupLeave());

        bool partyIsGone = await ChatTestProtocol.WaitUntil(() => MatchmakingService.GetMatchmakingGroup(party.Players[0].AccountID) is null, FrameTimeout);

        await RequestJoin(player, party);

        (ChatProtocol.TMMFailedToJoinReason Reason, long BytesAfterReason)? failure = await ChatTestProtocol.ReadMatchmakingFailure(player.Stream, FrameTimeout);

        using (Assert.Multiple())
        {
            await Assert.That(partyIsGone).IsTrue();
            await Assert.That(failure?.Reason).IsEqualTo(ChatProtocol.TMMFailedToJoinReason.TMMFTJR_GROUP_DISBANDED);
            await Assert.That(failure?.BytesAfterReason).IsEqualTo(0);

            // The Game Client Leaves Its Group On The Refusal Without Telling The Chat Server
            await Assert.That(MatchmakingService.GetMatchmakingGroup(player.AccountID)).IsNull();
            await Assert.That(previousParty.Group.Members.Select(member => member.Account.ID)).IsEquivalentTo([previousParty.Players[1].AccountID]);
        }
    }

    [Test]
    public async Task A_Player_Whose_Join_Is_Overtaken_By_The_End_Of_The_Party_Is_Refused()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 1);
        using ConnectedParty joiner = await ConnectedParty.Seed(host, memberCount: 1);

        await using MerrickContext databaseContext = CreateDatabaseContext(host, afterFirstRead: () =>
        {
            DisbandGroups(party.Players[0].AccountID);

            return Task.CompletedTask;
        });

        await party.Group.Join(joiner.Players[0].Session, databaseContext);

        (ChatProtocol.TMMFailedToJoinReason Reason, long BytesAfterReason)? failure = await ChatTestProtocol.ReadMatchmakingFailure(joiner.Players[0].Stream, FrameTimeout);

        using (Assert.Multiple())
        {
            await Assert.That(failure?.Reason).IsEqualTo(ChatProtocol.TMMFailedToJoinReason.TMMFTJR_GROUP_DISBANDED);
            await Assert.That(MatchmakingService.GetMatchmakingGroup(joiner.Players[0].AccountID)).IsNull();
        }
    }

    [Test]
    public async Task A_Player_Whose_Session_Ends_During_The_Join_Is_Not_Added()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2);
        using ConnectedParty joiner = await ConnectedParty.Seed(host, memberCount: 1);

        ClientChatSession session = joiner.Players[0].Session;

        // A Login Which Takes The Account Over Terminates The Session From Another Connection
        await using MerrickContext databaseContext = CreateDatabaseContext(host, afterFirstRead: session.Terminate);

        await party.Group.Join(session, databaseContext);

        using (Assert.Multiple())
        {
            await Assert.That(party.Group.Members.Select(member => member.Account.ID)).IsEquivalentTo(party.Players.Select(player => player.AccountID));
            await Assert.That(MatchmakingService.GetMatchmakingGroup(joiner.Players[0].AccountID)).IsNull();
        }
    }

    [Test]
    public async Task A_Player_Who_Joins_As_The_Search_Starts_Either_Loads_With_The_Party_Or_Is_Refused()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2);
        using ConnectedParty joiner = await ConnectedParty.Seed(host, memberCount: 1);

        ConnectedPlayer player = joiner.Players[0];

        // The Two Requests Are Served At The Same Time, So Either Can Come First, And They Are Raced More Than Once To Find An Order In Which They Interleave, While Each Plain Order Has A Test Of Its Own
        for (int round = 0; round < 10; round++)
        {
            await Task.WhenAll(party.StartSearch(), RequestJoin(player, party));

            List<ushort> commands = await ReadJoinAnswer(player);

            bool refused = commands.LastOrDefault() is ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_FAILED_TO_JOIN;
            bool ordersLoading = commands.LastOrDefault() is ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_START_LOADING;

            bool partyLoads = await ChatTestProtocol.WaitUntil(() => party.Group.Members.All(member => member.IsReady), FrameTimeout);

            using (Assert.Multiple())
            {
                await Assert.That(partyLoads).IsTrue();
                await Assert.That(refused || ordersLoading).IsTrue();
                await Assert.That(IsMember(party, player)).IsEqualTo(ordersLoading);

                // The Game Client Loads The Map Which The Group Update Named, So The Update Must Come First
                await Assert.That(commands.Contains(ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_UPDATE)).IsEqualTo(ordersLoading);
            }

            party.Group.RemoveMember(player.AccountID);
            party.Group.ReleaseLoadingScreens();

            // The Frames Of This Round Are Read To Their End, So That The Next Round Begins With Its Own
            player.Session.SendNotice(nameof(MatchmakingGroupJoinTests), "The Round Is Over");

            await ChatTestProtocol.ReadNotice(player.Stream, FrameTimeout);
        }
    }

    [Test]
    public async Task A_Player_Whose_Statistics_Cannot_Be_Loaded_Stays_In_Their_Own_Group()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 1);
        using ConnectedParty joiner = await ConnectedParty.Seed(host, memberCount: 1);

        ConnectedPlayer player = joiner.Players[0];

        await using MerrickContext databaseContext = CreateDatabaseContext(host, () => throw new InvalidOperationException("The Database Is Not Available"));

        await Assert.That(async () => await party.Group.Join(player.Session, databaseContext)).Throws<InvalidOperationException>();

        using (Assert.Multiple())
        {
            await Assert.That(MatchmakingService.GetMatchmakingGroup(player.AccountID)).IsEqualTo(joiner.Group);
            await Assert.That(IsMember(party, player)).IsFalse();
        }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Joining_The_Same_Party_Again_While_It_Searches_Changes_Nothing(bool queued)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2);

        await StartLoading(party);

        if (queued)
        {
            await party.FinishLoading(FrameTimeout);

            await ChatTestProtocol.WaitUntil(() => party.Group.IsQueued, FrameTimeout);
        }

        await RequestJoin(party.Players[1], party);

        // The Game Client Leaves Its Group On A Failure Reply, So A Member Must Not Get One
        (ChatProtocol.TMMFailedToJoinReason Reason, long BytesAfterReason)? failure = await ChatTestProtocol.ReadMatchmakingFailure(party.Players[1].Stream, QuietPeriod);

        using (Assert.Multiple())
        {
            await Assert.That(failure).IsNull();
            await Assert.That(party.Group.IsQueued).IsEqualTo(queued);
            await Assert.That(party.Group.Members.All(member => member.IsReady)).IsTrue();
            await Assert.That(party.Group.Members.Select(member => member.Account.ID)).IsEquivalentTo(party.Players.Select(player => player.AccountID));
        }
    }

    [Test]
    public async Task A_Refused_Player_Has_Left_Its_Previous_Party()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2);
        using ConnectedParty previousParty = await ConnectedParty.Seed(host, memberCount: 2);

        await StartLoading(party);

        await RequestJoin(previousParty.Players[1], party);

        (ChatProtocol.TMMFailedToJoinReason Reason, long BytesAfterReason)? failure = await ChatTestProtocol.ReadMatchmakingFailure(previousParty.Players[1].Stream, FrameTimeout);

        // The Game Client Leaves Its Own Group On The Failure Reply Without Telling The Chat Server, So The Party Must Not Keep A Member Whose Game Client Has Left
        using (Assert.Multiple())
        {
            await Assert.That(failure?.Reason).IsEqualTo(ChatProtocol.TMMFailedToJoinReason.TMMFTJR_ALREADY_QUEUED);
            await Assert.That(previousParty.Group.Members.Select(member => member.Account.ID)).IsEquivalentTo([previousParty.Players[0].AccountID]);
            await Assert.That(MatchmakingService.GetMatchmakingGroup(previousParty.Players[1].AccountID)).IsNull();
        }
    }

    /// <summary>
    ///     How the search of a party ends, after which the party can be joined again.
    /// </summary>
    public enum SearchEnding
    {
        MemberLeftWhileLoading,
        MemberJoinedGameWhileLoading,
        QueueLeft,
        MatchStarted,
        MatchEnded,
        MatchAborted
    }

    /// <summary>
    ///     Starts the party's search, and returns once the party is loading.
    /// </summary>
    private static async Task StartLoading(ConnectedParty party)
    {
        await party.StartSearch();

        if (await ChatTestProtocol.WaitUntil(() => party.Group.Members.All(member => member.IsReady), FrameTimeout) is false)
            throw new InvalidOperationException(@$"The Party Of Account ""{party.Players[0].AccountName}"" Did Not Start To Load Within The Timeout");
    }

    /// <summary>
    ///     Creates a database context for the host's database, which runs the given action once, right after its first read and before the code under test gets the result.
    /// </summary>
    private static MerrickContext CreateDatabaseContext(ChatServerHost host, Func<Task> afterFirstRead)
        => new (new DbContextOptionsBuilder<MerrickContext>().UseSqlServer(host.DatabaseConnectionString).AddInterceptors(new FirstReadInterceptor(afterFirstRead)).Options);

    /// <summary>
    ///     Accepts the invite of the party's leader, as the player's game client does.
    /// </summary>
    private static async Task RequestJoin(ConnectedPlayer player, ConnectedParty party)
        => await ChatTestProtocol.WriteFrame(player.Stream, ChatTestProtocol.BuildGroupJoin(party.Players[0].AccountName));

    private static bool IsMember(ConnectedParty party, ConnectedPlayer player)
        => party.Group.Members.Any(member => member.Account.ID == player.AccountID);

    /// <summary>
    ///     Reads the player's frames until it is refused or ordered to load, and returns their commands from the first which says that a player joined the group, or only the last when none does.
    /// </summary>
    private static async Task<List<ushort>> ReadJoinAnswer(ConnectedPlayer player)
    {
        List<ushort> commands = [];

        using CancellationTokenSource cancellation = new (FrameTimeout);

        try
        {
            while (true)
            {
                ChatBuffer frame = new (await ChatTestProtocol.ReadFramePayload(player.Stream, cancellation.Token));

                ushort command = BitConverter.ToUInt16(frame.ReadCommandBytes(), 0);

                // Leaving The Player's Previous Group Updates That Group, So Only The Update About Joining Counts
                if (command is ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_UPDATE && (ChatProtocol.TMMUpdateType) frame.ReadInt8() is ChatProtocol.TMMUpdateType.TMM_PLAYER_JOINED_GROUP)
                    commands.Add(command);

                if (command is ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_FAILED_TO_JOIN or ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_START_LOADING)
                {
                    commands.Add(command);

                    return commands;
                }
            }
        }

        catch (OperationCanceledException) { return commands; }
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

/// <summary>
///     Runs an action once, right after the first read of a database context and before its result is returned.
/// </summary>
file sealed class FirstReadInterceptor(Func<Task> action) : DbCommandInterceptor
{
    private int Run;

    public override async ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref Run, 1) is 0)
            await action();

        return result;
    }
}
