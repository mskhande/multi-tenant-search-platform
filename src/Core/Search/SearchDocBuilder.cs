namespace Core.Search;

/// <summary>
/// Builds complete search documents for a batch. Used by the bulk loader now and by live sync later.
/// Platform code: it never mentions a document type by name; types come from the lookup list.
/// This is the ONLY place that fills "document" (creator, people, trees = who can see it).
/// Anything unexpected stops the batch: a wrong document is worse than a late one.
/// </summary>
public sealed class SearchDocBuilder
{
    private const string DocumentKey = "document";

    private readonly Dictionary<int, ISearchDocSource> _sources;
    private readonly ITreePaths _treePaths;

    public SearchDocBuilder(IEnumerable<ISearchDocSource> sources, ITreePaths treePaths)
    {
        _sources = sources.ToDictionary(s => s.DocTypeId);
        _treePaths = treePaths;
    }

    public async Task<IReadOnlyList<SearchDoc>> BuildAsync(ITenantSession session, IReadOnlyCollection<DocRef> batch)
    {
        // 1. Common part: one call for the whole batch, made by the platform.
        var documentIds = batch.Where(d => SourceOf(d.DocTypeId).UsesDocumentData).Select(d => d.DocumentId).ToArray();
        var common = documentIds.Length == 0 ? new Dictionary<long, CommonPart>() : await CommonPartReader.ReadAsync(session, documentIds);

        // 2. Team parts: one call per document type in the batch.
        var found = new List<(ISearchDocSource Source, CommonPart Common, TypePart Part)>(batch.Count);
        foreach (var group in batch.GroupBy(d => d.DocTypeId))
        {
            var source = SourceOf(group.Key);
            var ids = group.Select(d => d.DocumentId).ToArray();
            var parts = await source.ReadAsync(session, ids);

            foreach (var id in ids)
            {
                if (!parts.TryGetValue(id, out var part))
                    throw new InvalidOperationException($"{source.Key} {id}: no data returned by its source.");

                var shared = source.UsesDocumentData ? common.GetValueOrDefault(id) : part.OwnCommon;
                found.Add((source, CheckAccessFields(session, source, id, shared), part));
            }
        }

        // 3. Tree paths: one lookup per tree for the whole batch.
        var categoryPaths = await PathsAsync(session, TreeKind.Category, found.SelectMany(f => f.Common.Categories));
        var orgPaths = await PathsAsync(session, TreeKind.Organisation, found.SelectMany(f => f.Common.Organisations));
        var regionPaths = await PathsAsync(session, TreeKind.Region, found.SelectMany(f => f.Common.Regions));

        // 4. Put both parts together.
        return found.Select(f =>
        {
            var row = f.Common.Row;
            var content = new Dictionary<string, object>
            {
                [DocumentKey] = BuildDocument(f.Common, f.Part,
                    BuildTree(f.Common.Categories, categoryPaths),
                    BuildTree(f.Common.Organisations, orgPaths),
                    BuildTree(f.Common.Regions, regionPaths)),
                [f.Source.Key] = f.Part.Body,
            };
            return new SearchDoc(row.DocumentId, row.RowVersion, row.IsDeleted, content);
        }).ToList();
    }

    /// <summary>No access fields, or fields of another tenant = not indexed.</summary>
    private static CommonPart CheckAccessFields(ITenantSession session, ISearchDocSource source, long id, CommonPart? common)
    {
        if (common is null)
            throw new InvalidOperationException($"{source.Key} {id}: no access fields, not indexed.");
        if (common.Row.DocTypeId != source.DocTypeId)
            throw new InvalidOperationException($"{source.Key} {id}: is document type {common.Row.DocTypeId}, expected {source.DocTypeId}.");
        if (UserKey.TenantIdOf(common.Row.CreatorId) != session.TenantId)
            throw new InvalidOperationException($"{source.Key} {id}: creator {common.Row.CreatorId} does not belong to tenant {session.TenantId}.");
        return common;
    }

    private DocumentPart BuildDocument(CommonPart common, TypePart part, TreePart? category, TreePart? organisation, TreePart? region)
    {
        var r = common.Row;
        return new DocumentPart
        {
            DocumentId = r.DocumentId,
            DocumentCode = r.DocumentCode,
            DocTypeId = r.DocTypeId,
            DocumentName = r.DocumentName,
            StatusId = r.StatusId,
            StatusName = r.StatusName,
            SubTypeId = part.SubTypeId,
            SubTypeName = part.SubTypeName,
            CreatorId = r.CreatorId,
            CreatorName = r.CreatorName,
            ModifiedBy = r.ModifiedBy,
            ModifiedByName = r.ModifiedByName,
            Currency = r.Currency,
            TotalAmount = r.TotalAmount,
            RevisionNo = r.RevisionNo,
            CreatedOn = r.CreatedOn,
            ModifiedOn = r.ModifiedOn,
            Supplier = part.Supplier,
            Stakeholders = common.Stakeholders.Count == 0 ? null : common.Stakeholders
                .Select(s => new StakeholderPart(s.StakeholderId, s.StakeholderTypeId,
                                                 StakeholderPart.BuildTypeKey(s.StakeholderId, s.StakeholderTypeId),
                                                 s.StakeholderName, s.StakeholderTypeName))
                .ToArray(),
            Category = category,
            Organisation = organisation,
            Region = region,
            LinkedDocuments = part.Links.Count == 0 ? null : part.Links
                .GroupBy(l => SourceOf(l.LinkedDocTypeId).Key)
                .ToDictionary(g => g.Key, g => g.Select(l => l.LinkedDocumentId).Distinct().ToArray()),
        };
    }

    /// <summary>No mapping = no tree field at all: rules that need it then fail (deny).</summary>
    private static TreePart? BuildTree(IReadOnlyList<NodeRow> nodes, IReadOnlyDictionary<int, int[]> paths) =>
        nodes.Count == 0 ? null : new TreePart(
            nodes.Select(n => new IdName(n.NodeId, n.NodeName)).ToArray(),
            nodes.SelectMany(n => paths[n.NodeId]).Distinct().ToArray());

    private Task<IReadOnlyDictionary<int, int[]>> PathsAsync(ITenantSession session, TreeKind tree, IEnumerable<NodeRow> nodes) =>
        _treePaths.GetPathsAsync(session, tree, nodes.Select(n => n.NodeId).Distinct().ToArray());

    private ISearchDocSource SourceOf(int docTypeId) =>
        _sources.TryGetValue(docTypeId, out var source)
            ? source
            : throw new InvalidOperationException($"No source registered for document type {docTypeId}.");
}
