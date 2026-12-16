namespace Core.Search;

/// <summary>
/// Reads dbo.Document_GetForSearch: the shared part of every document, with the fields that decide
/// who can see it. Called only by the builder, never by a team's class.
/// </summary>
internal static class CommonPartReader
{
    private const string ProcedureName = "dbo.Document_GetForSearch";

    public static async Task<Dictionary<long, CommonPart>> ReadAsync(ITenantSession session, IReadOnlyCollection<long> ids)
    {
        using var sets = await session.ExecuteAsync(ProcedureName, ids);
        var rows = await sets.ReadAsync<CommonRow>();
        var people = (await sets.ReadAsync<StakeholderRow>()).ToLookup(x => x.DocumentId);
        var categories = (await sets.ReadAsync<NodeRow>()).ToLookup(x => x.DocumentId);
        var organisations = (await sets.ReadAsync<NodeRow>()).ToLookup(x => x.DocumentId);
        var regions = (await sets.ReadAsync<NodeRow>()).ToLookup(x => x.DocumentId);

        return rows.ToDictionary(r => r.DocumentId, r => new CommonPart(
            r,
            people[r.DocumentId].ToArray(),
            categories[r.DocumentId].ToArray(),
            organisations[r.DocumentId].ToArray(),
            regions[r.DocumentId].ToArray()));
    }
}
