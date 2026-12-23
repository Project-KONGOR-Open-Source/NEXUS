namespace KONGOR.MasterServer.Controllers.AccountIcons;

/// <summary>
///     Serves the custom account icons, which the game client downloads from the address it receives when it logs in.
/// </summary>
[ApiController]
public class CustomAccountIconController(MerrickContext databaseContext) : ControllerBase
{
    /// <summary>
    ///     The pictures of the seeded accounts by file name, which is the account's name, or "GUEST" for every guest account.
    /// </summary>
    private static readonly Dictionary<string, string> PicturePaths = Directory
        .EnumerateFiles(Path.Combine(AppContext.BaseDirectory, "Resources", "AccountIcons"), "*.png")
        .ToDictionary(path => Path.GetFileNameWithoutExtension(path));

    private MerrickContext MerrickContext { get; } = databaseContext;

    /// <summary>
    ///     Returns the picture of a custom icon which the account selects, or 404 when the account does not select that icon.
    ///     The game client splits the account's ID into two folders in front of the ID itself, and accepts a PNG picture whatever the extension says.
    /// </summary>
    // TODO: Serve The Icons Which Players Upload, Once Players Can Upload Icons
    [HttpGet("icons/{millions:int}/{thousands:int}/{accountID:int}/{slotID:int}.cai", Name = "Custom Account Icon")]
    public async Task<IActionResult> GetCustomAccountIcon(int accountID, int slotID)
    {
        var account = await MerrickContext.Accounts
            .Where(account => account.ID == accountID)
            .Select(account => new { account.Name, account.Type, account.SelectedStoreItems })
            .SingleOrDefaultAsync();

        if (account is null || account.SelectedStoreItems.Contains($"ai.custom_icon:{slotID}") is false)
            return NotFound();

        string pictureName = account.Type is AccountType.Guest ? "GUEST" : account.Name;

        return PicturePaths.TryGetValue(pictureName, out string? picturePath) ? PhysicalFile(picturePath, "image/png") : NotFound();
    }
}
