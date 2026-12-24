namespace DAWNBRINGER.WebPortal.UI.Models;

/// <summary>
///     The newest release of a launcher, as GitHub describes it.
/// </summary>
public record LauncherRelease([property: JsonPropertyName("tag_name")] string Tag, [property: JsonPropertyName("assets")] IReadOnlyList<LauncherReleaseFile> Files)
{
    [JsonIgnore]
    public string Version => Tag.TrimStart('v');
}

/// <summary>
///     One file of a launcher's release, with its size in bytes.
/// </summary>
public record LauncherReleaseFile([property: JsonPropertyName("name")] string Name, [property: JsonPropertyName("browser_download_url")] string DownloadURL, [property: JsonPropertyName("size")] long Size);
