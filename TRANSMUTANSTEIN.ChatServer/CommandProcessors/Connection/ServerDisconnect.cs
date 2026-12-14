namespace TRANSMUTANSTEIN.ChatServer.CommandProcessors.Connection;

[ChatCommand(ChatProtocol.GameServerToChatServer.NET_CHAT_GS_DISCONNECT)]
public class ServerDisconnect : ISynchronousCommandProcessor<MatchServerChatSession>
{
    public void Process(MatchServerChatSession session, ChatBuffer buffer)
    {
        ServerDisconnectRequestData requestData = new (buffer);

        // The Match Server Sends This Before Every Reconnection, Not Only When It Shuts Down, So The Session Ends As A Dropped Connection Does, Which Keeps The Registration That Validates The Session Cookie Of The Reconnection
        session.Disconnect();
    }
}

file class ServerDisconnectRequestData
{
    public byte[] CommandBytes { get; init; }

    public ServerDisconnectRequestData(ChatBuffer buffer)
    {
        CommandBytes = buffer.ReadCommandBytes();
    }
}
