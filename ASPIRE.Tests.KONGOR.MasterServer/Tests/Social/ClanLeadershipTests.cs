namespace ASPIRE.Tests.KONGOR.MasterServer.Tests.Social;

/// <summary>
///     Tests for the rules which the database context and the database itself hold every clan to, whichever code saves it: a clan always has exactly one leader, and its name and its tag are its own.
/// </summary>
public sealed class ClanLeadershipTests(KONGORIntegrationWebApplicationFactory webApplicationFactory)
{
    [Before(HookType.Test)]
    public Task Before_Each_Test()
        => webApplicationFactory.WithSQLServerContainer().WithDistributedCacheContainer().InitialiseAsync();

    [Test]
    public async Task A_Clan_Without_Members_Cannot_Be_Saved()
    {
        await using AsyncServiceScope scope = webApplicationFactory.Services.CreateAsyncScope();

        MerrickContext databaseContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

        await databaseContext.Clans.AddAsync(new Clan { Name = "Empty Clan", Tag = "EMTY" });

        await Assert.That(() => databaseContext.SaveChangesAsync()).Throws<InvalidOperationException>();
    }

    [Test]
    public async Task A_New_Clan_Without_A_Leader_Cannot_Be_Saved()
    {
        await using AsyncServiceScope scope = webApplicationFactory.Services.CreateAsyncScope();

        MerrickContext databaseContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

        Account account = await SeedAccount(databaseContext, "NoLeader");

        account.Clan = new Clan { Name = "Leaderless Clan", Tag = "LESS" };
        account.ClanTier = ClanTier.Officer;

        await Assert.That(() => databaseContext.SaveChangesAsync()).Throws<InvalidOperationException>();
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task The_Only_Leader_Of_A_Clan_Cannot_Be_Saved_Without_The_Rank(bool leavesClan)
    {
        await using AsyncServiceScope scope = webApplicationFactory.Services.CreateAsyncScope();

        MerrickContext databaseContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

        Account leader = await SeedAccount(databaseContext, "OnlyLeader");
        Account officer = await SeedAccount(databaseContext, "OnlyOfficer");

        Clan clan = new () { Name = "Only Clan", Tag = "ONLY" };

        (leader.Clan, leader.ClanTier) = (clan, ClanTier.Leader);
        (officer.Clan, officer.ClanTier) = (clan, ClanTier.Officer);

        await databaseContext.SaveChangesAsync();

        (leader.Clan, leader.ClanTier) = leavesClan ? (null, ClanTier.None) : (clan, ClanTier.Officer);

        await Assert.That(() => databaseContext.SaveChangesAsync()).Throws<InvalidOperationException>();
    }

    [Test]
    public async Task A_Clan_Whose_Leader_Is_Not_Loaded_Can_Gain_And_Lose_Members()
    {
        await using AsyncServiceScope scope = webApplicationFactory.Services.CreateAsyncScope();

        MerrickContext databaseContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

        Account leader = await SeedAccount(databaseContext, "AwayLeader");
        Account member = await SeedAccount(databaseContext, "AwayMember");

        (leader.Clan, leader.ClanTier) = (new Clan { Name = "Away Clan", Tag = "AWAY" }, ClanTier.Leader);

        await databaseContext.SaveChangesAsync();

        databaseContext.ChangeTracker.Clear();

        Account loadedMember = await databaseContext.Accounts.SingleAsync(account => account.ID == member.ID);

        (loadedMember.Clan, loadedMember.ClanTier) = (await databaseContext.Clans.SingleAsync(), ClanTier.Member);

        await Assert.That(() => databaseContext.SaveChangesAsync()).ThrowsNothing();

        (loadedMember.Clan, loadedMember.ClanTier) = (null, ClanTier.None);

        await Assert.That(() => databaseContext.SaveChangesAsync()).ThrowsNothing();
    }

    [Test]
    public async Task A_Clan_With_Two_Leaders_Cannot_Be_Saved()
    {
        await using AsyncServiceScope scope = webApplicationFactory.Services.CreateAsyncScope();

        MerrickContext databaseContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

        Account first = await SeedAccount(databaseContext, "FirstLeader");
        Account second = await SeedAccount(databaseContext, "SecondLeader");

        Clan clan = new () { Name = "Two Leaders Clan", Tag = "TWO" };

        (first.Clan, first.ClanTier) = (clan, ClanTier.Leader);
        (second.Clan, second.ClanTier) = (clan, ClanTier.Leader);

        await Assert.That(() => databaseContext.SaveChangesAsync()).Throws<DbUpdateException>();
    }

    [Test]
    [Arguments("Unique Clan", "SAME", "Other Clan",  "SAME")]
    [Arguments("Same Clan",   "UNIQ", "Same Clan",   "OTHR")]
    public async Task Two_Clans_Cannot_Share_A_Name_Or_A_Tag(string firstName, string firstTag, string secondName, string secondTag)
    {
        await using AsyncServiceScope scope = webApplicationFactory.Services.CreateAsyncScope();

        MerrickContext databaseContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

        Account first = await SeedAccount(databaseContext, "FirstFounder");
        Account second = await SeedAccount(databaseContext, "SecondFounder");

        (first.Clan, first.ClanTier) = (new Clan { Name = firstName, Tag = firstTag }, ClanTier.Leader);
        (second.Clan, second.ClanTier) = (new Clan { Name = secondName, Tag = secondTag }, ClanTier.Leader);

        await Assert.That(() => databaseContext.SaveChangesAsync()).Throws<DbUpdateException>();
    }

    [Test]
    public async Task Every_Seeded_Clan_Has_A_Leader()
    {
        await using AsyncServiceScope scope = webApplicationFactory.Services.CreateAsyncScope();

        MerrickContext databaseContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

        await SeedDataHandlers.SeedUsers(databaseContext, CancellationToken.None, NullLogger.Instance);
        await SeedDataHandlers.SeedAccountsAndClans(databaseContext, CancellationToken.None, NullLogger.Instance);

        List<Clan> clans = await databaseContext.Clans.AsNoTracking().Include(clan => clan.Members).ToListAsync();

        using (Assert.Multiple())
        {
            await Assert.That(clans).IsNotEmpty();
            await Assert.That(clans.Where(clan => clan.Members.Count(member => member.ClanTier is ClanTier.Leader) is not 1).Select(clan => clan.Name)).IsEmpty();
        }
    }

    private static async Task<Account> SeedAccount(MerrickContext databaseContext, string accountName)
    {
        User user = new ()
        {
            EmailAddress = $"{accountName}@kongor.com",
            Role = await databaseContext.Roles.SingleAsync(role => role.Name.Equals(UserRoles.User)),
            SRPPasswordSalt = "salt",
            SRPPasswordHash = "hash",
            PBKDF2PasswordHash = "hash"
        };

        Account account = new () { Name = accountName, User = user, IsMain = true };

        await databaseContext.Accounts.AddAsync(account);
        await databaseContext.SaveChangesAsync();

        return account;
    }
}
