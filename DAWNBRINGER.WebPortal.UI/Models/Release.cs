namespace DAWNBRINGER.WebPortal.UI.Models;

/// <summary>
///     A release of the game, and the component which holds its notes.
/// </summary>
public record Release(string Version, DateOnly Date, Type Component);
