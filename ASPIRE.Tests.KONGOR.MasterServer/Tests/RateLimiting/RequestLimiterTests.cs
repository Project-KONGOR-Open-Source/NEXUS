namespace ASPIRE.Tests.KONGOR.MasterServer.Tests.RateLimiting;

/// <summary>
///     Tests for how the request limiter tells clients apart, and for how the limit of each client relates to the limit of the service.
/// </summary>
public sealed class RequestLimiterTests
{
    [Test]
    [Arguments("203.0.113.10", "203.0.113.11")]
    [Arguments("2001:db8:0:1::1", "2001:db8:0:2::1")]
    public async Task Different_Clients_Are_Limited_Separately(string address, string otherAddress)
    {
        using PartitionedRateLimiter<HttpContext> limiter = RateLimiterExtensions.CreateRequestLimiter(requestsPerMinutePerClient: 1, requestsPerMinute: 100);

        await Assert.That(IsAccepted(limiter, address)).IsTrue();
        await Assert.That(IsAccepted(limiter, address)).IsFalse();
        await Assert.That(IsAccepted(limiter, otherAddress)).IsTrue();
    }

    [Test]
    [Arguments("203.0.113.10", "::ffff:203.0.113.10")]
    [Arguments("2001:db8:0:1::1", "2001:db8:0:1:ffff:ffff:ffff:ffff")]
    public async Task One_Client_Is_Limited_Across_Every_Form_Of_Its_Address(string address, string sameClientAddress)
    {
        using PartitionedRateLimiter<HttpContext> limiter = RateLimiterExtensions.CreateRequestLimiter(requestsPerMinutePerClient: 1, requestsPerMinute: 100);

        await Assert.That(IsAccepted(limiter, address)).IsTrue();
        await Assert.That(IsAccepted(limiter, sameClientAddress)).IsFalse();
    }

    [Test]
    public async Task Requests_Refused_To_One_Client_Do_Not_Use_Up_The_Limit_Of_The_Service()
    {
        using PartitionedRateLimiter<HttpContext> limiter = RateLimiterExtensions.CreateRequestLimiter(requestsPerMinutePerClient: 1, requestsPerMinute: 2);

        for (int request = 0; request < 10; request++)
            IsAccepted(limiter, "203.0.113.10");

        await Assert.That(IsAccepted(limiter, "203.0.113.11")).IsTrue();
    }

    [Test]
    public async Task The_Service_Refuses_New_Clients_Once_Its_Own_Limit_Is_Reached()
    {
        using PartitionedRateLimiter<HttpContext> limiter = RateLimiterExtensions.CreateRequestLimiter(requestsPerMinutePerClient: 1, requestsPerMinute: 2);

        await Assert.That(IsAccepted(limiter, "203.0.113.10")).IsTrue();
        await Assert.That(IsAccepted(limiter, "203.0.113.11")).IsTrue();
        await Assert.That(IsAccepted(limiter, "203.0.113.12")).IsFalse();
    }

    private static bool IsAccepted(PartitionedRateLimiter<HttpContext> limiter, string address)
    {
        DefaultHttpContext context = new () { Connection = { RemoteIpAddress = IPAddress.Parse(address) } };

        using RateLimitLease lease = limiter.AttemptAcquire(context);

        return lease.IsAcquired;
    }
}
