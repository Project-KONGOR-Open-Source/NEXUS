namespace DAWNBRINGER.WebPortal.UI.Services;

/// <summary>
///     Asks GitHub for the newest release of a launcher, and keeps the answer for every visitor, because GitHub answers only a limited number of requests from one address.
/// </summary>
public class LauncherReleaseService(IHttpClientFactory httpClientFactory, TimeProvider timeProvider, ILogger<LauncherReleaseService> logger)
{
    public const string HTTPClientName = "LauncherReleases";

    /// <summary>
    ///     How long an answer is kept, which is also how long a new release can take to show.
    /// </summary>
    private static readonly TimeSpan AnswerLifetime = TimeSpan.FromMinutes(15);

    /// <summary>
    ///     How long the portal does without an answer before it asks again.
    /// </summary>
    private static readonly TimeSpan FailureLifetime = TimeSpan.FromMinutes(5);

    private static readonly JsonSerializerOptions SerialiserOptions = new () { RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true };

    private IHttpClientFactory HTTPClientFactory { get; } = httpClientFactory;
    private TimeProvider TimeProvider { get; } = timeProvider;
    private ILogger<LauncherReleaseService> Logger { get; } = logger;

    private Dictionary<string, Answer> Answers { get; } = [];

    private Lock Lock { get; } = new ();

    /// <summary>
    ///     Gets the newest release of a launcher, or <see langword="null"/> if GitHub does not answer with one.
    ///     Visitors who arrive while a request is under way wait for that request rather than sending their own.
    /// </summary>
    public Task<LauncherRelease?> GetNewestRelease(string launcher)
    {
        lock (Lock)
        {
            if (Answers.TryGetValue(launcher, out Answer? answer) is false || IsOutdated(answer))
            {
                // The Request Belongs To Every Visitor Who Waits For It, So It Runs Apart From The Connection Of The Visitor Who Happens To Start It
                answer = new Answer(Task.Run(() => RequestNewestRelease(launcher)), TimeProvider.GetUtcNow());

                Answers[launcher] = answer;
            }

            return answer.Release;
        }
    }

    private bool IsOutdated(Answer answer)
    {
        bool failed = answer.Release is { IsCompletedSuccessfully: true, Result: null };

        return TimeProvider.GetUtcNow() - answer.RequestedAt >= (failed ? FailureLifetime : AnswerLifetime);
    }

    private async Task<LauncherRelease?> RequestNewestRelease(string launcher)
    {
        try
        {
            using HttpClient client = HTTPClientFactory.CreateClient(HTTPClientName);

            return await client.GetFromJsonAsync<LauncherRelease>($"{launcher}/releases/latest", SerialiserOptions)
                ?? throw new JsonException("The Answer Is NULL");
        }

        // Whatever Goes Wrong Here, The Page Still Works Without The Answer, So Nothing May Reach The Visitor
        catch (Exception exception)
        {
            Logger.LogWarning(exception, "The Newest Release Of {Launcher} Could Not Be Read From GitHub, So Its Downloads Lead To Its Release Page", launcher);

            return null;
        }
    }

    private sealed record Answer(Task<LauncherRelease?> Release, DateTimeOffset RequestedAt);
}
