namespace KONGOR.MasterServer.Controllers.StatisticsRequester;

public partial class StatisticsRequesterController
{
    private async Task<IActionResult> HandleStatsSubmission(StatsForSubmissionRequestForm form)
    {
        if (form.Session is null)
            return BadRequest(@"Missing Value For Form Parameter ""session""");

        MatchServer? matchServer = await DistributedCache.GetMatchServerBySessionCookie(form.Session);

        if (matchServer is null)
            return Unauthorized($@"No Match Server Could Be Found For Session Cookie ""{form.Session}""");

        // Snapshot The Match Information From The Distributed Cache Before Removing It
        // From This Point Forward, The Database Snapshot Is The Single Source Of Truth
        MatchInformation? matchInformation = await DistributedCache.GetMatchInformation(form.MatchStats.MatchID);

        string? matchInformationSnapshot = matchInformation is not null
            ? JsonSerializer.Serialize(matchInformation)
            : null;

        IActionResult? refusal = await StoreStatistics(form, matchInformation, () =>
        {
            MatchStatistics matchStatistics = form.ToMatchStatistics(matchServer.ID, matchServer.HostAccountName);

            matchStatistics.MatchInformationSnapshot = matchInformationSnapshot;

            return matchStatistics;
        });

        if (refusal is not null)
            return refusal;

        // Remove The Match Information From The Distributed Cache Now That The Database Snapshot Is The Single Source Of Truth
        await DistributedCache.RemoveMatchInformation(form.MatchStats.MatchID);

        // Submitted Statistics Show That The Match Is Over, So Its Locks Are Lifted
        await LiftMatchLocks(matchServer.ID, form.MatchStats.MatchID);

        return Ok(PhpSerialization.Serialize(new StatisticsSubmissionResponse()));
    }

    private async Task<IActionResult> HandleStatsResubmission(StatsForSubmissionRequestForm form)
    {
        if (form.HostAccountName is null)
            return BadRequest(@"Missing Value For Form Parameter ""login""");

        // The Host Account Name Is Expected To End With A Colon (":") Character
        // Which The Match Server Launcher Uses To Separate The Host Account Name From The Match Server Instance ID
        form.HostAccountName = form.HostAccountName.TrimEnd(':');

        Account? hostAccount = await MerrickContext.Accounts.Include(account => account.User).SingleOrDefaultAsync(account => account.Name.Equals(form.HostAccountName));

        if (hostAccount is null)
            return NotFound($@"Unable To Retrieve Account For Host Account Name ""{hostAccount}""");

        if (form.HostAccountPasswordHash is null)
            return BadRequest(@"Missing Value For Form Parameter ""pass""");

        string computedSRPPasswordHash = SRPAuthenticationHandlers.ComputeSRPPasswordHash(form.HostAccountPasswordHash, hostAccount.User.SRPPasswordSalt, passwordIsHashed: true);
        string expectedSRPPasswordHash = hostAccount.User.SRPPasswordHash;

        if (computedSRPPasswordHash.Equals(expectedSRPPasswordHash) is false)
            return Unauthorized("Invalid Host Account Password");

        if (form.StatsResubmissionKey is null)
            return BadRequest(@"Missing Value For Form Parameter ""resubmission_key""");

        string computedStatsResubmissionKey = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(form.MatchStats.MatchID + MatchStatsSubmissionSalt))).ToLower();
        string expectedStatsResubmissionKey = form.StatsResubmissionKey;

        if (computedStatsResubmissionKey.Equals(expectedStatsResubmissionKey) is false)
            return Unauthorized("Invalid Match Statistics Resubmission Key");

        if (form.ServerID is null)
            return BadRequest(@"Missing Value For Form Parameter ""server_id""");

        MatchServer? matchServer = (await DistributedCache.GetMatchServersByAccountName(hostAccount.Name)).SingleOrDefault(server => server.ID == form.ServerID);

        if (matchServer is null)
            Logger.LogInformation($@"Match Server ID {form.ServerID} Hosted By ""{hostAccount.Name}"" Is No Longer Online While Match Statistics For Match ID {form.MatchStats.MatchID} Are Being Resubmitted");

        // Snapshot The Match Information From The Distributed Cache Before Removing It, As For Submitted Statistics
        MatchInformation? matchInformation = await DistributedCache.GetMatchInformation(form.MatchStats.MatchID);

        string? matchInformationSnapshot = matchInformation is not null
            ? JsonSerializer.Serialize(matchInformation)
            : null;

        IActionResult? refusal = await StoreStatistics(form, matchInformation, () =>
        {
            MatchStatistics matchStatistics = form.ToMatchStatistics();

            matchStatistics.MatchInformationSnapshot = matchInformationSnapshot;

            return matchStatistics;
        });

        if (refusal is not null)
            return refusal;

        // Remove The Match Information From The Distributed Cache Now That The Database Snapshot Is The Single Source Of Truth
        await DistributedCache.RemoveMatchInformation(form.MatchStats.MatchID);

        // Resubmitted Statistics Show That The Match Is Over, So Its Locks Are Lifted
        await LiftMatchLocks(form.ServerID.Value, form.MatchStats.MatchID);

        return Ok(PhpSerialization.Serialize(new StatisticsResubmissionResponse(form.MatchStats.MatchID)));
    }

    /// <summary>
    ///     Stores the statistics which <see cref="StageStatistics"/> stages.
    ///     Another request can store a row which the save adds after the statistics have checked for it, as when the match server's report of a leave records the leave of a participant, and a unique index then refuses the whole save, so the statistics are staged again against the stored rows, which counts nothing twice.
    ///     They are staged again only while each refused save is followed by one of its rows being found stored, which they then no longer add, so the rows which they can add bound how often that happens, and a refusal which no stored row explains, as when the statistics name an account twice, surfaces as it is.
    ///     Returns the response to send instead when the statistics cannot be staged, or <see langword="null"/> once they are stored.
    /// </summary>
    private async Task<IActionResult?> StoreStatistics(StatsForSubmissionRequestForm form, MatchInformation? matchInformation, Func<MatchStatistics> createMatchStatistics)
    {
        while (true)
        {
            try
            {
                return await MerrickContext.Database.CreateExecutionStrategy().ExecuteAsync(() => StageAndSaveStatistics(form, matchInformation, createMatchStatistics));
            }

            catch (DbUpdateException exception) when (exception.InnerException is SqlException { Number: 2601 or 2627 })
            {
                List<object> refusedRows = [.. MerrickContext.ChangeTracker.Entries().Where(entry => entry.State is EntityState.Added).Select(entry => entry.Entity)];

                // The Staged Changes Were Computed From What Was Stored Before The Other Request's Row, So They Are Discarded Rather Than Saved Again
                MerrickContext.ChangeTracker.Clear();

                // Without Another Request's Row To Explain It, The Refusal Comes From The Statistics Themselves, Which Staging Them Again Would Not Change
                if (await AnyRefusedRowIsStored(form.MatchStats.MatchID, refusedRows) is false)
                    throw;

                Logger.LogInformation(@"Another Request Stored Part Of The Statistics Of Match ID ""{MatchID}"" While They Were Being Stored, So They Are Staged Again", form.MatchStats.MatchID);
            }
        }
    }

    /// <summary>
    ///     Stages and saves the statistics in a transaction which holds the users of the participants.
    ///     The accounts of one user can finish different matches at the same moment, and each match adds to what the user has, so the matches of one user are counted one after another.
    /// </summary>
    private async Task<IActionResult?> StageAndSaveStatistics(StatsForSubmissionRequestForm form, MatchInformation? matchInformation, Func<MatchStatistics> createMatchStatistics)
    {
        // The Transaction Is Repeated After A Transient Failure, And Only What Is Read After The Users Are Held Is Certain To Be Current
        MerrickContext.ChangeTracker.Clear();

        await using IDbContextTransaction transaction = await MerrickContext.Database.BeginTransactionAsync();

        List<string> accountNames = [.. form.PlayerStats.Values.Select(heroes => Account.SeparateClanTagFromAccountName(heroes.Values.Single().AccountName).AccountName)];

        // Always Holding Users In The Same Order Keeps Two Matches Which Share Some Of Them From Waiting On Each Other
        List<int> userIDs = await MerrickContext.Accounts
            .Where(account => accountNames.Contains(account.Name))
            .Select(account => account.User.ID).Distinct().OrderBy(userID => userID).ToListAsync();

        foreach (int userID in userIDs)
            await MerrickContext.Database.SqlQuery<int>($"SELECT [ID] AS [Value] FROM [core].[Users] WITH (UPDLOCK) WHERE [ID] = {userID}").ToListAsync();

        IActionResult? refusal = await StageStatistics(form, matchInformation, createMatchStatistics);

        if (refusal is not null)
            return refusal;

        await MerrickContext.SaveChangesAsync();
        await transaction.CommitAsync();

        return null;
    }

    /// <summary>
    ///     Whether another request has stored any of the rows which a refused save of the statistics of the match added: the statistics of the match, those of a participant, a leave, or the mastery of an account.
    ///     The statistics found each of these rows missing when they were staged, so one found stored now is one more row than before the save.
    /// </summary>
    private async Task<bool> AnyRefusedRowIsStored(int matchID, IReadOnlyCollection<object> refusedRows)
    {
        List<int> participantAccountIDs = [.. refusedRows.OfType<MatchParticipantStatistics>().Select(participant => participant.AccountID)];
        List<int> leaverAccountIDs = [.. refusedRows.OfType<MatchLeave>().Select(leave => leave.AccountID)];
        List<int> masteryAccountIDs = [.. refusedRows.OfType<Mastery>().Select(mastery => mastery.AccountID)];

        return (refusedRows.OfType<MatchStatistics>().Any() && await MerrickContext.MatchStatistics.AnyAsync(statistics => statistics.MatchID == matchID))
            || await MerrickContext.MatchParticipantStatistics.AnyAsync(participant => participant.MatchID == matchID && participantAccountIDs.Contains(participant.AccountID))
            || await MerrickContext.MatchLeaves.AnyAsync(leave => leave.MatchID == matchID && leaverAccountIDs.Contains(leave.AccountID))
            || await MerrickContext.Masteries.AnyAsync(mastery => masteryAccountIDs.Contains(mastery.AccountID));
    }

    /// <summary>
    ///     Stages the statistics of the match, unless they have been stored before, and those of each participant whose statistics have not been stored before, together with the rewards and the counts which they bring.
    ///     Returns the response to send instead when the account of a participant cannot be found, or <see langword="null"/> once the statistics are staged.
    /// </summary>
    private async Task<IActionResult?> StageStatistics(StatsForSubmissionRequestForm form, MatchInformation? matchInformation, Func<MatchStatistics> createMatchStatistics)
    {
        MatchStatistics? existingMatchStatistics = await MerrickContext.MatchStatistics.SingleOrDefaultAsync(stats => stats.MatchID == form.MatchStats.MatchID);

        MatchStatistics matchStatistics;

        if (existingMatchStatistics is null)
        {
            matchStatistics = createMatchStatistics();

            await MerrickContext.MatchStatistics.AddAsync(matchStatistics);
        }

        else
        {
            Logger.LogError($"[BUG] Match Statistics For Match ID {form.MatchStats.MatchID} Have Already Been Submitted");

            matchStatistics = existingMatchStatistics;
        }

        foreach (int playerIndex in form.PlayerStats.Keys)
        {
            // The Match Server Sends The Account Name With The Clan Tag Combined Into A Single String Value So We Need To Separate Them
            string accountName = Account.SeparateClanTagFromAccountName(form.PlayerStats[playerIndex].Values.Single().AccountName).AccountName;

            MatchParticipantStatistics? existingMatchParticipantStatistics = await MerrickContext.MatchParticipantStatistics
                .SingleOrDefaultAsync(stats => stats.MatchID == form.MatchStats.MatchID && stats.AccountName == accountName);

            if (existingMatchParticipantStatistics is null)
            {
                Account? account = await MerrickContext.Accounts
                    .Include(account => account.Clan)
                    .Include(account => account.User)
                    .SingleOrDefaultAsync(account => account.Name.Equals(accountName));

                if (account is null)
                {
                    Logger.LogError($@"[BUG] Unable To Retrieve Account For Account Name ""{accountName}""");

                    return NotFound($@"Unable To Retrieve Account For Account Name ""{accountName}""");
                }

                MatchParticipantStatistics matchParticipantStatistics = form.ToMatchParticipantStatistics(playerIndex, account.ID, account.Name, account.Clan?.ID, account.Clan?.Tag);

                await MerrickContext.MatchParticipantStatistics.AddAsync(matchParticipantStatistics);

                await MatchCompletionRewardsHandler.Apply(MerrickContext, Logger, account, matchInformation, matchStatistics, matchParticipantStatistics, form.GetGroupSize(playerIndex, matchInformation));
            }

            else Logger.LogError($@"[BUG] Player Statistics For Account Name ""{accountName}"" In Match ID {form.MatchStats.MatchID} Have Already Been Submitted");
        }

        return null;
    }

    /// <summary>
    ///     Lifts the locks of a match whose statistics have been saved, while the locks of any newer match on the same match server are kept.
    ///     A failure is logged rather than failing the request, because the statistics matter more than lifting the locks early, and every lock expires on its own.
    /// </summary>
    private async Task LiftMatchLocks(int serverID, int matchID)
    {
        try
        {
            await DistributedCache.RemoveMatchLocksForServer(serverID, matchLock => matchLock.MatchID == matchID);
        }

        catch (Exception exception)
        {
            Logger.LogError(exception, @"Failed To Lift The Match Locks Of Match ID ""{MatchID}"" On Match Server ID ""{MatchServerID}"" After Its Statistics Were Saved", matchID, serverID);
        }
    }
}
