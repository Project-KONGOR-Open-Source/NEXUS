namespace TRANSMUTANSTEIN.ChatServer.CommandProcessors.Matchmaking;

[ChatCommand(ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_LEAVE)]
public class GroupLeave : ISynchronousCommandProcessor<ClientChatSession>
{
    public void Process(ClientChatSession session, ChatBuffer buffer)
    {
        GroupLeaveRequestData requestData = new (buffer);

        /*
            A Matchmaking Group Leave Request Can Legitimately Arrive With No Matching Server-Side Group

            EXAMPLE:
                A Solo Player's Group Is Removed The Moment Their Match Is Found, And A Player Can Be Kicked While Their Request Is Under Way
                In Such A Case, Finding No Group To Leave Is Expected Here Rather Than An Error, And The Solo Player Still Gives The Match Up
        */

        MatchmakingService.LeaveGroup(session.Account.ID);
    }
}

file class GroupLeaveRequestData
{
    public byte[] CommandBytes { get; init; }

    public GroupLeaveRequestData(ChatBuffer buffer)
    {
        CommandBytes = buffer.ReadCommandBytes();
    }
}
