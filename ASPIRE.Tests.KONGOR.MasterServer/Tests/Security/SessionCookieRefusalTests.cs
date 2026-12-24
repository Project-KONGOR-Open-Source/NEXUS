namespace ASPIRE.Tests.KONGOR.MasterServer.Tests.Security;

/// <summary>
///     Tests that the refusal of a session cookie does not repeat it, because the game's client and match server print the refusals which they receive, and a session cookie which one endpoint refuses can be valid for another one.
///     The game reads no refusal's text, so nothing depends on the wording.
/// </summary>
public sealed class SessionCookieRefusalTests(KONGORIntegrationWebApplicationFactory webApplicationFactory)
{
    [Before(HookType.Test)]
    public Task Before_Each_Test()
        => webApplicationFactory.WithSQLServerContainer().WithDistributedCacheContainer().InitialiseAsync();

    [Test]
    [Arguments("client_requester.php?f=logout")]
    [Arguments("patcher/patcher.php")]
    [Arguments("stats_requester.php")]
    [Arguments("server_requester.php?f=accept_key")]
    [Arguments("server_requester.php?f=aids2cookie")]
    [Arguments("server_requester.php?f=get_upgrades")]
    [Arguments("server_requester.php?f=start_game")]
    [Arguments("store_requester.php")]
    [Arguments("message/list/1")]
    [Arguments("master/casino/")]
    [Arguments("master/ticketexchange/")]
    [Arguments("master/quest/getcurrentquests")]
    [Arguments("master/quest/resetquest")]
    [Arguments("master/quest/openbag")]
    [Arguments("master/questserver/getplayerquests")]
    [Arguments("master/questserver/getsysteminfo")]
    [Arguments("master/cloud/set-user-enrollment")]
    [Arguments("master/storage/store")]
    [Arguments("master/storage/status")]
    [Arguments("master/storage/retrieve")]
    public async Task An_Unrecognised_Session_Cookie_Is_Neither_In_The_Answer_Nor_In_The_Log(string endpoint)
    {
        string cookie = Guid.CreateVersion7().ToString();

        RecordingLogger<SessionCookieRefusalTests> logger = StartRecording();

        string answer = await (await SendRequest(endpoint, cookie)).Content.ReadAsStringAsync();

        using (Assert.Multiple())
        {
            await Assert.That(answer).IsNotEmpty();
            await Assert.That(answer).DoesNotContain(cookie);
            await Assert.That(logger.Entries.Any(entry => entry.Message.Contains(cookie))).IsFalse();
        }
    }

    /// <summary>
    ///     The client requester refuses an unrecognised session cookie for almost all of its functions in one place, whose log entry keeps the cookie on purpose.
    /// </summary>
    [Test]
    public async Task An_Unrecognised_Session_Cookie_Is_Not_In_The_Answer_Of_The_Client_Requester()
    {
        string cookie = Guid.CreateVersion7().ToString();

        HttpResponseMessage response = await SendRequest("client_requester.php?f=get_upgrades", cookie);

        using (Assert.Multiple())
        {
            await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
            await Assert.That(await response.Content.ReadAsStringAsync()).IsEqualTo("Unrecognised Cookie");
        }
    }

    [Test]
    public async Task A_Valid_Session_Cookie_Is_Not_In_The_Answer_To_A_Request_For_The_Messages_Of_Another_Account()
    {
        SRPAuthenticationData login = await new SRPAuthenticationService(webApplicationFactory).AuthenticateWithSRP("message_refusal@kongor.com", "MessageRefusal", "SecurePassword123!");

        string cookie = login.Cookie ?? throw new InvalidOperationException("The Login Returned No Session Cookie");

        RecordingLogger<SessionCookieRefusalTests> logger = StartRecording();

        HttpResponseMessage response = await SendRequest($"message/list/{login.Account.ID + 1}", cookie);

        using (Assert.Multiple())
        {
            await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
            await Assert.That(await response.Content.ReadAsStringAsync()).DoesNotContain(cookie);
            await Assert.That(logger.Entries.Any(entry => entry.Message.Contains(cookie))).IsFalse();
        }
    }

    /// <summary>
    ///     Records everything which the master server logs from now on.
    /// </summary>
    private RecordingLogger<SessionCookieRefusalTests> StartRecording()
    {
        RecordingLogger<SessionCookieRefusalTests> logger = new ();

        webApplicationFactory.Services.GetRequiredService<ILoggerFactory>().AddProvider(new RecordingLoggerProvider(logger));

        return logger;
    }

    /// <summary>
    ///     Sends everything which any of the endpoints asks for before it looks at the session cookie, so that the session cookie is the only reason for the refusal.
    /// </summary>
    private async Task<HttpResponseMessage> SendRequest(string endpoint, string cookie)
    {
        HttpClient httpClient = webApplicationFactory.CreateClient();

        httpClient.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", $"S2 Games | Heroes Of Newerth | {Distributions.Version} | WAC");

        Dictionary<string, string> formData = new ()
        {
            { "cookie", cookie },
            { "session", cookie },
            { "acc_key", "ACCOUNT-KEY" },
            { "cloud_autoupload", "1" },
            { "enroll", "1" },
            { "current_version", Distributions.Version },
            { "os", "wac" }
        };

        if (endpoint is "stats_requester.php")
        {
            formData.Add("f", "submit_stats");

            foreach (string field in new [] { "server_id", "match_id", "time_played", "file_size", "c_state", "avgpsr", "avgpsr_team1", "avgpsr_team2", "teamscoregoal", "playerscoregoal", "numrounds",
                "awd_mann", "awd_mqk", "awd_lgks", "awd_msd", "awd_mkill", "awd_masst", "awd_ledth", "awd_mbdmg", "awd_mwk", "awd_mhdd", "awd_hcs" })
                formData.Add($"match_stats[{field}]", "1");

            foreach (string field in new [] { "map", "map_version", "file_name", "version", "gamemode", "release_stage", "submission_debug" })
                formData.Add($"match_stats[{field}]", "x");

            formData.Add("team_stats[1][score]", "0");
            formData.Add("player_stats[1][0][nickname]", "x");
        }

        // The Endpoints Of The Configuration Backup Accept No Other Form, Because They Take A File
        if (endpoint.StartsWith("master/cloud/", StringComparison.Ordinal) || endpoint.StartsWith("master/storage/", StringComparison.Ordinal))
        {
            MultipartFormDataContent multipartFormData = [];

            foreach ((string field, string value) in formData)
                multipartFormData.Add(new StringContent(value), field);

            return await httpClient.PostAsync(endpoint, multipartFormData);
        }

        return await httpClient.PostAsync(endpoint, new FormUrlEncodedContent(formData));
    }

    private sealed class RecordingLoggerProvider(ILogger logger) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => logger;

        public void Dispose() { }
    }
}
