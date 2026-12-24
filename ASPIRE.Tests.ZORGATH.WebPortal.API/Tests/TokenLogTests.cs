namespace ASPIRE.Tests.ZORGATH.WebPortal.API.Tests;

/// <summary>
///     Tests that the web portal logs neither the value of a token nor its data, because whoever reads the value could use the token, and the data of a password token holds the hashes of the new password.
/// </summary>
public sealed class TokenLogTests(ZORGATHIntegrationWebApplicationFactory webApplicationFactory)
{
    private const string AdministratorName = "TokenIssuer";

    [Before(HookType.Test)]
    public Task Before_Each_Test()
        => webApplicationFactory.WithSQLServerContainer().InitialiseAsync();

    [Test]
    public async Task An_Issued_Host_Token_Is_In_The_Answer_But_Not_In_The_Log()
    {
        using IServiceScope scope = webApplicationFactory.Services.CreateScope();

        RecordingLogger<AdministrationController> logger = new ();

        AdministrationController controller = new (scope.ServiceProvider.GetRequiredService<MerrickContext>(), logger)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(Claims.NameIdentifier, AdministratorName)])) }
            }
        };

        IActionResult response = await controller.IssueHostAccountAuthorisationToken();

        Guid token = ((response as CreatedAtActionResult)?.Value as HostAccountAuthorisationTokenDTO)?.Token ?? Guid.Empty;

        using (Assert.Multiple())
        {
            await Assert.That(token).IsNotEqualTo(Guid.Empty);
            await Assert.That(logger.Entries.Count(entry => entry.Message.Contains(AdministratorName))).IsEqualTo(1);
            await Assert.That(logger.Entries.Any(entry => entry.Message.Contains(token.ToString()))).IsFalse();
        }
    }

    [Test]
    [Arguments(TokenPurpose.AccountPasswordReset)]
    [Arguments(TokenPurpose.AccountPasswordUpdate)]
    public async Task A_Password_Token_Without_Data_Is_Logged_Without_Its_Value(TokenPurpose purpose)
    {
        using IServiceScope scope = webApplicationFactory.Services.CreateScope();

        MerrickContext databaseContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

        Token token = await SaveToken(databaseContext, purpose, data: "null");

        RecordingLogger<AccountPasswordController> logger = new ();

        AccountPasswordController controller = new (databaseContext, logger, scope.ServiceProvider.GetRequiredService<IEmailService>(), scope.ServiceProvider.GetRequiredService<IWebHostEnvironment>());

        IActionResult response = purpose is TokenPurpose.AccountPasswordReset
            ? await controller.ConfirmAccountPasswordReset(new ConfirmAccountPasswordResetDTO(token.Value.ToString()))
            : await controller.ConfirmAccountPasswordUpdate(new ConfirmAccountPasswordUpdateDTO(token.Value.ToString()));

        await Assert.That(response).IsTypeOf<UnprocessableEntityObjectResult>();

        await AssertIsLoggedByID(logger.Entries.Select(entry => entry.Message), token);
    }

    /// <summary>
    ///     The endpoint finds a token of any purpose, so it can be given a password token by mistake.
    /// </summary>
    [Test]
    public async Task A_Password_Token_Which_Is_Used_To_Create_An_Account_Is_Logged_Without_Its_Value_And_Data()
    {
        const string secretData = "HASH-OF-A-PASSWORD";

        using IServiceScope scope = webApplicationFactory.Services.CreateScope();

        MerrickContext databaseContext = scope.ServiceProvider.GetRequiredService<MerrickContext>();

        Token token = await SaveToken(databaseContext, TokenPurpose.AccountPasswordReset, secretData);

        RecordingLogger<AccountsController> logger = new ();

        AccountsController controller = new (databaseContext, logger, scope.ServiceProvider.GetRequiredService<IWebHostEnvironment>());

        IActionResult response = await controller.CreateAccountFromToken(token.Value, new CreateSubAccountDTO("TokenHost"));

        await Assert.That(response).IsTypeOf<UnprocessableEntityObjectResult>();

        await AssertIsLoggedByID(logger.Entries.Select(entry => entry.Message), token);

        await Assert.That(logger.Entries.Any(entry => entry.Message.Contains(secretData))).IsFalse();
    }

    private static async Task AssertIsLoggedByID(IEnumerable<string> messages, Token token)
    {
        string message = messages.Single();

        using (Assert.Multiple())
        {
            await Assert.That(message).Contains($"Token ID {token.ID}");
            await Assert.That(message).DoesNotContain(token.Value.ToString());
        }
    }

    private static async Task<Token> SaveToken(MerrickContext databaseContext, TokenPurpose purpose, string data)
    {
        Token token = new ()
        {
            Purpose      = purpose,
            EmailAddress = "token.log@kongor.com",
            Value        = Guid.CreateVersion7(),
            Data         = data,
            Validity     = TimeSpan.FromHours(1)
        };

        await databaseContext.Tokens.AddAsync(token);
        await databaseContext.SaveChangesAsync();

        return token;
    }
}
