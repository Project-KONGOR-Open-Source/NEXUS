namespace ASPIRE.Tests.TRANSMUTANSTEIN.ChatServer.Infrastructure;

/// <summary>
///     Runs the next of the queued actions each time a database context is about to save new statistics of a match, after they have been staged and before they are saved, so that a test can store rows in the meantime.
/// </summary>
internal sealed class StatisticsSaveInterceptor : SaveChangesInterceptor
{
    /// <summary>
    ///     The actions to run, in order, one before each save of new statistics of a match.
    /// </summary>
    public ConcurrentQueue<Func<Task>> BeforeSaves { get; } = new ();

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        bool savesMatchStatistics = eventData.Context?.ChangeTracker.Entries<MatchStatistics>().Any(entry => entry.State is EntityState.Added) is true;

        if (savesMatchStatistics && BeforeSaves.TryDequeue(out Func<Task>? beforeSave))
            await beforeSave();

        return result;
    }
}
