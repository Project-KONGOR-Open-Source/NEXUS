namespace ASPIRE.Tests.KONGOR.MasterServer.Tests.ServerManagement;

/// <summary>
///     Tests for how the registration of a match server is found in the distributed cache by its address and port, at which the kept registration of a match server which has died can still be stored beside that of the match server which took its place.
/// </summary>
public sealed class MatchServerRegistrationStoreTests(KONGORIntegrationWebApplicationFactory webApplicationFactory)
{
    private const string IPAddress = "127.0.0.1";

    private const int Port = 11235;

    private IDatabase DistributedCache => webApplicationFactory.Services.GetRequiredService<IDatabase>();

    [Before(Test)]
    public async Task InitialiseFactory()
    {
        await webApplicationFactory.WithSQLServerContainer().WithDistributedCacheContainer().InitialiseAsync();
    }

    [Test]
    [Arguments("HOST", 2, true)]
    [Arguments("HOST", 2, false)]
    [Arguments("ANOTHER-HOST", 1, true)]
    [Arguments("ANOTHER-HOST", 1, false)]
    public async Task The_Later_Of_Two_Registrations_At_One_Address_And_Port_Is_Found(string laterHostAccountName, int laterInstance, bool laterIsStoredLast)
    {
        MatchServer earlier = BuildMatchServer(serverID: 1, "HOST", instance: 1, DateTimeOffset.UtcNow.AddMinutes(-30));
        MatchServer later = BuildMatchServer(serverID: 2, laterHostAccountName, laterInstance, DateTimeOffset.UtcNow);

        List<MatchServer> storedInOrder = laterIsStoredLast ? [earlier, later] : [later, earlier];

        foreach (MatchServer matchServer in storedInOrder)
            await DistributedCache.SetMatchServer(matchServer);

        int? found = (await DistributedCache.GetMatchServerByIPAddressAndPort(IPAddress, Port))?.ID;

        // A Status, A Heartbeat, And A Handshake Store The Registration Again As They Read It, Which Makes It No Later
        MatchServer? earlierAsStored = await DistributedCache.GetMatchServerByID(earlier.ID);

        earlierAsStored?.Status = ChatProtocol.ServerStatus.SERVER_STATUS_ACTIVE;

        bool stored = earlierAsStored is not null && await DistributedCache.UpdateMatchServerRegistration(earlierAsStored);

        int? foundAfterwards = (await DistributedCache.GetMatchServerByIPAddressAndPort(IPAddress, Port))?.ID;

        using (Assert.Multiple())
        {
            await Assert.That(found).IsEqualTo(later.ID);
            await Assert.That(stored).IsTrue();
            await Assert.That(foundAfterwards).IsEqualTo(later.ID);
        }
    }

    [Test]
    public async Task Only_A_Registration_At_The_Same_Address_And_Port_Is_Found()
    {
        await DistributedCache.SetMatchServer(BuildMatchServer(serverID: 1, "HOST", instance: 1, DateTimeOffset.UtcNow));

        using (Assert.Multiple())
        {
            await Assert.That((await DistributedCache.GetMatchServerByIPAddressAndPort(IPAddress, Port))?.ID).IsEqualTo(1);
            await Assert.That(await DistributedCache.GetMatchServerByIPAddressAndPort(IPAddress, Port + 1)).IsNull();
            await Assert.That(await DistributedCache.GetMatchServerByIPAddressAndPort("127.0.0.2", Port)).IsNull();
        }
    }

    private static MatchServer BuildMatchServer(int serverID, string hostAccountName, int instance, DateTimeOffset timestampRegistered) => new ()
    {
        ID = serverID,
        HostAccountID = serverID,
        HostAccountName = hostAccountName,
        Name = $"server-{serverID}",
        MatchServerManagerID = null,
        Instance = instance,
        IPAddress = IPAddress,
        Port = Port,
        Location = "USE",
        Description = "Integration Test Server",
        TimestampRegistered = timestampRegistered
    };
}
