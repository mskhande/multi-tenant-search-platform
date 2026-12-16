using Core.Search;
using Core.Search.Sources;
using Infrastructure;
using SearchLoader;

// dotnet run --project src/SearchLoader -- show Tenant_Acme 30223   prints one search document
// dotnet run --project src/SearchLoader -- load Tenant_Acme         builds the tenant's whole index from SQL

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
        default:
            throw new ArgumentException("Usage: show <tenant database> <document ID>   or   load <tenant database>");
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
