namespace ASPIRE.Tests.DAWNBRINGER.WebPortal.UI.Tests.ReleaseNotes;

/// <summary>
///     Tests for how the releases are found and ordered, and for which of them an address opens.
/// </summary>
public sealed class ReleaseCatalogueTests
{
    private static readonly IReadOnlyList<Release> Releases = ReleaseCatalogue.Discover([typeof(SecondRelease), typeof(ComponentWithoutRelease), typeof(ThirdRelease), typeof(FirstRelease)]);

    [Test]
    public async Task Every_Component_Which_Names_A_Release_Is_Found_And_No_Other()
    {
        await Assert.That(Releases.Select(release => release.Component)).IsEquivalentTo(new[] { typeof(FirstRelease), typeof(SecondRelease), typeof(ThirdRelease) });
    }

    [Test]
    public async Task Releases_Are_Ordered_As_Versions_Newest_First()
    {
        // As Text, "5.27.9.1" Would Come Before "5.27.10.1"
        await Assert.That(Releases.Select(release => release.Version)).IsEquivalentTo(new[] { "5.27.10.1", "5.27.9.1", "5.26.12.31" }, CollectionOrdering.Matching);
    }

    [Test]
    public async Task A_Release_Carries_Its_Date()
    {
        await Assert.That(Releases[2].Date).IsEqualTo(new DateOnly(2026, 12, 31));
    }

    [Test]
    [Arguments("https://portal.example.com/release-notes#5.26.12.31")]
    [Arguments("https://portal.example.com/release-notes#5.26.12.31-client-launcher")]
    [Arguments("https://portal.example.com/release-notes?source=game#5%2E26%2E12%2E31")]
    public async Task A_Fragment_Addresses_Its_Release_Whatever_Its_Place(string address)
    {
        await Assert.That(ReleaseCatalogue.Find(Releases, address)?.Component).IsEqualTo(typeof(FirstRelease));
    }

    [Test]
    [Arguments("https://portal.example.com/release-notes")]
    [Arguments("https://portal.example.com/release-notes#")]
    [Arguments("https://portal.example.com/release-notes#5.26.12.3")]
    [Arguments("https://portal.example.com/release-notes#5.26.12.311")]
    [Arguments("https://portal.example.com/release-notes#4.10.1")]
    public async Task An_Unknown_Or_Missing_Fragment_Addresses_No_Release(string address)
    {
        await Assert.That(ReleaseCatalogue.Find(Releases, address)).IsNull();
    }

    [Test]
    public async Task A_Fresh_Page_Opens_The_Addressed_Release_Only()
    {
        await Assert.That(ReleaseCatalogue.OpenedAtFirst(Releases, "https://portal.example.com/release-notes#5.27.9.1")).IsEquivalentTo(new[] { Releases[1] });
    }

    [Test]
    [Arguments("https://portal.example.com/release-notes")]
    [Arguments("https://portal.example.com/release-notes#4.10.1")]
    public async Task A_Fresh_Page_Without_An_Addressed_Release_Opens_The_Newest_One_Only(string address)
    {
        await Assert.That(ReleaseCatalogue.OpenedAtFirst(Releases, address)).IsEquivalentTo(new[] { Releases[0] });
    }

    [Test]
    public async Task The_Latest_Release_Is_The_Newest_One()
    {
        const string address = "https://portal.example.com/release-notes#latest";

        using (Assert.Multiple())
        {
            await Assert.That(ReleaseCatalogue.Find(Releases, address)).IsEqualTo(Releases[0]);
            await Assert.That(ReleaseCatalogue.OpenedAtFirst(Releases, address)).IsEquivalentTo(new[] { Releases[0] });
        }
    }

    [Test]
    [Arguments("https://portal.example.com/release-notes#latest", "5.27.10.1")]
    [Arguments("https://portal.example.com/release-notes#5.27.10.1", "5.27.10.1")]
    [Arguments("https://portal.example.com/release-notes#5.27.10.1-client-bug-fixes", "5.27.10.1-client-bug-fixes")]
    public async Task The_Page_Scrolls_To_An_Element_Which_It_Has(string address, string elementID)
    {
        // No Element Is Called "latest", So The Page Must Scroll To The Release Itself
        await Assert.That(ReleaseCatalogue.GetElementID(Releases[0], address)).IsEqualTo(elementID);
    }

    [Test]
    public async Task The_Portal_Has_Release_Notes_And_No_Version_Twice()
    {
        using (Assert.Multiple())
        {
            await Assert.That(ReleaseCatalogue.Releases).IsNotEmpty();
            await Assert.That(ReleaseCatalogue.Releases.Select(release => release.Version)).HasDistinctItems();
        }
    }

    [Release("5.26.12.31", "2026-12-31")]
    private sealed class FirstRelease : ComponentBase;

    [Release("5.27.9.1", "2027-09-02")]
    private sealed class SecondRelease : ComponentBase;

    [Release("5.27.10.1", "2027-10-01")]
    private sealed class ThirdRelease : ComponentBase;

    private sealed class ComponentWithoutRelease : ComponentBase;
}
