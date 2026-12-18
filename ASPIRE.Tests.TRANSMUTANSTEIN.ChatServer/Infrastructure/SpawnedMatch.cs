namespace ASPIRE.Tests.TRANSMUTANSTEIN.ChatServer.Infrastructure;

/// <summary>
///     A match which the match broker spawned for a queued <see cref="ConnectedParty"/> on a match server of its own, which is connected to the chat server and reports what the test makes it report.
///     Disposing it removes the match and the match server, because the active matches registry and the distributed cache are shared by every chat server host of the test run.
/// </summary>
internal sealed class SpawnedMatch(ChatServerHost host, MatchmakingMatch match, int serverID, int hostAccountID, string hostAccountName, string sessionCookie, TcpClient matchServer) : IAsyncDisposable
{
    /// <summary>
    ///     How long an answer of the chat server is awaited, which covers a whole cycle of the match broker.
    /// </summary>
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    public MatchmakingMatch Match { get; } = match;

    private TcpClient MatchServer { get; set; } = matchServer;

    /// <summary>
    ///     Queues the party, and returns once the broker has spawned its match, which the match server has not announced yet.
    /// </summary>
    public static async Task<SpawnedMatch> Spawn(ChatServerHost host, ConnectedParty party)
    {
        (int hostAccountID, string hostAccountName) = await ChatTestData.SeedAccount(host.Services, AccountType.ServerHost);

        int serverID = ChatTestData.NextSeededServerID();
        string cookie = Guid.CreateVersion7().ToString();

        await ChatTestData.SeedMatchServer(host.Services, serverID, hostAccountID, hostAccountName, cookie);

        TcpClient matchServer = await host.ConnectAndAuthenticateMatchServerAsync(serverID, cookie);

        // The Broker Only Picks A Match Server Which Has Reported Being Idle Lately
        await ChatTestProtocol.WriteFrame(matchServer.GetStream(), ChatTestProtocol.BuildServerStatus(serverID, ChatProtocol.ServerStatus.SERVER_STATUS_IDLE, "IDLE"));

        await ChatTestProtocol.WaitUntil(() => Context.MatchServerChatSessions.TryGetValue(serverID, out MatchServerChatSession? session) && session.Metadata.Name is "IDLE", Timeout);

        foreach (MatchmakingGroupMember member in party.Group.Members)
        {
            member.IsReady = true;
            member.LoadingPercent = 100;
        }

        party.Group.QueueStartTime = DateTimeOffset.UtcNow;

        MatchmakingMatch? match = null;

        await ChatTestProtocol.WaitUntil(() => (match = MatchmakingService.ActiveMatches.Values.SingleOrDefault(activeMatch => activeMatch.AssignedServerID == serverID && activeMatch.State is MatchmakingMatchState.WaitingForPlayers)) is not null, Timeout);

        return new SpawnedMatch(host, match ?? throw new InvalidOperationException("The Match Was Not Spawned Within The Timeout"), serverID, hostAccountID, hostAccountName, cookie, matchServer);
    }

    /// <summary>
    ///     Connects the match server to the chat server again, and returns once the chat server has accepted it, while the earlier connection is still open, as when it broke without the chat server noticing.
    /// </summary>
    public async Task Reconnect()
    {
        TcpClient earlierConnection = MatchServer;

        MatchServer = await host.ConnectAndAuthenticateMatchServerAsync(serverID, sessionCookie);

        earlierConnection.Dispose();
    }

    /// <summary>
    ///     Registers the running match server with a new session cookie while it stays connected, as it does after every match.
    /// </summary>
    public async Task RenewRegistration()
        => await ChatTestData.SeedMatchServer(host.Services, serverID, hostAccountID, hostAccountName, Guid.CreateVersion7().ToString());

    /// <summary>
    ///     Tells the chat server that the match server disconnects, as it does before it connects again and when it exits in an orderly way.
    /// </summary>
    public async Task Disconnect()
        => await ChatTestProtocol.WriteFrame(MatchServer.GetStream(), ChatTestProtocol.BuildServerDisconnect());

    /// <summary>
    ///     Closes the match server's connection to the chat server without a word, as the end of its process does.
    /// </summary>
    public void DropConnection()
        => MatchServer.Dispose();

    /// <summary>
    ///     Reports that the match server was terminated for good.
    /// </summary>
    public async Task ReportKilled()
        => await ChatTestProtocol.WriteFrame(MatchServer.GetStream(), ChatTestProtocol.BuildServerStatus(serverID, ChatProtocol.ServerStatus.SERVER_STATUS_KILLED, "KILLED"));

    /// <summary>
    ///     Starts the match, as its match server does once it has set the match up, and returns once every given player has been sent to it.
    /// </summary>
    public async Task Announce(params IReadOnlyList<ConnectedPlayer> players)
    {
        await ChatTestProtocol.WriteFrame(MatchServer.GetStream(), ChatTestProtocol.BuildAnnounceMatch(Match.CorrelationID, Random.Shared.Next(1_000_000, int.MaxValue)));

        foreach (ConnectedPlayer player in players)
            if (await ChatTestProtocol.ReadAutoMatchConnect(player.Stream, Timeout) is null)
                throw new InvalidOperationException(@$"Account ""{player.AccountName}"" Was Not Sent To The Match Within The Timeout");
    }

    /// <summary>
    ///     Ends the match, as its match server does when it resets, or when it <paramref name="failed"/> to start the match, and returns once the chat server has handled it in full.
    /// </summary>
    public async Task End(bool failed = false)
        => await Report(ChatTestProtocol.BuildAbandonMatch(failed));

    /// <summary>
    ///     Aborts the match, or another match which the match server names, as its match server does when a player does not arrive, and returns once the chat server has handled it in full.
    /// </summary>
    public async Task Abort(int? otherMatchupID = null)
        => await Report(ChatTestProtocol.BuildMatchAborted(otherMatchupID ?? Match.CorrelationID));

    /// <summary>
    ///     Refuses the match, or another match which the match server names, as its match server does when it was given one while it was not idle, and returns once the chat server has handled it in full.
    /// </summary>
    public async Task Refuse(int? otherCorrelationID = null)
        => await Report(ChatTestProtocol.BuildMatchServerNotIdle(Match.ArrangedMatchType, otherCorrelationID ?? Match.CorrelationID, groupIDs: [1, 2]));

    private async Task Report(ChatBuffer end)
    {
        // A Match Server's Commands Are Handled In Order, So The Rename In The Status Which Follows Is Only Seen Once The End Has Been Handled
        await ChatTestProtocol.WriteFrame(MatchServer.GetStream(), end);
        await ChatTestProtocol.WriteFrame(MatchServer.GetStream(), ChatTestProtocol.BuildServerStatus(serverID, ChatProtocol.ServerStatus.SERVER_STATUS_ACTIVE, "ENDED"));

        if (await ChatTestProtocol.WaitUntil(() => Context.MatchServerChatSessions.TryGetValue(serverID, out MatchServerChatSession? session) && session.Metadata.Name is "ENDED", Timeout) is false)
            throw new InvalidOperationException("The End Of The Match Was Not Handled Within The Timeout");
    }

    public async ValueTask DisposeAsync()
    {
        MatchmakingService.ActiveMatches.TryRemove(Match.GUID, out _);

        await host.Services.GetRequiredService<IDatabase>().RemoveMatchServerByID(serverID);

        MatchServer.Dispose();
    }
}
