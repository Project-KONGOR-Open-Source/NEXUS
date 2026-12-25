namespace MERRICK.DatabaseContext.Entities.Statistics;

/// <summary>
///     A leave which an account was charged with in a match, which is stored once per account and match, by whichever of the match server's report at the removal and the match's statistics arrives first.
/// </summary>
[Index(nameof(AccountID), nameof(MatchID), IsUnique = true)]
public class MatchLeave
{
    [Key]
    public int ID { get; set; }

    public DateTimeOffset TimestampRecorded { get; set; } = DateTimeOffset.UtcNow;

    public required int AccountID { get; set; }

    public required int MatchID { get; set; }

    /// <summary>
    ///     The kind of match, which names the statistics of the account that count the leave.
    /// </summary>
    public required AccountStatisticsType StatisticsType { get; set; }
}
