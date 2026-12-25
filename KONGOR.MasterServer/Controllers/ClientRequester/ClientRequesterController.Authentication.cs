namespace KONGOR.MasterServer.Controllers.ClientRequester;

public partial class ClientRequesterController
{
    private async Task<IActionResult> HandlePreAuthentication()
    {
        string? accountName = Request.Form["login"];

        if (accountName is null)
            return NotFound(PhpSerialization.Serialize(new SRPAuthenticationFailureResponse(SRPAuthenticationFailureReason.MissingLoginIdentifier)));

        string? clientPublicEphemeral = Request.Form["A"];

        if (clientPublicEphemeral is null)
            return BadRequest(PhpSerialization.Serialize(new SRPAuthenticationFailureResponse(SRPAuthenticationFailureReason.MissingClientPublicEphemeral)));

        string? systemInformation = Request.Form["SysInfo"];

        if (systemInformation is null)
            return BadRequest(PhpSerialization.Serialize(new SRPAuthenticationFailureResponse(SRPAuthenticationFailureReason.MissingSystemInformation)));

        // Despite The C# ".Equals" Looking Ordinal, This Translates To A Plain SQL Equality, And SQL Server's Default Collation Is Case-Insensitive, So Any Casing Variant Of A Registered Account Name Matches Here
        // Authentication Therefore Succeeds Regardless Of The Submitted Casing; Any Propagation Beyond This Method Must Use The Canonical "account.Name" Rather Than The User-Supplied "accountName" To Avoid Leaking The Caller's Casing Downstream
        Account? account = await MerrickContext.Accounts
            .Include(account => account.User)
            .Include(account => account.Clan)
            .SingleOrDefaultAsync(account => account.Name.Equals(accountName));

        if (account is null)
            return NotFound(PhpSerialization.Serialize(new SRPAuthenticationFailureResponse(SRPAuthenticationFailureReason.AccountNotFound)));

        if (account.Type is AccountType.Disabled)
            return Unauthorized(PhpSerialization.Serialize(new SRPAuthenticationFailureResponse(SRPAuthenticationFailureReason.AccountIsDisabled, account.NameWithClanTag)));

        User user = account.User;

        string authenticationSessionSalt = SRPAuthenticationSessionDataStageOne.GenerateSRPSessionSalt();

        string verifier = SRPAuthenticationSessionDataStageOne.ComputeVerifier(authenticationSessionSalt, accountName, user.SRPPasswordHash);

        (string serverPrivateEphemeral, string serverPublicEphemeral) = SRPAuthenticationSessionDataStageOne.ComputeServerEphemeral(verifier);

        SRPAuthenticationSessionDataStageOne data = new ()
        {
            LoginIdentifier = accountName,
            SessionSalt = authenticationSessionSalt,
            PasswordSalt = user.SRPPasswordSalt,
            PasswordHash = user.SRPPasswordHash,
            ClientPublicEphemeral = clientPublicEphemeral,
            Verifier = verifier,
            ServerPrivateEphemeral = serverPrivateEphemeral,
            ServerPublicEphemeral = serverPublicEphemeral
        };

        await DistributedCache.SetSRPAuthenticationSessionData(accountName, data);
        await DistributedCache.SetSRPAuthenticationSystemInformation(accountName, systemInformation);

        return Ok(PhpSerialization.Serialize(new SRPAuthenticationResponseStageOne(data)));
    }

    private async Task<IActionResult> HandleSRPAuthentication()
    {
        string? accountName = Request.Form["login"];

        if (accountName is null)
            return NotFound(PhpSerialization.Serialize(new SRPAuthenticationFailureResponse(SRPAuthenticationFailureReason.MissingLoginIdentifier)));

        string? clientProof = Request.Form["proof"];

        if (clientProof is null)
            return BadRequest(PhpSerialization.Serialize(new SRPAuthenticationFailureResponse(SRPAuthenticationFailureReason.MissingSRPClientProof)));

        string? operatingSystemType = Request.Form["OSType"];

        if (operatingSystemType is null)
            return BadRequest(PhpSerialization.Serialize(new SRPAuthenticationFailureResponse(SRPAuthenticationFailureReason.MissingOperatingSystemType)));

        string? majorVersion = Request.Form["MajorVersion"];

        if (majorVersion is null)
            return BadRequest(PhpSerialization.Serialize(new SRPAuthenticationFailureResponse(SRPAuthenticationFailureReason.MissingMajorVersion)));

        string? minorVersion = Request.Form["MinorVersion"];

        if (minorVersion is null)
            return BadRequest(PhpSerialization.Serialize(new SRPAuthenticationFailureResponse(SRPAuthenticationFailureReason.MissingMinorVersion)));

        string? microVersion = Request.Form["MicroVersion"];

        if (microVersion is null)
            return BadRequest(PhpSerialization.Serialize(new SRPAuthenticationFailureResponse(SRPAuthenticationFailureReason.MissingMicroVersion)));

        string? systemInformationHashes = Request.Form["SysInfo"];

        if (systemInformationHashes is null)
            return BadRequest(PhpSerialization.Serialize(new SRPAuthenticationFailureResponse(SRPAuthenticationFailureReason.MissingSystemInformation)));

        SRPAuthenticationSessionDataStageOne? stageOneData = await DistributedCache.GetSRPAuthenticationSessionData(accountName);

        if (stageOneData is null)
        {
            Logger.LogError($@"[BUG] Unable To Retrieve Cached SRP Authentication Session Data For Account Name ""{accountName}""");

            return UnprocessableEntity(PhpSerialization.Serialize(new SRPAuthenticationFailureResponse(SRPAuthenticationFailureReason.MissingCachedSRPData)));
        }

        await DistributedCache.RemoveSRPAuthenticationSessionData(accountName);

        string? systemInformation = await DistributedCache.GetSRPAuthenticationSystemInformation(accountName);

        if (systemInformation is null)
        {
            Logger.LogError($@"[BUG] Unable To Retrieve Cached System Information For Account Name ""{accountName}""");

            return UnprocessableEntity(PhpSerialization.Serialize(new SRPAuthenticationFailureResponse(SRPAuthenticationFailureReason.MissingSystemInformation)));
        }

        await DistributedCache.RemoveSRPAuthenticationSystemInformation(accountName);

        SRPAuthenticationSessionDataStageTwo stageTwoData = new (stageOneData, clientProof);

        string? serverProof = stageTwoData.ServerProof;

        if (serverProof is null)
            return Unauthorized(PhpSerialization.Serialize(new SRPAuthenticationFailureResponse(SRPAuthenticationFailureReason.IncorrectPassword)));

        // Despite The C# ".Equals" Looking Ordinal, This Translates To A Plain SQL Equality, And SQL Server's Default Collation Is Case-Insensitive, So Any Casing Variant Of A Registered Account Name Matches Here
        // Authentication Therefore Succeeds Regardless Of The Submitted Casing; Any Propagation Beyond This Method Must Use The Canonical "account.Name" Rather Than The User-Supplied "accountName" To Avoid Leaking The Caller's Casing Downstream
        Account? account = await MerrickContext.Accounts
            .Include(account => account.User).ThenInclude(user => user.Accounts)
            .Include(account => account.Clan).ThenInclude(clan => clan!.Members)
            .Include(account => account.BannedPeers)
            .Include(account => account.FriendedPeers)
            .Include(account => account.IgnoredPeers)
            .SingleOrDefaultAsync(account => account.Name.Equals(accountName));

        if (account is null)
            return NotFound(PhpSerialization.Serialize(new SRPAuthenticationFailureResponse(SRPAuthenticationFailureReason.AccountNotFound)));

        if (account.Type is AccountType.ServerHost)
            return Unauthorized(PhpSerialization.Serialize(new SRPAuthenticationFailureResponse(SRPAuthenticationFailureReason.IsServerHostingAccount)));

        if (Request.HttpContext.Connection.RemoteIpAddress is null)
        {
            Logger.LogError($@"[BUG] Remote IP Address For Account Name ""{accountName}"" Is NULL");

            return UnprocessableEntity(PhpSerialization.Serialize(new SRPAuthenticationFailureResponse(SRPAuthenticationFailureReason.MissingIPAddress)));
        }

        string remoteIPAddress = Request.HttpContext.Connection.RemoteIpAddress.MapToIPv4().ToString();

        StringValues agent = Request.Headers.UserAgent;

        // A User Agent That Does Not Have The Game's Shape Learns Nothing About The Version NEXUS Expects
        if (UserAgentHandlers.TryGetVersion(agent, out string? version) is false)
        {
            Logger.LogError($@"Account ""{account.NameWithClanTag}"" Has Made A Request To Log In Using Unexpected User Agent ""{agent}""");

            return BadRequest(PhpSerialization.Serialize(new SRPAuthenticationFailureResponse(SRPAuthenticationFailureReason.UnexpectedUserAgent)));
        }

        // The Game Client Must Run The Distributions' Version, Which Is The Only Version NEXUS Accepts
        if (version.Equals(Distributions.Version) is false)
        {
            Logger.LogWarning(@"Account ""{AccountName}"" Has Made A Request To Log In At Version ""{Version}"", Which Is Not The Expected Version ""{ExpectedVersion}""", account.NameWithClanTag, version, Distributions.Version);

            return BadRequest(PhpSerialization.Serialize(new SRPAuthenticationFailureResponse(SRPAuthenticationFailureReason.UnexpectedVersion, version: version)));
        }

        if (account.IPAddressCollection.Contains(remoteIPAddress).Equals(false))
            account.IPAddressCollection.Add(remoteIPAddress);

        /*
            Stage One (pre_auth) System Information Format:
              - All Platforms: "MAC|OS|Processor|Video|RAM" (five pipe-separated data points, with "NULL" for a data point the client cannot obtain)
        */
        string[] systemInformationDataPoints = [.. systemInformation.Split('|', StringSplitOptions.RemoveEmptyEntries)];

        if (systemInformationDataPoints.Length is not 5 /* the expected count of data points */)
        {
            Logger.LogError($@"Account ""{account.NameWithClanTag}"" Has Made A Request To Log In Using Unexpected System Information ""{systemInformation}""");

            return BadRequest(PhpSerialization.Serialize(new SRPAuthenticationFailureResponse(SRPAuthenticationFailureReason.IncorrectSystemInformationFormat)));
        }

        // A Client That Cannot Obtain Its MAC Address Sends "NULL", Which Is Not An Address, So It Is Not Recorded As One
        if (systemInformationDataPoints.First() is not "NULL" && account.MACAddressCollection.Contains(systemInformationDataPoints.First()).Equals(false))
            account.MACAddressCollection.Add(systemInformationDataPoints.First());

        if (account.SystemInformationCollection.Contains(string.Join('|', systemInformationDataPoints.Skip(1))).Equals(false))
            account.SystemInformationCollection.Add(string.Join('|', systemInformationDataPoints.Skip(1)));

        /*
            The HWID hash implementation appears to be bugged in the client.
            The intention was probably for each of the five system information data points to be hashed separately, but instead the same HWID hash is repeated five times.

            Stage Two (srpAuth) System Information Hashes Format:
              - All Platforms (HWID obtained): "hash|hash|hash|hash|hash" (same HWID hash repeated 5 times, likely a bug)
              - All Platforms (HWID not obtained): "NULL" (plain string; any other single value, such as "not obtainable", is understood in the same way)
        */
        string? systemInformationHash = systemInformationHashes.Split('|', StringSplitOptions.RemoveEmptyEntries).Distinct().SingleOrDefault();

        if (systemInformationHash is null)
        {
            Logger.LogError($@"Account ""{account.NameWithClanTag}"" Has Made A Request To Log In Using Unexpected System Information Hashes ""{systemInformationHashes}""");

            return BadRequest(PhpSerialization.Serialize(new SRPAuthenticationFailureResponse(SRPAuthenticationFailureReason.IncorrectSystemInformationFormat)));
        }

        if (account.SystemInformationHashCollection.Contains(systemInformationHash).Equals(false))
            account.SystemInformationHashCollection.Add(systemInformationHash);

        await MerrickContext.SaveChangesAsync();

        // TODO: Resolve Suspensions

        string chatServerHost = Environment.GetEnvironmentVariable("CHAT_SERVER_HOST")
            ?? throw new NullReferenceException("Chat Server Host Is NULL");

        int chatServerClientConnectionsPort = int.Parse(Environment.GetEnvironmentVariable("CHAT_SERVER_PORT_CLIENT")
            ?? throw new NullReferenceException("Chat Server Client Connections Port Is NULL"));

        Dictionary<AccountStatisticsType, AccountStatistics> statisticsByType = await MerrickContext.AccountStatistics
            .Where(statistics => statistics.AccountID == account.ID).ToDictionaryAsync(statistics => statistics.Type);

        if (statisticsByType.ContainsKey(AccountStatisticsType.Matchmaking) is false)
            Logger.LogError("[BUG] No {StatisticsType} Statistics Found For Account ID {AccountID}", AccountStatisticsType.Matchmaking, account.ID);

        if (statisticsByType.ContainsKey(AccountStatisticsType.MatchmakingCasual) is false)
            Logger.LogError("[BUG] No {StatisticsType} Statistics Found For Account ID {AccountID}", AccountStatisticsType.MatchmakingCasual, account.ID);

        List<int> friendIDs = [.. account.FriendedPeers.Select(friend => friend.ID)];

        // The Tag Which Is Saved With A Friend Is The One Which They Had When The Friendship Was Made
        Dictionary<int, string> friendClanTags = await MerrickContext.Accounts
            .Where(friend => friendIDs.Contains(friend.ID) && friend.Clan != null)
            .Select(friend => new { friend.ID, friend.Clan!.Tag })
            .ToDictionaryAsync(friend => friend.ID, friend => friend.Tag);

        SRPAuthenticationHandlers.StageTwoResponseParameters parameters = new ()
        {
            Account = account,
            FriendClanTags = friendClanTags,
            Statistics = statisticsByType,
            ClanRoster = account.Clan?.Members ?? [],
            ServerProof = serverProof,
            ClientIPAddress = remoteIPAddress,
            MasterServerAddress = $"{Request.Scheme}://{Request.Host}",
            ChatServer = (chatServerHost, chatServerClientConnectionsPort),
            Notifications = await BuildLoginNotifications(account.ID)
        };

        SRPAuthenticationResponseStageTwo response = SRPAuthenticationHandlers.GenerateStageTwoResponse(parameters, out string cookie);

        account.TimestampLastActive = DateTimeOffset.UtcNow;

        await MerrickContext.SaveChangesAsync();

        // A Login Retires The Earlier Login Of The Same Account, And Also Those Of The User's Other Accounts Unless The Account Stands Alone
        List<int> otherAccountIDs = SRPAuthenticationHandlers.LoginAffectsOtherAccounts(account.Type)
            ? [.. account.User.Accounts.Where(userAccount => userAccount.ID != account.ID).Select(userAccount => userAccount.ID)]
            : [];

        List<string> retiredCookies = await DistributedCache.SupersedeSessionCookies(account.ID, account.Name, cookie, otherAccountIDs);

        Logger.LogInformation(@"Account ""{AccountName}"" (ID: {AccountID}) Has Logged In, Which Retired {RetiredLoginCount} Earlier Login(s) Of Its User", account.Name, account.ID, retiredCookies.Count);

        return Ok(PhpSerialization.Serialize(response));
    }

    private async Task<IActionResult> HandleAuthentication()
    {
        string? accountName = Request.Form["login"];

        if (accountName is not null)
            Logger.LogWarning(@"Account ""{AccountName}"" Is Attempting To Use HTTP Client Authentication", accountName);

        string response = PhpSerialization.Serialize(new SRPAuthenticationFailureResponse(SRPAuthenticationFailureReason.SRPAuthenticationDisabled));

        return BadRequest(response);
    }
}
