namespace TRANSMUTANSTEIN.ChatServer.CommandProcessors.Connection;

[ChatCommand(ChatProtocol.ServerManagerToChatServer.NET_CHAT_SM_STATUS)]
public class ServerManagerStatus : ISynchronousCommandProcessor<MatchServerManagerChatSession>
{
    public void Process(MatchServerManagerChatSession session, ChatBuffer buffer)
    {
        ServerManagerStatusRequestData requestData = new (buffer);

        // A Draining Manager Keeps Running And Stops Its Match Servers Itself, So The Drain Leaves Its Session And Its Registration In Place
        Log.Debug(@"Received Status Update From Server Manager ID ""{MatchServerManagerID}"" - Name: ""{MatchServerManagerName}"", Address: ""{MatchServerManagerAddress}:{MatchServerManagerPort}"", Location: ""{Location}"", Version: ""{Version}"", Draining Match Servers: {DrainingMatchServers}",
            requestData.ServerManagerID, requestData.Name, requestData.Address, requestData.Port, requestData.Location, requestData.Version, requestData.DrainingMatchServers);

        // Hydrate Session Metadata With The Manager's Identity And Location, So That Operational Telemetry Can Aggregate Managers Per Region
        session.Metadata.Location = requestData.Location;
        session.Metadata.Name = requestData.Name;
        session.Metadata.Address = requestData.Address;
        session.Metadata.Port = requestData.Port;
        session.Metadata.Version = requestData.Version;

        // Broadcast The Manager's Presence To The Terminal, So That It Can Be Tracked Alongside Other Managers In Its Region
        Terminal.Broadcast(@$"Match Server Manager {requestData.ServerManagerID} (""{requestData.Name}"") Registered In Region ""{GameRegions.NormaliseServerLocation(requestData.Location)}""", Terminal.ManagersPerRegion());

        // The Match Server Manager Sends "NET_CHAT_SM_STATUS" On Connect, And After Each Drain Command Sent Over Chat, Via "CManagerChatConnection"; There Is No Periodic Manager Status Heartbeat, And The Connection Is Kept Alive By PING/PONG, Not Status Updates
        // Manager Liveness Is Tracked Via The In-Memory Session Pool, Which <see cref="StaleHostReaper"/> Reconciles Against The Distributed Cache Each Sweep
    }
}

file class ServerManagerStatusRequestData
{
    public byte[] CommandBytes { get; init; }

    public int ServerManagerID { get; init; }

    public string ServerLogin { get; init; }

    public string Location { get; init; }

    public string Name { get; init; }

    public string Version { get; init; }

    public string Address { get; init; }

    public short Port { get; init; }

    public bool DrainingMatchServers { get; init; }

    public ServerManagerStatusRequestData(ChatBuffer buffer)
    {
        CommandBytes = buffer.ReadCommandBytes();
        ServerManagerID = buffer.ReadInt32();
        ServerLogin = buffer.ReadString();
        Location = buffer.ReadString();
        Name = buffer.ReadString();
        Version = buffer.ReadString();
        Address = buffer.ReadString();
        Port = buffer.ReadInt16();
        DrainingMatchServers = buffer.ReadInt8() is not 0;
    }
}
