namespace TRANSMUTANSTEIN.ChatServer.Domain.Core;

public class MatchServerChatSession(ConnectionContext connection, IServiceProvider serviceProvider) : ChatSession(connection, serviceProvider)
{
    /// <summary>
    ///     The number of times the match server asks the master server to authenticate a connecting client before it refuses the connection, which <see cref="SendOptions"/> sends.
    /// </summary>
    internal const int AuthenticationRequestAttempts = 3;

    /// <summary>
    ///     How long the match server keeps asking the master server to authenticate a connecting client before it refuses the connection, which <see cref="SendOptions"/> sends.
    /// </summary>
    internal const int AuthenticationRequestTotalTimeoutMilliseconds = 30000;

    /// <summary>
    ///     How long the match server waits between its requests to authenticate a connecting client, which <see cref="SendOptions"/> sends.
    /// </summary>
    internal const int AuthenticationRequestIntervalMilliseconds = 10000;

    /// <summary>
    ///     Gets set after a successful match server handshake.
    ///     Contains metadata about the match server connected to this chat session.
    /// </summary>
    public MatchServerChatSessionMetadata Metadata { get; set; } = null!;

    /// <summary>
    ///     Gets set after a successful match server handshake.
    ///     Contains the account information of the match server connected to this chat session.
    /// </summary>
    public Account Account { get; set; } = null!;

    /// <summary>
    ///     Completes the connection process by sending the accept packet.
    /// </summary>
    public MatchServerChatSession SetOnline()
    {
        Metadata.LastStatusUpdate = DateTimeOffset.UtcNow;

        ChatBuffer accept = new ();

        accept.WriteCommand(ChatProtocol.ChatServerToGameServer.NET_CHAT_GS_ACCEPT);

        Send(accept);

        return this;
    }

    /// <summary>
    ///     Refuses the match server's connection with the reason which the match server reports.
    /// </summary>
    public MatchServerChatSession Reject(ChatProtocol.ChatRejectReason reason)
    {
        ChatBuffer reject = new ();

        reject.WriteCommand(ChatProtocol.ChatServerToGameServer.NET_CHAT_GS_REJECT);
        reject.WriteInt8(Convert.ToByte(reason)); // Rejection Reason

        Send(reject);

        return this;
    }

    /// <summary>
    ///     Sends server configuration options to the match server.
    /// </summary>
    /// <param name="remoteCommands">Additional remote commands to execute on the server.</param>
    public MatchServerChatSession SendOptions(IEnumerable<string>? remoteCommands = null)
    {
        ChatBuffer options = new ();

        options.WriteCommand(ChatProtocol.ChatServerToGameServer.NET_CHAT_GS_OPTIONS);

        // Match ID Required: Whether The Server Must Request A Match ID From The Master Server
        options.WriteBool(true);

        // Match ID Request Attempts: Number Of Times The Server Will Attempt To Request A Match ID
        options.WriteInt32(3);

        // Match ID Request Total Timeout: Milliseconds Before All Match ID Requests Time Out
        options.WriteInt32(15000);

        // Match ID Request Interval: Milliseconds Between Match ID Request Attempts
        options.WriteInt32(500);

        // Auth Request Attempts: Number Of Times The Server Will Attempt To Authenticate A Client
        options.WriteInt32(AuthenticationRequestAttempts);

        // Auth Request Total Timeout: Milliseconds Before All Auth Requests Time Out
        options.WriteInt32(AuthenticationRequestTotalTimeoutMilliseconds);

        // Auth Request Interval: Milliseconds Between Auth Request Attempts
        options.WriteInt32(AuthenticationRequestIntervalMilliseconds);

        // Submit Stats: Whether The Server Should Submit Statistics
        options.WriteBool(true);

        // Upload Replays: Whether The Server Should Upload Replays
        options.WriteBool(true);

        // Upload To FTP: Whether Replays Should Be Uploaded To FTP
        options.WriteBool(false);

        // Upload To S3: Whether Replays Should Be Uploaded To S3
        options.WriteBool(true);

        // Max Connection Attempts: Maximum Client Connection Attempts
        options.WriteInt32(10);

        // Max Incoming Packets Per Second
        options.WriteInt32(1000);

        // Max Incoming Bytes Per Second
        options.WriteInt32(65536);

        // Submit Match Stat Disconnects: Whether To Track Disconnect Statistics
        options.WriteBool(true);

        // Heartbeat Interval: Milliseconds Between Status Updates (Minimum 60000)
        options.WriteInt32(60000);

        // Disconnect Reporting: Whether To Report Disconnect Reasons
        options.WriteBool(true);

        // Quests Availability: Whether Quests Are Enabled
        options.WriteInt8(Convert.ToByte(ChatProtocol.QuestsAvailabilityType.EQAT_ENABLED));

        // Quests Ladder Availability: Whether Quest Leaderboards Are Enabled
        options.WriteInt8(Convert.ToByte(ChatProtocol.QuestsAvailabilityType.EQAT_ENABLED));

        // Log Product Usage: Whether To Log Product Usage Statistics
        options.WriteBool(true);

        // Dynamic Concede Times: Whether Concede Times Are Dynamic Based On Match State
        options.WriteBool(true);

        Send(options);

        // Send Remote Commands If Provided, Signed With The Session Cookie By Which The Handshake Has Just Found The Registration
        if (remoteCommands is not null)
        {
            foreach (string command in remoteCommands)
                SendRemoteCommand(Metadata.SessionCookie, command);
        }

        return this;
    }

    /// <summary>
    ///     Sends a remote command to the match server for execution.
    ///     It is signed with the session cookie of the match server's current registration, because the match server ignores a command which is signed with any other, and registers with a new session cookie after every match while this session stays open.
    ///     A match server without a registration is sent the command with the session cookie of its handshake.
    /// </summary>
    /// <param name="command">The command string to execute.</param>
    public async Task SendRemoteCommand(IDatabase distributedCacheStore, string command)
    {
        MatchServer? registration = await distributedCacheStore.GetMatchServerByID(Metadata.ServerID);

        SendRemoteCommand(registration?.Cookie ?? Metadata.SessionCookie, command);
    }

    private void SendRemoteCommand(string sessionCookie, string command)
    {
        if (string.IsNullOrWhiteSpace(command))
            return;

        ChatBuffer remoteCommand = new ();

        remoteCommand.WriteCommand(ChatProtocol.ChatServerToGameServer.NET_CHAT_GS_REMOTE_COMMAND);
        remoteCommand.WriteString(sessionCookie);
        remoteCommand.WriteString(command);

        Send(remoteCommand);
    }

    /// <summary>
    ///     Sends multiple remote commands to the match server.
    /// </summary>
    /// <param name="commands">The commands to execute.</param>
    public async Task SendRemoteCommands(IDatabase distributedCacheStore, IEnumerable<string> commands)
    {
        foreach (string command in commands)
            await SendRemoteCommand(distributedCacheStore, command);
    }

    /// <summary>
    ///     Updates the match server's status from a status update packet.
    /// </summary>
    public MatchServerChatSession UpdateStatus(ChatProtocol.ServerStatus status)
    {
        Metadata.Status = status;
        Metadata.LastStatusUpdate = DateTimeOffset.UtcNow;

        return this;
    }

    /// <summary>
    ///     Marks this server as recently used to prevent immediate reuse.
    /// </summary>
    /// <param name="expirationSeconds">Number of seconds before the server can be reused.</param>
    public MatchServerChatSession SetRecentlyUsed(int expirationSeconds = 30)
    {
        Metadata.RecentlyUsedExpiration = DateTimeOffset.UtcNow.AddSeconds(expirationSeconds);

        return this;
    }

    /// <summary>
    ///     Checks if this server was recently used and should not be selected for new matches.
    /// </summary>
    public bool WasRecentlyUsed()
    {
        if (Metadata.RecentlyUsedExpiration is null)
            return false;

        return DateTimeOffset.UtcNow < Metadata.RecentlyUsedExpiration;
    }

    /// <summary>
    ///     Clears the recently used expiration flag.
    /// </summary>
    public MatchServerChatSession ClearRecentlyUsed()
    {
        Metadata.RecentlyUsedExpiration = null;

        return this;
    }

    /// <summary>
    ///     Sends a request to create a match on this server.
    /// </summary>
    /// <param name="matchPacket">The match creation packet to send.</param>
    public MatchServerChatSession CreateMatch(ChatBuffer matchPacket)
    {
        Send(matchPacket);
        SetRecentlyUsed();

        return this;
    }

    /// <summary>
    ///     Sends a request to end the current match on this server.
    /// </summary>
    /// <param name="losingTeam">The team that lost (0 or 1, or -1 for draw/abort).</param>
    public MatchServerChatSession EndMatch(int losingTeam = -1)
    {
        ChatBuffer endMatch = new ();

        endMatch.WriteCommand(ChatProtocol.ChatServerToGameServer.NET_CHAT_GS_END_MATCH);
        endMatch.WriteInt32(losingTeam);

        Send(endMatch);

        return this;
    }

    /// <summary>
    ///     Checks if this server is available for a new match.
    /// </summary>
    public bool IsAvailable()
    {
        return Metadata.Status is ChatProtocol.ServerStatus.SERVER_STATUS_IDLE && WasRecentlyUsed() is false;
    }

    /// <summary>
    ///     Gets the full server name including location.
    /// </summary>
    public string GetFullServerName()
    {
        return $"{Metadata.Location ?? "Unknown"} - {Metadata.Name ?? $"Server {Metadata.ServerID}"}";
    }

    /// <summary>
    ///     Tracks whether the cleanup has already run for this session.
    ///     Required because the immediate (<see cref="Terminate"/>), dropped (<see cref="OnDisconnected"/>), and superseded (<see cref="Supersede"/>) paths can all be reached for the same session, and only one of them should take effect.
    /// </summary>
    private int CleanupCompleted;

    /// <summary>
    ///     Guards each change of a match server's entry in the pool together with the change of its match information which it brings, so that the changes of its match information are applied in the order of the changes of its entry.
    /// </summary>
    private static readonly Lock PoolChanges = new ();

    /// <summary>
    ///     The latest change of the match information of each match server, by its ID, after which its next change is applied.
    /// </summary>
    private static readonly Dictionary<int, Task> MatchInformationChanges = [];

    /// <summary>
    ///     Applies a change of the match information of the match server once its earlier changes have been applied, and returns it.
    ///     Must be called while <see cref="PoolChanges"/> is held, with the change of the match server's entry in the pool which brings it.
    /// </summary>
    private Task ChangeMatchInformation(int serverID, Func<IDatabase, Task> change)
    {
        Task earlierChanges = MatchInformationChanges.GetValueOrDefault(serverID) ?? Task.CompletedTask;

        IDatabase distributedCacheStore = ServiceProvider.GetRequiredService<IDatabase>();

        Task matchInformationChange = Task.Run(async () =>
        {
            await earlierChanges;

            try
            {
                await change(distributedCacheStore);
            }

            catch (Exception exception)
            {
                Log.Error(exception, @"Failed To Change The Match Information Of Match Server ID ""{MatchServerID}""", serverID);
            }
        });

        MatchInformationChanges[serverID] = matchInformationChange;

        return matchInformationChange;
    }

    /// <summary>
    ///     Makes this session the holder of its match server's entry in the pool, returning the session which held it before, if any, and the change which takes the expiry off the match information of the match server's newest match, which the close of an earlier connection started.
    ///     The session which held the entry before can announce no match any more, so the match which it was given is released, unless it was announced.
    /// </summary>
    public (MatchServerChatSession? ExistingSession, Task MatchInformationKept) RegisterInPool()
    {
        MatchServerChatSession? existingSession;
        Task matchInformationKept;

        lock (PoolChanges)
        {
            int serverID = Metadata.ServerID;

            Context.MatchServerChatSessions.TryGetValue(serverID, out existingSession);

            Context.MatchServerChatSessions[serverID] = this;

            matchInformationKept = ChangeMatchInformation(serverID, distributedCacheStore => distributedCacheStore.KeepMatchInformationOfNewestMatch(serverID));
        }

        if (existingSession is not null)
            MatchmakingService.ReleaseUnannouncedMatches(existingSession);

        return (existingSession, matchInformationKept);
    }

    /// <summary>
    ///     Removes this session from the in-memory pool, but only if the pool entry still maps to this exact session.
    ///     Returns whether this session was the current pool holder, so the caller tears down the shared host state (the distributed cache entry) only when this session genuinely owned it.
    ///     A session that has been superseded by a reconnecting one returns <see langword="false"/> and leaves the shared host state for its replacement.
    ///     Removing the current holder starts the expiry of the match information of its match server, which the match server's next accepted connection takes off its newest match again.
    ///     It also releases the match which the session was given, unless it was announced, because the session can announce no match any more.
    /// </summary>
    private bool RemoveFromPoolIfCurrentHolder()
    {
        // Use Interlocked To Guarantee The Body Runs At Most Once, Even Under Concurrent Disconnect Paths
        if (Interlocked.Exchange(ref CleanupCompleted, 1) is 1)
            return false;

        // If The Metadata Is NULL, The Handshake Never Completed And The Session Was Never Added To The Pool, So There Is Nothing To Clean Up
        if (Metadata is null)
            return false;

        bool removed;

        lock (PoolChanges)
        {
            int serverID = Metadata.ServerID;

            // Remove The Pool Entry Only If It Still Maps To This Exact Session
            removed = Context.MatchServerChatSessions.TryRemove(new KeyValuePair<int, MatchServerChatSession>(serverID, this));

            // The Match Server May Never Come Back To Send Statistics Or Start Another Match, So The Expiry Of Its Match Information Starts Now, Until Its Next Accepted Connection
            if (removed)
                ChangeMatchInformation(serverID, distributedCacheStore => distributedCacheStore.ExpireMatchInformationOfMatchServer(serverID));
        }

        if (removed)
        {
            Log.Information(@"Match Server ID ""{MatchServerID}"" Was Removed From The Match Server Pool", Metadata.ServerID);

            Terminal.Broadcast($"Match Server {Metadata.ServerID} Terminated", Terminal.ServersPerRegion());

            MatchmakingService.ReleaseUnannouncedMatches(this);

            return true;
        }

        // The Pool Entry No Longer Maps To This Session, So It Was Superseded By A Reconnecting Session Which Now Owns The Shared Host State
        Log.Debug(@"Match Server ID ""{MatchServerID}"" Was Already Superseded And Will Not Tear Down Shared Host State", Metadata.ServerID);

        return false;
    }

    /// <summary>
    ///     Tears down this session because the host is reconnecting and a replacement session has taken over its entry in the pool.
    ///     The socket is closed, but the shared host state (the distributed cache entry) is deliberately preserved for the replacement session, because the reconnecting host reuses its session cookie and the cache entry is what validates it.
    /// </summary>
    public void Supersede()
    {
        // Mark The Cleanup As Done So The Resulting OnDisconnected Leaves The Shared Host State For The Replacement Session
        Interlocked.Exchange(ref CleanupCompleted, 1);

        // Tear Down The Connection; The Stale Socket Is Force-Closed While The Shared Host State Is Preserved For The Replacement Session
        Disconnect();
    }

    /// <summary>
    ///     Performs an immediate, authoritative teardown of this session, reached on a KILLED status, a rejected handshake, or when the <see cref="StaleHostReaper"/> ends a hung session.
    ///     The match server is told to quit, and its distributed cache entry is removed right away, unless the entry no longer carries this session's cookie.
    ///     Only the connection is closed when this session is not the current pool holder, as after a rejected handshake, and when the match server may be hosting (see <see cref="MayBeHosting"/>), so that it can connect again and finish its match.
    ///     The distributed cache entry of a match server which may be hosting is left for the reaper to reconcile after its grace period, as it is when the connection drops (see <see cref="OnDisconnected"/>).
    ///     The connection is closed even when the distributed cache fails, because nothing else closes the connection of a session which is not in the pool any more.
    /// </summary>
    public async Task Terminate(IDatabase distributedCacheStore)
    {
        try
        {
            if (RemoveFromPoolIfCurrentHolder())
            {
                if (MayBeHosting())
                    Log.Information(@"The Connection Of Match Server ID ""{MatchServerID}"" Was Closed And Its Registration Was Kept, Because It May Be Hosting (Last Reported Status: ""{Status}"")", Metadata.ServerID, Metadata.Status);

                else
                    await QuitAndRemove(distributedCacheStore);
            }
        }

        finally
        {
            // Tear Down The Connection, Flushing Any Queued Frames (Such As The "quit" Remote Command) Before The Socket Is Closed
            await CloseGracefully();
        }
    }

    /// <summary>
    ///     Returns whether this session's match server may be hosting, as <see cref="MayBeHosting(int, ChatProtocol.ServerStatus)"/> tells from the last status which it reported on this session.
    ///     One which has reported none yet can have come back in the middle of its match, so it may be hosting too, and the reaper then decides by the status in its registration, which outlives its sessions.
    /// </summary>
    private bool MayBeHosting() => Metadata.Status is ChatProtocol.ServerStatus.SERVER_STATUS_UNKNOWN || MayBeHosting(Metadata.ServerID, Metadata.Status);

    /// <summary>
    ///     Returns whether a match server may be hosting a match, or a lobby with players in it, as far as its last recorded status tells.
    ///     A loading or active match server may be, and any other may still be hosting a match which it has announced, because an idle or sleeping status ends every match which was announced before it, so one which is left was announced after it.
    ///     A killed match server hosts nothing any more, whatever it announced.
    ///     No match server reports that it has crashed, because its process has ended by then, and its match with it, so that status alone does not say that it may be hosting.
    /// </summary>
    internal static bool MayBeHosting(int serverID, ChatProtocol.ServerStatus lastStatus) => lastStatus switch
    {
        ChatProtocol.ServerStatus.SERVER_STATUS_LOADING => true,
        ChatProtocol.ServerStatus.SERVER_STATUS_ACTIVE  => true,
        ChatProtocol.ServerStatus.SERVER_STATUS_KILLED  => false,
        _                                               => MatchmakingService.GetAnnouncedMatches(serverID).Any()
    };

    private async Task QuitAndRemove(IDatabase distributedCacheStore)
    {
        // Send The Quit Command While The Socket Is Still Open, And While The Registration Whose Session Cookie Signs It Is Still There
        if (IsConnected)
            await SendRemoteCommand(distributedCacheStore, "quit");

        // Await The Distributed Cache Removal Here So That Callers Which Immediately Register A Replacement Server Do Not Race The Removal
        RegistrationRemoval removal = await Remove(distributedCacheStore);

        if (removal is RegistrationRemoval.Removed)
            Log.Information(@"Match Server ID ""{MatchServerID}"" Was Terminated And Its Registration Was Removed", Metadata.ServerID);

        else
            Log.Information(@"Match Server ID ""{MatchServerID}"" Was Terminated And Its Registration Was Not Removed ({RegistrationRemoval}), Because It Was Gone Or No Longer Carried Its Session Cookie", Metadata.ServerID, removal);
    }

    /// <summary>
    ///     Invoked by the TCP transport after the underlying socket has been closed (graceful disconnect, network drop, crash, or keep-alive timeout).
    ///     On a dropped connection, it removes the in-memory session so the server is never selected for a match, but deliberately leaves the distributed cache entry in place for the <see cref="StaleHostReaper"/> to reconcile.
    ///     When <see cref="Terminate"/> has already torn the session down, there is nothing left for this method to do.
    /// </summary>
    protected override void OnDisconnected()
    {
        RemoveFromPoolIfCurrentHolder();

        /*
            The Session Is Removed From The In-Memory Pool (Which Excludes It From Match Selection), But The Distributed Cache Entry Is Left In Place
            A Dropped Connection Is Frequently A Brief Reconnect: The Host Reuses Its Session Cookie, And The Handshake Validates That Cookie Against The Cache Entry, So Tearing The Entry Down Here Would Reject The Reconnect
            If The Host Does Not Reconnect, The <see cref="StaleHostReaper"/> Reaps The Now-Sessionless Cache Entry After Its Grace Period
            The Match Server's Disconnect Message Ends The Session This Way Too, Because The Match Server Sends It Before Every Reconnection
            A Match Server Which Shuts Down Has Its Cache Entry Removed At Once By Its "shutdown" Request To The Master Server
         */

        base.OnDisconnected();
    }

    private async Task<RegistrationRemoval> Remove(IDatabase distributedCacheStore)
    {
        // Remove Match Server From The Distributed Cache
        return await distributedCacheStore.RemoveMatchServerByID(Metadata.ServerID, Metadata.SessionCookie);
    }
}
