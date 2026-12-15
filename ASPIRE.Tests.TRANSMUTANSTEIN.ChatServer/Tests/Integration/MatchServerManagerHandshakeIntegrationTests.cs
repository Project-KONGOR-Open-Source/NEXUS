namespace ASPIRE.Tests.TRANSMUTANSTEIN.ChatServer.Tests.Integration;

/// <summary>
///     Drives the match server manager handshake against the real host over a real socket.
/// </summary>
[NotInParallel(nameof(ChatServerHost))]
public sealed class MatchServerManagerHandshakeIntegrationTests(ServiceContainerContext containerContext)
{
    private static readonly TimeSpan FrameTimeout = TimeSpan.FromSeconds(10);

    [Test]
    public async Task A_Match_Server_Manager_Which_Sends_Its_Disconnect_Before_It_Reconnects_Keeps_Its_Registration_And_Is_Accepted_Again()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        (int hostAccountID, string hostAccountName) = await ChatTestData.SeedAccount(host.Services, AccountType.ServerHost);

        int serverManagerID = hostAccountName.GetDeterministicInt32Hash();
        string cookie = Guid.CreateVersion7().ToString();

        await ChatTestData.SeedMatchServerManager(host.Services, serverManagerID, hostAccountID, hostAccountName, cookie);

        IDatabase distributedCache = host.Services.GetRequiredService<IDatabase>();

        try
        {
            using TcpClient first = await host.ConnectMatchServerManagerAsync();

            NetworkStream firstStream = first.GetStream();

            await ChatTestProtocol.WriteFrame(firstStream, ChatTestProtocol.BuildServerManagerHandshake(serverManagerID, cookie));

            ushort firstReply;

            using (CancellationTokenSource timeout = new (FrameTimeout))
                firstReply = await ChatTestProtocol.ReadCommand(firstStream, timeout.Token);

            // The Match Server Manager Sends Its Disconnect Before Every Reconnection, As After Its Chat Connection Times Out, And Not Only When It Shuts Down
            await ChatTestProtocol.WriteFrame(firstStream, ChatTestProtocol.BuildServerManagerDisconnect());

            bool disconnected = await ChatTestProtocol.WaitForClose(firstStream, FrameTimeout);

            using TcpClient second = await host.ConnectMatchServerManagerAsync();

            NetworkStream secondStream = second.GetStream();

            await ChatTestProtocol.WriteFrame(secondStream, ChatTestProtocol.BuildServerManagerHandshake(serverManagerID, cookie));

            ushort secondReply;

            using (CancellationTokenSource timeout = new (FrameTimeout))
                secondReply = await ChatTestProtocol.ReadCommand(secondStream, timeout.Token);

            MatchServerManager? registration = await distributedCache.GetMatchServerManagerByID(serverManagerID);

            using (Assert.Multiple())
            {
                await Assert.That(firstReply).IsEqualTo((ushort) ChatProtocol.ChatServerToServerManager.NET_CHAT_SM_ACCEPT);
                await Assert.That(disconnected).IsTrue();
                await Assert.That(secondReply).IsEqualTo((ushort) ChatProtocol.ChatServerToServerManager.NET_CHAT_SM_ACCEPT);
                await Assert.That(registration?.Cookie).IsEqualTo(cookie);
            }
        }

        finally
        {
            if (await distributedCache.GetMatchServerManagerByID(serverManagerID) is MatchServerManager cachedMatchServerManager)
                await distributedCache.RemoveMatchServerManagerRegistration(cachedMatchServerManager);
        }
    }

    [Test]
    public async Task A_Match_Server_Manager_Accepted_Since_It_Was_Observed_Missing_Is_Given_A_Full_Grace_Period_When_It_Drops_Again()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        (int hostAccountID, string hostAccountName) = await ChatTestData.SeedAccount(host.Services, AccountType.ServerHost);

        int serverManagerID = hostAccountName.GetDeterministicInt32Hash();
        string cookie = Guid.CreateVersion7().ToString();

        await ChatTestData.SeedMatchServerManager(host.Services, serverManagerID, hostAccountID, hostAccountName, cookie);

        IDatabase distributedCache = host.Services.GetRequiredService<IDatabase>();

        StaleHostReaper staleHostReaper = host.Services.GetRequiredService<StaleHostReaper>();

        DateTimeOffset now = DateTimeOffset.UtcNow;

        try
        {
            // The Manager Has No Chat Session Yet, So The Sweep Observes It Missing
            await staleHostReaper.Sweep(now);

            using TcpClient manager = await host.ConnectMatchServerManagerAsync();

            NetworkStream stream = manager.GetStream();

            await ChatTestProtocol.WriteFrame(stream, ChatTestProtocol.BuildServerManagerHandshake(serverManagerID, cookie));

            ushort reply;

            using (CancellationTokenSource timeout = new (FrameTimeout))
                reply = await ChatTestProtocol.ReadCommand(stream, timeout.Token);

            // The Connection Drops Again Before Any Sweep Sees Its Session
            await ChatTestProtocol.WriteFrame(stream, ChatTestProtocol.BuildServerManagerDisconnect());

            bool leftThePool = await ChatTestProtocol.WaitUntil(() => Context.MatchServerManagerChatSessions.ContainsKey(serverManagerID) is false, FrameTimeout);

            await staleHostReaper.Sweep(now + StaleHostReaper.StaleGracePeriod);

            MatchServerManager? registration = await distributedCache.GetMatchServerManagerByID(serverManagerID);

            using (Assert.Multiple())
            {
                await Assert.That(reply).IsEqualTo((ushort) ChatProtocol.ChatServerToServerManager.NET_CHAT_SM_ACCEPT);
                await Assert.That(leftThePool).IsTrue();
                await Assert.That(registration?.Cookie).IsEqualTo(cookie);
            }
        }

        finally
        {
            if (await distributedCache.GetMatchServerManagerByID(serverManagerID) is MatchServerManager cachedMatchServerManager)
                await distributedCache.RemoveMatchServerManagerRegistration(cachedMatchServerManager);
        }
    }

    [Test]
    public async Task A_Match_Server_Manager_Whose_Handshake_Checks_Its_Registration_While_The_Reaper_Removes_It_Waits_For_The_Reaper_And_Is_Rejected()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        (int hostAccountID, string hostAccountName) = await ChatTestData.SeedAccount(host.Services, AccountType.ServerHost);

        int serverManagerID = hostAccountName.GetDeterministicInt32Hash();
        string cookie = Guid.CreateVersion7().ToString();

        await ChatTestData.SeedMatchServerManager(host.Services, serverManagerID, hostAccountID, hostAccountName, cookie);

        IDatabase distributedCache = host.Services.GetRequiredService<IDatabase>();

        TcpClient? manager = null;

        bool acceptedWhileReaped = false;
        bool reaping = false;

        // The Handshake Is Sent Once The Reaper Has Found The Match Server Manager Missing From The Pool And Has Read Its Registration To Remove It, And Is Given Time To Be Accepted Before The Reaper Goes On
        IDatabase interleavedDistributedCache = InterleavedDistributedCache.Wrap(distributedCache,
            (method, arguments) => reaping && InterleavedDistributedCache.IsHashRead(method, arguments, "MATCH-SERVER-MANAGERS") && arguments?.ElementAtOrDefault(1) is RedisValue field && field == hostAccountName,
            async _ =>
            {
                manager = await host.ConnectMatchServerManagerAsync();

                await ChatTestProtocol.WriteFrame(manager.GetStream(), ChatTestProtocol.BuildServerManagerHandshake(serverManagerID, cookie));

                acceptedWhileReaped = await ChatTestProtocol.WaitUntil(() => Context.MatchServerManagerChatSessions.ContainsKey(serverManagerID), TimeSpan.FromSeconds(2));
            });

        StaleHostReaper staleHostReaper = new (interleavedDistributedCache, NullLogger<StaleHostReaper>.Instance);

        // An Instant Long Past, So That No Match Server Session In The Pool Is Judged A Zombie
        DateTimeOffset now = DateTimeOffset.UnixEpoch.AddDays(1);

        try
        {
            await staleHostReaper.Sweep(now);

            reaping = true;

            await staleHostReaper.Sweep(now + StaleHostReaper.StaleGracePeriod);

            ChatBuffer? reject = manager is null ? null : await ChatTestProtocol.ReadUntilCommand(manager.GetStream(), ChatProtocol.ChatServerToServerManager.NET_CHAT_SM_REJECT, FrameTimeout);

            using (Assert.Multiple())
            {
                await Assert.That(acceptedWhileReaped).IsFalse();
                await Assert.That(reject).IsNotNull();
                await Assert.That(Context.MatchServerManagerChatSessions.ContainsKey(serverManagerID)).IsFalse();
                await Assert.That(await distributedCache.GetMatchServerManagerByID(serverManagerID)).IsNull();
            }
        }

        finally
        {
            manager?.Dispose();

            if (await distributedCache.GetMatchServerManagerByID(serverManagerID) is MatchServerManager cachedMatchServerManager)
                await distributedCache.RemoveMatchServerManagerRegistration(cachedMatchServerManager);
        }
    }

    [Test]
    public async Task A_Match_Server_Manager_Whose_Handshake_Has_Checked_Its_Registration_Is_Left_By_The_Reaper_Which_Does_Not_Wait_For_The_Handshake()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        (int hostAccountID, string hostAccountName) = await ChatTestData.SeedAccount(host.Services, AccountType.ServerHost);

        int serverManagerID = hostAccountName.GetDeterministicInt32Hash();
        string cookie = Guid.CreateVersion7().ToString();

        await ChatTestData.SeedMatchServerManager(host.Services, serverManagerID, hostAccountID, hostAccountName, cookie);

        IDatabase distributedCache = host.Services.GetRequiredService<IDatabase>();

        StaleHostReaper staleHostReaper = new (distributedCache, NullLogger<StaleHostReaper>.Instance);

        // An Instant Long Past, So That No Match Server Session In The Pool Is Judged A Zombie
        DateTimeOffset now = DateTimeOffset.UnixEpoch.AddDays(1);

        // A Database Context Of Its Own, Because The Host's Database Contexts Retry Failed Commands, Which Rules Out A Transaction Begun Outside Them
        await using MerrickContext databaseContext = new (new DbContextOptionsBuilder<MerrickContext>().UseSqlServer(host.DatabaseConnectionString).Options);

        try
        {
            await staleHostReaper.Sweep(now);

            using TcpClient manager = await host.ConnectMatchServerManagerAsync();

            NetworkStream stream = manager.GetStream();

            bool handshakeHeld;
            bool sweptWhileHeld;
            bool registeredAfterSweep;

            Task sweep;

            await using (IDbContextTransaction transaction = await databaseContext.Database.BeginTransactionAsync())
            {
                // A Change Of The Accounts Table's Schema, Which Is Rolled Back, Stops The Handshake At Its Look-Up Of The Host Account, After It Has Checked The Registration And Before Its Session Joins The Pool; Nothing Less Stops It, Because The Database Reads Committed Snapshots
                await databaseContext.Database.ExecuteSqlRawAsync("ALTER TABLE [core].[Accounts] ADD [HeldByTest] INT NULL");

                await ChatTestProtocol.WriteFrame(stream, ChatTestProtocol.BuildServerManagerHandshake(serverManagerID, cookie));

                handshakeHeld = await ChatTestProtocol.WaitUntil(async () =>
                    await databaseContext.Database.SqlQuery<int>($"SELECT COUNT(*) AS [Value] FROM sys.dm_exec_requests WHERE blocking_session_id = @@SPID").SingleAsync() > 0, FrameTimeout);

                sweep = staleHostReaper.Sweep(now + StaleHostReaper.StaleGracePeriod);

                // A Sweep Which Waited For The Handshake Would Not Finish While It Is Held
                await Task.WhenAny(sweep, Task.Delay(TimeSpan.FromSeconds(10)));

                sweptWhileHeld = sweep.IsCompleted;
                registeredAfterSweep = await distributedCache.GetMatchServerManagerBySessionCookie(cookie) is not null;

                await transaction.RollbackAsync();
            }

            await sweep;

            ushort reply;

            using (CancellationTokenSource timeout = new (FrameTimeout))
                reply = await ChatTestProtocol.ReadCommand(stream, timeout.Token);

            using (Assert.Multiple())
            {
                await Assert.That(handshakeHeld).IsTrue();
                await Assert.That(sweptWhileHeld).IsTrue();
                await Assert.That(registeredAfterSweep).IsTrue();
                await Assert.That(reply).IsEqualTo((ushort) ChatProtocol.ChatServerToServerManager.NET_CHAT_SM_ACCEPT);
                await Assert.That(await distributedCache.GetMatchServerManagerBySessionCookie(cookie)).IsNotNull();
            }
        }

        finally
        {
            if (await distributedCache.GetMatchServerManagerByID(serverManagerID) is MatchServerManager cachedMatchServerManager)
                await distributedCache.RemoveMatchServerManagerRegistration(cachedMatchServerManager);
        }
    }

    [Test]
    [Arguments(ChatProtocol.CHAT_PROTOCOL_EXTERNAL_VERSION - 1, ChatProtocol.ChatRejectReason.ECR_BAD_VERSION)]
    [Arguments(ChatProtocol.CHAT_PROTOCOL_EXTERNAL_VERSION, ChatProtocol.ChatRejectReason.ECR_AUTH_FAILED)]
    public async Task A_Rejected_Match_Server_Manager_Receives_The_Reason_Which_It_Reads_And_Is_Disconnected(uint chatProtocolVersion, ChatProtocol.ChatRejectReason expectedReason)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using TcpClient manager = await host.ConnectMatchServerManagerAsync();

        NetworkStream stream = manager.GetStream();

        // The Session Cookie Is Unknown, Which Is Only Checked Once The Chat Protocol Version Matches
        await ChatTestProtocol.WriteFrame(stream, ChatTestProtocol.BuildServerManagerHandshake(serverManagerID: 1, Guid.CreateVersion7().ToString(), (int) chatProtocolVersion));

        ChatBuffer? reject = await ChatTestProtocol.ReadUntilCommand(stream, ChatProtocol.ChatServerToServerManager.NET_CHAT_SM_REJECT, FrameTimeout);

        ChatProtocol.ChatRejectReason? reason = (ChatProtocol.ChatRejectReason?) reject?.ReadInt8();

        bool disconnected = await ChatTestProtocol.WaitForClose(stream, FrameTimeout);

        using (Assert.Multiple())
        {
            await Assert.That(reject).IsNotNull();
            await Assert.That(reason).IsEqualTo(expectedReason);
            await Assert.That(reject?.Offset).IsEqualTo(reject?.Size);
            await Assert.That(disconnected).IsTrue();
        }
    }

    [Test]
    public async Task A_Match_Server_Manager_Which_Reports_A_Drain_Keeps_Its_Session_And_Its_Registration()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        (int hostAccountID, string hostAccountName) = await ChatTestData.SeedAccount(host.Services, AccountType.ServerHost);

        int serverManagerID = hostAccountName.GetDeterministicInt32Hash();
        string cookie = Guid.CreateVersion7().ToString();

        await ChatTestData.SeedMatchServerManager(host.Services, serverManagerID, hostAccountID, hostAccountName, cookie);

        IDatabase distributedCache = host.Services.GetRequiredService<IDatabase>();

        try
        {
            using TcpClient manager = await host.ConnectMatchServerManagerAsync();

            NetworkStream stream = manager.GetStream();

            await ChatTestProtocol.WriteFrame(stream, ChatTestProtocol.BuildServerManagerHandshake(serverManagerID, cookie));

            ushort reply;

            using (CancellationTokenSource timeout = new (FrameTimeout))
                reply = await ChatTestProtocol.ReadCommand(stream, timeout.Token);

            // The Match Server Manager Sends Its Status On Every Accepted Connection, So One Which Reconnects During A Drain Reports The Drain, Through Which It Keeps Running
            await ChatTestProtocol.WriteFrame(stream, ChatTestProtocol.BuildServerManagerStatus(serverManagerID, drainingMatchServers: true));

            // The Chat Server Handles The Frames Of A Connection In Order, So The Answer To This Ping Arrives Only Once The Status Has Been Handled
            await ChatTestProtocol.WriteFrame(stream, ChatTestProtocol.BuildPing());

            ChatBuffer? pong = await ChatTestProtocol.ReadUntilCommand(stream, ChatProtocol.Bidirectional.NET_CHAT_PONG, FrameTimeout);

            MatchServerManager? registration = await distributedCache.GetMatchServerManagerByID(serverManagerID);

            using (Assert.Multiple())
            {
                await Assert.That(reply).IsEqualTo((ushort) ChatProtocol.ChatServerToServerManager.NET_CHAT_SM_ACCEPT);
                await Assert.That(pong).IsNotNull();
                await Assert.That(registration?.Cookie).IsEqualTo(cookie);
                await Assert.That(Context.MatchServerManagerChatSessions.ContainsKey(serverManagerID)).IsTrue();
            }
        }

        finally
        {
            if (await distributedCache.GetMatchServerManagerByID(serverManagerID) is MatchServerManager cachedMatchServerManager)
                await distributedCache.RemoveMatchServerManagerRegistration(cachedMatchServerManager);
        }
    }
}
