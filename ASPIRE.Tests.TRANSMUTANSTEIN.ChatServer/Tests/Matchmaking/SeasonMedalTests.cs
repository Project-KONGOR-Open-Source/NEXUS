namespace ASPIRE.Tests.TRANSMUTANSTEIN.ChatServer.Tests.Matchmaking;

/// <summary>
///     Tests for the season medals and the leaderboard positions which the chat server sends with a player's season statistics and with every full update of a matchmaking group.
///     A medal belongs to the normal or the casual season and needs its placement matches, so the rating of another game type, which has no placement matches, never gives one.
/// </summary>
[NotInParallel(nameof(ChatServerHost))]
public sealed class SeasonMedalTests(ServiceContainerContext containerContext)
{
    private const string RemoteIP = "127.0.0.1";

    private const string CompletedPlacementMatches = "110101";

    private static readonly TimeSpan FrameTimeout = TimeSpan.FromSeconds(10);

    [Test]
    public async Task The_Season_Statistics_Carry_The_Medal_Of_A_Placed_Player_And_None_Before_The_Placement()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        (_, int accountID, string accountName, string cookie) = await ChatTestData.SeedPlayer(host);

        await SetStatistics(host, accountID, AccountStatisticsType.Matchmaking, 1500, CompletedPlacementMatches);
        await SetStatistics(host, accountID, AccountStatisticsType.MatchmakingCasual, 1500, "11");

        (Rank normalMedal, Rank casualMedal, _, _) = await RequestSeasonStatistics(host, accountID, accountName, cookie);

        using (Assert.Multiple())
        {
            await Assert.That(normalMedal).IsEqualTo(Rank.SILVER_3);
            await Assert.That(casualMedal).IsEqualTo(Rank.NO_MEDAL);
        }
    }

    [Test]
    public async Task A_Group_Update_Carries_The_Medals_Of_A_Placed_Player()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        (_, int accountID, string accountName, string cookie) = await ChatTestData.SeedPlayer(host);

        await SetStatistics(host, accountID, AccountStatisticsType.Matchmaking, 1500, CompletedPlacementMatches);
        await SetStatistics(host, accountID, AccountStatisticsType.MatchmakingCasual, 1600, CompletedPlacementMatches);

        (Rank? normalMedal, Rank? casualMedal) = await CreateGroup(host, accountID, accountName, cookie, ChatProtocol.TMMGameType.TMM_GAME_TYPE_CAMPAIGN_NORMAL, "caldavar");

        using (Assert.Multiple())
        {
            await Assert.That(normalMedal).IsEqualTo(Rank.SILVER_3);
            await Assert.That(casualMedal).IsEqualTo(Rank.GOLD_4);
        }
    }

    [Test]
    public async Task A_Player_Without_Season_Statistics_Has_No_Medal_In_The_Season_Statistics()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        (_, int accountID, string accountName, string cookie) = await ChatTestData.SeedPlayer(host);

        await RemoveStatistics(host, accountID);

        (Rank normalMedal, Rank casualMedal, _, _) = await RequestSeasonStatistics(host, accountID, accountName, cookie);

        using (Assert.Multiple())
        {
            await Assert.That(normalMedal).IsEqualTo(Rank.NO_MEDAL);
            await Assert.That(casualMedal).IsEqualTo(Rank.NO_MEDAL);
        }
    }

    [Test]
    public async Task A_Player_Without_Season_Statistics_Has_No_Medal_In_A_Group()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        (_, int accountID, string accountName, string cookie) = await ChatTestData.SeedPlayer(host);

        await RemoveStatistics(host, accountID);

        (Rank? normalMedal, Rank? casualMedal) = await CreateGroup(host, accountID, accountName, cookie, ChatProtocol.TMMGameType.TMM_GAME_TYPE_CAMPAIGN_NORMAL, "caldavar");

        using (Assert.Multiple())
        {
            await Assert.That(normalMedal).IsEqualTo(Rank.NO_MEDAL);
            await Assert.That(casualMedal).IsEqualTo(Rank.NO_MEDAL);
        }
    }

    [Test]
    public async Task A_Player_Who_Was_Not_Placed_Has_No_Medal_In_A_MidWars_Group()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        (_, int accountID, string accountName, string cookie) = await ChatTestData.SeedPlayer(host);

        (Rank? normalMedal, Rank? casualMedal) = await CreateGroup(host, accountID, accountName, cookie, ChatProtocol.TMMGameType.TMM_GAME_TYPE_MIDWARS, "midwars");

        using (Assert.Multiple())
        {
            await Assert.That(normalMedal).IsEqualTo(Rank.NO_MEDAL);
            await Assert.That(casualMedal).IsEqualTo(Rank.NO_MEDAL);
        }
    }

    [Test]
    [Arguments(1000.0)]
    [Arguments(2000.0)]
    public async Task A_Placed_Player_Keeps_The_Season_Medals_In_A_MidWars_Group_Whatever_The_MidWars_Rating_Is(double midWarsRating)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        (_, int accountID, string accountName, string cookie) = await ChatTestData.SeedPlayer(host);

        await SetStatistics(host, accountID, AccountStatisticsType.Matchmaking, 1500, CompletedPlacementMatches);
        await SetStatistics(host, accountID, AccountStatisticsType.MatchmakingCasual, 1600, CompletedPlacementMatches);
        await SetStatistics(host, accountID, AccountStatisticsType.MidWars, midWarsRating, placementMatchesData: null);

        (Rank? normalMedal, Rank? casualMedal) = await CreateGroup(host, accountID, accountName, cookie, ChatProtocol.TMMGameType.TMM_GAME_TYPE_MIDWARS, "midwars");

        using (Assert.Multiple())
        {
            await Assert.That(normalMedal).IsEqualTo(Rank.SILVER_3);
            await Assert.That(casualMedal).IsEqualTo(Rank.GOLD_4);
        }
    }

    [Test]
    public async Task A_Party_Is_Shown_The_Current_Medals_Of_Its_Members_When_It_Queues()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2);

        // The Member Gets The Medal While The Party Stays As It Is, As In A Match Which The Party Plays Together
        await SetStatistics(host, party.Players[1].AccountID, AccountStatisticsType.Matchmaking, 1500, CompletedPlacementMatches);

        await party.StartSearch();
        await party.FinishLoading(FrameTimeout);

        foreach (ConnectedPlayer player in party.Players)
        {
            List<(ushort Command, ChatBuffer Frame)> frames = await ChatTestProtocol.ReadCommandsUntil(player.Stream, ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_JOIN_QUEUE, FrameTimeout);

            List<(string? AccountName, Rank? NormalMedal, Rank? CasualMedal, int? NormalLeaderboardPosition, int? CasualLeaderboardPosition, bool IsReady)> members = ChatTestProtocol.ParseGroupUpdateMembers(frames.Last(frame => frame.Command is ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_UPDATE).Frame);

            using (Assert.Multiple())
            {
                await Assert.That(frames[^1].Command).IsEqualTo(ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_JOIN_QUEUE);
                await Assert.That(members.Select(member => member.NormalMedal)).IsEquivalentTo(new Rank?[] { Rank.NO_MEDAL, Rank.SILVER_3 });

                // The Game Client Shows Its Loading Screen While Every Member Is Ready, So The Update Must Not Unready Anybody
                await Assert.That(members.All(member => member.IsReady)).IsTrue();
            }
        }
    }

    [Test]
    public async Task The_Season_Statistics_Carry_The_Leaderboard_Position_Not_The_Matches_Played()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        (_, int accountID, string accountName, string cookie) = await ChatTestData.SeedPlayer(host);
        (int higherAccountID, _) = await ChatTestData.SeedAccount(host.Services, AccountType.Normal);

        await SetStatistics(host, higherAccountID, AccountStatisticsType.Matchmaking, 2000, CompletedPlacementMatches);
        await SetStatistics(host, accountID, AccountStatisticsType.Matchmaking, 1960, CompletedPlacementMatches, matchesPlayed: 40);
        await SetStatistics(host, accountID, AccountStatisticsType.MatchmakingCasual, 2000, "11", matchesPlayed: 2);

        (_, _, int normalLeaderboardPosition, int casualLeaderboardPosition) = await RequestSeasonStatistics(host, accountID, accountName, cookie);

        using (Assert.Multiple())
        {
            await Assert.That(normalLeaderboardPosition).IsEqualTo(2);

            // A Player Without A Position Gets The Original Chat Server's Default
            await Assert.That(casualLeaderboardPosition).IsEqualTo(-1);
        }
    }

    [Test]
    public async Task A_Group_Update_Carries_The_Leaderboard_Position_Of_Each_Member()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 2);

        await SetStatistics(host, party.Players[0].AccountID, AccountStatisticsType.Matchmaking, 2000, CompletedPlacementMatches);
        await SetStatistics(host, party.Players[0].AccountID, AccountStatisticsType.MatchmakingCasual, 2100, "11010");
        await SetStatistics(host, party.Players[1].AccountID, AccountStatisticsType.Matchmaking, 1960, CompletedPlacementMatches);
        await SetStatistics(host, party.Players[1].AccountID, AccountStatisticsType.MatchmakingCasual, 1990, CompletedPlacementMatches);

        await party.StartSearch();
        await party.FinishLoading(FrameTimeout);

        foreach (ConnectedPlayer player in party.Players)
        {
            List<(ushort Command, ChatBuffer Frame)> frames = await ChatTestProtocol.ReadCommandsUntil(player.Stream, ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_JOIN_QUEUE, FrameTimeout);

            List<(string? AccountName, Rank? NormalMedal, Rank? CasualMedal, int? NormalLeaderboardPosition, int? CasualLeaderboardPosition, bool IsReady)> members = ChatTestProtocol.ParseGroupUpdateMembers(frames.Last(frame => frame.Command is ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_UPDATE).Frame);

            // The First Member Is Rated Immortal In The Casual Season But Has Not Completed Their Placement Matches, So They Have No Casual Position And Are Not Counted Above The Second Member
            await Assert.That(members.Select(member => (member.NormalLeaderboardPosition, member.CasualLeaderboardPosition))).IsEquivalentTo(new (int?, int?)[] { (1, -1), (2, 1) });
        }
    }

    private static async Task SetStatistics(ChatServerHost host, int accountID, AccountStatisticsType type, double skillRating, string? placementMatchesData, int matchesPlayed = 0)
    {
        await using AsyncServiceScope scope = host.Services.CreateAsyncScope();

        MerrickContext databaseContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

        AccountStatistics statistics = await databaseContext.AccountStatistics.SingleAsync(statistics => statistics.AccountID == accountID && statistics.Type == type);

        statistics.SkillRating = skillRating;
        statistics.PlacementMatchesData = placementMatchesData;
        statistics.MatchesPlayed = matchesPlayed;

        await databaseContext.SaveChangesAsync();
    }

    private static async Task RemoveStatistics(ChatServerHost host, int accountID)
    {
        await using AsyncServiceScope scope = host.Services.CreateAsyncScope();

        MerrickContext databaseContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

        await databaseContext.AccountStatistics.Where(statistics => statistics.AccountID == accountID).ExecuteDeleteAsync();
    }

    /// <summary>
    ///     Connects the player, requests their season statistics, and returns the medals and the leaderboard positions which the answer carries.
    /// </summary>
    private static async Task<(Rank NormalMedal, Rank CasualMedal, int NormalLeaderboardPosition, int CasualLeaderboardPosition)> RequestSeasonStatistics(ChatServerHost host, int accountID, string accountName, string cookie)
    {
        using TcpClient client = await host.ConnectAndAuthenticateClientAsync(accountID, accountName, cookie, RemoteIP);

        await ChatTestProtocol.WriteFrame(client.GetStream(), ChatTestProtocol.BuildSeasonStatisticsRequest());

        ChatBuffer response = await ChatTestProtocol.ReadUntilCommand(client.GetStream(), ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_CAMPAIGN_STATS, FrameTimeout)
            ?? throw new InvalidOperationException("The Season Statistics Did Not Arrive Within The Timeout");

        (Rank normalMedal, int normalLeaderboardPosition) = ReadSeasonStatistics(response);
        (Rank casualMedal, int casualLeaderboardPosition) = ReadSeasonStatistics(response);

        return (normalMedal, casualMedal, normalLeaderboardPosition, casualLeaderboardPosition);
    }

    /// <summary>
    ///     Connects the player, creates a group of the given game type, and returns the medals which the update about the new group carries for its only member.
    /// </summary>
    private static async Task<(Rank? NormalMedal, Rank? CasualMedal)> CreateGroup(ChatServerHost host, int accountID, string accountName, string cookie, ChatProtocol.TMMGameType gameType, string mapName)
    {
        using TcpClient client = await host.ConnectAndAuthenticateClientAsync(accountID, accountName, cookie, RemoteIP);

        try
        {
            await ChatTestProtocol.WriteFrame(client.GetStream(), ChatTestProtocol.BuildGroupCreate(ChatProtocol.TMMType.TMM_TYPE_PVP, gameType, mapName));

            ChatBuffer update = await ChatTestProtocol.ReadUntilCommand(client.GetStream(), ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_UPDATE, FrameTimeout)
                ?? throw new InvalidOperationException("The Group Was Not Created Within The Timeout");

            (_, Rank? normalMedal, Rank? casualMedal, _, _, _) = ChatTestProtocol.ParseGroupUpdateMembers(update).Single();

            return (normalMedal, casualMedal);
        }

        finally
        {
            MatchmakingService.GetMatchmakingGroup(accountID)?.RemoveMember(accountID);
        }
    }

    /// <summary>
    ///     Reads the medal and the leaderboard position of one season, and moves on to the next one, in the order in which the game client reads them ("CChatManager::HandleRankedPlayInfo").
    /// </summary>
    private static (Rank Medal, int LeaderboardPosition) ReadSeasonStatistics(ChatBuffer response)
    {
        response.ReadFloat32(); // Rating

        Rank medal = (Rank) response.ReadInt32();

        response.ReadInt32();  // Wins
        response.ReadInt32();  // Losses
        response.ReadInt32();  // Win Streak

        int leaderboardPosition = response.ReadInt32();

        response.ReadInt32();  // Placement Matches Played
        response.ReadString(); // Placement Status

        return (medal, leaderboardPosition);
    }
}
