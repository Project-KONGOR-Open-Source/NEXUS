namespace TRANSMUTANSTEIN.ChatServer.Services;

/// <summary>
///     Background service that manages matchmaking and the match broker.
///     The broker cycle, team formation, pool-tier resolution, and pairing logic live in <see cref="MatchmakingAlgorithm"/> as pure functions; this service is responsible for orchestration, server allocation, and player notifications.
/// </summary>
public class MatchmakingService : BackgroundService, IDisposable
{
    private readonly IOptionsMonitor<MatchmakingSettings> _settings;
    private readonly IDatabase _distributedCacheStore;
    private readonly ILogger<MatchmakingService> _logger;

    public MatchmakingService(IOptionsMonitor<MatchmakingSettings> settings, IDatabase distributedCacheStore, ILogger<MatchmakingService> logger)
    {
        _settings = settings;
        _distributedCacheStore = distributedCacheStore;
        _logger = logger;
    }

    /// <summary>
    ///     Registry of all active matchmaking groups, keyed by the leader's account ID.
    /// </summary>
    public static ConcurrentDictionary<int, MatchmakingGroup> Groups { get; set; } = [];

    /// <summary>
    ///     Registry of all active matches, keyed by the match GUID.
    /// </summary>
    public static ConcurrentDictionary<Guid, MatchmakingMatch> ActiveMatches { get; set; } = [];

    public static MatchmakingGroup? GetMatchmakingGroup(MatchmakingGroupMemberIdentifier memberIdentifier)
    {
        MatchmakingGroup? group = memberIdentifier switch
        {
            int memberID      => GetMatchmakingGroupByMemberID(memberID),
            string memberName => GetMatchmakingGroupByMemberName(memberName)
        };

        if (group is null)
        {
            (string identifierType, string identifierValue) = memberIdentifier switch
            {
                int memberID      => ("ID", memberID.ToString()),
                string memberName => ("Name", memberName)
            };

            Log.Debug(@"No Matchmaking Group Found For Member {IdentifierType} ""{IdentifierValue}""", identifierType, identifierValue);
        }

        return group;
    }

    public static MatchmakingGroup? GetMatchmakingGroupByMemberID(int memberID)
        => Groups.Values.SingleOrDefault(group => group.Members.Any(member => member.Account.ID == memberID));

    public static MatchmakingGroup? GetMatchmakingGroupByMemberName(string memberName)
        => Groups.Values.SingleOrDefault(group => group.Members.Any(member => member.Account.Name.Equals(memberName)));

    /// <summary>
    ///     Removes the player from their group because their game client asked to leave it, and lets the player go from the match which the group was given, if the request is the player's own wish (see <see cref="MatchmakingGroup.Leave"/>) and the match has not been announced yet.
    ///     The group of a player who queued alone is not registered any more once its match is found, so it is looked for in the active matches.
    /// </summary>
    public static void LeaveGroup(int accountID)
    {
        List<MatchmakingGroup> groups = GetMatchmakingGroup(accountID) is { } registeredGroup
            ? [registeredGroup]
            : [.. ActiveMatches.Values.SelectMany(match => match.GetAllGroups()).Where(group => group.Members.Any(member => member.Account.ID == accountID))];

        foreach (MatchmakingGroup group in groups)
        {
            // The Match's State Lock Comes Before The Locks Of A Group, So The Match Is Only Told Once The Group Has Released Its Own
            if (group.Leave(accountID) is { } matchGUID && ActiveMatches.TryGetValue(matchGUID, out MatchmakingMatch? match))
                match.GiveUp(accountID);
        }
    }

    /// <summary>
    ///     Tells every active match that the player has entered a group, which the match was not given, so that a player who is committed to the match is sent to it once it is announced (see <see cref="MatchmakingMatch.EnterAnotherGroup"/>).
    ///     No lock of a group may be held, because a match's state lock comes before those.
    /// </summary>
    internal static void EnterGroup(int accountID)
    {
        foreach (MatchmakingMatch match in ActiveMatches.Values)
            match.EnterAnotherGroup(accountID);
    }

    public static ConcurrentDictionary<int, MatchmakingGroup> SoloPlayerGroups
        => new (Groups.Where(group => group.Value.Members.Count == 1));

    public static ConcurrentDictionary<int, MatchmakingGroup> TwoPlayerGroups
        => new (Groups.Where(group => group.Value.Members.Count == 2));

    public static ConcurrentDictionary<int, MatchmakingGroup> ThreePlayerGroups
        => new (Groups.Where(group => group.Value.Members.Count == 3));

    public static ConcurrentDictionary<int, MatchmakingGroup> FourPlayerGroups
        => new (Groups.Where(group => group.Value.Members.Count == 4));

    public static ConcurrentDictionary<int, MatchmakingGroup> FivePlayerGroups
        => new (Groups.Where(group => group.Value.Members.Count == 5));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Matchmaking Service Has Started");

        await RunMatchBroker(stoppingToken);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Matchmaking Service Is Stopping");

        await base.StopAsync(cancellationToken);

        _logger.LogInformation("Matchmaking Service Has Stopped");
    }

    public override void Dispose()
    {
        Groups.Clear();
        ActiveMatches.Clear();

        foreach (ConcurrentQueue<double> queue in RecentQueueDurationSecondsSamplesPerPartition.Values)
            queue.Clear();

        base.Dispose();

        GC.SuppressFinalize(this);
    }

    private async Task RunMatchBroker(CancellationToken cancellationToken)
    {
        while (cancellationToken.IsCancellationRequested is false)
        {
            try
            {
                await Task.Delay(_settings.CurrentValue.MatchmakingCycleInterval, cancellationToken);
            }

            catch (OperationCanceledException)
            {
                break;
            }

            try
            {
                await ProcessBrokerCycle();
            }

            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            // A Single Broker Cycle Must Never Tear Down The Host (As Per The Default BackgroundServiceExceptionBehavior == StopHost)
            catch (Exception exception)
            {
                // Log And Continue With The Next Cycle
                _logger.LogError(exception, "Matchmaking Broker Cycle Failed; Continuing With The Next Cycle");
            }
        }
    }

    /// <summary>
    ///     Runs a single match broker cycle.
    ///     Each match is spawned in isolation via <see cref="TrySpawnMatch"/> so that the failure of one match cannot abort the others or the cycle.
    /// </summary>
    private async Task ProcessBrokerCycle()
    {
        MatchmakingSettings settings = _settings.CurrentValue;

        if (settings.Enabled is false)
            return;

        // Get All Queued Groups (Groups With A Non-NULL QueueStartTime And Not Already Matched)
        List<MatchmakingGroup> queuedGroups = [.. Groups.Values
            .Where(group => group.QueueStartTime is not null && group.MatchedUp is false)
            .OrderBy(group => group.QueueStartTime)];

        if (queuedGroups.Count == 0)
            return;

        // Spawn Bot Matches Immediately (Bot Groups Bypass The Regular Match Broker Cycles)
        List<MatchmakingGroup> botGroups = [.. queuedGroups.Where(group => group.Information.GroupType == ChatProtocol.TMMType.TMM_TYPE_COOP)];

        foreach (MatchmakingGroup botGroup in botGroups)
            await TrySpawnMatch(MatchmakingMatch.FromBotGroup(botGroup));

        // Run The Regular Broker Cycle For Non-Bot Groups
        List<MatchmakingGroup> regularGroups = [.. queuedGroups
            .Where(group => group.Information.GroupType != ChatProtocol.TMMType.TMM_TYPE_COOP && group.MatchedUp is false)];

        if (regularGroups.Count == 0)
            return;

        IReadOnlyList<MatchmakingMatch> matches = MatchmakingAlgorithm.RunMatchBrokerCycle(regularGroups, settings);

        // Spawn Each Match In Isolation
        int spawnedMatchCount = 0;

        foreach (MatchmakingMatch match in matches)
        {
            if (await TrySpawnMatch(match))
                spawnedMatchCount++;
        }

        if (matches.Count > 0)
            _logger.LogInformation(@"Broker Cycle Complete: {SpawnedMatchCount} Of {MatchCount} Match(es) Spawned", spawnedMatchCount, matches.Count);

        // Send A Queue Time Update To All Still-Queued Groups
        BroadcastQueueDurationEstimate(queuedGroups.Where(group => group.MatchedUp is false).ToList());
    }

    /// <summary>
    ///     Spawns a single match, isolating any failure so that it cannot abort sibling matches or the broker cycle.
    ///     The match's groups are first re-validated at the commitment point, as a group can leave the queue or lose a member between the broker cycle snapshot and the spawn; a match that fails the re-validation, or which a player leaves while its server is looked for, is cancelled and its remaining groups are returned to the queue.
    ///     When no server is available, the players are notified with a "No Servers Found" message and their groups are returned to the queue.
    ///     When the spawn fails unexpectedly, the failure is logged and the match's groups are returned to the queue so the broker re-matches them on a later cycle, without misreporting the failure to the players as a server-availability problem.
    /// </summary>
    internal async Task<bool> TrySpawnMatch(MatchmakingMatch match)
    {
        try
        {
            if (TryClaimMatchGroups(match) is false)
            {
                _logger.LogInformation(@"Match GUID {MatchGUID} Was Cancelled Before Spawning Because A Group Left The Queue Or Changed Composition", match.GUID);

                ReturnMatchGroupsToQueue(match);

                return false;
            }

            // Record The Matched Groups' Waits For The Queue Time Estimate (Bot Matches Spawn Instantly And Would Skew It)
            if (match.IsBotMatch is false)
                RecordQueueDuration(match);

            bool spawned = await SpawnMatch(match);

            if (spawned is false)
                ReturnMatchGroupsToQueue(match);

            return spawned;
        }

        catch (Exception exception)
        {
            _logger.LogError(exception, @"Failed To Spawn Match GUID {MatchGUID} With {PlayerCount} Player(s); Returning Its Groups To Queue", match.GUID, match.GetAllPlayers().Count());

            ActiveMatches.TryRemove(match.GUID, out _);

            ReturnMatchGroupsToQueue(match);

            return false;
        }
    }

    /// <summary>
    ///     The maximum number of recent queue duration samples retained for the queue time estimate.
    /// </summary>
    private const int MaximumRecentQueueDurationSamples = 20;

    /// <summary>
    ///     The queue durations of the most recently matched groups per queue type partition, used to estimate the queue time reported to clients.
    /// </summary>
    internal static readonly ConcurrentDictionary<QueueType, ConcurrentQueue<double>> RecentQueueDurationSecondsSamplesPerPartition = new ()
    {
        [QueueType.COOP]     = new (),
        [QueueType.Caldavar] = new (),
        [QueueType.MidWars]  = new (),
        [QueueType.RiftWars] = new ()
    };

    /// <summary>
    ///     Resolves the matchmaking queue type partition for a group from its group type and game type.
    ///     Only the game modes that are queueable on this deployment are mapped.
    ///     The game types are those declared for the configured maps ("caldavar", "midwars", "riftwars") in "MatchmakingConfiguration.json", plus co-op bot matches via the group type.
    ///     Any other game type has no queue time and is rejected.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">
    ///     Thrown when the game type does not correspond to a queue type partition.
    /// </exception>
    public static QueueType GetQueueTypePartition(ChatProtocol.TMMType groupType, ChatProtocol.TMMGameType gameType)
    {
        if (groupType is ChatProtocol.TMMType.TMM_TYPE_COOP)
            return QueueType.COOP;

        // The Arms Mirror The Per-Map "GameTypes" Declared In "MatchmakingConfiguration.json"; Any Game Type Not Queueable There Has No Queue Time And Is Rejected
        return gameType switch
        {
            ChatProtocol.TMMGameType.TMM_GAME_TYPE_CAMPAIGN_NORMAL or
            ChatProtocol.TMMGameType.TMM_GAME_TYPE_CAMPAIGN_CASUAL => QueueType.Caldavar,

            ChatProtocol.TMMGameType.TMM_GAME_TYPE_MIDWARS         => QueueType.MidWars,

            ChatProtocol.TMMGameType.TMM_GAME_TYPE_RIFTWARS        => QueueType.RiftWars,

            _                                                      => throw new ArgumentOutOfRangeException(nameof(gameType), @$"Unsupported Game Type ""{gameType}""")
        };
    }

    /// <summary>
    ///     Calculates the estimated queue duration in seconds for a specific queue type partition.
    ///     Uses the average of the most recently matched groups (up to <see cref="MaximumRecentQueueDurationSamples"/>, falling back to the average wait time of groups currently in the queue if no history is available.
    /// </summary>
    public static int GetEstimatedQueueDurationSeconds(QueueType partition)
    {
        if (RecentQueueDurationSecondsSamplesPerPartition.TryGetValue(partition, out ConcurrentQueue<double>? samples) && samples.IsEmpty is false)
            return (int) samples.Average();

        List<MatchmakingGroup> activeQueuedGroups = [.. Groups.Values
            .Where(group => group.QueueStartTime is not null && GetQueueTypePartition(group.Information.GroupType, group.Information.GameType) == partition)];

        if (activeQueuedGroups.Count > 0)
            return (int) activeQueuedGroups.Average(group => group.QueueDuration.TotalSeconds);

        return 0;
    }

    /// <summary>
    ///     Records the queue duration of each group in a spawned match for the queue duration estimate.
    /// </summary>
    internal static void RecordQueueDuration(MatchmakingMatch match)
    {
        QueueType partition = match.QueueType;

        if (RecentQueueDurationSecondsSamplesPerPartition.TryGetValue(partition, out ConcurrentQueue<double>? samples))
        {
            foreach (MatchmakingGroup group in match.GetAllGroups())
            {
                samples.Enqueue(group.QueueDuration.TotalSeconds);

                while (samples.Count > MaximumRecentQueueDurationSamples)
                    samples.TryDequeue(out _);
            }
        }
    }

    /// <summary>
    ///     Re-validates every group in a proposed match at the commitment point, confirming that each group is still queued and that every PvP team is still full.
    ///     Once the claim succeeds, a user request to leave the queue is refused, so the roster the match server receives reflects the players who are still committed.
    /// </summary>
    internal static bool TryClaimMatchGroups(MatchmakingMatch match)
    {
        foreach (MatchmakingGroup group in match.GetAllGroups())
            if (group.TryClaimForMatch() is false)
                return false;

        // A Bot Match Has No Fixed Human Roster Size, While A PvP Match Must Still Have Full Teams
        if (match.IsBotMatch is false && match.GetAllTeams().Any(team => team.PlayerCount != team.TeamSize))
            return false;

        return true;
    }

    /// <summary>
    ///     Returns every group in a match to the queue by clearing its matched-up state, so that the broker re-matches it on a subsequent cycle.
    /// </summary>
    private static void ReturnMatchGroupsToQueue(MatchmakingMatch match)
    {
        foreach (MatchmakingGroup group in match.GetAllGroups())
        {
            group.MatchedUp = false;
            group.AssignedMatchGUID = null;
            group.AssignedTeamGUID = null;
            group.AssignedLeaderAccountID = null;
        }
    }

    /// <summary>
    ///     Cleans up every active match hosted by the given server, or only the one with the given correlation ID, when there is one. Removes each match from the active matches registry and returns its groups to an available, re-queueable state.
    ///     Invoked when a match ends, is abandoned, is aborted, or is refused. Safe to call more than once for the same server, as subsequent calls find no remaining match and do nothing.
    /// </summary>
    public static void CleanUpMatchesForServer(int serverID, int? correlationID = null)
    {
        foreach (MatchmakingMatch match in ActiveMatches.Values.Where(match => match.AssignedServerID == serverID && (correlationID is null || match.CorrelationID == correlationID)).ToList())
        {
            ActiveMatches.TryRemove(match.GUID, out _);

            ReturnMatchGroupsToAvailableState(match, unannounced: match.TryAbandonUnannounced());
        }
    }

    /// <summary>
    ///     Cleans up, as <see cref="CleanUpMatchesForServer"/> does, every active match which was given to the match server through the given chat session and has not been announced.
    ///     Invoked once that chat session has lost its entry in the pool, after which such a match can never be announced, because a match server handles the order to create a match in one go, and announces the match on the connection which brought the order.
    ///     A match which was announced is left alone, because its match server hosts it whether it is connected or not.
    /// </summary>
    public static void ReleaseUnannouncedMatches(MatchServerChatSession session)
    {
        foreach (MatchmakingMatch match in ActiveMatches.Values.Where(match => match.ServerSession == session).ToList())
        {
            if (match.TryAbandonUnannounced() is false)
                continue;

            ActiveMatches.TryRemove(match.GUID, out _);

            ReturnMatchGroupsToAvailableState(match, unannounced: true);

            Log.Warning(@"Released Match GUID {MatchGUID} From Match Server ID ""{MatchServerID}"", Whose Chat Session Ended Before It Announced The Match", match.GUID, match.AssignedServerID);
        }
    }

    /// <summary>
    ///     Cleans up, as <see cref="CleanUpMatchesForServer"/> does, every active match which the given server has announced, returning those matches.
    ///     Invoked when the server reports that it has reset, because its abandonment of such a match can be lost, as when its process was killed mid-match and then respawned, and the match would otherwise keep the server out of matchmaking.
    ///     A match which the server has not announced yet is kept, because the server still reports IDLE until it has set that match up.
    /// </summary>
    public static List<MatchmakingMatch> CleanUpAnnouncedMatchesForServer(int serverID)
    {
        List<MatchmakingMatch> announcedMatches = [.. GetAnnouncedMatches(serverID)];

        foreach (MatchmakingMatch match in announcedMatches)
        {
            ActiveMatches.TryRemove(match.GUID, out _);

            ReturnMatchGroupsToAvailableState(match, unannounced: false);
        }

        return announcedMatches;
    }

    /// <summary>
    ///     Returns every active match which the given server has announced.
    /// </summary>
    public static IEnumerable<MatchmakingMatch> GetAnnouncedMatches(int serverID)
        => ActiveMatches.Values.Where(match => match.AssignedServerID == serverID && match.State is MatchmakingMatchState.ServerAllocated);

    /// <summary>
    ///     Returns each group in an ended, abandoned, or aborted match to an available, re-queueable state, leaving alone every group which no longer belongs to the match.
    ///     A group which queued alone was dropped when its match was found, and a pre-made party is kept alive, whatever remains of it, so it can re-queue together.
    ///     The players of an unannounced match are told that its match server could not be joined, because nothing else takes their game clients off the "match found" screen.
    /// </summary>
    private static void ReturnMatchGroupsToAvailableState(MatchmakingMatch match, bool unannounced)
    {
        void Release(MatchmakingGroupMember member)
            => member.Session.SendMatchServerNotIdle(match.ArrangedMatchType, match.CorrelationID, match.ServerAddress ?? string.Empty, match.ServerPort ?? 0);

        foreach (MatchmakingGroup group in match.GetAllGroups())
            group.ReturnFromMatch(match.GUID, unannounced ? Release : null);
    }

    /// <summary>
    ///     Spawns a match by allocating a server and sending CreateMatch to the game server.
    ///     The players are told at once that a match was found, and are only sent to it once the match server announces it, which is when it can accept them.
    /// </summary>
    private async Task<bool> SpawnMatch(MatchmakingMatch match)
    {
        // Find An Available Server And Its Chat Session
        (MatchServer? server, MatchServerChatSession? serverSession) = await FindAvailableServerWithSession(match);

        if (server is null || serverSession is null)
        {
            _logger.LogWarning(@"No Available Server Found For Match GUID {MatchGUID}", match.GUID);

            SendNoServersFound(match);

            return false;
        }

        return SpawnMatchOnServer(match, server, serverSession);
    }

    /// <summary>
    ///     Assigns the match server to the match and gives it the match through the given chat session, and releases the match again when that chat session has lost its entry in the pool meanwhile.
    ///     Returns <see langword="false"/> when a player has left the match since its groups were claimed, in which case the match is not given to the match server.
    /// </summary>
    internal bool SpawnMatchOnServer(MatchmakingMatch match, MatchServer server, MatchServerChatSession serverSession)
    {
        // Assign Server To Match
        match.AssignedServerID = server.ID;
        match.ServerAddress = server.IPAddress;
        match.ServerPort = (ushort)server.Port;

        lock (match.StateLock)
        {
            if (GiveMatchToServer(match, server, serverSession) is false)
                return false;
        }

        // A Session Which Loses Its Entry In The Pool Only Releases The Matches Which Are In The Registry By Then, So One Which Lost It Before This Match Was There Is Looked For Here
        if (Context.MatchServerChatSessions.GetValueOrDefault(server.ID) != serverSession)
            ReleaseUnannouncedMatches(serverSession);

        return true;
    }

    /// <summary>
    ///     Records the match as active, sends it to the match server which was assigned to it, and tells its players, while the caller holds the match's <see cref="MatchmakingMatch.StateLock"/>.
    ///     Returns <see langword="false"/>, and gives the match to nobody, when a player has left it since its groups were claimed.
    /// </summary>
    private bool GiveMatchToServer(MatchmakingMatch match, MatchServer server, MatchServerChatSession serverSession)
    {
        match.State = MatchmakingMatchState.ServerAllocating;
        match.ServerSession = serverSession;

        // Report The Allocated Server's Actual Region To The Players
        if (string.IsNullOrWhiteSpace(server.Location) is false)
            match.SelectedRegion = server.Location;

        // Store Match In Active Matches Registry
        ActiveMatches.TryAdd(match.GUID, match);

        // Snapshot The Roster Which CreateMatch Commits, So That A Player Who Leaves Their Group Or The Chat Server Before The Match Is Announced Is Still Locked To It, And Is Sent To It Unless They Gave It Up
        match.CommitRoster();

        ChatBuffer createMatch = BuildCreateMatch(match);

        // A Player Who Has Left While The Match Server Was Looked For Is Missing From The Roster And CreateMatch, And The Check Follows Both, So That A Player Who Leaves After It Is In Both
        if (TryClaimMatchGroups(match) is false)
        {
            _logger.LogInformation(@"Match GUID {MatchGUID} Was Not Given To Match Server ID ""{MatchServerID}"" Because A Group Left The Queue Or Changed Composition", match.GUID, server.ID);

            match.State = MatchmakingMatchState.Abandoned;

            ActiveMatches.TryRemove(match.GUID, out _);

            return false;
        }

        // Send CreateMatch Command To The Game Server
        serverSession.Send(createMatch);

        _logger.LogInformation(@"CreateMatch Sent: MatchGUID={MatchGUID}, ServerID={MatchServerID}, Server={MatchServerAddress}:{MatchServerPort}",
            match.GUID, server.ID, match.ServerAddress, match.ServerPort);

        // Send Leave Queue Notification To Dismiss The Client's Queue Timer
        ChatBuffer leaveQueue = new ();

        leaveQueue.WriteCommand(ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_LEAVE_QUEUE);

        foreach (MatchmakingGroupMember member in match.GetAllPlayers())
            member.Session.Send(leaveQueue);

        // Send Player Notifications
        SendMatchFoundUpdate(match, match.CorrelationID);
        SendFoundServerUpdate(match);

        // Settle Each Matched Group's Post-Matchup State And Mark Its Members As In-Game
        // The Match Roster Has Already Been Committed To The Match Server (As Per CreateMatch), So This Loop Is Purely Post-Commit Book-Keeping; A Player Who Drops Out Now Is Handled Downstream By The Match Server's Wait-For-Players Logic And The Resulting MatchAbandoned Signal
        // Each Group Is Handled Individually So That An Exception While Settling One Group Does Not Skip The Remaining Groups
        foreach (MatchmakingGroup group in match.GetAllGroups())
        {
            try
            {
                group.QueueStartTime = null;

                foreach (MatchmakingGroupMember member in group.Members)
                    member.IsInGame = true;

                // If Every Member Disconnected During Server Allocation The Group Will Have Been Disbanded, Leaving Nothing To Settle Or Notify
                if (group.Members.Count is 0)
                    continue;

                // A Solo Queue Group Does Not Persist Once The Match Starts; Disband It Server-Side (The Client Implicitly Drops It When It Connects To The Match), So No Update Is Broadcast
                if (group.Members.Count is 1)
                {
                    group.Unregister();

                    continue;
                }

                // A Premade Party Stays Alive On The Client After A Match Is Found, So Reset The Leader To Not-Ready And Broadcast The Update
                // Without This, The Client's Matchmaking Loading Overlay Remains Visible And Covers The Match Lobby Interface
                group.UnloadAndUnreadyMembers();

                group.MulticastUpdate(group.Leader.Account.ID, ChatProtocol.TMMUpdateType.TMM_PARTIAL_GROUP_UPDATE);
            }

            catch (Exception exception)
            {
                _logger.LogError(exception, @"Failed Post-Matchup Handling For Group GUID {GroupGUID} In Match GUID {MatchGUID}", group.GUID, match.GUID);
            }
        }

        match.State = MatchmakingMatchState.WaitingForPlayers;

        _logger.LogInformation(@"Match Notifications Sent: GUID={MatchGUID}, Server={MatchServerAddress}:{MatchServerPort}",
            match.GUID, server.IPAddress, server.Port);

        return true;
    }

    /// <summary>
    ///     Builds NET_CHAT_GS_CREATE_MATCH (0x1502), which tells the game server to set up the match.
    /// </summary>
    private static ChatBuffer BuildCreateMatch(MatchmakingMatch match)
    {
        // Determine Match Type Using The Centralised Mapping On MatchmakingMatch
        byte matchType = (byte)match.ArrangedMatchType;

        // Build Match Settings String In Expected Format: mode:<string> map:<string> teamsize:<int> allheroes:true noleaver:<bool> spectators:<int>
        string matchSettings;

        if (match.IsBotMatch)
        {
            int humanPlayerCount = match.LegionTeam.PlayerCount;
            int botPlayerCount = match.TeamSize - humanPlayerCount;

            matchSettings = $"mode:botmatch casual:true map:{match.SelectedMap} teamsize:{match.TeamSize} allheroes:true noleaver:false spectators:{humanPlayerCount} randombots:{botPlayerCount}|{match.TeamSize}";
        }

        else
        {
            matchSettings = $"mode:{match.SelectedMode} map:{match.SelectedMap} teamsize:{match.TeamSize} allheroes:true noleaver:true spectators:{match.TeamSize * 2}";
        }

        ChatBuffer createMatch = new ();

        createMatch.WriteCommand(ChatProtocol.ChatServerToGameServer.NET_CHAT_GS_CREATE_MATCH);
        createMatch.WriteInt8(matchType);             // Match Type
        createMatch.WriteInt32(match.CorrelationID);  // Correlation ID (Returned In AnnounceMatch For Validation)
        createMatch.WriteInt32(0);                    // Unknown1
        createMatch.WriteInt32(Random.Shared.Next()); // Password
        createMatch.WriteString($"TMM Match #");      // Match Name Prefix
        createMatch.WriteString(matchSettings);       // Match Settings
        createMatch.WriteInt8(0);                     // Use New MMR System (FALSE)
        createMatch.WriteInt8(0);                     // Unknown3

        // Write Player Count
        int totalPlayers = match.LegionTeam.PlayerCount + (match.HellbourneTeam?.PlayerCount ?? 0);
        createMatch.WriteInt8(Convert.ToByte(totalPlayers));

        // Build A Lookup From Each Member To Their Group Index (Continuous Across Both Teams)
        Dictionary<MatchmakingGroupMember, byte> memberGroupIndices = [];
        byte groupIndex = 0;

        foreach (MatchmakingGroup group in match.LegionTeam.Groups)
        {
            foreach (MatchmakingGroupMember member in group.Members)
                memberGroupIndices[member] = groupIndex;

            groupIndex++;
        }

        if (match.HellbourneTeam is not null)
        {
            foreach (MatchmakingGroup group in match.HellbourneTeam.Groups)
            {
                foreach (MatchmakingGroupMember member in group.Members)
                    memberGroupIndices[member] = groupIndex;

                groupIndex++;
            }
        }

        // Write Players Sorted By TMR Ascending So That The Lowest-Rated Player Gets Slot 0 (Picks First)
        // And The Highest-Rated Player Gets The Last Slot (Picks Last)

        // Write Legion Players (Team 1)
        byte legionSlot = 0;

        foreach (MatchmakingGroupMember member in match.LegionTeam.GetAllMembers().OrderBy(member => member.TMR))
        {
            createMatch.WriteInt32(member.Account.ID);                   // Account ID
            createMatch.WriteInt8(1);                                    // Team (1 = Legion)
            createMatch.WriteInt8(legionSlot++);                         // Slot (Continuous Within Team)
            createMatch.WriteInt8(0);                                    // Social Bonus (0 = None)
            createMatch.WriteFloat32((float)member.MatchWinValue);       // Win MMR Delta
            createMatch.WriteFloat32((float)member.MatchLossValue);      // Loss MMR Delta
            createMatch.WriteInt8(Convert.ToByte(member.IsProvisional)); // Is Provisional
            createMatch.WriteInt8(memberGroupIndices[member]);           // Group Index (Continuous Across Teams)
            createMatch.WriteInt8(0);                                    // Benefit Value (0 = Normal)
        }

        // Write Hellbourne Players (Team 2) — Skipped For Bot Matches
        if (match.HellbourneTeam is not null)
        {
            byte hellbourneSlot = 0;

            foreach (MatchmakingGroupMember member in match.HellbourneTeam.GetAllMembers().OrderBy(member => member.TMR))
            {
                createMatch.WriteInt32(member.Account.ID);                   // Account ID
                createMatch.WriteInt8(2);                                    // Team (2 = Hellbourne)
                createMatch.WriteInt8(hellbourneSlot++);                     // Slot (Continuous Within Team)
                createMatch.WriteInt8(0);                                    // Social Bonus (0 = None)
                createMatch.WriteFloat32((float)member.MatchWinValue);       // Win MMR Delta
                createMatch.WriteFloat32((float)member.MatchLossValue);      // Loss MMR Delta
                createMatch.WriteInt8(Convert.ToByte(member.IsProvisional)); // Is Provisional
                createMatch.WriteInt8(memberGroupIndices[member]);           // Group Index (Continuous Across Teams)
                createMatch.WriteInt8(0);                                    // Benefit Value (0 = Normal)
            }
        }

        // Write Group IDs (Count And List Of Group IDs)
        // The C++ Code Sends These For The Chat Server To Track Which Groups To Notify
        // We Use The Deterministic Hash Of The GUID As The Group ID
        List<int> groupIDs = match.GetAllGroups().Select(group => group.GUID.GetDeterministicInt32Hash()).ToList();

        createMatch.WriteInt32(groupIDs.Count);

        foreach (int groupID in groupIDs)
            createMatch.WriteInt32(groupID);

        Log.Debug(@"CreateMatch Packet: MatchType={MatchType}, CorrelationID={CorrelationID}, PlayerCount={PlayerCount}, GroupCount={GroupCount}, PacketSize={PacketSize}",
            matchType, match.CorrelationID, totalPlayers, groupIDs.Count, createMatch.Size);

        return createMatch;
    }

    /// <summary>
    ///     Creates a MatchInformation object for caching, enabling player join tracking.
    ///     Called from "MatchAnnounce" when the game server provides the real match ID.
    /// </summary>
    public static MatchInformation CreateMatchInformation(MatchmakingMatch match, MatchServer server, int matchID)
    {
        // Determine Match Type Using The Centralised Mapping On MatchmakingMatch
        MatchType matchType = match.ArrangedMatchType;

        // Determine Match Mode From Mode Code
        PublicMatchMode matchMode = match.SelectedMode.ToLowerInvariant() switch
        {
            "ap" => PublicMatchMode.GAME_MODE_NORMAL,
            "nm" => PublicMatchMode.GAME_MODE_NORMAL,
            "sd" => PublicMatchMode.GAME_MODE_SINGLE_DRAFT,
            "rd" => PublicMatchMode.GAME_MODE_RANDOM_DRAFT,
            "bd" => PublicMatchMode.GAME_MODE_BANNING_DRAFT,
            "ar" => PublicMatchMode.GAME_MODE_ALL_RANDOM,
            "lp" => PublicMatchMode.GAME_MODE_LOCKPICK,
            "bb" => PublicMatchMode.GAME_MODE_BLIND_BAN,
            "hb" => PublicMatchMode.GAME_MODE_HEROBAN,
            "rb" => PublicMatchMode.GAME_MODE_REBORN,
            _    => PublicMatchMode.GAME_MODE_NORMAL
        };

        // Determine If Casual Mode
        bool isCasual = match.GameType
            is ChatProtocol.TMMGameType.TMM_GAME_TYPE_CASUAL
            or ChatProtocol.TMMGameType.TMM_GAME_TYPE_CAMPAIGN_CASUAL
            or ChatProtocol.TMMGameType.TMM_GAME_TYPE_REBORN_CASUAL;

        return new MatchInformation
        {
            MatchID = matchID,
            MatchName = $"TMM Match #{matchID:D10}",
            ServerID = server.ID,
            ServerName = server.Name,
            HostAccountName = server.HostAccountName,
            Map = match.SelectedMap,
            Version = match.GetAllGroups().Select(group => group.Information.ClientVersion).Distinct().Single(),
            IsCasual = isCasual,
            MatchType = matchType,
            MatchMode = matchMode,
            MaximumPlayersCount = match.TeamSize * 2
        };
    }

    /// <summary>
    ///     The maximum age of a match server's last status update before its chat session is treated as stale and the server is skipped for selection.
    ///     A healthy match server sends a status heartbeat at least once per minute, so this threshold tolerates a couple of missed heartbeats before excluding a server whose connection has gone quiet without being detected at the transport level (for example, a hung server process whose socket is still open).
    /// </summary>
    private static readonly TimeSpan MatchServerStatusFreshnessThreshold = TimeSpan.FromSeconds(150);

    /// <summary>
    ///     Finds an idle server for a match along with its chat session.
    ///     Servers already assigned to an active match are excluded, because the cached server status only changes once the server reports its new state, so without this exclusion two matches spawned in close succession would select the same idle server.
    ///     Candidates are ranked by regional proximity to the match's requested regions, so the closest available region is used when no requested region has an idle server.
    ///     Returns <see langword="null"/> if no unassigned, idle server with an active and recently-active session is found.
    /// </summary>
    private async Task<(MatchServer? Server, MatchServerChatSession? Session)> FindAvailableServerWithSession(MatchmakingMatch match)
    {
        List<MatchServer> servers = await _distributedCacheStore.GetMatchServers();

        HashSet<int> assignedServerIDs = [.. ActiveMatches.Values.Select(activeMatch => activeMatch.AssignedServerID).OfType<int>()];

        // Rank Unassigned, Idle Servers By Regional Proximity To The Match's Requested Regions
        List<MatchServer> candidateServers = [.. servers
            .Where(server => server.Status is ServerStatus.SERVER_STATUS_IDLE && assignedServerIDs.Contains(server.ID) is false)
            .OrderBy(server => RegionProximity.GetDistance(match.CommonGameRegions, server.Location))];

        // Find The Closest Candidate Server That Also Has An Active Chat Session
        foreach (MatchServer server in candidateServers)
        {
            if (Context.MatchServerChatSessions.TryGetValue(server.ID, out MatchServerChatSession? session))
            {
                // Skip A Server Whose Chat Session Has Gone Quiet (No Recent Status Heartbeat), Which Indicates A Stale Connection Not Yet Detected At The Transport Level
                if (DateTimeOffset.UtcNow - session.Metadata.LastStatusUpdate > MatchServerStatusFreshnessThreshold)
                {
                    _logger.LogWarning(@"Skipping Idle Server With A Stale Chat Session: ServerID={MatchServerID}, LastStatusUpdate={LastStatusUpdate}", server.ID, session.Metadata.LastStatusUpdate);

                    continue;
                }

                if (RegionProximity.GetDistance(match.CommonGameRegions, server.Location) > 0)
                    _logger.LogInformation(@"No Idle Server In Requested Regions {RequestedRegions}; Allocating Closest Idle Server In Region {MatchServerLocation} For Match GUID {MatchGUID}",
                        string.Join("|", match.CommonGameRegions), server.Location, match.GUID);

                _logger.LogDebug(@"Found Idle Server With Session: ServerID={MatchServerID}, ServerName={MatchServerName}", server.ID, server.Name);

                return (server, session);
            }

            _logger.LogDebug(@"Idle Server Has No Active Chat Session: ServerID={MatchServerID}", server.ID);
        }

        // No Idle Server With Active Session Found
        if (servers.Count == 0)
            _logger.LogWarning(@"No Idle Servers For Match GUID {MatchGUID}", match.GUID);

        else
            _logger.LogWarning(@"No Idle Servers With Active Sessions For Match GUID {MatchGUID} (Total Servers: {MatchServerCount})", match.GUID, servers.Count);

        return (null, null);
    }

    /// <summary>
    ///     Sends TMM_GROUP_NO_SERVERS_FOUND to all players in a match.
    /// </summary>
    private static void SendNoServersFound(MatchmakingMatch match)
    {
        ChatBuffer noServers = new ();

        noServers.WriteCommand(ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_QUEUE_UPDATE);
        noServers.WriteInt8(Convert.ToByte(ChatProtocol.TMMUpdateType.TMM_GROUP_NO_SERVERS_FOUND));

        foreach (MatchmakingGroupMember member in match.GetAllPlayers())
            member.Session.Send(noServers);
    }

    /// <summary>
    ///     Broadcasts the estimated queue duration to all queued groups.
    /// </summary>
    private static void BroadcastQueueDurationEstimate(List<MatchmakingGroup> queuedGroups)
    {
        if (queuedGroups.Count == 0)
            return;

        foreach (MatchmakingGroup group in queuedGroups)
        {
            QueueType partition = GetQueueTypePartition(group.Information.GroupType, group.Information.GameType);

            int estimatedQueueDurationSeconds = GetEstimatedQueueDurationSeconds(partition);

            ChatBuffer update = new ();

            update.WriteCommand(ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_QUEUE_UPDATE);
            update.WriteInt8(Convert.ToByte(ChatProtocol.TMMUpdateType.TMM_GROUP_QUEUE_UPDATE));
            update.WriteInt32(estimatedQueueDurationSeconds);

            foreach (MatchmakingGroupMember member in group.Members)
                member.Session.Send(update);
        }
    }

    /// <summary>
    ///     Sends MatchFoundUpdate (0x0D09) to all players in a match.
    /// </summary>
    private static void SendMatchFoundUpdate(MatchmakingMatch match, int matchID)
    {
        ChatBuffer matchFound = new ();

        matchFound.WriteCommand(ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_MATCH_FOUND_UPDATE);
        matchFound.WriteString(match.SelectedMap);
        matchFound.WriteInt8(Convert.ToByte(match.TeamSize));
        matchFound.WriteInt8(Convert.ToByte(match.GameType));
        matchFound.WriteString(match.SelectedMode);
        matchFound.WriteString(match.SelectedRegion);
        matchFound.WriteString($"Match #{matchID}");

        foreach (MatchmakingGroupMember member in match.GetAllPlayers())
            member.Session.Send(matchFound);
    }

    /// <summary>
    ///     Sends GroupQueueUpdate type=16 (TMM_GROUP_FOUND_SERVER) to all players.
    /// </summary>
    private static void SendFoundServerUpdate(MatchmakingMatch match)
    {
        ChatBuffer found = new ();

        found.WriteCommand(ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_QUEUE_UPDATE);
        found.WriteInt8(Convert.ToByte(ChatProtocol.TMMUpdateType.TMM_GROUP_FOUND_SERVER));

        foreach (MatchmakingGroupMember member in match.GetAllPlayers())
            member.Session.Send(found);
    }
}

/// <summary>
///     Identifies a matchmaking group member by either their account ID or their account name.
/// </summary>
public union MatchmakingGroupMemberIdentifier(int, string);
