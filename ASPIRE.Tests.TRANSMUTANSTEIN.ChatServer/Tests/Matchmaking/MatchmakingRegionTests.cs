namespace ASPIRE.Tests.TRANSMUTANSTEIN.ChatServer.Tests.Matchmaking;

/// <summary>
///     Tests for the matchmaking regions which players are offered.
/// </summary>
public sealed class MatchmakingRegionTests
{
    /// <summary>
    ///     The regions which the game client lists, which disables the ones that no map is configured with.
    /// </summary>
    private static readonly string[] ListedRegions = [ "USW", "USE", "EU", "AU", "BR", "RU" ];

    [Test]
    public async Task Every_Map_Is_Offered_In_Every_Region_Which_The_Game_Client_Lists()
    {
        MatchmakingConfiguration configuration = JSONConfiguration.MatchmakingConfiguration;

        using (Assert.Multiple())
        {
            foreach (MatchmakingMapConfiguration map in configuration.Maps)
            {
                await Assert.That(ListedRegions.Except(map.Regions)).IsEmpty();

                // A Region Which Is Not In The Global List Would Be Sent Out Of Order
                await Assert.That(map.Regions.Except(configuration.Regions)).IsEmpty();
            }
        }
    }
}
