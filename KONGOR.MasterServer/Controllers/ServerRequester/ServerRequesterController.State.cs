namespace KONGOR.MasterServer.Controllers.ServerRequester;

public partial class ServerRequesterController
{
    private async Task<IActionResult> HandleShutdown()
    {
        string? session = Request.Form["session"];

        if (session is null)
            return BadRequest(@"Missing Value For Form Parameter ""session""");

        // A Match Server Requests This Only When It Exits In An Orderly Way, Whereas It Sends Its Disconnect To The Chat Server Before Every Reconnection As Well, So This Is Where The Registration Of A Match Server Which Has Gone Is Removed At Once, While That Of A Crashed One Is Left To The "StaleHostReaper"
        MatchServer? matchServer = await DistributedCache.GetMatchServerBySessionCookie(session);

        if (matchServer is not null)
        {
            await DistributedCache.RemoveMatchServerByID(matchServer.ID);

            Logger.LogInformation(@"Match Server ID ""{MatchServerID}"" Was Removed On Its Shutdown", matchServer.ID);
        }

        return Ok();
    }
}
