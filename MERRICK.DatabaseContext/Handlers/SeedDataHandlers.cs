namespace MERRICK.DatabaseContext.Handlers;

public static class SeedDataHandlers
{
    public static async Task SeedUsers(MerrickContext context, CancellationToken cancellationToken, ILogger logger)
    {
        if (await context.Users.AnyAsync(cancellationToken))
        {
            logger.LogDebug("Skipped Seeding Users: Users Have Already Been Seeded");

            return;
        }

        if (await context.Roles.NoneAsync(cancellationToken))
        {
            logger.LogDebug("Skipped Seeding Users: Roles Have Not Yet Been Seeded");

            return;
        }

        Role roleAdministrator = await context.Roles.SingleAsync(role => role.Name.Equals(UserRoles.Administrator), cancellationToken: cancellationToken);

        User userAdministrator = new ()
        {
            EmailAddress = "project.kongor@proton.me",
            Role = roleAdministrator,
            SRPPasswordSalt = "861c37ec6d049d92cc1c67d195b414f26b572a56358272af3e9c06fcd9bfa053",
            SRPPasswordHash = "fe6f16b0ecb80f6b2bc95d68420fd13afef0c895172a81819870660208ac221a",
            PBKDF2PasswordHash = "AQAAAAIAAYagAAAAEMUkpLAr01NjkKRPaXCyTa17nlOdPKJucn5QYur+wQBTDKCpgsAcREenK+pGJPBCRw==",
            GoldCoins = 5_555_555,
            SilverCoins = 555_555_555,
            PlinkoTickets = 5_555_555,
            TotalExperience = 222_11_666,

            // TODO: Add All Upgrades (Including Missing Ones From PK Version Control); Maybe Scrape The Resources Again

            OwnedStoreItems = [ "ai.custom_icon:1", "ai.custom_icon:2", "ai.custom_icon:3", "ai.custom_icon:4", "av.Flamboyant", "c.cat_courier", "cc.frostburnlogo", "cr.Punk Creep", "cs.frostburnlogo", "m.Super-Taunt", "sc.paragon_circle_upgrade", "t.Dumpster_Taunt", "te.Punk TP", "w.8bit_ward", "ma.Mastery Boost * 5555", "ma.Super Mastery Boost * 555" ]
        };

        await context.Users.AddAsync(userAdministrator, cancellationToken);

        Role roleGuest = await context.Roles.SingleAsync(role => role.Name.Equals(UserRoles.User), cancellationToken: cancellationToken);

        User userGuest = new ()
        {
            EmailAddress = OOTB.Accounts.GUEST.EmailAddress,
            Role = roleGuest,
            SRPPasswordSalt = "81c278a3ed03cf4549e787feac5ffe1d051029e15159b1cf0b087b4f8a85cb69",
            SRPPasswordHash = "bfad34f4dc65064dcae6e2064e12d63b299909b6c0cdb33306a91f26bb624e35",
            PBKDF2PasswordHash = "AQAAAAIAAYagAAAAECx4DCy3qYARlevpaVUJXy28QyvXDcQiJZ1KOSx547WDLBV0pdx2MX5m+Pe3xhtQAg==",
            GoldCoins = 5_555_555,
            SilverCoins = 555_555_555,
            PlinkoTickets = 5_555_555,
            TotalExperience = 0,

            // TODO: Add All Upgrades (Including Missing Ones From PK Version Control); Maybe Scrape The Resources Again

            OwnedStoreItems = ["ai.custom_icon:5", "ai.custom_icon:6", "av.Flamboyant", "c.cat_courier", "cc.frostburnlogo", "cr.Punk Creep", "cs.frostburnlogo", "m.Super-Taunt", "sc.paragon_circle_upgrade", "t.Dumpster_Taunt", "te.Punk TP", "w.8bit_ward", "ma.Mastery Boost * 5555", "ma.Super Mastery Boost * 555"]
        };

        await context.Users.AddAsync(userGuest, cancellationToken);

        await context.SaveChangesAsync(cancellationToken);

        logger.LogInformation(@"Seeded Administrator And Guest Users With Email Addresses ""{AdministratorEmailAddress}"" And ""{GuestEmailAddress}""",
            userAdministrator.EmailAddress, userGuest.EmailAddress);
    }

    /// <summary>
    ///     Seeds the accounts together with the clans which they lead, because a clan cannot be saved without a leader.
    /// </summary>
    public static async Task SeedAccountsAndClans(MerrickContext context, CancellationToken cancellationToken, ILogger logger)
    {
        if (await context.Accounts.AnyAsync(cancellationToken))
        {
            logger.LogDebug("Skipped Seeding Accounts: Accounts Have Already Been Seeded");

            return;
        }

        if (await context.Users.NoneAsync(cancellationToken))
        {
            logger.LogDebug("Skipped Seeding Accounts: Users Have Not Yet Been Seeded");

            return;
        }

        User user = await context.Users.FirstAsync(cancellationToken);

        Clan clan = new () { Name = "KONGOR", Tag = "K" };
        Clan clanGuest = new () { Name = "Project KONGOR", Tag = "PK" };
        Clan clanOpenSource = new () { Name = "Project KONGOR Open-Source", Tag = "PKOS" };
        Clan clanGame = new () { Name = "Heroes Of Newerth", Tag = "HON" };

        List<Clan> clans = [ clan, clanGuest, clanOpenSource, clanGame ];

        await context.Clans.AddRangeAsync(clans, cancellationToken);

        // The Number In The Code Of A Custom Icon Is The File Name Of Its Picture, In The "Resources/AccountIcons" Folder Of The Master Server
        Account systemAccount = new ()
        {
            Name = "KONGOR",
            User = user,
            Type = AccountType.Staff,
            IsMain = true,
            Clan = null,
            ClanTier = ClanTier.None,
            TimestampJoinedClan = null,
            AscensionLevel = 666,
            AutoConnectChatChannels = [.. ChatChannels.AllDefaultChannels],
            SelectedStoreItems = [ "ai.custom_icon:1", "av.Flamboyant", "c.cat_courier", "cc.frostburnlogo", "cr.Punk Creep", "cs.frostburnlogo", "m.Super-Taunt", "sc.paragon_circle_upgrade", "t.Dumpster_Taunt", "te.Punk TP", "w.8bit_ward" ]
        };

        await context.AddAsync(systemAccount, cancellationToken);

        string[] subAccountNames = [ /* [K] */ "ONGOR", "GOPO" ];

        foreach (string subAccountName in subAccountNames)
        {
            Account subAccount = new ()
            {
                Name = subAccountName,
                User = user,
                Type = AccountType.Staff,
                IsMain = false,
                Clan = clan,
                ClanTier = subAccountName is /* [K] */ "ONGOR" ? ClanTier.Leader : ClanTier.Officer,
                TimestampJoinedClan = DateTimeOffset.UtcNow,
                AscensionLevel = 666,
                AutoConnectChatChannels = [.. ChatChannels.AllDefaultChannels, clan.GetChatChannelName()],
                SelectedStoreItems = [ subAccountName is "GOPO" ? "ai.custom_icon:2" : "ai.custom_icon:1", "av.Flamboyant", "c.cat_courier", "cc.frostburnlogo", "cr.Punk Creep", "cs.frostburnlogo", "m.Super-Taunt", "sc.paragon_circle_upgrade", "t.Dumpster_Taunt", "te.Punk TP", "w.8bit_ward" ]
            };

            await context.AddAsync(subAccount, cancellationToken);
        }

        // The Host Accounts Lead The Clans Which Have No Other Members, Which Keeps The Names And The Tags Of Those Clans From Being Taken By Players
        (string Name, Clan Clan, string Icon)[] hostAccounts = [ ("HOST", clanOpenSource, "ai.custom_icon:3"), ("SERVER", clanGame, "ai.custom_icon:4") ];

        foreach ((string hostAccountName, Clan hostAccountClan, string hostAccountIcon) in hostAccounts)
        {
            Account hostAccount = new ()
            {
                Name = hostAccountName,
                User = user,
                Type = AccountType.ServerHost,
                IsMain = false,
                Clan = hostAccountClan,
                ClanTier = ClanTier.Leader,
                TimestampJoinedClan = DateTimeOffset.UtcNow,
                AscensionLevel = 666,
                AutoConnectChatChannels = [ ChatChannels.ServerHostsChannel ],
                SelectedStoreItems = [ hostAccountIcon, "av.Flamboyant", "c.cat_courier", "cc.frostburnlogo", "cr.Punk Creep", "cs.frostburnlogo", "m.Super-Taunt", "sc.paragon_circle_upgrade", "t.Dumpster_Taunt", "te.Punk TP", "w.8bit_ward" ]
            };

            await context.AddAsync(hostAccount, cancellationToken);
        }

        User userGuest = await context.Users.Skip(1).FirstAsync(cancellationToken);

        for (int iterator = 0; iterator < 50 + 1; iterator++)
        {
            Account guestAccount = new ()
            {
                Name = iterator is 0 ? "MODERATOR" : $"GUEST-{iterator:D2}",
                User = userGuest,
                Type = iterator is 0 ? AccountType.MatchModerator : AccountType.Guest,
                IsMain = iterator is 0,
                Clan = clanGuest,
                ClanTier = iterator is 0 ? ClanTier.Leader : ClanTier.Member,
                TimestampJoinedClan = DateTimeOffset.UtcNow,
                AscensionLevel = 0,
                AutoConnectChatChannels = [ ChatChannels.GuestsChannel, clan.GetChatChannelName() ],
                SelectedStoreItems = [ iterator is 0 ? "ai.custom_icon:5" : "ai.custom_icon:6", "av.Flamboyant", "c.cat_courier", "cc.frostburnlogo", "cr.Punk Creep", "cs.frostburnlogo", "m.Super-Taunt", "sc.paragon_circle_upgrade", "t.Dumpster_Taunt", "te.Punk TP", "w.8bit_ward" ]
            };

            await context.AddAsync(guestAccount, cancellationToken);
        }

        await context.SaveChangesAsync(cancellationToken);

        int seededAccountCount = await context.Accounts.CountAsync(cancellationToken);

        logger.LogInformation(@"Seeded {AccountCount} Accounts Across System, Sub-, Host, And Guest Account Types", seededAccountCount);

        logger.LogInformation(@"Seeded {ClanCount} Clans: {ClanNames}", clans.Count, string.Join(", ", clans.Select(seededClan => seededClan.Name)));

        // Raise The Skill Rating Of The Non-Guest Staff Accounts To Legendary II, Complete The Placement Matches Of Their Matchmaking Statistics, And Record Immortal As Their Highest Medal So They Appear Ranked During Testing

        List<int> staffAccountIDs = await context.Accounts
            .Where(account => account.Type == AccountType.Staff).Select(account => account.ID).ToListAsync(cancellationToken);

        List<AccountStatistics> staffAccountStatistics = await context.AccountStatistics
            .Where(statistics => staffAccountIDs.Contains(statistics.AccountID)).ToListAsync(cancellationToken);

        foreach (AccountStatistics statistics in staffAccountStatistics)
        {
            statistics.SkillRating = 1850.0;
            statistics.HighestMedal = Rank.IMMORTAL;

            if (statistics.PlacementMatchesData is not null)
            {
                statistics.PlacementMatchesData = new string('1', AccountStatistics.ExpectedPlacementMatchCount);
            }
        }

        await context.SaveChangesAsync(cancellationToken);

        logger.LogInformation(@"Seeded A Skill Rating Of {SkillRating} For {StaffAccountCount} Staff Accounts", 1850.0, staffAccountIDs.Count);

        // Also Include Friended/Ignored/Banned Peer Seeding To Reduce The Application Startup Duration

        await SeedFriendedPeers(context, cancellationToken, logger);
        await SeedIgnoredPeers(context, cancellationToken, logger);
        await SeedBannedPeers(context, cancellationToken, logger);
    }

    private static async Task SeedFriendedPeers(MerrickContext context, CancellationToken cancellationToken, ILogger logger)
    {
        if (await context.Accounts.NoneAsync(cancellationToken) || await context.Clans.NoneAsync(cancellationToken))
        {
            logger.LogDebug("Skipped Seeding Friended Peers: Accounts Or Clans Have Not Yet Been Seeded");

            return;
        }

        if ((await context.Users.Include(user => user.Accounts).FirstAsync(cancellationToken)).Accounts.Any(account => account.FriendedPeers.Count > 0))
        {
            logger.LogDebug("Skipped Seeding Friended Peers: Friended Peers Have Already Been Seeded");

            return;
        }

        Account systemAccount = await context.Accounts.Include(account => account.User).FirstAsync(cancellationToken);

        List<Account> subAccounts = await context.Accounts.Include(account => account.User).Include(account => account.Clan)
            .Where(account => account.User == systemAccount.User).Where(account => account.IsMain.Equals(false))
            .Where(account => account.Type != AccountType.ServerHost).ToListAsync(cancellationToken: cancellationToken);

        List<Account> hostAccounts = await context.Accounts.Where(account => account.Type == AccountType.ServerHost).ToListAsync(cancellationToken: cancellationToken);

        foreach (Account subAccount in subAccounts)
        {
            subAccount.FriendedPeers = subAccounts.Except([subAccount]).Union([systemAccount]).Select(account => new FriendedPeer
            {
                ID = account.ID,
                Name = account.Name,
                ClanTag = account.Clan?.Tag,
                FriendGroup = "PERSONAS"
            }).ToList();
        }

        foreach (Account hostAccount in hostAccounts)
        {
            hostAccount.FriendedPeers = hostAccounts.Except([hostAccount]).Select(account => new FriendedPeer
            {
                ID = account.ID,
                Name = account.Name,
                ClanTag = account.Clan?.Tag,
                FriendGroup = "CLUSTERS"
            }).ToList();
        }

        await context.SaveChangesAsync(cancellationToken);

        logger.LogInformation(@"Seeded Friended Peers For {AccountCount} Accounts", subAccounts.Count + hostAccounts.Count);
    }

    private static async Task SeedIgnoredPeers(MerrickContext context, CancellationToken cancellationToken, ILogger logger)
    {
        if (await context.Accounts.NoneAsync(cancellationToken))
        {
            logger.LogDebug("Skipped Seeding Ignored Peers: Accounts Have Not Yet Been Seeded");

            return;
        }

        if ((await context.Users.Include(user => user.Accounts).FirstAsync(cancellationToken)).Accounts.Any(account => account.IgnoredPeers.Count > 0))
        {
            logger.LogDebug("Skipped Seeding Ignored Peers: Ignored Peers Have Already Been Seeded");

            return;
        }

        Account systemAccount = await context.Accounts.FirstAsync(cancellationToken);

        List<Account> guestAccounts = await context.Accounts.Include(account => account.User)
            .Where(account => account.IsMain.Equals(false)).Where(account => account.Type == AccountType.Guest).ToListAsync(cancellationToken: cancellationToken);

        foreach (Account guestAccount in guestAccounts)
        {
            systemAccount.IgnoredPeers.Add(new IgnoredPeer
            {
                ID = guestAccount.ID,
                Name = guestAccount.Name
            });
        }

        await context.SaveChangesAsync(cancellationToken);

        logger.LogInformation(@"Seeded {IgnoredPeerCount} Ignored Peers For Account ""{AccountName}""", guestAccounts.Count, systemAccount.Name);
    }

    private static async Task SeedBannedPeers(MerrickContext context, CancellationToken cancellationToken, ILogger logger)
    {
        if (await context.Accounts.NoneAsync(cancellationToken))
        {
            logger.LogDebug("Skipped Seeding Banned Peers: Accounts Have Not Yet Been Seeded");

            return;
        }

        if ((await context.Users.Include(user => user.Accounts).FirstAsync(cancellationToken)).Accounts.Any(account => account.BannedPeers.Count > 0))
        {
            logger.LogDebug("Skipped Seeding Banned Peers: Banned Peers Have Already Been Seeded");

            return;
        }

        Account systemAccount = await context.Accounts.FirstAsync(cancellationToken);

        List<Account> guestAccounts = await context.Accounts.Include(account => account.User)
            .Where(account => account.IsMain.Equals(false)).Where(account => account.Type == AccountType.Guest).ToListAsync(cancellationToken: cancellationToken);

        foreach (Account guestAccount in guestAccounts)
        {
            systemAccount.BannedPeers.Add(new BannedPeer
            {
                ID = guestAccount.ID,
                Name = guestAccount.Name,
                BanReason = "Non-Main Guest Account"
            });
        }

        await context.SaveChangesAsync(cancellationToken);

        logger.LogInformation(@"Seeded {BannedPeerCount} Banned Peers For Account ""{AccountName}""", guestAccounts.Count, systemAccount.Name);
    }

    public static async Task SeedOperator(MerrickContext context, CancellationToken cancellationToken, ILogger logger)
    {
        const string operatorEmailAddress = OOTB.Accounts.OPERATOR.EmailAddress;
        const string operatorAccountName = OOTB.Accounts.OPERATOR.Name;

        if (await context.Users.AnyAsync(user => user.EmailAddress.Equals(operatorEmailAddress), cancellationToken))
        {
            logger.LogDebug(@"Skipped Seeding {AccountName} Account: It Has Already Been Seeded", operatorAccountName);

            return;
        }

        if (await context.Roles.NoneAsync(cancellationToken))
        {
            logger.LogDebug(@"Skipped Seeding {AccountName} Account: Roles Have Not Yet Been Seeded", operatorAccountName);

            return;
        }

        Role roleCustodian = await context.Roles.SingleAsync(role => role.Name.Equals(UserRoles.Custodian), cancellationToken);

        User userOperator = new ()
        {
            EmailAddress = operatorEmailAddress,
            Role = roleCustodian,
            OwnedStoreItems = [ "ai.custom_icon:7", "ai.Default Icon", "cc.white", "t.Standard" ],
            SRPPasswordSalt = "81c278a3ed03cf4549e787feac5ffe1d051029e15159b1cf0b087b4f8a85cb69",
            SRPPasswordHash = "bfad34f4dc65064dcae6e2064e12d63b299909b6c0cdb33306a91f26bb624e35",
            PBKDF2PasswordHash = "AQAAAAIAAYagAAAAECx4DCy3qYARlevpaVUJXy28QyvXDcQiJZ1KOSx547WDLBV0pdx2MX5m+Pe3xhtQAg=="
        };

        await context.Users.AddAsync(userOperator, cancellationToken);

        Account accountOperator = new ()
        {
            Name = operatorAccountName,
            User = userOperator,
            Type = AccountType.ServerHost,
            IsMain = true,
            AutoConnectChatChannels = [ ChatChannels.ServerHostsChannel ],
            SelectedStoreItems = [ "ai.custom_icon:7", "cc.white", "t.Standard" ]
        };

        await context.AddAsync(accountOperator, cancellationToken);

        await context.SaveChangesAsync(cancellationToken);

        logger.LogInformation(@"Seeded {AccountName} Account With Email Address ""{UserEmailAddress}"" And Custodian Role", operatorAccountName, operatorEmailAddress);
    }

    public static async Task SeedHeroGuides(MerrickContext context, CancellationToken cancellationToken, ILogger logger)
    {
        if (await context.HeroGuides.AnyAsync(cancellationToken))
        {
            logger.LogDebug("Skipped Seeding Hero Guides: Hero Guides Have Already Been Seeded");

            return;
        }

        if (await context.Accounts.NoneAsync(cancellationToken))
        {
            logger.LogDebug("Skipped Seeding Hero Guides: Accounts Have Not Yet Been Seeded");

            return;
        }

        Account author = await context.Accounts.FirstAsync(cancellationToken);

        DeserializationDTOs.GuideGetDTO[] guideDTOs = JsonSerializer.Deserialize<DeserializationDTOs.GuideGetDTO[]>
            (await File.ReadAllTextAsync(DataFiles.HeroGuides, cancellationToken), new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [];

        // The Game Client Requires At Least One Featured And One Standard Guide Per Hero

        IEnumerable<HeroGuide> guides = guideDTOs.Select(guide => new HeroGuide()
        {
            Name = guide.Name,
            HeroName = guide.HeroName,
            HeroIdentifier = guide.HeroIdentifier,
            Intro = guide.Intro,
            Content = guide.Content,
            StartingItems = guide.StartingItems.ListToPipeSeparatedString(),
            EarlyGameItems = guide.EarlyGameItems.ListToPipeSeparatedString(),
            CoreItems = guide.CoreItems.ListToPipeSeparatedString(),
            LuxuryItems = guide.LuxuryItems.ListToPipeSeparatedString(),
            AbilityQueue = guide.AbilityQueue.ListToPipeSeparatedString(),
            Author = author,
            Rating = guide.Rating,
            UpVotes = guide.UpVotes,
            DownVotes = guide.DownVotes,
            Public = guide.Public,
            Featured = guide.Featured,
            TimestampCreated = DateTimeOffset.UtcNow
        });

        await context.HeroGuides.AddRangeAsync(guides, cancellationToken);

        await context.SaveChangesAsync(cancellationToken);

        logger.LogInformation(@"Seeded {HeroGuideCount} Hero Guides Authored By Account ""{AccountName}""", guideDTOs.Length, author.Name);
    }
}
