namespace TRANSMUTANSTEIN.ChatServer.Domain.Matchmaking;

/// <summary>
///     The state of a player's slot in its match, as the match server answers the reconnect query.
/// </summary>
/// <param name="TimeRemaining">
///     How long the slot can still be reclaimed, in milliseconds, which is zero when it can no longer be reclaimed, or when the match server holds no such slot.
///     While the slot has a connection, it is the time which would be left if that connection were lost without the match server having noticed yet.
/// </param>
/// <param name="Connected">Whether the slot still has a connection, while which the match server ignores another connection of its account.</param>
public readonly record struct MatchSlotState(uint TimeRemaining, bool Connected);
