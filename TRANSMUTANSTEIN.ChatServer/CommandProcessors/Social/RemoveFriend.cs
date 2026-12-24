namespace TRANSMUTANSTEIN.ChatServer.CommandProcessors.Social;

/// <summary>
///     Handles friend removal notifications, sent by the client after the master server's "remove_buddy2" endpoint has ended the friendship on both sides.
/// </summary>
[ChatCommand(ChatProtocol.Command.CHAT_CMD_NOTIFY_BUDDY_REMOVE)]
public class RemoveFriend(MerrickContext merrick) : IAsynchronousCommandProcessor<ClientChatSession>
{
    public async Task Process(ClientChatSession session, ChatBuffer buffer)
    {
        RemoveFriendRequestData requestData = new (buffer);

        // The Friends Are Read From The Database, Because Only It Shows Whether The Master Server Has Ended The Friendship
        List<Account> savedAccounts = await merrick.Accounts.AsNoTracking()
            .Where(account => account.ID == session.Account.ID || account.ID == requestData.RemovedFriendAccountID)
            .ToListAsync();

        foreach (Account savedAccount in savedAccounts)
            Friend.UpdateSession(savedAccount);

        /*
            Neither game client is told anything, as per the implementation of the chat protocol on the side of the game client.
            The intention is to avoid notifying users when they have been removed from another user's friend list.
            The requesting user will still appear in the friend list of the removed user until the removed user performs a client restart.
            A logout/login cycle causes on the side of the removed user causes the requesting user to correctly be marked as not a friend anymore, however they will still appear in the friend list until the client is restarted.
        */

        // TODO: Implement Real-Time Friend Removal In The Client
    }
}

file class RemoveFriendRequestData
{
    public byte[] CommandBytes { get; init; }

    public int RemovedFriendAccountID { get; init; }

    /// <summary>
    ///     The ID of the notification for removing another player from the client's friend list.
    ///     Used for managing notifications while the client is offline; to be received on next login.
    /// </summary>
    public int RequesterNotificationID { get; init; }

    /// <summary>
    ///     The ID of the notification for being removed from another player's friend list.
    ///     Used for managing notifications while the client is offline; to be received on next login.
    /// </summary>
    public int RemovedFriendNotificationID { get; init; }

    public RemoveFriendRequestData(ChatBuffer buffer)
    {
        CommandBytes = buffer.ReadCommandBytes();
        RemovedFriendAccountID = buffer.ReadInt32();
        RequesterNotificationID = buffer.ReadInt32();
        RemovedFriendNotificationID = buffer.ReadInt32();
    }
}
