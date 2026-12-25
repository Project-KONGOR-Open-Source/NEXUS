namespace ASPIRE.Tests.TRANSMUTANSTEIN.ChatServer.Infrastructure;

/// <summary>
///     A registered matchmaking group of authenticated players, whose first is the leader.
///     Disposing it removes every player from their group and closes their connections, because every chat server host shares the matchmaking group registry.
/// </summary>
internal sealed class ConnectedParty : IDisposable
{
    private const string RemoteIP = "127.0.0.1";

    public required MatchmakingGroup Group { get; init; }

    public required IReadOnlyList<ConnectedPlayer> Players { get; init; }

    /// <summary>
    ///     Connects the given number of new players, and registers them as a group in the state in which it waits for its leader to click Play: the leader is unready, every other member is ready, and nobody has loaded.
    ///     When <paramref name="playersAreInClans"/> is <see langword="true"/>, every player leads a clan of their own, which has to exist before they connect, because the handshake loads it.
    /// </summary>
    public static async Task<ConnectedParty> Seed(ChatServerHost host, int memberCount, ChatProtocol.TMMType groupType = ChatProtocol.TMMType.TMM_TYPE_PVP, bool playersAreInClans = false)
    {
        List<ConnectedPlayer> players = [];

        for (int index = 0; index < memberCount; index++)
        {
            (_, int accountID, string accountName, string cookie) = await ChatTestData.SeedPlayer(host);

            if (playersAreInClans)
                await ChatTestData.SeedClanMember(host.Services, accountID);

            players.Add(new ConnectedPlayer(accountID, accountName, await host.ConnectAndAuthenticateClientAsync(accountID, accountName, cookie, RemoteIP)));
        }

        MatchmakingGroupInformation information = groupType is ChatProtocol.TMMType.TMM_TYPE_COOP
            ? MatchmakingTestBuilder.CoopInformation()
            : MatchmakingTestBuilder.Information(gameType: ChatProtocol.TMMGameType.TMM_GAME_TYPE_CAMPAIGN_NORMAL);

        MatchmakingGroup group = MatchmakingTestBuilder.BuildGroup([.. players.Select(player => player.Session)], information);

        group.QueueStartTime = null;

        group.UnloadAndUnreadyMembers();

        MatchmakingService.Groups[players[0].AccountID] = group;

        return new ConnectedParty { Group = group, Players = players };
    }

    /// <summary>
    ///     Starts the party's search, as its leader's game client does when the leader clicks Play.
    /// </summary>
    public async Task StartSearch()
        => await ChatTestProtocol.WriteFrame(Players[0].Stream, ChatTestProtocol.BuildGroupPlayerReadyStatus(Group.Information.GameType));

    /// <summary>
    ///     Loads every player's matchmaking map, as their game clients do once they are ordered to.
    /// </summary>
    public async Task FinishLoading(TimeSpan timeout)
    {
        foreach (ConnectedPlayer player in Players)
            if (await ChatTestProtocol.ReadUntilCommand(player.Stream, ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_START_LOADING, timeout) is null)
                throw new InvalidOperationException(@$"Account ""{player.AccountName}"" Was Not Ordered To Load Within The Timeout");

        foreach (ConnectedPlayer player in Players)
            await ChatTestProtocol.WriteFrame(player.Stream, ChatTestProtocol.BuildGroupPlayerLoadingStatus(100));
    }

    public void Dispose()
    {
        foreach (ConnectedPlayer player in Players)
        {
            MatchmakingService.GetMatchmakingGroup(player.AccountID)?.RemoveMember(player.AccountID);

            player.Client.Dispose();
        }
    }
}

/// <summary>
///     An authenticated player of a <see cref="ConnectedParty"/>.
/// </summary>
internal sealed record ConnectedPlayer(int AccountID, string AccountName, TcpClient Client)
{
    public NetworkStream Stream => Client.GetStream();

    public ClientChatSession Session => Context.ClientChatSessions[AccountName];
}
