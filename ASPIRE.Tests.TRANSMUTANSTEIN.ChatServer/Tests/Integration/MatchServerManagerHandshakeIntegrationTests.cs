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
            await distributedCache.RemoveMatchServerManagerByID(serverManagerID);
        }
    }
}
