namespace TRANSMUTANSTEIN.ChatServer.CommandProcessors.Connection;

[ChatCommand(ChatProtocol.GameServerToChatServer.NET_CHAT_GS_STATUS)]
public class ServerStatus(IDatabase distributedCacheStore) : IAsynchronousCommandProcessor<MatchServerChatSession>
{
    public async Task Process(MatchServerChatSession session, ChatBuffer buffer)
    {
        ServerStatusRequestData requestData = new (buffer);

        Log.Debug(@"Received Status Update From Server ID ""{MatchServerID}"" - Name: ""{MatchServerName}"", Address: ""{MatchServerAddress}:{MatchServerPort}"", Location: ""{Location}"", Status: {Status}",
            requestData.ServerID, requestData.Name, requestData.Address, requestData.Port, requestData.Location, requestData.Status);

        MatchServer? matchServer = await distributedCacheStore.GetMatchServerByID(requestData.ServerID);

        if (matchServer is null)
        {
            // A Match Server Which Shuts Down Sends A Last IDLE Or SLEEPING Status, Which Its "shutdown" Request To The Master Server Can Overtake, So That Its Registration Is Already Gone
            if (requestData.ServerID == session.Metadata?.ServerID && requestData.Status is ChatProtocol.ServerStatus.SERVER_STATUS_IDLE or ChatProtocol.ServerStatus.SERVER_STATUS_SLEEPING)
            {
                Log.Information(@"The Status Update ""{Status}"" Of Match Server ID ""{MatchServerID}"" Was Ignored, Because Its Registration Was Already Gone, As It Can Be When A Match Server Shuts Down", requestData.Status, requestData.ServerID);

                return;
            }

            string? remoteEndPoint = session.RemoteEndPoint?.ToString();

            Log.Error(@"[BUG] Received Status Update For Unknown Match Server ID ""{MatchServerID}""" + Environment.NewLine + @"RemoteEndPoint: ""{RemoteEndPoint}"", Name: ""{MatchServerName}"", Address: ""{MatchServerAddress}:{MatchServerPort}"", HostName: ""{MatchServerHostName}"", MatchID: ""{MatchID}"", SlaveID: ""{SlaveID}"", Status: {Status}",
                requestData.ServerID, remoteEndPoint, requestData.Name, requestData.Address, requestData.Port, requestData.HostName, requestData.MatchID, requestData.SlaveID, requestData.Status);

            return;
        }

        // Hydrate Session Metadata With Status Data
        requestData.HydrateSessionMetadata(session.Metadata);

        // Update Session Status
        session.UpdateStatus(requestData.Status);

        // Update Match Server Status
        matchServer.Status = requestData.Status;

        // Update Distributed Cache
        if (await distributedCacheStore.UpdateMatchServerRegistration(matchServer) is false)
        {
            Log.Information(@"The Status Update Of Match Server ID ""{MatchServerID}"" Was Not Recorded, Because Its Registration Was Gone Or No Longer Carried The Session Cookie With Which It Was Read", requestData.ServerID);

            return;
        }

        Log.Information(@"Updated Status For Match Server ID ""{MatchServerID}"" To ""{Status}""", requestData.ServerID, requestData.Status);

        // A KILLED Match Server Has Been Intentionally Terminated With No Respawn
        // So We Remove It From The Pool And Distributed Cache Immediately Rather Than Waiting For Its Connection To Drop
        if (requestData.Status is ChatProtocol.ServerStatus.SERVER_STATUS_KILLED)
        {
            Log.Information(@"Match Server ID ""{MatchServerID}"" Reported Status KILLED And Will Be Removed From The Pool", requestData.ServerID);

            await session.Terminate(distributedCacheStore);

            return;
        }

        // A Match Server Reports IDLE Or SLEEPING Only Once It Has Reset, So A Match It Announced Is Over Even When Its Abandonment Never Arrived, As When Its Process Was Killed Mid-Match And Then Respawned
        if (requestData.Status is ChatProtocol.ServerStatus.SERVER_STATUS_IDLE or ChatProtocol.ServerStatus.SERVER_STATUS_SLEEPING)
        {
            foreach (MatchmakingMatch releasedMatch in MatchmakingService.CleanUpAnnouncedMatchesForServer(session.Metadata.ServerID))
                Log.Warning(@"Released Match GUID {MatchGUID} From Match Server ID ""{MatchServerID}"", Which Reported ""{Status}"" Without Abandoning It", releasedMatch.GUID, session.Metadata.ServerID, requestData.Status);
        }

        // Broadcast The Status Update To The Terminal
        Terminal.Broadcast(@$"Match Server {requestData.ServerID} Heartbeat With Status ""{requestData.Status}"" In Region ""{GameRegions.NormaliseServerLocation(requestData.Location)}""", Terminal.ServersPerRegion());

        /*
            Availability For Match Allocation Is Driven By The Recorded Status
            Matchmaking Only Selects Match Servers Reported As IDLE (See "FindAvailableServerWithSession")
            So An ACTIVE Server Is Naturally Excluded, While Its Match Data Remains Available Via The Hydrated Session Metadata
            A Server That Goes Away Is Removed By Its "shutdown" Request To The Master Server When It Exits In An Orderly Way, And Otherwise By The "StaleHostReaper" Once It Has Had No Chat Session For Its Grace Period, Which Is Longer While It May Be Hosting
        */
    }
}

file class ServerStatusRequestData
{
    public byte[] CommandBytes { get; init; }

    public int ServerID { get; init; }

    public string Address { get; init; }

    public short Port { get; init; }

    public string Location { get; init; }

    public string Name { get; init; }

    public int SlaveID { get; init; }

    public int MatchID { get; init; }

    public ChatProtocol.ServerStatus Status { get; init; }

    public byte ArrangedMatchType { get; init; }

    public ChatProtocol.ServerType Flags { get; init; }

    /// <summary>
    ///     0 = Unofficial, 1 = Official, 2 = Official With Stats
    /// </summary>
    public byte Official { get; private set; }

    public bool NoLeavers { get; private set; }

    public bool VerifiedOnly { get; private set; }

    public bool PrivateServer { get; private set; }

    /// <summary>
    ///     0 = Noobs Only, 1 = Noobs Allowed, 2 = Professionals Only
    /// </summary>
    public byte Tier { get; private set; }

    public bool AllHeroes { get; private set; }

    public bool CasualMode { get; private set; }

    public bool Gated { get; private set; }

    public bool ForceRandom { get; private set; }

    public bool AutoBalanced { get; private set; }

    public bool AdvancedOptions { get; private set; }

    public bool HeroesInDevelopment { get; private set; }

    public bool Hardcore { get; private set; }

    public string MapName { get; init; }

    public string GameName { get; init; }

    public string GameMode { get; init; }

    public byte TeamSize { get; init; }

    public short MinimumRating { get; init; }

    public short MaximumRating { get; init; }

    public int CurrentGameTime { get; init; }

    public int CurrentGamePhase { get; init; }

    public string LegionTeamInformation { get; init; }

    public string HellbourneTeamInformation { get; init; }

    public string PlayerInformation_01 { get; init; }

    public string PlayerInformation_02 { get; init; }

    public string PlayerInformation_03 { get; init; }

    public string PlayerInformation_04 { get; init; }

    public string PlayerInformation_05 { get; init; }

    public string PlayerInformation_06 { get; init; }

    public string PlayerInformation_07 { get; init; }

    public string PlayerInformation_08 { get; init; }

    public string PlayerInformation_09 { get; init; }

    public string PlayerInformation_10 { get; init; }

    public int ServerLoad { get; init; }

    public int LongServerFrameCount { get; init; }

    public long FreePhysicalMemory { get; init; }

    public long TotalPhysicalMemory { get; init; }

    public long DriveFreeSpace { get; init; }

    public long DriveTotalSpace { get; init; }

    public string ServerVersion { get; init; }

    public int ClientCount { get; init; }

    public float LoadAverage { get; init; }

    public string HostName { get; init; }

    public List<ClientNetworkStatistics> ClientNetworkStatistics { get; init; }

    public ServerStatusRequestData(ChatBuffer buffer)
    {
        CommandBytes = buffer.ReadCommandBytes();
        ServerID = buffer.ReadInt32();
        Address = buffer.ReadString();
        Port = buffer.ReadInt16();
        Location = buffer.ReadString();
        Name = buffer.ReadString();
        SlaveID = buffer.ReadInt32();
        MatchID = buffer.ReadInt32();
        Status = (ChatProtocol.ServerStatus) buffer.ReadInt8();
        ArrangedMatchType = buffer.ReadInt8();
        Flags = (ChatProtocol.ServerType) buffer.ReadInt16();
        MapName = buffer.ReadString();
        GameName = buffer.ReadString();
        GameMode = buffer.ReadString();
        TeamSize = buffer.ReadInt8();
        MinimumRating = buffer.ReadInt16();
        MaximumRating = buffer.ReadInt16();
        CurrentGameTime = buffer.ReadInt32();
        CurrentGamePhase = buffer.ReadInt32();
        LegionTeamInformation = buffer.ReadString();
        HellbourneTeamInformation = buffer.ReadString();
        PlayerInformation_01 = buffer.ReadString();
        PlayerInformation_02 = buffer.ReadString();
        PlayerInformation_03 = buffer.ReadString();
        PlayerInformation_04 = buffer.ReadString();
        PlayerInformation_05 = buffer.ReadString();
        PlayerInformation_06 = buffer.ReadString();
        PlayerInformation_07 = buffer.ReadString();
        PlayerInformation_08 = buffer.ReadString();
        PlayerInformation_09 = buffer.ReadString();
        PlayerInformation_10 = buffer.ReadString();
        ServerLoad = buffer.ReadInt32();
        LongServerFrameCount = buffer.ReadInt32();
        FreePhysicalMemory = buffer.ReadInt64();
        TotalPhysicalMemory = buffer.ReadInt64();
        DriveFreeSpace = buffer.ReadInt64();
        DriveTotalSpace = buffer.ReadInt64();
        ServerVersion = buffer.ReadString();
        ClientCount = buffer.ReadInt32();
        LoadAverage = buffer.ReadFloat32();
        HostName = buffer.ReadString();

        ClientNetworkStatistics = [];

        for (int clientIndex = 0; clientIndex < ClientCount; clientIndex++)
        {
            ClientNetworkStatistics.Add(new ClientNetworkStatistics
            {
                AccountID = buffer.ReadInt32(),
                Address = buffer.ReadString(),
                PingMinimum = buffer.ReadInt16(),
                PingAverage = buffer.ReadInt16(),
                PingMaximum = buffer.ReadInt16(),
                ReliablePacketsSent = buffer.ReadInt64(),
                ReliablePacketsAcknowledged = buffer.ReadInt64(),
                ReliablePacketsPeerSent = buffer.ReadInt64(),
                ReliablePacketsPeerAcknowledged = buffer.ReadInt64(),
                UnreliablePacketsSent = buffer.ReadInt64(),
                UnreliablePacketsPeerReceived = buffer.ReadInt64(),
                UnreliablePacketsPeerSent = buffer.ReadInt64(),
                UnreliablePacketsReceived = buffer.ReadInt64()
            });
        }

        DecodeServerFlags();
    }

    /// <summary>
    ///     Applies the status data to the session metadata.
    /// </summary>
    public void HydrateSessionMetadata(MatchServerChatSessionMetadata metadata)
    {
        metadata.Location = Location;
        metadata.Name = Name;
        metadata.Address = Address;
        metadata.Port = Port;
        metadata.SlaveID = SlaveID;
        metadata.MatchID = MatchID;
        metadata.MapName = MapName;
        metadata.GameName = GameName;
        metadata.GameModeName = GameMode;
        metadata.TeamSize = TeamSize;
        metadata.GamePhase = CurrentGamePhase;
        metadata.GameTimeMilliseconds = CurrentGameTime;
        metadata.TeamAndPlayerInformation =
        [
            LegionTeamInformation, HellbourneTeamInformation,
            PlayerInformation_01, PlayerInformation_02, PlayerInformation_03, PlayerInformation_04, PlayerInformation_05,
            PlayerInformation_06, PlayerInformation_07, PlayerInformation_08, PlayerInformation_09, PlayerInformation_10
        ];
        metadata.Tier = Tier;
        metadata.IsOfficial = Official is 1 || Official is 2;
        metadata.OfficialWithStats = Official is 2;
        metadata.NoLeaver = NoLeavers;
        metadata.IsPrivate = PrivateServer;
        metadata.AllHeroes = AllHeroes;
        metadata.CasualMode = CasualMode;
        metadata.ForceRandom = ForceRandom;
        metadata.AutoBalanced = AutoBalanced;
        metadata.AdvancedOptions = AdvancedOptions;
        metadata.MinPSR = (ushort) Math.Max(0, (int) MinimumRating);
        metadata.MaxPSR = (ushort) Math.Max(0, (int) MaximumRating);
        metadata.DevHeroes = HeroesInDevelopment;
        metadata.Hardcore = Hardcore;
        metadata.VerifiedOnly = VerifiedOnly;
        metadata.Gated = Gated;
        metadata.ServerLoad = (uint) ServerLoad;
        metadata.LongServerFrames = (uint) LongServerFrameCount;
        metadata.FreePhysicalMemory = (ulong) FreePhysicalMemory;
        metadata.TotalPhysicalMemory = (ulong) TotalPhysicalMemory;
        metadata.SpaceFree = (ulong) DriveFreeSpace;
        metadata.TotalSpace = (ulong) DriveTotalSpace;
        metadata.Version = ServerVersion;
    }

    /// <summary>
    ///     Decode the packed ServerFlags bitfield into individual properties.
    /// </summary>
    private void DecodeServerFlags()
    {
        Official = Flags switch
        {
            _ when Flags.HasFlag(ChatProtocol.ServerType.SSF_OFFICIAL_WITH_STATS) => 2, // Official With Stats
            _ when Flags.HasFlag(ChatProtocol.ServerType.SSF_OFFICIAL)            => 1, // Official Without Stats
            _                                                                     => 0  // Unofficial
        };

        NoLeavers = Flags.HasFlag(ChatProtocol.ServerType.SSF_NOLEAVER);
        VerifiedOnly = Flags.HasFlag(ChatProtocol.ServerType.SSF_VERIFIED_ONLY);
        PrivateServer = Flags.HasFlag(ChatProtocol.ServerType.SSF_PRIVATE);
        AllHeroes = Flags.HasFlag(ChatProtocol.ServerType.SSF_ALL_HEROES);
        CasualMode = Flags.HasFlag(ChatProtocol.ServerType.SSF_CASUAL);
        Gated = Flags.HasFlag(ChatProtocol.ServerType.SSF_GATED);
        ForceRandom = Flags.HasFlag(ChatProtocol.ServerType.SSF_FORCE_RANDOM);
        AutoBalanced = Flags.HasFlag(ChatProtocol.ServerType.SSF_AUTO_BALANCE);
        AdvancedOptions = Flags.HasFlag(ChatProtocol.ServerType.SSF_ADV_OPTIONS);
        HeroesInDevelopment = Flags.HasFlag(ChatProtocol.ServerType.SSF_DEV_HEROES);
        Hardcore = Flags.HasFlag(ChatProtocol.ServerType.SSF_HARDCORE);

        Tier = Flags switch
        {
            _ when Flags.HasFlag(ChatProtocol.ServerType.SSF_TIER_PRO)           => 2, // Professionals Only
            _ when Flags.HasFlag(ChatProtocol.ServerType.SSF_TIER_NOOBS_ALLOWED) => 1, // Noobs Allowed
            _                                                                    => 0  // Noobs Only
        };
    }
}

file class ClientNetworkStatistics
{
    public int AccountID { get; init; }

    public string Address { get; init; } = string.Empty;

    public short PingMinimum { get; init; }

    public short PingAverage { get; init; }

    public short PingMaximum { get; init; }

    public long ReliablePacketsSent { get; init; }

    public long ReliablePacketsAcknowledged { get; init; }

    public long ReliablePacketsPeerSent { get; init; }

    public long ReliablePacketsPeerAcknowledged { get; init; }

    public long UnreliablePacketsSent { get; init; }

    public long UnreliablePacketsPeerReceived { get; init; }

    public long UnreliablePacketsPeerSent { get; init; }

    public long UnreliablePacketsReceived { get; init; }
}
