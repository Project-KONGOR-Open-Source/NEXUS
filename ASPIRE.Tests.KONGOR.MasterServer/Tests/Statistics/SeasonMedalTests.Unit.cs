namespace ASPIRE.Tests.KONGOR.MasterServer.Tests.Statistics;

/// <summary>
///     Pure-logic tests for the season medal of a rating, whose thresholds are those of the game client ("cc_mmrConfigAfterS6"), which works out the progress towards the next medal from them.
/// </summary>
public sealed class SeasonMedalTests_Unit
{
    private static User BuildUser() => new ()
    {
        EmailAddress = "medal.tests@kongor.com",
        Role = new Role { Name = UserRoles.User },
        SRPPasswordSalt = "salt",
        SRPPasswordHash = "hash",
        OwnedStoreItems = []
    };

    private static AccountStatistics BuildPlacedStatistics(double skillRating) => new ()
    {
        Account = new Account { Name = "SeasonMedal", User = BuildUser(), IsMain = true },
        Type = AccountStatisticsType.Matchmaking,
        SkillRating = skillRating,
        PlacementMatchesData = "110101"
    };

    [Test]
    [Arguments(1250.0, Rank.NO_MEDAL, Rank.BRONZE_5)]
    [Arguments(1275.0, Rank.BRONZE_5, Rank.BRONZE_4)]
    [Arguments(1300.0, Rank.BRONZE_4, Rank.BRONZE_3)]
    [Arguments(1330.0, Rank.BRONZE_3, Rank.BRONZE_2)]
    [Arguments(1360.0, Rank.BRONZE_2, Rank.BRONZE_1)]
    [Arguments(1400.0, Rank.BRONZE_1, Rank.SILVER_5)]
    [Arguments(1435.0, Rank.SILVER_5, Rank.SILVER_4)]
    [Arguments(1470.0, Rank.SILVER_4, Rank.SILVER_3)]
    [Arguments(1505.0, Rank.SILVER_3, Rank.SILVER_2)]
    [Arguments(1540.0, Rank.SILVER_2, Rank.SILVER_1)]
    [Arguments(1575.0, Rank.SILVER_1, Rank.GOLD_4)]
    [Arguments(1610.0, Rank.GOLD_4, Rank.GOLD_3)]
    [Arguments(1645.0, Rank.GOLD_3, Rank.GOLD_2)]
    [Arguments(1685.0, Rank.GOLD_2, Rank.GOLD_1)]
    [Arguments(1725.0, Rank.GOLD_1, Rank.DIAMOND_3)]
    [Arguments(1765.0, Rank.DIAMOND_3, Rank.DIAMOND_2)]
    [Arguments(1805.0, Rank.DIAMOND_2, Rank.DIAMOND_1)]
    [Arguments(1850.0, Rank.DIAMOND_1, Rank.LEGENDARY_2)]
    [Arguments(1900.0, Rank.LEGENDARY_2, Rank.LEGENDARY_1)]
    [Arguments(1950.0, Rank.LEGENDARY_1, Rank.IMMORTAL)]
    public async Task A_Medal_Starts_Exactly_At_Its_Threshold(double threshold, Rank medalBelow, Rank medalFrom)
    {
        using (Assert.Multiple())
        {
            await Assert.That(BuildPlacedStatistics(Math.BitDecrement(threshold)).CurrentMedal()).IsEqualTo(medalBelow);
            await Assert.That(BuildPlacedStatistics(threshold).CurrentMedal()).IsEqualTo(medalFrom);
        }
    }
}
