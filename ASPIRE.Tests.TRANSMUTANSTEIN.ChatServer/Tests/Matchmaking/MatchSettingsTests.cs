namespace ASPIRE.Tests.TRANSMUTANSTEIN.ChatServer.Tests.Matchmaking;

/// <summary>
///     Tests for the settings with which a match server is ordered to create a match, which decide the rules of the match.
/// </summary>
[NotInParallel(nameof(ChatServerHost))]
public sealed class MatchSettingsTests(ServiceContainerContext containerContext)
{
    /// <summary>
    ///     How long the match server may take to be ready, and the order to arrive.
    /// </summary>
    private static readonly TimeSpan FrameTimeout = TimeSpan.FromSeconds(10);

    [Test]
    [Arguments(ChatProtocol.TMMGameType.TMM_GAME_TYPE_CAMPAIGN_NORMAL, false)]
    [Arguments(ChatProtocol.TMMGameType.TMM_GAME_TYPE_CAMPAIGN_CASUAL, true)]
    public async Task Only_A_Casual_Match_Is_Ordered_With_The_Casual_Rules(ChatProtocol.TMMGameType gameType, bool isCasual)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using ConnectedParty party = await ConnectedParty.Seed(host, memberCount: 1);
        using ConnectedParty opponents = await ConnectedParty.Seed(host, memberCount: 1);

        IDatabase distributedCacheStore = host.Services.GetRequiredService<IDatabase>();

        (int hostAccountID, string hostAccountName) = await ChatTestData.SeedAccount(host.Services, AccountType.ServerHost);

        int serverID = ChatTestData.NextSeededServerID();
        string cookie = Guid.CreateVersion7().ToString();

        await ChatTestData.SeedMatchServer(host.Services, serverID, hostAccountID, hostAccountName, cookie);

        using TcpClient matchServer = await host.ConnectAndAuthenticateMatchServerAsync(serverID, cookie);

        // A Match Is Only Given To A Match Server Which Has Reported Being Idle Lately
        await ChatTestProtocol.WriteFrame(matchServer.GetStream(), ChatTestProtocol.BuildServerStatus(serverID, ChatProtocol.ServerStatus.SERVER_STATUS_IDLE, "IDLE"));
        await ChatTestProtocol.WaitUntil(async () => await distributedCacheStore.GetMatchServerByID(serverID) is { Status: ChatProtocol.ServerStatus.SERVER_STATUS_IDLE }, FrameTimeout);

        MatchmakingMatch match = MatchmakingMatch.FromTeams(MatchmakingTeam.FromGroups([party.Group], teamSize: 1), MatchmakingTeam.FromGroups([opponents.Group], teamSize: 1));

        match.GameType = gameType;
        match.SelectedMap = party.Group.Information.MapName;
        match.SelectedMode = party.Group.Information.GameModes.First();

        foreach (MatchmakingGroup group in match.GetAllGroups())
            group.QueueStartTime = DateTimeOffset.UtcNow;

        try
        {
            await Assert.That(await host.Services.GetServices<IHostedService>().OfType<MatchmakingService>().Single().TrySpawnMatch(match)).IsTrue();

            ChatBuffer? order = await ChatTestProtocol.ReadUntilCommand(matchServer.GetStream(), ChatProtocol.ChatServerToGameServer.NET_CHAT_GS_CREATE_MATCH, FrameTimeout);

            await Assert.That(order).IsNotNull();

            if (order is null)
                return;

            order.ReadInt8();   // Match Type
            order.ReadInt32();  // Correlation ID
            order.ReadInt32();  // Unknown
            order.ReadInt32();  // Password
            order.ReadString(); // Match Name Prefix

            string[] settings = order.ReadString().Split(' ');

            using (Assert.Multiple())
            {
                await Assert.That(settings).Contains($"map:{match.SelectedMap}");
                await Assert.That(settings.Contains("casual:true")).IsEqualTo(isCasual);
            }
        }

        finally
        {
            MatchmakingService.ActiveMatches.TryRemove(match.GUID, out _);

            await distributedCacheStore.RemoveMatchServerByID(serverID);
        }
    }
}
