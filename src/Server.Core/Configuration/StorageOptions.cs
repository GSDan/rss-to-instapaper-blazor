namespace RssToInstapaper.Server.Configuration;

/// <summary>
/// Location of persistent state: the SQLite database and the DataProtection key ring.
/// In the container this is the mounted volume <c>/app/data</c> (specs/06-deployment-docker.md).
/// </summary>
public sealed class StorageOptions
{
    public const string SectionName = "Storage";

    /// <summary>Absolute path once registered; relative values are resolved against the content root.</summary>
    public string DataDirectory { get; set; } = "data";

    public string DatabasePath => Path.Combine(DataDirectory, "app.db");

    public string KeysDirectory => Path.Combine(DataDirectory, "keys");
}
