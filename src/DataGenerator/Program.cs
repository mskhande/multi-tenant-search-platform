using System.Diagnostics;
using DataGenerator;
using DataGenerator.Generators;

try
{
    var options = GeneratorOptions.Parse(args);
    var tenant = await SafetyChecks.FindTenantAsync(options.Tenant);

    if (options.Reset)
        throw new NotImplementedException("--reset is built in a later step.");

    await SafetyChecks.EnsureReadyAndEmptyAsync(tenant);

    var s = options.Settings;
    Console.WriteLine();
    Console.WriteLine($"Tenant : {tenant.DatabaseName} (TenantId {tenant.TenantId})");
    Console.WriteLine($"Seed   : {options.Seed}    Docs: {options.Docs:N0}");
    Console.WriteLine($"Trees  : category {string.Join(" / ", s.CategoryLevels)} | org {string.Join(" / ", s.OrgLevels)} | region {string.Join(" / ", s.RegionLevels)}");
    Console.WriteLine($"Users  : {s.Users:N0} (+{s.ReservedTestUsers} reserved test IDs)   Suppliers: {s.Suppliers:N0}   Items: {s.Items:N0}");
    Console.WriteLine("Safety checks: PASSED");
    Console.WriteLine();

    for (int i = 10; i > 0; i--)
    {
        Console.Write($"\rStarting in {i,2} seconds... (Ctrl+C to cancel)");
        await Task.Delay(1000);
    }
    Console.WriteLine();

    var data = new GeneratedData();
    var timer = Stopwatch.StartNew();

    Console.WriteLine("Trees:");
    await TreeGenerator.RunAsync(options, tenant, data);
    Console.WriteLine($"Trees done in {timer.Elapsed.TotalSeconds:N1} s. Leaf categories: {data.LeafCategories.Count:N0}");

    Console.WriteLine("Users / suppliers / items: not built yet - stopping here.");
    return 0;
}
catch (Exception ex)
{
    Console.ForegroundColor = ConsoleColor.Red;
    Console.Error.WriteLine($"STOPPED: {ex.Message}");
    Console.ResetColor();
    return 1;
}