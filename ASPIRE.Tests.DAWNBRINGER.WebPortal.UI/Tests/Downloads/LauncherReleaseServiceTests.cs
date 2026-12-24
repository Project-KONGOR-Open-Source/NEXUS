namespace ASPIRE.Tests.DAWNBRINGER.WebPortal.UI.Tests.Downloads;

/// <summary>
///     Tests for how the newest release of a launcher is asked for, kept, and given up on.
/// </summary>
public sealed class LauncherReleaseServiceTests
{
    // The Parts Of GitHub's Answer Which The Portal Reads, Beside Others Which It Ignores
    private const string Answer =
    """
        {
            "html_url": "https://github.com/Project-KONGOR-Open-Source/WILLOWMAKER/releases/tag/v3.0.0",
            "tag_name": "v3.0.0",
            "draft": false,
            "assets":
            [
                { "name": "linux-x64-v3.0.0.zip", "size": 20971520, "state": "uploaded", "browser_download_url": "https://github.com/Project-KONGOR-Open-Source/WILLOWMAKER/releases/download/v3.0.0/linux-x64-v3.0.0.zip" }
            ]
        }
    """;

    private RecordingLogger<LauncherReleaseService> Logger { get; } = new ();

    private AdjustableTimeProvider Clock { get; } = new ();

    [Test]
    public async Task The_Newest_Release_Of_The_Launcher_Is_Read()
    {
        Uri? requested = null;

        FixedAnswerHTTPClientFactory factory = new ((request, _) => { requested = request.RequestUri; return Task.FromResult(Success(Answer)); });

        LauncherRelease? release = await CreateService(factory).GetNewestRelease("WILLOWMAKER");

        using (Assert.Multiple())
        {
            await Assert.That(requested?.PathAndQuery).IsEqualTo("/WILLOWMAKER/releases/latest");
            await Assert.That(release?.Tag).IsEqualTo("v3.0.0");
            await Assert.That(release?.Files.Single().Name).IsEqualTo("linux-x64-v3.0.0.zip");
            await Assert.That(release?.Files.Single().Size).IsEqualTo(20_971_520);
            await Assert.That(release?.Files.Single().DownloadURL).EndsWith("/v3.0.0/linux-x64-v3.0.0.zip");
            await Assert.That(Logger.Entries).IsEmpty();
        }
    }

    [Test]
    public async Task Visitors_Share_One_Request_While_It_Is_Under_Way_And_For_A_While_Afterwards()
    {
        TaskCompletionSource<HttpResponseMessage> pending = new (TaskCreationOptions.RunContinuationsAsynchronously);

        FixedAnswerHTTPClientFactory factory = new ((_, _) => pending.Task);
        LauncherReleaseService service = CreateService(factory);

        Task<LauncherRelease?>[] visitors = [.. Enumerable.Range(0, 50).Select(_ => service.GetNewestRelease("COMPEL"))];

        pending.SetResult(Success(Answer));

        LauncherRelease?[] releases = await Task.WhenAll(visitors);

        Clock.Advance(TimeSpan.FromMinutes(10));

        await service.GetNewestRelease("COMPEL");

        using (Assert.Multiple())
        {
            await Assert.That(releases.All(release => release?.Tag is "v3.0.0")).IsTrue();
            await Assert.That(factory.RequestCount).IsEqualTo(1);
        }
    }

    [Test]
    public async Task An_Old_Answer_Is_Asked_For_Again()
    {
        FixedAnswerHTTPClientFactory factory = new ((_, _) => Task.FromResult(Success(Answer)));
        LauncherReleaseService service = CreateService(factory);

        await service.GetNewestRelease("COMPEL");

        Clock.Advance(TimeSpan.FromHours(1));

        await service.GetNewestRelease("COMPEL");

        await Assert.That(factory.RequestCount).IsEqualTo(2);
    }

    [Test]
    public async Task Each_Launcher_Has_Its_Own_Answer()
    {
        FixedAnswerHTTPClientFactory factory = new ((_, _) => Task.FromResult(Success(Answer)));
        LauncherReleaseService service = CreateService(factory);

        await service.GetNewestRelease("COMPEL");
        await service.GetNewestRelease("WILLOWMAKER");

        await Assert.That(factory.RequestCount).IsEqualTo(2);
    }

    [Test]
    [Arguments(HttpStatusCode.Forbidden, """{ "message": "API rate limit exceeded" }""")]
    [Arguments(HttpStatusCode.BadGateway, "")]
    [Arguments(HttpStatusCode.OK, "<html></html>")]
    [Arguments(HttpStatusCode.OK, "{ }")]
    public async Task An_Answer_Without_A_Release_Gives_No_Release_And_Is_Logged(HttpStatusCode status, string body)
    {
        FixedAnswerHTTPClientFactory factory = new ((_, _) => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") }));

        LauncherRelease? release = await CreateService(factory).GetNewestRelease("WILLOWMAKER");

        using (Assert.Multiple())
        {
            await Assert.That(release).IsNull();
            await Assert.That(Logger.Entries.Single().Level).IsEqualTo(LogLevel.Warning);
            await Assert.That(Logger.Entries.Single().Message).Contains("WILLOWMAKER");
        }
    }

    [Test]
    public async Task An_Answer_Which_Takes_Too_Long_Gives_No_Release_And_Is_Logged()
    {
        FixedAnswerHTTPClientFactory factory = new (async (_, cancellationToken) =>
        {
            await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, cancellationToken);

            return Success(Answer);
        }) { Timeout = TimeSpan.FromMilliseconds(50) };

        LauncherRelease? release = await CreateService(factory).GetNewestRelease("COMPEL");

        using (Assert.Multiple())
        {
            await Assert.That(release).IsNull();
            await Assert.That(Logger.Entries.Single().Level).IsEqualTo(LogLevel.Warning);
        }
    }

    [Test]
    public async Task A_Failure_Is_Kept_For_A_Shorter_While_Than_An_Answer()
    {
        bool reachable = false;

        FixedAnswerHTTPClientFactory factory = new ((_, _) => reachable ? Task.FromResult(Success(Answer)) : throw new HttpRequestException("No Such Host Is Known"));
        LauncherReleaseService service = CreateService(factory);

        await service.GetNewestRelease("COMPEL");

        LauncherRelease? soonAfter = await service.GetNewestRelease("COMPEL");

        int requestsSoonAfter = factory.RequestCount;

        reachable = true;

        Clock.Advance(TimeSpan.FromMinutes(10));

        LauncherRelease? later = await service.GetNewestRelease("COMPEL");

        using (Assert.Multiple())
        {
            await Assert.That(soonAfter).IsNull();
            await Assert.That(requestsSoonAfter).IsEqualTo(1);
            await Assert.That(later?.Tag).IsEqualTo("v3.0.0");
        }
    }

    private LauncherReleaseService CreateService(FixedAnswerHTTPClientFactory factory) => new (factory, Clock, Logger);

    private static HttpResponseMessage Success(string body)
        => new (HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
}
