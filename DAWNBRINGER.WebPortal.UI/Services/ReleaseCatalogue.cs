namespace DAWNBRINGER.WebPortal.UI.Services;

/// <summary>
///     Knows every release which has notes on the portal, and which of them an address asks for.
///     A release is one component with a <see cref="ReleaseAttribute"/>, so adding that component is all that a new release needs.
/// </summary>
public static class ReleaseCatalogue
{
    /// <summary>
    ///     The fragment which names the newest release, whichever that is, so that a link to it never grows old.
    /// </summary>
    private const string LatestFragment = "latest";

    /// <summary>
    ///     Every release which has notes on the portal, newest first.
    /// </summary>
    public static IReadOnlyList<Release> Releases { get; } = Discover(typeof(ReleaseCatalogue).Assembly.GetTypes());

    /// <summary>
    ///     Finds the releases among the given types, and orders them by version, newest first.
    /// </summary>
    public static IReadOnlyList<Release> Discover(IEnumerable<Type> types)
    {
        List<Release> releases = [];

        foreach (Type type in types)
            if (type.GetCustomAttribute<ReleaseAttribute>() is { } release)
                releases.Add(new Release(release.Version, release.Date, type));

        return [.. releases.OrderByDescending(release => Version.Parse(release.Version))];
    }

    /// <summary>
    ///     Finds the release which the fragment of an address names: by its version alone, by one of its sections, whose names begin with the version, or as the latest one.
    /// </summary>
    public static Release? Find(IReadOnlyList<Release> releases, string address)
    {
        string fragment = GetFragment(address);

        if (fragment is LatestFragment)
            return releases.FirstOrDefault();

        return releases.SingleOrDefault(release => fragment == release.Version || fragment.StartsWith($"{release.Version}-", StringComparison.Ordinal));
    }

    /// <summary>
    ///     Decides which releases are open when the page is loaded: the one which the address names, or otherwise the newest one.
    /// </summary>
    public static IEnumerable<Release> OpenedAtFirst(IReadOnlyList<Release> releases, string address)
        => Find(releases, address) is { } release ? [release] : releases.Take(1);

    /// <summary>
    ///     Gets the identity of the element which an address names within its release, which is the release itself for the latest one, because no element carries that name.
    /// </summary>
    public static string GetElementID(Release release, string address)
        => GetFragment(address) is string fragment and not LatestFragment ? fragment : release.Version;

    /// <summary>
    ///     Gets the fragment of an address, without its leading character.
    /// </summary>
    private static string GetFragment(string address)
        => Uri.UnescapeDataString(new Uri(address).Fragment.TrimStart('#'));
}
