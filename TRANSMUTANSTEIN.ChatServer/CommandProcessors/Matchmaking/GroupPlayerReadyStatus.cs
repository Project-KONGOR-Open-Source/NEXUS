namespace TRANSMUTANSTEIN.ChatServer.CommandProcessors.Matchmaking;

[ChatCommand(ChatProtocol.Matchmaking.NET_CHAT_CL_TMM_GROUP_PLAYER_READY_STATUS)]
public class GroupPlayerReadyStatus(MatchLockService matchLockService) : IAsynchronousCommandProcessor<ClientChatSession>
{
    public async Task Process(ClientChatSession session, ChatBuffer buffer)
    {
        GroupPlayerReadyStatusRequestData requestData = new (buffer);

        await MatchmakingGroup
            .GetByMemberAccountID(session.Account.ID)
            .SendPlayerReadinessStatusUpdate(session, requestData.GameType, matchLockService);
    }
}

file class GroupPlayerReadyStatusRequestData
{
    public byte[] CommandBytes { get; init; }

    public byte ReadyStatus { get; init; }

    public ChatProtocol.TMMGameType GameType { get; init; }

    public GroupPlayerReadyStatusRequestData(ChatBuffer buffer)
    {
        CommandBytes = buffer.ReadCommandBytes();
        ReadyStatus = buffer.ReadInt8();
        GameType = (ChatProtocol.TMMGameType) buffer.ReadInt8();
    }
}
