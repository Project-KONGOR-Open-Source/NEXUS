namespace TRANSMUTANSTEIN.ChatServer.Domain.Social;

public static class NameChange
{
    /// <summary>
    ///     Tells every online player who can see the account's name that it has changed, because the account has joined or left the clan, whose tag stands in front of the name.
    ///     These are the account's friends, the clan's members, and everybody who shares a channel or a matchmaking group with the player.
    ///     The player themselves is never told, because their game client would then connect to match servers with the new name, and a reconnect to a match depends on the old one.
    /// </summary>
    public static void Broadcast(Account account, int clanID)
    {
        IEnumerable<ClientChatSession> channelSessions = Context.ChatChannels.Values
            .Where(channel => channel.Members.ContainsKey(account.Name))
            .SelectMany(channel => channel.Members.Values)
            .Select(member => member.Session);

        IEnumerable<ClientChatSession> groupSessions = MatchmakingService.GetMatchmakingGroup(account.ID)?.Members.Select(member => member.Session) ?? [];

        IEnumerable<ClientChatSession> peerSessions = Context.GetFriendSessions(account)
            .Union(Context.GetClanSessions(clanID))
            .Union(channelSessions)
            .Union(groupSessions)
            .Where(peerSession => peerSession.Account.ID != account.ID);

        ChatBuffer nameChange = new ();

        nameChange.WriteCommand(ChatProtocol.Command.CHAT_CMD_NAME_CHANGE);
        nameChange.WriteInt32(account.ID);               // Account ID
        nameChange.WriteString(account.NameWithClanTag); // Account Name

        foreach (ClientChatSession peerSession in peerSessions)
            peerSession.Send(nameChange);
    }
}
