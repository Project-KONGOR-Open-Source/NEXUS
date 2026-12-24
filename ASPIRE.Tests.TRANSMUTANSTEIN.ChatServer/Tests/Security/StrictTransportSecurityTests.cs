namespace ASPIRE.Tests.TRANSMUTANSTEIN.ChatServer.Tests.Security;

/// <summary>
///     Tests for the header which makes a browser remember to use HTTPS for a host, and which turns every later plain HTTP request to that host into an HTTPS one.
/// </summary>
public sealed class StrictTransportSecurityTests(TRANSMUTANSTEINIntegrationWebApplicationFactory webApplicationFactory)
{
    // The Header Is Never Sent For "localhost", So A Host With Another Name Is Asked For
    [Test]
    [Arguments("Production", true)]
    [Arguments("Development", false)]
    public async Task Browsers_Are_Asked_To_Remember_HTTPS_Only_Outside_Development(string environment, bool isAsked)
    {
        await webApplicationFactory.WithEnvironment(environment).WithSQLServerContainer().WithDistributedCacheContainer().InitialiseAsync();

        webApplicationFactory.ClientOptions.BaseAddress = new Uri("https://host.docker.internal");

        using HttpResponseMessage response = await webApplicationFactory.CreateClient().GetAsync("/health");

        using (Assert.Multiple())
        {
            await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
            await Assert.That(response.Headers.Contains("Strict-Transport-Security")).IsEqualTo(isAsked);
        }
    }
}
