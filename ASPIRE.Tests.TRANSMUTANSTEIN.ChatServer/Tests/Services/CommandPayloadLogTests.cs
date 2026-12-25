namespace ASPIRE.Tests.TRANSMUTANSTEIN.ChatServer.Tests.Services;

/// <summary>
///     Tests for what the log keeps of a command whose processing throws, which is its payload, unless the payload holds a secret.
///     The tests record the chat server's static logger, which the whole process shares, so they run in isolation from every other test.
/// </summary>
[NotInParallel]
public sealed class CommandPayloadLogTests(ServiceContainerContext containerContext)
{
    private const string FailureMessage = "[BUG] Unhandled Exception Processing Command";

    private static readonly TimeSpan LogTimeout = TimeSpan.FromSeconds(20);

    private string Secret { get; } = Guid.CreateVersion7().ToString();

    [After(HookType.Test)]
    public void After_Each_Test()
        => Log.Initialise(new Serilog.LoggerConfiguration().CreateLogger());

    [Test]
    [Arguments(typeof(ClientHandshake))]
    [Arguments(typeof(ServerHandshake))]
    [Arguments(typeof(ServerManagerHandshake))]
    [Arguments(typeof(JoinPasswordProtectedChannel))]
    [Arguments(typeof(SetChannelPassword))]
    public async Task A_Command_Which_Carries_A_Secret_Leaves_It_Out_Of_The_Log_When_It_Throws(Type commandType)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        ChatBuffer command = commandType.Name switch
        {
            nameof(ClientHandshake)              => ChatTestProtocol.BuildClientHandshake(1, Secret, "127.0.0.1", Secret),
            nameof(ServerHandshake)              => ChatTestProtocol.BuildServerHandshake(1, Secret),
            nameof(ServerManagerHandshake)       => ChatTestProtocol.BuildServerManagerHandshake(1, Secret),
            nameof(JoinPasswordProtectedChannel) => ChatTestProtocol.BuildJoinChannelWithPassword("Channel", Secret),
            nameof(SetChannelPassword)           => ChatTestProtocol.BuildSetChannelPassword(1, Secret),
            _                                    => throw new ArgumentOutOfRangeException(nameof(commandType), commandType, null)
        };

        using TcpClient client = commandType.Name switch
        {
            nameof(ServerHandshake)        => await host.ConnectMatchServerAsync(),
            nameof(ServerManagerHandshake) => await host.ConnectMatchServerManagerAsync(),
            _                              => await host.ConnectClientAsync()
        };

        RecordingLogSink log = await SendIncompleteCommand(client, command);

        await AssertSecretIsNotLogged(log);
    }

    [Test]
    [Arguments(typeof(ClientHandshake))]
    [Arguments(typeof(ServerHandshake))]
    [Arguments(typeof(ServerManagerHandshake))]
    public async Task A_Log_In_Whose_Session_Cookie_Is_Refused_Leaves_It_Out_Of_The_Log(Type commandType)
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using TcpClient client = commandType.Name switch
        {
            nameof(ServerHandshake)        => await host.ConnectMatchServerAsync(),
            nameof(ServerManagerHandshake) => await host.ConnectMatchServerManagerAsync(),
            _                              => await host.ConnectClientAsync()
        };

        RecordingLogSink log = RecordingLogSink.Start();

        await ChatTestProtocol.WriteFrame(client.GetStream(), commandType.Name switch
        {
            nameof(ServerHandshake)        => ChatTestProtocol.BuildServerHandshake(1, Secret),
            nameof(ServerManagerHandshake) => ChatTestProtocol.BuildServerManagerHandshake(1, Secret),
            _                              => ChatTestProtocol.BuildClientHandshake(1, Secret, "127.0.0.1", Secret)
        });

        await Assert.That(await ChatTestProtocol.WaitUntil(() => log.Entries.Any(entry => entry.Level is LogEventLevel.Warning), LogTimeout)).IsTrue();

        await AssertSecretIsNotLogged(log);
    }

    /// <summary>
    ///     The session cookie is a part of the key under which the distributed cache keeps the log-in, and the exceptions of the cache's client name the key of the command which failed, unless they are told not to.
    /// </summary>
    [Test]
    public async Task A_Log_In_Which_Fails_In_The_Distributed_Cache_Leaves_The_Session_Cookie_Out_Of_The_Log()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);
        await using ConnectionMultiplexer administrator = await ConnectionMultiplexer.ConnectAsync($"{host.DistributedCacheConnectionString},allowAdmin=true");

        using TcpClient client = await host.ConnectClientAsync();

        RecordingLogSink log = RecordingLogSink.Start();

        // Longer Than The Host Waits For An Answer Of The Distributed Cache
        await administrator.GetDatabase().ExecuteAsync("CLIENT", "PAUSE", "8000", "ALL");

        await ChatTestProtocol.WriteFrame(client.GetStream(), ChatTestProtocol.BuildClientHandshake(1, Secret, "127.0.0.1", Secret));

        await Assert.That(await ChatTestProtocol.WaitUntil(() => log.Entries.Any(entry => entry.Message.StartsWith(FailureMessage)), LogTimeout)).IsTrue();

        await AssertSecretIsNotLogged(log);

        // The Other Tests Share The Distributed Cache
        await Assert.That(await ChatTestProtocol.WaitUntil(async () =>
        {
            try { return await administrator.GetDatabase().PingAsync() >= TimeSpan.Zero; }

            catch (RedisTimeoutException) { return false; }
        }, LogTimeout)).IsTrue();
    }

    [Test]
    public async Task A_Command_Without_A_Secret_Keeps_Its_Payload_In_The_Log_When_It_Throws()
    {
        const string channelName = "Channel Without A Password";

        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        using TcpClient client = await host.ConnectClientAsync();

        RecordingLogSink log = await SendIncompleteCommand(client, ChatTestProtocol.BuildJoinChannel(channelName));

        await Assert.That(string.Join(Environment.NewLine, log.Texts)).Contains(Encoding.UTF8.GetBytes(channelName).ToHexString());
    }

    /// <summary>
    ///     Sends everything but the last byte of the command, which makes its processing throw, and returns what was logged from then on.
    /// </summary>
    private static async Task<RecordingLogSink> SendIncompleteCommand(TcpClient client, ChatBuffer command)
    {
        RecordingLogSink log = RecordingLogSink.Start();

        await ChatTestProtocol.WriteFrame(client.GetStream(), new ChatBuffer(command.Data[..(int) (command.Size - 1)]));

        await Assert.That(await ChatTestProtocol.WaitUntil(() => log.Entries.Any(entry => entry.Message.StartsWith(FailureMessage)), LogTimeout)).IsTrue();

        return log;
    }

    private async Task AssertSecretIsNotLogged(RecordingLogSink log)
    {
        string text = string.Join(Environment.NewLine, log.Texts);

        using (Assert.Multiple())
        {
            await Assert.That(text.Contains(Secret, StringComparison.OrdinalIgnoreCase)).IsFalse();
            await Assert.That(text.Replace(" ", string.Empty).Contains(Convert.ToHexString(Encoding.UTF8.GetBytes(Secret)), StringComparison.OrdinalIgnoreCase)).IsFalse();
        }
    }
}
