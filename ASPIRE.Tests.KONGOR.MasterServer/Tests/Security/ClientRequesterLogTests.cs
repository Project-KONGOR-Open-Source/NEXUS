namespace ASPIRE.Tests.KONGOR.MasterServer.Tests.Security;

/// <summary>
///     Tests that the client requester leaves the credentials of a failed request out of the log, although it logs the rest of the request to make the failure diagnosable.
/// </summary>
public sealed class ClientRequesterLogTests(KONGORIntegrationWebApplicationFactory webApplicationFactory)
{
    [Before(HookType.Test)]
    public Task Before_Each_Test()
        => webApplicationFactory.WithSQLServerContainer().WithDistributedCacheContainer().InitialiseAsync();

    /// <summary>
    ///     The client sends the password as it was typed when its SRP authentication is switched off, and the request always fails, because the master server accepts no other authentication.
    /// </summary>
    [Test]
    public async Task A_Failed_Request_Leaves_Its_Credentials_Out_Of_The_Log()
    {
        const string accountName = "LoggedAccount";

        Dictionary<string, string> credentials = new [] { "cookie", "A", "proof", "password", "pass", "old_password", "new_password", "confirm_password" }
            .ToDictionary(name => name, name => Guid.CreateVersion7().ToString());

        RecordingLoggerFactory log = new ();

        await using WebApplicationFactory<KONGORAssemblyMarker> factory = webApplicationFactory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.AddSingleton<ILoggerFactory>(log)));

        HttpClient httpClient = factory.CreateClient();

        httpClient.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", $"S2 Games | Heroes Of Newerth | {Distributions.Version} | WAC");

        HttpResponseMessage response = await httpClient.PostAsync("client_requester.php?f=auth", new FormUrlEncodedContent(new Dictionary<string, string>(credentials) { { "login", accountName } }));

        List<string> loggedCredentials = [.. credentials.Keys.Where(name => log.Messages.Any(message => message.Contains(credentials[name])))];

        using (Assert.Multiple())
        {
            await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
            await Assert.That(string.Join(", ", loggedCredentials)).IsEqualTo(string.Empty);
            await Assert.That(log.Messages.Any(message => message.Contains($@"""login"":""{accountName}"""))).IsTrue();
        }
    }
}
