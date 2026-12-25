namespace KONGOR.MasterServer.Controllers.MessageOfTheDay;

/// <summary>
///     Serves the message of the day, which the client's home page panel loads from the address it is given with "-webserver", and the pictures of its cards.
///     The items are the permanent ones from the master server's configuration together with the events administrators keep in the distributed cache.
/// </summary>
[ApiController]
public class MessageOfTheDayController(IDatabase distributedCache, IMemoryCache memoryCache, IOptions<OperationalConfiguration> configuration) : ControllerBase
{
    private IDatabase DistributedCache { get; } = distributedCache;
    private IMemoryCache MemoryCache { get; } = memoryCache;
    private OperationalConfiguration Configuration { get; } = configuration.Value;

    private const string PageMemoryCacheKey = "MESSAGE-OF-THE-DAY-PAGE";

    /// <summary>
    ///     How long a built page is served from memory; an added, edited, or deleted event shows once it passes.
    /// </summary>
    private static readonly TimeSpan PageLifetime = TimeSpan.FromSeconds(10);

    /// <summary>
    ///     Returns the message of the day page with every published, unexpired item, newest first.
    ///     The client appends a "lang" query parameter, which is ignored, because every item is in English.
    ///     Every player's home page loads this page, so the page is built at most once per <see cref="PageLifetime"/>, because building it reads every event's picture from the distributed cache.
    /// </summary>
    [HttpGet("motd", Name = "Message Of The Day Page")]
    public async Task<IActionResult> GetPage()
    {
        string? page = await MemoryCache.GetOrCreateAsync(PageMemoryCacheKey, async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = PageLifetime;

            IEnumerable<MessageOfTheDayItem> permanentItems = JSONConfiguration.MessageOfTheDayConfiguration.Items.Select(item => MessageOfTheDayPage.LinkToPortal(item, Configuration.PortalURL));

            List<MessageOfTheDayItem> items = MessageOfTheDayPage.Visible([.. permanentItems, .. await DistributedCache.GetMessageOfTheDayEvents()], DateTimeOffset.UtcNow);

            return MessageOfTheDayPage.Render(items);
        });

        return Content(page ?? string.Empty, "text/html");
    }

    /// <summary>
    ///     Returns an item's picture, decoded from its stored base64, with the media type its header names.
    ///     The address carries a version of the picture, so a changed picture gets a new address and this one can be cached for good.
    /// </summary>
    [HttpGet("motd/pictures/{id:guid}", Name = "Message Of The Day Picture")]
    public async Task<IActionResult> GetPicture(Guid id)
    {
        MessageOfTheDayItem? item = JSONConfiguration.MessageOfTheDayConfiguration.Items.SingleOrDefault(candidate => candidate.ID == id)
            ?? await DistributedCache.GetMessageOfTheDayEvent(id);

        if (item is null)
            return NotFound();

        byte[] picture;

        try
        {
            picture = Convert.FromBase64String(item.Picture);
        }

        catch (FormatException)
        {
            return NotFound();
        }

        // Only A Picture Whose Header Names A Known Type Is Served, So Nothing Else Can Be Passed Off As One
        if (PictureFormat.Read(picture) is not { } information)
            return NotFound();

        Response.Headers.CacheControl = "public, max-age=31536000, immutable";

        return File(picture, information.ContentType);
    }
}
