namespace ASPIRE.Tests.TRANSMUTANSTEIN.ChatServer.Tests.Integration;

/// <summary>
///     Drives the match server handshake against the real host over a real socket, covering the accept path, the reconnect supersede path, and the graceful termination that must flush the "quit" remote command before closing.
/// </summary>
[NotInParallel(nameof(ChatServerHost))]
public sealed class MatchServerHandshakeIntegrationTests(ServiceContainerContext containerContext)
{
    [Test]
    public async Task Valid_Server_Handshake_Is_Accepted()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        (int hostAccountID, string hostAccountName) = await ChatTestData.SeedAccount(host.Services, AccountType.ServerHost);

        int serverID = Random.Shared.Next(100_000, 999_999);
        string cookie = Guid.CreateVersion7().ToString();

        await ChatTestData.SeedMatchServer(host.Services, serverID, hostAccountID, hostAccountName, cookie);

        using TcpClient client = await host.ConnectMatchServerAsync();

        NetworkStream stream = client.GetStream();

        await ChatTestProtocol.WriteFrame(stream, ChatTestProtocol.BuildServerHandshake(serverID, cookie));

        using CancellationTokenSource timeout = new (TimeSpan.FromSeconds(10));

        ushort command = await ChatTestProtocol.ReadCommand(stream, timeout.Token);

        await Assert.That(command).IsEqualTo((ushort) ChatProtocol.ChatServerToGameServer.NET_CHAT_GS_ACCEPT);
    }

    [Test]
    public async Task The_Handshake_Lets_The_Match_Server_Reconnect_Players_By_Account()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        (int hostAccountID, string hostAccountName) = await ChatTestData.SeedAccount(host.Services, AccountType.ServerHost);

        int serverID = Random.Shared.Next(100_000, 999_999);
        string cookie = Guid.CreateVersion7().ToString();

        await ChatTestData.SeedMatchServer(host.Services, serverID, hostAccountID, hostAccountName, cookie);

        using TcpClient client = await host.ConnectMatchServerAsync();

        NetworkStream stream = client.GetStream();

        await ChatTestProtocol.WriteFrame(stream, ChatTestProtocol.BuildServerHandshake(serverID, cookie));

        List<string> remoteCommands = await ChatTestProtocol.ReadRemoteCommandsUntilEcho(stream, TimeSpan.FromSeconds(10));

        await Assert.That(remoteCommands).Contains("svr_ignoreConnectionIDForReconnect true");
    }

    [Test]
    public async Task Reconnect_Supersedes_The_Existing_Session_And_Preserves_The_Cache_Entry()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        (int hostAccountID, string hostAccountName) = await ChatTestData.SeedAccount(host.Services, AccountType.ServerHost);

        int serverID = Random.Shared.Next(100_000, 999_999);
        string cookie = Guid.CreateVersion7().ToString();

        await ChatTestData.SeedMatchServer(host.Services, serverID, hostAccountID, hostAccountName, cookie);

        using TcpClient first = await host.ConnectMatchServerAsync();

        NetworkStream firstStream = first.GetStream();

        await ChatTestProtocol.WriteFrame(firstStream, ChatTestProtocol.BuildServerHandshake(serverID, cookie));

        using (CancellationTokenSource firstTimeout = new (TimeSpan.FromSeconds(10)))
            await Assert.That(await ChatTestProtocol.ReadCommand(firstStream, firstTimeout.Token)).IsEqualTo((ushort) ChatProtocol.ChatServerToGameServer.NET_CHAT_GS_ACCEPT);

        using TcpClient second = await host.ConnectMatchServerAsync();

        NetworkStream secondStream = second.GetStream();

        await ChatTestProtocol.WriteFrame(secondStream, ChatTestProtocol.BuildServerHandshake(serverID, cookie));

        using (CancellationTokenSource secondTimeout = new (TimeSpan.FromSeconds(10)))
            await Assert.That(await ChatTestProtocol.ReadCommand(secondStream, secondTimeout.Token)).IsEqualTo((ushort) ChatProtocol.ChatServerToGameServer.NET_CHAT_GS_ACCEPT);

        bool firstWasSuperseded = await ChatTestProtocol.WaitForClose(firstStream, TimeSpan.FromSeconds(10));

        bool cacheEntryPreserved;

        await using (AsyncServiceScope scope = host.Services.CreateAsyncScope())
        {
            IDatabase distributedCacheStore = scope.ServiceProvider.GetRequiredService<IDatabase>();

            cacheEntryPreserved = await distributedCacheStore.GetMatchServerBySessionCookie(cookie) is not null;
        }

        using (Assert.Multiple())
        {
            await Assert.That(firstWasSuperseded).IsTrue();
            await Assert.That(Context.MatchServerChatSessions.ContainsKey(serverID)).IsTrue();
            await Assert.That(cacheEntryPreserved).IsTrue();
        }
    }

    [Test]
    [Arguments(ChatProtocol.CHAT_PROTOCOL_EXTERNAL_VERSION - 1, ChatProtocol.ChatRejectReason.ECR_BAD_VERSION)]
    [Arguments(ChatProtocol.CHAT_PROTOCOL_EXTERNAL_VERSION, ChatProtocol.ChatRejectReason.ECR_AUTH_FAILED)]
    public async Task A_Rejected_Match_Server_Receives_The_Reason_Which_It_Reads_And_Is_Disconnected(uint chatProtocolVersion, ChatProtocol.ChatRejectReason expectedReason)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using TcpClient client = await host.ConnectMatchServerAsync();

        NetworkStream stream = client.GetStream();

        // The Session Cookie Is Unknown, Which Is Only Checked Once The Chat Protocol Version Matches
        await ChatTestProtocol.WriteFrame(stream, ChatTestProtocol.BuildServerHandshake(Random.Shared.Next(100_000, 999_999), Guid.CreateVersion7().ToString(), (int) chatProtocolVersion));

        ChatBuffer? reject = await ChatTestProtocol.ReadUntilCommand(stream, ChatProtocol.ChatServerToGameServer.NET_CHAT_GS_REJECT, TimeSpan.FromSeconds(10));

        ChatProtocol.ChatRejectReason? reason = (ChatProtocol.ChatRejectReason?) reject?.ReadInt8();

        bool disconnected = await ChatTestProtocol.WaitForClose(stream, TimeSpan.FromSeconds(10));

        using (Assert.Multiple())
        {
            await Assert.That(reject).IsNotNull();
            await Assert.That(reason).IsEqualTo(expectedReason);
            await Assert.That(reject?.Offset).IsEqualTo(reject?.Size);
            await Assert.That(disconnected).IsTrue();
        }
    }

    [Test]
    public async Task A_Match_Server_Accepted_Since_It_Was_Observed_Missing_Is_Given_A_Full_Grace_Period_When_It_Drops_Again()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        (int hostAccountID, string hostAccountName) = await ChatTestData.SeedAccount(host.Services, AccountType.ServerHost);

        int serverID = Random.Shared.Next(100_000, 999_999);
        string cookie = Guid.CreateVersion7().ToString();

        await ChatTestData.SeedMatchServer(host.Services, serverID, hostAccountID, hostAccountName, cookie);

        IDatabase distributedCache = host.Services.GetRequiredService<IDatabase>();

        StaleHostReaper staleHostReaper = host.Services.GetRequiredService<StaleHostReaper>();

        DateTimeOffset now = DateTimeOffset.UtcNow;

        try
        {
            // The Match Server Has No Chat Session Yet, So The Sweep Observes It Missing
            await staleHostReaper.Sweep(now);

            using TcpClient client = await host.ConnectMatchServerAsync();

            NetworkStream stream = client.GetStream();

            await ChatTestProtocol.WriteFrame(stream, ChatTestProtocol.BuildServerHandshake(serverID, cookie));

            ushort reply;

            using (CancellationTokenSource timeout = new (TimeSpan.FromSeconds(10)))
                reply = await ChatTestProtocol.ReadCommand(stream, timeout.Token);

            // The Connection Drops Again Before Any Sweep Sees Its Session
            await ChatTestProtocol.WriteFrame(stream, ChatTestProtocol.BuildServerDisconnect());

            bool leftThePool = await ChatTestProtocol.WaitUntil(() => Context.MatchServerChatSessions.ContainsKey(serverID) is false, TimeSpan.FromSeconds(10));

            await staleHostReaper.Sweep(now + StaleHostReaper.StaleGracePeriod);

            MatchServer? registration = await distributedCache.GetMatchServerByID(serverID);

            using (Assert.Multiple())
            {
                await Assert.That(reply).IsEqualTo((ushort) ChatProtocol.ChatServerToGameServer.NET_CHAT_GS_ACCEPT);
                await Assert.That(leftThePool).IsTrue();
                await Assert.That(registration?.Cookie).IsEqualTo(cookie);
            }
        }

        finally
        {
            await distributedCache.RemoveMatchServerByID(serverID);
        }
    }

    [Test]
    public async Task The_Stale_Host_Reaper_Which_Sweeps_Is_The_One_Whose_Marks_An_Accepted_Handshake_Clears()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        StaleHostReaper sweepingStaleHostReaper = host.Services.GetServices<IHostedService>().OfType<StaleHostReaper>().Single();

        await Assert.That(sweepingStaleHostReaper).IsSameReferenceAs(host.Services.GetRequiredService<StaleHostReaper>());
    }

    [Test]
    public async Task A_Match_Server_Accepted_While_The_Reaper_Removes_Another_Stale_Match_Server_Is_Not_Reaped()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        List<(int ServerID, string Cookie)> matchServers = [];

        // Hosts Whose IDs Follow Each Other Never Share A Gate, Which The Sweep Would Otherwise Hold While It Waits For The Handshake
        int firstServerID = Random.Shared.Next(100_000, 999_999);

        for (int index = 0; index < 2; index++)
        {
            (int hostAccountID, string hostAccountName) = await ChatTestData.SeedAccount(host.Services, AccountType.ServerHost);

            (int ServerID, string Cookie) matchServer = (firstServerID + index, Guid.CreateVersion7().ToString());

            await ChatTestData.SeedMatchServer(host.Services, matchServer.ServerID, hostAccountID, hostAccountName, matchServer.Cookie);

            matchServers.Add(matchServer);
        }

        IDatabase distributedCache = host.Services.GetRequiredService<IDatabase>();

        HashSet<string> matchLockServerKeys = [.. matchServers.Select(matchServer => DistributedCacheExtensions.ConstructMatchLockServerKey(matchServer.ServerID))];

        List<TcpClient> acceptedClients = [];
        List<int> acceptedServerIDs = [];

        bool reaping = false;

        // The Handshake Of Each Match Server Which Is Still Registered Is Accepted While The Sweep Is Reaping The First Of Them, After Both Were Judged Stale
        IDatabase interleavedDistributedCache = InterleavedDistributedCache.Wrap(distributedCache,
            (method, arguments) => reaping && method.Name is nameof(IDatabase.SetMembersAsync) && arguments?.FirstOrDefault() is RedisKey key && matchLockServerKeys.Contains(key.ToString()),
            async cache =>
            {
                foreach ((int serverID, string cookie) in matchServers)
                {
                    if (await cache.GetMatchServerByID(serverID) is null)
                        continue;

                    acceptedClients.Add(await host.ConnectAndAuthenticateMatchServerAsync(serverID, cookie));
                    acceptedServerIDs.Add(serverID);
                }
            });

        StaleHostReaper staleHostReaper = new (interleavedDistributedCache, NullLogger<StaleHostReaper>.Instance);

        // An Instant Long Past, So That No Match Server Session In The Pool Is Judged A Zombie
        DateTimeOffset now = DateTimeOffset.UnixEpoch.AddDays(1);

        try
        {
            await staleHostReaper.Sweep(now);

            reaping = true;

            await staleHostReaper.Sweep(now + StaleHostReaper.StaleGracePeriod);

            await Assert.That(acceptedServerIDs).IsNotEmpty();

            foreach (int serverID in acceptedServerIDs)
                await Assert.That(await distributedCache.GetMatchServerByID(serverID)).IsNotNull();
        }

        finally
        {
            foreach (TcpClient client in acceptedClients)
                client.Dispose();

            foreach ((int serverID, _) in matchServers)
                await distributedCache.RemoveMatchServerByID(serverID);
        }
    }

    [Test]
    public async Task A_Match_Server_Whose_Handshake_Checks_Its_Registration_While_The_Reaper_Removes_It_Waits_For_The_Reaper_And_Is_Rejected()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        (int hostAccountID, string hostAccountName) = await ChatTestData.SeedAccount(host.Services, AccountType.ServerHost);

        int serverID = Random.Shared.Next(100_000, 999_999);
        string cookie = Guid.CreateVersion7().ToString();

        await ChatTestData.SeedMatchServer(host.Services, serverID, hostAccountID, hostAccountName, cookie);

        IDatabase distributedCache = host.Services.GetRequiredService<IDatabase>();

        TcpClient? client = null;

        bool acceptedWhileReaped = false;
        bool reaping = false;

        // The Handshake Is Sent Once The Reaper Has Found The Match Server Missing From The Pool And Has Read Its Registration To Remove It, And Is Given Time To Be Accepted Before The Reaper Goes On
        IDatabase interleavedDistributedCache = InterleavedDistributedCache.Wrap(distributedCache,
            (method, arguments) => reaping && InterleavedDistributedCache.IsHashRead(method, arguments, "MATCH-SERVERS") && arguments?.ElementAtOrDefault(1) is RedisValue field && field == $"{hostAccountName}:1",
            async _ =>
            {
                client = await host.ConnectMatchServerAsync();

                await ChatTestProtocol.WriteFrame(client.GetStream(), ChatTestProtocol.BuildServerHandshake(serverID, cookie));

                acceptedWhileReaped = await ChatTestProtocol.WaitUntil(() => Context.MatchServerChatSessions.ContainsKey(serverID), TimeSpan.FromSeconds(2));
            });

        StaleHostReaper staleHostReaper = new (interleavedDistributedCache, NullLogger<StaleHostReaper>.Instance);

        // An Instant Long Past, So That No Match Server Session In The Pool Is Judged A Zombie
        DateTimeOffset now = DateTimeOffset.UnixEpoch.AddDays(1);

        try
        {
            await staleHostReaper.Sweep(now);

            reaping = true;

            await staleHostReaper.Sweep(now + StaleHostReaper.StaleGracePeriod);

            ChatBuffer? reject = client is null ? null : await ChatTestProtocol.ReadUntilCommand(client.GetStream(), ChatProtocol.ChatServerToGameServer.NET_CHAT_GS_REJECT, TimeSpan.FromSeconds(10));

            using (Assert.Multiple())
            {
                await Assert.That(acceptedWhileReaped).IsFalse();
                await Assert.That(reject).IsNotNull();
                await Assert.That(Context.MatchServerChatSessions.ContainsKey(serverID)).IsFalse();
                await Assert.That(await distributedCache.GetMatchServerByID(serverID)).IsNull();
            }
        }

        finally
        {
            client?.Dispose();

            await distributedCache.RemoveMatchServerByID(serverID);
        }
    }

    [Test]
    public async Task A_Match_Server_Whose_Handshake_Has_Checked_Its_Registration_Is_Left_By_The_Reaper_Which_Does_Not_Wait_For_The_Handshake()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        (int hostAccountID, string hostAccountName) = await ChatTestData.SeedAccount(host.Services, AccountType.ServerHost);

        int serverID = Random.Shared.Next(100_000, 999_999);
        string cookie = Guid.CreateVersion7().ToString();

        await ChatTestData.SeedMatchServer(host.Services, serverID, hostAccountID, hostAccountName, cookie);

        IDatabase distributedCache = host.Services.GetRequiredService<IDatabase>();

        StaleHostReaper staleHostReaper = new (distributedCache, NullLogger<StaleHostReaper>.Instance);

        // An Instant Long Past, So That No Match Server Session In The Pool Is Judged A Zombie
        DateTimeOffset now = DateTimeOffset.UnixEpoch.AddDays(1);

        try
        {
            await staleHostReaper.Sweep(now);

            using TcpClient client = await host.ConnectMatchServerAsync();

            NetworkStream stream = client.GetStream();

            bool sweptWhileHeld = false;
            bool registeredAfterSweep = false;

            Task sweep = Task.CompletedTask;

            bool handshakeHeld = await HoldHandshake(host, stream, serverID, cookie, async () =>
            {
                sweep = staleHostReaper.Sweep(now + StaleHostReaper.StaleGracePeriod);

                // A Sweep Which Waited For The Handshake Would Not Finish While It Is Held
                await Task.WhenAny(sweep, Task.Delay(TimeSpan.FromSeconds(10)));

                sweptWhileHeld = sweep.IsCompleted;
                registeredAfterSweep = await distributedCache.GetMatchServerBySessionCookie(cookie) is not null;
            });

            await sweep;

            ChatBuffer? accept = await ChatTestProtocol.ReadUntilCommand(stream, ChatProtocol.ChatServerToGameServer.NET_CHAT_GS_ACCEPT, TimeSpan.FromSeconds(10));

            using (Assert.Multiple())
            {
                await Assert.That(handshakeHeld).IsTrue();
                await Assert.That(sweptWhileHeld).IsTrue();
                await Assert.That(registeredAfterSweep).IsTrue();
                await Assert.That(accept).IsNotNull();
                await Assert.That(await distributedCache.GetMatchServerBySessionCookie(cookie)).IsNotNull();
            }
        }

        finally
        {
            await distributedCache.RemoveMatchServerByID(serverID);
        }
    }

    /// <summary>
    ///     Sends the match server's handshake, and runs the action while the handshake is held after it has checked the registration and before its session joins the pool, returning whether the handshake was held.
    /// </summary>
    private static async Task<bool> HoldHandshake(ChatServerHost host, NetworkStream stream, int serverID, string cookie, Func<Task> actionWhileHeld)
    {
        // A Database Context Of Its Own, Because The Host's Database Contexts Retry Failed Commands, Which Rules Out A Transaction Begun Outside Them
        await using MerrickContext databaseContext = new (new DbContextOptionsBuilder<MerrickContext>().UseSqlServer(host.DatabaseConnectionString).Options);

        await using IDbContextTransaction transaction = await databaseContext.Database.BeginTransactionAsync();

        // A Change Of The Accounts Table's Schema, Which Is Rolled Back, Stops The Handshake At Its Look-Up Of The Host Account; Nothing Less Stops It, Because The Database Reads Committed Snapshots
        await databaseContext.Database.ExecuteSqlRawAsync("ALTER TABLE [core].[Accounts] ADD [HeldByTest] INT NULL");

        await ChatTestProtocol.WriteFrame(stream, ChatTestProtocol.BuildServerHandshake(serverID, cookie));

        bool handshakeHeld = await ChatTestProtocol.WaitUntil(async () =>
            await databaseContext.Database.SqlQuery<int>($"SELECT COUNT(*) AS [Value] FROM sys.dm_exec_requests WHERE blocking_session_id = @@SPID").SingleAsync() > 0, TimeSpan.FromSeconds(10));

        await actionWhileHeld();

        await transaction.RollbackAsync();

        return handshakeHeld;
    }

    [Test]
    public async Task A_Handshake_Overtaken_By_A_New_Login_Keeps_The_New_Registration()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        (int hostAccountID, string hostAccountName) = await ChatTestData.SeedAccount(host.Services, AccountType.ServerHost);

        int serverID = Random.Shared.Next(100_000, 999_999);
        string cookie = Guid.CreateVersion7().ToString();
        string newCookie = Guid.CreateVersion7().ToString();

        await ChatTestData.SeedMatchServer(host.Services, serverID, hostAccountID, hostAccountName, cookie);

        IDatabase distributedCache = host.Services.GetRequiredService<IDatabase>();

        try
        {
            using TcpClient client = await host.ConnectMatchServerAsync();

            NetworkStream stream = client.GetStream();

            // The Match Server Logs In Again Over HTTP, Which Gives Its Registration A New Session Cookie, After The Handshake Has Read The Registration
            bool handshakeHeld = await HoldHandshake(host, stream, serverID, cookie, () => ChatTestData.SeedMatchServer(host.Services, serverID, hostAccountID, hostAccountName, newCookie));

            // The Chat Server Handles The Frames Of A Connection In Order, So The Answer To This Ping Arrives Only Once The Handshake Has Been Handled
            await ChatTestProtocol.WriteFrame(stream, ChatTestProtocol.BuildPing());

            ChatBuffer? pong = await ChatTestProtocol.ReadUntilCommand(stream, ChatProtocol.Bidirectional.NET_CHAT_PONG, TimeSpan.FromSeconds(10));

            using (Assert.Multiple())
            {
                await Assert.That(handshakeHeld).IsTrue();
                await Assert.That(pong).IsNotNull();
                await Assert.That(Context.MatchServerChatSessions.ContainsKey(serverID)).IsTrue();
                await Assert.That((await distributedCache.GetMatchServerByID(serverID))?.Cookie).IsEqualTo(newCookie);
            }
        }

        finally
        {
            await distributedCache.RemoveMatchServerByID(serverID);
        }
    }

    [Test]
    public async Task A_Status_Update_Overtaken_By_A_New_Login_Keeps_The_New_Registration()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        (int hostAccountID, string hostAccountName) = await ChatTestData.SeedAccount(host.Services, AccountType.ServerHost);

        int serverID = Random.Shared.Next(100_000, 999_999);
        string cookie = Guid.CreateVersion7().ToString();
        string newCookie = Guid.CreateVersion7().ToString();

        await ChatTestData.SeedMatchServer(host.Services, serverID, hostAccountID, hostAccountName, cookie);

        IDatabase distributedCache = host.Services.GetRequiredService<IDatabase>();

        // The Match Server Logs In Again Over HTTP, Which Gives Its Registration A New Session Cookie, After The Status Update Has Read The Registration
        IDatabase interleavedDistributedCache = InterleavedDistributedCache.Wrap(distributedCache,
            (method, arguments) => InterleavedDistributedCache.IsHashRead(method, arguments, "MATCH-SERVERS"),
            async _ => await ChatTestData.SeedMatchServer(host.Services, serverID, hostAccountID, hostAccountName, newCookie));

        try
        {
            using TcpClient client = await host.ConnectAndAuthenticateMatchServerAsync(serverID, cookie);

            await new ServerStatus(interleavedDistributedCache).Process(Context.MatchServerChatSessions[serverID],
                ChatTestProtocol.BuildServerStatus(serverID, ChatProtocol.ServerStatus.SERVER_STATUS_IDLE, "STATUS"));

            await Assert.That((await distributedCache.GetMatchServerByID(serverID))?.Cookie).IsEqualTo(newCookie);
        }

        finally
        {
            await distributedCache.RemoveMatchServerByID(serverID);
        }
    }

    [Test]
    public async Task A_Match_Server_Which_Reconnects_While_The_Reaper_Terminates_Its_Silent_Session_Waits_For_The_Reaper_And_Is_Rejected()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        (int serverID, string cookie, TcpClient silentClient) = await ConnectSilentMatchServer(host, Random.Shared.Next(100_000, 999_999));

        IDatabase distributedCache = host.Services.GetRequiredService<IDatabase>();

        TcpClient? client = null;

        bool acceptedWhileTerminated = false;

        // The Handshake Is Sent Once The Silent Session Has Left The Pool And Its Registration Has Been Read To Remove It, And Is Given Time To Be Accepted Before The Reaper Goes On
        IDatabase interleavedDistributedCache = InterleavedDistributedCache.Wrap(distributedCache,
            (method, arguments) => InterleavedDistributedCache.IsHashRead(method, arguments, "MATCH-SERVERS"),
            async _ =>
            {
                client = await host.ConnectMatchServerAsync();

                await ChatTestProtocol.WriteFrame(client.GetStream(), ChatTestProtocol.BuildServerHandshake(serverID, cookie));

                acceptedWhileTerminated = await ChatTestProtocol.WaitUntil(() => Context.MatchServerChatSessions.ContainsKey(serverID), TimeSpan.FromSeconds(2));
            });

        StaleHostReaper staleHostReaper = new (interleavedDistributedCache, NullLogger<StaleHostReaper>.Instance);

        try
        {
            await staleHostReaper.Sweep(SilentSessionsSweep);

            ChatBuffer? reject = client is null ? null : await ChatTestProtocol.ReadUntilCommand(client.GetStream(), ChatProtocol.ChatServerToGameServer.NET_CHAT_GS_REJECT, TimeSpan.FromSeconds(10));

            using (Assert.Multiple())
            {
                await Assert.That(acceptedWhileTerminated).IsFalse();
                await Assert.That(reject).IsNotNull();
                await Assert.That(Context.MatchServerChatSessions.ContainsKey(serverID)).IsFalse();
                await Assert.That(await distributedCache.GetMatchServerByID(serverID)).IsNull();
            }
        }

        finally
        {
            silentClient.Dispose();
            client?.Dispose();

            await distributedCache.RemoveMatchServerByID(serverID);
        }
    }

    [Test]
    public async Task A_Silent_Session_Superseded_Before_The_Sweep_Reaches_It_Is_Not_Terminated()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        // Hosts Whose IDs Follow Each Other Never Share A Gate, Which The Sweep Would Otherwise Hold While It Waits For The Handshake
        int firstServerID = Random.Shared.Next(100_000, 999_999);

        List<(int ServerID, string Cookie, TcpClient Client)> matchServers = [await ConnectSilentMatchServer(host, firstServerID), await ConnectSilentMatchServer(host, firstServerID + 1)];

        IDatabase distributedCache = host.Services.GetRequiredService<IDatabase>();

        TcpClient? reconnectedClient = null;

        int reconnectedServerID = 0;

        // The Match Server Which The Sweep Has Not Reached Reconnects While The Sweep Terminates The Silent Session Of The Other One
        IDatabase interleavedDistributedCache = InterleavedDistributedCache.Wrap(distributedCache,
            (method, arguments) => InterleavedDistributedCache.IsHashRead(method, arguments, "MATCH-SERVERS"),
            async _ =>
            {
                (int ServerID, string Cookie, TcpClient Client) reconnectingMatchServer = matchServers.Single(matchServer => Context.MatchServerChatSessions.ContainsKey(matchServer.ServerID));

                reconnectedClient = await host.ConnectAndAuthenticateMatchServerAsync(reconnectingMatchServer.ServerID, reconnectingMatchServer.Cookie);
                reconnectedServerID = reconnectingMatchServer.ServerID;
            });

        RecordingLogger<StaleHostReaper> logger = new ();

        StaleHostReaper staleHostReaper = new (interleavedDistributedCache, logger);

        try
        {
            await staleHostReaper.Sweep(SilentSessionsSweep);

            using (Assert.Multiple())
            {
                await Assert.That(logger.Entries.Count(entry => entry.Level is LogLevel.Warning)).IsEqualTo(1);
                await Assert.That(Context.MatchServerChatSessions.ContainsKey(reconnectedServerID)).IsTrue();
                await Assert.That(await distributedCache.GetMatchServerByID(reconnectedServerID)).IsNotNull();
            }
        }

        finally
        {
            reconnectedClient?.Dispose();

            foreach ((int serverID, _, TcpClient client) in matchServers)
            {
                client.Dispose();

                await distributedCache.RemoveMatchServerByID(serverID);
            }
        }
    }

    [Test]
    public async Task A_Silent_Session_Whose_Gate_Is_Taken_Waits_For_The_Next_Sweep()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        (int serverID, _, TcpClient client) = await ConnectSilentMatchServer(host, Random.Shared.Next(100_000, 999_999));

        IDatabase distributedCache = host.Services.GetRequiredService<IDatabase>();

        StaleHostReaper staleHostReaper = new (distributedCache, NullLogger<StaleHostReaper>.Instance);

        try
        {
            bool keptWhileTheGateIsTaken;

            using (await StaleHostReaper.EnterMatchServerGate(serverID))
            {
                await staleHostReaper.Sweep(SilentSessionsSweep).WaitAsync(TimeSpan.FromSeconds(10));

                keptWhileTheGateIsTaken = Context.MatchServerChatSessions.ContainsKey(serverID);
            }

            await staleHostReaper.Sweep(SilentSessionsSweep);

            using (Assert.Multiple())
            {
                await Assert.That(keptWhileTheGateIsTaken).IsTrue();
                await Assert.That(Context.MatchServerChatSessions.ContainsKey(serverID)).IsFalse();
                await Assert.That(await distributedCache.GetMatchServerByID(serverID)).IsNull();
            }
        }

        finally
        {
            client.Dispose();

            await distributedCache.RemoveMatchServerByID(serverID);
        }
    }

    [Test]
    public async Task Terminating_A_Silent_Session_Keeps_The_Registration_Of_A_New_Login()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        (int serverID, string cookie, TcpClient client) = await ConnectSilentMatchServer(host, Random.Shared.Next(100_000, 999_999));

        IDatabase distributedCache = host.Services.GetRequiredService<IDatabase>();

        StaleHostReaper staleHostReaper = new (distributedCache, NullLogger<StaleHostReaper>.Instance);

        try
        {
            // The Match Server Logs In Again Over HTTP, Which Gives Its Registration A New Session Cookie, While Its Silent Session Is Still In The Pool
            MatchServer registration = await distributedCache.GetMatchServerBySessionCookie(cookie) ?? throw new InvalidOperationException("The Match Server Is Not Registered");

            registration.Cookie = Guid.CreateVersion7().ToString();

            await distributedCache.SetMatchServer(registration);

            await staleHostReaper.Sweep(SilentSessionsSweep);

            using (Assert.Multiple())
            {
                await Assert.That(Context.MatchServerChatSessions.ContainsKey(serverID)).IsFalse();
                await Assert.That((await distributedCache.GetMatchServerByID(serverID))?.Cookie).IsEqualTo(registration.Cookie);
            }
        }

        finally
        {
            client.Dispose();

            await distributedCache.RemoveMatchServerByID(serverID);
        }
    }

    [Test]
    public async Task The_Connection_Of_A_Silent_Session_Is_Closed_Although_The_Distributed_Cache_Fails()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        (int serverID, _, TcpClient client) = await ConnectSilentMatchServer(host, ChatTestData.NextSeededServerID());

        IDatabase distributedCache = host.Services.GetRequiredService<IDatabase>();

        // The First Read Of The Registration Is The One Which Signs "quit"
        IDatabase failingDistributedCache = InterleavedDistributedCache.Wrap(distributedCache,
            (method, arguments) => InterleavedDistributedCache.IsHashRead(method, arguments, "MATCH-SERVERS"),
            _ => throw new RedisConnectionException(ConnectionFailureType.SocketFailure, CommandFlags.None, "The Distributed Cache Cannot Be Reached"));

        StaleHostReaper staleHostReaper = new (failingDistributedCache, NullLogger<StaleHostReaper>.Instance);

        try
        {
            await Assert.That(async () => await staleHostReaper.Sweep(SilentSessionsSweep)).Throws<RedisConnectionException>();

            using (Assert.Multiple())
            {
                await Assert.That(await ChatTestProtocol.WaitForClose(client.GetStream(), TimeSpan.FromSeconds(10))).IsTrue();
                await Assert.That(Context.MatchServerChatSessions.ContainsKey(serverID)).IsFalse();
            }
        }

        finally
        {
            client.Dispose();

            await distributedCache.RemoveMatchServerByID(serverID);
        }
    }

    /// <summary>
    ///     A match server which stops answering during a match may resume, so it must not be told to quit, and it needs its registration to be accepted when it connects again.
    ///     An idle match server which has announced a match hosts it, although its status does not say so yet.
    /// </summary>
    [Test]
    [Arguments(ChatProtocol.ServerStatus.SERVER_STATUS_ACTIVE, false)]
    [Arguments(ChatProtocol.ServerStatus.SERVER_STATUS_LOADING, false)]
    [Arguments(ChatProtocol.ServerStatus.SERVER_STATUS_UNKNOWN, false)]
    [Arguments(ChatProtocol.ServerStatus.SERVER_STATUS_IDLE, true)]
    [Arguments(ChatProtocol.ServerStatus.SERVER_STATUS_SLEEPING, true)]
    public async Task A_Silent_Match_Server_Which_May_Be_Hosting_Is_Not_Told_To_Quit_And_Can_Connect_Again(ChatProtocol.ServerStatus lastStatus, bool hasAnnouncedMatch)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        (int serverID, string cookie, TcpClient client) = await ConnectSilentMatchServer(host, ChatTestData.NextSeededServerID(), lastStatus);

        MatchmakingMatch announcedMatch = MatchmakingTestBuilder.BuildMatchOnServer(serverID, MatchmakingMatchState.ServerAllocated);

        IDatabase distributedCache = host.Services.GetRequiredService<IDatabase>();

        StaleHostReaper staleHostReaper = new (distributedCache, NullLogger<StaleHostReaper>.Instance);

        TcpClient? reconnectedClient = null;

        try
        {
            if (hasAnnouncedMatch)
                MatchmakingService.ActiveMatches.TryAdd(announcedMatch.GUID, announcedMatch);

            await staleHostReaper.Sweep(SilentSessionsSweep);

            string? quitSessionCookie = await ChatTestProtocol.ReadUntilRemoteCommand(client.GetStream(), "quit", TimeSpan.FromSeconds(10));

            using (Assert.Multiple())
            {
                await Assert.That(quitSessionCookie).IsNull();
                await Assert.That(await ChatTestProtocol.WaitForClose(client.GetStream(), TimeSpan.FromSeconds(10))).IsTrue();
                await Assert.That(Context.MatchServerChatSessions.ContainsKey(serverID)).IsFalse();
                await Assert.That((await distributedCache.GetMatchServerByID(serverID))?.Cookie).IsEqualTo(cookie);
            }

            // The Handshake Throws When It Is Not Accepted
            reconnectedClient = await host.ConnectAndAuthenticateMatchServerAsync(serverID, cookie);
        }

        finally
        {
            MatchmakingService.ActiveMatches.TryRemove(announcedMatch.GUID, out _);

            client.Dispose();
            reconnectedClient?.Dispose();

            await distributedCache.RemoveMatchServerByID(serverID);
        }
    }

    /// <summary>
    ///     A match server which may be hosting can come back and finish its match for as long as the match information of its match is kept, so its registration is kept as long, although every other host without a chat session is reaped much sooner.
    /// </summary>
    [Test]
    [Arguments(ChatProtocol.ServerStatus.SERVER_STATUS_ACTIVE, false)]
    [Arguments(ChatProtocol.ServerStatus.SERVER_STATUS_LOADING, false)]
    [Arguments(ChatProtocol.ServerStatus.SERVER_STATUS_IDLE, true)]
    [Arguments(ChatProtocol.ServerStatus.SERVER_STATUS_SLEEPING, true)]
    [Arguments(ChatProtocol.ServerStatus.SERVER_STATUS_CRASHED, true)]
    [Arguments(ChatProtocol.ServerStatus.SERVER_STATUS_UNKNOWN, true)]
    public async Task A_Silent_Match_Server_Which_May_Be_Hosting_Is_Reaped_Once_The_Lifetime_Of_Its_Match_Information_Has_Passed_Since_Its_Connection_Was_Closed(ChatProtocol.ServerStatus lastStatus, bool hasAnnouncedMatch)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        (int serverID, _, TcpClient client) = await ConnectSilentMatchServer(host, ChatTestData.NextSeededServerID(), lastStatus);

        MatchmakingMatch announcedMatch = MatchmakingTestBuilder.BuildMatchOnServer(serverID, MatchmakingMatchState.ServerAllocated);

        IDatabase distributedCache = host.Services.GetRequiredService<IDatabase>();

        StaleHostReaper staleHostReaper = new (distributedCache, NullLogger<StaleHostReaper>.Instance);

        try
        {
            if (hasAnnouncedMatch)
                MatchmakingService.ActiveMatches.TryAdd(announcedMatch.GUID, announcedMatch);

            // The Match Server Is Silent Before The Sweep Which Closes Its Connection, Which Must Not Count Towards The Time For Which Its Registration Is Kept
            await staleHostReaper.Sweep(SilentSessionsSweep);
            await staleHostReaper.Sweep(SilentSessionsSweep + DistributedCacheExtensions.MatchInformationLifetimeAfterTheMatch - TimeSpan.FromSeconds(1));

            MatchServer? registrationWithinTheLifetime = await distributedCache.GetMatchServerByID(serverID);

            await staleHostReaper.Sweep(SilentSessionsSweep + DistributedCacheExtensions.MatchInformationLifetimeAfterTheMatch);

            using (Assert.Multiple())
            {
                await Assert.That(registrationWithinTheLifetime).IsNotNull();
                await Assert.That(await distributedCache.GetMatchServerByID(serverID)).IsNull();
            }
        }

        finally
        {
            MatchmakingService.ActiveMatches.TryRemove(announcedMatch.GUID, out _);

            client.Dispose();

            await distributedCache.RemoveMatchServerByID(serverID);
        }
    }

    /// <summary>
    ///     A registration outlives the chat server, which has seen no chat session of the match server since it started, and knows no match which the match server announced, so the recorded status alone tells whether the match server may be hosting.
    ///     A match server which has only just registered has recorded none.
    /// </summary>
    [Test]
    [Arguments(ChatProtocol.ServerStatus.SERVER_STATUS_ACTIVE, true)]
    [Arguments(ChatProtocol.ServerStatus.SERVER_STATUS_LOADING, true)]
    [Arguments(ChatProtocol.ServerStatus.SERVER_STATUS_IDLE, false)]
    [Arguments(ChatProtocol.ServerStatus.SERVER_STATUS_SLEEPING, false)]
    [Arguments(ChatProtocol.ServerStatus.SERVER_STATUS_CRASHED, false)]
    [Arguments(ChatProtocol.ServerStatus.SERVER_STATUS_KILLED, false)]
    [Arguments(ChatProtocol.ServerStatus.SERVER_STATUS_UNKNOWN, false)]
    public async Task A_Match_Server_Which_The_Chat_Server_Has_Not_Seen_Outlasts_The_Grace_Period_Only_When_Its_Registration_Says_That_It_Hosts(ChatProtocol.ServerStatus recordedStatus, bool outlastsTheGracePeriod)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        (int hostAccountID, string hostAccountName) = await ChatTestData.SeedAccount(host.Services, AccountType.ServerHost);

        int serverID = ChatTestData.NextSeededServerID();

        await ChatTestData.SeedMatchServer(host.Services, serverID, hostAccountID, hostAccountName, Guid.CreateVersion7().ToString(), status: recordedStatus);

        IDatabase distributedCache = host.Services.GetRequiredService<IDatabase>();

        StaleHostReaper staleHostReaper = new (distributedCache, NullLogger<StaleHostReaper>.Instance);

        try
        {
            await staleHostReaper.Sweep(SilentSessionsSweep);
            await staleHostReaper.Sweep(SilentSessionsSweep + StaleHostReaper.StaleGracePeriod - TimeSpan.FromSeconds(1));

            MatchServer? registrationWithinTheGracePeriod = await distributedCache.GetMatchServerByID(serverID);

            await staleHostReaper.Sweep(SilentSessionsSweep + StaleHostReaper.StaleGracePeriod);

            using (Assert.Multiple())
            {
                await Assert.That(registrationWithinTheGracePeriod).IsNotNull();
                await Assert.That(await distributedCache.GetMatchServerByID(serverID) is not null).IsEqualTo(outlastsTheGracePeriod);
            }
        }

        finally
        {
            await distributedCache.RemoveMatchServerByID(serverID);
        }
    }

    /// <summary>
    ///     When a whole machine is cut off, the registration of its match server manager is reaped long before that of a match server which may be hosting, so the return of the match server, its next status, and the removal of its registration must not need it.
    /// </summary>
    [Test]
    public async Task A_Hosting_Match_Server_Comes_Back_After_The_Registration_Of_Its_Manager_Was_Reaped()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        (int hostAccountID, string hostAccountName) = await ChatTestData.SeedAccount(host.Services, AccountType.ServerHost);

        int serverID = ChatTestData.NextSeededServerID();
        int serverManagerID = hostAccountName.GetDeterministicInt32Hash();
        string cookie = Guid.CreateVersion7().ToString();

        await ChatTestData.SeedMatchServerManager(host.Services, serverManagerID, hostAccountID, hostAccountName, Guid.CreateVersion7().ToString());

        await ChatTestData.SeedMatchServer(host.Services, serverID, hostAccountID, hostAccountName, cookie, status: ChatProtocol.ServerStatus.SERVER_STATUS_ACTIVE, matchServerManagerID: serverManagerID);

        IDatabase distributedCache = host.Services.GetRequiredService<IDatabase>();

        StaleHostReaper staleHostReaper = new (distributedCache, NullLogger<StaleHostReaper>.Instance);

        try
        {
            await staleHostReaper.Sweep(SilentSessionsSweep);
            await staleHostReaper.Sweep(SilentSessionsSweep + StaleHostReaper.StaleGracePeriod);

            MatchServerManager? managerRegistration = await distributedCache.GetMatchServerManagerByID(serverManagerID);

            // The Handshake Throws When It Is Not Accepted
            using TcpClient client = await host.ConnectAndAuthenticateMatchServerAsync(serverID, cookie);

            // The Match Server Reports That Its Match Is Over
            await ChatTestProtocol.WriteFrame(client.GetStream(), ChatTestProtocol.BuildServerStatus(serverID, ChatProtocol.ServerStatus.SERVER_STATUS_IDLE, "RETURNED"));

            bool statusRecorded = await ChatTestProtocol.WaitUntil(async () => await distributedCache.GetMatchServerByID(serverID) is { Status: ChatProtocol.ServerStatus.SERVER_STATUS_IDLE }, TimeSpan.FromSeconds(10));

            MatchServer registration = await distributedCache.GetMatchServerByID(serverID) ?? throw new InvalidOperationException("The Match Server Is Not Registered");

            RegistrationRemoval removal = await distributedCache.RemoveMatchServerRegistration(registration);

            using (Assert.Multiple())
            {
                await Assert.That(managerRegistration).IsNull();
                await Assert.That(statusRecorded).IsTrue();
                await Assert.That(removal).IsEqualTo(RegistrationRemoval.Removed);
            }
        }

        finally
        {
            await distributedCache.RemoveMatchServerByID(serverID);
        }
    }

    /// <summary>
    ///     A match server which was killed hosts nothing any more, whatever it reported before and whichever match it announced.
    /// </summary>
    [Test]
    [Arguments(ChatProtocol.ServerStatus.SERVER_STATUS_ACTIVE)]
    [Arguments(ChatProtocol.ServerStatus.SERVER_STATUS_LOADING)]
    [Arguments(ChatProtocol.ServerStatus.SERVER_STATUS_IDLE)]
    public async Task A_Match_Server_Which_Reports_That_It_Was_Killed_Loses_Its_Registration_At_Once(ChatProtocol.ServerStatus previousStatus)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        (int serverID, string cookie, TcpClient client) = await ConnectSilentMatchServer(host, ChatTestData.NextSeededServerID(), previousStatus);

        MatchmakingMatch announcedMatch = MatchmakingTestBuilder.BuildMatchOnServer(serverID, MatchmakingMatchState.ServerAllocated);

        IDatabase distributedCache = host.Services.GetRequiredService<IDatabase>();

        try
        {
            MatchmakingService.ActiveMatches.TryAdd(announcedMatch.GUID, announcedMatch);

            await ChatTestProtocol.WriteFrame(client.GetStream(), ChatTestProtocol.BuildServerStatus(serverID, ChatProtocol.ServerStatus.SERVER_STATUS_KILLED, "KILLED"));

            string? quitSessionCookie = await ChatTestProtocol.ReadUntilRemoteCommand(client.GetStream(), "quit", TimeSpan.FromSeconds(10));

            // The Connection Is Closed Last, So By Then The Registration Is Gone
            bool closed = await ChatTestProtocol.WaitForClose(client.GetStream(), TimeSpan.FromSeconds(10));

            using (Assert.Multiple())
            {
                await Assert.That(quitSessionCookie).IsEqualTo(cookie);
                await Assert.That(closed).IsTrue();
                await Assert.That(Context.MatchServerChatSessions.ContainsKey(serverID)).IsFalse();
                await Assert.That(await distributedCache.GetMatchServerByID(serverID)).IsNull();
            }
        }

        finally
        {
            MatchmakingService.ActiveMatches.TryRemove(announcedMatch.GUID, out _);

            client.Dispose();

            await distributedCache.RemoveMatchServerByID(serverID);
        }
    }

    /// <summary>
    ///     The instant of a sweep which judges only the sessions of <see cref="ConnectSilentMatchServer"/> silent, because it is long past for every other session.
    /// </summary>
    private static readonly DateTimeOffset SilentSessionsSweep = DateTimeOffset.UnixEpoch.AddDays(1);

    /// <summary>
    ///     Registers and connects a match server whose session has been silent since it reported the given status, for longer than the stale host reaper allows, as of <see cref="SilentSessionsSweep"/>.
    /// </summary>
    private static async Task<(int ServerID, string Cookie, TcpClient Client)> ConnectSilentMatchServer(ChatServerHost host, int serverID, ChatProtocol.ServerStatus lastStatus = ChatProtocol.ServerStatus.SERVER_STATUS_IDLE)
    {
        (int hostAccountID, string hostAccountName) = await ChatTestData.SeedAccount(host.Services, AccountType.ServerHost);

        string cookie = Guid.CreateVersion7().ToString();

        await ChatTestData.SeedMatchServer(host.Services, serverID, hostAccountID, hostAccountName, cookie, status: lastStatus);

        TcpClient client = await host.ConnectAndAuthenticateMatchServerAsync(serverID, cookie);

        MatchServerChatSessionMetadata metadata = Context.MatchServerChatSessions[serverID].Metadata;

        metadata.Status = lastStatus;
        metadata.LastStatusUpdate = DateTimeOffset.UnixEpoch;

        return (serverID, cookie, client);
    }

    /// <summary>
    ///     What has become of a match server's registration since its handshake.
    /// </summary>
    public enum RegistrationChange
    {
        None,
        Renewed,
        Removed
    }

    /// <summary>
    ///     A match server only executes a remote command which is signed with its current session cookie, which it replaces after every match without connecting again.
    /// </summary>
    [Test]
    [Arguments(ChatProtocol.ServerStatus.SERVER_STATUS_IDLE, RegistrationChange.None)]
    [Arguments(ChatProtocol.ServerStatus.SERVER_STATUS_IDLE, RegistrationChange.Renewed)]
    [Arguments(ChatProtocol.ServerStatus.SERVER_STATUS_IDLE, RegistrationChange.Removed)]
    [Arguments(ChatProtocol.ServerStatus.SERVER_STATUS_SLEEPING, RegistrationChange.None)]
    [Arguments(ChatProtocol.ServerStatus.SERVER_STATUS_CRASHED, RegistrationChange.None)]
    public async Task Graceful_Terminate_Delivers_The_Quit_Remote_Command_Signed_With_The_Current_Session_Cookie_To_A_Match_Server_Which_Hosts_Nothing(ChatProtocol.ServerStatus lastStatus, RegistrationChange registrationChange)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        (int hostAccountID, string hostAccountName) = await ChatTestData.SeedAccount(host.Services, AccountType.ServerHost);

        int serverID = Random.Shared.Next(100_000, 999_999);
        string cookie = Guid.CreateVersion7().ToString();

        await ChatTestData.SeedMatchServer(host.Services, serverID, hostAccountID, hostAccountName, cookie);

        using TcpClient client = await host.ConnectMatchServerAsync();

        NetworkStream stream = client.GetStream();

        await ChatTestProtocol.WriteFrame(stream, ChatTestProtocol.BuildServerHandshake(serverID, cookie));

        // Wait For The Handshake To Register The Session In The Pool, Then Terminate It Gracefully
        await ChatTestProtocol.WaitUntil(() => Context.MatchServerChatSessions.ContainsKey(serverID), TimeSpan.FromSeconds(10));

        MatchServerChatSession session = Context.MatchServerChatSessions[serverID].UpdateStatus(lastStatus);

        IDatabase distributedCacheStore = host.Services.GetRequiredService<IDatabase>();

        string renewedCookie = Guid.CreateVersion7().ToString();

        if (registrationChange is RegistrationChange.Renewed)
            await ChatTestData.SeedMatchServer(host.Services, serverID, hostAccountID, hostAccountName, renewedCookie);

        if (registrationChange is RegistrationChange.Removed)
            await distributedCacheStore.RemoveMatchServerByID(serverID);

        try
        {
            await session.Terminate(distributedCacheStore);

            // The Graceful Teardown Must Flush The "quit" Remote Command To The Match Server Before The Socket Is Closed
            string? sessionCookie = await ChatTestProtocol.ReadUntilRemoteCommand(stream, "quit", TimeSpan.FromSeconds(10));

            MatchServer? registration = await distributedCacheStore.GetMatchServerByID(serverID);

            using (Assert.Multiple())
            {
                await Assert.That(sessionCookie).IsEqualTo(registrationChange is RegistrationChange.Renewed ? renewedCookie : cookie);

                // Only A Registration Which Still Carries The Session Cookie Of The Handshake Is Removed, Because A New Process Of The Match Server Registers Before It Connects
                await Assert.That(registration?.Cookie).IsEqualTo(registrationChange is RegistrationChange.Renewed ? renewedCookie : null);
            }
        }

        finally
        {
            await distributedCacheStore.RemoveMatchServerByID(serverID);
        }
    }

    [Test]
    public async Task The_Database_Context_Of_A_Command_Is_Disposed_Once_The_Command_Has_Finished()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        (int hostAccountID, string hostAccountName) = await ChatTestData.SeedAccount(host.Services, AccountType.ServerHost);

        int serverID = Random.Shared.Next(100_000, 999_999);
        string cookie = Guid.CreateVersion7().ToString();

        await ChatTestData.SeedMatchServer(host.Services, serverID, hostAccountID, hostAccountName, cookie);

        using DatabaseContextObserver observer = new (host.DatabaseConnectionString);

        // The Handshake Reads The Host Account Of The Match Server Through The Database Context Of The Command
        using TcpClient client = await host.ConnectAndAuthenticateMatchServerAsync(serverID, cookie);

        bool everyContextDisposed = await ChatTestProtocol.WaitUntil(() => observer.LiveContextsCount is 0, TimeSpan.FromSeconds(10));

        using (Assert.Multiple())
        {
            await Assert.That(observer.InitialisedContextsCount).IsGreaterThan(0);
            await Assert.That(everyContextDisposed).IsTrue();
        }
    }
}
