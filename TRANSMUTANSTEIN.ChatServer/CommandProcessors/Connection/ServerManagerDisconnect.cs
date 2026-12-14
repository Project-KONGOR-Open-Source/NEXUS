namespace TRANSMUTANSTEIN.ChatServer.CommandProcessors.Connection;

[ChatCommand(ChatProtocol.ServerManagerToChatServer.NET_CHAT_SM_DISCONNECT)]
public class ServerManagerDisconnect : ISynchronousCommandProcessor<MatchServerManagerChatSession>
{
    public void Process(MatchServerManagerChatSession session, ChatBuffer buffer)
    {
        ServerManagerDisconnectRequestData requestData = new (buffer);

        // The Match Server Manager Sends This Before Every Reconnection, Not Only When It Shuts Down, So The Session Ends As A Dropped Connection Does, Which Keeps The Registration That Validates The Session Cookie Of The Reconnection
        session.Disconnect();
    }
}

file class ServerManagerDisconnectRequestData
{
    public byte[] CommandBytes { get; init; }

    public ServerManagerDisconnectRequestData(ChatBuffer buffer)
    {
        CommandBytes = buffer.ReadCommandBytes();
    }
}
