namespace MERRICK.DatabaseContext.Extensions;

/// <summary>
///     Extension methods for changing which accounts are in a clan, and which of them leads it.
/// </summary>
public static class ClanExtensions
{
    /// <summary>
    ///     Makes a change to the members of a clan, and saves it, in a transaction which holds the clan and the accounts which are joining one.
    ///     Changes to the same clan or to the same joining account therefore run one after another, whichever services make them, so none of them can act on members or ranks which another is changing.
    /// </summary>
    /// <remarks>
    ///     The change must load every entity which it uses, because the entities which the context tracked before are cleared, and because only a query made after the locks are taken is certain to see the changes of the transaction which held them before.
    ///     The change can run more than once, because the transaction is repeated after a transient failure, so it must have no effect other than on the database context.
    /// </remarks>
    /// <param name="clanID">
    ///     The clan whose members change, or <see langword="null"/> if the change creates a clan.
    /// </param>
    /// <param name="joiningAccountIDs">
    ///     The accounts which the change adds to a clan.
    /// </param>
    public static async Task<TResult> ChangeClanMembersAsync<TResult>(this MerrickContext context, int? clanID, IEnumerable<int> joiningAccountIDs, Func<Task<TResult>> change, CancellationToken cancellationToken = default)
    {
        // Always Locking Accounts In The Same Order Keeps Two Changes Which Share Some Of Them From Waiting On Each Other
        int[] orderedAccountIDs = [.. joiningAccountIDs.Distinct().Order()];

        return await context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            context.ChangeTracker.Clear();

            await using IDbContextTransaction transaction = await context.Database.BeginTransactionAsync(cancellationToken);

            if (clanID is not null)
                await context.Database.SqlQuery<int>($"SELECT [ID] AS [Value] FROM [core].[Clans] WITH (UPDLOCK) WHERE [ID] = {clanID}").ToListAsync(cancellationToken);

            foreach (int accountID in orderedAccountIDs)
                await context.Database.SqlQuery<int>($"SELECT [ID] AS [Value] FROM [core].[Accounts] WITH (UPDLOCK) WHERE [ID] = {accountID}").ToListAsync(cancellationToken);

            TResult result = await change();

            await context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return result;
        });
    }
}
