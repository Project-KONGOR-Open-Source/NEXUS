namespace ASPIRE.Tests.KONGOR.MasterServer.Tests.Store;

/// <summary>
///     Integration tests for the daily specials, which are listed by the client requester controller and purchased through the store controller.
///     The client displays the discounted prices from the list, so a purchase must charge exactly those prices.
/// </summary>
public sealed class DailySpecialTests(KONGORIntegrationWebApplicationFactory webApplicationFactory)
{
    private const int PopupSuccess          = 3;

    private const int InitialGoldCoins      = 100_000;
    private const int InitialSilverCoins    = 200_000;

    [Before(HookType.Test)]
    public Task Before_Each_Test()
        => webApplicationFactory.WithSQLServerContainer().WithDistributedCacheContainer().InitialiseAsync();

    [Test]
    [Arguments("0")]
    [Arguments("1")]
    public async Task Purchasing_A_Daily_Special_Charges_The_Listed_Price(string currency)
    {
        (string cookie, int accountID, int userID) = await RedeemCodeTestsHelper.SeedAuthenticatedSession(webApplicationFactory, "special.price@kongor.com", "SpecialPrice", InitialGoldCoins, InitialSilverCoins, plinkoTickets: 0);

        (int productID, int goldPrice, int silverPrice) = await GetListedAvatarSpecial(cookie, accountID);

        IDictionary<object, object> body = await Purchase(cookie, accountID, productID, currency, couponID: 0);

        User user = await RedeemCodeTestsHelper.LoadUser(webApplicationFactory, userID);

        using (Assert.Multiple())
        {
            await Assert.That(Convert.ToInt32(body["popupCode"])).IsEqualTo(PopupSuccess);
            await Assert.That(InitialGoldCoins - user.GoldCoins).IsEqualTo(currency is "0" ? goldPrice : 0);
            await Assert.That(InitialSilverCoins - user.SilverCoins).IsEqualTo(currency is "1" ? silverPrice : 0);
        }
    }

    [Test]
    public async Task Purchasing_A_Daily_Special_With_A_Mastery_Coupon_Takes_The_Coupon_Off_The_Listed_Price()
    {
        (string cookie, int accountID, int userID) = await RedeemCodeTestsHelper.SeedAuthenticatedSession(webApplicationFactory, "special.coupon@kongor.com", "SpecialCoupon", InitialGoldCoins, InitialSilverCoins, plinkoTickets: 0);

        MasteryCoupon coupon = JSONConfiguration.MasteryCoupons.Single(coupon => coupon.Hero.Equals(string.Empty));

        await PlinkoTestsHelper.MutateUser(webApplicationFactory, userID, user => user.OwnedStoreItems.Add($"{coupon.Code} * 1"));

        (int productID, int goldPrice, int _) = await GetListedAvatarSpecial(cookie, accountID);

        IDictionary<object, object> body = await Purchase(cookie, accountID, productID, currency: "0", coupon.ID);

        User user = await RedeemCodeTestsHelper.LoadUser(webApplicationFactory, userID);

        using (Assert.Multiple())
        {
            await Assert.That(Convert.ToInt32(body["popupCode"])).IsEqualTo(PopupSuccess);
            await Assert.That(InitialGoldCoins - user.GoldCoins).IsEqualTo((int) Math.Floor(goldPrice * 0.75));
            await Assert.That(user.OwnedStoreItems).DoesNotContain($"{coupon.Code} * 1");
        }
    }

    private async Task<(int ProductID, int GoldPrice, int SilverPrice)> GetListedAvatarSpecial(string cookie, int accountID)
    {
        HttpResponseMessage response = await PlinkoTestsHelper.PostForm(webApplicationFactory, "/client_requester.php", new Dictionary<string, string>
        {
            ["f"]               = "get_daily_special",
            ["cookie"]          = cookie,
            ["account_id"]      = accountID.ToString()
        });

        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        JsonElement special = document.RootElement.GetProperty("list").EnumerateArray()
            .First(special => special.GetProperty("item_type").GetString() is "Alt Avatar");

        return (int.Parse(special.GetProperty("product_id").GetString()!), special.GetProperty("current_gold_coins").GetInt32(), special.GetProperty("current_silver_coins").GetInt32());
    }

    private async Task<IDictionary<object, object>> Purchase(string cookie, int accountID, int productID, string currency, int couponID)
    {
        HttpResponseMessage response = await PlinkoTestsHelper.PostForm(webApplicationFactory, "/store_requester.php", new Dictionary<string, string>
        {
            ["cookie"]          = cookie,
            ["account_id"]      = accountID.ToString(),
            ["request_code"]    = "4",
            ["product_id"]      = productID.ToString(),
            ["currency"]        = currency,
            ["category_id"]     = "2",
            ["page"]            = "1",
            ["discount"]        = couponID.ToString(),
            ["hostTime"]        = "123456"
        });

        return await PlinkoTestsHelper.DeserialisePhpResponse(response);
    }
}
