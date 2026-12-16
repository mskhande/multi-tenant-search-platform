using System.Diagnostics;
using System.Text.Json.Nodes;
using Core.Search;
using Core.Search.Sources;
using Infrastructure;

namespace SearchLoader;

/// <summary>
/// Builds a tenant's complete index from SQL (ADR-001, ADR-004):
///   1. create the next version (acme_v1, acme_v2, ...) with refresh off
///   2. load all documents: fixed batch size, limited number of parallel batches
///   3. compare the counts per document type with SQL
///   4. only then switch the aliases to it
/// No resume: if a load fails, run it again. Nobody sees the index before step 4, and a half-filled
/// one is deleted by the next run.
/// </summary>
public static class BulkLoad
{
    private const int BatchSize = 1_000;
    private const int ParallelBatches = 4;
    private const int ProgressEvery = 50_000;

    private sealed class TypeCount
    {
        public int DocTypeId { get; init; }
        public long Documents { get; init; }
    }

    public static async Task RunAsync(Tenant tenant)
    {
        var timer = Stopwatch.StartNew();
        using var client = new SearchIndexClient(tenant.SearchEndpoint);
        var alias = tenant.SearchIndexAlias;

        // 1. Next version. The live index is never touched.
        var liveIndex = await client.FindLiveIndexAsync(alias);
        var index = SearchNames.Index(alias, liveIndex is null ? 1 : SearchNames.VersionOf(liveIndex) + 1);
        if (await client.ExistsAsync(index))
        {
            Console.WriteLine($"{index}: left over from an unfinished load, deleted");
            await client.DeleteAsync(index);
        }

        var template = JsonNode.Parse(await File.ReadAllTextAsync(
            Path.Combine(DbConnections.RepoRoot, "es", "tenant-template", "index_v1.json")))!;
        var refreshInterval = template["settings"]!["refresh_interval"]!.GetValue<string>();
        template["settings"]!["refresh_interval"] = "-1";   // off while loading: much faster
        await client.CreateAsync(index, template);

        var expected = await CountInSqlAsync(tenant);
        long total = expected.Values.Sum();
        Console.WriteLine($"{tenant.DatabaseName} -> {index}: {total:N0} documents, batches of {BatchSize:N0}, {ParallelBatches} in parallel (live now: {liveIndex ?? "none"})");

        // 2. Load
        var builder = new SearchDocBuilder(SearchSources.All, new MemoryTreePaths());
        long done = 0;
        await Parallel.ForEachAsync(
            ReadBatchesAsync(tenant),
            new ParallelOptions { MaxDegreeOfParallelism = ParallelBatches },
            async (batch, _) =>
            {
                IReadOnlyList<SearchDoc> docs;
                await using (var session = await TenantSession.OpenAsync(tenant))
                    docs = await builder.BuildAsync(session, batch);
                await client.BulkIndexAsync(index, docs);

                long now = Interlocked.Add(ref done, docs.Count);
                if (now / ProgressEvery != (now - docs.Count) / ProgressEvery || now == total)
                    Console.WriteLine($"  {now,10:N0} / {total:N0}   {timer.Elapsed:mm\\:ss}   {now / timer.Elapsed.TotalSeconds:N0} docs/s");
            });

        // 3. Check
        await client.SetRefreshIntervalAsync(index, refreshInterval);
        await client.RefreshAsync(index);
        var actual = await client.CountPerTypeAsync(index);
        bool ok = true;
        Console.WriteLine("Documents per type (SQL = Elasticsearch):");
        foreach (var source in SearchSources.All)
        {
            long sql = expected.GetValueOrDefault(source.DocTypeId), es = actual.GetValueOrDefault(source.DocTypeId);
            Console.WriteLine($"  {(sql == es ? "PASS" : "FAIL")}  {source.Key,-14} {sql,10:N0} {es,10:N0}");
            ok &= sql == es;
        }
        if (!ok || actual.Values.Sum() != total)
            throw new InvalidOperationException($"Counts differ: aliases NOT switched, {index} is not used. Run the load again.");

        // 4. Go live
        await client.SwitchAliasesAsync(alias, index, liveIndex, SearchSources.All);
        Console.WriteLine($"Aliases switched to {index}: {alias}, {string.Join(", ", SearchSources.All.Select(s => SearchNames.DocTypeAlias(alias, s.Key)))}");
        if (liveIndex is not null)
            Console.WriteLine($"{liveIndex} is kept for rollback; delete it when {index} is proven.");

        long bytes = await client.SizeInBytesAsync(index);
        Console.WriteLine($"Index size: {bytes / 1024.0 / 1024.0:N0} MB ({bytes / Math.Max(total, 1):N0} bytes per document)");
        Console.WriteLine($"Total time: {timer.Elapsed.TotalSeconds:N1} s");
    }

    private static async Task<Dictionary<int, long>> CountInSqlAsync(Tenant tenant)
    {
        await using var session = await TenantSession.OpenAsync(tenant);
        var rows = await session.QueryAsync<TypeCount>(
            "SELECT DocTypeId, COUNT_BIG(*) AS Documents FROM dbo.Document WHERE IsDeleted = 0 GROUP BY DocTypeId;");
        return rows.ToDictionary(r => r.DocTypeId, r => r.Documents);
    }

    /// <summary>IDs page by page, in ID order. Deleted documents never enter the index.</summary>
    private static async IAsyncEnumerable<IReadOnlyList<DocRef>> ReadBatchesAsync(Tenant tenant)
    {
        long last = 0;
        while (true)
        {
            IReadOnlyList<DocRef> page;
            await using (var session = await TenantSession.OpenAsync(tenant))
                page = await session.QueryAsync<DocRef>(
                    """
                    SELECT TOP (@size) DocumentId, DocTypeId FROM dbo.Document
                    WHERE DocumentId > @last AND IsDeleted = 0
                    ORDER BY DocumentId;
                    """, new { size = BatchSize, last });
            if (page.Count == 0) yield break;
            yield return page;
            last = page[^1].DocumentId;
        }
    }
}
