namespace KONGOR.MasterServer.Controllers.ClientRequester;

[ApiController]
[Route("client_requester.php")]
[Consumes("application/x-www-form-urlencoded")]
public partial class ClientRequesterController(MerrickContext databaseContext, IDatabase distributedCache, HeroUsageStatisticsService heroUsageStatisticsService, ILogger<ClientRequesterController> logger) : ControllerBase
{
    # region Client Requester Controller Description
    /*
        Requests hitting the Client Requester endpoint are uniquely identified by one of two ways to specify the PHP function that they are trying to invoke.
        The PHP function identifier is specified as either 1) the query string parameter "f", in the format "client_requester.php?f={function}", or 2) the form parameter "f", in the format "f={function}".

        Additionally, the Client Requester controller is massive due to the Master Server API not being RESTful.
        This creates an integration complication, due to the fact that MVC action methods cannot be overloaded to the degree that the Master Server API requires it.
        The problem is that MVC action methods are uniquely identified by the combination of route and request method.
        And while the query string and/or the form data of requests hitting this endpoint can be different, the route is always "client_requester.php" and the method is always POST.
        This means that it is not possible to write individual action methods that uniquely identify the request by query string parameter or form data parameter.
        And instead the Client Requester controller needs to be handled using switch pattern matching, or equivalent, on these request data.
    */
    # endregion

    private MerrickContext MerrickContext { get; } = databaseContext;
    private IDatabase DistributedCache { get; } = distributedCache;
    private HeroUsageStatisticsService HeroUsageStatistics { get; } = heroUsageStatisticsService;
    private ILogger Logger { get; } = logger;

    [HttpPost(Name = "Client Requester All-In-One")]
    public async Task<IActionResult> ClientRequester()
    {
        string? function = Request.Query["f"].SingleOrDefault() ?? Request.Form["f"].SingleOrDefault();

        // Authentication Establishes The Session, And The Client Sends The Recent Matches Lookup And The Request For A Clan's Members Without A Session Cookie Because The Original API Did Not Authenticate Them
        bool endpointRequiresCookieValidation = function is not "auth" and not "pre_auth" and not "srpAuth" and not "grab_last_matches_from_nick" and not "clan_list";
        bool accountSessionCookieIsValid = (await DistributedCache.ValidateAccountSessionCookie(Request.Form["cookie"].ToString() ?? "NULL")).IsValid;

        if (endpointRequiresCookieValidation.Equals(true) && accountSessionCookieIsValid.Equals(false))
        {
            string remoteIPAddress = Request.HttpContext.Connection.RemoteIpAddress?.MapToIPv4().ToString() ?? "UNKNOWN";
            string cookie = string.IsNullOrEmpty(Request.Form["cookie"].ToString()) ? "EMPTY" : Request.Form["cookie"].ToString();

            // A Logout Of A Session Which Ended Already, Such As By A Newer Login Of The Account On Another Machine, Is Expected And Is Not Evidence Of Abuse
            if (function is "logout")
            {
                Logger.LogInformation(@"IP Address ""{IPAddress}"" Has Logged Out Of A Session Which Has Already Ended", remoteIPAddress);

                return Unauthorized("Unrecognised Cookie");
            }

            // The Forged Cookie Is Logged In Full On Purpose, Because An Invalid Cookie Is Not A Secret And Is Evidence Of Abuse
            Logger.LogWarning(@"IP Address ""{IPAddress}"" Has Made A Client Request With Forged Cookie ""{Cookie}""" + Environment.NewLine + @"Request Context: {RequestContext}",
                remoteIPAddress, cookie, SerialiseRequestContext());

            return Unauthorized("Unrecognised Cookie");
        }

        if (endpointRequiresCookieValidation.Equals(false) && accountSessionCookieIsValid.Equals(true))
            Logger.LogError("[BUG] Endpoint Does Not Require Cookie Validation But A Valid Cookie Was Found");

        IActionResult result = await HandleClientRequest();

        // Failed Requests Are Otherwise Only Visible In The Logs As Anonymous Non-Success Status Codes, So The Requested Function, The Response Body, And The Request Context Are Logged Here To Make Failures Attributable And Diagnosable
        if (result is IStatusCodeActionResult { StatusCode: >= StatusCodes.Status400BadRequest } failedResult)
        {
            object responseBody = result is ObjectResult objectResult ? objectResult.Value ?? "NULL" : "NULL";

            Logger.LogWarning(@"Client Requester Function ""{Function}"" Responded With Status Code {StatusCode} And Response Body ""{ResponseBody}""" + Environment.NewLine + @"Request Context: {RequestContext}",
                Request.Query["f"].SingleOrDefault() ?? Request.Form["f"].SingleOrDefault() ?? "NULL", failedResult.StatusCode, responseBody, SerialiseRequestContext());
        }

        return result;
    }

    /// <summary>
    ///     Serialises the context of the current request (function, query string, form data, remote endpoint, and user agent) for diagnostic logging.
    ///     The values of credential-bearing parameters are masked, because the logged request may carry a valid session cookie, a live SRP exchange, or a password, any of which could otherwise be used by anybody with access to the logs.
    /// </summary>
    private string SerialiseRequestContext()
    {
        string remoteIPAddress = Request.HttpContext.Connection.RemoteIpAddress?.MapToIPv4().ToString() ?? "UNKNOWN";

        return JsonSerializer.Serialize(new
        {
            Function = Request.Query["f"].SingleOrDefault() ?? Request.Form["f"].SingleOrDefault() ?? "NULL",
            Query = Request.Query.ToDictionary(entry => entry.Key, entry => MaskCredentialBearingParameterValue(entry.Key, entry.Value.ToString())),
            Form = Request.Form.ToDictionary(entry => entry.Key, entry => MaskCredentialBearingParameterValue(entry.Key, entry.Value.ToString())),
            RemoteEndpoint = $"{remoteIPAddress}:{Request.HttpContext.Connection.RemotePort}",
            UserAgent = Request.Headers.UserAgent.ToString()
        });
    }

    /// <summary>
    ///     Masks the value of a request parameter if it carries credential material: the session cookie, the SRP exchange parameters "A" and "proof", or a password or its hash, under any of the names which the client, the match server, and the match server manager give it.
    ///     Empty values are preserved, so that a missing credential remains distinguishable from a masked one.
    /// </summary>
    private static string MaskCredentialBearingParameterValue(string parameterName, string parameterValue)
        => parameterName is ("cookie" or "A" or "proof" or "password" or "pass" or "old_password" or "new_password" or "confirm_password") && parameterValue.Length > 0 ? "REDACTED" : parameterValue;

    private async Task<IActionResult> HandleClientRequest()
    {
        return Request.Query["f"].SingleOrDefault() switch
        {
            // authentication
            "auth"                          => await HandleAuthentication(),
            "pre_auth"                      => await HandlePreAuthentication(),
            "srpAuth"                       => await HandleSRPAuthentication(),

            // statistics
            "get_account_all_hero_stats"    => await GetHeroStatistics(),
            "get_match_stats"               => await GetMatchStatistics(),
            "take_mastery_reward"           => await TakeMasteryReward(),
            "boost_match_mastery"           => await BoostMatchMastery(),
            "client_events_info"            => GetClientEventsInformation(),
            "get_special_messages"          => await GetSpecialMessages(),
            "claim_season_rewards"          => ClaimSeasonRewards(),
            "get_products"                  => GetProducts(),
            "get_upgrades"                  => await GetUpgrades(),
            "get_initStats"                 => await GetInitialStatistics(),
            "show_simple_stats"             => await GetSimpleStatistics(),

            // upgrades
            "selected_upgrades"             => await SetSelectedUpgrades(),

            // servers
            "server_list"                   => await GetServerList(),

            // friends
            "remove_buddy2"                 => await RemoveFriend(),

            // chat channels
            "add_room"                      => await AddAutoConnectChatChannel(),
            "remove_room"                   => await RemoveAutoConnectChatChannel(),
            "clear_rooms"                   => await ClearAutoConnectChatChannels(),

            // clans
            "clan_list"                     => await GetClanMembers(),
            "set_rank"                      => await SetClanRank(),

            // notifications
            "delete_notification"           => await DeleteNotification(),
            "remove_all_notifications"      => await RemoveAllNotifications(),

            // session
            "logout"                        => await HandleLogout(),

            // fallback
            null                            => await HandleClientRequestWithNoQueryString(),

            // default
            _                               => throw new NotImplementedException($"Unsupported Client Requester Controller Query String Parameter: f={Request.Query["f"].Single()}")
        };
    }

    private async Task<IActionResult> HandleClientRequestWithNoQueryString()
    {
        return Request.Form["f"].SingleOrDefault() switch
        {
            // statistics
            "get_account_mastery"           => await GetAccountMastery(),
            "get_player_award_summ"         => await GetPlayerAwardSummary(),
            "get_seasons"                   => await GetSeasons(),
            "match_history_overview"        => await GetMatchHistoryOverview(),
            "show_stats"                    => await GetStatistics(),
            "get_hero_stats"                => await GetSelectedHeroStatistics(),
            "get_campaign_hero_stats"       => await GetCampaignHeroStatistics(),
            "get_hero_usage_list"           => await GetHeroUsageList(),
            "grab_last_matches_from_nick"   => await GetLastMatchesFromNickname(),

            // store
            "get_daily_special"             => await GetDailySpecial(),

            // guides
            "get_guide_list_filtered"       => await GetGuideList(),
            "get_guide"                     => await GetGuide(),

            // default
            _                               => throw new NotImplementedException($"Unsupported Client Requester Controller Form Parameter: f={Request.Form["f"].Single()}")
        };
    }

    /// <summary>
    ///     Returns client events information as a JSON response.
    ///     The client uses this to populate the Project KONGOR Announcement Board with revival events, newbie events, and other promotional content.
    ///     Currently returns an empty events object as the revival and newbie event systems are not yet implemented.
    /// </summary>
    private IActionResult GetClientEventsInformation()
    {
        Dictionary<string, object> response = new ()
        {
            ["success"] = true,
            ["data"] = new Dictionary<string, object>(),
            ["errors"] = string.Empty,
            ["vested_threshold"] = 5,
            ["0"] = true
        };

        return Ok(JsonSerializer.Serialize(response));
    }

    /// <summary>
    ///     The date sent with the list of special messages, which never changes.
    ///     The client fingerprints each message as an MD5 hash of its title, its address, and this date, and pops the Project KONGOR Announcement Board up only for fingerprints the account has not read.
    ///     A fingerprint changes whenever the title, the address, or this date changes, which makes the announcement pop up again.
    /// </summary>
    public const string SpecialMessagesListDate = "2026-11-02";

    /// <summary>
    ///     Returns the announcements to list on the client's Project KONGOR Announcement Board: every published, unexpired announcement in the distributed cache, newest first.
    ///     Each message's address points at the master server's announcement page, by the announcement's identity and with its published time.
    /// </summary>
    private async Task<IActionResult> GetSpecialMessages()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string baseURL = $"{Request.Scheme}://{Request.Host}";

        List<Announcement> announcements = [.. (await DistributedCache.GetAnnouncements())
            .Where(announcement => announcement.Published <= now && announcement.Expires > now)
            .OrderByDescending(announcement => announcement.Published)];

        List<Dictionary<string, object>> messages = [.. announcements.Select((announcement, index) => new Dictionary<string, object>
        {
            ["message_id"] = index + 1,
            ["title"]      = announcement.Title,
            ["url"]        = $"{baseURL}/announcements/{announcement.ID}?published={announcement.Published.ToUnixTimeSeconds()}",
            ["start_time"] = announcement.Published.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["end_time"]   = announcement.Expires.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["left_secs"]  = (int) (announcement.Expires - now).TotalSeconds
        })];

        Dictionary<string, object> response = new ()
        {
            ["date"] = SpecialMessagesListDate,
            ["messages"] = messages,
            ["vested_threshold"] = 5
        };

        return Ok(PhpSerialization.Serialize(response));
    }

    /// <summary>
    ///     Claims season rewards for the requesting account.
    ///     Currently returns an acknowledgement response as the seasonal rewards system is not yet implemented.
    /// </summary>
    private IActionResult ClaimSeasonRewards()
    {
        Dictionary<string, object> response = new ()
        {
            ["vested_threshold"] = 5
        };

        return Ok(PhpSerialization.Serialize(response));
    }

    /// <summary>
    ///     Returns the daily special offers for the in-game store.
    ///     Each special entry includes the product details, discount information, and ownership status for the requesting account.
    ///     The client displays up to five specials in the store's specials tab.
    /// </summary>
    private async Task<IActionResult> GetDailySpecial()
    {
        string? accountIDString = Request.Form["account_id"];

        if (accountIDString is null || int.TryParse(accountIDString, out int accountID).Equals(false))
            return BadRequest(@"Missing Or Invalid Value For Form Parameter ""account_id""");

        Account? account = await MerrickContext.Accounts
            .Include(queriedAccount => queriedAccount.User)
            .SingleOrDefaultAsync(queriedAccount => queriedAccount.ID == accountID);

        if (account is null)
            return NotFound($@"Account With ID ""{accountID}"" Was Not Found");

        StoreItemsConfiguration storeItems = JSONConfiguration.StoreItemsConfiguration;
        DailySpecialsConfiguration dailySpecials = JSONConfiguration.DailySpecialsConfiguration;

        List<Dictionary<string, object>> dailySpecialItems = [];

        for (int index = 0; index < dailySpecials.Specials.Count; index++)
        {
            DailySpecialEntry special = dailySpecials.Specials[index];
            StoreItem? storeItem = storeItems.GetByID(special.StoreItemID);

            if (storeItem is null)
                continue;

            string heroName = string.Empty;

            if (storeItem.StoreItemType is StoreItemType.AlternativeAvatar)
            {
                int underscoreIndex = storeItem.Code.IndexOf('_');
                int dotIndex = storeItem.Code.IndexOf('.');

                if (underscoreIndex >= 0 && dotIndex > underscoreIndex)
                    heroName = storeItem.Code[(underscoreIndex + 1)..dotIndex];
            }

            int discountedGoldCost = storeItem.GoldCost * (100 - special.DiscountPercentageGold) / 100;
            int discountedSilverCost = storeItem.SilverCost * (100 - special.DiscountPercentageSilver) / 100;

            dailySpecialItems.Add(new Dictionary<string, object>
            {
                ["panel_index"]         = index + 1,
                ["product_id"]          = storeItem.ID.ToString(),
                ["hero_name"]           = heroName,
                ["item_name"]           = storeItem.Code,
                ["item_cname"]          = storeItem.Name,
                ["item_type"]           = MapStoreItemTypeToCategoryName(storeItem.StoreItemType),
                ["purchasable"]         = storeItem.Purchasable,
                ["item_code"]           = storeItem.PrefixedCode,
                ["local_content"]       = storeItem.Resource,
                ["plinko_only"]         = 0,
                ["gold_coins"]          = storeItem.GoldCost,
                ["silver_coins"]        = storeItem.SilverCost,
                ["discount_off"]        = special.DiscountPercentageGold,
                ["discount_silver"]     = special.DiscountPercentageSilver,
                ["current_gold_coins"]  = discountedGoldCost,
                ["current_silver_coins"] = discountedSilverCost,
                ["tag_title"]           = special.TagTitle,
                ["tag_date_limit"]      = special.TagDateLimit,
                ["item_page"]           = 0,
                ["is_owned"]            = account.User.OwnedStoreItems.Contains(storeItem.PrefixedCode)
            });
        }

        Dictionary<string, object> response = new ()
        {
            ["list"] = dailySpecialItems,
            ["vested_threshold"] = 5
        };

        return Ok(JsonSerializer.Serialize(response));
    }

    /// <summary>
    ///     Maps a <see cref="StoreItemType"/> to the category name string expected by the game client.
    /// </summary>
    private static string MapStoreItemTypeToCategoryName(StoreItemType type) => type switch
    {
        StoreItemType.AlternativeAvatar  => "Alt Avatar",
        StoreItemType.AnnouncerVoice     => "Alt Announcement",
        StoreItemType.Courier            => "Couriers",
        StoreItemType.Hero               => "Hero",
        StoreItemType.Ward               => "Ward",
        StoreItemType.Taunt              => "Taunt",
        StoreItemType.Miscellaneous      => "Misc",
        StoreItemType.EarlyAccessProduct => "EAP",
        StoreItemType.ChatNameColour     => "Name Color",
        StoreItemType.ChatSymbol         => "Symbol",
        StoreItemType.AccountIcon        => "Account Icon",
        StoreItemType.Enhancement        => "Enhancement",
        StoreItemType.Mastery            => "Mastery",
        _                                => "Misc"
    };
}
