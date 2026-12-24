namespace ASPIRE.Tests.DAWNBRINGER.WebPortal.UI.Helpers;

/// <summary>
///     A clock which stands still until the test moves it.
/// </summary>
public sealed class AdjustableTimeProvider : TimeProvider
{
    private DateTimeOffset Now { get; set; } = new (2027, 1, 1, 12, 0, 0, TimeSpan.Zero);

    public void Advance(TimeSpan duration) => Now += duration;

    public override DateTimeOffset GetUtcNow() => Now;
}
