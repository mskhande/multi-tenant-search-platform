using Core.Search;
using Core.Search.Sources;
using Infrastructure;

// Usage: dotnet run --project src/SearchLoader -- show Tenant_Acme 30223
// Prints one complete search document. (The bulk load is added next.)

try
{
    if (args is not ["show", var databaseName, var idText] || !long.TryParse(idText, out var documentId))
        throw new ArgumentException("Usage: show <tenant database> <document ID>   e.g. show Tenant_Acme 30223");

    var tenant = await TenantResolver.FindAsync(databaseName);
    var builder = new SearchDocBuilder(SearchSources.All, new MemoryTreePaths());

    await using var session = await TenantSession.OpenAsync(tenant);
    var refs = await session.QueryAsync<DocRef>(
        "SELECT DocumentId, DocTypeId FROM dbo.Document WHERE DocumentId = @documentId;", new { documentId });
    if (refs.Count == 0)
        throw new InvalidOperationException($"Document {documentId} not found in {databaseName}.");

    var docs = await builder.BuildAsync(session, refs);
    Console.WriteLine($"Version (RowVersion): {docs[0].Version}");
    Console.WriteLine(docs[0].ToJson(indented: true));
    return 0;
}
catch (Exception ex)
{
    Console.ForegroundColor = ConsoleColor.Red;
    Console.Error.WriteLine($"STOPPED: {ex.Message}");
    Console.ResetColor();
    return 1;
}
