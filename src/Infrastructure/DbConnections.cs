using Microsoft.Data.SqlClient;

namespace Infrastructure;

/// <summary>
/// Local dev connections. The password comes from the repo's .env
/// (MSSQL_SA_PASSWORD) or an environment variable; never hardcoded.
/// </summary>
public static class DbConnections
{
    private const string Server = "localhost,1433";
    private const string User = "sa";
    private const string PasswordKey = "MSSQL_SA_PASSWORD";

    private static readonly Lazy<string> Password = new(() => Setting(PasswordKey));

    public static string Master => Build("master");
    public static string TenantConfig => Build("TenantConfig");
    public static string ForDatabase(string databaseName) => Build(databaseName);

    /// <summary>Repo root = the folder that contains .git (walks up from the exe folder).</summary>
    public static string RepoRoot { get; } = FindRepoRoot();

    private static string Build(string database) => new SqlConnectionStringBuilder
    {
        DataSource = Server,
        UserID = User,
        Password = Password.Value,
        InitialCatalog = database,
        TrustServerCertificate = true,
        ApplicationName = AppDomain.CurrentDomain.FriendlyName   // DataGenerator, SearchLoader, ...
    }.ConnectionString;

    /// <summary>A local secret: environment variable first, then the repo's .env. Missing = stop.</summary>
    public static string Setting(string key)
    {
        var fromEnvironment = Environment.GetEnvironmentVariable(key);
        if (!string.IsNullOrEmpty(fromEnvironment))
            return fromEnvironment;

        var envFile = Path.Combine(RepoRoot, ".env");
        if (!File.Exists(envFile))
            throw new InvalidOperationException($".env not found at {envFile}");

        foreach (var line in File.ReadAllLines(envFile))
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith(key + "="))
                return trimmed[(key.Length + 1)..].Trim().Trim('"');
        }
        throw new InvalidOperationException($"{key} not found in {envFile}");
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, ".git")))
            dir = dir.Parent;
        return dir?.FullName
               ?? throw new InvalidOperationException("Repo root (.git folder) not found.");
    }
}