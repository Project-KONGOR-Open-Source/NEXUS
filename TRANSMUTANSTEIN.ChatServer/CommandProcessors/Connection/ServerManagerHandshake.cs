namespace TRANSMUTANSTEIN.ChatServer.CommandProcessors.Connection;

[ChatCommand(ChatProtocol.ServerManagerToChatServer.NET_CHAT_SM_CONNECT)]
public class ServerManagerHandshake(IDatabase distributedCacheStore, MerrickContext databaseContext, StaleHostReaper staleHostReaper) : IAsynchronousCommandProcessor<MatchServerManagerChatSession>
{
    public async Task Process(MatchServerManagerChatSession session, ChatBuffer buffer)
    {
        ServerManagerHandshakeRequestData requestData = new (buffer);

        // Set Match Server Manager Metadata On Session
        // This Needs To Be Set At The First Opportunity So That Any Subsequent Code Logic Can Have Access To The Match Server Manager's Metadata
        session.Metadata = requestData.ToMetadata();

        // Validate Protocol Version
        if (requestData.ChatProtocolVersion != ChatProtocol.CHAT_PROTOCOL_EXTERNAL_VERSION)
        {
            Log.Warning(@"Match Server Manager ID ""{MatchServerManagerID}"" Chat Protocol Version Mismatch (Expected: ""{ExpectedVersion}"", Received: ""{ReceivedVersion}"")",
                requestData.ServerManagerID, ChatProtocol.CHAT_PROTOCOL_EXTERNAL_VERSION, requestData.ChatProtocolVersion);

            await session
                .Reject(ChatProtocol.ChatRejectReason.ECR_BAD_VERSION)
                .Terminate();

            return;
        }

        MatchServerManager? manager = await distributedCacheStore.GetMatchServerManagerBySessionCookie(requestData.SessionCookie);

        // Validate Server Manager Cookie Against Distributed Cache
        if (manager is null)
        {
            Log.Warning(@"Match Server Manager ID ""{MatchServerManagerID}"" Cookie ""{MatchServerManagerCookie}"" Is Invalid", requestData.ServerManagerID, requestData.SessionCookie);

            await session
                .Reject(ChatProtocol.ChatRejectReason.ECR_AUTH_FAILED)
                .Terminate();

            return;
        }

        // Validate Server Manager ID Match
        if (manager.ID != requestData.ServerManagerID)
        {
            Log.Warning(@"Match Server Manager ID ""{MatchServerManagerID}"" Does Not Match The Server Manager ID With Session Cookie ""{MatchServerManagerCookie}""", requestData.ServerManagerID, requestData.SessionCookie);

            await session
                .Reject(ChatProtocol.ChatRejectReason.ECR_AUTH_FAILED)
                .Terminate();

            return;
        }

        Account? hostAccount = await databaseContext.Accounts.FindAsync(manager.HostAccountID);

        // Validate Host Account Against Database
        if (hostAccount is null)
        {
            Log.Warning(@"Could Not Find Host Account ID ""{HostAccountID}"" For Match Server Manager ID ""{MatchServerManagerID}"")", manager.HostAccountID, requestData.ServerManagerID);

            await session
                .Reject(ChatProtocol.ChatRejectReason.ECR_AUTH_FAILED)
                .Terminate();

            return;
        }

        // Set Host Account On Match Server Manager Session
        session.Account = hostAccount;

        // Validate Match Hosting Permissions
        if (hostAccount.Type != AccountType.ServerHost)
        {
            Log.Warning(@"Host Account ID ""{HostAccountID}"" For Match Server Manager ID ""{MatchServerManagerID}"" Does Not Have Match Hosting Permissions", manager.HostAccountID, requestData.ServerManagerID);

            await session
                .Reject(ChatProtocol.ChatRejectReason.ECR_AUTH_FAILED)
                .Terminate();

            return;
        }

        // Validate Host Account ID Match
        if (hostAccount.ID != manager.HostAccountID)
        {
            Log.Warning(@"Match Server Manager Host Account ID ""{ReceivedHostAccountID}"" Does Not Match The Host Account ID ""{ExpectedHostAccountID}"" For Match Server Manager ID ""{MatchServerManagerID}""",
                manager.HostAccountID, hostAccount.ID, requestData.ServerManagerID);

            await session
                .Reject(ChatProtocol.ChatRejectReason.ECR_AUTH_FAILED)
                .Terminate();

            return;
        }

        // Register This Session As The Current Holder Before Superseding Any Previous One, So The Pool Never Briefly Exposes A Disposed Session To Concurrent Readers
        Context.MatchServerManagerChatSessions.TryGetValue(requestData.ServerManagerID, out MatchServerManagerChatSession? existingSession);

        // Register Match Server Manager
        Context.MatchServerManagerChatSessions[requestData.ServerManagerID] = session;

        // Supersede Any Existing Session For This Match Server Manager
        // The Host Is Reconnecting With Its Reused Session Cookie, So The Stale Socket Is Torn Down But The Shared Host State (The Distributed Cache Entry) Is Preserved For This New Session
        if (existingSession is not null)
        {
            Log.Information(@"Superseding Existing Match Server Manager Session With ID ""{MatchServerManagerID}"" And Address ""{MatchServerManagerAddress}""", requestData.ServerManagerID, manager.IPAddress);

            existingSession.Supersede();
        }

        // The Stale Host Reaper May Have Removed The Registration Since It Was Validated, While This Session Was Not Yet In The Pool Where The Reaper Looks For It, So The Registration Is Written Back Unless Another Has Been Stored Since
        // This Must Follow The Pool Insert: A Removal After It Finds The Session In The Pool, And The Reaper Then Writes The Registration Back Itself
        await distributedCacheStore.RestoreMatchServerManager(manager);

        // The Accepted Handshake Shows That The Manager Is Running, So A Later Absence Is Given A Full Grace Period Before Its Registration Is Reaped
        staleHostReaper.ForgetMissingMatchServerManager(requestData.ServerManagerID);

        Log.Information(@"Match Server Manager Connection Accepted - Manager ID: ""{MatchServerManagerID}"", Host Account: ""{HostAccountName}"", Address: ""{MatchServerManagerAddress}""",
            requestData.ServerManagerID, manager.HostAccountName, manager.IPAddress);

        // Accept Connection And Send Configuration
        session
            .SetOnline()
            .SendOptions();

        Log.Debug(@"Match Server Manager ID ""{MatchServerManagerID}"" Options - Statistics: Enabled, Replays: Enabled, HTTP Upload: Enabled", requestData.ServerManagerID);
    }
}

file class ServerManagerHandshakeRequestData
{
    public byte[] CommandBytes { get; init; }

    public int ServerManagerID { get; init; }

    public string SessionCookie { get; init; }

    public int ChatProtocolVersion { get; init; }

    public ServerManagerHandshakeRequestData(ChatBuffer buffer)
    {
        CommandBytes = buffer.ReadCommandBytes();
        ServerManagerID = buffer.ReadInt32();
        SessionCookie = buffer.ReadString();
        ChatProtocolVersion = buffer.ReadInt32();
    }

    public MatchServerManagerChatSessionMetadata ToMetadata()
    {
        return new MatchServerManagerChatSessionMetadata()
        {
            ServerManagerID = ServerManagerID,
            SessionCookie = SessionCookie,
            ChatProtocolVersion = ChatProtocolVersion
        };
    }
}
