namespace ASPIRE.Common.Extensions.Services;

/// <summary>
///     Lets a service see the address, scheme, and host of the clients which reach it through the infrastructure gateway.
/// </summary>
public static class ForwardedHeadersExtensions
{
    /// <summary>
    ///     Configures the forwarded headers middleware to trust the headers of the infrastructure gateway, whether it reaches the service directly or through a tunnel which ends on this computer.
    /// </summary>
    /// <remarks>
    ///     A connection from one of this computer's own addresses can only come from a program on it, so those addresses are as trustworthy as the loopback address, which the middleware trusts by default.
    /// </remarks>
    public static IServiceCollection AddGatewayForwardedHeaders(this IServiceCollection services) => services.Configure<ForwardedHeadersOptions>(options =>
    {
        string proxy = Environment.GetEnvironmentVariable("INFRASTRUCTURE_GATEWAY") ?? throw new NullReferenceException("Infrastructure Gateway Is NULL");

        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;

        IPAddress[] proxyResolvedAddresses;

        try { proxyResolvedAddresses = Dns.GetHostAddresses(proxy); }
        catch (Exception exception) { throw new InvalidOperationException($@"Failed To Resolve Proxy Host ""{proxy}""", exception); }

        foreach (IPAddress proxyResolvedAddress in proxyResolvedAddresses)
            if (proxyResolvedAddress.AddressFamily is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6)
                options.KnownProxies.Add(proxyResolvedAddress);

        foreach (NetworkInterface network in NetworkInterface.GetAllNetworkInterfaces())
            foreach (UnicastIPAddressInformation ownAddress in network.GetIPProperties().UnicastAddresses)
                options.KnownProxies.Add(ownAddress.Address);

        // Only Trust The Last Forwarded Header In The Chain
        options.ForwardLimit = 1;
    });
}
