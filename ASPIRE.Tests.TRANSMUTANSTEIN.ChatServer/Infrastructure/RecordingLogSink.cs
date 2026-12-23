namespace ASPIRE.Tests.TRANSMUTANSTEIN.ChatServer.Infrastructure;

/// <summary>
///     Records the level and rendered message of every entry which is logged through the chat server's static <see cref="Log"/>, so that a test can assert on what a command processor logs.
///     The whole process shares that logger, so a test which records it must run in isolation from every other test.
/// </summary>
internal sealed class RecordingLogSink : ILogEventSink
{
    public ConcurrentQueue<(LogEventLevel Level, string Message)> Entries { get; } = new ();

    /// <summary>
    ///     Replaces the chat server's logger with one which records its entries, and returns the record.
    /// </summary>
    public static RecordingLogSink Start()
    {
        RecordingLogSink sink = new ();

        Log.Initialise(new Serilog.LoggerConfiguration().WriteTo.Sink(sink).CreateLogger());

        return sink;
    }

    public void Emit(LogEvent logEvent)
        => Entries.Enqueue((logEvent.Level, logEvent.RenderMessage()));
}
