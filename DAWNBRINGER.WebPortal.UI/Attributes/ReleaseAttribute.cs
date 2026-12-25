namespace DAWNBRINGER.WebPortal.UI.Attributes;

/// <summary>
///     Marks a component as the notes of one release, which is all that <see cref="ReleaseCatalogue"/> needs in order to find it.
/// </summary>
/// <param name="version">The version of the release, such as "5.26.12.31".</param>
/// <param name="date">The day of the release, as year, month, and day, such as "2026-12-31".</param>
[AttributeUsage(AttributeTargets.Class)]
public sealed class ReleaseAttribute(string version, string date) : Attribute
{
    public string Version { get; } = version;

    public DateOnly Date { get; } = DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture);
}
