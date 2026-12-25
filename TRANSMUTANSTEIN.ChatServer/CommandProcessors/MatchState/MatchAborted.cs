namespace TRANSMUTANSTEIN.ChatServer.CommandProcessors.MatchState;

/// <summary>
///     Handles match abortion from game servers.
///     This is sent only for arranged matches that were aborted (e.g. player left during loading, connection timeout).
/// </summary>
[ChatCommand(ChatProtocol.GameServerToChatServer.NET_CHAT_GS_MATCH_ABORTED)]
public class MatchAborted(IDatabase distributedCacheStore) : IAsynchronousCommandProcessor<MatchServerChatSession>
{
    public async Task Process(MatchServerChatSession session, ChatBuffer buffer)
    {
        MatchAbortedRequestData requestData = new (buffer);

        Log.Information(@"Arranged Match {MatchupID} Aborted On Server ID ""{MatchServerID}"": Reason={Reason}",
            requestData.MatchupID, session.Metadata.ServerID, requestData.Reason);

        // Make The Aborted Match's Groups Available To Queue Again And Drop The Match From The Active Matches Registry
        // The Match Server Sends This After The MatchAbandoned "Server Reset" Signal, Which Has Already Cleaned The Match Up, And After Its Idle Status, So It Can Have Been Given Its Next Match By Now, And Only The Match Which It Names Is Cleaned Up
        MatchmakingService.CleanUpMatchesForServer(session.Metadata.ServerID, requestData.MatchupID);

        // The Locks Are Those Of The Aborted Match Only, For The Same Reason
        await distributedCacheStore.RemoveMatchLocksForServer(session.Metadata.ServerID, matchLock => matchLock.CorrelationID == requestData.MatchupID);

        /*
            Match Information Is Not Removed From The Distributed Cache Here
            It Is Stored Under The Match ID, Which The Match Server Does Not Name, And A Leaver Report Which The Match Server Sends Again After A Reconnection Still Needs It
            It Expires Once The Match Server Has Started Its Next Match, Or Once Its Chat Connection Has Closed
        */

        // TODO: Apply Leaver Penalties (Not Yet Implemented)
        //
        // There Are Two Distinct Leaver Signals From The Game Server:
        //   1. This Match-Aborted "Reason" Field, Which Can Indicate That A Player Left During Loading Or Timed Out
        //   2. The Separate NET_CHAT_GS_REPORT_LEAVER (0x0518) Command, Which "ReportLeaver" Records As A Leave Counted In The Player's Statistics
        //
        // In The Original HoN Chat Server, NET_CHAT_GS_REPORT_LEAVER Bans The Reported Account From Team Matchmaking
        // NEXUS Has No Matchmaking Penalty Subsystem Yet, So Neither Signal Currently Results In A Penalty
        //
        // A Minimal Implementation Would:
        //   - Record A Per-Account Leaver Ban As A Distributed-Cache Entry With An Expiry (The Ban Duration And Any Escalation Is A Policy Decision)
        //   - Check For An Active Ban On The Matchmaking Group Queue-Join Path And Reject Or Hold The Affected Player
        //   - Record The Ban Where "ReportLeaver" Records The Leave
    }
}

file class MatchAbortedRequestData
{
    public byte[] CommandBytes { get; init; }

    /// <summary>
    ///     The matchup ID of the arranged match, which is the correlation ID that NEXUS sent to the match server in NET_CHAT_GS_CREATE_MATCH and the match server echoes back.
    ///     This is not the match ID, which the master server issues when the match server starts the match.
    /// </summary>
    public int MatchupID { get; init; }

    /// <summary>
    ///     The reason the match was aborted.
    /// </summary>
    public ChatProtocol.MatchAbortedReason Reason { get; init; }

    public MatchAbortedRequestData(ChatBuffer buffer)
    {
        CommandBytes = buffer.ReadCommandBytes();
        MatchupID = buffer.ReadInt32();
        Reason = (ChatProtocol.MatchAbortedReason) buffer.ReadInt8();
    }
}
