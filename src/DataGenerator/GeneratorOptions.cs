using System.Text.Json;

namespace DataGenerator;

/// <summary>Sizes for one tenant, read from tenants.json.</summary>
public sealed record TenantSettings(
    int ReservedTestUsers,
    int[] CategoryLevels,
    int[] OrgLevels,
    int[] RegionLevels,
    int Users,
    int Suppliers,
    int Items,
    DateOnly AsOfDate);   // data is generated "as of" this day: nothing is dated after it.
                          // Fixed in tenants.json (never "today"), so the same seed gives the same data.

/// <summary>Command-line arguments + the tenant's settings.</summary>
public sealed class GeneratorOptions
{
    public const int DefaultSeed = 42;
    public const int DefaultDocs = 100_000;
    public const int DefaultBatchDocs = 25_000;

    public required string Tenant { get; init; }
    public required TenantSettings Settings { get; init; }
    public int Seed { get; init; } = DefaultSeed;
    public int Docs { get; init; } = DefaultDocs;
    public bool Reset { get; init; }
    /// <summary>Documents built in memory and committed per transaction. Never changes WHAT is generated.</summary>
    public int BatchDocs { get; init; } = DefaultBatchDocs;

    public static GeneratorOptions Parse(string[] args)
    {
        string? tenant = null;
        int seed = DefaultSeed;
        int docs = DefaultDocs;
        bool reset = false;
        int batchDocs = DefaultBatchDocs;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--tenant": tenant = NextValue(args, ref i); break;
                case "--seed":   seed   = int.Parse(NextValue(args, ref i)); break;
                case "--docs":   docs   = int.Parse(NextValue(args, ref i)); break;
                case "--reset":  reset  = true; break;
                case "--batch-docs": batchDocs = int.Parse(NextValue(args, ref i)); break;
                default: throw new ArgumentException($"Unknown argument: {args[i]}");
            }
        }

        if (string.IsNullOrWhiteSpace(tenant))
            throw new ArgumentException("--tenant is required (no default). Example: --tenant Tenant_Acme");
        if (docs <= 0)
            throw new ArgumentException("--docs must be greater than 0.");
        if (batchDocs <= 0)
            throw new ArgumentException("--batch-docs must be greater than 0.");

        var allowList = LoadTenants();
        if (!allowList.TryGetValue(tenant, out var settings))
            throw new ArgumentException(
                $"Tenant '{tenant}' is not in tenants.json (allow-list, exact case-sensitive match).");

        return new GeneratorOptions
        {
            Tenant = tenant, Settings = settings, Seed = seed, Docs = docs, Reset = reset, BatchDocs = batchDocs
        };
    }

    private static string NextValue(string[] args, ref int i)
    {
        if (i + 1 >= args.Length)
            throw new ArgumentException($"{args[i]} needs a value.");
        return args[++i];
    }

    private static Dictionary<string, TenantSettings> LoadTenants()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "tenants.json");
        var json = File.ReadAllText(path);
        var jsonOptions = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };

        var raw = JsonSerializer.Deserialize<Dictionary<string, TenantSettings>>(json, jsonOptions)
                  ?? throw new InvalidOperationException("tenants.json is empty.");

        // Ordinal = exact, case-sensitive: "tenant_acme" does NOT match "Tenant_Acme".
        return new Dictionary<string, TenantSettings>(raw, StringComparer.Ordinal);
    }
}