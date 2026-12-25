namespace ASPIRE.Tests.KONGOR.MasterServer.Models;

/// <summary>
///     Result of a complete SRP authentication flow.
/// </summary>
public class SRPAuthenticationData
{
    public required Account Account { get; init; }

    public string? Name { get; init; }

    public string? Email { get; init; }

    public required bool Success { get; init; }

    public string? ServerProof { get; init; }

    public string? Cookie { get; init; }

    public List<string>? ChatChannels { get; init; }

    /// <summary>
    ///     The address ("icb_url") which the client downloads custom account icons from.
    /// </summary>
    public string? CustomIconAddress { get; init; }

    /// <summary>
    ///     The only entry of the account information ("infos") which the login response carries.
    /// </summary>
    public IDictionary<object, object>? AccountInformation { get; init; }

    /// <summary>
    ///     The account's friends ("buddy_list"), by their account IDs.
    /// </summary>
    public IDictionary<object, object>? Friends { get; init; }

    public string? ErrorMessage { get; init; }
}
