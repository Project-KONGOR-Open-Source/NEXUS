namespace MERRICK.DatabaseContext.Extensions;

/// <summary>
///     Extension methods for beginning and ending friendships, each of which has two sides, because either account has the other in its list of friends.
/// </summary>
public static class FriendExtensions
{
    /// <summary>
    ///     Saves the friendship of the two accounts, on every side which does not have it yet.
    /// </summary>
    public static async Task SaveFriendship(this MerrickContext context, int firstAccountID, int secondAccountID)
        => await context.ChangeFriends(firstAccountID, secondAccountID, (account, friendID, accounts) =>
        {
            if (account.FriendedPeers.Any(peer => peer.ID == friendID) || accounts.SingleOrDefault(candidate => candidate.ID == friendID) is not { } friend)
                return false;

            account.FriendedPeers.Add(new FriendedPeer { ID = friend.ID, Name = friend.Name, ClanTag = friend.Clan?.Tag, FriendGroup = "DEFAULT" });

            return true;
        });

    /// <summary>
    ///     Removes the friendship of the two accounts from every side which has it, and returns how many sides had it.
    /// </summary>
    public static async Task<int> RemoveFriendship(this MerrickContext context, int firstAccountID, int secondAccountID)
        => await context.ChangeFriends(firstAccountID, secondAccountID, (account, friendID, _) => account.FriendedPeers.RemoveAll(peer => peer.ID == friendID) > 0);

    /// <summary>
    ///     Changes the friends of the two accounts, and saves them, in a transaction which holds both accounts, and returns how many of the two were changed.
    ///     An account's friends are saved as a whole, so two changes to them have to run one after another, whichever services make them, because the later one would undo the earlier one otherwise.
    /// </summary>
    /// <remarks>
    ///     The entities which the context tracked before are cleared, because only a query made after the locks are taken is certain to see the changes of the transaction which held them before.
    ///     The change can run more than once, because the transaction is repeated after a transient failure.
    /// </remarks>
    private static async Task<int> ChangeFriends(this MerrickContext context, int firstAccountID, int secondAccountID, Func<Account, int, List<Account>, bool> change)
    {
        return await context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            context.ChangeTracker.Clear();

            await using IDbContextTransaction transaction = await context.Database.BeginTransactionAsync();

            await context.LockAccounts([firstAccountID, secondAccountID]);

            List<Account> accounts = await context.Accounts
                .Include(account => account.Clan)
                .Where(account => account.ID == firstAccountID || account.ID == secondAccountID)
                .ToListAsync();

            int changedAccounts = accounts.Count(account => change(account, account.ID == firstAccountID ? secondAccountID : firstAccountID, accounts));

            await context.SaveChangesAsync();
            await transaction.CommitAsync();

            return changedAccounts;
        });
    }
}
