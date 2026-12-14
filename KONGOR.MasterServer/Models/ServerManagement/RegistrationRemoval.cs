namespace KONGOR.MasterServer.Models.ServerManagement;

/// <summary>
///     What became of the removal of a host's registration, which is removed only while it still carries the session cookie with which it was read.
/// </summary>
public enum RegistrationRemoval
{
    /// <summary>
    ///     The registration still carried the session cookie, and was removed.
    /// </summary>
    Removed,

    /// <summary>
    ///     The registration was already gone.
    /// </summary>
    AlreadyRemoved,

    /// <summary>
    ///     The registration had been replaced by one which carries another session cookie, as a relaunched host's does, and was kept.
    /// </summary>
    Replaced,

    /// <summary>
    ///     The registration was removed, but its host was found running right after, as it is when its handshake is accepted meanwhile, so the registration was written back.
    /// </summary>
    Restored
}
