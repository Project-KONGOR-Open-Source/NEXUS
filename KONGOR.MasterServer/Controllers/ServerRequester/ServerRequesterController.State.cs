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
            RegistrationRemoval removal = await DistributedCache.RemoveMatchServerRegistration(matchServer);

            if (removal is RegistrationRemoval.Removed)
            {
                Logger.LogInformation(@"Match Server ID ""{MatchServerID}"" Was Removed On Its Shutdown", matchServer.ID);

                await DistributedCache.PublishMatchServerShutdown(matchServer.ID);
            }

            else
                Logger.LogInformation(@"Match Server ID ""{MatchServerID}"" Was Not Removed On Its Shutdown ({RegistrationRemoval}), Because Its Registration Was Gone Or No Longer Carried Its Session Cookie", matchServer.ID, removal);

            return Ok();
        }

        // A Copy-On-Write Master Requests This With Its Own Session Cookie As It Exits, Whereas A Match Server Forked From It Has Its Own
        CopyOnWriteMaster? copyOnWriteMaster = await DistributedCache.GetCopyOnWriteMasterBySessionCookie(session);

        if (copyOnWriteMaster is not null)
        {
            RegistrationRemoval removal = await DistributedCache.RemoveCopyOnWriteMasterRegistration(copyOnWriteMaster);

            if (removal is RegistrationRemoval.Removed)
            {
                Logger.LogInformation(@"Copy-On-Write Master ID ""{CopyOnWriteMasterID}"" For Host Account ""{HostAccountName}"" Was Removed On Its Shutdown",
                    copyOnWriteMaster.ID, copyOnWriteMaster.HostAccountName);
            }

            else
            {
                Logger.LogInformation(@"Copy-On-Write Master ID ""{CopyOnWriteMasterID}"" For Host Account ""{HostAccountName}"" Was Not Removed On Its Shutdown ({RegistrationRemoval}), Because Its Registration Was Gone Or No Longer Carried Its Session Cookie",
                    copyOnWriteMaster.ID, copyOnWriteMaster.HostAccountName, removal);
            }
        }

        return Ok();
    }
}
