namespace KONGOR.MasterServer.Extensions.Cache;

public static partial class DistributedCacheExtensions
{
    private const string MatchServerManagersKey = "MATCH-SERVER-MANAGERS";

    /// <summary>
    ///     Stores the match server manager's registration, replacing any previous one for its host account.
    ///     The registration is stored under the host account's name as the account stores it, whatever the letter case of the login, so that every read and write of the registration finds the same entry.
    /// </summary>
    public static async Task SetMatchServerManager(this IDatabase distributedCacheStore, MatchServerManager matchServerManager)
    {
        string serializedMatchServerManager = JsonSerializer.Serialize(matchServerManager);

        await distributedCacheStore.HashSetAsync(MatchServerManagersKey, [new HashEntry(matchServerManager.HostAccountName, serializedMatchServerManager)]);
    }

    public static async Task<List<MatchServerManager>> GetMatchServerManagers(this IDatabase distributedCacheStore)
    {
        HashEntry[] serializedMatchServerManagers = await distributedCacheStore.HashGetAllAsync(MatchServerManagersKey);

        List<MatchServerManager> matchServerManagers = [.. serializedMatchServerManagers
            .Select(entry => JsonSerializer.Deserialize<MatchServerManager>(entry.Value.ToString())).OfType<MatchServerManager>()];

        return matchServerManagers;
    }

    public static async Task<MatchServerManager?> GetMatchServerManagerByIPAddress(this IDatabase distributedCacheStore, string ipAddress)
    {
        HashEntry[] serializedMatchServerManagers = await distributedCacheStore.HashGetAllAsync(MatchServerManagersKey);

        List<MatchServerManager> matchServerManagers = [.. serializedMatchServerManagers
            .Select(entry => JsonSerializer.Deserialize<MatchServerManager>(entry.Value.ToString())).OfType<MatchServerManager>()];

        MatchServerManager? matchServerManager = matchServerManagers.SingleOrDefault(manager => manager.IPAddress.Equals(ipAddress));

        return matchServerManager;
    }

    public static async Task<MatchServerManager?> GetMatchServerManagerBySessionCookie(this IDatabase distributedCacheStore, string sessionCookie)
    {
        HashEntry[] serializedMatchServerManagers = await distributedCacheStore.HashGetAllAsync(MatchServerManagersKey);

        List<MatchServerManager> matchServerManagers = [.. serializedMatchServerManagers
            .Select(entry => JsonSerializer.Deserialize<MatchServerManager>(entry.Value.ToString())).OfType<MatchServerManager>()];

        MatchServerManager? matchServerManager = matchServerManagers.SingleOrDefault(manager => manager.Cookie.Equals(sessionCookie));

        return matchServerManager;
    }

    public static async Task<List<MatchServerManager>> GetMatchServerManagersByAccountName(this IDatabase distributedCacheStore, string hostAccountName)
    {
        List<MatchServerManager> matchServerManagers = [];

        IAsyncEnumerable<HashEntry> scanResult = distributedCacheStore.HashScanAsync(MatchServerManagersKey, pattern: hostAccountName, pageSize: int.MaxValue);

        await foreach (HashEntry entry in scanResult)
        {
            string serializedMatchServerManager = entry.Value.ToString();

            MatchServerManager matchServerManager = JsonSerializer.Deserialize<MatchServerManager>(serializedMatchServerManager)
                ?? throw new NullReferenceException($@"Unable To Deserialize Match Server Manager With Key ""{entry.Name}""");

            matchServerManagers.Add(matchServerManager);
        }

        return matchServerManagers;
    }

    public static async Task<MatchServerManager?> GetMatchServerManagerByID(this IDatabase distributedCacheStore, int serverManagerID)
    {
        HashEntry[] serializedMatchServerManagers = await distributedCacheStore.HashGetAllAsync(MatchServerManagersKey);

        List<MatchServerManager> matchServerManagers = [.. serializedMatchServerManagers
            .Select(entry => JsonSerializer.Deserialize<MatchServerManager>(entry.Value.ToString())).OfType<MatchServerManager>()];

        MatchServerManager? matchServerManager = matchServerManagers.SingleOrDefault(manager => manager.ID == serverManagerID);

        return matchServerManager;
    }

    /// <summary>
    ///     Removes the match server manager's registration, but only while it still carries the session cookie with which it was read, so that a match server manager which registered again in the meantime keeps its new registration.
    /// </summary>
    public static async Task<RegistrationRemoval> RemoveMatchServerManagerRegistration(this IDatabase distributedCacheStore, MatchServerManager matchServerManager)
    {
        // Remove Only The Manager's Own Cache Entry; Its Match Servers Are Independent Hosts With Their Own Chat Sessions, And Are Reaped On Their Own Liveness (Sessionless Past The Grace Period, Or A Stale Status Heartbeat)
        // A Manager Going Away Must Not Tear Down Its Still-Live Servers, Which Would Otherwise Interrupt In-Progress Matches Whenever The Manager Merely Reconnects After A Transient Disconnect
        // The Same Holds For Its Copy-On-Write Master, A Non-Joinable Match Server Which The Manager Keeps Forking Its Match Servers From, And Which Is Reaped Once Its Heartbeat Is Stale
        return await distributedCacheStore.RemoveRegistrationWhichCarriesSessionCookie<MatchServerManager>(MatchServerManagersKey, matchServerManager.HostAccountName, matchServerManager.Cookie, registration => registration.Cookie);
    }

    private const string MatchServersKey = "MATCH-SERVERS";

    /// <summary>
    ///     Stores the match server's registration, replacing any previous one for its host account and server instance.
    ///     The registration is stored under the host account's name as the account stores it, whatever the letter case of the login, so that every read and write of the registration finds the same entry.
    /// </summary>
    public static async Task SetMatchServer(this IDatabase distributedCacheStore, MatchServer matchServer)
    {
        string serializedMatchServer = JsonSerializer.Serialize(matchServer);

        await distributedCacheStore.HashSetAsync(MatchServersKey, [new HashEntry(ConstructMatchServerField(matchServer), serializedMatchServer)]);
    }

    /// <summary>
    ///     Stores the match server's changed registration, but only while the stored one still carries the session cookie with which it was read, so that a match server which registered again in the meantime keeps its new registration, and one which shut down stays unregistered.
    ///     Returns whether the changed registration was stored.
    /// </summary>
    public static async Task<bool> UpdateMatchServerRegistration(this IDatabase distributedCacheStore, MatchServer matchServer)
        => await distributedCacheStore.UpdateRegistrationWhichCarriesSessionCookie(MatchServersKey, ConstructMatchServerField(matchServer), matchServer, registration => registration.Cookie);

    /// <summary>
    ///     Constructs the field of the match server's registration, from its host account's name and its server instance.
    /// </summary>
    private static string ConstructMatchServerField(MatchServer matchServer) => $"{matchServer.HostAccountName}:{matchServer.Instance}";

    public static async Task<List<MatchServer>> GetMatchServers(this IDatabase distributedCacheStore)
    {
        HashEntry[] serializedMatchServers = await distributedCacheStore.HashGetAllAsync(MatchServersKey);

        List<MatchServer> matchServers = [.. serializedMatchServers
            .Select(entry => JsonSerializer.Deserialize<MatchServer>(entry.Value.ToString())).OfType<MatchServer>()];

        return matchServers;
    }

    public static async Task<MatchServer?> GetMatchServerByIPAddressAndPort(this IDatabase distributedCacheStore, string ipAddress, int port)
    {
        HashEntry[] serializedMatchServers = await distributedCacheStore.HashGetAllAsync(MatchServersKey);

        List<MatchServer> matchServers = [.. serializedMatchServers
            .Select(entry => JsonSerializer.Deserialize<MatchServer>(entry.Value.ToString())).OfType<MatchServer>()];

        MatchServer? matchServer = matchServers.SingleOrDefault(server => server.IPAddress.Equals(ipAddress) && server.Port == port);

        return matchServer;
    }

    public static async Task<MatchServer?> GetMatchServerBySessionCookie(this IDatabase distributedCacheStore, string sessionCookie)
    {
        HashEntry[] serializedMatchServers = await distributedCacheStore.HashGetAllAsync(MatchServersKey);

        List<MatchServer> matchServers = [.. serializedMatchServers
            .Select(entry => JsonSerializer.Deserialize<MatchServer>(entry.Value.ToString())).OfType<MatchServer>()];

        MatchServer? matchServer = matchServers.SingleOrDefault(server => server.Cookie.Equals(sessionCookie));

        return matchServer;
    }

    public static async Task<List<MatchServer>> GetMatchServersByAccountName(this IDatabase distributedCacheStore, string hostAccountName)
    {
        List<MatchServer> matchServers = [];

        IAsyncEnumerable<HashEntry> scanResult = distributedCacheStore.HashScanAsync(MatchServersKey, pattern: $"{hostAccountName}:*", pageSize: int.MaxValue);

        await foreach (HashEntry entry in scanResult)
        {
            string serializedMatchServer = entry.Value.ToString();

            MatchServer matchServer = JsonSerializer.Deserialize<MatchServer>(serializedMatchServer)
                ?? throw new NullReferenceException($@"Unable To Deserialize Match Server With Key ""{entry.Name}""");

            matchServers.Add(matchServer);
        }

        return matchServers;
    }

    public static async Task<MatchServer?> GetMatchServerByID(this IDatabase distributedCacheStore, int serverID)
    {
        HashEntry[] serializedMatchServers = await distributedCacheStore.HashGetAllAsync(MatchServersKey);

        List<MatchServer> matchServers = [.. serializedMatchServers
            .Select(entry => JsonSerializer.Deserialize<MatchServer>(entry.Value.ToString())).OfType<MatchServer>()];

        MatchServer? matchServer = matchServers.SingleOrDefault(server => server.ID == serverID);

        return matchServer;
    }

    /// <summary>
    ///     Removes the registration of the match server with the server ID, as <see cref="RemoveMatchServerRegistration"/> does, and only while it carries the session cookie, when there is one.
    /// </summary>
    public static async Task<RegistrationRemoval> RemoveMatchServerByID(this IDatabase distributedCacheStore, int serverID, string? sessionCookie = null)
    {
        MatchServer? matchServer = await distributedCacheStore.GetMatchServerByID(serverID);

        if (matchServer is null)
        {
            // A Match Lock Must Never Outlive Its Match Server, So The Server's Locks Are Lifted Even When Its Cache Entry Is Already Gone
            await distributedCacheStore.RemoveMatchLocksForServer(serverID);

            return RegistrationRemoval.AlreadyRemoved;
        }

        if (sessionCookie is not null && matchServer.Cookie.Equals(sessionCookie) is false)
            return RegistrationRemoval.Replaced;

        return await distributedCacheStore.RemoveMatchServerRegistration(matchServer);
    }

    /// <summary>
    ///     Removes the match server's registration, but only while it still carries the session cookie with which it was read, so that a match server which registered again under the same server ID in the meantime keeps its new registration.
    ///     Its match locks are lifted, and it is removed from its manager's list, only while no registration has taken its server ID since, so that a match server which registers again in the meantime, as one does after every match, keeps both.
    /// </summary>
    public static async Task<RegistrationRemoval> RemoveMatchServerRegistration(this IDatabase distributedCacheStore, MatchServer matchServer)
    {
        string matchServerField = ConstructMatchServerField(matchServer);

        RegistrationRemoval removal = await distributedCacheStore.RemoveRegistrationWhichCarriesSessionCookie<MatchServer>(MatchServersKey, matchServerField, matchServer.Cookie, registration => registration.Cookie);

        if (removal is not RegistrationRemoval.Removed)
            return removal;

        await distributedCacheStore.RemoveMatchLocksForServer(matchServer.ID, removalCondition: Condition.HashNotExists(MatchServersKey, matchServerField));

        await distributedCacheStore.RemoveMatchServerFromItsManager(matchServer);

        return removal;
    }

    /// <summary>
    ///     The distributed cache pub/sub channel on which the shutdown of a match server is published by the master server, once it has removed the match server's registration, and consumed by the chat server.
    ///     Used to release the match which the match server was given but has not announced, because a match server requests its shutdown from the master server alone.
    /// </summary>
    public const string MatchServerShutdownChannel = "MATCH-SERVER-SHUTDOWN";

    /// <summary>
    ///     Publishes the shutdown of a match server on <see cref="MatchServerShutdownChannel"/>.
    ///     The payload is the server ID of the match server.
    /// </summary>
    public static async Task PublishMatchServerShutdown(this IDatabase distributedCacheStore, int serverID)
        => await distributedCacheStore.Multiplexer.GetSubscriber().PublishAsync(RedisChannel.Literal(MatchServerShutdownChannel), serverID);

    /// <summary>
    ///     Deletes the field of the hash while its registration carries the session cookie, conditioned on the field being exactly what was read, so that a registration which replaced it after the read is never deleted.
    ///     A write which keeps the session cookie, such as a status update or a heartbeat, makes the delete fail its condition, so the registration is read again and the delete tried again, for as long as the registration carries the session cookie.
    /// </summary>
    private static async Task<RegistrationRemoval> RemoveRegistrationWhichCarriesSessionCookie<TRegistration>(this IDatabase distributedCacheStore, RedisKey key, RedisValue field, string sessionCookie, Func<TRegistration, string> getSessionCookie)
    {
        while (true)
        {
            RedisValue serializedRegistration = await distributedCacheStore.HashGetAsync(key, field);

            if (serializedRegistration.IsNull)
                return RegistrationRemoval.AlreadyRemoved;

            TRegistration? registration = JsonSerializer.Deserialize<TRegistration>(serializedRegistration.ToString());

            if (registration is null || getSessionCookie(registration).Equals(sessionCookie) is false)
                return RegistrationRemoval.Replaced;

            ITransaction transaction = distributedCacheStore.CreateTransaction();

            transaction.AddCondition(Condition.HashEqual(key, field, serializedRegistration));

            _ = transaction.HashDeleteAsync(key, field);

            if (await transaction.ExecuteAsync())
                return RegistrationRemoval.Removed;
        }
    }

    /// <summary>
    ///     Replaces the registration in the field of the hash with the changed one while it carries the same session cookie, on the same condition and with the same retries as <see cref="RemoveRegistrationWhichCarriesSessionCookie"/>, and returns whether it was replaced.
    /// </summary>
    private static async Task<bool> UpdateRegistrationWhichCarriesSessionCookie<TRegistration>(this IDatabase distributedCacheStore, RedisKey key, RedisValue field, TRegistration changedRegistration, Func<TRegistration, string> getSessionCookie)
    {
        while (true)
        {
            RedisValue serializedRegistration = await distributedCacheStore.HashGetAsync(key, field);

            if (serializedRegistration.IsNull)
                return false;

            TRegistration? registration = JsonSerializer.Deserialize<TRegistration>(serializedRegistration.ToString());

            if (registration is null || getSessionCookie(registration).Equals(getSessionCookie(changedRegistration)) is false)
                return false;

            ITransaction transaction = distributedCacheStore.CreateTransaction();

            transaction.AddCondition(Condition.HashEqual(key, field, serializedRegistration));

            _ = transaction.HashSetAsync(key, field, JsonSerializer.Serialize(changedRegistration));

            if (await transaction.ExecuteAsync())
                return true;
        }
    }

    /// <summary>
    ///     Adds the match server to the list of the manager which registered it, unless it is already there, and is tried again after any other change of the manager, so that a manager which registers again in the meantime keeps its new registration and lists the match server too.
    /// </summary>
    public static async Task AddMatchServerToItsManager(this IDatabase distributedCacheStore, MatchServer matchServer)
    {
        while (true)
        {
            // A Manager Is Registered Under The Host Account Of Its Match Servers
            RedisValue serializedMatchServerManager = await distributedCacheStore.HashGetAsync(MatchServerManagersKey, matchServer.HostAccountName);

            if (serializedMatchServerManager.IsNull)
                return;

            MatchServerManager? matchServerManager = JsonSerializer.Deserialize<MatchServerManager>(serializedMatchServerManager.ToString());

            if (matchServerManager is null || matchServerManager.ID != matchServer.MatchServerManagerID || matchServerManager.MatchServerIDs.Add(matchServer.ID) is false)
                return;

            ITransaction transaction = distributedCacheStore.CreateTransaction();

            transaction.AddCondition(Condition.HashEqual(MatchServerManagersKey, matchServer.HostAccountName, serializedMatchServerManager));

            _ = transaction.HashSetAsync(MatchServerManagersKey, matchServer.HostAccountName, JsonSerializer.Serialize(matchServerManager));

            if (await transaction.ExecuteAsync())
                return;
        }
    }

    private static async Task RemoveMatchServerFromItsManager(this IDatabase distributedCacheStore, MatchServer matchServer)
    {
        // Keep The Owning Manager's Child List Consistent By Removing This Server From It And Persisting The Change
        // The Manager Is Left In Place Even When Its Last Server Is Removed, Because A Manager Legitimately Has No Servers While It Is Starting Up Or Respawning Them
        // An Idle Manager With No Live Session Is Reaped Separately On Its Own Liveness
        if (matchServer.MatchServerManagerID is not int matchServerManagerID)
            return;

        string matchServerField = ConstructMatchServerField(matchServer);

        // The Change Is Written Only While No Registration Holds The Server ID, So That A Match Server Which Registered Again Under It In The Meantime Keeps Its Place In The List, And Is Tried Again After Any Other Change Of The Manager
        while (await distributedCacheStore.HashExistsAsync(MatchServersKey, matchServerField) is false)
        {
            // A Manager Is Registered Under The Host Account Of Its Match Servers
            RedisValue serializedMatchServerManager = await distributedCacheStore.HashGetAsync(MatchServerManagersKey, matchServer.HostAccountName);

            if (serializedMatchServerManager.IsNull)
                return;

            MatchServerManager? matchServerManager = JsonSerializer.Deserialize<MatchServerManager>(serializedMatchServerManager.ToString());

            if (matchServerManager is null || matchServerManager.ID != matchServerManagerID || matchServerManager.MatchServerIDs.Remove(matchServer.ID) is false)
                return;

            ITransaction transaction = distributedCacheStore.CreateTransaction();

            transaction.AddCondition(Condition.HashEqual(MatchServerManagersKey, matchServer.HostAccountName, serializedMatchServerManager));
            transaction.AddCondition(Condition.HashNotExists(MatchServersKey, matchServerField));

            _ = transaction.HashSetAsync(MatchServerManagersKey, matchServer.HostAccountName, JsonSerializer.Serialize(matchServerManager));

            if (await transaction.ExecuteAsync())
                return;
        }
    }

    private const string CopyOnWriteMastersKey = "COPY-ON-WRITE-MASTERS";

    /// <summary>
    ///     Stores the copy-on-write master (HON's "cowmaster") which a Linux match server manager forks its match servers from.
    ///     A match server manager runs a single copy-on-write master, so the copy-on-write master is keyed by the host account name and replaces any previous one.
    ///     Copy-on-write masters are stored apart from the match servers, so that no server list, matchmaking, or match server look-up ever finds one.
    /// </summary>
    public static async Task SetCopyOnWriteMaster(this IDatabase distributedCacheStore, CopyOnWriteMaster copyOnWriteMaster)
    {
        string serializedCopyOnWriteMaster = JsonSerializer.Serialize(copyOnWriteMaster);

        await distributedCacheStore.HashSetAsync(CopyOnWriteMastersKey, [new HashEntry(copyOnWriteMaster.HostAccountName, serializedCopyOnWriteMaster)]);
    }

    /// <summary>
    ///     Stores the copy-on-write master's changed registration, but only while the stored one still carries the session cookie with which it was read, so that a copy-on-write master which registered again in the meantime keeps its new registration, and one which shut down stays unregistered.
    ///     Returns whether the changed registration was stored.
    /// </summary>
    public static async Task<bool> UpdateCopyOnWriteMasterRegistration(this IDatabase distributedCacheStore, CopyOnWriteMaster copyOnWriteMaster)
        => await distributedCacheStore.UpdateRegistrationWhichCarriesSessionCookie(CopyOnWriteMastersKey, copyOnWriteMaster.HostAccountName, copyOnWriteMaster, registration => registration.Cookie);

    public static async Task<List<CopyOnWriteMaster>> GetCopyOnWriteMasters(this IDatabase distributedCacheStore)
    {
        HashEntry[] serializedCopyOnWriteMasters = await distributedCacheStore.HashGetAllAsync(CopyOnWriteMastersKey);

        List<CopyOnWriteMaster> copyOnWriteMasters = [.. serializedCopyOnWriteMasters
            .Select(entry => JsonSerializer.Deserialize<CopyOnWriteMaster>(entry.Value.ToString())).OfType<CopyOnWriteMaster>()];

        return copyOnWriteMasters;
    }

    public static async Task<CopyOnWriteMaster?> GetCopyOnWriteMasterBySessionCookie(this IDatabase distributedCacheStore, string sessionCookie)
    {
        List<CopyOnWriteMaster> copyOnWriteMasters = await distributedCacheStore.GetCopyOnWriteMasters();

        CopyOnWriteMaster? copyOnWriteMaster = copyOnWriteMasters.SingleOrDefault(master => master.Cookie.Equals(sessionCookie));

        return copyOnWriteMaster;
    }

    /// <summary>
    ///     Removes the copy-on-write master of the host account, which happens once its heartbeat is stale, because it has no chat session to show that it is still running.
    /// </summary>
    public static async Task RemoveCopyOnWriteMaster(this IDatabase distributedCacheStore, string hostAccountName)
        => await distributedCacheStore.HashDeleteAsync(CopyOnWriteMastersKey, hostAccountName);

    /// <summary>
    ///     Removes the copy-on-write master's registration, but only while it still carries the session cookie with which it was read, so that a copy-on-write master which registered again for the same host account in the meantime keeps its new registration.
    /// </summary>
    public static async Task<RegistrationRemoval> RemoveCopyOnWriteMasterRegistration(this IDatabase distributedCacheStore, CopyOnWriteMaster copyOnWriteMaster)
        => await distributedCacheStore.RemoveRegistrationWhichCarriesSessionCookie<CopyOnWriteMaster>(CopyOnWriteMastersKey, copyOnWriteMaster.HostAccountName, copyOnWriteMaster.Cookie, registration => registration.Cookie);

    internal static string ConstructMatchInformationKey(int matchID) => $@"MATCH-INFORMATION:[""{matchID}""]";

    /// <summary>
    ///     How long the match information of a match is kept once its match server has started its next match, which shows that the match has ended, or once the chat connection of its match server has closed, so that a leaver report which the match server sends again after a reconnection still finds the match.
    /// </summary>
    private static readonly TimeSpan MatchInformationLifetimeAfterTheMatch = TimeSpan.FromHours(1);

    /// <summary>
    ///     Stores match information in the cache.
    ///     The match information of a new match never expires, because a match has no time limit, and its kind must be known for every leaver report, however late in the match.
    ///     It is removed once the statistics of the match have been stored, and it expires once the match server has started its next match, so that the match information of a match which never sends statistics does not outlive the server's next match.
    ///     It also expires once the chat connection of the match server has closed, so that it does not outlive a match server which never comes back, but the match server's next accepted connection takes the expiry off the match information of its newest match, which may still be in progress.
    ///     Storing it again, as every heartbeat of the match server does, keeps its expiry, if it has one.
    /// </summary>
    public static async Task SetMatchInformation(this IDatabase distributedCacheStore, MatchInformation matchInformation)
    {
        string serializedMatchInformation = JsonSerializer.Serialize(matchInformation);

        await distributedCacheStore.StringSetAsync(ConstructMatchInformationKey(matchInformation.MatchID), serializedMatchInformation, Expiration.KeepTtl);
    }

    /// <summary>
    ///     Makes the match information of every match which the match server has hosted expire, once <see cref="MatchInformationLifetimeAfterTheMatch"/> has passed, because a match server hosts one match at a time, so its next match shows that they have ended, and because a match server whose chat connection has closed may never come back to end them.
    ///     Match information which already expires keeps its expiry, so that a later match never extends the life of an earlier one.
    /// </summary>
    public static async Task ExpireMatchInformationOfMatchServer(this IDatabase distributedCacheStore, int serverID)
    {
        foreach ((RedisKey key, _) in await distributedCacheStore.GetMatchInformationEntriesByMatchServerID(serverID))
            await distributedCacheStore.KeyExpireAsync(key, MatchInformationLifetimeAfterTheMatch, ExpireWhen.HasNoExpiry);
    }

    /// <summary>
    ///     Takes the expiry off the match information of the newest match which the match server has hosted, the only one which can still be in progress, because the match may have gone on while the chat connection of the match server was closed.
    ///     The match information of its earlier matches keeps its expiry.
    /// </summary>
    public static async Task KeepMatchInformationOfNewestMatch(this IDatabase distributedCacheStore, int serverID)
    {
        List<(RedisKey Key, MatchInformation MatchInformation)> entries = await distributedCacheStore.GetMatchInformationEntriesByMatchServerID(serverID);

        if (entries.Count is 0)
            return;

        (RedisKey newestKey, _) = entries.MaxBy(entry => entry.MatchInformation.TimestampStarted);

        await distributedCacheStore.KeyPersistAsync(newestKey);
    }

    /// <summary>
    ///     Retrieves match information from the cache by match ID.
    ///     Returns <see langword="null"/> if no match information is found for the given match ID.
    /// </summary>
    public static async Task<MatchInformation?> GetMatchInformation(this IDatabase distributedCacheStore, int matchID)
    {
        RedisValue cachedValue = await distributedCacheStore.StringGetAsync(ConstructMatchInformationKey(matchID));

        return cachedValue.IsNullOrEmpty ? null : JsonSerializer.Deserialize<MatchInformation>(cachedValue.ToString());
    }

    /// <summary>
    ///     Retrieves the match information associated with the specified match server ID from the distributed cache.
    ///     If multiple match entries exist for the same server ID (e.g. due to cache entries for previous matches on the same server which have not yet expired), the most recently started match is returned.
    /// </summary>
    public static async Task<MatchInformation?> GetMatchInformationByMatchServerID(this IDatabase distributedCacheStore, int serverID)
    {
        List<(RedisKey Key, MatchInformation MatchInformation)> entries = await distributedCacheStore.GetMatchInformationEntriesByMatchServerID(serverID);

        return entries.Select(entry => entry.MatchInformation).OrderByDescending(match => match.TimestampStarted).FirstOrDefault();
    }

    /// <summary>
    ///     Retrieves the match information of every match on the specified match server which is still in the distributed cache, each with its key.
    /// </summary>
    private static async Task<List<(RedisKey Key, MatchInformation MatchInformation)>> GetMatchInformationEntriesByMatchServerID(this IDatabase distributedCacheStore, int serverID)
    {
        EndPoint endPoint = distributedCacheStore.Multiplexer.GetEndPoints().Single();

        IServer server = distributedCacheStore.Multiplexer.GetServer(endPoint);

        List<(RedisKey Key, MatchInformation MatchInformation)> entries = [];

        foreach (RedisKey key in server.Keys(pattern: "MATCH-INFORMATION:*"))
        {
            RedisValue cachedValue = await distributedCacheStore.StringGetAsync(key);

            if (cachedValue.IsNullOrEmpty is false)
            {
                MatchInformation? matchInformation = JsonSerializer.Deserialize<MatchInformation>(cachedValue.ToString());

                if (matchInformation is not null && matchInformation.ServerID == serverID)
                {
                    entries.Add((key, matchInformation));
                }
            }
        }

        return entries;
    }

    public static async Task<MatchInformation?> GetMatchInformationByMatchServerSessionCookie(this IDatabase distributedCacheStore, string sessionCookie)
    {
        MatchServer? matchServer = await distributedCacheStore.GetMatchServerBySessionCookie(sessionCookie);

        if (matchServer is null) return null;

        return await distributedCacheStore.GetMatchInformationByMatchServerID(matchServer.ID);
    }

    /// <summary>
    ///     Removes match information from the cache.
    ///     Called after match statistics have been submitted and the match information snapshot has been persisted to the database.
    ///     From this point forward, the database snapshot is the single source of truth for match information.
    /// </summary>
    public static async Task RemoveMatchInformation(this IDatabase distributedCacheStore, int matchID)
        => await distributedCacheStore.KeyDeleteAsync(ConstructMatchInformationKey(matchID));
}
