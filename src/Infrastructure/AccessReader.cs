using Core;
using Core.Rules;
using Core.Search;

namespace Infrastructure;

/// <summary>Reads rule configuration and one user's access data (procedures in sql/tenant-template/access, ADR-003).</summary>
public static class AccessReader
{
    /// <summary>The tenant's whole rule configuration as it is in SQL (what the shared cache holds).</summary>
    public static async Task<RuleConfig> ReadRuleConfigAsync(ITenantSession session)
    {
        using var sets = await session.ExecuteAsync("dbo.AccessRule_GetConfig");
        var attributes = await sets.ReadAsync<AttributeRow>();
        var rules = await sets.ReadAsync<RuleRow>();
        var conditions = await sets.ReadAsync<ConditionRow>();
        var settings = await sets.ReadAsync<SettingRow>();
        var docTypeIds = await sets.ReadAsync<int>();

        var conditionsByRule = conditions.ToLookup(c => c.RuleId);

        return new RuleConfig(
            attributes.Select(a => new RuleAttributeInfo(
                a.Token, (RuleAttributeKind)a.Kind, a.EsField, a.DocTypeId, a.Operator, a.CompareValue, a.IsArray ?? false)).ToList(),
            rules.Select(r => new AccessRuleInfo(
                r.RuleId, r.DocTypeId, r.Priority, r.IsDefault, r.Expression,
                conditionsByRule[r.RuleId].Select(c => new RuleCondition(c.ActivityId, (ConditionType)c.ConditionType)).ToList())).ToList(),
            settings.Select(s => new DirectionSetting(s.DocTypeId, s.Token, (TreeDirection)s.Direction)).ToList(),
            docTypeIds);
    }

    /// <summary>
    /// One user's access data, read fresh every time (one procedure call). Denied (IsActive = false) when the
    /// user belongs to another tenant, does not exist, or is inactive in the tenant DB OR in TenantConfig
    /// (ADR-001; loginIsActive comes from UserLogin_GetRoute).
    /// Grant nodes that are not in the tree are dropped (that grant only) and reported as warnings.
    /// </summary>
    public static async Task<UserAccess> ReadUserAsync(ITenantSession session, long globalUserId, bool loginIsActive, ITreePaths treePaths)
    {
        var warnings = new List<string>();
        UserAccess Denied(string why)
        {
            warnings.Add(why);
            return new UserAccess(globalUserId, false, new HashSet<int>(), new Dictionary<TreeKind, TreeGrants>(), warnings);
        }

        if (UserKey.TenantIdOf(globalUserId) != session.TenantId)
            return Denied($"user {globalUserId} belongs to tenant {UserKey.TenantIdOf(globalUserId)}, not {session.TenantId}");
        if (!loginIsActive)
            return Denied("login or tenant is missing or inactive in TenantConfig");

        IReadOnlyList<bool> status;
        IReadOnlyList<int> activities;
        IReadOnlyList<GrantRow> grantRows;
        using (var sets = await session.ExecuteAsync("dbo.User_GetAccess", new { GlobalUserId = globalUserId }))
        {
            status = await sets.ReadAsync<bool>();
            activities = await sets.ReadAsync<int>();
            grantRows = await sets.ReadAsync<GrantRow>();
        }

        if (status.Count == 0)
            return Denied($"user {globalUserId} not found in the tenant database");
        if (!status[0])
            return Denied("user is inactive in the tenant database");

        var trees = new Dictionary<TreeKind, TreeGrants>();
        foreach (var group in grantRows.GroupBy(g => (TreeKind)g.Tree))
        {
            var granted = group.Select(g => g.NodeId).Distinct().ToArray();
            var paths = await treePaths.GetKnownPathsAsync(session, group.Key, granted);

            foreach (var missing in granted.Where(id => !paths.ContainsKey(id)))
                warnings.Add($"{group.Key} grant {missing} is not in the tree: that grant is ignored");

            var ancestors = paths.Values.SelectMany(p => p.Take(p.Length - 1)).Distinct().ToArray();
            trees[group.Key] = new TreeGrants(paths.Keys.ToArray(), ancestors);
        }

        return new UserAccess(globalUserId, true, activities.ToHashSet(), trees, warnings);
    }

    // Row shapes = SQL column types exactly (TINYINT = byte, SMALLINT = short, BIT = bool).
    private sealed class AttributeRow
    {
        public string Token { get; init; } = "";
        public byte Kind { get; init; }
        public string EsField { get; init; } = "";
        public int? DocTypeId { get; init; }
        public string? Operator { get; init; }
        public string? CompareValue { get; init; }
        public bool? IsArray { get; init; }
    }

    private sealed class RuleRow
    {
        public int RuleId { get; init; }
        public int DocTypeId { get; init; }
        public short Priority { get; init; }
        public bool IsDefault { get; init; }
        public string Expression { get; init; } = "";
    }

    private sealed class ConditionRow
    {
        public int RuleId { get; init; }
        public int ActivityId { get; init; }
        public byte ConditionType { get; init; }
    }

    private sealed class SettingRow
    {
        public int DocTypeId { get; init; }
        public string Token { get; init; } = "";
        public byte Direction { get; init; }
    }

    private sealed class GrantRow
    {
        public int Tree { get; init; }
        public int NodeId { get; init; }
    }
}
