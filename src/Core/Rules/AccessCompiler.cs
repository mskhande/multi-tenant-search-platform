using System.Text.Json.Nodes;
using Core.Search;

namespace Core.Rules;

/// <summary>
/// Picks the rule for a user (ADR-003): non-default rules in priority order; a rule matches when
/// the user has ANY of its AnyOf activities and NONE of its NoneOf activities; first match wins;
/// otherwise the default rule; otherwise deny.
/// </summary>
public static class RulePicker
{
    public static ParsedRule? Pick(DocTypeRuleSet set, IReadOnlySet<int> activities)
    {
        foreach (var rule in set.Rules)
        {
            var conditions = rule.Info.Conditions;
            bool anyOf = conditions.Any(c => c.Type == ConditionType.AnyOf && activities.Contains(c.ActivityId));
            bool noneOf = conditions.Any(c => c.Type == ConditionType.NoneOf && activities.Contains(c.ActivityId));
            if (anyOf && !noneOf)
                return rule;
        }
        return set.Default;
    }
}

/// <summary>
/// Turns a rule tree + the user's grants into ONE Elasticsearch filter clause (decisions of Dec 23):
///   - OR  = bool.should with minimum_should_match: 1, ALWAYS written (never rely on the default)
///   - AND = bool.filter
///   - no grant on a tree = match_none for that part only
///   - Tree Down = pathIds contains a grant; Both = Down OR mapped.id contains a grant's ancestor
///   - FixedValue: == term / terms, != plain must_not (missing field = shown, decision 3), > &lt; = range
/// Inactive user, blocked document type or no matching rule = match_none for the whole type.
/// The caller always puts the result into bool.filter (no scoring, cached by ES).
/// </summary>
public static class AccessCompiler
{
    public static AccessResult For(TenantRules rules, int docTypeId, UserAccess user)
    {
        if (!user.IsActive)
            return Deny(docTypeId, "user is not active (or not in this tenant)");
        if (!rules.DocTypes.TryGetValue(docTypeId, out var set))
            return Deny(docTypeId, "no rules for this document type");
        if (set.Blocked)
            return Deny(docTypeId, "document type blocked: rule configuration error", blocked: true);

        var rule = RulePicker.Pick(set, user.Activities);
        if (rule is null)
            return Deny(docTypeId, "no rule matched and there is no default rule");

        var info = rule.Info;
        var reason = $"rule {info.RuleId} (priority {info.Priority}{(info.IsDefault ? ", default" : "")}): {info.Expression}";
        return new AccessResult(docTypeId, Compile(rule.Tree, rules.Attributes, set.Directions, user), reason, info.RuleId, false);
    }

    public static JsonObject Compile(
        RuleNode node,
        IReadOnlyDictionary<string, RuleAttributeInfo> attributes,
        IReadOnlyDictionary<string, TreeDirection> directions,
        UserAccess user) => node switch
    {
        WordNode w => attributes.TryGetValue(w.Word, out var attribute) ? Word(attribute, directions, user) : MatchNone(),
        AndNode a => All(a.Parts.Select(p => Compile(p, attributes, directions, user))),
        OrNode o => Any(o.Parts.Select(p => Compile(p, attributes, directions, user))),
        _ => MatchNone()
    };

    public static JsonObject MatchNone() => new() { ["match_none"] = new JsonObject() };

    private static AccessResult Deny(int docTypeId, string reason, bool blocked = false) =>
        new(docTypeId, MatchNone(), reason, null, blocked);

    private static JsonObject Word(RuleAttributeInfo attribute, IReadOnlyDictionary<string, TreeDirection> directions, UserAccess user) =>
        attribute.Kind switch
        {
            RuleAttributeKind.UserRef => Term(attribute.EsField, JsonValue.Create(user.GlobalUserId)),
            RuleAttributeKind.Tree => Tree(attribute, directions, user),
            RuleAttributeKind.FixedValue => Fixed(attribute),
            _ => MatchNone()
        };

    private static JsonObject Tree(RuleAttributeInfo attribute, IReadOnlyDictionary<string, TreeDirection> directions, UserAccess user)
    {
        if (AccessTrees.TreeOf(attribute) is not TreeKind tree ||
            !user.Trees.TryGetValue(tree, out var grants) || grants.Nodes.Count == 0)
            return MatchNone();                                            // decision 2

        var down = Terms(SearchFields.PathIds(attribute.EsField), grants.Nodes);
        var direction = directions.GetValueOrDefault(attribute.Token, TreeDirection.Down);
        if (direction == TreeDirection.Down || grants.Ancestors.Count == 0)
            return down;

        // Both: ancestors are matched against mapped (where the document is tagged), never pathIds,
        // otherwise a Mumbai user would see Delhi documents through their shared parent (ADR-003).
        return Any([down, Terms(SearchFields.MappedId(attribute.EsField), grants.Ancestors)]);
    }

    private static JsonObject Fixed(RuleAttributeInfo attribute)
    {
        var field = attribute.EsField;
        JsonObject Equal() => attribute.IsArray && FixedValues.ToJson(attribute.CompareValue) is JsonArray list
            ? new JsonObject { ["terms"] = new JsonObject { [field] = list } }
            : Term(field, FixedValues.ToJson(attribute.CompareValue));

        return attribute.Operator switch
        {
            "==" => Equal(),
            "!=" => new JsonObject { ["bool"] = new JsonObject { ["must_not"] = new JsonArray(Equal()) } },
            ">" => Range(field, "gt", attribute.CompareValue),
            "<" => Range(field, "lt", attribute.CompareValue),
            ">=" => Range(field, "gte", attribute.CompareValue),
            "<=" => Range(field, "lte", attribute.CompareValue),
            _ => MatchNone()
        };
    }

    // ------------------------------------------------------------------ JSON helpers

    private static JsonObject All(IEnumerable<JsonObject> parts) =>
        new() { ["bool"] = new JsonObject { ["filter"] = new JsonArray(parts.ToArray<JsonNode>()) } };

    private static JsonObject Any(IEnumerable<JsonObject> parts) =>
        new()
        {
            ["bool"] = new JsonObject
            {
                ["should"] = new JsonArray(parts.ToArray<JsonNode>()),
                ["minimum_should_match"] = 1
            }
        };

    private static JsonObject Term(string field, JsonNode? value) =>
        new() { ["term"] = new JsonObject { [field] = value } };

    private static JsonObject Terms(string field, IEnumerable<int> ids) =>
        new() { ["terms"] = new JsonObject { [field] = new JsonArray(ids.Select(id => (JsonNode)JsonValue.Create(id)).ToArray()) } };

    private static JsonObject Range(string field, string op, string? value) =>
        new() { ["range"] = new JsonObject { [field] = new JsonObject { [op] = FixedValues.ToJson(value) } } };
}
