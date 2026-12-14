namespace TRANSMUTANSTEIN.ChatServer.CommandProcessors.MatchState;

/// <summary>
///     Handles the match server's report of a player whom it removed from its match with a leave.
///     The leave is recorded once per account and match, against the kind of match, and only for a match which the reporting match server hosted.
///     Every well-formed report is acknowledged once it is recorded, found recorded before, or refused, because the match server keeps each report, and sends it again after every reconnection, until it is acknowledged.
///     A report whose handling fails, as when the database cannot be reached, is not acknowledged, so that the match server sends it again after its next reconnection to the chat server.
/// </summary>
[ChatCommand(ChatProtocol.GameServerToChatServer.NET_CHAT_GS_REPORT_LEAVER)]
public class ReportLeaver(IDatabase distributedCacheStore, MerrickContext merrick) : IAsynchronousCommandProcessor<MatchServerChatSession>
{
    public async Task Process(MatchServerChatSession session, ChatBuffer buffer)
    {
        ReportLeaverRequestData requestData = new (buffer);

        await RecordLeave(session.Metadata.ServerID, requestData.AccountID, requestData.MatchID);

        ChatBuffer acknowledgement = new ();

        acknowledgement.WriteCommand(ChatProtocol.ChatServerToGameServer.NET_CHAT_GS_LEAVER_RECORDED);
        acknowledgement.WriteInt32(requestData.AccountID);
        acknowledgement.WriteInt32(requestData.MatchID);

        session.Send(acknowledgement);
    }

    private async Task RecordLeave(int serverID, int accountID, int matchID)
    {
        (int ServerID, AccountStatisticsType StatisticsType)? match = await FindMatch(accountID, matchID);

        if (match is null)
        {
            Log.Warning(@"Leaver Report From Server ID ""{MatchServerID}"" For Account ID ""{AccountID}"" Names Unknown Match ID ""{MatchID}"", So The Leave Is Not Recorded",
                serverID, accountID, matchID);

            return;
        }

        if (match.Value.ServerID != serverID)
        {
            Log.Warning(@"Leaver Report From Server ID ""{MatchServerID}"" For Account ID ""{AccountID}"" Names Match ID ""{MatchID}"", Which Server ID ""{HostingMatchServerID}"" Hosted, So The Leave Is Not Recorded",
                serverID, accountID, matchID, match.Value.ServerID);

            return;
        }

        ReportedLeaveOutcome outcome = await MatchCompletionRewardsHandler.ApplyReportedLeave(merrick, accountID, matchID, match.Value.StatisticsType);

        if (outcome is ReportedLeaveOutcome.Recorded)
        {
            try
            {
                await merrick.SaveChangesAsync();
            }

            catch (DbUpdateException exception) when (exception.InnerException is SqlException { Number: 2601 or 2627 })
            {
                // The Leave Is The Only Row Which This Save Adds, So A Duplicate Key Means That The Statistics Of The Match, Or The Same Report Sent Again On Another Connection, Stored The Same Leave After It Was Checked, And The Whole Save, Counts Included, Is Undone
                outcome = ReportedLeaveOutcome.AlreadyRecorded;

                // The Refused Changes Are Discarded, So That No Later Save Of The Database Context Repeats Them
                merrick.ChangeTracker.Clear();
            }
        }

        switch (outcome)
        {
            case ReportedLeaveOutcome.Recorded:
                Log.Information(@"Recorded The Leave Of Account ID ""{AccountID}"" In Match ID ""{MatchID}"" On Server ID ""{MatchServerID}"" As ""{StatisticsType}""",
                    accountID, matchID, serverID, match.Value.StatisticsType);

                break;

            case ReportedLeaveOutcome.AlreadyRecorded:
                Log.Information(@"The Leave Of Account ID ""{AccountID}"" In Match ID ""{MatchID}"" On Server ID ""{MatchServerID}"" Has Already Been Recorded",
                    accountID, matchID, serverID);

                break;

            case ReportedLeaveOutcome.AccountStatisticsMissing:
                Log.Warning(@"Leaver Report From Server ID ""{MatchServerID}"" Names Account ID ""{AccountID}"", Which Has No ""{StatisticsType}"" Statistics, So Its Leave In Match ID ""{MatchID}"" Is Not Recorded",
                    serverID, accountID, match.Value.StatisticsType, matchID);

                break;
        }
    }

    /// <summary>
    ///     Finds the match server which hosted the match, and the kind of match, from the match information while the match information is kept, and from the stored statistics of the match once they have replaced it.
    ///     Returns <see langword="null"/> when neither is known.
    /// </summary>
    private async Task<(int ServerID, AccountStatisticsType StatisticsType)?> FindMatch(int accountID, int matchID)
    {
        MatchInformation? matchInformation = await distributedCacheStore.GetMatchInformation(matchID);

        if (matchInformation is not null)
            return (matchInformation.ServerID, MatchCompletionRewardsHandler.ResolveAccountStatisticsType(matchInformation));

        MatchStatistics? matchStatistics = await merrick.MatchStatistics
            .AsNoTracking()
            .SingleOrDefaultAsync(statistics => statistics.MatchID == matchID);

        if (matchStatistics is null)
            return null;

        MatchParticipantStatistics? matchParticipantStatistics = await merrick.MatchParticipantStatistics
            .AsNoTracking()
            .SingleOrDefaultAsync(statistics => statistics.MatchID == matchID && statistics.AccountID == accountID);

        return (matchStatistics.ServerID, MatchCompletionRewardsHandler.ResolveStoredStatisticsType(matchStatistics, matchParticipantStatistics));
    }
}

file class ReportLeaverRequestData
{
    public byte[] CommandBytes { get; init; }

    /// <summary>
    ///     The account ID of the player whom the match server removed from its match with a leave.
    /// </summary>
    public int AccountID { get; init; }

    /// <summary>
    ///     The ID of the match from which the player was removed.
    /// </summary>
    public int MatchID { get; init; }

    public ReportLeaverRequestData(ChatBuffer buffer)
    {
        CommandBytes = buffer.ReadCommandBytes();
        AccountID = buffer.ReadInt32();
        MatchID = buffer.ReadInt32();
    }
}
