namespace TRANSMUTANSTEIN.ChatServer.CommandProcessors.Social;

/// <summary>
///     Handles clan invitation acceptance and clan creation founding member acceptance.
///     The same command ID is used for both flows: checks pending invites first, then pending creations.
/// </summary>
[ChatCommand(ChatProtocol.Command.CHAT_CMD_CLAN_ADD_ACCEPTED)]
public class ClanInviteAccepted(MerrickContext merrick) : IAsynchronousCommandProcessor<ClientChatSession>
{
    public async Task Process(ClientChatSession session, ChatBuffer buffer)
    {
        ClanInviteAcceptedRequestData requestData = new (buffer);

        // Check Pending Clan Invites First
        if (PendingClan.Invites.TryRemove(session.Account.ID, out PendingClanInvite? invite))
        {
            await HandleClanInviteAcceptance(session, invite);

            return;
        }

        // Check Pending Clan Creations
        await HandleClanCreationAcceptance(session);
    }

    /// <summary>
    ///     Handles acceptance of a standard clan invite (joining an existing clan).
    /// </summary>
    private async Task HandleClanInviteAcceptance(ClientChatSession session, PendingClanInvite invite)
    {
        // Find The Inviter
        ClientChatSession? originSession = Context.ClientChatSessions.Values
            .SingleOrDefault(chatSession => chatSession.Account.ID == invite.OriginAccountID);

        if (originSession is null)
            return;

        (Clan? clan, bool isAlreadyInClan) = await merrick.ChangeClanMembers(invite.ClanID, [session.Account.ID], () => AddClanMember(invite.ClanID, session.Account.ID));

        if (isAlreadyInClan)
        {
            ChatBuffer failure = new ();

            failure.WriteCommand(ChatProtocol.Command.CHAT_CMD_CLAN_ADD_FAIL_CLAN);

            originSession.Send(failure);

            return;
        }

        // The Clan Was Disbanded After The Invite Was Sent
        if (clan is null)
            return;

        // Update The In-Memory Session Account
        session.Account.Clan = clan;
        session.Account.ClanTier = ClanTier.Member;

        // Broadcast New Member To All Online Clan Members
        ChatBuffer broadcast = new ();

        broadcast.WriteCommand(ChatProtocol.Command.CHAT_CMD_NEW_CLAN_MEMBER);
        broadcast.WriteInt32(session.Account.ID);
        broadcast.WriteString(session.Account.Name);

        foreach (Account clanMember in clan.Members)
        {
            ClientChatSession? memberSession = Context.ClientChatSessions.Values
                .SingleOrDefault(chatSession => chatSession.Account.ID == clanMember.ID);

            memberSession?.Send(broadcast);
        }

        // Join The New Member To The Clan Chat Channel, As Is Done For The Founding Members On Clan Creation
        ChatChannel clanChannel = ChatChannel.GetOrCreate(session, clan.GetChatChannelName());

        clanChannel.Join(session);
    }

    /// <summary>
    ///     Adds the account to the clan without saving, unless the clan no longer exists, or the account has joined a clan since it was invited.
    /// </summary>
    private async Task<(Clan? Clan, bool IsAlreadyInClan)> AddClanMember(int clanID, int accountID)
    {
        Account account = await merrick.Accounts
            .Include(account => account.Clan)
            .SingleAsync(account => account.ID == accountID);

        if (account.Clan is not null)
            return (null, true);

        Clan? clan = await merrick.Clans
            .Include(clan => clan.Members)
            .SingleOrDefaultAsync(clan => clan.ID == clanID);

        if (clan is null)
            return (null, false);

        account.Clan = clan;
        account.ClanTier = ClanTier.Member;
        account.TimestampJoinedClan = DateTimeOffset.UtcNow;

        return (clan, false);
    }

    /// <summary>
    ///     Handles acceptance of a clan creation founding member invite.
    ///     If all 4 additional founding members have accepted, creates the clan.
    /// </summary>
    private async Task HandleClanCreationAcceptance(ClientChatSession session)
    {
        // Find The Pending Creation Where This Player Is A Founding Member
        PendingClanCreation? creation = PendingClan.Creations.Values
            .SingleOrDefault(creation => creation.IsFoundingMember(session.Account.ID));

        if (creation is null)
            return;

        bool allAccepted = creation.AcceptMember(session.Account.ID);

        if (allAccepted)
        {
            // All 4 Additional Founding Members Accepted: Create The Clan
            await CreateClan(creation);
        }

        else
        {
            // Notify The Founder That This Member Accepted
            ClientChatSession? founderSession = Context.ClientChatSessions.Values
                .SingleOrDefault(chatSession => chatSession.Account.ID == creation.FounderAccountID);

            if (founderSession is not null)
            {
                ChatBuffer accepted = new ();

                accepted.WriteCommand(ChatProtocol.Command.CHAT_CMD_CLAN_CREATE_ACCEPT);
                accepted.WriteString(session.Account.Name);

                founderSession.Send(accepted);
            }
        }
    }

    /// <summary>
    ///     Creates the clan in the database and notifies all founding members.
    /// </summary>
    private async Task CreateClan(PendingClanCreation creation)
    {
        // The Last Members Can Accept At The Same Moment, And Only The One Who Removes The Pending Creation Creates The Clan
        if (PendingClan.Creations.TryRemove(creation.FounderAccountID, out _) is false)
            return;

        (Clan? newClan, ChatBuffer? failure) = await SaveClan(creation);

        if (newClan is null)
        {
            if (failure is not null)
                Context.ClientChatSessions.Values.SingleOrDefault(chatSession => chatSession.Account.ID == creation.FounderAccountID)?.Send(failure);

            return;
        }

        // Update In-Memory Sessions And Send Notifications

        // Founder
        ClientChatSession? founderSession = Context.ClientChatSessions.Values
            .SingleOrDefault(chatSession => chatSession.Account.ID == creation.FounderAccountID);

        if (founderSession is not null)
        {
            founderSession.Account.Clan = newClan;
            founderSession.Account.ClanTier = ClanTier.Leader;

            ChatBuffer complete = new ();

            complete.WriteCommand(ChatProtocol.Command.CHAT_CMD_CLAN_CREATE_COMPLETE);
            complete.WriteCommand(ChatProtocol.Command.CHAT_CMD_NEW_CLAN_MEMBER);
            complete.WriteInt32(creation.FounderAccountID);
            complete.WriteInt32(newClan.ID);
            complete.WriteString(newClan.Name);
            complete.WriteString(newClan.Tag);

            founderSession.Send(complete);
        }

        // Founding Members
        for (int index = 0; index < creation.TargetAccountIDs.Length; index++)
        {
            ClientChatSession? memberSession = Context.ClientChatSessions.Values
                .SingleOrDefault(chatSession => chatSession.Account.ID == creation.TargetAccountIDs[index]);

            if (memberSession is null)
                continue;

            memberSession.Account.Clan = newClan;
            memberSession.Account.ClanTier = ClanTier.Officer;

            ChatBuffer memberNotification = new ();

            memberNotification.WriteCommand(ChatProtocol.Command.CHAT_CMD_NEW_CLAN_MEMBER);
            memberNotification.WriteInt32(creation.TargetAccountIDs[index]);
            memberNotification.WriteInt32(newClan.ID);
            memberNotification.WriteString(newClan.Name);
            memberNotification.WriteString(newClan.Tag);

            memberSession.Send(memberNotification);
        }

        // Join The Clan Channel
        ChatChannel clanChannel = ChatChannel.GetOrCreate(
            founderSession ?? Context.ClientChatSessions.Values.Single(chatSession => chatSession.Account.ID == creation.TargetAccountIDs[0]),
            newClan.GetChatChannelName());

        if (founderSession is not null)
            clanChannel.Join(founderSession);

        for (int index = 0; index < creation.TargetAccountIDs.Length; index++)
        {
            ClientChatSession? memberSession = Context.ClientChatSessions.Values
                .SingleOrDefault(chatSession => chatSession.Account.ID == creation.TargetAccountIDs[index]);

            if (memberSession is not null)
                clanChannel.Join(memberSession);
        }
    }

    /// <summary>
    ///     Saves the clan which <see cref="AddClan"/> adds.
    ///     Another clan can take the name or the tag after they were found free, and a unique index then refuses the clan, so it is added again, which finds what was taken.
    /// </summary>
    private async Task<(Clan? NewClan, ChatBuffer? Failure)> SaveClan(PendingClanCreation creation)
    {
        int[] foundingAccountIDs = [creation.FounderAccountID, .. creation.TargetAccountIDs];

        try
        {
            return await merrick.ChangeClanMembers(clanID: null, foundingAccountIDs, () => AddClan(creation));
        }

        catch (DbUpdateException exception) when (exception.InnerException is SqlException { Number: 2601 or 2627 })
        {
            return await merrick.ChangeClanMembers(clanID: null, foundingAccountIDs, () => AddClan(creation));
        }
    }

    /// <summary>
    ///     Adds the clan with its founder as its leader and the other founding members as its officers without saving, unless one of them has joined a clan since the clan was requested, or its name or tag is taken.
    /// </summary>
    /// <returns>
    ///     The new clan, or the failure to send to the founder.
    /// </returns>
    private async Task<(Clan? NewClan, ChatBuffer? Failure)> AddClan(PendingClanCreation creation)
    {
        List<Account> foundingAccounts = await merrick.Accounts
            .Include(account => account.Clan)
            .Where(account => account.ID == creation.FounderAccountID || creation.TargetAccountIDs.Contains(account.ID))
            .OrderBy(account => account.ID)
            .ToListAsync();

        Account? accountInClan = foundingAccounts.FirstOrDefault(account => account.Clan is not null);

        if (accountInClan is not null)
        {
            ChatBuffer failure = BuildClanCreateFailure(ChatProtocol.Command.CHAT_CMD_CLAN_CREATE_FAIL_CLAN);

            failure.WriteString(accountInClan.Name);

            return (null, failure);
        }

        if (await merrick.Clans.AnyAsync(clan => clan.Name == creation.ClanName))
            return (null, BuildClanCreateFailure(ChatProtocol.Command.CHAT_CMD_CLAN_CREATE_FAIL_NAME));

        if (await merrick.Clans.AnyAsync(clan => clan.Tag == creation.ClanTag))
            return (null, BuildClanCreateFailure(ChatProtocol.Command.CHAT_CMD_CLAN_CREATE_FAIL_TAG));

        Clan newClan = new ()
        {
            Name = creation.ClanName,
            Tag = creation.ClanTag
        };

        merrick.Clans.Add(newClan);

        foreach (Account foundingAccount in foundingAccounts)
        {
            foundingAccount.Clan = newClan;
            foundingAccount.ClanTier = foundingAccount.ID == creation.FounderAccountID ? ClanTier.Leader : ClanTier.Officer;
            foundingAccount.TimestampJoinedClan = DateTimeOffset.UtcNow;
        }

        return (newClan, null);
    }

    private static ChatBuffer BuildClanCreateFailure(ushort failureCommand)
    {
        ChatBuffer failure = new ();

        failure.WriteCommand(failureCommand);

        return failure;
    }
}

file class ClanInviteAcceptedRequestData
{
    public byte[] CommandBytes { get; init; }

    public ClanInviteAcceptedRequestData(ChatBuffer buffer)
    {
        CommandBytes = buffer.ReadCommandBytes();
    }
}
