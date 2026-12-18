namespace ASPIRE.Tests.TRANSMUTANSTEIN.ChatServer.Tests.Services;

/// <summary>
///     Covers <see cref="MatchmakingService.CreateMatchInformation"/>, in particular that the recorded game client version is taken from the matched groups rather than a hard-coded constant, and that the match name shows the zero-padded match ID.
/// </summary>
public sealed class MatchInformationTests
{
    // A Version Distinct From The Production Default, So The Assertion Fails If The Field Reverts To A Hard-Coded Constant
    private const string ClientVersion = "5.26.10.30";

    [Test]
    public async Task Match_Information_Version_Comes_From_The_Group_Client_Version()
    {
        MatchInformation matchInformation = MatchmakingService.CreateMatchInformation(BuildMatch(), BuildServer(), matchID: 12345);

        await Assert.That(matchInformation.Version).IsEqualTo(ClientVersion);
    }

    [Test]
    public async Task Match_Information_Name_Shows_The_Match_ID_Zero_Padded_To_10_Digits()
    {
        MatchInformation matchInformation = MatchmakingService.CreateMatchInformation(BuildMatch(), BuildServer(), matchID: 12345);

        await Assert.That(matchInformation.MatchName).IsEqualTo("TMM Match #0000012345");
    }

    private static MatchmakingMatch BuildMatch()
    {
        MatchmakingGroupInformation information = new ()
        {
            ClientVersion = ClientVersion,
            GroupType     = ChatProtocol.TMMType.TMM_TYPE_PVP,
            GameType      = ChatProtocol.TMMGameType.TMM_GAME_TYPE_NORMAL,
            MapName       = "caldavar",
            GameModes     = ["ap"],
            GameRegions   = ["NEWERTH"],
            Ranked        = true,
            MatchFidelity = 0,
            BotDifficulty = 0,
            RandomizeBots = false
        };

        MatchmakingGroup legionGroup     = MatchmakingTestBuilder.BuildSoloGroup(MatchmakingTestBuilder.BaselineTMR, information: information);
        MatchmakingGroup hellbourneGroup = MatchmakingTestBuilder.BuildSoloGroup(MatchmakingTestBuilder.BaselineTMR, information: information);

        MatchmakingTeam legionTeam     = new () { Groups = [legionGroup],     TeamSize = 1 };
        MatchmakingTeam hellbourneTeam = new () { Groups = [hellbourneGroup], TeamSize = 1 };

        return new MatchmakingMatch
        {
            LegionTeam     = legionTeam,
            HellbourneTeam = hellbourneTeam,
            GameType       = ChatProtocol.TMMGameType.TMM_GAME_TYPE_NORMAL,
            IsRanked       = true,
            SelectedMap    = "caldavar",
            SelectedMode   = "ap"
        };
    }

    private static MatchServer BuildServer() => new ()
    {
        HostAccountID        = 1,
        HostAccountName      = "Host",
        ID                   = 100,
        Name                 = "Test Server",
        MatchServerManagerID = null,
        Instance             = 1,
        IPAddress            = "127.0.0.1",
        Port                 = 11235,
        Location             = "NEWERTH",
        Description          = string.Empty
    };
}
