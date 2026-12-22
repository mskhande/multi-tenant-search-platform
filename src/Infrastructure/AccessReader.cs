using Core;
using Core.Rules;
using Core.Search;
using Dapper;
using Microsoft.Data.SqlClient;

namespace Infrastructure;

/// <summary>Reads rule configuration and one user's access data from SQL (ADR-003 tables).</summary>
public static class AccessReader
{
    /// <summary>The tenant's whole rule configuration, parsed and validated (what the rules cache holds).</summary>
    public static async Task<TenantRules> ReadRulesAsync(ITenantSession session, MappingFields fields)
    {
        var attributes = await session.QueryAsync<AttributeRow>(
            "SELECT Token, Kind, EsField, DocTypeId, Operator, CompareValue, IsArray FROM dbo.RuleAttribute;");
        var rules = await session.QueryAsync<RuleRow>(
            "SELECT RuleId, DocTypeId, Priority, IsDefault, Expression FROM dbo.AccessRule;");
        var conditions = await session.QueryAsync<ConditionRow>(
            "SELECT RuleId, ActivityId, ConditionType FROM dbo.AccessRule_Activity;");
        var settings = await session.QueryAsync<SettingRow>(
            """
            SELECT s.DocTypeId, a.Token, s.Direction
            FROM dbo.DocumentTypeSetting s
            JOIN dbo.RuleAttribute a ON a.RuleAttributeId = s.RuleAttributeId;
            """);
        var docTypeIds = await session.QueryAsync<int>("SELECT DocTypeId FROM dbo.DocumentType;");

        var conditionsByRule = conditions.ToLookup(c => c.RuleId);

        return TenantRules.Build(
            attributes.Select(a => new RuleAttributeInfo(
                a.Token, (RuleAttributeKind)a.Kind, a.EsField, a.DocTypeId, a.Operator, a.CompareValue, a.IsArray ?? false)).ToList(),
            rules.Select(r => new AccessRuleInfo(
                r.RuleId, r.DocTypeId, r.Priority, r.IsDefault, r.Expression,
                conditionsByRule[r.RuleId].Select(c => new RuleCondition(c.ActivityId, (ConditionType)c.ConditionType)).ToList())).ToList(),
            settings.Select(s => new DirectionSetting(s.DocTypeId, s.Token, (TreeDirection)s.Direction)).ToList(),
            docTypeIds,
            fields);
    }

    /// <summary>
    /// One user's access data, read fresh every time. Denied (IsActive = false) when the user belongs
    /// to another tenant, does not exist, or is inactive in the tenant DB OR in TenantConfig (ADR-001).
    /// Grant nodes that are not in the tree are dropped (that grant only) and reported as warnings.
    /// </summary>
    public static async Task<UserAccess> ReadUserAsync(int tenantId, ITenantSession session, long globalUserId, ITreePaths treePaths)
    {
        var warnings = new List<string>();
        UserAccess Denied(string why)
        {
            warnings.Add(why);
            return new UserAccess(globalUserId, false, new HashSet<int>(), new Dictionary<TreeKind, TreeGrants>(), warnings);
        }

        if (UserKey.TenantIdOf(globalUserId) != tenantId)
            return Denied($"user {globalUserId} belongs to tenant {UserKey.TenantIdOf(globalUserId)}, not {tenantId}");

        // 1. tenant DB: status + activities (one query)
        var userRows = await session.QueryAsync<UserRow>(
            """
            SELECT u.IsActive, ua.ActivityId
            FROM dbo.[User] u
            LEFT JOIN dbo.UserActivity ua ON ua.GlobalUserId = u.GlobalUserId
            WHERE u.GlobalUserId = @globalUserId;
            """, new { globalUserId });
        if (userRows.Count == 0)
            return Denied($"user {globalUserId} not found in the tenant database");
        if (!userRows[0].IsActive)
            return Denied("user is inactive in the tenant database");

        // 2. TenantConfig: login active?
        await using (var config = new SqlConnection(DbConnections.TenantConfig))
        {
            var loginActive = await config.QuerySingleOrDefaultAsync<bool?>(
                "SELECT IsActive FROM dbo.UserLogin WHERE GlobalUserId = @globalUserId;", new { globalUserId });
            if (loginActive != true)
                return Denied(loginActive is null ? "no UserLogin row" : "login is inactive in TenantConfig");
        }

        // 3. tenant DB: grants of all three trees (one query)
        var grantRows = await session.QueryAsync<GrantRow>(
            """
            SELECT 0 AS Tree, CategoryId AS NodeId FROM dbo.User_Category     WHERE GlobalUserId = @globalUserId
            UNION ALL
            SELECT 1,         OrgId              FROM dbo.User_Organisation WHERE GlobalUserId = @globalUserId
            UNION ALL
            SELECT 2,         RegionId           FROM dbo.User_Region       WHERE GlobalUserId = @globalUserId;
            """, new { globalUserId });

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

        var activities = userRows.Where(r => r.ActivityId is not null).Select(r => r.ActivityId!.Value).ToHashSet();
        return new UserAccess(globalUserId, true, activities, trees, warnings);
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

    private sealed class UserRow
    {
        public bool IsActive { get; init; }
        public int? ActivityId { get; init; }
    }

    private sealed class GrantRow
    {
        public int Tree { get; init; }
        public int NodeId { get; init; }
    }
}
