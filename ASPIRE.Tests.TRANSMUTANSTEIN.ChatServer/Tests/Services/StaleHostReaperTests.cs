namespace ASPIRE.Tests.TRANSMUTANSTEIN.ChatServer.Tests.Services;

/// <summary>
///     Tests for the reconciliation logic that decides which cached hosts the stale host reaper removes.
///     Also tests that reaping a match server manager leaves its copy-on-write master in place, that a copy-on-write master is reaped once its heartbeat is stale, that a host whose gate is taken is left for the next sweep, that a host which registers again after a sweep has read its registration keeps its new registration, that the matches of a match server are released, and their match information starts to expire, only once its registration is removed, and that the matches of a match server which has shut down are released.
///     The tests run apart from those which start a chat server host, because the gates which the stale host reaper shares with the handshakes are static.
/// </summary>
[NotInParallel(nameof(ChatServerHost))]
public sealed class StaleHostReaperTests(TRANSMUTANSTEINIntegrationWebApplicationFactory webApplicationFactory)
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch.AddDays(1);

    private static readonly TimeSpan GracePeriod = TimeSpan.FromMinutes(2);

    private const string SessionCookie = "SESSION-COOKIE";

    [Test]
    public async Task A_Host_With_A_Live_Session_Is_Never_Reaped()
    {
        (List<int> toReap, Dictionary<int, StaleHostReaper.MissingHost> nextFirstObservedMissing) =
            StaleHostReaper.Reconcile([(1, SessionCookie, GracePeriod), (2, SessionCookie, GracePeriod)], [1, 2], new Dictionary<int, StaleHostReaper.MissingHost>(), Now);

        using (Assert.Multiple())
        {
            await Assert.That(toReap.Count).IsEqualTo(0);
            await Assert.That(nextFirstObservedMissing.Count).IsEqualTo(0);
        }
    }

    [Test]
    public async Task A_Missing_Host_Is_Marked_On_First_Observation_And_Not_Reaped()
    {
        (List<int> toReap, Dictionary<int, StaleHostReaper.MissingHost> nextFirstObservedMissing) =
            StaleHostReaper.Reconcile([(1, SessionCookie, GracePeriod)], [], new Dictionary<int, StaleHostReaper.MissingHost>(), Now);

        using (Assert.Multiple())
        {
            await Assert.That(toReap.Count).IsEqualTo(0);
            await Assert.That(nextFirstObservedMissing.ContainsKey(1)).IsTrue();
            await Assert.That(nextFirstObservedMissing[1]).IsEqualTo(new StaleHostReaper.MissingHost(SessionCookie, Now));
        }
    }

    [Test]
    public async Task A_Missing_Host_Within_The_Grace_Period_Is_Not_Reaped_And_Retains_Its_Original_Mark()
    {
        DateTimeOffset firstObserved = Now - TimeSpan.FromSeconds(30);

        (List<int> toReap, Dictionary<int, StaleHostReaper.MissingHost> nextFirstObservedMissing) =
            StaleHostReaper.Reconcile([(1, SessionCookie, GracePeriod)], [], new Dictionary<int, StaleHostReaper.MissingHost> { [1] = new (SessionCookie, firstObserved) }, Now);

        using (Assert.Multiple())
        {
            await Assert.That(toReap.Count).IsEqualTo(0);
            await Assert.That(nextFirstObservedMissing[1]).IsEqualTo(new StaleHostReaper.MissingHost(SessionCookie, firstObserved));
        }
    }

    [Test]
    public async Task A_Missing_Host_Beyond_The_Grace_Period_Is_Reaped_And_Retains_Its_Original_Mark()
    {
        DateTimeOffset firstObserved = Now - TimeSpan.FromMinutes(3);

        (List<int> toReap, Dictionary<int, StaleHostReaper.MissingHost> nextFirstObservedMissing) =
            StaleHostReaper.Reconcile([(1, SessionCookie, GracePeriod)], [], new Dictionary<int, StaleHostReaper.MissingHost> { [1] = new (SessionCookie, firstObserved) }, Now);

        using (Assert.Multiple())
        {
            await Assert.That(toReap.Contains(1)).IsTrue();
            await Assert.That(nextFirstObservedMissing.GetValueOrDefault(1)).IsEqualTo(new StaleHostReaper.MissingHost(SessionCookie, firstObserved));
        }
    }

    [Test]
    public async Task Each_Missing_Host_Is_Reaped_After_Its_Own_Grace_Period()
    {
        Dictionary<int, StaleHostReaper.MissingHost> firstObservedMissing = new () { [1] = new (SessionCookie, Now - GracePeriod), [2] = new (SessionCookie, Now - GracePeriod) };

        (List<int> toReap, Dictionary<int, StaleHostReaper.MissingHost> nextFirstObservedMissing) =
            StaleHostReaper.Reconcile([(1, SessionCookie, GracePeriod), (2, SessionCookie, GracePeriod * 2)], [], firstObservedMissing, Now);

        using (Assert.Multiple())
        {
            await Assert.That(toReap).IsEquivalentTo([1]);
            await Assert.That(nextFirstObservedMissing[2]).IsEqualTo(firstObservedMissing[2]);
        }
    }

    [Test]
    public async Task A_Missing_Host_Whose_Registration_Was_Renewed_Starts_Its_Grace_Period_Afresh()
    {
        // The Host Exited And Was Relaunched, And Its New Registration Under The Same Identifier Carries A New Session Cookie
        (List<int> toReap, Dictionary<int, StaleHostReaper.MissingHost> nextFirstObservedMissing) =
            StaleHostReaper.Reconcile([(1, "RENEWED-SESSION-COOKIE", GracePeriod)], [], new Dictionary<int, StaleHostReaper.MissingHost> { [1] = new (SessionCookie, Now - TimeSpan.FromMinutes(3)) }, Now);

        using (Assert.Multiple())
        {
            await Assert.That(toReap.Count).IsEqualTo(0);
            await Assert.That(nextFirstObservedMissing[1]).IsEqualTo(new StaleHostReaper.MissingHost("RENEWED-SESSION-COOKIE", Now));
        }
    }

    [Test]
    public async Task A_Host_That_Reconnected_Within_The_Grace_Period_Clears_Its_Mark()
    {
        (List<int> toReap, Dictionary<int, StaleHostReaper.MissingHost> nextFirstObservedMissing) =
            StaleHostReaper.Reconcile([(1, SessionCookie, GracePeriod)], [1], new Dictionary<int, StaleHostReaper.MissingHost> { [1] = new (SessionCookie, Now - TimeSpan.FromSeconds(90)) }, Now);

        using (Assert.Multiple())
        {
            await Assert.That(toReap.Count).IsEqualTo(0);
            await Assert.That(nextFirstObservedMissing.ContainsKey(1)).IsFalse();
        }
    }

    [Test]
    public async Task A_Host_No_Longer_In_The_Cache_Is_Dropped_From_The_Pending_Marks()
    {
        (List<int> toReap, Dictionary<int, StaleHostReaper.MissingHost> nextFirstObservedMissing) =
            StaleHostReaper.Reconcile([], [], new Dictionary<int, StaleHostReaper.MissingHost> { [1] = new (SessionCookie, Now - TimeSpan.FromSeconds(30)) }, Now);

        using (Assert.Multiple())
        {
            await Assert.That(toReap.Count).IsEqualTo(0);
            await Assert.That(nextFirstObservedMissing.Count).IsEqualTo(0);
        }
    }

    [Test]
    public async Task A_Session_Within_The_Stale_Threshold_Is_Not_Stale()
    {
        await Assert.That(StaleHostReaper.SessionIsStale(Now - TimeSpan.FromSeconds(174), Now, TimeSpan.FromSeconds(175))).IsFalse();
    }

    [Test]
    public async Task A_Session_Exactly_At_The_Stale_Threshold_Is_Not_Stale()
    {
        await Assert.That(StaleHostReaper.SessionIsStale(Now - TimeSpan.FromSeconds(175), Now, TimeSpan.FromSeconds(175))).IsFalse();
    }

    [Test]
    public async Task A_Session_Beyond_The_Stale_Threshold_Is_Stale()
    {
        await Assert.That(StaleHostReaper.SessionIsStale(Now - TimeSpan.FromSeconds(176), Now, TimeSpan.FromSeconds(175))).IsTrue();
    }

    [Test]
    public async Task Reaping_A_Match_Server_Manager_Leaves_Its_Copy_On_Write_Master()
    {
        await webApplicationFactory.WithSQLServerContainer().WithDistributedCacheContainer().InitialiseAsync();

        IDatabase distributedCache = webApplicationFactory.Services.GetRequiredService<IDatabase>();

        const string hostAccountName = "REAPED-HOST";

        MatchServerManager matchServerManager = new ()
        {
            HostAccountID = 1,
            HostAccountName = hostAccountName,
            ID = hostAccountName.GetDeterministicInt32Hash(),
            MatchServerIDs = [],
            IPAddress = "127.0.0.1"
        };

        // The Copy-On-Write Master Is Still Sending Heartbeats When Its Manager Is Reaped
        CopyOnWriteMaster copyOnWriteMaster = CreateCopyOnWriteMaster(hostAccountName, matchServerManager.ID, Now + GracePeriod);

        await distributedCache.SetMatchServerManager(matchServerManager);
        await distributedCache.SetCopyOnWriteMaster(copyOnWriteMaster);

        StaleHostReaper staleHostReaper = new (distributedCache, NullLogger<StaleHostReaper>.Instance);

        // The Manager Has No Live Chat Session, So The First Sweep Marks It As Missing And The Sweep After The Grace Period Reaps It
        await staleHostReaper.Sweep(Now);
        await staleHostReaper.Sweep(Now + GracePeriod);

        using (Assert.Multiple())
        {
            await Assert.That(await distributedCache.GetMatchServerManagerByID(matchServerManager.ID)).IsNull();
            await Assert.That(await distributedCache.GetCopyOnWriteMasterBySessionCookie(copyOnWriteMaster.Cookie)).IsNotNull();
        }
    }

    [Test]
    public async Task A_Host_Which_Registers_Again_After_The_Sweep_Reads_Its_Registration_Keeps_Its_New_Registration()
    {
        await webApplicationFactory.WithSQLServerContainer().WithDistributedCacheContainer().InitialiseAsync();

        IDatabase distributedCache = webApplicationFactory.Services.GetRequiredService<IDatabase>();

        const string hostAccountName = "RELAUNCHED-HOST";

        await distributedCache.SetMatchServer(CreateMatchServer(hostAccountName));
        await distributedCache.SetMatchServerManager(CreateMatchServerManager(hostAccountName));

        // Each Host Is Relaunched And Registers Again With A New Session Cookie Right After The Sweep Reads Its Registration, So The Sweep Judges The Registration Which It Read
        MatchServer relaunchedMatchServer = CreateMatchServer(hostAccountName);
        MatchServerManager relaunchedMatchServerManager = CreateMatchServerManager(hostAccountName);

        bool relaunching = false;

        IDatabase interleavedDistributedCache = InterleavedDistributedCache.Wrap(
            InterleavedDistributedCache.Wrap(distributedCache,
                (method, arguments) => relaunching && InterleavedDistributedCache.IsHashRead(method, arguments, "MATCH-SERVERS"),
                async cache => await cache.SetMatchServer(relaunchedMatchServer)),
            (method, arguments) => relaunching && InterleavedDistributedCache.IsHashRead(method, arguments, "MATCH-SERVER-MANAGERS"),
            async cache => await cache.SetMatchServerManager(relaunchedMatchServerManager));

        MatchmakingMatch match = MatchmakingTestBuilder.BuildMatchOnServer(relaunchedMatchServer.ID, MatchmakingMatchState.ServerAllocated);

        StaleHostReaper staleHostReaper = new (interleavedDistributedCache, NullLogger<StaleHostReaper>.Instance);

        try
        {
            MatchmakingService.ActiveMatches.TryAdd(match.GUID, match);

            await staleHostReaper.Sweep(Now);

            relaunching = true;

            // The Match Server Has Announced A Match, So It May Be Hosting, And It Is Judged Only Once The Grace Period Of Such A Match Server Has Passed, By Which Time That Of The Match Server Manager Has Passed Too
            await staleHostReaper.Sweep(Now + DistributedCacheExtensions.MatchInformationLifetimeAfterTheMatch);

            using (Assert.Multiple())
            {
                await Assert.That((await distributedCache.GetMatchServerByID(relaunchedMatchServer.ID))?.Cookie).IsEqualTo(relaunchedMatchServer.Cookie);
                await Assert.That((await distributedCache.GetMatchServerManagerByID(relaunchedMatchServerManager.ID))?.Cookie).IsEqualTo(relaunchedMatchServerManager.Cookie);
                await Assert.That(MatchmakingService.ActiveMatches.ContainsKey(match.GUID)).IsTrue();
                await Assert.That(match.GetAllGroups().All(group => group.AssignedMatchGUID == match.GUID)).IsTrue();
            }
        }

        finally
        {
            MatchmakingService.ActiveMatches.TryRemove(match.GUID, out _);
        }
    }

    [Test]
    public async Task A_Copy_On_Write_Master_Is_Reaped_Only_Once_Its_Heartbeat_Is_Stale()
    {
        await webApplicationFactory.WithSQLServerContainer().WithDistributedCacheContainer().InitialiseAsync();

        IDatabase distributedCache = webApplicationFactory.Services.GetRequiredService<IDatabase>();

        // A Copy-On-Write Master Has No Chat Session, So It Is Judged Only By Its Last Heartbeat, Against The Limit Which Applies To A Match Server's Last Status Update
        CopyOnWriteMaster liveCopyOnWriteMaster = CreateCopyOnWriteMaster("LIVE-HOST", null, Now - StaleHostReaper.MatchServerSessionStaleStateThreshold);

        CopyOnWriteMaster staleCopyOnWriteMaster = CreateCopyOnWriteMaster("STALE-HOST", null, Now - StaleHostReaper.MatchServerSessionStaleStateThreshold - TimeSpan.FromSeconds(1));

        await distributedCache.SetCopyOnWriteMaster(liveCopyOnWriteMaster);
        await distributedCache.SetCopyOnWriteMaster(staleCopyOnWriteMaster);

        StaleHostReaper staleHostReaper = new (distributedCache, NullLogger<StaleHostReaper>.Instance);

        await staleHostReaper.Sweep(Now);

        using (Assert.Multiple())
        {
            await Assert.That(await distributedCache.GetCopyOnWriteMasterBySessionCookie(liveCopyOnWriteMaster.Cookie)).IsNotNull();
            await Assert.That(await distributedCache.GetCopyOnWriteMasterBySessionCookie(staleCopyOnWriteMaster.Cookie)).IsNull();
        }
    }

    [Test]
    public async Task A_Host_Whose_Gate_Is_Taken_Is_Left_For_The_Next_Sweep_While_The_Other_Hosts_Are_Reaped()
    {
        await webApplicationFactory.WithSQLServerContainer().WithDistributedCacheContainer().InitialiseAsync();

        IDatabase distributedCache = webApplicationFactory.Services.GetRequiredService<IDatabase>();

        MatchServer matchServer = CreateMatchServer("CONNECTING-HOST");
        MatchServer otherMatchServer = CreateMatchServer("OTHER-HOST");

        MatchServerManager matchServerManager = CreateMatchServerManager("CONNECTING-HOST");
        MatchServerManager otherMatchServerManager = CreateMatchServerManager("OTHER-HOST");

        // Hosts Whose IDs Follow Each Other Never Share A Gate
        otherMatchServer.ID = matchServer.ID + 1;
        otherMatchServerManager.ID = matchServerManager.ID + 1;

        await distributedCache.SetMatchServer(matchServer);
        await distributedCache.SetMatchServer(otherMatchServer);
        await distributedCache.SetMatchServerManager(matchServerManager);
        await distributedCache.SetMatchServerManager(otherMatchServerManager);

        StaleHostReaper staleHostReaper = new (distributedCache, NullLogger<StaleHostReaper>.Instance);

        await staleHostReaper.Sweep(Now);

        // A Handshake Of Each Host Is In Progress, Which Would Hold Up A Sweep Which Waited For It
        using (await StaleHostReaper.EnterMatchServerGate(matchServer.ID))
        using (await StaleHostReaper.EnterMatchServerManagerGate(matchServerManager.ID))
            await staleHostReaper.Sweep(Now + GracePeriod).WaitAsync(TimeSpan.FromSeconds(10));

        using (Assert.Multiple())
        {
            await Assert.That(await distributedCache.GetMatchServerByID(matchServer.ID)).IsNotNull();
            await Assert.That(await distributedCache.GetMatchServerByID(otherMatchServer.ID)).IsNull();
            await Assert.That(await distributedCache.GetMatchServerManagerByID(matchServerManager.ID)).IsNotNull();
            await Assert.That(await distributedCache.GetMatchServerManagerByID(otherMatchServerManager.ID)).IsNull();
        }

        // Neither Handshake Was Accepted, And The Next Sweep Comes Well Before Another Grace Period Has Passed
        await staleHostReaper.Sweep(Now + GracePeriod + TimeSpan.FromSeconds(1));

        using (Assert.Multiple())
        {
            await Assert.That(await distributedCache.GetMatchServerByID(matchServer.ID)).IsNull();
            await Assert.That(await distributedCache.GetMatchServerManagerByID(matchServerManager.ID)).IsNull();
        }
    }

    [Test]
    public async Task A_Removed_Match_Server_Releases_Its_Matches_And_Starts_Their_Information_Expiry()
    {
        await webApplicationFactory.WithSQLServerContainer().WithDistributedCacheContainer().InitialiseAsync();

        IDatabase distributedCache = GetDistributedCacheWithoutKeyPrefix();

        MatchServer matchServer = CreateMatchServer("VANISHED-HOST");

        MatchmakingMatch match = MatchmakingTestBuilder.BuildMatchOnServer(matchServer.ID, MatchmakingMatchState.ServerAllocated);

        MatchInformation matchInformation = CreateMatchInformation(matchServer);

        await distributedCache.SetMatchServer(matchServer);
        await distributedCache.SetMatchInformation(matchInformation);

        StaleHostReaper staleHostReaper = new (distributedCache, NullLogger<StaleHostReaper>.Instance);

        try
        {
            MatchmakingService.ActiveMatches.TryAdd(match.GUID, match);

            // The Match Server Has Announced A Match, So It May Be Hosting, And Its Registration Is Removed Once The Grace Period Of Such A Match Server Has Passed
            await staleHostReaper.Sweep(Now);
            await staleHostReaper.Sweep(Now + DistributedCacheExtensions.MatchInformationLifetimeAfterTheMatch);

            TimeSpan? lifetime = await distributedCache.KeyTimeToLiveAsync(DistributedCacheExtensions.ConstructMatchInformationKey(matchInformation.MatchID));

            using (Assert.Multiple())
            {
                await Assert.That(await distributedCache.GetMatchServerByID(matchServer.ID)).IsNull();
                await Assert.That(MatchmakingService.ActiveMatches.ContainsKey(match.GUID)).IsFalse();
                await Assert.That(match.GetAllGroups().All(group => group.MatchedUp is false && group.AssignedMatchGUID is null)).IsTrue();
                await Assert.That(lifetime > DistributedCacheExtensions.MatchInformationLifetimeAfterTheMatch - TimeSpan.FromMinutes(1) && lifetime <= DistributedCacheExtensions.MatchInformationLifetimeAfterTheMatch).IsTrue();
            }
        }

        finally
        {
            MatchmakingService.ActiveMatches.TryRemove(match.GUID, out _);

            await distributedCache.RemoveMatchServerByID(matchServer.ID);
            await distributedCache.RemoveMatchInformation(matchInformation.MatchID);
        }
    }

    [Test]
    public async Task A_Live_Match_Server_Keeps_Its_Matches()
    {
        await webApplicationFactory.WithSQLServerContainer().WithDistributedCacheContainer().InitialiseAsync();

        IDatabase distributedCache = GetDistributedCacheWithoutKeyPrefix();

        MatchServer matchServer = CreateMatchServer("CONNECTED-HOST");

        MatchmakingMatch match = MatchmakingTestBuilder.BuildMatchOnServer(matchServer.ID, MatchmakingMatchState.ServerAllocated);

        MatchInformation matchInformation = CreateMatchInformation(matchServer);

        MatchServerChatSession session = CreateLiveSession(matchServer);

        await distributedCache.SetMatchServer(matchServer);
        await distributedCache.SetMatchInformation(matchInformation);

        StaleHostReaper staleHostReaper = new (distributedCache, NullLogger<StaleHostReaper>.Instance);

        try
        {
            MatchmakingService.ActiveMatches.TryAdd(match.GUID, match);

            Context.MatchServerChatSessions.TryAdd(matchServer.ID, session);

            await staleHostReaper.Sweep(Now);
            await staleHostReaper.Sweep(Now + DistributedCacheExtensions.MatchInformationLifetimeAfterTheMatch);

            TimeSpan? lifetime = await distributedCache.KeyTimeToLiveAsync(DistributedCacheExtensions.ConstructMatchInformationKey(matchInformation.MatchID));

            using (Assert.Multiple())
            {
                await Assert.That(await distributedCache.GetMatchServerByID(matchServer.ID)).IsNotNull();
                await Assert.That(MatchmakingService.ActiveMatches.ContainsKey(match.GUID)).IsTrue();
                await Assert.That(match.GetAllGroups().All(group => group.AssignedMatchGUID == match.GUID)).IsTrue();
                await Assert.That(lifetime).IsNull();
            }
        }

        finally
        {
            Context.MatchServerChatSessions.TryRemove(KeyValuePair.Create(matchServer.ID, session));

            MatchmakingService.ActiveMatches.TryRemove(match.GUID, out _);

            await distributedCache.RemoveMatchServerByID(matchServer.ID);
            await distributedCache.RemoveMatchInformation(matchInformation.MatchID);
        }
    }

    [Test]
    public async Task A_Match_Server_Which_Has_Shut_Down_Releases_Its_Matches()
    {
        await webApplicationFactory.WithSQLServerContainer().WithDistributedCacheContainer().InitialiseAsync();

        IDatabase distributedCache = webApplicationFactory.Services.GetRequiredService<IDatabase>();

        MatchServer matchServer = CreateMatchServer("SHUT-DOWN-HOST");

        MatchmakingMatch match = MatchmakingTestBuilder.BuildMatchOnServer(matchServer.ID, MatchmakingMatchState.ServerAllocated);

        StaleHostReaper staleHostReaper = new (distributedCache, NullLogger<StaleHostReaper>.Instance);

        try
        {
            MatchmakingService.ActiveMatches.TryAdd(match.GUID, match);

            await distributedCache.SetMatchServer(matchServer);
            await distributedCache.RemoveMatchServerRegistration(matchServer);

            await staleHostReaper.Sweep(Now);

            using (Assert.Multiple())
            {
                await Assert.That(MatchmakingService.ActiveMatches.ContainsKey(match.GUID)).IsFalse();
                await Assert.That(match.GetAllGroups().All(group => group.MatchedUp is false && group.AssignedMatchGUID is null)).IsTrue();
            }
        }

        finally
        {
            MatchmakingService.ActiveMatches.TryRemove(match.GUID, out _);
        }
    }

    [Test]
    [Arguments(true, false)]
    [Arguments(false, true)]
    public async Task A_Match_Server_Which_Has_Either_A_Chat_Session_Or_A_Registration_Keeps_Its_Matches(bool hasChatSession, bool hasRegistration)
    {
        await webApplicationFactory.WithSQLServerContainer().WithDistributedCacheContainer().InitialiseAsync();

        IDatabase distributedCache = webApplicationFactory.Services.GetRequiredService<IDatabase>();

        MatchServer matchServer = CreateMatchServer("HOSTING-HOST");

        MatchmakingMatch match = MatchmakingTestBuilder.BuildMatchOnServer(matchServer.ID, MatchmakingMatchState.ServerAllocated);

        MatchServerChatSession session = CreateLiveSession(matchServer);

        StaleHostReaper staleHostReaper = new (distributedCache, NullLogger<StaleHostReaper>.Instance);

        try
        {
            MatchmakingService.ActiveMatches.TryAdd(match.GUID, match);

            if (hasChatSession)
                Context.MatchServerChatSessions.TryAdd(matchServer.ID, session);

            if (hasRegistration)
                await distributedCache.SetMatchServer(matchServer);

            await staleHostReaper.Sweep(Now);

            using (Assert.Multiple())
            {
                await Assert.That(MatchmakingService.ActiveMatches.ContainsKey(match.GUID)).IsTrue();
                await Assert.That(match.GetAllGroups().All(group => group.AssignedMatchGUID == match.GUID)).IsTrue();
            }
        }

        finally
        {
            Context.MatchServerChatSessions.TryRemove(KeyValuePair.Create(matchServer.ID, session));

            MatchmakingService.ActiveMatches.TryRemove(match.GUID, out _);
        }
    }

    [Test]
    public async Task A_Match_Server_Which_Registers_After_The_Sweep_Reads_The_Registrations_Keeps_Its_Matches()
    {
        await webApplicationFactory.WithSQLServerContainer().WithDistributedCacheContainer().InitialiseAsync();

        MatchServer matchServer = CreateMatchServer("REGISTERING-HOST");

        IDatabase interleavedDistributedCache = InterleavedDistributedCache.Wrap(webApplicationFactory.Services.GetRequiredService<IDatabase>(),
            (method, arguments) => InterleavedDistributedCache.IsHashRead(method, arguments, "MATCH-SERVERS"),
            async cache => await cache.SetMatchServer(matchServer));

        MatchmakingMatch match = MatchmakingTestBuilder.BuildMatchOnServer(matchServer.ID, MatchmakingMatchState.ServerAllocated);

        StaleHostReaper staleHostReaper = new (interleavedDistributedCache, NullLogger<StaleHostReaper>.Instance);

        try
        {
            MatchmakingService.ActiveMatches.TryAdd(match.GUID, match);

            await staleHostReaper.Sweep(Now);

            await Assert.That(MatchmakingService.ActiveMatches.ContainsKey(match.GUID)).IsTrue();
        }

        finally
        {
            MatchmakingService.ActiveMatches.TryRemove(match.GUID, out _);
        }
    }

    [Test]
    public async Task The_Matches_Of_A_Match_Server_Whose_Gate_Is_Taken_Are_Left_For_The_Next_Sweep()
    {
        await webApplicationFactory.WithSQLServerContainer().WithDistributedCacheContainer().InitialiseAsync();

        IDatabase distributedCache = webApplicationFactory.Services.GetRequiredService<IDatabase>();

        MatchServer matchServer = CreateMatchServer("CONNECTING-HOST");

        MatchmakingMatch match = MatchmakingTestBuilder.BuildMatchOnServer(matchServer.ID, MatchmakingMatchState.ServerAllocated);

        StaleHostReaper staleHostReaper = new (distributedCache, NullLogger<StaleHostReaper>.Instance);

        try
        {
            MatchmakingService.ActiveMatches.TryAdd(match.GUID, match);

            // A Handshake Of The Match Server Is In Progress, Which Would Hold Up A Sweep Which Waited For It
            using (await StaleHostReaper.EnterMatchServerGate(matchServer.ID))
                await staleHostReaper.Sweep(Now).WaitAsync(TimeSpan.FromSeconds(10));

            await Assert.That(MatchmakingService.ActiveMatches.ContainsKey(match.GUID)).IsTrue();

            // The Handshake Was Not Accepted
            await staleHostReaper.Sweep(Now);

            await Assert.That(MatchmakingService.ActiveMatches.ContainsKey(match.GUID)).IsFalse();
        }

        finally
        {
            MatchmakingService.ActiveMatches.TryRemove(match.GUID, out _);
        }
    }

    [Test]
    public async Task Made_Up_Host_IDs_Add_No_Gates()
    {
        bool matchServerGatesRanOut = await EnterGatesUntilOneIsTaken(StaleHostReaper.EnterMatchServerGate);
        bool matchServerManagerGatesRanOut = await EnterGatesUntilOneIsTaken(StaleHostReaper.EnterMatchServerManagerGate);

        using (Assert.Multiple())
        {
            await Assert.That(matchServerGatesRanOut).IsTrue();
            await Assert.That(matchServerManagerGatesRanOut).IsTrue();
        }
    }

    /// <summary>
    ///     Enters the gates of one host ID after another, negative ones included, and leaves none of them until a gate is taken, returning whether one was, which shows that the host IDs share a fixed number of gates.
    /// </summary>
    private static async Task<bool> EnterGatesUntilOneIsTaken(Func<int, Task<StaleHostReaper.GatePass>> enterGate)
    {
        List<Task<StaleHostReaper.GatePass>> entries = [];

        bool gateIsTaken = false;

        for (int hostID = -5_000; hostID < 5_000 && gateIsTaken is false; hostID++)
        {
            Task<StaleHostReaper.GatePass> entry = enterGate(hostID);

            entries.Add(entry);

            gateIsTaken = entry.IsCompleted is false;
        }

        // The Entry Which Waits Is The Last One, So The Gate Which It Waits For Is Left Before It Is Awaited
        foreach (Task<StaleHostReaper.GatePass> entry in entries)
            (await entry).Dispose();

        return gateIsTaken;
    }

    /// <summary>
    ///     Returns the distributed cache without the key prefix which keeps the keys of each test apart, because the match information of a match server is found by a scan of the keys, which ignores the key prefix.
    ///     Every test shares what is stored in it, so a test which stores something in it removes that again.
    /// </summary>
    private IDatabase GetDistributedCacheWithoutKeyPrefix() => webApplicationFactory.Services.GetRequiredService<IConnectionMultiplexer>().GetDatabase();

    private static MatchServer CreateMatchServer(string hostAccountName) => new ()
    {
        HostAccountID = 1,
        HostAccountName = hostAccountName,
        ID = $"{hostAccountName}:1".GetDeterministicInt32Hash(),
        Name = "TEST-SERVER",
        MatchServerManagerID = null,
        Instance = 1,
        IPAddress = "127.0.0.1",
        Port = 11235,
        Location = "EU",
        Description = "Test Server"
    };

    private static MatchServerManager CreateMatchServerManager(string hostAccountName) => new ()
    {
        HostAccountID = 1,
        HostAccountName = hostAccountName,
        ID = hostAccountName.GetDeterministicInt32Hash(),
        MatchServerIDs = [],
        IPAddress = "127.0.0.1"
    };

    private static CopyOnWriteMaster CreateCopyOnWriteMaster(string hostAccountName, int? matchServerManagerID, DateTimeOffset lastHeartbeat) => new ()
    {
        HostAccountID = 1,
        HostAccountName = hostAccountName,
        ID = $"{hostAccountName}:".GetDeterministicInt32Hash(),
        Name = "TEST-SERVER",
        MatchServerManagerID = matchServerManagerID,
        IPAddress = "127.0.0.1",
        Port = 11235,
        Location = "EU",
        Description = "Test Server",
        TimestampLastHeartbeat = lastHeartbeat
    };

    /// <summary>
    ///     Creates the match information of a new match on the match server, which does not expire.
    /// </summary>
    private static MatchInformation CreateMatchInformation(MatchServer matchServer) => new ()
    {
        MatchID = Random.Shared.Next(1_000_000_000, int.MaxValue),
        MatchName = "TEST-MATCH",
        ServerID = matchServer.ID,
        ServerName = matchServer.Name,
        HostAccountName = matchServer.HostAccountName,
        Map = "caldavar",
        Version = Distributions.Version,
        IsCasual = false,
        MatchType = MatchType.AM_MATCHMAKING,
        MatchMode = PublicMatchMode.GAME_MODE_NORMAL
    };

    /// <summary>
    ///     Creates a chat session of the match server which has just reported its status, which no sweep of these tests judges stale, because each sweeps as of an instant long before.
    ///     It has no connection, which the stale host reaper only uses to terminate a stale session.
    /// </summary>
    private static MatchServerChatSession CreateLiveSession(MatchServer matchServer)
    {
        MatchServerChatSession session = (MatchServerChatSession) RuntimeHelpers.GetUninitializedObject(typeof(MatchServerChatSession));

        session.Metadata = new MatchServerChatSessionMetadata { ServerID = matchServer.ID, SessionCookie = matchServer.Cookie, ChatProtocolVersion = (int) ChatProtocol.CHAT_PROTOCOL_EXTERNAL_VERSION };

        return session.UpdateStatus(ChatProtocol.ServerStatus.SERVER_STATUS_ACTIVE);
    }
}
