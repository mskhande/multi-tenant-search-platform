using Core.Search;

namespace Core.Rules;

// Shapes that mirror the SQL tables (003_users_access.sql). Filled from SQL in session 12.
public enum RuleAttributeKind : byte { UserRef = 1, Tree = 2, FixedValue = 3 }
public enum ConditionType : byte { AnyOf = 1, NoneOf = 2 }

/// <summary>
/// One row of RuleAttribute. DocTypeId null = usable by every document type.
/// Operator, CompareValue and IsArray are used by FixedValue words only (ADR-003).
/// </summary>
public sealed record RuleAttributeInfo(
    string Token, RuleAttributeKind Kind, string EsField, int? DocTypeId,
    string? Operator = null, string? CompareValue = null, bool IsArray = false);

/// <summary>One row of AccessRule_Activity.</summary>
public sealed record RuleCondition(int ActivityId, ConditionType Type);

/// <summary>One row of AccessRule plus its conditions.</summary>
public sealed record AccessRuleInfo(
    int RuleId, int DocTypeId, int Priority, bool IsDefault, string Expression,
    IReadOnlyList<RuleCondition> Conditions);

/// <summary>A configuration error. Any error blocks the whole document type for that tenant.</summary>
public sealed record RuleError(int DocTypeId, int RuleId, string Message);

/// <summary>
/// Checks a tenant's rule configuration (decisions of Dec 23, ADR-003).
/// Runs on what is IN the database (rules can be written directly in SQL), so it is used by:
///   - the rule check across all tenant DBs before a release
///   - the rules cache: a document type with any error is BLOCKED (0 results + alert)
/// Runs on every read of the rules (about 0.05 ms), so copies from the shared cache are checked too.
/// </summary>
public sealed class RuleValidator
{
    private readonly Dictionary<string, RuleAttributeInfo> _attributes;
    private readonly MappingFields _fields;

    public RuleValidator(IEnumerable<RuleAttributeInfo> attributes, MappingFields fields)
    {
        _attributes = attributes.ToDictionary(a => a.Token, StringComparer.Ordinal);   // case-sensitive (decision a)
        _fields = fields;
    }

    public IReadOnlyList<RuleError> Validate(IEnumerable<AccessRuleInfo> rules)
    {
        var errors = new List<RuleError>();
        foreach (var rule in rules)
            ValidateRule(rule, errors);
        return errors;
    }

    /// <summary>Document types that must be blocked because of the errors.</summary>
    public static IReadOnlySet<int> BlockedDocTypes(IEnumerable<RuleError> errors) =>
        errors.Select(e => e.DocTypeId).ToHashSet();

    /// <summary>
    /// The index fields a word filters on. A Tree word needs both parts of the tree shape contract
    /// (ADR-004): pathIds for Down, mapped.id for Both. Other kinds filter on EsField itself.
    /// </summary>
    public static IEnumerable<string> RequiredFields(RuleAttributeInfo attribute) =>
        attribute.Kind == RuleAttributeKind.Tree
            ? new[] { SearchFields.PathIds(attribute.EsField), SearchFields.MappedId(attribute.EsField) }
            : new[] { attribute.EsField };

    private void ValidateRule(AccessRuleInfo rule, List<RuleError> errors)
    {
        void Add(string message) => errors.Add(new RuleError(rule.DocTypeId, rule.RuleId, message));

        // Decision 5: the default rule is the fallback for everyone, so no conditions.
        if (rule.IsDefault && rule.Conditions.Count > 0)
            Add("The default rule cannot have activity conditions (AnyOf / NoneOf).");

        // Decision 4: without an AnyOf a rule matches every user and hides the rules below it.
        if (!rule.IsDefault && !rule.Conditions.Any(c => c.Type == ConditionType.AnyOf))
            Add("A non-default rule needs at least one AnyOf activity.");

        // Decision 1 (inside the parser): text must parse; mixed & and | need brackets.
        if (!RuleParser.TryParse(rule.Expression, out var tree, out var parseError))
        {
            Add($"Rule text \"{rule.Expression}\" is invalid: {parseError}");
            return;
        }

        // Decision 6: every word must exist, fit this document type and point to real index fields.
        foreach (var word in tree!.Words())
        {
            if (!_attributes.TryGetValue(word, out var attribute))
            {
                Add($"Unknown word '{word}' (not in RuleAttribute; words are case-sensitive).");
                continue;
            }

            if (attribute.DocTypeId is int onlyFor && onlyFor != rule.DocTypeId)
                Add($"Word '{word}' belongs to document type {onlyFor} only, not {rule.DocTypeId}.");

            foreach (var field in RequiredFields(attribute))
                if (!_fields.Contains(field))
                    Add($"Word '{word}' points to '{field}', which is not in the search index mapping.");

            // Session 12: a Tree word needs a grant table, so users can be granted nodes of it.
            if (attribute.Kind == RuleAttributeKind.Tree && AccessTrees.TreeOf(attribute) is null)
                Add($"Tree word '{word}' has no grant table (known trees: category, organisation, region).");

            // Session 12, decision c: a list only works with == (in the list) and != (not in the list).
            if (attribute.Kind == RuleAttributeKind.FixedValue && attribute.IsArray)
            {
                if (attribute.Operator is not ("==" or "!="))
                    Add($"Word '{word}': a list value only works with == or !=, not '{attribute.Operator}'.");
                if (!FixedValues.IsJsonArray(attribute.CompareValue))
                    Add($"Word '{word}': IsArray = 1 but the value is not a JSON list, e.g. [1, 2, 3].");
            }
        }
    }
}
