namespace ASPIRE.Tests.TRANSMUTANSTEIN.ChatServer.Tests.Integration;

/// <summary>
///     Tests for the match server's report of a player whom it removed from its match with a leave, and for the count of that leave in the player's statistics.
///     Every well-formed report is acknowledged, whether it is recorded, was recorded before, or is refused, because the match server sends each report again after every reconnection until it is acknowledged.
///     A leave is stored once per account and match, and counted once, whichever of the report and the match's statistics arrives first, against the kind of match, which is known for the match's whole life.
///     Every test removes the match information and the match servers which it seeds, because every chat server host shares the unprefixed distributed cache, where match information is kept until the match's statistics arrive.
/// </summary>
[NotInParallel(nameof(ChatServerHost))]
public sealed class LeaverReportIntegrationTests(ServiceContainerContext containerContext)
{
    private const string HeroIdentifier = "Hero_Legionnaire";

    private const double RatingChange = -5.0;

    /// <summary>
    ///     The connection state ("c_state") which a match server's heartbeat sends during its match.
    /// </summary>
    private const string InMatchConnectionState = "3";

    /// <summary>
    ///     The connection state ("c_state") which a match server's heartbeat sends while it has no world loaded, as after its match has ended.
    /// </summary>
    private const string IdleConnectionState = "1";

    /// <summary>
    ///     How long a frame which is expected to arrive is awaited.
    /// </summary>
    private static readonly TimeSpan FrameTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    ///     How long a submission of statistics which must be answered is awaited, so that one which is never answered fails its test rather than holding it.
    /// </summary>
    private static readonly TimeSpan SubmissionTimeout = TimeSpan.FromSeconds(30);

    [Test]
    public async Task A_Report_Records_The_Leave_Once_And_Is_Acknowledged()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        (int accountID, _) = await ChatTestData.SeedAccount(host.Services, AccountType.Normal);

        (int serverID, _, TcpClient matchServer) = await SeedConnectedMatchServer(host);

        int matchID = await SeedMatchInformation(host, serverID, MatchType.AM_PUBLIC, "caldavar");

        try
        {
            (int AccountID, int MatchID)? acknowledgement = await ReportLeaver(matchServer, accountID, matchID);

            List<MatchLeave> leaves = await ReadLeaves(host, accountID);

            using (Assert.Multiple())
            {
                await Assert.That(acknowledgement).IsEqualTo((accountID, matchID));
                await Assert.That(leaves.Count).IsEqualTo(1);
                await Assert.That(leaves.Single().MatchID).IsEqualTo(matchID);
                await Assert.That(leaves.Single().StatisticsType).IsEqualTo(AccountStatisticsType.Public);
            }
        }

        finally
        {
            await RemoveMatchAndMatchServer(host, [matchID], serverID, matchServer);
        }
    }

    [Test]
    public async Task A_Repeated_Report_Changes_Nothing_And_Is_Acknowledged_Again()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        (int accountID, _) = await ChatTestData.SeedAccount(host.Services, AccountType.Normal);

        (int serverID, _, TcpClient matchServer) = await SeedConnectedMatchServer(host);

        int matchID = await SeedMatchInformation(host, serverID, MatchType.AM_PUBLIC, "caldavar");

        try
        {
            (int AccountID, int MatchID)? first = await ReportLeaver(matchServer, accountID, matchID);
            (int AccountID, int MatchID)? repeat = await ReportLeaver(matchServer, accountID, matchID);

            List<MatchLeave> leaves = await ReadLeaves(host, accountID);
            AccountStatistics statistics = await ReadAccountStatistics(host, accountID, AccountStatisticsType.Public);

            using (Assert.Multiple())
            {
                await Assert.That(first).IsEqualTo((accountID, matchID));
                await Assert.That(repeat).IsEqualTo((accountID, matchID));
                await Assert.That(leaves.Count).IsEqualTo(1);
                await Assert.That(statistics.MatchesPlayed).IsEqualTo(1);
                await Assert.That(statistics.MatchesDisconnected).IsEqualTo(1);
            }
        }

        finally
        {
            await RemoveMatchAndMatchServer(host, [matchID], serverID, matchServer);
        }
    }

    [Test]
    public async Task A_Report_For_A_Match_The_Reporting_Server_Did_Not_Host_Is_Not_Recorded_But_Is_Acknowledged()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        (int accountID, _) = await ChatTestData.SeedAccount(host.Services, AccountType.Normal);

        (int serverID, _, TcpClient matchServer) = await SeedConnectedMatchServer(host);

        int otherServerID = ChatTestData.NextSeededServerID();

        int otherServerMatchID = await SeedMatchInformation(host, otherServerID, MatchType.AM_PUBLIC, "caldavar");

        // A Match Of Which NEXUS Has No Record At All Was Not Hosted By The Reporting Server Either
        int unknownMatchID = NextMatchID();

        try
        {
            (int AccountID, int MatchID)? otherServerAcknowledgement = await ReportLeaver(matchServer, accountID, otherServerMatchID);
            (int AccountID, int MatchID)? unknownMatchAcknowledgement = await ReportLeaver(matchServer, accountID, unknownMatchID);

            List<MatchLeave> leaves = await ReadLeaves(host, accountID);
            AccountStatistics statistics = await ReadAccountStatistics(host, accountID, AccountStatisticsType.Public);

            using (Assert.Multiple())
            {
                await Assert.That(otherServerAcknowledgement).IsEqualTo((accountID, otherServerMatchID));
                await Assert.That(unknownMatchAcknowledgement).IsEqualTo((accountID, unknownMatchID));
                await Assert.That(leaves.Count).IsEqualTo(0);
                await Assert.That(statistics.MatchesPlayed).IsEqualTo(0);
                await Assert.That(statistics.MatchesDisconnected).IsEqualTo(0);
            }
        }

        finally
        {
            await RemoveMatchAndMatchServer(host, [otherServerMatchID], serverID, matchServer);
        }
    }

    [Test]
    public async Task A_Report_For_A_Match_Whose_Stored_Statistics_Name_Another_Server_Is_Not_Recorded_But_Is_Acknowledged()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        await using MasterServerHost masterServer = MasterServerHost.Start(host);

        (int accountID, string accountName) = await ChatTestData.SeedAccount(host.Services, AccountType.Normal);

        (int serverID, _, TcpClient matchServer) = await SeedConnectedMatchServer(host);
        (int otherServerID, string otherSession, TcpClient otherMatchServer) = await SeedConnectedMatchServer(host);

        int matchID = await SeedMatchInformation(host, otherServerID, MatchType.AM_PUBLIC, "caldavar");

        try
        {
            HttpResponseMessage submission = await SubmitStatistics(masterServer, otherSession, otherServerID, matchID, "caldavar", accountName, leaver: false);

            // The Stored Statistics Have Replaced The Match Information, So Only They Name The Match Server Which Hosted The Match
            bool matchInformationRemoved = await host.Services.GetRequiredService<IDatabase>().GetMatchInformation(matchID) is null;

            (int AccountID, int MatchID)? acknowledgement = await ReportLeaver(matchServer, accountID, matchID);

            List<MatchLeave> leaves = await ReadLeaves(host, accountID);
            AccountStatistics statistics = await ReadAccountStatistics(host, accountID, AccountStatisticsType.Public);

            using (Assert.Multiple())
            {
                await Assert.That(submission.StatusCode).IsEqualTo(HttpStatusCode.OK);
                await Assert.That(matchInformationRemoved).IsTrue();
                await Assert.That(acknowledgement).IsEqualTo((accountID, matchID));
                await Assert.That(leaves.Count).IsEqualTo(0);
                await Assert.That(statistics.MatchesPlayed).IsEqualTo(1);
                await Assert.That(statistics.MatchesDisconnected).IsEqualTo(0);
            }
        }

        finally
        {
            await RemoveMatchAndMatchServer(host, [matchID], serverID, matchServer);
            await RemoveMatchAndMatchServer(host, [], otherServerID, otherMatchServer);
        }
    }

    [Test]
    public async Task A_Repeat_Sent_After_The_Match_Has_Ended_Is_Acknowledged_And_Its_Leave_Stays_Recorded_Once()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        await using MasterServerHost masterServer = MasterServerHost.Start(host);

        (int accountID, string accountName) = await ChatTestData.SeedAccount(host.Services, AccountType.Normal);

        (int serverID, string session, TcpClient matchServer) = await SeedConnectedMatchServer(host);

        int matchID = await SeedMatchInformation(host, serverID, MatchType.AM_PUBLIC, "caldavar");

        try
        {
            await ReportLeaver(matchServer, accountID, matchID);

            HttpResponseMessage submission = await SubmitStatistics(masterServer, session, serverID, matchID, "caldavar", accountName, leaver: true);

            bool matchInformationRemoved = await host.Services.GetRequiredService<IDatabase>().GetMatchInformation(matchID) is null;

            // The Match Server Sends Every Report Which It Has Not Seen Acknowledged Again Once Its Chat Connection Is Accepted Again, Which May Be After Its Match Has Ended
            (int AccountID, int MatchID)? repeat = await ReportLeaver(matchServer, accountID, matchID);

            List<MatchLeave> leaves = await ReadLeaves(host, accountID);
            AccountStatistics statistics = await ReadAccountStatistics(host, accountID, AccountStatisticsType.Public);

            using (Assert.Multiple())
            {
                await Assert.That(submission.StatusCode).IsEqualTo(HttpStatusCode.OK);
                await Assert.That(matchInformationRemoved).IsTrue();
                await Assert.That(repeat).IsEqualTo((accountID, matchID));
                await Assert.That(leaves.Count).IsEqualTo(1);
                await Assert.That(statistics.MatchesPlayed).IsEqualTo(1);
                await Assert.That(statistics.MatchesDisconnected).IsEqualTo(1);
            }
        }

        finally
        {
            await RemoveMatchAndMatchServer(host, [matchID], serverID, matchServer);
        }
    }

    [Test]
    public async Task Statistics_Arriving_After_A_Report_Count_The_Leave_Once()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        await using MasterServerHost masterServer = MasterServerHost.Start(host);

        (int accountID, string accountName) = await ChatTestData.SeedAccount(host.Services, AccountType.Normal);

        (int serverID, string session, TcpClient matchServer) = await SeedConnectedMatchServer(host);

        int matchID = await SeedMatchInformation(host, serverID, MatchType.AM_PUBLIC, "caldavar");

        try
        {
            (int AccountID, int MatchID)? acknowledgement = await ReportLeaver(matchServer, accountID, matchID);

            HttpResponseMessage submission = await SubmitStatistics(masterServer, session, serverID, matchID, "caldavar", accountName, leaver: true);

            List<MatchLeave> leaves = await ReadLeaves(host, accountID);
            AccountStatistics statistics = await ReadAccountStatistics(host, accountID, AccountStatisticsType.Public);

            // The Statistics Still Count The Match's Result, Which The Report Cannot Know
            using (Assert.Multiple())
            {
                await Assert.That(acknowledgement).IsEqualTo((accountID, matchID));
                await Assert.That(submission.StatusCode).IsEqualTo(HttpStatusCode.OK);
                await Assert.That(leaves.Count).IsEqualTo(1);
                await Assert.That(statistics.MatchesPlayed).IsEqualTo(1);
                await Assert.That(statistics.MatchesDisconnected).IsEqualTo(1);
                await Assert.That(statistics.MatchesLost).IsEqualTo(1);
                await Assert.That(statistics.SkillRating).IsEqualTo(1500.0 + RatingChange);
            }
        }

        finally
        {
            await RemoveMatchAndMatchServer(host, [matchID], serverID, matchServer);
        }
    }

    [Test]
    public async Task Statistics_Arriving_Before_A_Report_Count_The_Leave_Once()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        await using MasterServerHost masterServer = MasterServerHost.Start(host);

        (int accountID, string accountName) = await ChatTestData.SeedAccount(host.Services, AccountType.Normal);

        (int serverID, string session, TcpClient matchServer) = await SeedConnectedMatchServer(host);

        int matchID = await SeedMatchInformation(host, serverID, MatchType.AM_PUBLIC, "caldavar");

        try
        {
            HttpResponseMessage submission = await SubmitStatistics(masterServer, session, serverID, matchID, "caldavar", accountName, leaver: true);

            List<MatchLeave> leavesBeforeReport = await ReadLeaves(host, accountID);

            (int AccountID, int MatchID)? acknowledgement = await ReportLeaver(matchServer, accountID, matchID);

            List<MatchLeave> leaves = await ReadLeaves(host, accountID);
            AccountStatistics statistics = await ReadAccountStatistics(host, accountID, AccountStatisticsType.Public);

            using (Assert.Multiple())
            {
                await Assert.That(submission.StatusCode).IsEqualTo(HttpStatusCode.OK);
                await Assert.That(leavesBeforeReport.Count).IsEqualTo(1);
                await Assert.That(leavesBeforeReport.Single().StatisticsType).IsEqualTo(AccountStatisticsType.Public);
                await Assert.That(acknowledgement).IsEqualTo((accountID, matchID));
                await Assert.That(leaves.Count).IsEqualTo(1);
                await Assert.That(statistics.MatchesPlayed).IsEqualTo(1);
                await Assert.That(statistics.MatchesDisconnected).IsEqualTo(1);
                await Assert.That(statistics.MatchesLost).IsEqualTo(1);
                await Assert.That(statistics.SkillRating).IsEqualTo(1500.0 + RatingChange);
            }
        }

        finally
        {
            await RemoveMatchAndMatchServer(host, [matchID], serverID, matchServer);
        }
    }

    [Test]
    public async Task A_First_Report_After_Statistics_Which_Did_Not_Mark_The_Player_As_A_Leaver_Counts_The_Leave_But_Not_The_Match_Again()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        await using MasterServerHost masterServer = MasterServerHost.Start(host);

        (int accountID, string accountName) = await ChatTestData.SeedAccount(host.Services, AccountType.Normal);

        (int serverID, string session, TcpClient matchServer) = await SeedConnectedMatchServer(host);

        int matchID = await SeedMatchInformation(host, serverID, MatchType.AM_PUBLIC, "caldavar");

        try
        {
            // The Statistics Count The Match, But Store No Leave, Because They Do Not Mark The Player As A Leaver
            HttpResponseMessage submission = await SubmitStatistics(masterServer, session, serverID, matchID, "caldavar", accountName, leaver: false);

            List<MatchLeave> leavesBeforeReport = await ReadLeaves(host, accountID);

            (int AccountID, int MatchID)? acknowledgement = await ReportLeaver(matchServer, accountID, matchID);

            List<MatchLeave> leaves = await ReadLeaves(host, accountID);
            AccountStatistics statistics = await ReadAccountStatistics(host, accountID, AccountStatisticsType.Public);

            using (Assert.Multiple())
            {
                await Assert.That(submission.StatusCode).IsEqualTo(HttpStatusCode.OK);
                await Assert.That(leavesBeforeReport.Count).IsEqualTo(0);
                await Assert.That(acknowledgement).IsEqualTo((accountID, matchID));
                await Assert.That(leaves.Count).IsEqualTo(1);
                await Assert.That(leaves.Single().StatisticsType).IsEqualTo(AccountStatisticsType.Public);
                await Assert.That(statistics.MatchesPlayed).IsEqualTo(1);
                await Assert.That(statistics.MatchesDisconnected).IsEqualTo(1);
                await Assert.That(statistics.MatchesLost).IsEqualTo(1);
            }
        }

        finally
        {
            await RemoveMatchAndMatchServer(host, [matchID], serverID, matchServer);
        }
    }

    [Test]
    public async Task A_Report_Whose_Leave_The_Statistics_Store_While_It_Is_Being_Recorded_Is_Acknowledged_And_Counts_Nothing()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        (int accountID, _) = await ChatTestData.SeedAccount(host.Services, AccountType.Normal);

        (int serverID, _, TcpClient matchServer) = await SeedConnectedMatchServer(host);

        int matchID = await SeedMatchInformation(host, serverID, MatchType.AM_PUBLIC, "caldavar");

        try
        {
            // A Database Context Of Its Own, Because The Host's Database Contexts Retry Failed Commands, Which Rules Out A Transaction Begun Outside Them
            await using MerrickContext databaseContext = new (new DbContextOptionsBuilder<MerrickContext>().UseSqlServer(host.DatabaseConnectionString).Options);

            await using IDbContextTransaction transaction = await databaseContext.Database.BeginTransactionAsync();

            IQueryable<AccountStatistics> publicStatistics = databaseContext.AccountStatistics
                .Where(statistics => statistics.AccountID == accountID && statistics.Type == AccountStatisticsType.Public);

            // A Change To The Player's Statistics Holds Them Until The Transaction Ends, So That The Report Waits After It Has Found No Leave Stored, And Before It Stores Its Own
            await publicStatistics.ExecuteUpdateAsync(setters => setters.SetProperty(statistics => statistics.MatchesConceded, statistics => statistics.MatchesConceded + 1));

            Task<(int AccountID, int MatchID)?> report = ReportLeaver(matchServer, accountID, matchID);

            bool reportWaited = await ChatTestProtocol.WaitUntil(async () => await IsBlockingAnotherSession(databaseContext), FrameTimeout);

            await publicStatistics.ExecuteUpdateAsync(setters => setters.SetProperty(statistics => statistics.MatchesConceded, statistics => statistics.MatchesConceded - 1));

            // The Statistics Of The Match Store The Same Leave In The Meantime
            databaseContext.MatchLeaves.Add(new MatchLeave { AccountID = accountID, MatchID = matchID, StatisticsType = AccountStatisticsType.Public });

            await databaseContext.SaveChangesAsync();

            await transaction.CommitAsync();

            (int AccountID, int MatchID)? acknowledgement = await report;

            List<MatchLeave> leaves = await ReadLeaves(host, accountID);
            AccountStatistics statistics = await ReadAccountStatistics(host, accountID, AccountStatisticsType.Public);

            // The Unique Index Refuses The Report's Leave, So Its Counts Are Undone With It, And The Leave Is Counted Only Where The Statistics Count It
            using (Assert.Multiple())
            {
                await Assert.That(reportWaited).IsTrue();
                await Assert.That(acknowledgement).IsEqualTo((accountID, matchID));
                await Assert.That(leaves.Count).IsEqualTo(1);
                await Assert.That(statistics.MatchesPlayed).IsEqualTo(0);
                await Assert.That(statistics.MatchesDisconnected).IsEqualTo(0);
            }
        }

        finally
        {
            await RemoveMatchAndMatchServer(host, [matchID], serverID, matchServer);
        }
    }

    [Test]
    public async Task Statistics_Whose_Leave_A_Report_Records_While_They_Are_Being_Stored_Are_Accepted_And_Count_The_Leave_Once()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        await using MasterServerHost masterServer = MasterServerHost.Start(host);

        (int accountID, string accountName) = await ChatTestData.SeedAccount(host.Services, AccountType.Normal);

        (int serverID, string session, TcpClient matchServer) = await SeedConnectedMatchServer(host);

        int matchID = await SeedMatchInformation(host, serverID, MatchType.AM_PUBLIC, "caldavar");

        try
        {
            // A Database Context Of Its Own, Because The Host's Database Contexts Retry Failed Commands, Which Rules Out A Transaction Begun Outside Them
            await using MerrickContext databaseContext = new (new DbContextOptionsBuilder<MerrickContext>().UseSqlServer(host.DatabaseConnectionString).Options);

            await using IDbContextTransaction transaction = await databaseContext.Database.BeginTransactionAsync();

            // The Leave Is Recorded As The Match Server's Report Records It, In A Transaction Which Stays Open, So That The Statistics, Which Read Only What Is Committed, Find No Leave, And Their Save Waits Until The Transaction Ends
            ReportedLeaveOutcome outcome = await MatchCompletionRewardsHandler.ApplyReportedLeave(databaseContext, accountID, matchID, AccountStatisticsType.Public);

            await databaseContext.SaveChangesAsync();

            Task<HttpResponseMessage> submission = SubmitStatistics(masterServer, session, serverID, matchID, "caldavar", accountName, leaver: true);

            bool submissionWaited = await ChatTestProtocol.WaitUntil(async () => await IsBlockingAnotherSession(databaseContext), FrameTimeout);

            await transaction.CommitAsync();

            HttpResponseMessage response = await submission;

            List<MatchLeave> leaves = await ReadLeaves(host, accountID);
            List<MatchParticipantStatistics> participantStatistics = await ReadParticipantStatistics(host, accountID);
            AccountStatistics statistics = await ReadAccountStatistics(host, accountID, AccountStatisticsType.Public);

            // The Unique Index Refuses The Leave Of The Statistics, Which Are Then Stored Against The Recorded Leave, Which Has Already Counted The Match And The Leave
            using (Assert.Multiple())
            {
                await Assert.That(outcome).IsEqualTo(ReportedLeaveOutcome.Recorded);
                await Assert.That(submissionWaited).IsTrue();
                await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
                await Assert.That(leaves.Count).IsEqualTo(1);
                await Assert.That(participantStatistics.Count).IsEqualTo(1);
                await Assert.That(participantStatistics.Single().MatchID).IsEqualTo(matchID);
                await Assert.That(statistics.MatchesPlayed).IsEqualTo(1);
                await Assert.That(statistics.MatchesDisconnected).IsEqualTo(1);
                await Assert.That(statistics.MatchesLost).IsEqualTo(1);
                await Assert.That(statistics.SkillRating).IsEqualTo(1500.0 + RatingChange);
            }
        }

        finally
        {
            await RemoveMatchAndMatchServer(host, [matchID], serverID, matchServer);
        }
    }

    [Test]
    public async Task Statistics_Whose_Leaves_Two_Reports_Record_While_They_Are_Being_Stored_Are_Accepted_And_Count_Each_Leave_Once()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        StatisticsSaveInterceptor statisticsSaveInterceptor = new ();

        await using MasterServerHost masterServer = MasterServerHost.Start(host, statisticsSaveInterceptor);

        (int firstAccountID, string firstAccountName) = await ChatTestData.SeedAccount(host.Services, AccountType.Normal);
        (int secondAccountID, string secondAccountName) = await ChatTestData.SeedAccount(host.Services, AccountType.Normal);

        (int serverID, string session, TcpClient matchServer) = await SeedConnectedMatchServer(host);

        int matchID = await SeedMatchInformation(host, serverID, MatchType.AM_PUBLIC, "caldavar");

        try
        {
            (int AccountID, int MatchID)? firstAcknowledgement = null;
            (int AccountID, int MatchID)? secondAcknowledgement = null;

            // Each Report Records Its Leave After The Statistics Have Been Staged Without It, And Before They Are Saved: The First Before The First Save, And The Second Before The Save Of The Statistics Staged Again Against The First
            statisticsSaveInterceptor.BeforeSaves.Enqueue(async () => firstAcknowledgement = await ReportLeaver(matchServer, firstAccountID, matchID));
            statisticsSaveInterceptor.BeforeSaves.Enqueue(async () => secondAcknowledgement = await ReportLeaver(matchServer, secondAccountID, matchID));

            HttpResponseMessage response = await SubmitStatistics(masterServer, session, serverID, matchID, "caldavar", [(firstAccountName, true), (secondAccountName, true)]);

            List<MatchLeave> firstLeaves = await ReadLeaves(host, firstAccountID);
            List<MatchLeave> secondLeaves = await ReadLeaves(host, secondAccountID);
            List<MatchParticipantStatistics> participantStatistics = await ReadParticipantStatisticsOfMatch(host, matchID);
            AccountStatistics firstStatistics = await ReadAccountStatistics(host, firstAccountID, AccountStatisticsType.Public);
            AccountStatistics secondStatistics = await ReadAccountStatistics(host, secondAccountID, AccountStatisticsType.Public);

            // The Unique Index Refuses Each Save Which Repeats A Leave Recorded In The Meantime, And The Statistics Staged Last Count Neither Recorded Leave Again
            using (Assert.Multiple())
            {
                await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
                await Assert.That(firstAcknowledgement).IsEqualTo((firstAccountID, matchID));
                await Assert.That(secondAcknowledgement).IsEqualTo((secondAccountID, matchID));
                await Assert.That(firstLeaves.Count).IsEqualTo(1);
                await Assert.That(secondLeaves.Count).IsEqualTo(1);
                await Assert.That(participantStatistics.Count).IsEqualTo(2);

                foreach (AccountStatistics statistics in new[] { firstStatistics, secondStatistics })
                {
                    await Assert.That(statistics.MatchesPlayed).IsEqualTo(1);
                    await Assert.That(statistics.MatchesDisconnected).IsEqualTo(1);
                    await Assert.That(statistics.MatchesLost).IsEqualTo(1);
                }
            }
        }

        finally
        {
            await RemoveMatchAndMatchServer(host, [matchID], serverID, matchServer);
        }
    }

    [Test]
    public async Task Statistics_Which_Name_The_Same_Account_Twice_Are_Refused_Without_Being_Staged_Again_For_Ever()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        await using MasterServerHost masterServer = MasterServerHost.Start(host);

        (int accountID, string accountName) = await ChatTestData.SeedAccount(host.Services, AccountType.Normal);

        (int serverID, string session, TcpClient matchServer) = await SeedConnectedMatchServer(host);

        int matchID = await SeedMatchInformation(host, serverID, MatchType.AM_PUBLIC, "caldavar");

        try
        {
            // The Save Refuses Its Own Rows, Which No Other Request Has Stored, So Staging The Statistics Again Would Be Refused Again
            HttpResponseMessage response = await SubmitStatistics(masterServer, session, serverID, matchID, "caldavar", [(accountName, true), (accountName, true)]).WaitAsync(SubmissionTimeout);

            List<MatchParticipantStatistics> participantStatistics = await ReadParticipantStatisticsOfMatch(host, matchID);
            AccountStatistics statistics = await ReadAccountStatistics(host, accountID, AccountStatisticsType.Public);

            using (Assert.Multiple())
            {
                await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.InternalServerError);
                await Assert.That(await ReadMatchStatistics(host, matchID)).IsNull();
                await Assert.That(participantStatistics.Count).IsEqualTo(0);
                await Assert.That(statistics.MatchesPlayed).IsEqualTo(0);
            }
        }

        finally
        {
            await RemoveMatchAndMatchServer(host, [matchID], serverID, matchServer);
        }
    }

    [Test]
    public async Task A_Match_Which_Never_Sends_Statistics_Keeps_The_Leave_Counted_Among_The_Matches_Of_Its_Kind_Without_A_Result()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        (int accountID, _) = await ChatTestData.SeedAccount(host.Services, AccountType.Normal);

        (int serverID, _, TcpClient matchServer) = await SeedConnectedMatchServer(host);

        int matchID = await SeedMatchInformation(host, serverID, MatchType.AM_MATCHMAKING_MIDWARS, "midwars");

        try
        {
            (int AccountID, int MatchID)? acknowledgement = await ReportLeaver(matchServer, accountID, matchID);

            AccountStatistics statistics = await ReadAccountStatistics(host, accountID, AccountStatisticsType.MidWars);
            AccountStatistics publicStatistics = await ReadAccountStatistics(host, accountID, AccountStatisticsType.Public);

            using (Assert.Multiple())
            {
                await Assert.That(acknowledgement).IsEqualTo((accountID, matchID));
                await Assert.That((await ReadLeaves(host, accountID)).Single().StatisticsType).IsEqualTo(AccountStatisticsType.MidWars);
                await Assert.That(statistics.MatchesPlayed).IsEqualTo(1);
                await Assert.That(statistics.MatchesDisconnected).IsEqualTo(1);
                await Assert.That(statistics.MatchesWon).IsEqualTo(0);
                await Assert.That(statistics.MatchesLost).IsEqualTo(0);
                await Assert.That(statistics.SkillRating).IsEqualTo(1500.0);
                await Assert.That(publicStatistics.MatchesPlayed).IsEqualTo(0);
                await Assert.That(publicStatistics.MatchesDisconnected).IsEqualTo(0);
            }
        }

        finally
        {
            await RemoveMatchAndMatchServer(host, [matchID], serverID, matchServer);
        }
    }

    [Test]
    public async Task A_Report_Late_In_A_Long_Match_Still_Has_Its_Kind()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        await using MasterServerHost masterServer = MasterServerHost.Start(host);

        (int accountID, _) = await ChatTestData.SeedAccount(host.Services, AccountType.Normal);

        (int serverID, string session, TcpClient matchServer) = await SeedConnectedMatchServer(host);

        int matchID = await StartMatch(masterServer, session, MatchType.AM_MATCHMAKING_MIDWARS, "midwars");

        IDatabase distributedCache = host.Services.GetRequiredService<IDatabase>();

        try
        {
            // The Match Server's Heartbeats During The Match Refresh Its Match Information
            HttpResponseMessage heartbeat = await SendHeartbeat(masterServer, session, "midwars", InMatchConnectionState);

            // A Match Has No Time Limit, So Its Match Information Must Not Expire While It Is In Progress, However Long Ago It Started
            TimeSpan? lifetime = await distributedCache.KeyTimeToLiveAsync(DistributedCacheExtensions.ConstructMatchInformationKey(matchID));

            (int AccountID, int MatchID)? acknowledgement = await ReportLeaver(matchServer, accountID, matchID);

            List<MatchLeave> leaves = await ReadLeaves(host, accountID);

            using (Assert.Multiple())
            {
                await Assert.That(heartbeat.StatusCode).IsEqualTo(HttpStatusCode.OK);
                await Assert.That(lifetime).IsNull();
                await Assert.That(acknowledgement).IsEqualTo((accountID, matchID));
                await Assert.That(leaves.Count).IsEqualTo(1);
                await Assert.That(leaves.Single().StatisticsType).IsEqualTo(AccountStatisticsType.MidWars);
            }
        }

        finally
        {
            await RemoveMatchAndMatchServer(host, [matchID], serverID, matchServer);
        }
    }

    [Test]
    public async Task A_Report_Sent_Again_After_A_Match_Without_Statistics_Has_Ended_Still_Has_Its_Kind()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        await using MasterServerHost masterServer = MasterServerHost.Start(host);

        (int accountID, _) = await ChatTestData.SeedAccount(host.Services, AccountType.Normal);

        (int serverID, string session, TcpClient matchServer) = await SeedConnectedMatchServer(host);

        int matchID = await StartMatch(masterServer, session, MatchType.AM_MATCHMAKING_MIDWARS, "midwars");

        try
        {
            // The Match Ends Without Statistics, And The Match Server, Which Has No World Loaded Any Longer, Sends Its Heartbeats With No Map
            HttpResponseMessage heartbeat = await SendHeartbeat(masterServer, session, string.Empty, IdleConnectionState);

            // The Match Server Sends Every Report Which It Has Not Seen Acknowledged Again Once Its Chat Connection Is Accepted Again, Which May Be After Its Match Has Ended
            (int AccountID, int MatchID)? acknowledgement = await ReportLeaver(matchServer, accountID, matchID);

            List<MatchLeave> leaves = await ReadLeaves(host, accountID);

            using (Assert.Multiple())
            {
                await Assert.That(heartbeat.StatusCode).IsEqualTo(HttpStatusCode.OK);
                await Assert.That(acknowledgement).IsEqualTo((accountID, matchID));
                await Assert.That(leaves.Count).IsEqualTo(1);
                await Assert.That(leaves.Single().StatisticsType).IsEqualTo(AccountStatisticsType.MidWars);
            }
        }

        finally
        {
            await RemoveMatchAndMatchServer(host, [matchID], serverID, matchServer);
        }
    }

    [Test]
    public async Task The_Match_Information_Of_A_Match_Server_Expires_Only_Once_Its_Next_Match_Starts()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        await using MasterServerHost masterServer = MasterServerHost.Start(host);

        (int serverID, string session, TcpClient matchServer) = await SeedConnectedMatchServer(host);

        IDatabase distributedCache = host.Services.GetRequiredService<IDatabase>();

        int firstMatchID = await StartMatch(masterServer, session, MatchType.AM_PUBLIC, "caldavar");

        try
        {
            TimeSpan? firstLifetimeDuringItsMatch = await distributedCache.KeyTimeToLiveAsync(DistributedCacheExtensions.ConstructMatchInformationKey(firstMatchID));

            // A Match Which Never Sends Statistics Keeps Its Match Information Until The Match Server Starts Its Next Match, After Which It Is Still Kept For A While, For A Report Sent Again After A Reconnection
            int secondMatchID = await StartMatch(masterServer, session, MatchType.AM_PUBLIC, "caldavar");

            try
            {
                TimeSpan? firstLifetime = await distributedCache.KeyTimeToLiveAsync(DistributedCacheExtensions.ConstructMatchInformationKey(firstMatchID));
                TimeSpan? secondLifetime = await distributedCache.KeyTimeToLiveAsync(DistributedCacheExtensions.ConstructMatchInformationKey(secondMatchID));

                // A Heartbeat Refreshes The Match Information Of The Match Server's Latest Match Only, And Never Extends The Life Of An Earlier One
                await SendHeartbeat(masterServer, session, "caldavar", InMatchConnectionState);

                TimeSpan? firstLifetimeAfterHeartbeat = await distributedCache.KeyTimeToLiveAsync(DistributedCacheExtensions.ConstructMatchInformationKey(firstMatchID));

                using (Assert.Multiple())
                {
                    await Assert.That(firstLifetimeDuringItsMatch).IsNull();
                    await Assert.That(firstLifetime > TimeSpan.Zero).IsTrue();
                    await Assert.That(secondLifetime).IsNull();
                    await Assert.That(firstLifetimeAfterHeartbeat > TimeSpan.Zero && firstLifetimeAfterHeartbeat <= firstLifetime).IsTrue();
                }
            }

            finally
            {
                await distributedCache.RemoveMatchInformation(secondMatchID);
            }
        }

        finally
        {
            await RemoveMatchAndMatchServer(host, [firstMatchID], serverID, matchServer);
        }
    }

    [Test]
    public async Task A_Closed_Chat_Connection_Starts_The_Expiry_Of_The_Match_Information_Of_Its_Match_Server()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        await using MasterServerHost masterServer = MasterServerHost.Start(host);

        (int serverID, string session, TcpClient matchServer) = await SeedConnectedMatchServer(host);

        IDatabase distributedCache = host.Services.GetRequiredService<IDatabase>();

        int firstMatchID = await StartMatch(masterServer, session, MatchType.AM_PUBLIC, "caldavar");
        int secondMatchID = await StartMatch(masterServer, session, MatchType.AM_PUBLIC, "caldavar");

        try
        {
            TimeSpan? firstLifetimeBeforeTheClose = await distributedCache.KeyTimeToLiveAsync(DistributedCacheExtensions.ConstructMatchInformationKey(firstMatchID));

            // A Match Server Which Closes Its Chat Connection And Never Comes Back Sends Neither Statistics Nor Another Match, So Its Match Information Must Not Be Kept For Ever
            matchServer.Dispose();

            bool secondExpires = await ChatTestProtocol.WaitUntil(async () => await distributedCache.KeyTimeToLiveAsync(DistributedCacheExtensions.ConstructMatchInformationKey(secondMatchID)) is not null, FrameTimeout);

            TimeSpan? firstLifetime = await distributedCache.KeyTimeToLiveAsync(DistributedCacheExtensions.ConstructMatchInformationKey(firstMatchID));
            TimeSpan? secondLifetime = await distributedCache.KeyTimeToLiveAsync(DistributedCacheExtensions.ConstructMatchInformationKey(secondMatchID));

            using (Assert.Multiple())
            {
                await Assert.That(secondExpires).IsTrue();
                await Assert.That(secondLifetime > TimeSpan.Zero && secondLifetime <= TimeSpan.FromHours(1)).IsTrue();
                await Assert.That(firstLifetime > TimeSpan.Zero && firstLifetime <= firstLifetimeBeforeTheClose).IsTrue();
            }
        }

        finally
        {
            await RemoveMatchAndMatchServer(host, [firstMatchID, secondMatchID], serverID, matchServer);
        }
    }

    [Test]
    public async Task A_Reconnection_Of_A_Match_Server_Takes_The_Expiry_Off_The_Match_Information_Of_Its_Newest_Match_Only()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        await using MasterServerHost masterServer = MasterServerHost.Start(host);

        (int serverID, string session, TcpClient matchServer) = await SeedConnectedMatchServer(host);

        IDatabase distributedCache = host.Services.GetRequiredService<IDatabase>();

        int firstMatchID = await StartMatch(masterServer, session, MatchType.AM_PUBLIC, "caldavar");
        int secondMatchID = await StartMatch(masterServer, session, MatchType.AM_PUBLIC, "caldavar");

        TcpClient? reconnectedMatchServer = null;

        try
        {
            matchServer.Dispose();

            bool secondExpires = await ChatTestProtocol.WaitUntil(async () => await distributedCache.KeyTimeToLiveAsync(DistributedCacheExtensions.ConstructMatchInformationKey(secondMatchID)) is not null, FrameTimeout);

            // The Newest Match Is The Only One Which Can Still Be In Progress, So Its Match Information Must Not Expire Once The Match Server Is Back, While The Earlier Match Has Ended
            reconnectedMatchServer = await host.ConnectAndAuthenticateMatchServerAsync(serverID, session);

            TimeSpan? firstLifetime = await distributedCache.KeyTimeToLiveAsync(DistributedCacheExtensions.ConstructMatchInformationKey(firstMatchID));
            TimeSpan? secondLifetime = await distributedCache.KeyTimeToLiveAsync(DistributedCacheExtensions.ConstructMatchInformationKey(secondMatchID));

            using (Assert.Multiple())
            {
                await Assert.That(secondExpires).IsTrue();
                await Assert.That(secondLifetime).IsNull();
                await Assert.That(firstLifetime > TimeSpan.Zero).IsTrue();
            }
        }

        finally
        {
            reconnectedMatchServer?.Dispose();

            await RemoveMatchAndMatchServer(host, [firstMatchID, secondMatchID], serverID, matchServer);
        }
    }

    [Test]
    public async Task A_Reconnection_Which_Supersedes_A_Live_Session_Leaves_The_Running_Match_Without_An_Expiry()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        await using MasterServerHost masterServer = MasterServerHost.Start(host);

        (int serverID, string session, TcpClient matchServer) = await SeedConnectedMatchServer(host);

        IDatabase distributedCache = host.Services.GetRequiredService<IDatabase>();

        int matchID = await StartMatch(masterServer, session, MatchType.AM_PUBLIC, "caldavar");

        TcpClient? reconnectedMatchServer = null;

        try
        {
            // After A Half-Open Drop, The New Connection Is Accepted While The Old Session Still Holds The Pool Entry, And The Close Of The Superseded Session Must Start No Expiry
            reconnectedMatchServer = await host.ConnectAndAuthenticateMatchServerAsync(serverID, session);

            bool supersededConnectionClosed = await ChatTestProtocol.WaitForClose(matchServer.GetStream(), FrameTimeout);

            // An Expiry Which The Superseded Close Started Would Appear Within Moments Of The Close
            bool expires = await ChatTestProtocol.WaitUntil(async () => await distributedCache.KeyTimeToLiveAsync(DistributedCacheExtensions.ConstructMatchInformationKey(matchID)) is not null, TimeSpan.FromSeconds(2));

            using (Assert.Multiple())
            {
                await Assert.That(supersededConnectionClosed).IsTrue();
                await Assert.That(expires).IsFalse();
            }
        }

        finally
        {
            reconnectedMatchServer?.Dispose();

            await RemoveMatchAndMatchServer(host, [matchID], serverID, matchServer);
        }
    }

    [Test]
    public async Task A_Match_Which_Runs_On_After_Its_Match_Server_Reconnects_Keeps_Its_Match_Information_And_Its_Kind()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        await using MasterServerHost masterServer = MasterServerHost.Start(host);

        (int accountID, _) = await ChatTestData.SeedAccount(host.Services, AccountType.Normal);

        (int serverID, string session, TcpClient matchServer) = await SeedConnectedMatchServer(host);

        IDatabase distributedCache = host.Services.GetRequiredService<IDatabase>();

        int matchID = await StartMatch(masterServer, session, MatchType.AM_MATCHMAKING_MIDWARS, "midwars");

        TcpClient? reconnectedMatchServer = null;

        try
        {
            // The Chat Connection Drops And Comes Back While The Match Goes On
            matchServer.Dispose();

            bool expires = await ChatTestProtocol.WaitUntil(async () => await distributedCache.KeyTimeToLiveAsync(DistributedCacheExtensions.ConstructMatchInformationKey(matchID)) is not null, FrameTimeout);

            reconnectedMatchServer = await host.ConnectAndAuthenticateMatchServerAsync(serverID, session);

            HttpResponseMessage heartbeat = await SendHeartbeat(masterServer, session, "midwars", InMatchConnectionState);

            TimeSpan? lifetime = await distributedCache.KeyTimeToLiveAsync(DistributedCacheExtensions.ConstructMatchInformationKey(matchID));

            (int AccountID, int MatchID)? acknowledgement = await ReportLeaver(reconnectedMatchServer, accountID, matchID);

            List<MatchLeave> leaves = await ReadLeaves(host, accountID);

            using (Assert.Multiple())
            {
                await Assert.That(expires).IsTrue();
                await Assert.That(heartbeat.StatusCode).IsEqualTo(HttpStatusCode.OK);
                await Assert.That(lifetime).IsNull();
                await Assert.That(acknowledgement).IsEqualTo((accountID, matchID));
                await Assert.That(leaves.Count).IsEqualTo(1);
                await Assert.That(leaves.Single().StatisticsType).IsEqualTo(AccountStatisticsType.MidWars);
            }
        }

        finally
        {
            reconnectedMatchServer?.Dispose();

            await RemoveMatchAndMatchServer(host, [matchID], serverID, matchServer);
        }
    }

    [Test]
    public async Task A_Match_Server_Which_Sends_Its_Disconnect_Before_It_Reconnects_Keeps_Its_Session_For_Its_Heartbeats_Leaver_Reports_And_Statistics()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        await using MasterServerHost masterServer = MasterServerHost.Start(host);

        (int accountID, string accountName) = await ChatTestData.SeedAccount(host.Services, AccountType.Normal);

        (int serverID, string session, TcpClient matchServer) = await SeedConnectedMatchServer(host);

        int matchID = await StartMatch(masterServer, session, MatchType.AM_PUBLIC, "caldavar");

        TcpClient? reconnectedMatchServer = null;

        try
        {
            // The Match Server Sends Its Disconnect Before Every Reconnection, As After Its Chat Connection Times Out During A Long Frame, And Not Only When It Shuts Down
            await ChatTestProtocol.WriteFrame(matchServer.GetStream(), ChatTestProtocol.BuildServerDisconnect());

            bool disconnected = await ChatTestProtocol.WaitForClose(matchServer.GetStream(), FrameTimeout);

            reconnectedMatchServer = await host.ConnectMatchServerAsync();

            NetworkStream reconnectedStream = reconnectedMatchServer.GetStream();

            await ChatTestProtocol.WriteFrame(reconnectedStream, ChatTestProtocol.BuildServerHandshake(serverID, session));

            ushort reply;

            using (CancellationTokenSource timeout = new (FrameTimeout))
                reply = await ChatTestProtocol.ReadCommand(reconnectedStream, timeout.Token);

            HttpResponseMessage heartbeat = await SendHeartbeat(masterServer, session, "caldavar", InMatchConnectionState);

            string heartbeatReply = await heartbeat.Content.ReadAsStringAsync();

            (int AccountID, int MatchID)? acknowledgement = await ReportLeaver(reconnectedMatchServer, accountID, matchID);

            List<MatchLeave> leaves = await ReadLeaves(host, accountID);

            HttpResponseMessage submission = await SubmitStatistics(masterServer, session, serverID, matchID, "caldavar", accountName, leaver: true);

            using (Assert.Multiple())
            {
                await Assert.That(disconnected).IsTrue();
                await Assert.That(reply).IsEqualTo((ushort) ChatProtocol.ChatServerToGameServer.NET_CHAT_GS_ACCEPT);
                await Assert.That(heartbeat.StatusCode).IsEqualTo(HttpStatusCode.OK);
                await Assert.That(heartbeatReply).DoesNotContain("auth_failure");
                await Assert.That(acknowledgement).IsEqualTo((accountID, matchID));
                await Assert.That(leaves.Count).IsEqualTo(1);
                await Assert.That(submission.StatusCode).IsEqualTo(HttpStatusCode.OK);
            }
        }

        finally
        {
            reconnectedMatchServer?.Dispose();

            await RemoveMatchAndMatchServer(host, [matchID], serverID, matchServer);
        }
    }

    [Test]
    public async Task Matches_Started_In_The_Same_Second_On_Two_Match_Servers_Keep_Their_Own_Information_Statistics_And_Leaves()
    {
        await using ChatServerHost host = await ChatServerHost.StartAsync(containerContext);

        await using MasterServerHost masterServer = MasterServerHost.Start(host);

        (int firstAccountID, string firstAccountName) = await ChatTestData.SeedAccount(host.Services, AccountType.Normal);
        (int secondAccountID, string secondAccountName) = await ChatTestData.SeedAccount(host.Services, AccountType.Normal);

        (int firstServerID, string firstSession, TcpClient firstMatchServer) = await SeedConnectedMatchServer(host);
        (int secondServerID, string secondSession, TcpClient secondMatchServer) = await SeedConnectedMatchServer(host);

        IDatabase distributedCache = host.Services.GetRequiredService<IDatabase>();

        // Both Matches Start Early In The Next Second, So That They Start In The Same Second
        await Task.Delay(TimeSpan.FromMilliseconds(1000 - DateTimeOffset.UtcNow.Millisecond));

        int firstMatchID = await StartMatch(masterServer, firstSession, MatchType.AM_PUBLIC, "caldavar");
        int secondMatchID = await StartMatch(masterServer, secondSession, MatchType.AM_PUBLIC, "caldavar");

        try
        {
            MatchInformation? firstMatchInformation = await distributedCache.GetMatchInformation(firstMatchID);
            MatchInformation? secondMatchInformation = await distributedCache.GetMatchInformation(secondMatchID);

            (int AccountID, int MatchID)? firstAcknowledgement = await ReportLeaver(firstMatchServer, firstAccountID, firstMatchID);
            (int AccountID, int MatchID)? secondAcknowledgement = await ReportLeaver(secondMatchServer, secondAccountID, secondMatchID);

            HttpResponseMessage firstSubmission = await SubmitStatistics(masterServer, firstSession, firstServerID, firstMatchID, "caldavar", firstAccountName, leaver: true);
            HttpResponseMessage secondSubmission = await SubmitStatistics(masterServer, secondSession, secondServerID, secondMatchID, "caldavar", secondAccountName, leaver: true);

            List<MatchLeave> firstLeaves = await ReadLeaves(host, firstAccountID);
            List<MatchLeave> secondLeaves = await ReadLeaves(host, secondAccountID);
            MatchStatistics? firstMatchStatistics = await ReadMatchStatistics(host, firstMatchID);
            MatchStatistics? secondMatchStatistics = await ReadMatchStatistics(host, secondMatchID);
            List<MatchParticipantStatistics> firstMatchParticipantStatistics = await ReadParticipantStatisticsOfMatch(host, firstMatchID);
            List<MatchParticipantStatistics> secondMatchParticipantStatistics = await ReadParticipantStatisticsOfMatch(host, secondMatchID);

            using (Assert.Multiple())
            {
                await Assert.That(firstMatchID).IsNotEqualTo(secondMatchID);
                await Assert.That(firstMatchID > 0 && secondMatchID > 0).IsTrue();
                await Assert.That(firstMatchInformation?.ServerID).IsEqualTo(firstServerID);
                await Assert.That(secondMatchInformation?.ServerID).IsEqualTo(secondServerID);
                await Assert.That(firstAcknowledgement).IsEqualTo((firstAccountID, firstMatchID));
                await Assert.That(secondAcknowledgement).IsEqualTo((secondAccountID, secondMatchID));
                await Assert.That(firstLeaves.Select(leave => leave.MatchID)).IsEquivalentTo([firstMatchID]);
                await Assert.That(secondLeaves.Select(leave => leave.MatchID)).IsEquivalentTo([secondMatchID]);
                await Assert.That(firstSubmission.StatusCode).IsEqualTo(HttpStatusCode.OK);
                await Assert.That(secondSubmission.StatusCode).IsEqualTo(HttpStatusCode.OK);
                await Assert.That(firstMatchStatistics?.ServerID).IsEqualTo(firstServerID);
                await Assert.That(secondMatchStatistics?.ServerID).IsEqualTo(secondServerID);
                await Assert.That(firstMatchParticipantStatistics.Select(participant => participant.AccountID)).IsEquivalentTo([firstAccountID]);
                await Assert.That(secondMatchParticipantStatistics.Select(participant => participant.AccountID)).IsEquivalentTo([secondAccountID]);
            }
        }

        finally
        {
            await RemoveMatchAndMatchServer(host, [firstMatchID, secondMatchID], firstServerID, firstMatchServer);
            await RemoveMatchAndMatchServer(host, [], secondServerID, secondMatchServer);
        }
    }

    /// <summary>
    ///     Seeds a match server and connects it to the chat server, returning its identifier, its session cookie, and its connection.
    /// </summary>
    private static async Task<(int ServerID, string Session, TcpClient MatchServer)> SeedConnectedMatchServer(ChatServerHost host)
    {
        (int hostAccountID, string hostAccountName) = await ChatTestData.SeedAccount(host.Services, AccountType.ServerHost);

        int serverID = ChatTestData.NextSeededServerID();
        string session = Guid.CreateVersion7().ToString();

        await ChatTestData.SeedMatchServer(host.Services, serverID, hostAccountID, hostAccountName, session);

        return (serverID, session, await host.ConnectAndAuthenticateMatchServerAsync(serverID, session));
    }

    /// <summary>
    ///     Issues a match ID which, being random and large, no other test's match shares in the shared distributed cache.
    /// </summary>
    private static int NextMatchID() => Random.Shared.Next(1_000_000_000, int.MaxValue);

    /// <summary>
    ///     Stores the match information of a new match of the given kind on the given match server, as the master server does when the match starts, and returns the match's ID.
    /// </summary>
    private static async Task<int> SeedMatchInformation(ChatServerHost host, int serverID, MatchType matchType, string map)
    {
        int matchID = NextMatchID();

        MatchInformation matchInformation = new ()
        {
            MatchID = matchID,
            MatchName = "TEST-MATCH",
            ServerID = serverID,
            ServerName = $"server-{serverID}",
            HostAccountName = "TEST-HOST",
            Map = map,
            Version = Distributions.Version,
            IsCasual = false,
            MatchType = matchType,
            MatchMode = PublicMatchMode.GAME_MODE_NORMAL
        };

        await host.Services.GetRequiredService<IDatabase>().SetMatchInformation(matchInformation);

        return matchID;
    }

    /// <summary>
    ///     Reports the player as a leaver of the match, as the match server does when it removes the player with a leave, and returns the account ID and the match ID which the acknowledgement carries, or <see langword="null"/> when none arrived in time.
    /// </summary>
    private static async Task<(int AccountID, int MatchID)?> ReportLeaver(TcpClient matchServer, int accountID, int matchID)
    {
        NetworkStream stream = matchServer.GetStream();

        await ChatTestProtocol.WriteFrame(stream, ChatTestProtocol.BuildReportLeaver(accountID, matchID));

        ChatBuffer? acknowledgement = await ChatTestProtocol.ReadUntilCommand(stream, ChatProtocol.ChatServerToGameServer.NET_CHAT_GS_LEAVER_RECORDED, FrameTimeout);

        if (acknowledgement is null)
            return null;

        int acknowledgedAccountID = acknowledgement.ReadInt32();
        int acknowledgedMatchID = acknowledgement.ReadInt32();

        return (acknowledgedAccountID, acknowledgedMatchID);
    }

    /// <summary>
    ///     Starts a match of the given kind on the match server with the given session, as the match server does through the master server, and returns the match's ID.
    /// </summary>
    private static async Task<int> StartMatch(MasterServerHost masterServer, string session, MatchType matchType, string map)
    {
        Dictionary<string, string> formData = new ()
        {
            { "session", session },
            { "map", map },
            { "version", Distributions.Version },
            { "mname", "TEST-MATCH" },
            { "mstr", "TEST-HOST:" },
            { "casual", "0" },
            { "arrangedmatchtype", ((int) matchType).ToString() },
            { "match_mode", "1" }
        };

        HttpResponseMessage response = await SendMasterServerRequest(masterServer, "server_requester.php?f=start_game", formData);

        IDictionary<object, object> fields = PhpSerialization.Deserialize(await response.Content.ReadAsStringAsync()) as IDictionary<object, object>
            ?? throw new InvalidOperationException("The Match Start Reply Was Not A PHP Array");

        return Convert.ToInt32(fields["match_id"]);
    }

    /// <summary>
    ///     Sends the periodic heartbeat which a match server sends, naming the map of the world which it has loaded, which is empty when it has none, and its connection state.
    /// </summary>
    private static async Task<HttpResponseMessage> SendHeartbeat(MasterServerHost masterServer, string session, string map, string connectionState)
    {
        Dictionary<string, string> formData = new ()
        {
            { "session", session },
            { "num_conn", "1" },
            { "cgt", "01:00:00" },
            { "map", map },
            { "private", "0" },
            { "vip", "0" },
            { "c_state", connectionState },
            { "prev_c_state", InMatchConnectionState }
        };

        return await SendMasterServerRequest(masterServer, "server_requester.php?f=set_online", formData);
    }

    /// <summary>
    ///     Submits the statistics of a match with a single player, who lost the match with the given rating change, and who is marked as a leaver when they were charged with a leave, as the match server submits them at the match's end.
    /// </summary>
    private static async Task<HttpResponseMessage> SubmitStatistics(MasterServerHost masterServer, string session, int serverID, int matchID, string map, string accountName, bool leaver)
        => await SubmitStatistics(masterServer, session, serverID, matchID, map, [(accountName, leaver)]);

    /// <summary>
    ///     Submits the statistics of a match whose players all lost the match with the given rating change, each marked as a leaver when they were charged with a leave, as the match server submits them at the match's end.
    /// </summary>
    private static async Task<HttpResponseMessage> SubmitStatistics(MasterServerHost masterServer, string session, int serverID, int matchID, string map, IReadOnlyList<(string AccountName, bool Leaver)> players)
    {
        Dictionary<string, string> formData = new ()
        {
            ["f"]                               = "submit_stats",
            ["session"]                         = session,
            ["match_stats[server_id]"]          = $"{serverID}",
            ["match_stats[match_id]"]           = $"{matchID}",
            ["match_stats[map]"]                = map,
            ["match_stats[map_version]"]        = "0.0.0",
            ["match_stats[time_played]"]        = "600",
            ["match_stats[file_size]"]          = "0",
            ["match_stats[file_name]"]          = $"M{matchID}.honreplay",
            ["match_stats[c_state]"]            = "0",
            ["match_stats[version]"]            = Distributions.Version,
            ["match_stats[avgpsr]"]             = "0",
            ["match_stats[avgpsr_team1]"]       = "0",
            ["match_stats[avgpsr_team2]"]       = "0",
            ["match_stats[gamemode]"]           = "normal",
            ["match_stats[teamscoregoal]"]      = "0",
            ["match_stats[playerscoregoal]"]    = "0",
            ["match_stats[numrounds]"]          = "0",
            ["match_stats[release_stage]"]      = "stable",
            ["match_stats[awd_mann]"]           = "0",
            ["match_stats[awd_mqk]"]            = "0",
            ["match_stats[awd_lgks]"]           = "0",
            ["match_stats[awd_msd]"]            = "0",
            ["match_stats[awd_mkill]"]          = "0",
            ["match_stats[awd_masst]"]          = "0",
            ["match_stats[awd_ledth]"]          = "0",
            ["match_stats[awd_mbdmg]"]          = "0",
            ["match_stats[awd_mwk]"]            = "0",
            ["match_stats[awd_mhdd]"]           = "0",
            ["match_stats[awd_hcs]"]            = "0",
            ["match_stats[submission_debug]"]   = "test",
            ["team_stats[1][score]"]            = "0",
            ["team_stats[2][score]"]            = "1"
        };

        for (int position = 0; position < players.Count; position++)
        {
            string player = $"player_stats[{position}][{HeroIdentifier}]";

            formData[$"{player}[nickname]"]     = players[position].AccountName;
            formData[$"{player}[clan_id]"]      = "0";
            formData[$"{player}[team]"]         = "1";
            formData[$"{player}[position]"]     = $"{position}";
            formData[$"{player}[group_num]"]    = "-1";
            formData[$"{player}[benefit]"]      = "0";
            formData[$"{player}[hero_id]"]      = "0";
            formData[$"{player}[wins]"]         = "0";
            formData[$"{player}[losses]"]       = "1";
            formData[$"{player}[discos]"]       = players[position].Leaver ? "1" : "0";
            formData[$"{player}[concedes]"]     = "0";
            formData[$"{player}[kicked]"]       = "0";
            formData[$"{player}[level]"]        = "1";
            formData[$"{player}[secs]"]         = "600";
            formData[$"{player}[pub_count]"]    = "1";
            formData[$"{player}[pub_skill]"]    = FormattableString.Invariant($"{RatingChange}");
        }

        return await SendMasterServerRequest(masterServer, "stats_requester.php", formData);
    }

    private static async Task<HttpResponseMessage> SendMasterServerRequest(MasterServerHost masterServer, string endpoint, Dictionary<string, string> formData)
    {
        HttpClient httpClient = masterServer.CreateClient();

        httpClient.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", $"S2 Games | Heroes Of Newerth | {Distributions.Version} | WAC");

        return await httpClient.PostAsync(endpoint, new FormUrlEncodedContent(formData));
    }

    private static async Task<List<MatchLeave>> ReadLeaves(ChatServerHost host, int accountID)
    {
        await using AsyncServiceScope scope = host.Services.CreateAsyncScope();

        MerrickContext databaseContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

        return await databaseContext.MatchLeaves.AsNoTracking().Where(leave => leave.AccountID == accountID).ToListAsync();
    }

    private static async Task<List<MatchParticipantStatistics>> ReadParticipantStatistics(ChatServerHost host, int accountID)
    {
        await using AsyncServiceScope scope = host.Services.CreateAsyncScope();

        MerrickContext databaseContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

        return await databaseContext.MatchParticipantStatistics.AsNoTracking().Where(participant => participant.AccountID == accountID).ToListAsync();
    }

    private static async Task<List<MatchParticipantStatistics>> ReadParticipantStatisticsOfMatch(ChatServerHost host, int matchID)
    {
        await using AsyncServiceScope scope = host.Services.CreateAsyncScope();

        MerrickContext databaseContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

        return await databaseContext.MatchParticipantStatistics.AsNoTracking().Where(participant => participant.MatchID == matchID).ToListAsync();
    }

    private static async Task<MatchStatistics?> ReadMatchStatistics(ChatServerHost host, int matchID)
    {
        await using AsyncServiceScope scope = host.Services.CreateAsyncScope();

        MerrickContext databaseContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

        return await databaseContext.MatchStatistics.AsNoTracking().SingleOrDefaultAsync(statistics => statistics.MatchID == matchID);
    }

    private static async Task<AccountStatistics> ReadAccountStatistics(ChatServerHost host, int accountID, AccountStatisticsType statisticsType)
    {
        await using AsyncServiceScope scope = host.Services.CreateAsyncScope();

        MerrickContext databaseContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

        return await databaseContext.AccountStatistics.AsNoTracking().SingleAsync(statistics => statistics.AccountID == accountID && statistics.Type == statisticsType);
    }

    /// <summary>
    ///     Whether a request of another database session waits for a lock which the database session of the database context holds.
    /// </summary>
    private static async Task<bool> IsBlockingAnotherSession(MerrickContext databaseContext)
        => await databaseContext.Database.SqlQuery<int>($"SELECT COUNT(*) AS [Value] FROM sys.dm_exec_requests WHERE blocking_session_id = @@SPID").SingleAsync() > 0;

    private static async Task RemoveMatchAndMatchServer(ChatServerHost host, IEnumerable<int> matchIDs, int serverID, TcpClient matchServer)
    {
        IDatabase distributedCache = host.Services.GetRequiredService<IDatabase>();

        foreach (int matchID in matchIDs)
            await distributedCache.RemoveMatchInformation(matchID);

        await distributedCache.RemoveMatchServerByID(serverID);

        matchServer.Dispose();
    }
}
