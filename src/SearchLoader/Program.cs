using Core.Search;
using Core.Search.Sources;
using Infrastructure;
using SearchLoader;

// dotnet run --project src/SearchLoader -- show Tenant_Acme 30223   prints one search document
// dotnet run --project src/SearchLoader -- load Tenant_Acme         builds the tenant's whole index from SQL
// dotnet run --project src/SearchLoader -- rules Tenant_Acme        checks the rule configuration (exit 1 on errors)
// dotnet run --project src/SearchLoader -- access Tenant_Acme 10000000003 [purchaseOrder]
//                                                                    rule, filter and count per document type for one user

try
{
    switch (args)
    {
        case ["show", var databaseName, var idText] when long.TryParse(idText, out var documentId):
            await ShowAsync(await TenantResolver.FindAsync(databaseName), documentId);
            return 0;
        case ["load", var databaseName]:
            await BulkLoad.RunAsync(await TenantResolver.FindAsync(databaseName));
            return 0;
        case ["rules", var databaseName]:
            return await AccessCommands.CheckRulesAsync(await TenantResolver.FindAsync(databaseName));
        case ["access", var databaseName, var userText, .. var rest] when long.TryParse(userText, out var globalUserId) && rest.Length <= 1:
            await AccessCommands.ShowAccessAsync(await TenantResolver.FindAsync(databaseName), globalUserId, rest.Length == 1 ? rest[0] : null);
            return 0;
        default:
            throw new ArgumentException(
                "Usage: show <tenant database> <document ID> | load <tenant database> | rules <tenant database> | " +
                "access <tenant database> <GlobalUserId> [documentTypeKey]");
    }
}
catch (Exception ex)
{
    Console.ForegroundColor = ConsoleColor.Red;
    Console.Error.WriteLine($"STOPPED: {ex.Message}");
    Console.ResetColor();
    return 1;
}

static async Task ShowAsync(Tenant tenant, long documentId)
{
    await using var session = await TenantSession.OpenAsync(tenant);
    var refs = await session.QueryAsync<DocRef>(
        "SELECT DocumentId, DocTypeId FROM dbo.Document WHERE DocumentId = @documentId;", new { documentId });
    if (refs.Count == 0)
        throw new InvalidOperationException($"Document {documentId} not found in {tenant.DatabaseName}.");

    var docs = await new SearchDocBuilder(SearchSources.All, new MemoryTreePaths()).BuildAsync(session, refs);
    Console.WriteLine($"Version (RowVersion): {docs[0].Version}");
    Console.WriteLine(docs[0].ToJson(indented: true));
}
