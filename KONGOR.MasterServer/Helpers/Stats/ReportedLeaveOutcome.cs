namespace KONGOR.MasterServer.Helpers.Stats;

/// <summary>
///     What became of a leave which a match server reported for an account in a match which it hosted.
/// </summary>
public enum ReportedLeaveOutcome
{
    /// <summary>
    ///     The leave was recorded and counted.
    /// </summary>
    Recorded,

    /// <summary>
    ///     The leave had already been recorded and counted, by an earlier report or by the statistics of the match.
    /// </summary>
    AlreadyRecorded,

    /// <summary>
    ///     The account has no statistics for the kind of match, so the leave could not be counted.
    /// </summary>
    AccountStatisticsMissing
}
