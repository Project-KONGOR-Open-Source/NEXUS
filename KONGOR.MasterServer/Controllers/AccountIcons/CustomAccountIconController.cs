namespace KONGOR.MasterServer.Controllers.AccountIcons;

/// <summary>
///     Serves the custom account icons, which the game client downloads from the address it receives when it logs in.
/// </summary>
[ApiController]
public class CustomAccountIconController(MerrickContext databaseContext) : ControllerBase
{
    /// <summary>
    ///     The pictures of the seeded accounts by slot, which is the name of the file.
    /// </summary>
    private static readonly Dictionary<int, string> PicturePaths = Directory
        .EnumerateFiles(Path.Combine(AppContext.BaseDirectory, "Resources", "AccountIcons"), "*.cai")
        .ToDictionary(path => int.Parse(Path.GetFileNameWithoutExtension(path)));

    private MerrickContext MerrickContext { get; } = databaseContext;

    /// <summary>
    ///     Returns the picture of a custom icon which the account's user owns, or 404 when the user does not own that icon.
    ///     The game client splits the account's ID into two folders in front of the ID itself, and accepts a PNG picture whatever the extension says.
    /// </summary>
    // TODO: Serve The Icons Which Players Upload, Once Players Can Upload Icons
    [HttpGet("icons/{millions:int}/{thousands:int}/{accountID:int}/{slotID:int}.cai", Name = "Custom Account Icon")]
    public async Task<IActionResult> GetCustomAccountIcon(int accountID, int slotID)
    {
        List<string>? ownedStoreItems = await MerrickContext.Accounts.Where(account => account.ID == accountID)
            .Select(account => account.User.OwnedStoreItems).SingleOrDefaultAsync();

        if (ownedStoreItems is null || ownedStoreItems.Contains($"ai.custom_icon:{slotID}") is false)
            return NotFound();

        return PicturePaths.TryGetValue(slotID, out string? picturePath) ? PhysicalFile(picturePath, "image/png") : NotFound();
    }
}
