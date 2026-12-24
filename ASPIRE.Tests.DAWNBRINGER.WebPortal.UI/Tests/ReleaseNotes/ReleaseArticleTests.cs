namespace ASPIRE.Tests.DAWNBRINGER.WebPortal.UI.Tests.ReleaseNotes;

/// <summary>
///     Tests for what every release's notes render: headings which a screen reader can follow, and contents which lead to them.
/// </summary>
public sealed partial class ReleaseArticleTests
{
    public static IEnumerable<Release> Releases() => ReleaseCatalogue.Releases;

    [Test]
    [MethodDataSource(nameof(Releases))]
    public async Task Headings_Follow_The_Heading_Of_The_Release_Without_Skipping_A_Level(Release release)
    {
        int[] levels = [.. HeadingPattern().Matches(await Render(release)).Select(heading => int.Parse(heading.Groups["level"].Value))];

        using (Assert.Multiple())
        {
            await Assert.That(levels).IsNotEmpty();
            await Assert.That(levels[0]).IsEqualTo(3);
            await Assert.That(levels.Min()).IsEqualTo(3);
            await Assert.That(levels.Zip(levels.Skip(1), (current, next) => next - current).Max()).IsLessThanOrEqualTo(1);
        }
    }

    [Test]
    [MethodDataSource(nameof(Releases))]
    public async Task Every_Link_Of_The_Contents_Leads_To_One_Heading_In_The_Order_Of_The_Headings(Release release)
    {
        string html = await Render(release);

        string[] headings = [.. HeadingPattern().Matches(html).Where(heading => heading.Groups["level"].Value is "3" or "4").Select(heading => heading.Groups["identifier"].Value)];
        string[] links = [.. ContentsLinkPattern().Matches(html).Select(link => link.Groups["identifier"].Value)];

        using (Assert.Multiple())
        {
            await Assert.That(headings).HasDistinctItems();
            await Assert.That(links).IsEquivalentTo(headings, CollectionOrdering.Matching);
            await Assert.That(headings.All(heading => heading.StartsWith($"{release.Version}-"))).IsTrue();
        }
    }

    [Test]
    [MethodDataSource(nameof(Releases))]
    public async Task The_Browser_Itself_Follows_Every_Link_Within_The_Page(Release release)
    {
        string[] links = [.. PageLinkPattern().Matches(await Render(release)).Select(link => link.Value)];

        using (Assert.Multiple())
        {
            await Assert.That(links).IsNotEmpty();
            await Assert.That(links.Where(link => link.Contains(@"target=""_top""") is false)).IsEmpty();
        }
    }

    private static async Task<string> Render(Release release)
    {
        await using ServiceProvider services = new ServiceCollection().AddLogging().BuildServiceProvider();
        await using HtmlRenderer renderer = new (services, services.GetRequiredService<ILoggerFactory>());

        return await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<ReleaseArticle>(ParameterView.FromDictionary(new Dictionary<string, object?> { [nameof(ReleaseArticle.Release)] = release }))).ToHtmlString());
    }

    [GeneratedRegex(@"<h(?<level>[1-6])[^>]*?id=""(?<identifier>[^""]+)""")]
    private static partial Regex HeadingPattern();

    [GeneratedRegex(@"<a href=""/release-notes#(?<identifier>[^""]+)""[^>]* class=""release-contents-link""")]
    private static partial Regex ContentsLinkPattern();

    [GeneratedRegex(@"<a [^>]*href=""/release-notes#[^>]*>")]
    private static partial Regex PageLinkPattern();
}
