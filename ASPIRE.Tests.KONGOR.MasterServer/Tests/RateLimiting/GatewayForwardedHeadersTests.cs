namespace ASPIRE.Tests.KONGOR.MasterServer.Tests.RateLimiting;

/// <summary>
///     Tests for whose word a service takes for the address of a client, on which the limit of each client rests, and for the scheme which the client used, with which the service names addresses in its answers.
/// </summary>
public sealed class GatewayForwardedHeadersTests
{
    private const string ClientAddress = "203.0.113.10";

    [Before(HookType.Test)]
    public void Before_Each_Test()
        => Environment.SetEnvironmentVariable("INFRASTRUCTURE_GATEWAY", "localhost");

    // The Tunnel From The Gateway Ends In A Program On The Same Computer, Which Reaches The Services At The Computer's Own Address
    [Test]
    public async Task The_Address_And_The_Scheme_Which_This_Computer_Forwards_Are_Trusted()
    {
        List<IPAddress> addresses = [.. NetworkInterface.GetAllNetworkInterfaces()
            .SelectMany(network => network.GetIPProperties().UnicastAddresses).Select(information => information.Address)];

        await Assert.That(addresses).IsNotEmpty();

        using (Assert.Multiple())
        {
            foreach (IPAddress address in addresses)
            {
                (IPAddress? clientAddress, string clientScheme) = await GetClientSeenBehind(address);

                await Assert.That(clientAddress).IsEqualTo(IPAddress.Parse(ClientAddress));
                await Assert.That(clientScheme).IsEqualTo("https");
            }
        }
    }

    [Test]
    [Arguments("203.0.113.99")]
    [Arguments("2001:db8::99")]
    public async Task The_Address_And_The_Scheme_Which_A_Stranger_Forwards_Are_Not_Trusted(string address)
    {
        (IPAddress? clientAddress, string clientScheme) = await GetClientSeenBehind(IPAddress.Parse(address));

        using (Assert.Multiple())
        {
            await Assert.That(clientAddress).IsEqualTo(IPAddress.Parse(address));
            await Assert.That(clientScheme).IsEqualTo("http");
        }
    }

    /// <summary>
    ///     Returns the address and the scheme of the client which a service sees when the given address forwards a request over plain HTTP, on behalf of a client which used HTTPS.
    /// </summary>
    private static async Task<(IPAddress? Address, string Scheme)> GetClientSeenBehind(IPAddress address)
    {
        ServiceCollection services = new ();

        services.AddGatewayForwardedHeaders();

        IOptions<ForwardedHeadersOptions> options = services.BuildServiceProvider().GetRequiredService<IOptions<ForwardedHeadersOptions>>();

        ForwardedHeadersMiddleware middleware = new (_ => Task.CompletedTask, NullLoggerFactory.Instance, options);

        DefaultHttpContext context = new () { Connection = { RemoteIpAddress = address }, Request = { Scheme = "http" } };

        context.Request.Headers["X-Forwarded-For"] = ClientAddress;
        context.Request.Headers["X-Forwarded-Proto"] = "https";

        await middleware.Invoke(context);

        return (context.Connection.RemoteIpAddress, context.Request.Scheme);
    }
}
