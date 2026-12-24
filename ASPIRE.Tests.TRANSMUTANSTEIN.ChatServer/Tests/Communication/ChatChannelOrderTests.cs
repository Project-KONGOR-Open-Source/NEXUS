namespace ASPIRE.Tests.TRANSMUTANSTEIN.ChatServer.Tests.Communication;

/// <summary>
///     Tests for the order in which a player is told of a channel's members and topic while they join it, because the game client starts from the state which it is sent and applies every later change to it.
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

        List<(ushort Command, ChatBuffer Frame)> frames = await JoinDuringChange(channel, client, () =>
        {
            if (otherPlayerComes)
                channel.Join(otherClient.Session);

            else channel.Leave(otherClient.Session);
        });

        List<int> knownPlayers = [];

        foreach ((ushort command, ChatBuffer frame) in frames)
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

    [Test]
    public async Task A_Player_Who_Joins_Knows_The_Topic_Of_The_Channel_If_It_Is_Changed_Meanwhile()
    {
        await using RunningClientSession client = RunningClientSession.Start(CreateAccount("TopicReader"));
        await using RunningClientSession moderator = RunningClientSession.Start(CreateAccount("TopicWriter", AccountType.Staff));

        ChatChannel channel = ChatChannel.GetOrCreate(client.Session, $"Topic {Guid.CreateVersion7()}");

        channel.Join(moderator.Session);

        List<(ushort Command, ChatBuffer Frame)> frames = await JoinDuringChange(channel, client, () => channel.SetTopic(moderator.Session, "The New Topic"));

        string? knownTopic = null;

        foreach ((ushort command, ChatBuffer frame) in frames)
        {
            if (command is ChatProtocol.Command.CHAT_CMD_CHANGED_CHANNEL)
            {
                frame.ReadString(); // Channel Name
                frame.ReadInt32();  // Channel ID
                frame.ReadInt8();   // Channel Flags

                knownTopic = frame.ReadString();
            }

            if (command is ChatProtocol.Command.CHAT_CMD_CHANNEL_TOPIC)
            {
                frame.ReadInt32();  // Channel ID

                knownTopic = frame.ReadString();
            }
        }

        await Assert.That(knownTopic).IsEqualTo("The New Topic");
    }

    /// <summary>
    ///     Joins the channel, makes the change after the state of the channel has been read but before it is sent, and returns everything which the client who joins is sent.
    /// </summary>
    private static async Task<List<(ushort Command, ChatBuffer Frame)>> JoinDuringChange(ChatChannel channel, RunningClientSession client, Action makeChange)
    {
        Thread join = new (() => channel.Join(client.Session));
        Thread change = new (() => makeChange());

        using HoldingLogSink log = new (join);

        Log.Initialise(new Serilog.LoggerConfiguration().MinimumLevel.Debug().WriteTo.Sink(log).CreateLogger());

        join.Start();

        await Assert.That(log.IsHolding.Wait(ThreadTimeout)).IsTrue();

        change.Start();

        // The Change Is Either Through, Or Waits For The Join
        await Assert.That(SpinWait.SpinUntil(() => change.IsAlive is false || change.ThreadState.HasFlag(System.Threading.ThreadState.WaitSleepJoin), ThreadTimeout)).IsTrue();

        log.Release.Set();

        await Assert.That(join.Join(ThreadTimeout) && change.Join(ThreadTimeout)).IsTrue();

        client.Session.SendNotice("Test", "End");

        return await client.ReadCommandsUntil(ChatProtocol.Command.CHAT_CMD_MESSAGE_ALL);
    }

    private static Account CreateAccount(string accountName, AccountType accountType = AccountType.Normal) => new ()
    {
        ID     = Math.Abs(Guid.NewGuid().GetHashCode()),
        Name   = accountName,
        Type   = accountType,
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
