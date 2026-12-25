namespace TRANSMUTANSTEIN.ChatServer.CommandProcessors.MatchState;

[ChatCommand(ChatProtocol.Command.CHAT_CMD_JOINING_GAME)]
public class JoiningMatch(IDatabase distributedCacheStore, MatchLockService matchLockService) : IAsynchronousCommandProcessor<ClientChatSession>
{
    public async Task Process(ClientChatSession session, ChatBuffer buffer)
    {
        JoiningMatchRequestData requestData = new (buffer);

        session.ReportedGameServerAddress = requestData.ServerAddress;

        await matchLockService.EndReturnOnJoiningGame(session, requestData.ServerAddress);

        await session
            .PrepareToJoinMatch(distributedCacheStore, requestData.ServerAddress);

        // The Group Comes Last, So That Nothing About It Can Keep The Player's Own Game From Being Recorded
        MatchmakingService.GetMatchmakingGroup(session.Account.ID)?.StopLoadingWhileMemberIsInGame();
    }
}

file class JoiningMatchRequestData
{
    public byte[] CommandBytes { get; init; }

    public string ServerAddress { get; init; }

    public JoiningMatchRequestData(ChatBuffer buffer)
    {
        CommandBytes = buffer.ReadCommandBytes();
        ServerAddress = buffer.ReadString();
    }
}
