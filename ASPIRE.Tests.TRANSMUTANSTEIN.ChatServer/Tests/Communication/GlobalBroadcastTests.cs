namespace ASPIRE.Tests.TRANSMUTANSTEIN.ChatServer.Tests.Communication;

/// <summary>
///     Tests that only staff can send a message to every connected client, because the seeded match moderator's password is public.
/// </summary>
[NotInParallel(nameof(ChatServerHost))]
public sealed class GlobalBroadcastTests
{
    [Test]
    public async Task Only_The_Broadcast_Of_A_Staff_Account_Reaches_The_Other_Clients()
    {
        await using RunningClientSession moderator = RunningClientSession.Start(CreateAccount(970_001, "BroadcastModerator", AccountType.MatchModerator));
        await using RunningClientSession staff = RunningClientSession.Start(CreateAccount(970_002, "BroadcastStaff", AccountType.Staff));
        await using RunningClientSession recipient = RunningClientSession.Start(CreateAccount(970_003, "BroadcastRecipient", AccountType.Legacy));

        Context.ClientChatSessions[recipient.Session.Account.Name] = recipient.Session;

        try
        {
            Broadcast(moderator.Session, "From The Moderator");
            Broadcast(staff.Session, "From The Staff");

            (ushort _, string message) = await recipient.ReadNotice();

            await Assert.That(message).IsEqualTo("From The Staff");
        }

        finally
        {
            Context.ClientChatSessions.TryRemove(recipient.Session.Account.Name, out ClientChatSession? _);
        }
    }

    private static void Broadcast(ClientChatSession sender, string message)
    {
        ChatBuffer buffer = new ();

        buffer.WriteCommand(ChatProtocol.Command.CHAT_CMD_MESSAGE_ALL);
        buffer.WriteInt8(0);  // Broadcast Type: Every Connected Client
        buffer.WriteInt32(0); // Event ID, Which This Type Does Not Use
        buffer.WriteString(message);

        new MessageAll().Process(sender, buffer);
    }

    private static Account CreateAccount(int accountID, string accountName, AccountType accountType) => new ()
    {
        ID = accountID,
        Name = accountName,
        Type = accountType,
        IsMain = true,
        User = null!
    };
}
