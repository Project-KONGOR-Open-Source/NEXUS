namespace KONGOR.MasterServer.Models.Configuration;

public class OperationalConfiguration
{
    public const string ConfigurationSection = "Operational";

    public required OperationalConfigurationCDN CDN { get; set; }

    /// <summary>
    ///     The address of the web portal, which the messages of the day link to, or <see langword="null"/> if there is no web portal to link to.
    /// </summary>
    public string? PortalURL { get; set; }
}

public class OperationalConfigurationCDN
{
    public required string Host { get; set; }

    public required string PrimaryPatchURL { get; set; }

    public required string SecondaryPatchURL { get; set; }

    public string? ServeFromLocalDirectoryURL { get; set; }

    public string? LocalDirectory { get; set; }
}
