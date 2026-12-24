namespace TRANSMUTANSTEIN.ChatServer.Domain.Matchmaking;

public class MatchmakingGroup
{
    private const double MaximumGroupTMRDisparity = 150.0;

    /// <summary>
    ///     The sender of the notices which tell a group why it cannot search for a match.
    /// </summary>
    internal const string MessageSenderName = "Matchmaking";

    /// <summary>
    ///     The notice to every member of a group which cannot search for a match, once for each of its members which is in a game.
    /// </summary>
    internal static string MemberInGameMessage(string memberNameWithClanTag)
        => $@"""{memberNameWithClanTag}"" is in a game, so your group cannot search for a match until they have left it.";

    /// <summary>
    ///     The notice to every member of a group which cannot search for a match, because it has been matched already and waits for its match to start.
    /// </summary>
    internal const string MatchAboutToStartMessage = "Your group already has a match, which is about to start, so it cannot search for another one.";

    /// <summary>
    ///     The notice to every member of a group which cannot search for a match, because the ratings of its members are too far apart.
    /// </summary>
    internal const string ExcessiveRatingDisparityMessage = "The rating disparity within your group is too high. The difference between the highest-rated player and the average of others cannot exceed 150.";

    /// <summary>
    ///     The game type value the client sends in a match-option update to signal that only the match fidelity should be updated.
    /// </summary>
    private const byte FidelityOnlyUpdateSentinel = 99;

    public Guid GUID { get; } = Guid.CreateVersion7();

    /// <summary>
    ///     The first member who is marked as the leader, because a leader who is being removed is still marked while the next one is marked already.
    /// </summary>
    public MatchmakingGroupMember Leader => Members.First(member => member.IsLeader);

    public required List<MatchmakingGroupMember> Members { get; set; }

    public required MatchmakingGroupInformation Information { get; set; }

    /// <summary>
    ///     Synchronises queue-state transitions (joining the queue, leaving the queue, and the broker's match commitment) between session threads and the matchmaking broker.
    /// </summary>
    private Lock QueueStateLock { get; } = new ();

    /// <summary>
    ///     Serialises the changes of the group's members (joins, refused members of a queue, kicks, leaves, and ended sessions), so that two of them never happen at the same time, and orders the start of a search and a member's send to a match against them.
    ///     It is taken before <see cref="QueueStateLock"/>, which a removal reaches when it takes the group out of the queue, and never while that lock is held.
    /// </summary>
    private Lock MembershipLock { get; } = new ();

    /// <summary>
    ///     Whether this group is the one which is registered under its leader.
    ///     A group stops being registered when it is disbanded, and when its only member is sent to a match, whose game client then deletes the group, after which the player can have created another.
    /// </summary>
    private bool IsRegistered => Members.Count > 0 && MatchmakingService.Groups.TryGetValue(Leader.Account.ID, out MatchmakingGroup? registeredGroup) && registeredGroup == this;

    /// <summary>
    ///     The group chat channel for pre-match communication.
    ///     Uses RESERVED | UNJOINABLE | HIDDEN flags per original implementation.
    /// </summary>
    public ChatChannel? ChatChannel { get; set; }

    /// <summary>
    ///     The total TMR (Team Match Rating) of all members in this group.
    /// </summary>
    public double TotalTMR => Members.Sum(member => member.TMR);

    /// <summary>
    ///     The average TMR of all members in this group.
    /// </summary>
    public double AverageTMR => Members.Count > 0 ? TotalTMR / Members.Count : 0;

    /// <summary>
    ///     Gets the premade coordination bonus based on group size.
    ///     Larger groups get a higher bonus to compensate for voice comms and coordination advantage.
    /// </summary>
    /// <remarks>
    ///     Formula: 4 * 2^groupSize (Solo=0, 2p=+16, 3p=+32, 4p=+64, 5p=+128)
    /// </remarks>
    public double GetPremadeBonus()
    {
        if (Members.Count <= 1)
            return 0;

        return 4.0 * Math.Pow(2.0, Members.Count);
    }

    /// <summary>
    ///     The highest TMR among all members in this group.
    /// </summary>
    public double HighestTMR => Members.Count > 0 ? Members.Max(member => member.TMR) : 0;

    /// <summary>
    ///     The lowest TMR among all members in this group.
    /// </summary>
    public double LowestTMR => Members.Count > 0 ? Members.Min(member => member.TMR) : 0;

    /// <summary>
    ///     The TMR range within this group.
    /// </summary>
    public double TMRRange => HighestTMR - LowestTMR;

    public int FullTeamDifference => Information.TeamSize - Members.Count;

    public bool IsFull => Members.Count >= Information.TeamSize;

    public bool IsQueued => QueueStartTime is not null;

    /// <summary>
    ///     Whether this group is searching for a match, from when its leader starts the search until its match starts: it is loading, which is while every member is ready, it is queued, or it is matched and awaits the start of its match.
    /// </summary>
    private bool IsSearching => Members.All(member => member.IsReady) || IsQueued || MatchedUp;

    /// <summary>
    ///     Why no player can join this group at the moment, or <see langword="null"/> when a player can.
    ///     A player who joined a search would never load with the group, which would then wait on its loading screens without end, and a group which is not registered any more was disbanded or sent to its match, so nobody finds it by its members either.
    /// </summary>
    private ChatProtocol.TMMFailedToJoinReason? JoinRefusal
    {
        get
        {
            lock (MembershipLock)
            {
                if (IsRegistered is false)
                    return ChatProtocol.TMMFailedToJoinReason.TMMFTJR_GROUP_DISBANDED;

                if (IsFull)
                    return ChatProtocol.TMMFailedToJoinReason.TMMFTJR_GROUP_FULL;

                if (IsSearching)
                    return ChatProtocol.TMMFailedToJoinReason.TMMFTJR_ALREADY_QUEUED;

                return null;
            }
        }
    }

    /// <summary>
    ///     Whether the group has members, and every one of them is ready and fully loaded (100%), as the queue requires.
    /// </summary>
    private bool IsReadyAndLoaded => Members.Count > 0 && Members.All(member => member.IsReady && member.LoadingPercent is 100);

    public DateTimeOffset? QueueStartTime { get; set; } = null;

    public TimeSpan QueueDuration => QueueStartTime is not null ? DateTimeOffset.UtcNow - QueueStartTime.Value : TimeSpan.Zero;

    public double QueuedTimeInMinutes => QueueDuration.TotalMinutes;

    public double QueuedTimeInSeconds => QueueDuration.TotalSeconds;

    /// <summary>
    ///     Whether this group has been matched and is awaiting a match to start.
    /// </summary>
    public bool MatchedUp { get; set; }

    /// <summary>
    ///     The GUID of the team this group has been assigned to, for as long as it is assigned to the match.
    /// </summary>
    public Guid? AssignedTeamGUID { get; set; }

    /// <summary>
    ///     The GUID of the match this group has been assigned to, from when it is matched until the match ends or the group queues again, whichever comes first.
    /// </summary>
    public Guid? AssignedMatchGUID { get; set; }

    /// <summary>
    ///     The account ID of the leader whom this group had when it was assigned to the match, for as long as it is assigned to it.
    /// </summary>
    public int? AssignedLeaderAccountID { get; set; }

    /// <summary>
    ///     The bot roster for the ally team in a bot-match group, indexed by team slot (0 to 4).
    ///     A <see langword="null"/> slot is empty.
    /// </summary>
    public string?[] AllyBots { get; } = new string?[5];

    /// <summary>
    ///     The bot roster for the enemy team in a bot-match group, indexed by team slot (0 to 4).
    ///     A <see langword="null"/> slot is empty.
    /// </summary>
    public string?[] EnemyBots { get; } = new string?[5];

    /// <summary>
    ///     Hidden Constructor Which Enforces <see cref="Create"/> As The Primary Mechanism For Creating Matchmaking Groups
    /// </summary>
    private MatchmakingGroup() { }

    public static MatchmakingGroup GetByMemberAccountID(int accountID)
    {
        MatchmakingGroup group = MatchmakingService.GetMatchmakingGroup(accountID)
            ?? throw new NullReferenceException($@"No Matchmaking Group Found For Account ID ""{accountID}""");

        return group;
    }

    internal static async Task<MatchmakingGroup> Create(ClientChatSession session, MatchmakingGroupInformation information, MerrickContext merrick)
    {
        // Check If Already In A Matchmaking Group And Remove From It First
        MatchmakingGroup? existingGroup = MatchmakingService.GetMatchmakingGroup(session.Account.ID);

        if (existingGroup is not null)
        {
            existingGroup.RemoveMember(session.Account.ID, notifyRemovedMember: false);
        }

        MatchmakingGroupMember member = new (session)
        {
            Slot = 1, // The Group Leader Is Always In Slot 1
            IsLeader = true,
            IsReady = false,
            IsInGame = false,
            IsEligibleForMatchmaking = true,
            LoadingPercent = 0,
            GameModeAccess = string.Join('|', information.GameModes.Select(mode => "true"))
        };

        MatchmakingGroup group = new () { Members = [member], Information = information };

        if (MatchmakingService.Groups.ContainsKey(session.Account.ID) is false)
        {
            if (MatchmakingService.Groups.TryAdd(session.Account.ID, group) is false)
                throw new InvalidOperationException($@"Failed To Create Matchmaking Group For Account ID ""{session.Account.ID}""");
        }

        else
        {
            if (MatchmakingService.Groups.TryUpdate(session.Account.ID, group, MatchmakingService.Groups[session.Account.ID]) is false)
                throw new InvalidOperationException($@"Failed To Update Matchmaking Group For Account ID ""{session.Account.ID}""");
        }

        MatchmakingService.EnterGroup(session.Account.ID);

        await group.LoadMemberStatistics(merrick);

        group.MulticastUpdate(session.Account.ID, ChatProtocol.TMMUpdateType.TMM_CREATE_GROUP);

        return group;
    }

    public MatchmakingGroup Invite(ClientChatSession session, MerrickContext merrick, string receiverAccountName)
    {
        // The Inviter Gets No Answer When The Receiver Is Not Online, Because The Game Client Would Leave Its Own Group On The Failure Reply, And Shows The Player No Other Reply
        if (Context.ClientChatSessions.TryGetValue(receiverAccountName, out ClientChatSession? inviteReceiverSession) is false)
        {
            Log.Debug(@"Account ""{InviterAccountName}"" Invited Account ""{ReceiverAccountName}"", Which Is Not Online", session.Account.Name, receiverAccountName);

            return this;
        }

        ChatBuffer invite = new ();

        invite.WriteCommand(ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_INVITE);
        invite.WriteString(session.Account.Name);                                                     // Invite Issuer Name
        invite.WriteInt32(session.Account.ID);                                                        // Invite Issuer ID
        invite.WriteInt8(Convert.ToByte(ChatProtocol.ChatClientStatus.CHAT_CLIENT_STATUS_CONNECTED)); // Invite Issuer Status
        invite.WriteInt8(session.Account.GetChatClientFlags());                                       // Invite Issuer Chat Flags
        invite.WriteString(session.Account.NameColourNoPrefixCode);                                   // Invite Issuer Chat Name Colour
        invite.WriteString(session.Account.IconNoPrefixCode);                                         // Invite Issuer Icon
        invite.WriteInt32(session.Account.AscensionLevel);                                            // Invite Issuer Ascension Level
        invite.WriteString(Information.MapName);                                                      // Map Name
        invite.WriteInt8(Convert.ToByte(Information.GameType));                                       // Game Type
        invite.WriteString(string.Join('|', Information.GameModes));                                  // Game Modes
        invite.WriteString(string.Join('|', Information.GameRegions));                                // Game Regions

        inviteReceiverSession.Send(invite);

        ChatBuffer broadcast = new ();

        Account inviteReceiver = merrick.Accounts.Include(account => account.Clan)
            .Single(account => account.Name.Equals(receiverAccountName));

        broadcast.WriteCommand(ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_INVITE_BROADCAST);
        broadcast.WriteString(inviteReceiver.NameWithClanTag);  // Invite Receiver Name
        broadcast.WriteString(session.Account.NameWithClanTag); // Invite Issuer Name

        foreach (MatchmakingGroupMember member in Members)
            member.Session.Send(broadcast);

        return this;
    }

    /// <summary>
    ///     Adds the player to the group, or tells the player why the group cannot be joined at the moment, which takes the player out of their previous group either way.
    /// </summary>
    public async Task<MatchmakingGroup> Join(ClientChatSession session, MerrickContext merrick)
    {
        MatchmakingGroup? previousGroup = MatchmakingService.GetMatchmakingGroup(session.Account.ID);

        // A Member Is Never Refused Its Own Group, Because The Game Client Would Leave The Group On The Refusal
        if (previousGroup == this)
        {
            Log.Warning(@"Player ""{AccountName}"" Tried To Join A Matchmaking Group They Are Already In", session.Account.Name);

            return this;
        }

        if (JoinRefusal is { } refusal)
        {
            RefuseJoin(session, refusal);

            return this;
        }

        MatchmakingGroupMember newMember = new (session)
        {
            Slot = Convert.ToByte(Members.Count + 1),
            IsLeader = false,
            IsReady = true,
            IsInGame = false,
            IsEligibleForMatchmaking = true,
            LoadingPercent = 0,
            HasGameModeAccess = true,
            GameModeAccess = string.Empty
        };

        // The Statistics Are Loaded Before The Player Leaves Their Previous Group And Joins This One, So That A Failure Changes Neither Group, And This Group Is Checked, Changed, And Updated In One Step
        await LoadMemberStatistics(merrick, [.. Members, newMember]);

        previousGroup?.RemoveMember(session.Account.ID, notifyRemovedMember: false);

        if (TryAddMember(newMember) is { } lateRefusal)
            RefuseJoin(session, lateRefusal);

        else MatchmakingService.EnterGroup(session.Account.ID);

        return this;
    }

    /// <summary>
    ///     Adds the member and sends the group to every member, unless the group cannot be joined any more or the player's chat session has ended, and returns why it cannot.
    ///     The leader starts a search under the same lock, so a player either joins before the search and loads with the group, or is refused, and the order to load, which names no map, always follows the update which does.
    /// </summary>
    private ChatProtocol.TMMFailedToJoinReason? TryAddMember(MatchmakingGroupMember newMember)
    {
        lock (MembershipLock)
        {
            if (JoinRefusal is { } refusal)
                return refusal;

            newMember.Slot = Convert.ToByte(Members.Count + 1);
            newMember.GameModeAccess = Leader.GameModeAccess;

            List<MatchmakingGroupMember> previousMembers = Members;

            // The List Is Replaced, As A Removal Replaces It, So That A Reader Outside The Membership Lock, Such As The Start Of A Match, Never Enumerates A List Which Changes Under It
            Members = [.. Members, newMember];

            // A Login Which Takes The Account Over Cleans This Session Up While The Player's Statistics Are Loaded, And A Member Without A Connection Would Keep The Group On Its Loading Screens
            // The Cleanup Looks For The Player's Group Without The Membership Lock, So It Is Asked About Only Once It Can Find The Player Here
            if (newMember.Session.CleanupHasBegun)
            {
                Members = previousMembers;

                return ChatProtocol.TMMFailedToJoinReason.TMMFTJR_BUSY;
            }

            AddToChatChannel(newMember);

            MulticastUpdate(newMember.Account.ID, ChatProtocol.TMMUpdateType.TMM_PLAYER_JOINED_GROUP);

            return null;
        }
    }

    /// <summary>
    ///     Tells the player why they cannot join the group.
    ///     The game client leaves its group on this reply without telling the chat server ("CChatManager::HandleTMMJoinFailed"), so the player is removed from their previous group first, without a group update, which would make the game client leave again.
    /// </summary>
    public static void RefuseJoin(ClientChatSession session, ChatProtocol.TMMFailedToJoinReason reason)
    {
        // A Session Which Has Ended Has No Game Client To Tell, And The Group Which Its Account Is In By Now Can Only Be That Of Its Next Session
        if (session.CleanupHasBegun)
            return;

        MatchmakingService.GetMatchmakingGroup(session.Account.ID)?.RemoveMember(session.Account.ID, notifyRemovedMember: false);

        ChatBuffer failure = new ();

        failure.WriteCommand(ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_FAILED_TO_JOIN);
        failure.WriteInt8(Convert.ToByte(reason)); // Failure Reason

        session.Send(failure);
    }

    /// <summary>
    ///     Adds a new member to the group's chat channel, which is created when the second member joins.
    /// </summary>
    private void AddToChatChannel(MatchmakingGroupMember newMember)
    {
        // Create The Group Chat Channel When The Second Member Joins
        // For Subsequent Members, The Channel Already Exists And They Are Simply Added To It
        if (ChatChannel is null)
        {
            ChatChannel = ChatChannel.GetOrCreateGroupChannel(GUID.GetDeterministicInt32Hash());

            // Add All Existing Members To The Newly-Created Channel
            foreach (MatchmakingGroupMember existingMember in Members)
            {
                if (ChatChannel.Members.ContainsKey(existingMember.Account.Name) is false)
                {
                    ChatChannelMember existingChannelMember = new (existingMember.Session, ChatChannel);
                    ChatChannel.Members.TryAdd(existingMember.Account.Name, existingChannelMember);
                    existingMember.Session.CurrentChannels.Add(ChatChannel.ID);
                }
            }
        }

        else if (ChatChannel.Members.ContainsKey(newMember.Account.Name) is false)
        {
            ChatChannelMember channelMember = new (newMember.Session, ChatChannel);
            ChatChannel.Members.TryAdd(newMember.Account.Name, channelMember);
            newMember.Session.CurrentChannels.Add(ChatChannel.ID);
        }
    }

    public async Task<MatchmakingGroup> SendLoadingStatusUpdate(ClientChatSession session, byte loadingPercent, MerrickContext merrick, MatchLockService matchLockService)
    {
        MatchmakingGroupMember groupMember = Members.Single(member => member.Account.ID == session.Account.ID);

        groupMember.LoadingPercent = loadingPercent;

        // The Update Is Sent Before The Queue Starts, Because A Refused Queue May Send A Solo Player Back, Whose Game Client Then Leaves Its Group, Or Empty The Group, And No Group Update May Follow Either
        MulticastUpdate(session.Account.ID, ChatProtocol.TMMUpdateType.TMM_PARTIAL_GROUP_UPDATE);

        // Check If All Members Have Reached 100% Loading
        bool allMembersAreFullyLoaded = Members.All(member => member.LoadingPercent is 100);

        if (allMembersAreFullyLoaded)
        {
            await JoinQueue(merrick, matchLockService);
        }

        return this;
    }

    /// <summary>
    ///     Starts the group's search when its leader clicks Play, by readying the group and ordering every member's game client to load, unless the group may not search.
    ///     The group is checked before anything loads, because the order to load would take a member out of a game, and because a game client which is loading ignores a send-back to its match.
    /// </summary>
    /// <param name="session">The chat session of the player who reports being ready.</param>
    /// <param name="matchType">The game type which the leader has chosen.</param>
    /// <param name="matchLockService">The service which refuses the search while a member is locked to a match in progress.</param>
    public async Task<MatchmakingGroup> SendPlayerReadinessStatusUpdate(ClientChatSession session, ChatProtocol.TMMGameType matchType, MatchLockService matchLockService)
    {
        // Non-Leader Group Members Are Implicitly Ready (By Means Of Joining The Group In A Ready State) And Do Not Need To Emit Readiness Status Updates
        // They Are Also Not Permitted To Change The Group's Game Type
        if (Members.Single(member => member.Account.ID == session.Account.ID).IsLeader is false)
            return this;

        // A Queued Group Has Loaded Already, And A Refusal Would Unready It While It Stays In The Queue
        if (IsQueued)
        {
            Log.Debug(@"Ignoring The Readiness Of Group GUID ""{GroupGUID}"" Because It Is Already Queued", GUID);

            return this;
        }

        // A Game Client Which Is Loading Ignores The Send To Its Match, So A Group Which Is About To Be Sent To One Must Not Start To Load
        if (MatchedUp)
        {
            RefuseSearch([MatchAboutToStartMessage], whileLoading: false);

            return this;
        }

        if (await IsRefusedSearch(matchLockService, whileLoading: false))
            return this;

        // A Join Changes The Members Under The Same Lock, So That Every Member Of A Group Which Starts To Load Is Ordered To
        lock (MembershipLock)
        {
            // The Group Can Change While Its Members Are Checked, So The Player Is Read Again, And Only Starts The Search While Still Leading The Group
            if (Members.SingleOrDefault(member => member.Account.ID == session.Account.ID) is not { IsLeader: true } leader)
                return this;

            // Another Member's Request Can Have Queued The Group In The Meantime, And The Broker Can Have Matched It, So The Group Is Only Ordered To Load While Neither Can Happen
            lock (QueueStateLock)
            {
                if (IsQueued || MatchedUp)
                {
                    Log.Debug(@"Ignoring The Readiness Of Group GUID ""{GroupGUID}"" Because It Was Queued While Its Members Were Checked", GUID);

                    return this;
                }

                ReadyAndLoadMembers(leader, matchType);
            }
        }

        return this;
    }

    /// <summary>
    ///     Readies every member, and orders every member's game client to load.
    /// </summary>
    private void ReadyAndLoadMembers(MatchmakingGroupMember leader, ChatProtocol.TMMGameType matchType)
    {
        Information.GameType = matchType;

        if (leader.IsReady is false)
        {
            foreach (MatchmakingGroupMember member in Members)
            {
                if (member.IsReady is false)
                {
                    if (member.IsLeader is false)
                        Log.Error(@"[BUG] Non-Leader Group Member ""{AccountName}"" With ID ""{AccountID}"" Was Not Ready", member.Account.Name, member.Account.ID);

                    // All Matchmaking Group Members Need To Be Ready For The Queue To Start
                    member.IsReady = true;
                }
            }

            MulticastUpdate(leader.Account.ID, ChatProtocol.TMMUpdateType.TMM_PARTIAL_GROUP_UPDATE);
        }

        if (Members.All(member => member.IsReady))
        {
            ChatBuffer load = new ();

            load.WriteCommand(ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_START_LOADING);

            foreach (MatchmakingGroupMember member in Members)
                member.Session.Send(load);
        }
    }

    /// <summary>
    ///     Decides whether the group may not search for a match, which is while a member is locked to a match in progress or is in a game, and tells the members why.
    ///     A refusal also releases the members' loading screens, so nothing but the notices may follow it.
    /// </summary>
    private async Task<bool> IsRefusedSearch(MatchLockService matchLockService, bool whileLoading)
        => await matchLockService.EnforceForGroup(this) || RefuseSearchWhileMemberIsInGame(whileLoading);

    /// <summary>
    ///     Refuses the group's search while a member's game client reports being in a game, whatever the kind of game, and returns whether it refused.
    ///     Every member is told who is in a game, the member in the game included, whose game client the group update and the notice leave in its game.
    /// </summary>
    private bool RefuseSearchWhileMemberIsInGame(bool whileLoading)
    {
        List<string> messages = [.. Members.Where(member => member.Session.ReportedJoiningGame).Select(member => MemberInGameMessage(member.Account.NameWithClanTag))];

        if (messages.Count is 0)
            return false;

        RefuseSearch(messages, whileLoading);

        return true;
    }

    /// <summary>
    ///     Refuses the group's search, by releasing the members' loading screens and then telling every member why, in one notice for each message.
    ///     Nothing is sent when another request has queued the group already, because players who finish loading at the same moment each request the queue.
    ///     A refusal <paramref name="whileLoading"/> sends nothing either when another request has refused the group already.
    /// </summary>
    private void RefuseSearch(IReadOnlyList<string> messages, bool whileLoading)
    {
        if (ReleaseLoadingScreens(onlyWhileReady: whileLoading) is false)
            return;

        List<MatchmakingGroupMember> members = [.. Members];

        foreach (string message in messages)
        {
            Log.Information(@"Refusing The Search Of Matchmaking Group GUID ""{GroupGUID}"": {Reason}", GUID, message);

            foreach (MatchmakingGroupMember member in members)
                member.Session.SendNotice(MessageSenderName, message);
        }
    }

    /// <summary>
    ///     Stops the search of a group which is loading when one of its members joins a game, because a game client which is in a game never loads, so the other members would wait for it on their loading screens without end.
    ///     A member can do so when its game client was still connecting to the game as the search started, which nothing had reported yet.
    ///     A group which is not loading is left alone, as a matched group is when its members join their match, because the broker unreadies it once it is matched.
    /// </summary>
    public void StopLoadingWhileMemberIsInGame()
    {
        RefuseSearchWhileMemberIsInGame(whileLoading: true);
    }

    /// <summary>
    ///     Takes a party out of the queue when one of its members is sent to another match, because a match which is found for the party would wait for that member in vain, and tells every member why, as a refused search does.
    ///     A player who is alone in the group needs none of this, because the game client deletes the group when it acts on the send, and the group is removed with it.
    /// </summary>
    public void StopQueueingWithoutMember(int accountID)
    {
        if (Members is not { Count: > 1 } members || members.SingleOrDefault(member => member.Account.ID == accountID) is not { } sentMember)
            return;

        if (LeaveQueue())
            RefuseSearch([MemberInGameMessage(sentMember.Account.NameWithClanTag)], whileLoading: false);
    }

    /// <summary>
    ///     Unreadies the group and sends its state to every member, or only to the members which <paramref name="isRecipient"/> accepts when it is given, and returns whether it did.
    ///     The game client shows its matchmaking loading screen while every member is ready and the group is not in the queue ("CChatManager::UpdateReadyStatus"), so this is what hides it.
    ///     A group which is in the queue is left alone, because its members show the queue, and so is an unready group when <paramref name="onlyWhileReady"/> is given, because it has been released already.
    ///     A group which is not registered any more is left alone too, because its player's game client has deleted it, and the update would put the game client back into it.
    /// </summary>
    public bool ReleaseLoadingScreens(Func<MatchmakingGroupMember, bool>? isRecipient = null, bool onlyWhileReady = false)
    {
        // A Removal Changes The Members Under The Same Lock, So The Group Cannot Empty While It Is Being Sent
        lock (MembershipLock)
        {
            if (IsRegistered is false)
                return false;

            // The Group Is Queued Under The Same Lock, So That It Is Either Released Or Queued, But Never Queued Unready
            lock (QueueStateLock)
            {
                if (IsQueued || (onlyWhileReady && Members.All(member => member.IsReady) is false))
                    return false;

                UnloadAndUnreadyMembers();
            }

            MulticastUpdate(Leader.Account.ID, ChatProtocol.TMMUpdateType.TMM_FULL_GROUP_UPDATE, isRecipient: isRecipient);

            return true;
        }
    }

    /// <summary>
    ///     Applies a match-option change from the group leader (game type, map, game modes, regions, ranked status, match fidelity, and bot-match options) and broadcasts the updated group state to all members.
    ///     A change to the match fidelity slider arrives with the <see cref="FidelityOnlyUpdateSentinel"/> game type, in which case only the fidelity value is applied.
    /// </summary>
    public void UpdateGameOptions(ChatProtocol.TMMGameType gameType, string mapName, string[] gameModes, string[] gameRegions, bool ranked, byte matchFidelity, byte botDifficulty, bool randomizeBots)
    {
        if ((byte)gameType is FidelityOnlyUpdateSentinel)
        {
            Information.MatchFidelity = matchFidelity;

            MulticastUpdate(Leader.Account.ID, ChatProtocol.TMMUpdateType.TMM_PARTIAL_GROUP_UPDATE);

            return;
        }

        Information.GameType = gameType;
        Information.MapName = mapName;
        Information.GameModes = gameModes;
        Information.GameRegions = gameRegions;
        Information.Ranked = ranked;
        Information.MatchFidelity = matchFidelity;
        Information.BotDifficulty = botDifficulty;
        Information.RandomizeBots = randomizeBots;

        // Keep Each Member's Game Mode Access Consistent With The New Game Mode Count (Defaulting To Full Access, As At Group Creation)
        string gameModeAccess = string.Join('|', gameModes.Select(mode => "true"));

        foreach (MatchmakingGroupMember member in Members)
            member.GameModeAccess = gameModeAccess;

        MulticastUpdate(Leader.Account.ID, ChatProtocol.TMMUpdateType.TMM_PARTIAL_GROUP_UPDATE);
    }

    /// <summary>
    ///     Applies a group-type change from the group leader (for example switching between a player-versus-player group and a co-operative bot-match group) and broadcasts the updated group state to all members.
    /// </summary>
    public void ChangeGroupType(ChatProtocol.TMMType groupType)
    {
        Information.GroupType = groupType;

        MulticastUpdate(Leader.Account.ID, ChatProtocol.TMMUpdateType.TMM_PARTIAL_GROUP_UPDATE);
    }

    /// <summary>
    ///     Sets the bot occupying the given team slot and broadcasts the change to all group members.
    /// </summary>
    /// <param name="team">The team the slot belongs to: 1 for the ally team, 2 for the enemy team.</param>
    /// <param name="slot">The team slot index (0 to 4).</param>
    /// <param name="botName">The bot definition name (for example "ChronosBot").</param>
    public void UpdateBot(byte team, byte slot, string botName)
    {
        if (slot > 4 /* Slot 5, The Last 0-Indexed Slot */)
        {
            Log.Error(@"[BUG] A Bot Update Has Occurred For Out-Of-Range Slot {Slot} In Matchmaking Group GUID ""{GroupGUID}""", slot, GUID);

            return;
        }

        switch (team)
        {
            case 1:
            {
                AllyBots[slot] = botName;
                    
                break;
            }

            case 2:
            {
                EnemyBots[slot] = botName;
                    
                break;
            }

            default:
            {
                Log.Warning(@"Ignoring Bot Update For Unknown Team {Team} In Matchmaking Group GUID ""{GroupGUID}""", team, GUID);

                return;
            }
        }

        ChatBuffer update = new ();

        update.WriteCommand(ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_BOT_GROUP_UPDATE);
        update.WriteInt8(team);      // Team (1 = Ally, 2 = Enemy)
        update.WriteInt8(slot);      // Team Slot (0 To 4)
        update.WriteString(botName); // Bot Definition Name

        foreach (MatchmakingGroupMember member in Members)
            member.Session.Send(update);
    }

    /// <summary>
    ///     Loads each member's rating and match count from the database for the currently-selected game type, and their medals and leaderboard positions of the normal and the casual season, which do not depend on it.
    ///     A member without a statistics row for a given type falls back to the default values of a fresh account.
    /// </summary>
    public async Task LoadMemberStatistics(MerrickContext merrick)
        => await LoadMemberStatistics(merrick, Members);

    private async Task LoadMemberStatistics(MerrickContext merrick, IReadOnlyList<MatchmakingGroupMember> members)
    {
        List<int> accountIDs = [.. members.Select(member => member.Account.ID)];

        List<AccountStatistics> statistics = await merrick.AccountStatistics
            .Where(accountStatistics => accountIDs.Contains(accountStatistics.AccountID)).ToListAsync();

        AccountStatisticsType statisticsType = Information.StatisticsType;

        foreach (MatchmakingGroupMember member in members)
        {
            List<AccountStatistics> memberStatistics = [.. statistics.Where(accountStatistics => accountStatistics.AccountID == member.Account.ID)];

            AccountStatistics? gameTypeStatistics = memberStatistics.SingleOrDefault(accountStatistics => accountStatistics.Type == statisticsType);
            AccountStatistics? normalSeasonStatistics = memberStatistics.SingleOrDefault(accountStatistics => accountStatistics.Type == AccountStatisticsType.Matchmaking);
            AccountStatistics? casualSeasonStatistics = memberStatistics.SingleOrDefault(accountStatistics => accountStatistics.Type == AccountStatisticsType.MatchmakingCasual);

            if (normalSeasonStatistics is null)
                Log.Error("[BUG] No {StatisticsType} Statistics Found For Account ID {AccountID}", AccountStatisticsType.Matchmaking, member.Account.ID);

            if (casualSeasonStatistics is null)
                Log.Error("[BUG] No {StatisticsType} Statistics Found For Account ID {AccountID}", AccountStatisticsType.MatchmakingCasual, member.Account.ID);

            member.TMR = gameTypeStatistics?.SkillRating ?? 1500.0;
            member.GameTypeMatchCount = gameTypeStatistics?.MatchesPlayed ?? 0;
            member.NormalMedal = normalSeasonStatistics?.CurrentMedal() ?? Rank.NO_MEDAL;
            member.CasualMedal = casualSeasonStatistics?.CurrentMedal() ?? Rank.NO_MEDAL;
            member.NormalLeaderboardPosition = normalSeasonStatistics is null ? null : await merrick.GetLeaderboardPosition(normalSeasonStatistics, CancellationToken.None);
            member.CasualLeaderboardPosition = casualSeasonStatistics is null ? null : await merrick.GetLeaderboardPosition(casualSeasonStatistics, CancellationToken.None);
        }
    }

    /// <summary>
    ///     Attempts to join the matchmaking queue.
    ///     Validates that no member is locked to a match in progress or is in a game, and that all members are ready and fully loaded (100%), before joining.
    /// </summary>
    /// <param name="merrick">The database context from which the members' statistics are loaded.</param>
    /// <param name="matchLockService">The service which refuses the queue while a member is locked to a match in progress.</param>
    public async Task JoinQueue(MerrickContext merrick, MatchLockService matchLockService)
    {
        // Prevent Double-Queuing (The Explicit Queue Join And The Loading-Status Auto-Join Can Legitimately Race)
        if (QueueStartTime is not null)
        {
            Log.Debug(@"Ignoring Queue Join For Group GUID ""{GroupGUID}"" Because It Is Already Queued", GUID);

            return;
        }

        // A Group With A Locked Member Is Refused Before Anything Else Is Validated Or Changed, So That Every Attempt To Queue Sends Its Locked Members Back, Ready Or Not
        // The Same Check Already Preceded The Loading, But A Lock Or A Game Can Begin While The Group Loads
        if (await IsRefusedSearch(matchLockService, whileLoading: true))
            return;

        // Validate That All Members Are Ready And Loaded Before Joining Queue
        if (IsReadyAndLoaded is false)
        {
            Log.Debug(@"Ignoring Queue Join For Group GUID ""{GroupGUID}"" Because Not All Members Are Ready And Fully Loaded", GUID);

            return;
        }

        // Refresh Each Member's Rating And Match Counts For The Selected Game Type, So That Matching And The Disparity Validation Use Current Values
        await LoadMemberStatistics(merrick);

        // Validate MMR Disparity Within Group (Prevents Boosting/Smurfing)
        // If The Highest-Rated Player Is Too Far Above The Average Of The Rest, Reject
        if (Members.Count > 1 && HasExcessiveTMRDisparity())
        {
            RefuseSearch([ExcessiveRatingDisparityMessage], whileLoading: true);

            return;
        }

        // TODO: Validate Regional Restrictions (Turkey Region Requires GarenaID)
        // TODO: Validate Game Mode Restrictions (Lock Pick Only For 5-Person Groups)
        // TODO: Validate Disabled Game Modes
        // TODO: Update Group Statistics And Cache Information

        // Set Group As Queued (Re-Checked Under The Queue-State Lock, As The Explicit Queue Join And The Loading-Status Auto-Join Can Race, And The Other Request Can Have Queued The Group Or Refused It)
        // The Membership Lock Keeps The Members From Changing While The Group Is Being Sent
        lock (MembershipLock)
        {
            lock (QueueStateLock)
            {
                if (QueueStartTime is not null || MatchedUp || IsReadyAndLoaded is false)
                    return;

                // A Match Which The Group Played Before Can Still Be Running, And Its End Must Not Touch The Group Any More
                AssignedMatchGUID = null;
                AssignedTeamGUID = null;
                AssignedLeaderAccountID = null;

                foreach (MatchmakingGroupMember member in Members)
                    member.IsInGame = false;

                // A Member's Medal Can Have Changed Since The Last Full Group Update, Such As In The Match Which The Group Has Just Played, And Only A Full Group Update Carries The Medals
                if (IsRegistered)
                    MulticastUpdate(Leader.Account.ID, ChatProtocol.TMMUpdateType.TMM_FULL_GROUP_UPDATE);

                // The Broker Looks For Queued Groups Without The Lock, So The Group Is Only Queued Once Everything Else Is Settled
                QueueStartTime = DateTimeOffset.UtcNow;
            }
        }

        // Broadcast Queue Join To All Group Members
        ChatBuffer joinQueueBroadcast = new ();

        joinQueueBroadcast.WriteCommand(ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_JOIN_QUEUE);

        foreach (MatchmakingGroupMember member in Members)
            member.Session.Send(joinQueueBroadcast);

        // Broadcast Queue Update With Average Queue Time
        ChatBuffer queueUpdateBroadcast = new ();

        queueUpdateBroadcast.WriteCommand(ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_QUEUE_UPDATE);
        queueUpdateBroadcast.WriteInt8(Convert.ToByte(ChatProtocol.TMMUpdateType.TMM_GROUP_QUEUE_UPDATE));

        QueueType partition = MatchmakingService.GetQueueTypePartition(Information.GroupType, Information.GameType);

        int estimatedQueueDurationSeconds = MatchmakingService.GetEstimatedQueueDurationSeconds(partition);

        queueUpdateBroadcast.WriteInt32(estimatedQueueDurationSeconds);

        foreach (MatchmakingGroupMember member in Members)
            member.Session.Send(queueUpdateBroadcast);

        // Broadcast Queue Join To Terminal
        Terminal.Broadcast(@$"{Members.Count} Player(s) Joined The Matchmaking Queue For Region(s) ""{string.Join('|', Information.GameRegions)}""", Terminal.UsersInQueuePerRegion());

        Log.Debug(@"Group GUID ""{GroupGUID}"" Joined Queue With {MemberCount} Member(s)", GUID, Members.Count);
    }

    /// <summary>
    ///     Resets the readiness and loading state of every member, mirroring the original chat server's behaviour whenever a group leaves the queue (which includes when it is matched into a game).
    ///     The leader is set to not ready and non-leader members are set to ready, so that group readiness is determined solely by the leader, and every member's loading progress is reset to zero.
    /// </summary>
    public void UnloadAndUnreadyMembers()
    {
        foreach (MatchmakingGroupMember member in Members)
        {
            member.IsReady = member.IsLeader is false;
            member.LoadingPercent = 0;
        }
    }

    /// <summary>
    ///     Sends a group update about the emitting member to every member of the group, or to every member but the emitting one when <paramref name="notifyEmitter"/> is <see langword="false"/>, and only to the members which <paramref name="isRecipient"/> accepts when it is given.
    /// </summary>
    public void MulticastUpdate(int emitterAccountID, ChatProtocol.TMMUpdateType updateType, bool notifyEmitter = true, Func<MatchmakingGroupMember, bool>? isRecipient = null)
    {
        // A Player Who Is Leaving Hears That They Have Left Under The Same Lock, After Which No Update May Reach Them, Because The Game Client Would Show The Group Again
        lock (MembershipLock)
        {
            // The List Is Read Once, Because The Game Client Disconnects If The Group's Size Differs From The Entries Which Follow It
            List<MatchmakingGroupMember> members = Members;

            // The Last Member Can Have Left Since The Caller Found The Group, While A Group Which Has Members But No Leader Is A Fault, Which "Leader" Reports
            if (members.Count is 0)
                return;

            ChatBuffer update = BeginUpdate(emitterAccountID, updateType, members.Count, AverageTMR, Leader.Account.ID);

            bool fullGroupUpdate = updateType switch
            {
                ChatProtocol.TMMUpdateType.TMM_CREATE_GROUP             => true,
                ChatProtocol.TMMUpdateType.TMM_FULL_GROUP_UPDATE        => true,
                ChatProtocol.TMMUpdateType.TMM_PLAYER_JOINED_GROUP      => true,
                ChatProtocol.TMMUpdateType.TMM_PLAYER_LEFT_GROUP        => true,
                ChatProtocol.TMMUpdateType.TMM_PLAYER_KICKED_FROM_GROUP => true,
                _                                                       => false
            };

            foreach (MatchmakingGroupMember member in members)
            {
                if (fullGroupUpdate)
                {
                    update.WriteInt32(member.Account.ID);                                    // Account ID
                    update.WriteString(member.Account.NameWithClanTag);                      // Account Name
                    update.WriteInt8(member.Slot);                                           // Group Slot
                    update.WriteInt32((int) member.NormalMedal);                             // Normal Rank Level (Campaign Level / Medal)
                    update.WriteInt32((int) member.CasualMedal);                             // Casual Rank Level (Campaign Level / Medal)
                    update.WriteInt32(member.NormalLeaderboardPosition ?? -1);               // Normal Ranking Global Leaderboard Index (-1 = Unranked, 1 = Highest Ranked Player)
                    update.WriteInt32(member.CasualLeaderboardPosition ?? -1);               // Casual Ranking Global Leaderboard Index (-1 = Unranked, 1 = Highest Ranked Player)
                    update.WriteBool(member.IsEligibleForMatchmaking);                       // Eligible For Campaign

                    // Rating: Use -1 To Hide For Unranked, Otherwise Show Real Rating
                    short displayRating = Information.Ranked
                        ? Convert.ToInt16(Math.Clamp(member.TMR, 0, short.MaxValue))
                        : (short)-1;
                    update.WriteInt16(displayRating);                                        // Rating
                }

                update.WriteInt8(member.LoadingPercent);                                     // Loading Percent (0 to 100)
                update.WriteBool(member.IsReady);                                            // Ready Status
                update.WriteBool(member.IsInGame);                                           // In-Game Status

                if (fullGroupUpdate)
                {
                    update.WriteBool(member.IsEligibleForMatchmaking);                       // Eligible For Matchmaking
                    update.WriteString(member.Account.NameColourNoPrefixCode);               // Chat Name Colour
                    update.WriteString(member.Account.IconNoPrefixCode);                     // Account Icon
                    update.WriteString(member.Country);                                      // Country
                    update.WriteBool(member.HasGameModeAccess);                              // Game Mode Access Bool
                    update.WriteString(member.GameModeAccess);                               // Game Mode Access String
                }
            }

            if (fullGroupUpdate)
            {
                long sharedBufferLength = update.Size;

                foreach (MatchmakingGroupMember recipient in members)
                {
                    if (notifyEmitter is false && recipient.Account.ID == emitterAccountID)
                        continue;

                    if (isRecipient is not null && isRecipient(recipient) is false)
                        continue;

                    update.Resize(sharedBufferLength);

                    foreach (MatchmakingGroupMember member in members)
                    {
                        bool isFriend = recipient.Session.IsFriendOrClanMember(member.Session);

                        update.WriteBool(isFriend);
                    }

                    recipient.Session.Send(update);
                }
            }

            else
            {
                foreach (MatchmakingGroupMember member in members)
                {
                    if (notifyEmitter is false && member.Account.ID == emitterAccountID)
                        continue;

                    if (isRecipient is not null && isRecipient(member) is false)
                        continue;

                    member.Session.Send(update);
                }
            }
        }
    }

    /// <summary>
    ///     Tells a player who has asked to leave that they are in no group any more, as the last update which they are sent about it.
    ///     The game client leaves its group before it asks, but every update which it was sent before the request arrived puts it back into the group ("CChatManager::HandleTMMPlayerUpdates"), so without this the player would keep a group which does not exist.
    ///     The update lists no members and names no leader, because the game client reports the group as disbanded when the player who left is named as its leader.
    /// </summary>
    private void ConfirmLeave(MatchmakingGroupMember formerMember)
        => formerMember.Session.Send(BeginUpdate(formerMember.Account.ID, ChatProtocol.TMMUpdateType.TMM_PLAYER_LEFT_GROUP, memberCount: 0, averageTMR: 0, leaderAccountID: -1));

    /// <summary>
    ///     Begins a group update with everything which it says about the group as a whole, which the entries of its members follow.
    /// </summary>
    private ChatBuffer BeginUpdate(int emitterAccountID, ChatProtocol.TMMUpdateType updateType, int memberCount, double averageTMR, int leaderAccountID)
    {
        ChatBuffer update = new ();

        update.WriteCommand(ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_UPDATE);

        update.WriteInt8(Convert.ToByte(updateType));                                  // Group Update Type
        update.WriteInt32(emitterAccountID);                                           // Account ID
        update.WriteInt8(Convert.ToByte(memberCount));                                 // Group Size
        update.WriteInt16(Convert.ToInt16(Math.Clamp(averageTMR, 0, short.MaxValue))); // Average Group Rating (Calculated)
        update.WriteInt32(leaderAccountID);                                            // Leader Account ID (-1 = No Leader)
        update.WriteInt8(Convert.ToByte(Information.ArrangedMatchType));               // Arranged Match Type (From Information)
        update.WriteInt8(Convert.ToByte(Information.GameType));                        // Game Type
        update.WriteString(Information.MapName);                                       // Map Name
        update.WriteString(string.Join('|', Information.GameModes));                   // Game Modes
        update.WriteString(string.Join('|', Information.GameRegions));                 // Game Regions
        update.WriteBool(Information.Ranked);                                          // Ranked
        update.WriteInt8(Information.MatchFidelity);                                   // Match Fidelity
        update.WriteInt8(Information.BotDifficulty);                                   // Bot Difficulty
        update.WriteBool(Information.RandomizeBots);                                   // Randomize Bots
        update.WriteString(string.Empty);                                              // Country Restrictions
        update.WriteString(string.Empty);                                              // Player Invitation Responses (Unused/Legacy)
        update.WriteInt8(Information.TeamSize);                                        // Team Size (e.g. 5 For Forests Of Caldavar, 3 For Grimm's Crossing)
        update.WriteInt8(Convert.ToByte(Information.GroupType));                       // Group Type

        return update;
    }

    /// <summary>
    ///     Removes a member from the matchmaking group.
    ///     If the leader leaves and other members remain, leadership transfers to the member with the lowest slot index.
    ///     If the leader leaves and no other members remain, or if the last member leaves, the group is disbanded.
    ///     A member whose game client has already left the group is sent no update about its removal, which would make its game client leave the group again, while the remaining members are updated as for any other removal.
    /// </summary>
    public void RemoveMember(int accountID, bool kick = false, bool notifyRemovedMember = true)
    {
        // Removals Are Serialised, Because The Refused Members Of A Queue Are Enforced Concurrently, So Two Of Them May Leave The Same Group At Once
        lock (MembershipLock)
        {
            MatchmakingGroupMember? memberToRemove = Members.SingleOrDefault(member => member.Account.ID == accountID);

            if (memberToRemove is null)
                return;

            bool memberToRemoveIsLeader = memberToRemove.IsLeader;

            // Broadcast Removal To All Members Before Removing
            ChatProtocol.TMMUpdateType updateType = kick
                ? ChatProtocol.TMMUpdateType.TMM_PLAYER_KICKED_FROM_GROUP
                : ChatProtocol.TMMUpdateType.TMM_PLAYER_LEFT_GROUP;

            // Send Partial Group Update Indicating Member Removal
            MulticastUpdate(accountID, updateType, notifyEmitter: notifyRemovedMember);

            // Remove Member From Group Chat Channel
            if (ChatChannel is not null)
            {
                ChatChannel.Members.TryRemove(memberToRemove.Account.Name, out _);

                memberToRemove.Session.CurrentChannels.Remove(ChatChannel.ID);
            }

            List<MatchmakingGroupMember> remainingMembers = [.. Members.Where(member => member.Account.ID != accountID)];

            // Leadership Is Transferred Before The List Is Replaced, So That A Reader Outside The Membership Lock Finds A Leader In Either List
            if (remainingMembers.MinBy(member => member.Slot) is { } nextLeader)
                nextLeader.IsLeader = true;

            // Remove Member From Group By Replacing The List, So That A Reader Outside The Membership Lock, Such As A Group Lookup, Never Enumerates A List Which Changes Under It
            Members = remainingMembers;

            // Dispose The Group Chat Channel When The Group Drops To One Or Fewer Members
            if (Members.Count <= 1 && ChatChannel is not null)
            {
                foreach (MatchmakingGroupMember remainingMember in Members)
                {
                    ChatChannel.Members.TryRemove(remainingMember.Account.Name, out _);

                    remainingMember.Session.CurrentChannels.Remove(ChatChannel.ID);
                }

                if (ChatChannel.Members.IsEmpty)
                {
                    Context.ChatChannels.TryRemove(ChatChannel.Name, out _);
                }

                ChatChannel = null;
            }

            // If Group Is Now Empty, Disband It
            if (Members.Count is 0)
            {
                // Remove The Leader's Entry From The Matchmaking Service (Groups Are Keyed By Leader ID)
                if (memberToRemoveIsLeader)
                {
                    MatchmakingService.Groups.TryRemove(accountID, out _);
                }

                DisbandGroup();

                return;
            }

            // Leave Queue If Queued (Queue Membership Changes Require Re-Queuing)
            if (IsQueued)
            {
                LeaveQueue(forced: true);
            }

            ReassignSlots();

            // If The Leader Left, Re-Key The Group Under The New Leader's ID
            if (memberToRemoveIsLeader)
            {
                MatchmakingService.Groups.TryRemove(accountID, out _);
                MatchmakingService.Groups.TryAdd(Leader.Account.ID, this);
            }

            // Reset All Members To Default Readiness State: Leader = Not Ready, Others = Ready
            // Non-Leader Members Should Always Be Ready So That Group Readiness Is Determined Solely By The Leader
            foreach (MatchmakingGroupMember member in Members)
                member.IsReady = member.IsLeader is false;

            // Send Full Group Update To Remaining Members
            MulticastUpdate(accountID, ChatProtocol.TMMUpdateType.TMM_FULL_GROUP_UPDATE);
        }
    }

    /// <summary>
    ///     Runs a send to a match for a member under <see cref="MembershipLock"/>, telling the send whether the member is the group's only member at that moment, which is what the game client judges when it acts on the send by deleting a solo group by itself ("CChatManager::MatchmakingConnect").
    ///     Every join and removal holds the membership lock while it changes the members and sends its group updates, so none of them, and no update about one, can fall between that judgement and the send.
    /// </summary>
    public void SendMemberToMatch(int accountID, Action<bool> send)
    {
        lock (MembershipLock)
        {
            send(Members is [MatchmakingGroupMember soleMember] && soleMember.Account.ID == accountID);
        }
    }

    /// <summary>
    ///     Removes a member without a group update, but only while it is still the group's only member, as the game client leaves a solo group by itself when it acts on a send to a match, and returns whether it removed the member.
    ///     A party is left as it is, because the game client keeps a party when it is sent to a match.
    /// </summary>
    public bool RemoveSoleMember(int accountID)
    {
        lock (MembershipLock)
        {
            if (Members is not [MatchmakingGroupMember soleMember] || soleMember.Account.ID != accountID)
                return false;

            // The Membership Lock Is Re-Entrant, So The Removal Takes It Again On The Same Thread Without Waiting
            RemoveMember(accountID, notifyRemovedMember: false);

            return true;
        }
    }

    /// <summary>
    ///     Removes a member whose game client asked to leave, and returns the GUID of the match which the member gives up with that, or <see langword="null"/> when they give none up.
    ///     The request is only taken for the member's own wish while the leader whom the group had when it was matched is in it, because the game clients of the other members send the same request by themselves once that leader has gone.
    ///     The group of a player who queued alone is not registered any more once its match is found, so there is nothing to remove the player from, and they only give the match up.
    /// </summary>
    internal Guid? Leave(int accountID)
    {
        // The Request Is Judged And Carried Out In One Step, So That The Leader Cannot Go In Between
        lock (MembershipLock)
        {
            Guid? givenUpMatchGUID = null;

            lock (QueueStateLock)
            {
                if (Members.Any(member => member.Account.ID == accountID) && Members.Any(member => member.Account.ID == AssignedLeaderAccountID))
                    givenUpMatchGUID = AssignedMatchGUID;
            }

            // The Membership Lock Is Re-Entrant, So The Removal Takes It Again On The Same Thread Without Waiting
            if (IsRegistered && Members.SingleOrDefault(member => member.Account.ID == accountID) is { } formerMember)
            {
                RemoveMember(accountID, notifyRemovedMember: false);

                ConfirmLeave(formerMember);
            }

            return givenUpMatchGUID;
        }
    }

    /// <summary>
    ///     Removes the specified member from the group and records the action as a kick.
    /// </summary>
    public void KickMember(int accountID) => RemoveMember(accountID, kick: true);

    /// <summary>
    ///     Removes the member at the specified team slot from the group and records the action as a kick.
    ///     Based on the original implementation which removes a player by team slot.
    /// </summary>
    public void KickMemberBySlot(byte teamSlot)
    {
        MatchmakingGroupMember? memberToKick = Members.SingleOrDefault(member => member.Slot == teamSlot);

        if (memberToKick is null)
        {
            Log.Warning(@"Attempted To Kick Non-Existent Slot {TeamSlot} From Matchmaking Group GUID ""{GroupGUID}""", teamSlot, GUID);

            return;
        }

        RemoveMember(memberToKick.Account.ID, kick: true);
    }

    /// <summary>
    ///     Reassigns team slots to all group members sequentially based on current member order.
    ///     Leader always receives slot 1, and subsequent members receive slots 2, 3, 4, and 5.
    /// </summary>
    private void ReassignSlots()
    {
        if (Members.Count == 0)
        {
            Log.Error(@"[BUG] Attempted To Reassign Slots In Empty Matchmaking Group GUID ""{GroupGUID}""", GUID);

            return;
        }

        Members = [.. Members.OrderBy(member => member.Slot)];

        foreach (MatchmakingGroupMember member in Members)
            member.Slot = Convert.ToByte(Members.IndexOf(member) + 1);
    }

    /// <summary>
    ///     Cleans up resources when disbanding the matchmaking group.
    ///     Called when the last member leaves. The groups registry entry is removed by the caller.
    /// </summary>
    private void DisbandGroup()
    {
        // Leave Queue If Queued
        if (IsQueued)
        {
            LeaveQueue(forced: true);
        }

        // Remove All Members From Group Chat Channel And Clean Up
        if (ChatChannel is not null)
        {
            foreach (MatchmakingGroupMember member in Members)
            {
                ChatChannel.Members.TryRemove(member.Account.Name, out _);

                member.Session.CurrentChannels.Remove(ChatChannel.ID);
            }

            // Remove The Chat Channel If Empty
            if (ChatChannel.Members.IsEmpty)
            {
                Context.ChatChannels.TryRemove(ChatChannel.Name, out _);
            }
        }
    }

    /// <summary>
    ///     Assigns the group to a match, and to a team of it, for whose start the group then waits.
    ///     Taking the queue-state lock orders the assignment after the whole of the group's queue join, which clears the match that the group played before.
    /// </summary>
    internal void AssignToMatch(Guid matchGUID, Guid teamGUID)
    {
        lock (QueueStateLock)
        {
            MatchedUp = true;
            AssignedMatchGUID = matchGUID;
            AssignedTeamGUID = teamGUID;

            // A Removal Can Be Under Way, Which Can Have Emptied The Group, And Which Takes It Out Of The Queue, So That It Is Not Given This Match
            AssignedLeaderAccountID = Members.FirstOrDefault(member => member.IsLeader)?.Account.ID;
        }
    }

    /// <summary>
    ///     Atomically confirms that this group is still queued with at least one member, as part of the broker's match commitment.
    ///     Taking the queue-state lock orders the confirmation against concurrent queue transitions, so a leave request is either observed before the commitment or refused after it.
    ///     Taking the membership lock first makes the confirmation wait for a removal which is under way, which changes the members before it takes the group out of the queue.
    /// </summary>
    internal bool TryClaimForMatch()
    {
        lock (MembershipLock)
        {
            lock (QueueStateLock)
            {
                return QueueStartTime is not null && Members.Count > 0;
            }
        }
    }

    /// <summary>
    ///     Sends every member to the given match, which has started, through <paramref name="send"/>, which is told whether the member is the group's only member, as <see cref="SendMemberToMatch"/> tells it.
    ///     The group no longer waits for the match after that, and may search again, unless it does not belong to that match any more.
    ///     The leader starts a search under the same lock, so the order to load never comes before the send, which a game client ignores while it loads.
    /// </summary>
    public void StartMatch(Guid matchGUID, Action<MatchmakingGroupMember, bool> send)
    {
        lock (MembershipLock)
        {
            lock (QueueStateLock)
            {
                if (AssignedMatchGUID == matchGUID)
                {
                    MatchedUp = false;
                    QueueStartTime = null;

                    foreach (MatchmakingGroupMember member in Members)
                        member.IsInGame = true;
                }
            }

            // The Membership Lock Is Re-Entrant, So Each Send Takes It Again On The Same Thread Without Waiting
            foreach (MatchmakingGroupMember member in Members)
                SendMemberToMatch(member.Account.ID, soleMember => send(member, soleMember));
        }
    }

    /// <summary>
    ///     Returns the group from the given match, which has ended, was abandoned, or was aborted, to a state in which it can queue again together, and shows its members the group which they have now.
    ///     A group which has queued again since does not belong to that match any more, and is left alone.
    ///     A group which is not registered any more has nobody whose game client still shows it.
    ///     When <paramref name="release"/> is given, it is run for every member who still waits for the match, before the group is shown, because the game client leaves its group on what it sends.
    ///     The player of a group which is not registered any more waits for the match until they are in another group.
    /// </summary>
    public void ReturnFromMatch(Guid matchGUID, Action<MatchmakingGroupMember>? release = null)
    {
        lock (MembershipLock)
        {
            lock (QueueStateLock)
            {
                if (AssignedMatchGUID != matchGUID)
                    return;

                MatchedUp = false;
                AssignedMatchGUID = null;
                AssignedTeamGUID = null;
                AssignedLeaderAccountID = null;

                foreach (MatchmakingGroupMember member in Members)
                    member.IsInGame = false;
            }

            if (release is not null)
            {
                foreach (MatchmakingGroupMember member in Members)
                    if (IsRegistered || MatchmakingService.GetMatchmakingGroup(member.Account.ID) is null)
                        release(member);
            }

            if (IsRegistered)
                MulticastUpdate(Leader.Account.ID, ChatProtocol.TMMUpdateType.TMM_FULL_GROUP_UPDATE);
        }
    }

    /// <summary>
    ///     Removes the group from the registry once its only member has a match, because the game client deletes a group in which it is alone by itself when it is sent to one, unless another group of the player has taken its place.
    /// </summary>
    internal void Unregister()
        => MatchmakingService.Groups.TryRemove(KeyValuePair.Create(Leader.Account.ID, this));

    /// <summary>
    ///     Leaves the matchmaking queue, returning <see langword="true"/> when the group actually left the queue.
    ///     A request without <paramref name="forced"/> is refused while the group is committed to a match, because the match roster has been (or is about to be) sent to a match server.
    ///     A forced leave (for example when a member is removed from the group) always clears the queue state; an in-flight match commitment then fails its re-validation, or the match server's wait-for-players logic handles the no-show.
    /// </summary>
    public bool LeaveQueue(bool forced = false)
    {
        lock (QueueStateLock)
        {
            if (QueueStartTime is null)
                return false;

            if (forced is false && MatchedUp)
            {
                Log.Debug(@"Refusing Queue Leave For Group GUID ""{GroupGUID}"" Because It Is Already Committed To A Match", GUID);

                return false;
            }

            QueueStartTime = null;
        }

        // Broadcast Queue Leave To All Group Members
        ChatBuffer leaveQueueBroadcast = new ();

        leaveQueueBroadcast.WriteCommand(ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_LEAVE_QUEUE);

        foreach (MatchmakingGroupMember member in Members)
            member.Session.Send(leaveQueueBroadcast);

        // A Group Disbanded By Its Last Member Disconnecting Reaches This Point With No Remaining Members
        Terminal.Broadcast(Members.Count > 0 ? $"{Members.Count} Player(s) Left The Matchmaking Queue" : "A Disbanded Group Left The Matchmaking Queue", Terminal.UsersInQueuePerRegion());

        return true;
    }

    /// <summary>
    ///     Checks if the group has excessive TMR disparity between members.
    ///     This prevents boosting/smurfing by rejecting groups where the highest-rated player is significantly above the average of the remaining members.
    /// </summary>
    /// <returns>
    ///     <see langword="true"/> if disparity exceeds the threshold, <see langword="false"/> otherwise.
    /// </returns>
    internal bool HasExcessiveTMRDisparity()
    {
        if (Members.Count <= 1)
            return false;

        // Compare The Highest-Rated Member Against The Average Of The Remaining Members, So The Cap Applies To The Actual Group Regardless Of Its Size
        double averageOfOthers = (TotalTMR - HighestTMR) / (Members.Count - 1);
        double disparity = HighestTMR - averageOfOthers;

        return disparity >= MaximumGroupTMRDisparity;
    }
}
