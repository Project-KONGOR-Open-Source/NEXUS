namespace ASPIRE.Tests.KONGOR.MasterServer.Tests.RateLimiting;

/// <summary>
///     Tests for whose word a service takes for the address of a client, on which the limit of each client rests.
/// </summary>
public sealed class GatewayForwardedHeadersTests
{
    private const string ClientAddress = "203.0.113.10";

    [Before(HookType.Test)]
    public void Before_Each_Test()
        => Environment.SetEnvironmentVariable("INFRASTRUCTURE_GATEWAY", "localhost");

    // The Tunnel From The Gateway Ends In A Program On The Same Computer, Which Reaches The Services At The Computer's Own Address
    [Test]
    public async Task The_Address_Which_This_Computer_Forwards_Is_Trusted()
    {
        List<IPAddress> addresses = [.. NetworkInterface.GetAllNetworkInterfaces()
            .SelectMany(network => network.GetIPProperties().UnicastAddresses).Select(information => information.Address)];

        await Assert.That(addresses).IsNotEmpty();

        foreach (IPAddress address in addresses)
            await Assert.That(await GetClientAddressSeenBehind(address)).IsEqualTo(IPAddress.Parse(ClientAddress));
    }

    [Test]
    [Arguments("203.0.113.99")]
    [Arguments("2001:db8::99")]
    public async Task The_Address_Which_A_Stranger_Forwards_Is_Not_Trusted(string address)
        => await Assert.That(await GetClientAddressSeenBehind(IPAddress.Parse(address))).IsEqualTo(IPAddress.Parse(address));

    private static async Task<IPAddress?> GetClientAddressSeenBehind(IPAddress address)
    {
        ServiceCollection services = new ();

        services.AddGatewayForwardedHeaders();

        IOptions<ForwardedHeadersOptions> options = services.BuildServiceProvider().GetRequiredService<IOptions<ForwardedHeadersOptions>>();

        ForwardedHeadersMiddleware middleware = new (_ => Task.CompletedTask, NullLoggerFactory.Instance, options);

        DefaultHttpContext context = new () { Connection = { RemoteIpAddress = address } };

        context.Request.Headers["X-Forwarded-For"] = ClientAddress;

        await middleware.Invoke(context);

        return context.Connection.RemoteIpAddress;
    }
}
