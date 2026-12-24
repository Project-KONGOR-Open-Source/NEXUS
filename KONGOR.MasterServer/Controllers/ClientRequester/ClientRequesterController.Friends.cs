namespace KONGOR.MasterServer.Controllers.ClientRequester;

public partial class ClientRequesterController
{
    private async Task<IActionResult> RemoveFriend()
    {
        string? cookie = Request.Form["cookie"];

        if (cookie is null)
            return BadRequest(@"Missing Value For Form Parameter ""cookie""");

        string? friendIDString = Request.Form["buddy_id"];

        if (friendIDString is null)
            return BadRequest(@"Missing Value For Form Parameter ""buddy_id""");

        if (int.TryParse(friendIDString, out int friendID).Equals(false))
            return BadRequest(@"Invalid Value For Form Parameter ""buddy_id""");

        // Validate Session Cookie And Get Account Name
        (bool isValid, string? accountName) = await DistributedCache.ValidateAccountSessionCookie(cookie);

        if (isValid.Equals(false) || accountName is null)
        {
            Logger.LogWarning($@"IP Address ""{Request.HttpContext.Connection.RemoteIpAddress?.MapToIPv4().ToString() ?? "UNKNOWN"}"" Attempted To Remove Friend With Invalid Cookie ""{cookie}""");

            return Unauthorized($@"Unrecognised Cookie ""{cookie}""");
        }

        // Load Requester's Account
        Account requesterAccount = await MerrickContext.Accounts
            .SingleAsync(account => account.Name.Equals(accountName));

        int sidesWithFriendship = await MerrickContext.RemoveFriendship(requesterAccount.ID, friendID);

        // Two Players Can Remove Each Other At The Same Time, And A Player Can Remove A Friend Again Whose First Removal Never Reached The Chat Server
        if (sidesWithFriendship is 0)
        {
            Logger.LogInformation(@"Account ""{AccountName}"" (ID: {AccountID}) Removed Friend With ID {FriendID}, But Neither Of The Two Accounts Had The Other As A Friend",
                requesterAccount.Name, requesterAccount.ID, friendID);
        }

        // Every Friendship Is Saved On Both Sides Together, So One Which Only One Of The Two Accounts Had Is A Fault, Although It Is Removed Like Any Other
        if (sidesWithFriendship is 1)
        {
            Logger.LogError(@"[BUG] Account ""{AccountName}"" (ID: {AccountID}) Removed Friend With ID {FriendID}, But Only One Of The Two Accounts Had The Other As A Friend",
                requesterAccount.Name, requesterAccount.ID, friendID);
        }

        // If Notification Data Is Present In The Response, The Game Client Then Sends A CHAT_CMD_NOTIFY_BUDDY_REMOVE Request To The Chat Server
        // It Is Always Present, Because The Chat Server Then Gives Both Sessions The Friends Which Are Saved, Whether Or Not This Removal Was The One Which Ended The Friendship
        Dictionary<string, object> response = new ()
        {
            { "remove_buddy", "OK" },
            { "notification", new Dictionary<string, int>
                {
                    { $"{Guid.CreateVersion7().GetDeterministicInt32Hash()}", requesterAccount.ID },  // ID Of The Notification Sent To The Friend Removal Requester
                    { $"{Guid.CreateVersion7().GetDeterministicInt32Hash()}", friendID }              // ID Of The Notification Sent To The Removed Friend
                }
            }
        };

        return Ok(PhpSerialization.Serialize(response));

        // NOTE: There Is A Bug In The Game Client Where It Fails To Remove The Last Friend In The Friends List Without Performing A Logout/Login Cycle
    }
}
