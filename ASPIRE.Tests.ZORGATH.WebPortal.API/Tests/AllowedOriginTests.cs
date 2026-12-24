namespace ASPIRE.Tests.ZORGATH.WebPortal.API.Tests;

/// <summary>
///     Tests for the addresses whose pages a web browser lets call the web portal API.
/// </summary>
public sealed class AllowedOriginTests(ZORGATHIntegrationWebApplicationFactory webApplicationFactory)
{
    [Test]
    [Arguments("https://api.kongor.net", true)]
    [Arguments("http://api.kongor.net", false)]
    public async Task In_Production_The_Master_Server_Is_Allowed_Over_HTTPS_Only(string origin, bool isAllowed)
    {
        await webApplicationFactory.WithEnvironment("Production").WithSQLServerContainer().InitialiseAsync();

        using HttpRequestMessage message = new (HttpMethod.Options, "/User/1");

        message.Headers.Add("Origin", origin);
        message.Headers.Add("Access-Control-Request-Method", "GET");

        using HttpResponseMessage response = await webApplicationFactory.CreateClient().SendAsync(message);

        IEnumerable<string> allowedOrigins = response.Headers.TryGetValues("Access-Control-Allow-Origin", out IEnumerable<string>? values) ? values : [];

        string[] expectedOrigins = isAllowed ? [ origin ] : [];

        await Assert.That(allowedOrigins).IsEquivalentTo(expectedOrigins);
    }
}
