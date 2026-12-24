namespace Core.Rules;

/// <summary>
/// A tenant's rule configuration exactly as it is in SQL: plain rows, nothing parsed. This is what the
/// shared cache holds. It is parsed and checked every time it is read, so a broken copy blocks the
/// document type in the same way as a broken rule in SQL.
/// </summary>
public sealed record RuleConfig(
    IReadOnlyList<RuleAttributeInfo> Attributes,
    IReadOnlyList<AccessRuleInfo> Rules,
    IReadOnlyList<DirectionSetting> Directions,
    IReadOnlyList<int> DocTypeIds)
{
    public TenantRules Build(MappingFields fields) => TenantRules.Build(Attributes, Rules, Directions, DocTypeIds, fields);
}
