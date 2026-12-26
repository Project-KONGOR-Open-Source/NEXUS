namespace ASPIRE.Tests.KONGOR.MasterServer.Tests.MessageOfTheDay;

/// <summary>
///     Pure-logic tests for which message of the day items show, in which order, and at which picture addresses.
/// </summary>
public sealed class MessageOfTheDayPage_Unit
{
    private static readonly DateTimeOffset Now = new (2026, 11, 2, 12, 0, 0, TimeSpan.Zero);

    [Test]
    public async Task Visible_Items_Are_Newest_First()
    {
        MessageOfTheDayItem oldest = NewItem("Oldest", Now.AddDays(-3), expires: null);
        MessageOfTheDayItem newest = NewItem("Newest", Now.AddHours(-1), expires: Now.AddDays(1));
        MessageOfTheDayItem middle = NewItem("Middle", Now.AddDays(-1), expires: null);

        List<MessageOfTheDayItem> visible = MessageOfTheDayPage.Visible([oldest, newest, middle], Now);

        await Assert.That(visible.Select(item => item.Title)).IsEquivalentTo(new[] { "Newest", "Middle", "Oldest" }, TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task A_Future_Item_Is_Hidden()
    {
        MessageOfTheDayItem scheduled = NewItem("Scheduled", Now.AddMinutes(1), expires: Now.AddDays(1));

        await Assert.That(MessageOfTheDayPage.Visible([scheduled], Now)).IsEmpty();
    }

    [Test]
    public async Task An_Expired_Item_Is_Hidden()
    {
        MessageOfTheDayItem expired = NewItem("Expired", Now.AddDays(-2), expires: Now);

        await Assert.That(MessageOfTheDayPage.Visible([expired], Now)).IsEmpty();
    }

    [Test]
    public async Task Editing_A_Picture_Changes_Its_Address()
    {
        MessageOfTheDayItem item = NewItem("Weekend Event", Now, expires: null);
        MessageOfTheDayItem edited = item with { Picture = Convert.ToBase64String([0x89, 0x50, 0x4E, 0x47, 0x01]) };

        using (Assert.Multiple())
        {
            await Assert.That(MessageOfTheDayPage.PictureAddress(item)).StartsWith($"/motd/pictures/{item.ID}?version=");
            await Assert.That(MessageOfTheDayPage.PictureAddress(item)).IsEqualTo(MessageOfTheDayPage.PictureAddress(item with { Title = "Renamed" }));
            await Assert.That(MessageOfTheDayPage.PictureAddress(edited)).IsNotEqualTo(MessageOfTheDayPage.PictureAddress(item));
        }
    }

    [Test]
    public async Task Code_Is_Shown_In_Ubuntu_Sans_Mono()
    {
        string html = MessageOfTheDayPage.Render([NewItem("Weekend Event", Now, expires: null)]);

        using (Assert.Multiple())
        {
            await Assert.That(html).Contains(@"@font-face { font-family: ""Ubuntu Sans Mono""; src: url(""/fonts/ubuntu-mono-regular.ttf"")");
            await Assert.That(html).Contains(@".body code, .body pre { font-family: ""Ubuntu Sans Mono"", monospace;");
        }
    }

    [Test]
    public async Task The_Page_Places_Its_Boxes_Without_The_Inset_Property()
    {
        string html = MessageOfTheDayPage.Render([NewItem("Weekend Event", Now, expires: null)]);

        // The In-Game Browser's Chromium Predates "inset", Ignores It, And Collapses Every Box Placed With It, So The Cards Vanish
        await Assert.That(html).DoesNotContain("inset:");
    }

    [Test]
    public async Task The_Welcome_Is_The_First_Permanent_Item()
    {
        List<MessageOfTheDayItem> visible = MessageOfTheDayPage.Visible(JSONConfiguration.MessageOfTheDayConfiguration.Items, DateTimeOffset.UtcNow);

        await Assert.That(visible[0].Title).IsEqualTo("Welcome To Project KONGOR");
    }

    [Test]
    public async Task The_Release_Notes_Name_No_Version_And_No_Date_So_That_They_Never_Grow_Old()
    {
        MessageOfTheDayItem releaseNotes = JSONConfiguration.MessageOfTheDayConfiguration.Items.Single(item => item.Title is "Release Notes");

        await Assert.That($"{releaseNotes.Subtitle} {releaseNotes.Body}".Any(char.IsDigit)).IsFalse();
    }

    [Test]
    [Arguments("https://portal.example.com")]
    [Arguments("https://portal.example.com/")]
    public async Task A_Link_To_The_Web_Portal_Gets_Its_Address(string portalURL)
    {
        MessageOfTheDayItem item = NewItem("Release Notes", Now, expires: null) with { Body = LinkingBody };

        await Assert.That(MessageOfTheDayPage.LinkToPortal(item, portalURL).Body)
            .IsEqualTo(@"<p>A body.</p><p><a href=""https://portal.example.com/release-notes"">Read The Release Notes</a></p><p>Thank you.</p>");
    }

    [Test]
    [Arguments(null)]
    [Arguments("")]
    [Arguments(" ")]
    public async Task A_Paragraph_With_A_Link_To_The_Web_Portal_Is_Left_Out_Without_Its_Address(string? portalURL)
    {
        MessageOfTheDayItem item = NewItem("Release Notes", Now, expires: null) with { Body = LinkingBody };

        await Assert.That(MessageOfTheDayPage.LinkToPortal(item, portalURL).Body).IsEqualTo("<p>A body.</p><p>Thank you.</p>");
    }

    [Test]
    public async Task No_Permanent_Item_Shows_The_Placeholder_With_Or_Without_The_Address_Of_The_Web_Portal()
    {
        using (Assert.Multiple())
        {
            foreach (MessageOfTheDayItem item in JSONConfiguration.MessageOfTheDayConfiguration.Items)
            {
                await Assert.That(MessageOfTheDayPage.LinkToPortal(item, "https://portal.example.com").Body).DoesNotContain("{");
                await Assert.That(MessageOfTheDayPage.LinkToPortal(item, portalURL: null).Body).DoesNotContain("{");
            }
        }
    }

    [Test]
    [Arguments("Development")]
    [Arguments("Production")]
    public async Task The_Shipped_Settings_Have_The_Complete_Address_Of_The_Web_Portal(string environment)
    {
        IConfiguration configuration = new ConfigurationBuilder().AddJsonFile(Path.Combine(AppContext.BaseDirectory, $"appsettings.{environment}.json"), optional: false).Build();

        string? portalURL = configuration.GetSection(OperationalConfiguration.ConfigurationSection)[nameof(OperationalConfiguration.PortalURL)];

        await Assert.That(Uri.TryCreate(portalURL, UriKind.Absolute, out Uri? address) && address.Scheme == Uri.UriSchemeHttps).IsTrue();
    }

    private const string LinkingBody = @"<p>A body.</p><p><a href=""{PORTAL}/release-notes"">Read The Release Notes</a></p><p>Thank you.</p>";

    private static MessageOfTheDayItem NewItem(string title, DateTimeOffset published, DateTimeOffset? expires)
        => new (Guid.CreateVersion7(), title, "a subtitle", "<p>A body.</p>", Convert.ToBase64String([0x89, 0x50, 0x4E, 0x47]), published, expires);
}
