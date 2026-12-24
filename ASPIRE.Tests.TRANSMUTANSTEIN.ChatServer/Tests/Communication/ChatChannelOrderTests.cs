namespace ASPIRE.Tests.TRANSMUTANSTEIN.ChatServer.Tests.Communication;

/// <summary>
///     Tests for the order in which a player is told of a channel's members while they join it, because the game client starts from the list which it is sent and applies every later change to it.
///     The tests hold a join up through the chat server's static logger, which the whole process shares, so they run in isolation from every other test.
/// </summary>
[NotInParallel]
public sealed class ChatChannelOrderTests
{
    private static readonly TimeSpan ThreadTimeout = TimeSpan.FromSeconds(10);

    [After(HookType.Test)]
    public void After_Each_Test()
        => Log.Initialise(new Serilog.LoggerConfiguration().CreateLogger());

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task A_Player_Who_Joins_Knows_The_Members_Of_The_Channel_If_Another_Player_Comes_Or_Goes_Meanwhile(bool otherPlayerComes)
    {
        await using RunningClientSession client = RunningClientSession.Start(CreateAccount("FirstJoiner"));
        await using RunningClientSession otherClient = RunningClientSession.Start(CreateAccount("OtherMember"));

        ChatChannel channel = ChatChannel.GetOrCreate(client.Session, $"Order {Guid.CreateVersion7()}");

        if (otherPlayerComes is false)
            channel.Join(otherClient.Session);

        Thread join = new (() => channel.Join(client.Session));

        Thread change = new (() =>
        {
            if (otherPlayerComes)
                channel.Join(otherClient.Session);

            else channel.Leave(otherClient.Session);
        });

        using HoldingLogSink log = new (join);

        Log.Initialise(new Serilog.LoggerConfiguration().MinimumLevel.Debug().WriteTo.Sink(log).CreateLogger());

        join.Start();

        // The List Of The Members Has Been Read By Then, But Not Been Sent
        await Assert.That(log.IsHolding.Wait(ThreadTimeout)).IsTrue();

        change.Start();

        // The Other Player Is Either Through, Or Waits For The First One
        await Assert.That(SpinWait.SpinUntil(() => change.IsAlive is false || change.ThreadState.HasFlag(System.Threading.ThreadState.WaitSleepJoin), ThreadTimeout)).IsTrue();

        log.Release.Set();

        await Assert.That(join.Join(ThreadTimeout) && change.Join(ThreadTimeout)).IsTrue();

        client.Session.SendNotice("Test", "End");

        List<int> knownPlayers = [];

        foreach ((ushort command, ChatBuffer frame) in await client.ReadCommandsUntil(ChatProtocol.Command.CHAT_CMD_MESSAGE_ALL))
        {
            if (command is ChatProtocol.Command.CHAT_CMD_CHANGED_CHANNEL)
                knownPlayers = ChatTestProtocol.ParseChannelStateMembers(frame);

            if (command is ChatProtocol.Command.CHAT_CMD_JOINED_CHANNEL)
            {
                frame.ReadInt32();  // Channel ID
                frame.ReadString(); // Member Account Name

                knownPlayers.Add(frame.ReadInt32());
            }

            if (command is ChatProtocol.Command.CHAT_CMD_LEFT_CHANNEL)
                knownPlayers.Remove(frame.ReadInt32());
        }

        List<int> expectedPlayers = otherPlayerComes ? [client.Session.Account.ID, otherClient.Session.Account.ID] : [client.Session.Account.ID];

        await Assert.That(knownPlayers).IsEquivalentTo(expectedPlayers);
    }

    private static Account CreateAccount(string accountName) => new ()
    {
        ID     = Math.Abs(Guid.NewGuid().GetHashCode()),
        Name   = accountName,
        IsMain = true,
        User   = new User
        {
            EmailAddress    = $"{accountName}@test.local",
            Role            = new Role { Name = "Player" },
            SRPPasswordSalt = string.Empty,
            SRPPasswordHash = string.Empty
        }
    };

    /// <summary>
    ///     Holds a thread at the first entry which it logs, until it is released.
    /// </summary>
    private sealed class HoldingLogSink(Thread heldThread) : ILogEventSink, IDisposable
    {
        public ManualResetEventSlim IsHolding { get; } = new ();

        public ManualResetEventSlim Release { get; } = new ();

        public void Emit(LogEvent logEvent)
        {
            if (Thread.CurrentThread != heldThread)
                return;

            IsHolding.Set();
            Release.Wait(ThreadTimeout);
        }

        public void Dispose()
        {
            IsHolding.Dispose();
            Release.Dispose();
        }
    }
}
