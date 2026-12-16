using System.Diagnostics;
using DataGenerator;
using DataGenerator.Documents;
using DataGenerator.Generators;

try
{
    var options = GeneratorOptions.Parse(args);
    var tenant = await SafetyChecks.FindTenantAsync(options.Tenant);

    // Without --reset the tenant must already be empty.
    // With --reset it is dropped and rebuilt AFTER the countdown, then checked.
    if (!options.Reset)
        await SafetyChecks.EnsureReadyAndEmptyAsync(tenant);

    var s = options.Settings;
    Console.WriteLine();
    Console.WriteLine($"Tenant : {tenant.DatabaseName} (TenantId {tenant.TenantId})");
    Console.WriteLine($"Seed   : {options.Seed}    Docs: {options.Docs:N0}    Batch: {options.BatchDocs:N0} docs    As of: {s.AsOfDate:yyyy-MM-dd}");
    Console.WriteLine($"Trees  : category {string.Join(" / ", s.CategoryLevels)} | org {string.Join(" / ", s.OrgLevels)} | region {string.Join(" / ", s.RegionLevels)}");
    Console.WriteLine($"Users  : {s.Users:N0} (+{s.ReservedTestUsers} reserved test IDs)   Suppliers: {s.Suppliers:N0}   Items: {s.Items:N0}");
    if (options.Reset)
    {
        Console.ForegroundColor = ConsoleColor.Yellow;
        Console.WriteLine($"RESET  : will DROP and rebuild {tenant.DatabaseName} and delete its UserLogin rows");
        Console.ResetColor();
    }
    else
    {
        Console.WriteLine("Safety checks: PASSED");
    }
    Console.WriteLine();

    for (int i = 10; i > 0; i--)
    {
        Console.Write($"\rStarting in {i,2} seconds... (Ctrl+C to cancel)");
        await Task.Delay(1000);
    }
    Console.WriteLine();

    var timer = Stopwatch.StartNew();

    if (options.Reset)
    {
        await TenantReset.RunAsync(tenant);
        await SafetyChecks.EnsureReadyAndEmptyAsync(tenant);
        Console.WriteLine($"Safety checks after reset: PASSED ({timer.Elapsed.TotalSeconds:N1} s)");
    }

    var data = new GeneratedData();

    Console.WriteLine("Trees:");
    await TreeGenerator.RunAsync(options, tenant, data);
    Console.WriteLine($"Trees done. Leaf categories: {data.LeafCategories.Count:N0}");
    Console.WriteLine("Suppliers:");
    await SupplierGenerator.RunAsync(options, tenant, data);
    Console.WriteLine("Items:");
    await ItemGenerator.RunAsync(options, tenant, data);
    Console.WriteLine("Users:");
    await UserGenerator.RunAsync(options, tenant, data);
    Console.WriteLine("Planted test users:");
    await PlantedUsers.RunAsync(options, tenant, data);
    Console.WriteLine($"Masters done ({timer.Elapsed.TotalSeconds:N1} s)");

    var docs = new DocContext(options, tenant, data);
    Console.WriteLine("Planted test documents:");
    await PlantedDocuments.RunAsync(tenant, data, docs.Ids);   // first, so they always get DocumentIds 1..188
    Console.WriteLine($"Contracts ({docs.ContractCount:N0}):");
    await ContractGenerator.RunAsync(docs);
    Console.WriteLine("Chains:");
    await ChainGenerator.RunAsync(docs);
    Console.WriteLine($"Documents done: {docs.DocsGenerated:N0} ({timer.Elapsed.TotalSeconds:N1} s)");

    Console.WriteLine("Post-load steps:");
    int failedChecks = await PostLoad.RunAsync(tenant, options);
    await Personas.PrintAsync(tenant, data);

    Console.WriteLine($"Total time: {timer.Elapsed.TotalSeconds:N1} s");
    if (failedChecks > 0)
    {
        Console.ForegroundColor = ConsoleColor.Red;
        Console.Error.WriteLine($"STOPPED: {failedChecks} post-load check(s) failed (data is loaded; see FAIL lines above).");
        Console.ResetColor();
        return 1;
    }
    Console.WriteLine("Done: trees, suppliers, items, users, contracts, chains, post-load checks.");
    return 0;
}
catch (Exception ex)
{
    Console.ForegroundColor = ConsoleColor.Red;
    Console.Error.WriteLine($"STOPPED: {ex.Message}");
    Console.ResetColor();
    return 1;
}