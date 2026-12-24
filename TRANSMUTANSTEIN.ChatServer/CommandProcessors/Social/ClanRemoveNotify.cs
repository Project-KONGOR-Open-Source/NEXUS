namespace TRANSMUTANSTEIN.ChatServer.CommandProcessors.Social;

/// <summary>
///     Handles clan removal notifications, sent by the client after the master server's "set_rank" endpoint has removed the member from the clan.
///     Removes the target from the clan chat channel, broadcasts the rank change and the name without the clan's tag, and clears the target's in-memory clan membership.
///     When a leader removes themselves, it also broadcasts the promotion of the member that inherited ownership, unless the clan was disbanded.
/// </summary>
[ChatCommand(ChatProtocol.Command.CHAT_CMD_CLAN_REMOVE_NOTIFY)]
public class ClanRemoveNotify(MerrickContext merrick) : IAsynchronousCommandProcessor<ClientChatSession>
{
    public async Task Process(ClientChatSession session, ChatBuffer buffer)
    {
        ClanRemoveNotifyRequestData requestData = new (buffer);

        ClientChatSession? targetSession = Context.ClientChatSessions.Values
            .SingleOrDefault(chatSession => chatSession.Account.ID == requestData.TargetAccountID);

        // The Target's Session Shows Which Clan They Have To Be Taken Out Of, And The Remover Can Have Left That Clan By Now
        if (targetSession?.Account.Clan is not { } clan)
            return;

        // The Master Server Judges Who May Remove Whom And Saves The Removal Before The Client Sends This, So Only The Database Shows Whether The Removal Has Happened
        bool isStillInClan = await merrick.Accounts
            .AnyAsync(account => account.ID == requestData.TargetAccountID && account.Clan != null && account.Clan.ID == clan.ID);

        // Another Notification Can Have Been Carried Out Meanwhile, And The Target Can Have Joined Another Clan
        if (isStillInClan || targetSession.Account.Clan?.ID != clan.ID)
            return;

        // A Departing Leader Triggers The Transfer Of Clan Ownership, Which The Master Server's "set_rank" Endpoint Has Already Persisted
        bool leaderLeft = targetSession.Account.ClanTier is ClanTier.Leader;

        // Remove The Target From The Clan Chat Channel
        string clanChannelName = clan.GetChatChannelName();

        if (Context.ChatChannels.TryGetValue(clanChannelName, out ChatChannel? clanChannel) && clanChannel.Members.ContainsKey(targetSession.Account.Name))
            clanChannel.Leave(targetSession);

        // Broadcast Rank Change (NONE = Removed) To All Clan Members Before Removal
        ChatBuffer rankChange = new ();

        rankChange.WriteCommand(ChatProtocol.Command.CHAT_CMD_CLAN_RANK_CHANGE);
        rankChange.WriteInt32(requestData.TargetAccountID);  // Target Account ID
        rankChange.WriteInt8(Convert.ToByte(ClanTier.None)); // Clan Tier (None = Removed)
        rankChange.WriteInt32(session.Account.ID);           // Initiator Account ID

        foreach (ClientChatSession memberSession in Context.GetClanSessions(clan.ID))
            memberSession.Send(rankChange);

        // Mirror The Clan Membership Reset That The Master Server's "set_rank" Endpoint Has Already Persisted To The Database
        targetSession.Account.Clan = null;
        targetSession.Account.ClanTier = ClanTier.None;
        targetSession.Account.TimestampJoinedClan = null;

        NameChange.Broadcast(targetSession.Account, clan.ID);

        // When A Leader Leaves, Announce The New Leader That The Master Server Promoted: The Longest-Serving Officer, Or The Longest-Serving Member When There Are No Officers (If The Clan Was Disbanded Due To No Remaining Members Then There Is No New Leader)
        if (leaderLeft is false)
            return;

        Account? newLeader = await merrick.Accounts
            .SingleOrDefaultAsync(account => account.Clan != null && account.Clan.ID == clan.ID && account.ClanTier == ClanTier.Leader);

        if (newLeader is null)
            return;

        // Update The New Leader's In-Memory Session, If They Are Online
        ClientChatSession? newLeaderSession = Context.ClientChatSessions.Values
            .SingleOrDefault(chatSession => chatSession.Account.ID == newLeader.ID);

        if (newLeaderSession is not null)
            newLeaderSession.Account.ClanTier = ClanTier.Leader;

        // Broadcast The New Leader's Rank Change To The Remaining Clan Members
        ChatBuffer leadershipChange = new ();

        leadershipChange.WriteCommand(ChatProtocol.Command.CHAT_CMD_CLAN_RANK_CHANGE);
        leadershipChange.WriteInt32(newLeader.ID);                   // New Leader Account ID
        leadershipChange.WriteInt8(Convert.ToByte(ClanTier.Leader)); // Clan Tier
        leadershipChange.WriteInt32(requestData.TargetAccountID);    // Initiator Account ID (The Departing Leader)

        foreach (ClientChatSession memberSession in Context.GetClanSessions(clan.ID))
            memberSession.Send(leadershipChange);
    }
}

file class ClanRemoveNotifyRequestData
{
    public byte[] CommandBytes { get; init; }

    public int TargetAccountID { get; init; }

    public ClanRemoveNotifyRequestData(ChatBuffer buffer)
    {
        CommandBytes = buffer.ReadCommandBytes();
        TargetAccountID = buffer.ReadInt32();
    }
}
