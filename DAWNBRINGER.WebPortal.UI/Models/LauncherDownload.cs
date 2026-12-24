namespace DAWNBRINGER.WebPortal.UI.Models;

/// <summary>
///     Where the download button of a launcher leads for one platform and one processor architecture.
/// </summary>
/// <param name="URL">The address of the file, or of the release page if the file is not known.</param>
/// <param name="Size">The size of the file for the reader, or <see langword="null"/> if the file is not known.</param>
public record LauncherDownload(string URL, string? Size)
{
    public bool IsFile => Size is not null;

    /// <summary>
    ///     Chooses the file by its name, which every release builds from the platform, the architecture, and the tag.
    /// </summary>
    public static LauncherDownload Choose(string launcher, LauncherRelease? release, string platform, string architecture)
    {
        LauncherReleaseFile? file = release?.Files.SingleOrDefault(candidate => candidate.Name == $"{platform}-{architecture}-{release.Tag}.zip");

        return file is not null
            ? new LauncherDownload(file.DownloadURL, string.Create(CultureInfo.InvariantCulture, $"{file.Size / 1_048_576.0:0} MB"))
            : new LauncherDownload($"https://github.com/Project-KONGOR-Open-Source/{launcher}/releases/latest", Size: null);
    }
}
