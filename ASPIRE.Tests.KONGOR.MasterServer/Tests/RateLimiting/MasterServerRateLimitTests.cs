namespace ASPIRE.Tests.KONGOR.MasterServer.Tests.RateLimiting;

/// <summary>
///     Tests that one client which floods the master server is refused, and that the other clients are still served.
/// </summary>
public sealed class MasterServerRateLimitTests(KONGORIntegrationWebApplicationFactory webApplicationFactory)
{
    private const int MoreRequestsThanAnyClientSends = 5000;

    [Before(HookType.Test)]
    public Task Before_Each_Test()
        => webApplicationFactory.WithSQLServerContainer().WithDistributedCacheContainer().InitialiseAsync();

    [Test]
    [Arguments("/?r=season/refreshtodaymatch")]
    [Arguments("/motd")]
    public async Task A_Flood_From_One_Address_Is_Refused_And_Leaves_Other_Addresses_Served(string path)
    {
        HttpClient httpClient = webApplicationFactory.CreateClient();

        // A Refused Request Is Answered At Once Rather Than Held Back Until The Limit Allows It
        httpClient.Timeout = TimeSpan.FromSeconds(5);

        HttpStatusCode floodStatusCode = HttpStatusCode.OK;

        for (int request = 0; request < MoreRequestsThanAnyClientSends && floodStatusCode is HttpStatusCode.OK; request++)
            floodStatusCode = await SendRequestFrom(httpClient, "203.0.113.10", path);

        HttpStatusCode otherClientStatusCode = await SendRequestFrom(httpClient, "203.0.113.20", path);

        using (Assert.Multiple())
        {
            await Assert.That(floodStatusCode).IsEqualTo(HttpStatusCode.TooManyRequests);
            await Assert.That(otherClientStatusCode).IsEqualTo(HttpStatusCode.OK);
        }
    }

    /// <summary>
    ///     Sends a request as the gateway would forward it for a client with the given address.
    /// </summary>
    private static async Task<HttpStatusCode> SendRequestFrom(HttpClient httpClient, string clientAddress, string path)
    {
        using HttpRequestMessage request = new (HttpMethod.Get, path);

        request.Headers.Add("X-Forwarded-For", clientAddress);

        using HttpResponseMessage response = await httpClient.SendAsync(request);

        return response.StatusCode;
    }
}
