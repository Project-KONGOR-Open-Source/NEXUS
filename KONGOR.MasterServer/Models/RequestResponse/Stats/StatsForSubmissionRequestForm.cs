namespace KONGOR.MasterServer.Models.RequestResponse.Stats;

// Properties Common To Both "submit_stats" And "resubmit_stats" Requests
public partial class StatsForSubmissionRequestForm
{
    [FromForm(Name = "f")]
    public required string Function { get; set; }

    [FromForm(Name = "match_stats")]
    public required MatchStats MatchStats { get; set; }

    [FromForm(Name = "team_stats")]
    public required Dictionary<int, Dictionary<string, int>> TeamStats { get; set; }

    [FromForm(Name = "player_stats")]
    public required Dictionary<int, Dictionary<string, IndividualPlayerStatistics>> PlayerStats { get; set; }

    [FromForm(Name = "inventory")]
    public Dictionary<int, Dictionary<int, string>>? PlayerInventory { get; set; }
}

// Properties Specific To "submit_stats" Requests
public partial class StatsForSubmissionRequestForm
{
    [FromForm(Name = "session")]
    public string? Session { get; set; }
}

// Properties Specific To "resubmit_stats" Requests
public partial class StatsForSubmissionRequestForm
{
    [FromForm(Name = "login")]
    public string? HostAccountName { get; set; }

    [FromForm(Name = "pass")]
    public string? HostAccountPasswordHash { get; set; }

    [FromForm(Name = "resubmission_key")]
    public string? StatsResubmissionKey { get; set; }

    [FromForm(Name = "server_id")]
    public int? ServerID { get; set; }
}

// Conditional Properties
public partial class StatsForSubmissionRequestForm
{
    /// <summary>
    ///     Item purchase, sell, and drop history.
    ///     Only submitted if server CVAR "svr_submitMatchStatItems" is enabled.
    /// </summary>
    [FromForm(Name = "items")]
    public List<ItemEvent>? ItemHistory { get; set; }

    /// <summary>
    ///     Ability upgrade timeline for each player.
    ///     Only submitted if server CVAR "svr_submitMatchStatAbilities" is enabled.
    /// </summary>
    [FromForm(Name = "abilities")]
    public Dictionary<int, List<AbilityEvent>>? AbilityHistory { get; set; }

    /// <summary>
    ///     Kill/Death event details with assists.
    ///     Only submitted if server CVAR "svr_submitMatchStatFrags" is enabled.
    /// </summary>
    [FromForm(Name = "frags")]
    public List<FragEvent>? FragHistory { get; set; }
}

public class MatchStats
{
    [FromForm(Name = "server_id")]
    public required int ServerID { get; set; }

    [FromForm(Name = "match_id")]
    public required int MatchID { get; set; }

    [FromForm(Name = "map")]
    public required string Map { get; set; }

    [FromForm(Name = "map_version")]
    public required string MapVersion { get; set; }

    [FromForm(Name = "time_played")]
    public required int TimePlayed { get; set; }

    [FromForm(Name = "file_size")]
    public required int FileSize { get; set; }

    [FromForm(Name = "file_name")]
    public required string FileName { get; set; }

    [FromForm(Name = "c_state")]
    public required int ConnectionState { get; set; }

    [FromForm(Name = "version")]
    public required string Version { get; set; }

    [FromForm(Name = "avgpsr")]
    public required int AveragePSR { get; set; }

    [FromForm(Name = "avgpsr_team1")]
    public required int AveragePSRTeamOne { get; set; }

    [FromForm(Name = "avgpsr_team2")]
    public required int AveragePSRTeamTwo { get; set; }

    [FromForm(Name = "gamemode")]
    public required string GameMode { get; set; }

    [FromForm(Name = "teamscoregoal")]
    public required int TeamScoreGoal { get; set; }

    [FromForm(Name = "playerscoregoal")]
    public required int PlayerScoreGoal { get; set; }

    [FromForm(Name = "numrounds")]
    public required int NumberOfRounds { get; set; }

    [FromForm(Name = "release_stage")]
    public required string ReleaseStage { get; set; }

    [FromForm(Name = "banned_heroes")]
    public string? BannedHeroes { get; set; }

    [FromForm(Name = "event_id")]
    public int? ScheduledEventID { get; set; }

    [FromForm(Name = "matchup_id")]
    public int? ScheduledMatchID { get; set; }

    [FromForm(Name = "mvp")]
    public int? MVPAccountID { get; set; }

    [FromForm(Name = "awd_mann")]
    public required int AwardMostAnnihilations { get; set; }

    [FromForm(Name = "awd_mqk")]
    public required int AwardMostQuadKills { get; set; }

    [FromForm(Name = "awd_lgks")]
    public required int AwardLargestKillStreak { get; set; }

    [FromForm(Name = "awd_msd")]
    public required int AwardMostSmackdowns { get; set; }

    [FromForm(Name = "awd_mkill")]
    public required int AwardMostKills { get; set; }

    [FromForm(Name = "awd_masst")]
    public required int AwardMostAssists { get; set; }

    [FromForm(Name = "awd_ledth")]
    public required int AwardLeastDeaths { get; set; }

    [FromForm(Name = "awd_mbdmg")]
    public required int AwardMostBuildingDamage { get; set; }

    [FromForm(Name = "awd_mwk")]
    public required int AwardMostWardsDestroyed { get; set; }

    [FromForm(Name = "awd_mhdd")]
    public required int AwardMostHeroDamageDealt { get; set; }

    [FromForm(Name = "awd_hcs")]
    public required int AwardHighestCreepScore { get; set; }

    [FromForm(Name = "submission_debug")]
    public required string SubmissionDebug { get; set; }
}

// Properties Common To All Game Modes
public partial class IndividualPlayerStatistics
{
    [FromForm(Name = "nickname")]
    public required string AccountName { get; set; }

    [FromForm(Name = "clan_tag")]
    public string? ClanTag { get; set; }

    [FromForm(Name = "clan_id")]
    public required int ClanID { get; set; }

    [FromForm(Name = "team")]
    public required int Team { get; set; }

    [FromForm(Name = "position")]
    public required int LobbyPosition { get; set; }

    [FromForm(Name = "group_num")]
    public required int GroupNumber { get; set; }

    [FromForm(Name = "benefit")]
    public required int Benefit { get; set; }

    [FromForm(Name = "hero_id")]
    public required uint HeroProductID { get; set; }

    [FromForm(Name = "alt_avatar_name")]
    public string? AlternativeAvatarName { get; set; }

    [FromForm(Name = "alt_avatar_pid")]
    public uint? AlternativeAvatarProductID { get; set; }

    [FromForm(Name = "ward_name")]
    public string? WardProductName { get; set; }

    [FromForm(Name = "ward_pid")]
    public uint? WardProductID { get; set; }

    [FromForm(Name = "taunt_name")]
    public string? TauntProductName { get; set; }

    [FromForm(Name = "taunt_pid")]
    public uint? TauntProductID { get; set; }

    [FromForm(Name = "announcer_name")]
    public string? AnnouncerProductName { get; set; }

    [FromForm(Name = "announcer_pid")]
    public uint? AnnouncerProductID { get; set; }

    [FromForm(Name = "courier_name")]
    public string? CourierProductName { get; set; }

    [FromForm(Name = "courier_pid")]
    public uint? CourierProductID { get; set; }

    [FromForm(Name = "account_icon_name")]
    public string? AccountIconProductName { get; set; }

    [FromForm(Name = "account_icon_pid")]
    public uint? AccountIconProductID { get; set; }

    [FromForm(Name = "chat_color_name")]
    public string? ChatColourProductName { get; set; }

    [FromForm(Name = "chat_color_pid")]
    public uint? ChatColourProductID { get; set; }

    [FromForm(Name = "wins")]
    public required int Win { get; set; }

    [FromForm(Name = "losses")]
    public required int Loss { get; set; }

    [FromForm(Name = "discos")]
    public required int Disconnected { get; set; }

    [FromForm(Name = "concedes")]
    public required int Conceded { get; set; }

    [FromForm(Name = "kicked")]
    public required int Kicked { get; set; }

    [FromForm(Name = "social_bonus")]
    public required int SocialBonus { get; set; }

    [FromForm(Name = "used_token")]
    public required int UsedToken { get; set; }

    [FromForm(Name = "concedevotes")]
    public required int ConcedeVotes { get; set; }

    [FromForm(Name = "herokills")]
    public required int HeroKills { get; set; }

    [FromForm(Name = "herodmg")]
    public required int HeroDamage { get; set; }

    [FromForm(Name = "herokillsgold")]
    public required int GoldFromHeroKills { get; set; }

    [FromForm(Name = "heroassists")]
    public required int HeroAssists { get; set; }

    [FromForm(Name = "heroexp")]
    public required int HeroExperience { get; set; }

    [FromForm(Name = "deaths")]
    public required int HeroDeaths { get; set; }

    [FromForm(Name = "buybacks")]
    public required int Buybacks { get; set; }

    [FromForm(Name = "goldlost2death")]
    public required int GoldLostToDeath { get; set; }

    [FromForm(Name = "secs_dead")]
    public required int SecondsDead { get; set; }

    [FromForm(Name = "teamcreepkills")]
    public required int TeamCreepKills { get; set; }

    [FromForm(Name = "teamcreepdmg")]
    public required int TeamCreepDamage { get; set; }

    [FromForm(Name = "teamcreepgold")]
    public required int TeamCreepGold { get; set; }

    [FromForm(Name = "teamcreepexp")]
    public required int TeamCreepExperience { get; set; }

    [FromForm(Name = "neutralcreepkills")]
    public required int NeutralCreepKills { get; set; }

    [FromForm(Name = "neutralcreepdmg")]
    public required int NeutralCreepDamage { get; set; }

    [FromForm(Name = "neutralcreepgold")]
    public required int NeutralCreepGold { get; set; }

    [FromForm(Name = "neutralcreepexp")]
    public required int NeutralCreepExperience { get; set; }

    [FromForm(Name = "bdmg")]
    public required int BuildingDamage { get; set; }

    [FromForm(Name = "razed")]
    public required int BuildingsRazed { get; set; }

    [FromForm(Name = "bdmgexp")]
    public required int ExperienceFromBuildings { get; set; }

    [FromForm(Name = "bgold")]
    public required int GoldFromBuildings { get; set; }

    [FromForm(Name = "denies")]
    public required int Denies { get; set; }

    [FromForm(Name = "exp_denied")]
    public required int ExperienceDenied { get; set; }

    [FromForm(Name = "gold")]
    public required int Gold { get; set; }

    [FromForm(Name = "gold_spent")]
    public required int GoldSpent { get; set; }

    [FromForm(Name = "exp")]
    public required int Experience { get; set; }

    [FromForm(Name = "actions")]
    public required int Actions { get; set; }

    [FromForm(Name = "secs")]
    public required int SecondsPlayed { get; set; }

    [FromForm(Name = "level")]
    public required int HeroLevel { get; set; }

    [FromForm(Name = "consumables")]
    public required int ConsumablesPurchased { get; set; }

    [FromForm(Name = "wards")]
    public required int WardsPlaced { get; set; }

    [FromForm(Name = "bloodlust")]
    public required int FirstBlood { get; set; }

    [FromForm(Name = "doublekill")]
    public required int DoubleKill { get; set; }

    [FromForm(Name = "triplekill")]
    public required int TripleKill { get; set; }

    [FromForm(Name = "quadkill")]
    public required int QuadKill { get; set; }

    [FromForm(Name = "annihilation")]
    public required int Annihilation { get; set; }

    [FromForm(Name = "ks3")]
    public required int KillStreak03 { get; set; }

    [FromForm(Name = "ks4")]
    public required int KillStreak04 { get; set; }

    [FromForm(Name = "ks5")]
    public required int KillStreak05 { get; set; }

    [FromForm(Name = "ks6")]
    public required int KillStreak06 { get; set; }

    [FromForm(Name = "ks7")]
    public required int KillStreak07 { get; set; }

    [FromForm(Name = "ks8")]
    public required int KillStreak08 { get; set; }

    [FromForm(Name = "ks9")]
    public required int KillStreak09 { get; set; }

    [FromForm(Name = "ks10")]
    public required int KillStreak10 { get; set; }

    [FromForm(Name = "ks15")]
    public required int KillStreak15 { get; set; }

    [FromForm(Name = "smackdown")]
    public required int Smackdown { get; set; }

    [FromForm(Name = "humiliation")]
    public required int Humiliation { get; set; }

    [FromForm(Name = "nemesis")]
    public required int Nemesis { get; set; }

    [FromForm(Name = "retribution")]
    public required int Retribution { get; set; }

    [FromForm(Name = "score")]
    public required int Score { get; set; }

    [FromForm(Name = "gameplaystat0")]
    public required double GameplayStat0 { get; set; }

    [FromForm(Name = "gameplaystat1")]
    public required double GameplayStat1 { get; set; }

    [FromForm(Name = "gameplaystat2")]
    public required double GameplayStat2 { get; set; }

    [FromForm(Name = "gameplaystat3")]
    public required double GameplayStat3 { get; set; }

    [FromForm(Name = "gameplaystat4")]
    public required double GameplayStat4 { get; set; }

    [FromForm(Name = "gameplaystat5")]
    public required double GameplayStat5 { get; set; }

    [FromForm(Name = "gameplaystat6")]
    public required double GameplayStat6 { get; set; }

    [FromForm(Name = "gameplaystat7")]
    public required double GameplayStat7 { get; set; }

    [FromForm(Name = "gameplaystat8")]
    public required double GameplayStat8 { get; set; }

    [FromForm(Name = "gameplaystat9")]
    public required double GameplayStat9 { get; set; }

    [FromForm(Name = "time_earning_exp")]
    public required int TimeEarningExperience { get; set; }
}

// Properties Specific To Public Matches
public partial class IndividualPlayerStatistics
{
    [FromForm(Name = "pub_skill")]
    public double PublicSkillRatingChange { get; set; }

    [FromForm(Name = "pub_count")]
    public int PublicMatch { get; set; }
}

// Properties Specific To Ranked (Arranged Matchmaking) Matches
public partial class IndividualPlayerStatistics
{
    [FromForm(Name = "amm_team_rating")]
    public double RankedSkillRatingChange { get; set; }

    [FromForm(Name = "amm_team_count")]
    public int RankedMatch { get; set; }

    [FromForm(Name = "achievement_data")]
    public string? AchievementData { get; set; }
}

public static class StatsForSubmissionRequestFormExtensions
{
    public static MatchStatistics ToMatchStatistics(this StatsForSubmissionRequestForm form, int? matchServerID = null, string? hostAccountName = null)
    {
        MatchStatistics statistics = new ()
        {
            // A Stats Re-Submission Request Form Contains The Match Server ID While A Stats Submission Request Form Does Not
            ServerID = form.ServerID ?? (matchServerID ?? throw new NullReferenceException("Server ID Is NULL")),

            // A Stats Re-Submission Request Form Contains The Host Account Name While A Stats Submission Request Form Does Not
            HostAccountName = form.HostAccountName ?? (hostAccountName ?? throw new NullReferenceException("Host Account Name Is NULL")),

            MatchID = form.MatchStats.MatchID,
            Map = form.MatchStats.Map,
            MapVersion = form.MatchStats.MapVersion,
            TimePlayed = form.MatchStats.TimePlayed,
            FileSize = form.MatchStats.FileSize,
            FileName = form.MatchStats.FileName,
            ConnectionState = form.MatchStats.ConnectionState,
            Version = form.MatchStats.Version,
            AveragePSR = form.MatchStats.AveragePSR,
            AveragePSRTeamOne = form.MatchStats.AveragePSRTeamOne,
            AveragePSRTeamTwo = form.MatchStats.AveragePSRTeamTwo,
            GameMode = form.MatchStats.GameMode,
            ScoreTeam1 = form.TeamStats.First().Value.Single().Value,
            ScoreTeam2 = form.TeamStats.Last().Value.Single().Value,
            TeamScoreGoal = form.MatchStats.TeamScoreGoal,
            PlayerScoreGoal = form.MatchStats.PlayerScoreGoal,
            NumberOfRounds = form.MatchStats.NumberOfRounds,
            ReleaseStage = form.MatchStats.ReleaseStage,
            BannedHeroes = form.MatchStats.BannedHeroes,
            ScheduledEventID = form.MatchStats.ScheduledEventID,
            ScheduledMatchID = form.MatchStats.ScheduledMatchID,
            MVPAccountID = form.MatchStats.MVPAccountID,
            AwardMostAnnihilations = form.MatchStats.AwardMostAnnihilations,
            AwardMostQuadKills = form.MatchStats.AwardMostQuadKills,
            AwardLargestKillStreak = form.MatchStats.AwardLargestKillStreak,
            AwardMostSmackdowns = form.MatchStats.AwardMostSmackdowns,
            AwardMostKills = form.MatchStats.AwardMostKills,
            AwardMostAssists = form.MatchStats.AwardMostAssists,
            AwardLeastDeaths = form.MatchStats.AwardLeastDeaths,
            AwardMostBuildingDamage = form.MatchStats.AwardMostBuildingDamage,
            AwardMostWardsKilled = form.MatchStats.AwardMostWardsDestroyed,
            AwardMostHeroDamageDealt = form.MatchStats.AwardMostHeroDamageDealt,
            AwardHighestCreepScore = form.MatchStats.AwardHighestCreepScore,

            FragHistory = form.FragHistory?.Select(frag => new MERRICK.DatabaseContext.Entities.Statistics.FragEvent
                { SourceID = frag.SourceID, TargetID = frag.TargetID, GameTimeSeconds = frag.GameTimeSeconds, SupporterIDs = frag.SupporterIDs }).ToList()
        };

        return statistics;
    }

    /// <summary>
    ///     Returns the number of players in the player's matchmaking group, or 1 when the player has no group.
    ///     The chat server numbers the groups of a match from 0, across both teams, and the match server sends -1 for a player who is not on its roster.
    ///     The match server keeps the roster of its last matchmaking match, so the group numbers of any other kind of match mean nothing.
    /// </summary>
    public static int GetGroupSize(this StatsForSubmissionRequestForm form, int playerIndex, MatchInformation? matchInformation)
    {
        if (matchInformation is not null && MatchTypeExtensions.IsMatchmakingType(matchInformation.MatchType) is false)
            return 1;

        int groupNumber = form.PlayerStats[playerIndex].Values.Single().GroupNumber;

        return groupNumber < 0 ? 1 : form.PlayerStats.Values.Count(player => player.Values.Single().GroupNumber == groupNumber);
    }

    public static MatchParticipantStatistics ToMatchParticipantStatistics(this StatsForSubmissionRequestForm form, int playerIndex, int accountID, string accountName, int? clanID, string? clanTag)
    {
        string hero = form.PlayerStats[playerIndex].Keys.Single();

        IndividualPlayerStatistics player = form.PlayerStats[playerIndex][hero];

        MatchParticipantStatistics statistics = new ()
        {
            MatchID = form.MatchStats.MatchID,
            AccountID = accountID,
            AccountName = accountName,
            ClanID = clanID,
            ClanTag = clanTag,
            Team = player.Team,
            LobbyPosition = player.LobbyPosition,
            GroupNumber = player.GroupNumber,
            Benefit = player.Benefit,
            HeroProductID = player.HeroProductID == uint.MaxValue ? uint.MinValue : player.HeroProductID,
            HeroIdentifier = hero,
            AlternativeAvatarName = player.AlternativeAvatarName,
            AlternativeAvatarProductID = player.AlternativeAvatarProductID == uint.MaxValue ? null : player.AlternativeAvatarProductID,
            WardProductName = player.WardProductName,
            WardProductID = player.WardProductID == uint.MaxValue ? null : player.WardProductID,
            TauntProductName = player.TauntProductName,
            TauntProductID = player.TauntProductID == uint.MaxValue ? null : player.TauntProductID,
            AnnouncerProductName = player.AnnouncerProductName,
            AnnouncerProductID = player.AnnouncerProductID == uint.MaxValue ? null : player.AnnouncerProductID,
            CourierProductName = player.CourierProductName,
            CourierProductID = player.CourierProductID == uint.MaxValue ? null : player.CourierProductID,
            AccountIconProductName = player.AccountIconProductName,
            AccountIconProductID = player.AccountIconProductID == uint.MaxValue ? null : player.AccountIconProductID,
            ChatColourProductName = player.ChatColourProductName,
            ChatColourProductID = player.ChatColourProductID == uint.MaxValue ? null : player.ChatColourProductID,
            Inventory = form.PlayerInventory?.GetValueOrDefault(playerIndex)?.Values.ToList() ?? [],
            Win = player.Win,
            Loss = player.Loss,
            Disconnected = player.Disconnected,
            Conceded = player.Conceded,
            Kicked = player.Kicked,
            PublicMatch = player.PublicMatch,
            PublicSkillRatingChange = player.PublicSkillRatingChange,
            RankedMatch = player.RankedMatch,
            RankedSkillRatingChange = player.RankedSkillRatingChange,
            SocialBonus = player.SocialBonus,
            UsedToken = player.UsedToken,
            ConcedeVotes = player.ConcedeVotes,
            HeroKills = player.HeroKills,
            HeroDamage = player.HeroDamage,
            GoldFromHeroKills = player.GoldFromHeroKills,
            HeroAssists = player.HeroAssists,
            HeroExperience = player.HeroExperience,
            HeroDeaths = player.HeroDeaths,
            Buybacks = player.Buybacks,
            GoldLostToDeath = player.GoldLostToDeath,
            SecondsDead = player.SecondsDead,
            TeamCreepKills = player.TeamCreepKills,
            TeamCreepDamage = player.TeamCreepDamage,
            TeamCreepGold = player.TeamCreepGold,
            TeamCreepExperience = player.TeamCreepExperience,
            NeutralCreepKills = player.NeutralCreepKills,
            NeutralCreepDamage = player.NeutralCreepDamage,
            NeutralCreepGold = player.NeutralCreepGold,
            NeutralCreepExperience = player.NeutralCreepExperience,
            BuildingDamage = player.BuildingDamage,
            BuildingsRazed = player.BuildingsRazed,
            ExperienceFromBuildings = player.ExperienceFromBuildings,
            GoldFromBuildings = player.GoldFromBuildings,
            Denies = player.Denies,
            ExperienceDenied = player.ExperienceDenied,
            Gold = player.Gold,
            GoldSpent = player.GoldSpent,
            Experience = player.Experience,
            Actions = player.Actions,
            SecondsPlayed = player.SecondsPlayed,
            HeroLevel = player.HeroLevel,
            ConsumablesPurchased = player.ConsumablesPurchased,
            WardsPlaced = player.WardsPlaced,
            FirstBlood = player.FirstBlood,
            DoubleKill = player.DoubleKill,
            TripleKill = player.TripleKill,
            QuadKill = player.QuadKill,
            Annihilation = player.Annihilation,
            KillStreak03 = player.KillStreak03,
            KillStreak04 = player.KillStreak04,
            KillStreak05 = player.KillStreak05,
            KillStreak06 = player.KillStreak06,
            KillStreak07 = player.KillStreak07,
            KillStreak08 = player.KillStreak08,
            KillStreak09 = player.KillStreak09,
            KillStreak10 = player.KillStreak10,
            KillStreak15 = player.KillStreak15,
            Smackdown = player.Smackdown,
            Humiliation = player.Humiliation,
            Nemesis = player.Nemesis,
            Retribution = player.Retribution,
            Score = player.Score,
            GameplayStat0 = player.GameplayStat0,
            GameplayStat1 = player.GameplayStat1,
            GameplayStat2 = player.GameplayStat2,
            GameplayStat3 = player.GameplayStat3,
            GameplayStat4 = player.GameplayStat4,
            GameplayStat5 = player.GameplayStat5,
            GameplayStat6 = player.GameplayStat6,
            GameplayStat7 = player.GameplayStat7,
            GameplayStat8 = player.GameplayStat8,
            GameplayStat9 = player.GameplayStat9,
            TimeEarningExperience = player.TimeEarningExperience,

            ItemHistory = form.ItemHistory?.Where(item => item.AccountID == accountID).Select(item => new MERRICK.DatabaseContext.Entities.Statistics.ItemEvent
                { ItemName = item.ItemName, GameTimeSeconds = item.GameTimeSeconds, EventType = item.EventType }).ToList(),

            AbilityHistory = form.AbilityHistory is not null && form.AbilityHistory.TryGetValue(accountID, out List<AbilityEvent>? abilities)
                ? [.. abilities.Select(ability => new MERRICK.DatabaseContext.Entities.Statistics.AbilityEvent { HeroName = ability.HeroName, AbilityName = ability.AbilityName, GameTimeSeconds = ability.GameTimeSeconds, SlotIndex = ability.SlotIndex })]
                : null
        };

        return statistics;
    }
}

public class ItemEvent
{
    [FromForm(Name = "account_id")]
    public required int AccountID { get; set; }

    [FromForm(Name = "cli_name")]
    public required string ItemName { get; set; }

    [FromForm(Name = "secs")]
    public required int GameTimeSeconds { get; set; }

    [FromForm(Name = "action")]
    public required byte EventType { get; set; }
}

public class AbilityEvent
{
    [FromForm(Name = "hero_cli_name")]
    public required string HeroName { get; set; }

    [FromForm(Name = "ability_cli_name")]
    public required string AbilityName { get; set; }

    [FromForm(Name = "secs")]
    public required int GameTimeSeconds { get; set; }

    [FromForm(Name = "slot")]
    public required byte SlotIndex { get; set; }
}

public class FragEvent
{
    [FromForm(Name = "killer_id")]
    public required int SourceID { get; set; }

    [FromForm(Name = "target_id")]
    public required int TargetID { get; set; }

    [FromForm(Name = "secs")]
    public required int GameTimeSeconds { get; set; }

    [FromForm(Name = "assisters")]
    public required List<int>? SupporterIDs { get; set; }
}
