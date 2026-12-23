namespace ASPIRE.Tests.ZORGATH.WebPortal.API.Tests;

/// <summary>
///     Tests that a visitor who repeats a sensitive request is refused sooner than for other requests, and that the other visitors are still served.
/// </summary>
public sealed class RateLimitTests(ZORGATHIntegrationWebApplicationFactory webApplicationFactory)
{
    private const int SensitiveRequestsPerMinute = 5;

    [Before(HookType.Test)]
    public Task Before_Each_Test()
        => webApplicationFactory.WithSQLServerContainer().InitialiseAsync();

    [Test]
    public async Task Repeated_Log_Ins_From_One_Address_Are_Refused_And_Leave_Other_Addresses_Served()
    {
        HttpClient httpClient = webApplicationFactory.CreateClient();

        // A Refused Request Is Answered At Once Rather Than Held Back Until The Limit Allows It
        httpClient.Timeout = TimeSpan.FromSeconds(5);

        List<HttpStatusCode> visitorStatusCodes = [];

        for (int request = 0; request <= SensitiveRequestsPerMinute; request++)
            visitorStatusCodes.Add(await LogInFrom(httpClient, "203.0.113.10"));

        HttpStatusCode otherVisitorStatusCode = await LogInFrom(httpClient, "203.0.113.20");

        using (Assert.Multiple())
        {
            await Assert.That(visitorStatusCodes.Take(SensitiveRequestsPerMinute)).All(statusCode => statusCode is HttpStatusCode.NotFound);
            await Assert.That(visitorStatusCodes.Last()).IsEqualTo(HttpStatusCode.TooManyRequests);
            await Assert.That(otherVisitorStatusCode).IsEqualTo(HttpStatusCode.NotFound);
        }
    }

    [Test]
    public async Task Requests_Which_Are_Not_Sensitive_Do_Not_Count_Towards_The_Sensitive_Limit()
    {
        HttpClient httpClient = webApplicationFactory.CreateClient();

        // A Refused Request Is Answered At Once Rather Than Held Back Until The Limit Allows It
        httpClient.Timeout = TimeSpan.FromSeconds(5);

        for (int request = 0; request <= SensitiveRequestsPerMinute; request++)
        {
            using HttpRequestMessage message = new (HttpMethod.Get, "/User/1");

            message.Headers.Add("X-Forwarded-For", "203.0.113.10");

            using HttpResponseMessage response = await httpClient.SendAsync(message);

            await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
        }

        await Assert.That(await LogInFrom(httpClient, "203.0.113.10")).IsEqualTo(HttpStatusCode.NotFound);
    }

    /// <summary>
    ///     Attempts to log in to an account which does not exist, as the web portal forwards the attempt for a visitor with the given address.
    /// </summary>
    private static async Task<HttpStatusCode> LogInFrom(HttpClient httpClient, string visitorAddress)
    {
        using HttpRequestMessage message = new (HttpMethod.Post, "/User/LogIn");

        message.Headers.Add("X-Forwarded-For", visitorAddress);
        message.Content = JsonContent.Create(new LogInUserDTO("Nobody", "Irrelevant"));

        using HttpResponseMessage response = await httpClient.SendAsync(message);

        return response.StatusCode;
    }
}
