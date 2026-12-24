namespace MERRICK.DatabaseContext.Extensions;

/// <summary>
///     Extension methods for holding accounts while they are changed.
/// </summary>
internal static class AccountExtensions
{
    /// <summary>
    ///     Holds the accounts until the context's open transaction ends, after any other transaction which holds one of them has ended.
    /// </summary>
    public static async Task LockAccounts(this MerrickContext context, IEnumerable<int> accountIDs, CancellationToken cancellationToken = default)
    {
        // Always Locking Accounts In The Same Order Keeps Two Changes Which Share Some Of Them From Waiting On Each Other
        foreach (int accountID in accountIDs.Distinct().Order())
            await context.Database.SqlQuery<int>($"SELECT [ID] AS [Value] FROM [core].[Accounts] WITH (UPDLOCK) WHERE [ID] = {accountID}").ToListAsync(cancellationToken);
    }
}
