namespace ASPIRE.Tests.Utilities.Concurrency;

/// <summary>
///     Lets a test end a transaction at the moment at which other requests wait for it, which is how requests meet in the database.
/// </summary>
public static class DatabaseLocks
{
    /// <summary>
    ///     Waits until the given number of requests is held back by the transaction which is open on the context, either directly or because they wait for a request which is.
    ///     Returns <see langword="false"/> if they are not within the timeout.
    /// </summary>
    public static async Task<bool> WaitUntilBlocking(this MerrickContext databaseContext, TimeSpan timeout, int requestCount = 1)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();

        while (stopwatch.Elapsed < timeout)
        {
            List<int> blockedRequestCounts = await databaseContext.Database.SqlQuery<int>
            ($"""
                SELECT COUNT(*) AS [Value]
                FROM sys.dm_exec_requests AS [Blocked]
                LEFT JOIN sys.dm_exec_requests AS [Holder] ON [Holder].session_id = [Blocked].blocking_session_id
                WHERE [Blocked].blocking_session_id = @@SPID OR [Holder].blocking_session_id = @@SPID
            """).ToListAsync();

            if (blockedRequestCounts.Single() >= requestCount)
                return true;

            await Task.Delay(TimeSpan.FromMilliseconds(50));
        }

        return false;
    }
}
