namespace ASPIRE.Tests.KONGOR.MasterServer.Tests.RateLimiting;

/// <summary>
///     Tests for how the HTTP clients of the services treat a request which is refused because its client sent too many.
/// </summary>
public sealed class HTTPClientResilienceTests
{
    // More Failures Than The Circuit Breaker Tolerates Within Its Sampling Period
    private const int RequestCount = 200;

    [Test]
    public async Task A_Request_Refused_By_A_Rate_Limit_Is_Not_Repeated_And_Does_Not_Hold_Back_Other_Requests()
    {
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());

        builder.AddServiceDefaults();

        RefusingHandler handler = new ();

        builder.Services.AddHttpClient("Refused").ConfigurePrimaryHttpMessageHandler(() => handler);

        using IHost host = builder.Build();

        HttpClient httpClient = host.Services.GetRequiredService<IHttpClientFactory>().CreateClient("Refused");

        for (int request = 0; request < RequestCount; request++)
        {
            using HttpResponseMessage response = await httpClient.PostAsync("http://203.0.113.10/", content: null);

            await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.TooManyRequests);
            await Assert.That(handler.RequestCount).IsEqualTo(request + 1);
        }
    }

    private sealed class RefusingHandler : HttpMessageHandler
    {
        public int RequestCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestCount++;

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests));
        }
    }
}
