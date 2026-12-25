namespace TRANSMUTANSTEIN.ChatServer.CommandProcessors.Results;

[ChatCommand(ChatProtocol.GameServerToChatServer.NET_CHAT_GS_MATCH_ID_RESULT)]
public class MatchIDResult : ISynchronousCommandProcessor<MatchServerChatSession>
{
    public void Process(MatchServerChatSession session, ChatBuffer buffer)
    {
        MatchIDResultRequestData requestData = new (buffer);

        if (requestData.Result is not ChatProtocol.MatchIDResult.MIDR_SUCCESS)
            Log.Warning(@"Match Server ID ""{MatchServerID}"" Did Not Get A Match ID In {RequestTime}ms With Result ""{Result}""", session.Metadata.ServerID, requestData.RequestTimeMilliseconds, requestData.Result);
    }
}

file class MatchIDResultRequestData
{
    public byte[] CommandBytes { get; init; }

    public ChatProtocol.MatchIDResult Result { get; init; }

    public int RequestTimeMilliseconds { get; init; }

    public MatchIDResultRequestData(ChatBuffer buffer)
    {
        CommandBytes = buffer.ReadCommandBytes();
        Result = (ChatProtocol.MatchIDResult) buffer.ReadInt8();
        RequestTimeMilliseconds = buffer.ReadInt32();
    }
}
