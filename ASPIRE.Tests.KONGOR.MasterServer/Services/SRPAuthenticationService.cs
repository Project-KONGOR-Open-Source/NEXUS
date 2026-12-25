namespace ASPIRE.Tests.KONGOR.MasterServer.Services;

/// <summary>
///     Helper for building SRP-authenticated state in integration tests: creates accounts with valid SRP credentials, drives the full authentication handshake against the HTTP pipeline, and exposes the intermediate pre-authentication stage for tests that need to interrogate it directly.
/// </summary>
public sealed class SRPAuthenticationService(KONGORIntegrationWebApplicationFactory webApplicationFactory)
{
    /// <summary>
    ///     Creates an account with valid SRP credentials for testing.
    /// </summary>
    public async Task<(Account Account, string Password)> CreateAccountWithSRPCredentials(string emailAddress, string accountName, string password)
    {
        using IServiceScope scope = webApplicationFactory.Services.CreateScope();

        MerrickContext merrickContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

        Role role = await merrickContext.Roles.SingleAsync(candidate => candidate.Name.Equals(UserRoles.User));

        string salt = SRPPasswordHasher.GenerateSRPPasswordSalt();
        string srpPasswordHash = SRPPasswordHasher.ComputeSRPPasswordHash(password, salt);

        User user = new ()
        {
            EmailAddress = emailAddress,
            Role = role,
            SRPPasswordSalt = salt,
            SRPPasswordHash = srpPasswordHash
        };

        user.PBKDF2PasswordHash = new PasswordHasher<User>().HashPassword(user, password);

        await merrickContext.Users.AddAsync(user);

        Account account = new ()
        {
            Name = accountName,
            User = user,
            IsMain = true
        };

        user.Accounts.Add(account);

        await merrickContext.SaveChangesAsync();

        return (account, password);
    }

    /// <summary>
    ///     Creates an account of the user of the main account, which is not the user's main account, and which logs in with the user's password.
    /// </summary>
    public async Task<Account> CreateSubAccount(Account mainAccount, string subAccountName)
    {
        using IServiceScope scope = webApplicationFactory.Services.CreateScope();

        MerrickContext merrickContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

        User user = await merrickContext.Users.SingleAsync(user => user.Accounts.Any(account => account.ID == mainAccount.ID));

        Account subAccount = new ()
        {
            Name = subAccountName,
            User = user,
            IsMain = false
        };

        user.Accounts.Add(subAccount);

        await merrickContext.SaveChangesAsync();

        return subAccount;
    }

    /// <summary>
    ///     Creates an account and then performs the complete SRP authentication flow against it.
    /// </summary>
    public async Task<SRPAuthenticationData> AuthenticateWithSRP(string emailAddress, string accountName, string password, string? userAgent = null, string? systemInformation = null, string? systemInformationHashes = null, string? forwardedScheme = null)
    {
        (Account account, string _) = await CreateAccountWithSRPCredentials(emailAddress, accountName, password);

        return await PerformFullAuthentication(account, password, userAgent, systemInformation, systemInformationHashes, forwardedScheme);
    }

    /// <summary>
    ///     Performs the complete SRP authentication flow without creating an account first.
    /// </summary>
    public async Task<SRPAuthenticationData> PerformFullAuthentication(Account account, string password, string? userAgent = null, string? systemInformation = null, string? systemInformationHashes = null, string? forwardedScheme = null)
    {
        using IServiceScope scope = webApplicationFactory.Services.CreateScope();

        MerrickContext merrickContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

        Account? refreshedAccount = await merrickContext.Accounts
            .Include(accountRecord => accountRecord.User)
            .SingleOrDefaultAsync(accountRecord => accountRecord.ID == account.ID);

        if (refreshedAccount is null)
            throw new InvalidOperationException($"Account With ID {account.ID} Not Found");

        HttpClient httpClient = webApplicationFactory.CreateClient();

        // The Game Client's User Agent, At The Distributions' Version, Unless A Test Names Another
        httpClient.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", userAgent ?? $"S2 Games | Heroes Of Newerth | {Distributions.Version} | WAC");

        if (forwardedScheme is not null)
            httpClient.DefaultRequestHeaders.Add("X-Forwarded-Proto", forwardedScheme);

        SrpParameters parameters = SrpParameters.Create<System.Security.Cryptography.SHA256>
            (SRPAuthenticationSessionDataStageOne.SafePrimeNumber, SRPAuthenticationSessionDataStageOne.MultiplicativeGroupGenerator);

        parameters.Generator = parameters.Pad(parameters.Generator);

        SrpClient client = new (parameters);

        SrpEphemeral clientEphemeral = client.GenerateEphemeral();

        Dictionary<string, string> preAuthFormData = new ()
        {
            { "login", account.Name },
            { "A", clientEphemeral.Public },
            { "SysInfo", systemInformation ?? "MAC123|system|info|data|testhash" }
        };

        FormUrlEncodedContent preAuthContent = new (preAuthFormData);

        HttpResponseMessage preAuthResponse = await httpClient.PostAsync("client_requester.php?f=pre_auth", preAuthContent);

        string preAuthResponseBody = await preAuthResponse.Content.ReadAsStringAsync();

        if (preAuthResponse.IsSuccessStatusCode is false)
        {
            IDictionary<object, object>? errorDictionary = PhpSerialization.Deserialize(preAuthResponseBody) as IDictionary<object, object>;

            string errorMessage = errorDictionary?["auth"] as string ?? $"Pre-Authentication Failed With HTTP {(int)preAuthResponse.StatusCode}";

            return new SRPAuthenticationData
            {
                Success = false,
                ErrorMessage = errorMessage,
                Account = account
            };
        }

        IDictionary<object, object>? preAuthData = PhpSerialization.Deserialize(preAuthResponseBody) as IDictionary<object, object>
            ?? throw new NullReferenceException("Pre-Authentication Response Deserialised To NULL");

        string sessionSalt = preAuthData["salt"] as string ?? throw new NullReferenceException("Session Salt Is NULL");
        string passwordSalt = preAuthData["salt2"] as string ?? throw new NullReferenceException("Password Salt Is NULL");
        string serverPublicEphemeral = preAuthData["B"] as string ?? throw new NullReferenceException("Server Public Ephemeral Is NULL");

        string passwordHash = SRPPasswordHasher.ComputeSRPPasswordHash(password, passwordSalt);

        string privateClientKey = client.DerivePrivateKey(sessionSalt, account.Name, passwordHash);

        SrpSession clientSession = client.DeriveSession(clientEphemeral.Secret, serverPublicEphemeral, sessionSalt, account.Name, privateClientKey);

        Dictionary<string, string> authFormData = new ()
        {
            { "login", account.Name },
            { "proof", clientSession.Proof },
            { "OSType", "windows" },
            { "MajorVersion", "4" },
            { "MinorVersion", "10" },
            { "MicroVersion", "1" },
            { "SysInfo", systemInformationHashes ?? "testhash|testhash|testhash|testhash|testhash" }
        };

        FormUrlEncodedContent authContent = new (authFormData);

        HttpResponseMessage authResponse = await httpClient.PostAsync("client_requester.php?f=srpAuth", authContent);

        string authResponseBody = await authResponse.Content.ReadAsStringAsync();

        if (authResponse.IsSuccessStatusCode is false)
        {
            IDictionary<object, object>? errorDictionary = PhpSerialization.Deserialize(authResponseBody) as IDictionary<object, object>;

            string errorMessage = errorDictionary?["auth"] as string ?? $"Authentication Failed With HTTP {(int) authResponse.StatusCode}";

            return new SRPAuthenticationData
            {
                Success = false,
                ErrorMessage = errorMessage,
                Account = account
            };
        }

        IDictionary<object, object>? stageTwoData = PhpSerialization.Deserialize(authResponseBody) as IDictionary<object, object>
            ?? throw new NullReferenceException("Authentication Response Deserialised To NULL");

        string serverProof = stageTwoData["proof"] as string ?? throw new NullReferenceException("Server Proof Is NULL");
        string cookie = stageTwoData["cookie"] as string ?? throw new NullReferenceException("Cookie Is NULL");
        string name = stageTwoData["nickname"] as string ?? throw new NullReferenceException("Name Is NULL");
        string email = stageTwoData["email"] as string ?? throw new NullReferenceException("Email Is NULL");
        List<string>? chatChannels = (stageTwoData["chatrooms"] as IEnumerable<object>)?.Cast<string>().ToList();
        IDictionary<object, object>? accountInformation = (stageTwoData["infos"] as IEnumerable<object>)?.Cast<IDictionary<object, object>>().Single();
        IDictionary<object, object>? friends = (stageTwoData["buddy_list"] as IDictionary<object, object>)?.Values.Single() as IDictionary<object, object>;

        return new SRPAuthenticationData
        {
            Success = true,
            Account = account,
            ServerProof = serverProof,
            Cookie = cookie,
            Name = name,
            Email = email,
            ChatChannels = chatChannels,
            CustomIconAddress = stageTwoData["icb_url"] as string,
            AccountInformation = accountInformation,
            Friends = friends
        };
    }

    /// <summary>
    ///     Performs the pre-authentication stage only.
    /// </summary>
    public async Task<(bool Success, string? SessionSalt, string? PasswordSalt, string? ServerPublicEphemeral, string? ErrorMessage)> PerformPreAuthentication(string accountName, string clientPublicEphemeral)
    {
        HttpClient httpClient = webApplicationFactory.CreateClient();

        Dictionary<string, string> formData = new ()
        {
            { "login", accountName },
            { "A", clientPublicEphemeral },
            { "SysInfo", "test|system|information|data|hash" }
        };

        FormUrlEncodedContent content = new (formData);

        HttpResponseMessage response = await httpClient.PostAsync("client_requester.php?f=pre_auth", content);

        string responseBody = await response.Content.ReadAsStringAsync();

        if (response.IsSuccessStatusCode is false)
        {
            IDictionary<object, object>? errorDictionary = PhpSerialization.Deserialize(responseBody) as IDictionary<object, object>;

            string errorMessage = errorDictionary?["auth"] as string ?? "Unknown Error";

            return (false, null, null, null, errorMessage);
        }

        IDictionary<object, object>? preAuthData = PhpSerialization.Deserialize(responseBody) as IDictionary<object, object>
            ?? throw new NullReferenceException("Pre-Authentication Response Deserialised To NULL");

        string sessionSalt = preAuthData["salt"] as string ?? throw new NullReferenceException("Session Salt Is NULL");
        string passwordSalt = preAuthData["salt2"] as string ?? throw new NullReferenceException("Password Salt Is NULL");
        string serverPublicEphemeral = preAuthData["B"] as string ?? throw new NullReferenceException("Server Public Ephemeral Is NULL");

        return (true, sessionSalt, passwordSalt, serverPublicEphemeral, null);
    }
}
