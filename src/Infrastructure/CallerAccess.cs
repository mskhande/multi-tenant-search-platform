using System.Collections.Concurrent;
using Core;
using Core.Rules;
using Core.Search;
using Core.Search.Sources;
using Dapper;
using Microsoft.Data.SqlClient;

namespace Infrastructure;

public sealed record DocTypeInfo(int DocTypeId, string Key, string Name);

/// <summary>Everything one request may use: the caller's own tenant and their access per document type.</summary>
public sealed record CallerContext(
    Tenant Tenant,
    IReadOnlyList<AccessResult> Access,
    IReadOnlyList<DocTypeInfo> DocTypes,
    IReadOnlyList<FieldBoost> Boosts);

public interface ICallerAccess
{
    /// <summary>Null = the user may not log in or see anything (inactive user, login or tenant): the API answers 401.</summary>
    Task<CallerContext?> FindAsync(long globalUserId);

    /// <summary>The active user behind an email, or null (dev login only).</summary>
    Task<long?> FindLoginAsync(string email);
}

/// <summary>
/// The tenant is worked out from the GlobalUserId and nothing else. User status, activities and
/// grants are read fresh for every request; type names and boosts are cached per tenant (60 min).
/// </summary>
public sealed class CallerAccess(AccessService access) : ICallerAccess
{
    private static readonly TimeSpan CatalogLifetime = TimeSpan.FromMinutes(60);
    private readonly ConcurrentDictionary<int, (IReadOnlyList<DocTypeInfo> Types, IReadOnlyList<FieldBoost> Boosts, DateTime LoadedAtUtc)> _catalogs = new();

    public async Task<CallerContext?> FindAsync(long globalUserId)
    {
        var tenant = await TenantResolver.FindActiveAsync(UserKey.TenantIdOf(globalUserId));
        if (tenant is null) return null;

        await using var session = await TenantSession.OpenAsync(tenant);
        var (user, results) = await access.ForUserAsync(session, globalUserId, SearchSources.All.Select(s => s.DocTypeId));
        if (!user.IsActive) return null;

        var (types, boosts) = await CatalogAsync(session);
        return new CallerContext(tenant, results, types, boosts);
    }

    public async Task<long?> FindLoginAsync(string email)
    {
        await using var config = new SqlConnection(DbConnections.TenantConfig);
        var globalUserId = await config.QuerySingleOrDefaultAsync<long?>(
            "SELECT GlobalUserId FROM dbo.UserLogin WHERE Email = @email AND IsActive = 1;", new { email });

        // Same checks as every other request, so a token is never issued to someone who cannot use it.
        return globalUserId is long id && await FindAsync(id) is not null ? id : null;
    }

    private async Task<(IReadOnlyList<DocTypeInfo> Types, IReadOnlyList<FieldBoost> Boosts)> CatalogAsync(ITenantSession session)
    {
        if (_catalogs.TryGetValue(session.TenantId, out var cached) && DateTime.UtcNow - cached.LoadedAtUtc < CatalogLifetime)
            return (cached.Types, cached.Boosts);

        var types = (await session.QueryAsync<TypeRow>("SELECT DocTypeId, DocTypeKey, DocTypeName FROM dbo.DocumentType;"))
            .Select(t => new DocTypeInfo(t.DocTypeId, t.DocTypeKey, t.DocTypeName)).ToList();
        var boosts = (await session.QueryAsync<BoostRow>("SELECT FieldKey, Boost FROM dbo.SearchFieldBoost WHERE IsActive = 1;"))
            .Select(b => new FieldBoost(b.FieldKey, b.Boost)).ToList();

        _catalogs[session.TenantId] = (types, boosts, DateTime.UtcNow);
        return (types, boosts);
    }

    private sealed class TypeRow
    {
        public int DocTypeId { get; init; }
        public string DocTypeKey { get; init; } = "";
        public string DocTypeName { get; init; } = "";
    }

    private sealed class BoostRow
    {
        public string FieldKey { get; init; } = "";
        public decimal Boost { get; init; }
    }
}
