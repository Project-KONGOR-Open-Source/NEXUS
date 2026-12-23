namespace MERRICK.DatabaseContext.Extensions;

/// <summary>
///     Extension methods for the leaderboards of the normal and the casual season, on which every placed Immortal player has a position.
/// </summary>
public static class LeaderboardExtensions
{
    /// <summary>
    ///     Returns the position of the statistics row on the leaderboard of its season, or <see langword="null"/> unless the row belongs to the normal or the casual season, is placed, and its rating is Immortal.
    ///     The position is 1 plus the number of placed rows of the same season with a higher rating, leaving out those of disabled accounts, so rows with the same rating share a position.
    /// </summary>
    public static async Task<int?> GetLeaderboardPositionAsync(this MerrickContext context, AccountStatistics statistics, CancellationToken cancellationToken)
    {
        if (statistics.Type is not (AccountStatisticsType.Matchmaking or AccountStatisticsType.MatchmakingCasual))
            return null;

        if (statistics.CurrentMedal() is not Rank.IMMORTAL)
            return null;

        // The Placement Phase Is Not Mapped To A Column, So Its Definition Is Repeated Here For The Database To Count Only The Placed Rows
        int higherRatedRowCount = await context.AccountStatistics
            .Where(candidate => candidate.Type == statistics.Type && candidate.SkillRating > statistics.SkillRating)
            .Where(candidate => (candidate.PlacementMatchesData != null && candidate.PlacementMatchesData.Length < AccountStatistics.ExpectedPlacementMatchCount).Equals(false))
            .Where(candidate => candidate.Account.Type != AccountType.Disabled)
            .CountAsync(cancellationToken);

        return higherRatedRowCount + 1;
    }
}
