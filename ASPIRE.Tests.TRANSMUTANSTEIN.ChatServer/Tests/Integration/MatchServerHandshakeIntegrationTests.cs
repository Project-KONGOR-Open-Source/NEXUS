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

        // A Database Context Of Its Own, Because The Host's Database Contexts Retry Failed Commands, Which Rules Out A Transaction Begun Outside Them
        await using MerrickContext databaseContext = new (new DbContextOptionsBuilder<MerrickContext>().UseSqlServer(host.DatabaseConnectionString).Options);

        try
        {
            await staleHostReaper.Sweep(now);

            using TcpClient client = await host.ConnectMatchServerAsync();

            NetworkStream stream = client.GetStream();

            bool handshakeHeld;
            bool sweptWhileHeld;
            bool registeredAfterSweep;

            Task sweep;

            await using (IDbContextTransaction transaction = await databaseContext.Database.BeginTransactionAsync())
            {
                // A Change Of The Accounts Table's Schema, Which Is Rolled Back, Stops The Handshake At Its Look-Up Of The Host Account, After It Has Checked The Registration And Before Its Session Joins The Pool; Nothing Less Stops It, Because The Database Reads Committed Snapshots
                await databaseContext.Database.ExecuteSqlRawAsync("ALTER TABLE [core].[Accounts] ADD [HeldByTest] INT NULL");

                await ChatTestProtocol.WriteFrame(stream, ChatTestProtocol.BuildServerHandshake(serverID, cookie));

                handshakeHeld = await ChatTestProtocol.WaitUntil(async () =>
                    await databaseContext.Database.SqlQuery<int>($"SELECT COUNT(*) AS [Value] FROM sys.dm_exec_requests WHERE blocking_session_id = @@SPID").SingleAsync() > 0, TimeSpan.FromSeconds(10));

                sweep = staleHostReaper.Sweep(now + StaleHostReaper.StaleGracePeriod);

                // A Sweep Which Waited For The Handshake Would Not Finish While It Is Held
                await Task.WhenAny(sweep, Task.Delay(TimeSpan.FromSeconds(10)));

                sweptWhileHeld = sweep.IsCompleted;
                registeredAfterSweep = await distributedCache.GetMatchServerBySessionCookie(cookie) is not null;

                await transaction.RollbackAsync();
            }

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

    [Test]
    public async Task Graceful_Terminate_Delivers_The_Quit_Remote_Command()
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

        MatchServerChatSession session = Context.MatchServerChatSessions[serverID];

        await using (AsyncServiceScope scope = host.Services.CreateAsyncScope())
        {
            IDatabase distributedCacheStore = scope.ServiceProvider.GetRequiredService<IDatabase>();

            await session.Terminate(distributedCacheStore);
        }

        // The Graceful Teardown Must Flush The "quit" Remote Command To The Match Server Before The Socket Is Closed
        bool quitDelivered = await ChatTestProtocol.ReadUntilRemoteCommand(stream, "quit", TimeSpan.FromSeconds(10));

        await Assert.That(quitDelivered).IsTrue();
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
