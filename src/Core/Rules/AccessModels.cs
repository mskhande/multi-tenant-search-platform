using System.Text.Json;
using System.Text.Json.Nodes;
using Core.Search;

namespace Core.Rules;

public enum TreeDirection : byte { Down = 0, Both = 1 }

/// <summary>DocumentTypeSetting row: per document type and Tree word, Down or Both. A missing row = Down.</summary>
public sealed record DirectionSetting(int DocTypeId, string Token, TreeDirection Direction);

/// <summary>A rule with its text already parsed (parsed when the rules are read).</summary>
public sealed record ParsedRule(AccessRuleInfo Info, RuleNode Tree);

/// <summary>
/// Everything one document type needs for access. Blocked = the tenant's rule configuration for
/// this type has an error: every user gets match_none for it until it is fixed.
/// </summary>
public sealed record DocTypeRuleSet(
    int DocTypeId,
    IReadOnlyList<ParsedRule> Rules,                       // non-default rules, priority order
    ParsedRule? Default,
    bool Blocked,
    IReadOnlyDictionary<string, TreeDirection> Directions);

/// <summary>
/// One tenant's rules, parsed and validated. Built from RuleConfig on every read (about 0.05 ms), so
/// whatever comes out of the shared cache is always checked.
/// </summary>
public sealed record TenantRules(
    IReadOnlyDictionary<int, DocTypeRuleSet> DocTypes,
    IReadOnlyDictionary<string, RuleAttributeInfo> Attributes,
    IReadOnlyList<RuleError> Errors)
{
    public static TenantRules Build(
        IReadOnlyCollection<RuleAttributeInfo> attributes,
        IReadOnlyCollection<AccessRuleInfo> rules,
        IReadOnlyCollection<DirectionSetting> settings,
        IReadOnlyCollection<int> docTypeIds,
        MappingFields fields)
    {
        var errors = new RuleValidator(attributes, fields).Validate(rules);
        var blocked = RuleValidator.BlockedDocTypes(errors);

        var docTypes = new Dictionary<int, DocTypeRuleSet>();
        foreach (var docTypeId in docTypeIds)
        {
            var directions = settings.Where(s => s.DocTypeId == docTypeId)
                                     .ToDictionary(s => s.Token, s => s.Direction, StringComparer.Ordinal);

            if (blocked.Contains(docTypeId))
            {
                docTypes[docTypeId] = new DocTypeRuleSet(docTypeId, [], null, true, directions);
                continue;
            }

            var ofType = rules.Where(r => r.DocTypeId == docTypeId).ToList();
            var normal = ofType.Where(r => !r.IsDefault).OrderBy(r => r.Priority)
                               .Select(r => new ParsedRule(r, RuleParser.Parse(r.Expression))).ToList();
            var fallback = ofType.Where(r => r.IsDefault)
                                 .Select(r => new ParsedRule(r, RuleParser.Parse(r.Expression))).SingleOrDefault();

            docTypes[docTypeId] = new DocTypeRuleSet(docTypeId, normal, fallback, false, directions);
        }

        return new TenantRules(docTypes, attributes.ToDictionary(a => a.Token, StringComparer.Ordinal), errors);
    }
}

/// <summary>A user's grants on one tree. Nodes = what they were granted; Ancestors = those nodes' ancestors (for Both).</summary>
public sealed record TreeGrants(IReadOnlyList<int> Nodes, IReadOnlyList<int> Ancestors);

/// <summary>
/// One user's access data, read fresh for every search (no user cache until CDC invalidation, Phase 2).
/// IsActive = active in the tenant DB AND in TenantConfig AND belongs to this tenant.
/// </summary>
public sealed record UserAccess(
    long GlobalUserId,
    bool IsActive,
    IReadOnlySet<int> Activities,
    IReadOnlyDictionary<TreeKind, TreeGrants> Trees,
    IReadOnlyList<string> Warnings);

/// <summary>The access filter for one document type. The search API always puts Filter into bool.filter.</summary>
public sealed record AccessResult(int DocTypeId, JsonObject Filter, string Reason, int? RuleId, bool Blocked);

/// <summary>Which grant table a Tree word uses. Today the three built-in trees (ADR-003).</summary>
public static class AccessTrees
{
    public static TreeKind? TreeOf(RuleAttributeInfo attribute) => attribute.EsField switch
    {
        SearchFields.Category => TreeKind.Category,
        SearchFields.Organisation => TreeKind.Organisation,
        SearchFields.Region => TreeKind.Region,
        _ => null
    };
}

/// <summary>
/// CompareValue is text in SQL ('false', '5', '[1, 2]'). Read as JSON so ES gets a boolean, number
/// or list; anything that is not valid JSON is used as plain text.
/// </summary>
public static class FixedValues
{
    public static JsonNode? ToJson(string? value)
    {
        if (value is null) return null;
        try
        {
            return JsonNode.Parse(value) ?? JsonValue.Create(value);
        }
        catch (JsonException)
        {
            return JsonValue.Create(value);
        }
    }

    public static bool IsJsonArray(string? value) => ToJson(value) is JsonArray;
}
