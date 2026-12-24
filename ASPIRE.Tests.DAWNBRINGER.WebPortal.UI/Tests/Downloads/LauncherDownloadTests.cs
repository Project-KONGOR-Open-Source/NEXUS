namespace ASPIRE.Tests.DAWNBRINGER.WebPortal.UI.Tests.Downloads;

/// <summary>
///     Tests for where the button of a platform leads, with an answer from GitHub and without one.
/// </summary>
public sealed class LauncherDownloadTests
{
    private const string ReleasePage = "https://github.com/Project-KONGOR-Open-Source/WILLOWMAKER/releases/latest";

    private static readonly LauncherRelease Release = new ("v2.2.0",
    [
        NewFile("linux-arm64-v2.2.0.zip"), NewFile("linux-x64-v2.2.0.zip"),
        NewFile("macos-arm64-v2.2.0.zip"), NewFile("macos-x64-v2.2.0.zip"),
        NewFile("windows-arm64-v2.2.0.zip"), NewFile("windows-x64-v2.2.0.zip")
    ]);

    [Test]
    [Arguments("windows", "x64")]
    [Arguments("windows", "arm64")]
    [Arguments("linux", "x64")]
    [Arguments("linux", "arm64")]
    public async Task A_Button_Leads_To_The_File_Of_Its_Platform_And_Architecture(string platform, string architecture)
    {
        LauncherDownload download = LauncherDownload.Choose("WILLOWMAKER", Release, platform, architecture);

        using (Assert.Multiple())
        {
            await Assert.That(download.URL).IsEqualTo($"https://downloads.example.com/{platform}-{architecture}-v2.2.0.zip");
            await Assert.That(download.IsFile).IsTrue();
            await Assert.That(download.Size).IsEqualTo("24 MB");
        }
    }

    [Test]
    public async Task A_Button_Leads_To_The_Release_Page_Without_An_Answer()
    {
        LauncherDownload download = LauncherDownload.Choose("WILLOWMAKER", release: null, "windows", "x64");

        using (Assert.Multiple())
        {
            await Assert.That(download.URL).IsEqualTo(ReleasePage);
            await Assert.That(download.IsFile).IsFalse();
            await Assert.That(download.Size).IsNull();
        }
    }

    [Test]
    public async Task A_Button_Leads_To_The_Release_Page_If_The_Release_Has_No_File_For_It()
    {
        LauncherRelease release = Release with { Files = [NewFile("windows-x64-v2.2.0.zip"), NewFile("linux-x64-v2.1.0.zip"), NewFile("linux-x64-v2.2.0.zip.sha256")] };

        LauncherDownload download = LauncherDownload.Choose("WILLOWMAKER", release, "linux", "x64");

        await Assert.That(download.URL).IsEqualTo(ReleasePage);
    }

    [Test]
    public async Task The_Version_Is_The_Tag_Without_Its_Letter()
    {
        await Assert.That(Release.Version).IsEqualTo("2.2.0");
    }

    private static LauncherReleaseFile NewFile(string name) => new (name, $"https://downloads.example.com/{name}", 25_165_824);
}
