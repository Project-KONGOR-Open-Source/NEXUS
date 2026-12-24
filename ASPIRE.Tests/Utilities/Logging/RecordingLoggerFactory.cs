namespace ASPIRE.Tests.Utilities.Logging;

/// <summary>
///     Records the message of every entry which a host logs, whichever class logs it, so that a test can assert on what never reaches the log.
///     It takes the place of the host's own logger factory, because that one writes to a logger which all hosts of the process share, so the entries of one test's host can end up in the log of another test's.
/// </summary>
public sealed class RecordingLoggerFactory : ILoggerFactory
{
    private RecordingLogger<RecordingLoggerFactory> Logger { get; } = new ();

    public IEnumerable<string> Messages => Logger.Entries.Select(entry => entry.Message);

    public ILogger CreateLogger(string categoryName) => Logger;

    public void AddProvider(ILoggerProvider provider) { }

    public void Dispose() { }
}
