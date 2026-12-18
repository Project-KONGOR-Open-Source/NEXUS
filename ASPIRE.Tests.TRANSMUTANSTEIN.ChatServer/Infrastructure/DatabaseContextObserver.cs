namespace ASPIRE.Tests.TRANSMUTANSTEIN.ChatServer.Infrastructure;

/// <summary>
///     Follows the database contexts of one database, from the diagnostic events which Entity Framework Core raises when a database context is initialised and when it is disposed, so that a test can tell whether every database context which has been used has also been released.
/// </summary>
internal sealed class DatabaseContextObserver : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
{
    private string DatabaseName { get; }

    private ConcurrentDictionary<DbContext, byte> LiveContexts { get; } = new (ReferenceEqualityComparer.Instance);

    private ConcurrentQueue<IDisposable> Subscriptions { get; } = [];

    private int InitialisedContexts;

    /// <summary>
    ///     How many database contexts of the database have been initialised since the observer was created.
    /// </summary>
    public int InitialisedContextsCount => Volatile.Read(ref InitialisedContexts);

    /// <summary>
    ///     How many database contexts of the database have been initialised since the observer was created and have not been disposed.
    /// </summary>
    public int LiveContextsCount => LiveContexts.Count;

    public DatabaseContextObserver(string databaseConnectionString)
    {
        DatabaseName = new SqlConnectionStringBuilder(databaseConnectionString).InitialCatalog;

        Subscriptions.Enqueue(DiagnosticListener.AllListeners.Subscribe(this));
    }

    public void OnNext(DiagnosticListener listener)
    {
        if (listener.Name == DbLoggerCategory.Name)
            Subscriptions.Enqueue(listener.Subscribe(this, eventName => eventName == CoreEventId.ContextInitialized.Name || eventName == CoreEventId.ContextDisposed.Name));
    }

    public void OnNext(KeyValuePair<string, object?> diagnosticEvent)
    {
        switch (diagnosticEvent.Value)
        {
            case ContextInitializedEventData { Context: { } initialisedContext } when initialisedContext.Database.GetDbConnection().Database == DatabaseName:
                LiveContexts.TryAdd(initialisedContext, 0);
                Interlocked.Increment(ref InitialisedContexts);
                break;

            case DbContextEventData { Context: { } disposedContext } when diagnosticEvent.Key == CoreEventId.ContextDisposed.Name:
                LiveContexts.TryRemove(disposedContext, out _);
                break;
        }
    }

    public void OnCompleted() { }

    public void OnError(Exception error) { }

    public void Dispose()
    {
        while (Subscriptions.TryDequeue(out IDisposable? subscription))
            subscription.Dispose();
    }
}
