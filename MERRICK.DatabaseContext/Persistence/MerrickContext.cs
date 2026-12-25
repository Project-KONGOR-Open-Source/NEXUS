namespace MERRICK.DatabaseContext.Persistence;

public sealed class MerrickContext : DbContext
{
    public MerrickContext(DbContextOptions options) : base(options)
    {
        if (Database.IsInMemory().Equals(false))
            Database.SetCommandTimeout(60); // 1 Minute - Helps Prevent Migrations From Timing Out When Many Records Need To Update
    }

    public const string MetadataSchema = "meta";
    public const string DefaultSchema = "data";
    public const string CoreSchema = "core";
    public const string AuthenticationSchema = "auth";
    public const string StatisticsSchema = "stat";
    public const string MiscellaneousSchema = "misc";

    public const string MatchIDSequence = "MatchIDs";

    public const string AccountClanForeignKey = "ClanID";

    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<AccountStatistics> AccountStatistics => Set<AccountStatistics>();
    public DbSet<Clan> Clans => Set<Clan>();
    public DbSet<ConfigurationBackup> ConfigurationBackups => Set<ConfigurationBackup>();
    public DbSet<HeroGuide> HeroGuides => Set<HeroGuide>();
    public DbSet<Mastery> Masteries => Set<Mastery>();
    public DbSet<MasteryRewards> MasteryRewards => Set<MasteryRewards>();
    public DbSet<MatchLeave> MatchLeaves => Set<MatchLeave>();
    public DbSet<MatchStatistics> MatchStatistics => Set<MatchStatistics>();
    public DbSet<MatchParticipantStatistics> MatchParticipantStatistics => Set<MatchParticipantStatistics>();
    public DbSet<Message> Messages => Set<Message>();
    public DbSet<RedeemableCode> RedeemableCodes => Set<RedeemableCode>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<Token> Tokens => Set<Token>();
    public DbSet<User> Users => Set<User>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        ConfigureSchemas(builder);
        ConfigureSequences(builder);

        ConfigureRoles(builder.Entity<Role>());
        ConfigureUsers(builder.Entity<User>());
        ConfigureAccounts(builder.Entity<Account>());
        ConfigureConfigurationBackup(builder.Entity<ConfigurationBackup>());
        ConfigureAccountStatistics(builder.Entity<AccountStatistics>());
        ConfigureMastery(builder.Entity<Mastery>());
        ConfigureMasteryRewards(builder.Entity<MasteryRewards>());
        ConfigureMatchStatistics(builder.Entity<MatchStatistics>());
        ConfigureMatchParticipantStatistics(builder.Entity<MatchParticipantStatistics>());
        ConfigureTokens(builder.Entity<Token>());
    }

    private static void ConfigureSchemas(ModelBuilder builder)
    {
        builder.HasDefaultSchema(DefaultSchema);

        builder.Entity<Account>().ToTable("Accounts", CoreSchema);
        builder.Entity<AccountStatistics>().ToTable("AccountStatistics", StatisticsSchema);
        builder.Entity<Clan>().ToTable("Clans", CoreSchema);
        builder.Entity<ConfigurationBackup>().ToTable("ConfigurationBackups", MiscellaneousSchema);
        builder.Entity<HeroGuide>().ToTable("HeroGuides", MiscellaneousSchema);
        builder.Entity<Mastery>().ToTable("Masteries", StatisticsSchema);
        builder.Entity<MasteryRewards>().ToTable("MasteryRewards", StatisticsSchema);
        builder.Entity<MatchLeave>().ToTable("MatchLeaves", StatisticsSchema);
        builder.Entity<MatchParticipantStatistics>().ToTable("MatchParticipantStatistics", StatisticsSchema);
        builder.Entity<MatchStatistics>().ToTable("MatchStatistics", StatisticsSchema);
        builder.Entity<Message>().ToTable("Messages", CoreSchema);
        builder.Entity<RedeemableCode>().ToTable("RedeemableCodes", MiscellaneousSchema);
        builder.Entity<Role>().ToTable("Roles", AuthenticationSchema);
        builder.Entity<Token>().ToTable("Tokens", AuthenticationSchema);
        builder.Entity<User>().ToTable("Users", CoreSchema);
    }

    private static void ConfigureSequences(ModelBuilder builder)
    {
        // The Match Server And The Game Client Hold A Match ID In A 32-Bit Integer
        builder.HasSequence<int>(MatchIDSequence, StatisticsSchema).StartsAt(1);
    }

    private static void ConfigureRoles(EntityTypeBuilder<Role> builder)
    {
        builder.HasData
        (
            new Role
            {
                ID = 1,
                Name = UserRoles.Administrator
            },

            new Role
            {
                ID = 2,
                Name = UserRoles.User
            },

            new Role
            {
                ID = 3,
                Name = UserRoles.Custodian
            }
        );
    }

    private static ValueComparer<List<string>> StringListValueComparer => new
    (
        (first, second) => (first ?? new List<string>()).SequenceEqual(second ?? new List<string>()),
        collection => collection.Aggregate(0, (accumulatedHashCode, value) => HashCode.Combine(accumulatedHashCode, value.GetHashCode())),
        collection => collection.ToList()
    );

    private static ValueComparer<List<int>> IntListValueComparer => new
    (
        (first, second) => (first ?? new List<int>()).SequenceEqual(second ?? new List<int>()),
        collection => collection.Aggregate(0, (accumulatedHashCode, value) => HashCode.Combine(accumulatedHashCode, value.GetHashCode())),
        collection => collection.ToList()
    );

    private static void ConfigureMastery(EntityTypeBuilder<Mastery> builder)
    {
        builder.OwnsMany(mastery => mastery.HeroExperiences, ownedNavigationBuilder => ownedNavigationBuilder.ToJson());
    }

    private static void ConfigureMasteryRewards(EntityTypeBuilder<MasteryRewards> builder)
    {
        builder.Property(rewards => rewards.ClaimedLevels).HasConversion
        (
            value => JsonSerializer.Serialize(value, new JsonSerializerOptions()),
            value => JsonSerializer.Deserialize<List<int>>(value, new JsonSerializerOptions()) ?? new List<int>(),
            IntListValueComparer
        );
    }

    private static void ConfigureUsers(EntityTypeBuilder<User> builder)
    {
        builder.Property(user => user.OwnedStoreItems).HasConversion
        (
            value => JsonSerializer.Serialize(value, new JsonSerializerOptions()),
            value => JsonSerializer.Deserialize<List<string>>(value, new JsonSerializerOptions()) ?? new List<string>(),
            StringListValueComparer
        );
    }

    private static void ConfigureAccounts(EntityTypeBuilder<Account> builder)
    {
        builder.Property(account => account.SelectedStoreItems).HasConversion
        (
            value => JsonSerializer.Serialize(value, new JsonSerializerOptions()),
            value => JsonSerializer.Deserialize<List<string>>(value, new JsonSerializerOptions()) ?? new List<string>(),
            StringListValueComparer
        );

        // The Index Below Holds Only Leaders, So It Cannot Serve The Queries For The Members Of A Clan As The One Which It Would Otherwise Replace Does
        builder.HasIndex(AccountClanForeignKey);

        // A Clan Has At Most One Leader, And The "ClanLeadershipInterceptor" Sees To It That It Has At Least One
        builder.HasIndex(AccountClanForeignKey, nameof(Account.ClanTier))
            .IsUnique()
            .HasFilter($"[{nameof(Account.ClanTier)}] = {(int) ClanTier.Leader}");

        builder.OwnsMany(account => account.BannedPeers, ownedNavigationBuilder => { ownedNavigationBuilder.ToJson(); });
        builder.OwnsMany(account => account.FriendedPeers, ownedNavigationBuilder => { ownedNavigationBuilder.ToJson(); });
        builder.OwnsMany(account => account.IgnoredPeers, ownedNavigationBuilder => { ownedNavigationBuilder.ToJson(); });
    }

    private static void ConfigureConfigurationBackup(EntityTypeBuilder<ConfigurationBackup> builder)
    {
        builder.HasOne(configurationBackup => configurationBackup.Account)
            .WithOne(account => account.ConfigurationBackup)
            .HasForeignKey<ConfigurationBackup>(configurationBackup => configurationBackup.AccountID)
            .OnDelete(DeleteBehavior.Cascade);
    }

    private static void ConfigureAccountStatistics(EntityTypeBuilder<AccountStatistics> builder)
    {
        builder.ComplexProperty(statistics => statistics.HeroStatistics, complexPropertyBuilder =>
        {
            complexPropertyBuilder.ToJson();
            complexPropertyBuilder.ComplexCollection(summary => summary.Heroes);
        });

        builder.OwnsOne(statistics => statistics.AwardStatistics, ownedNavigationBuilder =>
        {
            ownedNavigationBuilder.ToJson();
        });
    }

    private static void ConfigureMatchParticipantStatistics(EntityTypeBuilder<MatchParticipantStatistics> builder)
    {
        builder.Property(statistics => statistics.Inventory).HasConversion
        (
            value => JsonSerializer.Serialize(value, new JsonSerializerOptions()),
            value => JsonSerializer.Deserialize<List<string>>(value, new JsonSerializerOptions()) ?? new List<string>(),
            new ValueComparer<List<string>>((first, second) => (first ?? new List<string>()).SequenceEqual(second ?? new List<string>()),
                collection => collection.Aggregate(0, (accumulatedHashCode, value) => HashCode.Combine(accumulatedHashCode, value.GetHashCode())), collection => collection.ToList())
        );

        builder.ComplexCollection(statistics => statistics.ItemHistory, complexCollectionBuilder => complexCollectionBuilder.ToJson());
        builder.OwnsMany(statistics => statistics.AbilityHistory, ownedNavigationBuilder => ownedNavigationBuilder.ToJson());
        builder.OwnsOne(statistics => statistics.MasteryProgression, ownedNavigationBuilder => ownedNavigationBuilder.ToJson());
        builder.OwnsOne(statistics => statistics.AccountProgression, ownedNavigationBuilder => ownedNavigationBuilder.ToJson());
    }

    private static void ConfigureMatchStatistics(EntityTypeBuilder<MatchStatistics> builder)
    {
        builder.OwnsMany(statistics => statistics.FragHistory, ownedNavigationBuilder => ownedNavigationBuilder.ToJson());
    }

    private static void ConfigureTokens(EntityTypeBuilder<Token> builder)
    {
        // SQL Server's "time" Type Tops Out Below 24 Hours, So Validity Is Persisted As Tick Count (bigint).
        builder.Property(token => token.Validity).HasConversion
        (
            value => value.Ticks,
            value => TimeSpan.FromTicks(value)
        );
    }
}
