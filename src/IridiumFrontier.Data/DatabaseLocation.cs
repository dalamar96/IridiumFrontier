namespace IridiumFrontier.Data;

/// <summary>One database file shared by the web app and the simulator.</summary>
public static class DatabaseLocation
{
    public const string EnvironmentVariable = "IRIDIUM_DB";

    public static string Resolve(string? configured = null)
    {
        var chosen = !string.IsNullOrWhiteSpace(configured)
            ? configured
            : Environment.GetEnvironmentVariable(EnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(chosen))
        {
            return Path.GetFullPath(chosen);
        }

        // Inside a checkout, use <repository>/Data; a published copy uses the user's local app data.
        foreach (var start in new[] { Environment.CurrentDirectory, AppContext.BaseDirectory })
        {
            for (var folder = new DirectoryInfo(start); folder is not null; folder = folder.Parent)
            {
                if (File.Exists(Path.Combine(folder.FullName, "IridiumFrontier.sln")))
                {
                    return Path.Combine(folder.FullName, "Data", "frontier.db");
                }
            }
        }

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IridiumFrontier", "frontier.db");
    }
}
