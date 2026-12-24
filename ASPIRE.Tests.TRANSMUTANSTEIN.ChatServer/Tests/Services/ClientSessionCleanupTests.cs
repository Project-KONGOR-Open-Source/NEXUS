namespace ASPIRE.Tests.TRANSMUTANSTEIN.ChatServer.Tests.Services;

/// <summary>
///     Tests for what the end of a client's session leaves to the session which followed it.
/// </summary>
public sealed class ClientSessionCleanupTests
{
    [Test]
    public async Task A_Session_Which_Ends_After_The_Account_Has_Logged_In_Again_Leaves_The_Later_Session_Registered()
    {
        Account account = CreateAccount($"Cleanup{Guid.CreateVersion7():N}");

        await using RunningClientSession formerClient = RunningClientSession.Start(account);
        await using RunningClientSession laterClient = RunningClientSession.Start(account);

        formerClient.Session.Accept(account);

        // The Former Session Has Begun To End, But Has Not Given Its Registration Up Yet
        laterClient.Session.Accept(account);

        await formerClient.Session.Terminate();

        await Assert.That(Context.ClientChatSessions.GetValueOrDefault(account.Name)).IsSameReferenceAs(laterClient.Session);

        await laterClient.Session.Terminate();

        await Assert.That(Context.ClientChatSessions.ContainsKey(account.Name)).IsFalse();
    }

    private static Account CreateAccount(string accountName) => new ()
    {
        ID     = Math.Abs(Guid.NewGuid().GetHashCode()),
        Name   = accountName,
        IsMain = true,
        User   = new User
        {
            EmailAddress    = $"{accountName}@test.local",
            Role            = new Role { Name = "Player" },
            SRPPasswordSalt = string.Empty,
            SRPPasswordHash = string.Empty
        }
    };
}
