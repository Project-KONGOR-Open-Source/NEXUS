namespace ASPIRE.Tests.DAWNBRINGER.WebPortal.UI.Helpers;

/// <summary>
///     Creates HTTP clients which reach no network: every request gets the answer which the test gives, and is remembered.
/// </summary>
public sealed class FixedAnswerHTTPClientFactory(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer) : HttpMessageHandler, IHttpClientFactory
{
    private int requestCount;

    public int RequestCount => requestCount;

    /// <summary>
    ///     How long a client waits for its answer.
    /// </summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(10);

    public HttpClient CreateClient(string name)
        => new (this, disposeHandler: false) { BaseAddress = new Uri("https://releases.example.com/"), Timeout = Timeout };

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref requestCount);

        return answer(request, cancellationToken);
    }
}
