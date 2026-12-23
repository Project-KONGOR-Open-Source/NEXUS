namespace ASPIRE.Common.Extensions.Services;

/// <summary>
///     Limits how many requests each client may send, so that no client can keep the others from being served.
///     A client is identified by its address, because that is known for every request, including the anonymous ones.
/// </summary>
public static class RateLimiterExtensions
{
    /// <summary>
    ///     Limits the requests of each client, and then the requests of all clients together, across every endpoint, including the health checks, which anyone can request too.
    /// </summary>
    /// <param name="options">The rate limiter's options.</param>
    /// <param name="requestsPerMinutePerClient">How many requests one client may send in a minute.</param>
    /// <param name="requestsPerMinute">How many requests the service accepts in a minute, which bounds the load of a flood from many addresses.</param>
    public static RateLimiterOptions LimitRequests(this RateLimiterOptions options, int requestsPerMinutePerClient, int requestsPerMinute)
    {
        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        options.GlobalLimiter = CreateRequestLimiter(requestsPerMinutePerClient, requestsPerMinute);

        return options;
    }

    /// <summary>
    ///     Adds a named policy which limits the requests of each client to the endpoints which use the policy.
    /// </summary>
    public static RateLimiterOptions AddClientPolicy(this RateLimiterOptions options, string policyName, int requestsPerMinutePerClient)
        => options.AddPolicy(policyName, context => CreateClientPartition(context, requestsPerMinutePerClient));

    /// <summary>
    ///     Creates the limiter which <see cref="LimitRequests"/> applies.
    ///     The limit of each client comes first, so that the requests which are refused to one client do not use up what the service accepts from the others.
    /// </summary>
    public static PartitionedRateLimiter<HttpContext> CreateRequestLimiter(int requestsPerMinutePerClient, int requestsPerMinute)
        => PartitionedRateLimiter.CreateChained
        (
            PartitionedRateLimiter.Create<HttpContext, IPAddress>(context => CreateClientPartition(context, requestsPerMinutePerClient)),
            PartitionedRateLimiter.Create<HttpContext, string>(_ => RateLimitPartition.GetSlidingWindowLimiter("Service", _ => CreateWindow(requestsPerMinute)))
        );

    private static RateLimitPartition<IPAddress> CreateClientPartition(HttpContext context, int requestsPerMinute)
        => RateLimitPartition.GetSlidingWindowLimiter(GetClientAddress(context), _ => CreateWindow(requestsPerMinute));

    private static SlidingWindowRateLimiterOptions CreateWindow(int requestsPerMinute) => new ()
    {
        PermitLimit = requestsPerMinute,
        Window = TimeSpan.FromMinutes(1),
        SegmentsPerWindow = 6 // 10 Seconds Per Sliding Window Segment
    };

    /// <summary>
    ///     Gets the address which identifies the client.
    ///     An IPv6 client usually owns a whole "/64" network and can change its address within it freely, so the network identifies it instead.
    /// </summary>
    private static IPAddress GetClientAddress(HttpContext context)
    {
        IPAddress address = context.Connection.RemoteIpAddress ?? throw new InvalidOperationException("Client Address Is NULL");

        if (address.IsIPv4MappedToIPv6)
            return address.MapToIPv4();

        if (address.AddressFamily is not AddressFamily.InterNetworkV6)
            return address;

        byte[] network = address.GetAddressBytes();

        Array.Clear(network, index: 8, length: 8);

        return new IPAddress(network);
    }
}
