namespace ASPIRE.Tests.TRANSMUTANSTEIN.ChatServer.Tests.Services;

/// <summary>
///     Tests for the levels at which the command processors log failures, so that an entry which is logged as a bug is worth looking into.
///     The tests record the chat server's static logger, which the whole process shares, so they run in isolation from every other test.
/// </summary>
[NotInParallel]
public sealed class CommandLogLevelTests(ServiceContainerContext containerContext)
{
    private const int UnregisteredServerID = 1;

    // Stand-In Sessions Are Constructed Against The Services Of A Minimal Host, Which Supply The Host Environment That A Chat Session Requires
    private WebApplication StandInHost { get; } = WebApplication.CreateSlimBuilder().Build();

    [After(HookType.Test)]
    public async Task After_Each_Test()
    {
        Log.Initialise(new Serilog.LoggerConfiguration().CreateLogger());

        await StandInHost.DisposeAsync();
    }

    /// <summary>
    ///     The registration of a match server which shuts down can be gone before its last status arrives, which is an idle or sleeping one, whereas a status which names another match server, which comes before the handshake, or which comes from a match server that is in use, is a fault.
    /// </summary>
    [Test]
    [Arguments(UnregisteredServerID, ChatProtocol.ServerStatus.SERVER_STATUS_IDLE, LogEventLevel.Information)]
    [Arguments(UnregisteredServerID, ChatProtocol.ServerStatus.SERVER_STATUS_SLEEPING, LogEventLevel.Information)]
    [Arguments(UnregisteredServerID, ChatProtocol.ServerStatus.SERVER_STATUS_ACTIVE, LogEventLevel.Error)]
    [Arguments(UnregisteredServerID + 1, ChatProtocol.ServerStatus.SERVER_STATUS_IDLE, LogEventLevel.Error)]
    [Arguments(null, ChatProtocol.ServerStatus.SERVER_STATUS_IDLE, LogEventLevel.Error)]
    public async Task The_Status_Of_An_Unregistered_Match_Server_Is_A_Bug_Unless_It_Is_The_Unused_Match_Server_Of_The_Session(int? sessionServerID, ChatProtocol.ServerStatus status, LogEventLevel expectedLevel)
    {
        await containerContext.DistributedCache.StartAsync();

        await using ConnectionMultiplexer connectionMultiplexer = await ConnectionMultiplexer.ConnectAsync(containerContext.DistributedCache.ConnectionString);

        RecordingLogSink log = RecordingLogSink.Start();

        MatchServerChatSession session = CreateMatchServerSession(sessionServerID);

        await new ServerStatus(connectionMultiplexer.GetDatabase()).Process(session, ChatTestProtocol.BuildServerStatus(UnregisteredServerID, status, "STATUS"));

        (LogEventLevel level, string message) = log.Entries.Single();

        using (Assert.Multiple())
        {
            await Assert.That(level).IsEqualTo(expectedLevel);
            await Assert.That(message.StartsWith("[BUG]")).IsEqualTo(expectedLevel is LogEventLevel.Error);
            await Assert.That(message).Contains(@$"Match Server ID ""{UnregisteredServerID}""");
        }
    }

    /// <summary>
    ///     A match server reports the result of each of its attempts to get a match ID, and the reason is only known from the errors which it reports before it gives up.
    /// </summary>
    [Test]
    [Arguments(ChatProtocol.MatchIDResult.MIDR_SUCCESS, null)]
    [Arguments(ChatProtocol.MatchIDResult.MIDR_ERROR_SPAWN_REQUEST, LogEventLevel.Warning)]
    [Arguments(ChatProtocol.MatchIDResult.MIDR_ERROR_TIMEOUT, LogEventLevel.Warning)]
    [Arguments(ChatProtocol.MatchIDResult.MIDR_FAILED, LogEventLevel.Warning)]
    public async Task Every_Failure_To_Get_A_Match_ID_Is_Warned_About_With_Its_Result(ChatProtocol.MatchIDResult result, LogEventLevel? expectedLevel)
    {
        RecordingLogSink log = RecordingLogSink.Start();

        MatchServerChatSession session = CreateMatchServerSession(UnregisteredServerID);

        new MatchIDResult().Process(session, ChatTestProtocol.BuildMatchIDResult(result));

        using (Assert.Multiple())
        {
            await Assert.That(log.Entries.Select(entry => (LogEventLevel?) entry.Level).SingleOrDefault()).IsEqualTo(expectedLevel);
            await Assert.That(log.Entries.All(entry => entry.Message.Contains(@$"Match Server ID ""{UnregisteredServerID}""") && entry.Message.Contains($"{result}"))).IsTrue();
        }
    }

    /// <summary>
    ///     The game client's interface sends its delayed group update even when the player has left the group in the meantime.
    /// </summary>
    [Test]
    public async Task A_Group_Update_From_A_Player_Without_A_Group_Is_Not_Logged_As_A_Bug()
    {
        ClientChatSession session = MatchmakingTestBuilder.BuildSoloGroup(MatchmakingTestBuilder.BaselineTMR).Leader.Session;

        RecordingLogSink log = RecordingLogSink.Start();

        new ChangeGroupType().Process(session, ChatTestProtocol.BuildGroupTypeChange(ChatProtocol.TMMType.TMM_TYPE_PVP));
        new GameOptionUpdate().Process(session, ChatTestProtocol.BuildGameOptionUpdate());

        (LogEventLevel Level, string Message) expectedEntry = (LogEventLevel.Information, $"No Matchmaking Group Found For Account ID {session.Account.ID}");

        await Assert.That(log.Entries).IsEquivalentTo([expectedEntry, expectedEntry]);
    }

    /// <summary>
    ///     Creates a session of the given match server, or one whose match server has not sent its handshake yet when no server ID is given.
    /// </summary>
    private MatchServerChatSession CreateMatchServerSession(int? serverID)
    {
        MatchServerChatSession session = new (new DefaultConnectionContext(), StandInHost.Services);

        if (serverID is { } knownServerID)
            session.Metadata = new MatchServerChatSessionMetadata { ServerID = knownServerID, SessionCookie = string.Empty, ChatProtocolVersion = (int) ChatProtocol.CHAT_PROTOCOL_EXTERNAL_VERSION };

        return session;
    }
}
