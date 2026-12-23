namespace MERRICK.DatabaseContext.Interceptors;

/// <summary>
///     Refuses to save a change which would leave a <see cref="Clan"/> without a leader, which includes a clan without members, because a clan which loses its last member must be deleted.
///     The database itself refuses a second leader.
/// </summary>
public sealed class ClanLeadershipInterceptor : SaveChangesInterceptor
{
    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        if (eventData.Context is MerrickContext context)
            foreach (ClanWithoutKnownLeader clan in FindClansWithoutKnownLeader(context))
                if (clan.IsNew || FindSavedLeader(context, clan).Any() is false)
                    throw CreateException(clan);

        return base.SavingChanges(eventData, result);
    }

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        if (eventData.Context is MerrickContext context)
            foreach (ClanWithoutKnownLeader clan in FindClansWithoutKnownLeader(context))
                if (clan.IsNew || await FindSavedLeader(context, clan).AnyAsync(cancellationToken) is false)
                    throw CreateException(clan);

        return await base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    /// <summary>
    ///     A clan whose members the save changes, and which has no leader among the accounts which the save changes.
    /// </summary>
    private sealed record ClanWithoutKnownLeader(int ID, bool IsNew, List<int> ChangedAccountIDs);

    private static List<ClanWithoutKnownLeader> FindClansWithoutKnownLeader(MerrickContext context)
    {
        List<EntityEntry<Clan>> clans = [.. context.ChangeTracker.Entries<Clan>()];

        HashSet<int> newClanIDs = [.. clans.Where(entry => entry.State is EntityState.Added).Select(entry => entry.Property(clan => clan.ID).CurrentValue)];
        HashSet<int> deletedClanIDs = [.. clans.Where(entry => entry.State is EntityState.Deleted).Select(entry => entry.Property(clan => clan.ID).CurrentValue)];

        List<EntityEntry<Account>> changedAccounts = [.. context.ChangeTracker.Entries<Account>()
            .Where(entry => entry.State is EntityState.Added or EntityState.Deleted
                || (entry.State is EntityState.Modified && (entry.Property(account => account.ClanTier).IsModified || GetClanID(entry).IsModified)))];

        HashSet<int> changedClanIDs = [.. newClanIDs];

        foreach (EntityEntry<Account> entry in changedAccounts)
        {
            if (entry.State is not EntityState.Deleted && GetClanID(entry).CurrentValue is int currentClanID)
                changedClanIDs.Add(currentClanID);

            if (entry.State is not EntityState.Added && GetClanID(entry).OriginalValue is int originalClanID)
                changedClanIDs.Add(originalClanID);
        }

        changedClanIDs.ExceptWith(deletedClanIDs);

        changedClanIDs.ExceptWith(changedAccounts
            .Where(entry => entry.State is not EntityState.Deleted && entry.Entity.ClanTier is ClanTier.Leader)
            .Select(entry => GetClanID(entry).CurrentValue).OfType<int>());

        List<int> changedAccountIDs = [.. changedAccounts.Where(entry => entry.State is not EntityState.Added).Select(entry => entry.Entity.ID)];

        return [.. changedClanIDs.Select(clanID => new ClanWithoutKnownLeader(clanID, newClanIDs.Contains(clanID), changedAccountIDs))];
    }

    private static IQueryable<Account> FindSavedLeader(MerrickContext context, ClanWithoutKnownLeader clan)
        => context.Accounts.Where(account => EF.Property<int?>(account, MerrickContext.AccountClanForeignKey) == clan.ID && account.ClanTier == ClanTier.Leader && clan.ChangedAccountIDs.Contains(account.ID) == false);

    private static PropertyEntry<Account, int?> GetClanID(EntityEntry<Account> entry)
        => entry.Property<int?>(MerrickContext.AccountClanForeignKey);

    private static InvalidOperationException CreateException(ClanWithoutKnownLeader clan)
        => new (clan.IsNew ? "A New Clan Cannot Be Saved Without A Leader" : $"Clan ID {clan.ID} Cannot Be Saved Without A Leader");
}
