namespace TRANSMUTANSTEIN.ChatServer.Services;

/// <summary>
///     Periodically reconciles the distributed cache of match servers and match server managers against the live in-memory chat sessions, removing cache entries that have had no live session for longer than a grace period.
///     This reaps hosts that registered through HTTP authentication but never completed (or lost) their chat handshake, and orphaned entries left behind when the chat server restarts, neither of which the per-session disconnect cleanup can catch.
///     The reconciliation treats the in-memory session pools as the authoritative record of live hosts, which holds for the single-instance chat server because those pools are process-local static state.
///     The grace period is <see cref="StaleGracePeriod"/>, except for a match server which may be hosting, whose grace period is longer (see <see cref="GetGracePeriod"/>).
///     Reaping a match server also releases its matches and starts the expiry of their match information.
///     The matches of a match server which has shut down are released too, although the master server has already removed its registration.
///     It also removes the copy-on-write masters, which have no chat session to reconcile, once their heartbeats to the master server are stale.
/// </summary>
public sealed class StaleHostReaper(IDatabase distributedCacheStore, ILogger<StaleHostReaper> logger) : BackgroundService
{
    private static readonly TimeSpan SweepInterval = TimeSpan.FromSeconds(60);

    /// <summary>
    ///     A grace period comfortably larger than the host reconnection window (approximately fifteen to forty-five seconds) so that briefly-disconnected or newly-authenticated hosts are not reaped before they establish or re-establish their chat session.
    /// </summary>
    internal static readonly TimeSpan StaleGracePeriod = TimeSpan.FromMinutes(2);

    /// <summary>
    ///     Returns how long the match server may have no live chat session before its registration is removed.
    ///     A match server which may be hosting is given as long as the match information of its match is kept once its chat connection has closed, because it can come back and finish its match until then, as after its machine was cut off.
    /// </summary>
    private static TimeSpan GetGracePeriod(MatchServer matchServer)
        => MatchServerChatSession.MayBeHostingWithStatus(matchServer.ID, matchServer.Status) ? DistributedCacheExtensions.MatchInformationLifetimeAfterTheMatch : StaleGracePeriod;

    /// <summary>
    ///     The maximum age of a match server's last status update before its chat session is treated as a hung "zombie" and forcibly terminated, even though its socket is still open.
    ///     A healthy match server sends a status heartbeat at least once per minute, so a server silent for this long has stopped functioning while still holding its socket.
    ///     The same limit applies to the last heartbeat of a copy-on-write master, which sends its heartbeats to the master server as often by default.
    /// </summary>
    internal static readonly TimeSpan MatchServerSessionStaleStateThreshold = TimeSpan.FromSeconds(175);

    /// <summary>
    ///     Determines whether a session is stale.
    ///     Stale means that the session's last status update, which is the last heartbeat for a copy-on-write master, is older than the given threshold, relative to the current instant.
    /// </summary>
    public static bool SessionIsStale(DateTimeOffset lastStatusUpdate, DateTimeOffset now, TimeSpan staleThreshold) => now - lastStatusUpdate > staleThreshold;

    /// <summary>
    ///     A cached host which was observed without a live chat session: the session cookie of its registration at the time, and the instant at which it was first observed missing.
    /// </summary>
    public readonly record struct MissingHost(string SessionCookie, DateTimeOffset FirstObservedMissing);

    /// <summary>
    ///     Guards the "first observed missing" marks, which an accepted handshake clears while a sweep may be reconciling them.
    /// </summary>
    private readonly Lock MissingHostsLock = new ();

    private Dictionary<int, MissingHost> MatchServersFirstObservedMissing { get; set; } = [];

    private Dictionary<int, MissingHost> MatchServerManagersFirstObservedMissing { get; set; } = [];

    /// <summary>
    ///     The number of gates which the hosts of each kind share, which is large enough that hosts whose handshakes coincide rarely share one.
    /// </summary>
    private const int GatesPerHostKind = 256;

    /// <summary>
    ///     The gates which keep a host's handshake, from its check of the host's registration to its entry in the pool, apart from the reaping of the host, from the check of the pool to the end of the host's removal, so that either the reaper finds the host's session in the pool or the handshake finds no registration.
    ///     The hosts of each kind share a fixed number of gates, chosen by their IDs, so that a handshake with a made-up ID adds none.
    ///     Hosts which share a gate only wait for each other, because nothing holds two gates.
    ///     The gates are static because the pools which they guard are too.
    /// </summary>
    private static readonly SemaphoreSlim[] MatchServerGates = CreateGates();

    private static readonly SemaphoreSlim[] MatchServerManagerGates = CreateGates();

    private static SemaphoreSlim[] CreateGates() => [.. Enumerable.Range(0, GatesPerHostKind).Select(index => new SemaphoreSlim(1, 1))];

    /// <summary>
    ///     Enters the gate of the match server, once no handshake or reaping holds it, and returns the pass which leaves the gate when disposed.
    /// </summary>
    public static Task<GatePass> EnterMatchServerGate(int matchServerID) => EnterGate(MatchServerGates, matchServerID);

    /// <summary>
    ///     Enters the gate of the match server manager, once no handshake or reaping holds it, and returns the pass which leaves the gate when disposed.
    /// </summary>
    public static Task<GatePass> EnterMatchServerManagerGate(int matchServerManagerID) => EnterGate(MatchServerManagerGates, matchServerManagerID);

    private static async Task<GatePass> EnterGate(SemaphoreSlim[] gates, int hostID)
    {
        SemaphoreSlim gate = ChooseGate(gates, hostID);

        await gate.WaitAsync();

        return new GatePass(gate);
    }

    /// <summary>
    ///     Enters the gate of the host if nothing holds it, and returns the pass which leaves the gate when disposed, or <see langword="null"/> when the gate is taken.
    ///     The reaper never waits for a gate, so that a handshake which is held up delays neither the reaping of the other hosts nor the stop of the chat server.
    /// </summary>
    private static GatePass? TryEnterGate(SemaphoreSlim[] gates, int hostID)
    {
        SemaphoreSlim gate = ChooseGate(gates, hostID);

        return gate.Wait(TimeSpan.Zero) ? new GatePass(gate) : null;
    }

    /// <summary>
    ///     Chooses the gate of the host by its ID, which may be negative, because a handshake enters the gate before its ID is checked.
    /// </summary>
    private static SemaphoreSlim ChooseGate(SemaphoreSlim[] gates, int hostID) => gates[(uint) hostID % gates.Length];

    /// <summary>
    ///     A pass through a host's gate, which leaves the gate when it is first disposed, so that a handshake can leave the gate as soon as its session is in the pool.
    /// </summary>
    public sealed class GatePass(SemaphoreSlim gate) : IDisposable
    {
        private int Left;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref Left, 1) is 0)
                gate.Release();
        }
    }

    /// <summary>
    ///     Forgets that the match server was observed missing, because its accepted handshake shows that it is running, so that a later absence is reaped only after a full grace period, even when no sweep saw the session in between.
    /// </summary>
    public void ForgetMissingMatchServer(int matchServerID)
    {
        lock (MissingHostsLock)
            MatchServersFirstObservedMissing.Remove(matchServerID);
    }

    /// <summary>
    ///     Forgets that the match server manager was observed missing, because its accepted handshake shows that it is running, so that a later absence is reaped only after a full grace period, even when no sweep saw the session in between.
    /// </summary>
    public void ForgetMissingMatchServerManager(int matchServerManagerID)
    {
        lock (MissingHostsLock)
            MatchServerManagersFirstObservedMissing.Remove(matchServerManagerID);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Wait For One Interval Before The First Sweep So That The Cache Has Settled After Startup
        try { await Task.Delay(SweepInterval, stoppingToken); } catch (OperationCanceledException) { return; }

        while (stoppingToken.IsCancellationRequested is false)
        {
            try
            {
                await Sweep(DateTimeOffset.UtcNow);
            }

            catch (Exception exception)
            {
                logger.LogError(exception, "Stale Host Reaper Sweep Failed");
            }

            try { await Task.Delay(SweepInterval, stoppingToken); } catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>
    ///     Terminates the zombie match server sessions, reaps the cached hosts which have had no live chat session for longer than their grace periods, and reaps the copy-on-write masters whose heartbeats are stale, as of the given instant.
    ///     Reaping a match server releases its matches and starts the expiry of their match information, and the matches of a match server which has shut down are released too.
    /// </summary>
    internal async Task Sweep(DateTimeOffset now)
    {
        // Terminate Zombie Match Server Sessions Before Reconciling: A Hung Match Server Whose Socket Is Still Open Keeps Its Chat Session In The Pool (So It Is Never Reaped As Absent) But Has Stopped Sending Status Updates, So It Is Perpetually Skipped On Matchmaking Selection As Stale And Lingers As A Dead-But-Present Entry That Can Never Host A Match Until Its Socket Eventually Drops
        // Doing So Removes The Zombie Match Server Session From The In-Memory Match Server Pool And Closes Its Connection, So The Stale Server Is No Longer Considered As A Candidate For Matchmaking
        // A Match Server Which May Be Hosting Keeps Its Registration, So That It Can Connect Again And Finish Its Match Once It Resumes, And Is Reaped Like Any Other Host Without A Session If It Does Not Within Its Grace Period
        // Any Other Match Server Is Told To Quit, Which It Does If It Resumes, And Its Registration Is Removed At Once
        foreach (MatchServerChatSession zombieMatchServerSession in Context.MatchServerChatSessions.Values.Where(session => session.Metadata is not null && SessionIsStale(session.Metadata.LastStatusUpdate, now, MatchServerSessionStaleStateThreshold)).ToList())
        {
            int zombieMatchServerID = zombieMatchServerSession.Metadata.ServerID;

            // The Gate Keeps The Match Server's Handshake From Checking Its Registration Between The Check Of The Pool And The End Of The Removal
            using GatePass? gatePass = TryEnterGate(MatchServerGates, zombieMatchServerID);

            // A Taken Gate Means That A Handshake Is In Progress, So The Session Is Left For The Next Sweep
            if (gatePass is null)
                continue;

            // A Session Which Has Been Superseded Or Has Closed Since It Was Judged Stale Has Nothing Left To Terminate
            if (Context.MatchServerChatSessions.GetValueOrDefault(zombieMatchServerID) != zombieMatchServerSession)
                continue;

            logger.LogWarning(@"Terminating Stale Match Server Session ID ""{MatchServerID}"" Which Has Not Sent A Status Update Since ""{LastStatusUpdate}""", zombieMatchServerID, zombieMatchServerSession.Metadata.LastStatusUpdate);

            await zombieMatchServerSession.Terminate(distributedCacheStore);
        }

        // Reconcile Match Servers
        List<MatchServer> matchServers = await distributedCacheStore.GetMatchServers();

        List<int> staleMatchServerIDs;

        lock (MissingHostsLock)
        {
            (staleMatchServerIDs, MatchServersFirstObservedMissing) = Reconcile(
                matchServers.Select(matchServer => (matchServer.ID, matchServer.Cookie, GetGracePeriod(matchServer))), Context.MatchServerChatSessions.Keys, MatchServersFirstObservedMissing, now);
        }

        foreach (int matchServerID in staleMatchServerIDs)
        {
            // The Gate Keeps The Match Server's Handshake From Checking Its Registration Between The Check Of The Pool And The End Of The Removal
            using GatePass? gatePass = TryEnterGate(MatchServerGates, matchServerID);

            // A Taken Gate Means That A Handshake Is In Progress, So The Match Server Is Left For The Next Sweep, Into Which Its Mark Is Carried
            if (gatePass is null)
                continue;

            // A Match Server Whose Handshake Was Accepted Since It Was Judged Stale Is Running, So It Is Not Reaped
            if (Context.MatchServerChatSessions.ContainsKey(matchServerID))
                continue;

            // Only The Registration Which Was Judged Stale Is Removed, So That A Match Server Which Registered Again In The Meantime Keeps Its New Registration
            RegistrationRemoval removal = await distributedCacheStore.RemoveMatchServerRegistration(matchServers.Single(matchServer => matchServer.ID == matchServerID));

            if (removal is RegistrationRemoval.Removed)
            {
                logger.LogInformation(@"Reaped Stale Match Server ID ""{MatchServerID}"" Which Has Had No Live Chat Session For Longer Than Its Grace Period", matchServerID);

                // A Match Server Which Never Comes Back Never Abandons Its Matches, So They Are Released, And Their Match Information Expires, Even When This Chat Server Never Saw Its Chat Connection Close
                foreach (MatchmakingMatch releasedMatch in MatchmakingService.CleanUpMatchesForServer(matchServerID))
                    logger.LogWarning(@"Released Match GUID {MatchGUID} From Match Server ID ""{MatchServerID}"", Which Was Reaped Without Abandoning It", releasedMatch.GUID, matchServerID);

                await distributedCacheStore.ExpireMatchInformationOfMatchServer(matchServerID);
            }

            else
            {
                logger.LogInformation(@"Stale Match Server ID ""{MatchServerID}"" Was Not Reaped ({RegistrationRemoval}), Because Its Registration Was Gone Or No Longer Carried The Session Cookie Which Was Judged", matchServerID, removal);
            }
        }

        // Release The Matches Of The Match Servers Which Have Shut Down: The Master Server Removes The Registration Of A Match Server Which Exits In An Orderly Way, So Its Matches Are Not Found By Its Registration
        List<int> unregisteredMatchServerIDs = [.. MatchmakingService.ActiveMatches.Values
            .Select(match => match.AssignedServerID).OfType<int>().Except(matchServers.Select(matchServer => matchServer.ID))];

        foreach (int matchServerID in unregisteredMatchServerIDs)
        {
            // The Gate Keeps The Match Server's Handshake From Being Accepted Between The Checks And The Release
            using GatePass? gatePass = TryEnterGate(MatchServerGates, matchServerID);

            // A Taken Gate Means That A Handshake Is In Progress, So The Matches Are Left For The Next Sweep
            if (gatePass is null)
                continue;

            // A Connected Match Server Is Running, And One Which Is Only Registered Can Connect Again And Finish Its Match, So Either Keeps Its Matches
            if (Context.MatchServerChatSessions.ContainsKey(matchServerID) || await distributedCacheStore.GetMatchServerByID(matchServerID) is not null)
                continue;

            foreach (MatchmakingMatch releasedMatch in MatchmakingService.CleanUpMatchesForServer(matchServerID))
                logger.LogWarning(@"Released Match GUID {MatchGUID} From Match Server ID ""{MatchServerID}"", Which Has Neither A Registration Nor A Chat Session, Without Abandoning It", releasedMatch.GUID, matchServerID);
        }

        // Reconcile Match Server Managers
        List<MatchServerManager> matchServerManagers = await distributedCacheStore.GetMatchServerManagers();

        List<int> staleMatchServerManagerIDs;

        lock (MissingHostsLock)
        {
            (staleMatchServerManagerIDs, MatchServerManagersFirstObservedMissing) = Reconcile(
                matchServerManagers.Select(matchServerManager => (matchServerManager.ID, matchServerManager.Cookie, StaleGracePeriod)), Context.MatchServerManagerChatSessions.Keys, MatchServerManagersFirstObservedMissing, now);
        }

        foreach (int matchServerManagerID in staleMatchServerManagerIDs)
        {
            // The Gate Keeps The Match Server Manager's Handshake From Checking Its Registration Between The Check Of The Pool And The End Of The Removal
            using GatePass? gatePass = TryEnterGate(MatchServerManagerGates, matchServerManagerID);

            // A Taken Gate Means That A Handshake Is In Progress, So The Match Server Manager Is Left For The Next Sweep, Into Which Its Mark Is Carried
            if (gatePass is null)
                continue;

            // A Match Server Manager Whose Handshake Was Accepted Since It Was Judged Stale Is Running, So It Is Not Reaped
            if (Context.MatchServerManagerChatSessions.ContainsKey(matchServerManagerID))
                continue;

            // Only The Registration Which Was Judged Stale Is Removed, So That A Match Server Manager Which Registered Again In The Meantime Keeps Its New Registration
            RegistrationRemoval removal = await distributedCacheStore.RemoveMatchServerManagerRegistration(matchServerManagers.Single(matchServerManager => matchServerManager.ID == matchServerManagerID));

            if (removal is RegistrationRemoval.Removed)
                logger.LogInformation(@"Reaped Stale Match Server Manager ID ""{MatchServerManagerID}"" Which Has Had No Live Chat Session For Longer Than The Grace Period", matchServerManagerID);

            else
                logger.LogInformation(@"Stale Match Server Manager ID ""{MatchServerManagerID}"" Was Not Reaped ({RegistrationRemoval}), Because Its Registration Was Gone Or No Longer Carried The Session Cookie Which Was Judged", matchServerManagerID, removal);
        }

        // Reap Stale Copy-On-Write Masters: A Copy-On-Write Master Has No Chat Session To Reconcile, So Its Heartbeat To The Master Server Is Its Only Sign Of Life, And It Outlives Its Manager Like A Match Server Does
        // A Copy-On-Write Master Which Is Still Running When Reaped Is Told To Authenticate Again On Its Next Heartbeat, And Is Registered Again
        List<CopyOnWriteMaster> staleCopyOnWriteMasters = [.. (await distributedCacheStore.GetCopyOnWriteMasters())
            .Where(copyOnWriteMaster => SessionIsStale(copyOnWriteMaster.TimestampLastHeartbeat, now, MatchServerSessionStaleStateThreshold))];

        foreach (CopyOnWriteMaster staleCopyOnWriteMaster in staleCopyOnWriteMasters)
        {
            logger.LogInformation(@"Reaping Stale Copy-On-Write Master ID ""{CopyOnWriteMasterID}"" For Host Account ""{HostAccountName}"" Which Has Not Sent A Heartbeat Since ""{LastHeartbeat}""",
                staleCopyOnWriteMaster.ID, staleCopyOnWriteMaster.HostAccountName, staleCopyOnWriteMaster.TimestampLastHeartbeat);

            await distributedCacheStore.RemoveCopyOnWriteMaster(staleCopyOnWriteMaster.HostAccountName);
        }
    }

    /// <summary>
    ///     Determines which cached host identifiers should be reaped: those without a live in-memory session that have remained missing for at least their grace period.
    ///     Returns the identifiers to reap and the next "first observed missing" map to carry into the following sweep, so that an entry must be continuously missing across the grace period, under the same registration, before it is removed.
    ///     The mark of a host to reap is carried too, so that a host which the sweep leaves is reaped by the next one, and is dropped once the host is no longer in the distributed cache.
    /// </summary>
    /// <param name="cachedHosts">The identifiers of the hosts currently present in the distributed cache, each with the session cookie of its registration, and with the duration for which it must remain missing before it is reaped.</param>
    /// <param name="liveIdentifiers">The host identifiers with a live in-memory chat session.</param>
    /// <param name="firstObservedMissing">The instant at which each currently-missing identifier was first observed to be missing, with the session cookie of its registration at the time, carried over from the previous sweep.</param>
    /// <param name="now">The current instant.</param>
    public static (List<int> ToReap, Dictionary<int, MissingHost> NextFirstObservedMissing) Reconcile
    (
        IEnumerable<(int Identifier, string SessionCookie, TimeSpan GracePeriod)> cachedHosts, IEnumerable<int> liveIdentifiers, IReadOnlyDictionary<int, MissingHost> firstObservedMissing, DateTimeOffset now
    )
    {
        HashSet<int> liveIdentifierSet = [.. liveIdentifiers];

        List<int> toReap = [];
        Dictionary<int, MissingHost> nextFirstObservedMissing = [];

        foreach ((int identifier, string sessionCookie, TimeSpan gracePeriod) in cachedHosts)
        {
            // A Live Session Exists, So The Host Is Not Stale; Any Pending Mark Is Cleared By Not Carrying It Forward
            if (liveIdentifierSet.Contains(identifier))
                continue;

            // A Registration Renewed Since The Host Was First Observed Missing, As That Of A Relaunched Host Is, Starts Its Grace Period Afresh
            DateTimeOffset observedMissingAt = firstObservedMissing.TryGetValue(identifier, out MissingHost previouslyObserved) && previouslyObserved.SessionCookie.Equals(sessionCookie)
                ? previouslyObserved.FirstObservedMissing
                : now;

            if (now - observedMissingAt >= gracePeriod)
                toReap.Add(identifier);

            nextFirstObservedMissing[identifier] = new MissingHost(sessionCookie, observedMissingAt);
        }

        return (toReap, nextFirstObservedMissing);
    }
}
