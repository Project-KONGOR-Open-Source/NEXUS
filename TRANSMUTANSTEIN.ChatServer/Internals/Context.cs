namespace TRANSMUTANSTEIN.ChatServer.Internals;

public static class Context
{
    public static ConcurrentDictionary<string, ClientChatSession> ClientChatSessions { get; set; } = [];

    public static ConcurrentDictionary<int, MatchServerChatSession> MatchServerChatSessions { get; set; } = [];

    public static ConcurrentDictionary<int, MatchServerManagerChatSession> MatchServerManagerChatSessions { get; set; } = [];

    public static ConcurrentDictionary<string, ChatChannel> ChatChannels { get; set; } = [];

    /// <summary>
    ///     Gets the sessions of the clan's online members, by the clan which each session belongs to now.
    ///     The member list of a session's own clan is no substitute, because players join and leave while the session lasts.
    /// </summary>
    public static List<ClientChatSession> GetClanSessions(int clanID)
        => [.. ClientChatSessions.Values.Where(chatSession => chatSession.Account.Clan?.ID == clanID)];

    /// <summary>
    ///     Gets the sessions of the account's online friends.
    /// </summary>
    public static List<ClientChatSession> GetFriendSessions(Account account)
    {
        List<int> friendIDs = [.. account.FriendedPeers.Select(friend => friend.ID)];

        return [.. ClientChatSessions.Values.Where(chatSession => friendIDs.Contains(chatSession.Account.ID))];
    }
}
