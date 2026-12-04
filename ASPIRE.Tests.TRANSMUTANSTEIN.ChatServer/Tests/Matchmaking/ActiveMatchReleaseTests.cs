namespace ASPIRE.Tests.TRANSMUTANSTEIN.ChatServer.Tests.Matchmaking;

/// <summary>
///     Tests for releasing a match from the active matches registry when its match server reports that it has reset although its abandonment never arrived, as when the match server's process was killed mid-match and then respawned, so that matchmaking selects the match server again.
///     Every test removes its match from the registry and its match server from the distributed cache, because both are shared by every chat server host of the test run.
/// </summary>
[NotInParallel(nameof(ChatServerHost))]
public sealed class ActiveMatchReleaseTests(ServiceContainerContext containerContext)
{
    [Test]
    [Arguments(ChatProtocol.ServerStatus.SERVER_STATUS_IDLE)]
    [Arguments(ChatProtocol.ServerStatus.SERVER_STATUS_SLEEPING)]
    public async Task A_Match_Server_Reporting_That_It_Has_Reset_Releases_The_Match_It_Announced(ChatProtocol.ServerStatus status)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        (int serverID, TcpClient matchServer) = await SeedConnectedMatchServer(host);

        MatchmakingMatch match = BuildMatchOnServer(serverID, MatchmakingMatchState.ServerAllocated);

        try
        {
            MatchmakingService.ActiveMatches.TryAdd(match.GUID, match);

            await ChatTestProtocol.WriteFrame(matchServer.GetStream(), ChatTestProtocol.BuildServerStatus(serverID, status, "RESET"));

            bool released = await ChatTestProtocol.WaitUntil(() => MatchmakingService.ActiveMatches.ContainsKey(match.GUID) is false, TimeSpan.FromSeconds(10));

            await Assert.That(released).IsTrue();
        }

        finally
        {
            await RemoveMatchAndMatchServer(host, match, serverID, matchServer);
        }
    }

    [Test]
    public async Task A_Match_Server_Reporting_Active_Keeps_The_Match_It_Announced()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        (int serverID, TcpClient matchServer) = await SeedConnectedMatchServer(host);

        MatchmakingMatch match = BuildMatchOnServer(serverID, MatchmakingMatchState.ServerAllocated);

        try
        {
            MatchmakingService.ActiveMatches.TryAdd(match.GUID, match);

            bool processed = await SendStatusThenSentinel(matchServer, serverID, ChatProtocol.ServerStatus.SERVER_STATUS_ACTIVE);

            await Assert.That(processed).IsTrue();
            await Assert.That(MatchmakingService.ActiveMatches.ContainsKey(match.GUID)).IsTrue();
        }

        finally
        {
            await RemoveMatchAndMatchServer(host, match, serverID, matchServer);
        }
    }

    [Test]
    [Arguments(MatchmakingMatchState.ServerAllocating)]
    [Arguments(MatchmakingMatchState.WaitingForPlayers)]
    public async Task A_Match_Server_Reporting_Idle_Keeps_The_Match_It_Has_Not_Announced_Yet(MatchmakingMatchState state)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        (int serverID, TcpClient matchServer) = await SeedConnectedMatchServer(host);

        MatchmakingMatch match = BuildMatchOnServer(serverID, state);

        try
        {
            MatchmakingService.ActiveMatches.TryAdd(match.GUID, match);

            bool processed = await SendStatusThenSentinel(matchServer, serverID, ChatProtocol.ServerStatus.SERVER_STATUS_IDLE);

            await Assert.That(processed).IsTrue();
            await Assert.That(MatchmakingService.ActiveMatches.ContainsKey(match.GUID)).IsTrue();
        }

        finally
        {
            await RemoveMatchAndMatchServer(host, match, serverID, matchServer);
        }
    }

    /// <summary>
    ///     Seeds a match server and connects it to the chat server, returning its identifier and its connection.
    /// </summary>
    private static async Task<(int ServerID, TcpClient MatchServer)> SeedConnectedMatchServer(ChatServerHost host)
    {
        (int hostAccountID, string hostAccountName) = await ChatTestData.SeedAccount(host.Services, AccountType.ServerHost);

        int serverID = ChatTestData.NextSeededServerID();
        string cookie = Guid.CreateVersion7().ToString();

        await ChatTestData.SeedMatchServer(host.Services, serverID, hostAccountID, hostAccountName, cookie);

        return (serverID, await host.ConnectAndAuthenticateMatchServerAsync(serverID, cookie));
    }

    /// <summary>
    ///     Builds a one-versus-one match of two solo players, assigned to the given match server and in the given state.
    /// </summary>
    private static MatchmakingMatch BuildMatchOnServer(int serverID, MatchmakingMatchState state)
    {
        MatchmakingTeam legionTeam = MatchmakingTeam.FromGroups([MatchmakingTestBuilder.BuildSoloGroup(MatchmakingTestBuilder.BaselineTMR)], teamSize: 1);
        MatchmakingTeam hellbourneTeam = MatchmakingTeam.FromGroups([MatchmakingTestBuilder.BuildSoloGroup(MatchmakingTestBuilder.BaselineTMR)], teamSize: 1);

        MatchmakingMatch match = MatchmakingMatch.FromTeams(legionTeam, hellbourneTeam);

        match.AssignedServerID = serverID;
        match.State = state;

        return match;
    }

    /// <summary>
    ///     Sends a status update with the given status, then a second one which renames the match server, returning whether the rename was seen in time.
    ///     A match server's commands are processed in order, so once the rename is seen, the first status update has been handled in full.
    /// </summary>
    private static async Task<bool> SendStatusThenSentinel(TcpClient matchServer, int serverID, ChatProtocol.ServerStatus status)
    {
        NetworkStream stream = matchServer.GetStream();

        await ChatTestProtocol.WriteFrame(stream, ChatTestProtocol.BuildServerStatus(serverID, status, "STATUS"));
        await ChatTestProtocol.WriteFrame(stream, ChatTestProtocol.BuildServerStatus(serverID, status, "SENTINEL"));

        return await ChatTestProtocol.WaitUntil(() => Context.MatchServerChatSessions.TryGetValue(serverID, out MatchServerChatSession? session) && session.Metadata.Name is "SENTINEL", TimeSpan.FromSeconds(10));
    }

    private static async Task RemoveMatchAndMatchServer(ChatServerHost host, MatchmakingMatch match, int serverID, TcpClient matchServer)
    {
        MatchmakingService.ActiveMatches.TryRemove(match.GUID, out _);

        await host.Services.GetRequiredService<IDatabase>().RemoveMatchServerByID(serverID);

        matchServer.Dispose();
    }
}
