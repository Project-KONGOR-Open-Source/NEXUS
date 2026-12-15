namespace TRANSMUTANSTEIN.ChatServer.CommandProcessors.MatchState;

/// <summary>
///     Handles a match server's refusal of a match which it was given while it was not idle, as when a player has connected to it to host a public game since it last reported its status.
///     The match is not given to another match server, so its players are told that the match server could not be joined, and can queue again.
/// </summary>
[ChatCommand(ChatProtocol.GameServerToChatServer.NET_CHAT_GS_NOT_IDLE)]
public class MatchServerNotIdle : ISynchronousCommandProcessor<MatchServerChatSession>
{
    public void Process(MatchServerChatSession session, ChatBuffer buffer)
    {
        MatchServerNotIdleRequestData requestData = new (buffer);

        Log.Warning(@"Match Server ID ""{MatchServerID}"" Refused The Match With Correlation ID {CorrelationID}, Because It Is Not Idle: ArrangedMatchType={ArrangedMatchType}, GroupCount={GroupCount}",
            session.Metadata.ServerID, requestData.CorrelationID, requestData.ArrangedMatchType, requestData.GroupIDs.Count);

        MatchmakingService.CleanUpMatchesForServer(session.Metadata.ServerID, requestData.CorrelationID);
    }
}

file class MatchServerNotIdleRequestData
{
    public byte[] CommandBytes { get; init; }

    /// <summary>
    ///     The arranged match type that was sent to the match server in the create match request.
    /// </summary>
    public MatchType ArrangedMatchType { get; init; }

    /// <summary>
    ///     The correlation ID that was sent to the match server in the create match request.
    /// </summary>
    public int CorrelationID { get; init; }

    /// <summary>
    ///     The challenge (password) for the match.
    /// </summary>
    public int Challenge { get; init; }

    /// <summary>
    ///     The IDs of the groups in the match, as they were sent to the match server in the create match request.
    /// </summary>
    public List<int> GroupIDs { get; init; } = [];

    public MatchServerNotIdleRequestData(ChatBuffer buffer)
    {
        CommandBytes = buffer.ReadCommandBytes();
        ArrangedMatchType = (MatchType) buffer.ReadInt8();
        CorrelationID = buffer.ReadInt32();
        Challenge = buffer.ReadInt32();

        int groupCount = buffer.ReadInt32();

        for (int index = 0; index < groupCount; index++)
            GroupIDs.Add(buffer.ReadInt32());
    }
}
