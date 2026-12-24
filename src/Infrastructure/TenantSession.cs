using System.Data;
using Core.Search;
using Dapper;
using Microsoft.Data.SqlClient;

namespace Infrastructure;

/// <summary>
/// One read session on one tenant database. It opens a SNAPSHOT transaction, so every procedure call
/// of a batch sees the data of the same moment, and never blocks users who are writing.
/// </summary>
public sealed class TenantSession : ITenantSession, IAsyncDisposable
{
    private const int TimeoutSeconds = 300;

    private readonly SqlConnection _connection;
    private readonly SqlTransaction _transaction;

    public int TenantId { get; }

    private TenantSession(int tenantId, SqlConnection connection, SqlTransaction transaction)
    {
        TenantId = tenantId;
        _connection = connection;
        _transaction = transaction;
    }

    public static async Task<TenantSession> OpenAsync(Tenant tenant)
    {
        var connection = new SqlConnection(DbConnections.ForDatabase(tenant.DatabaseName));
        try
        {
            await connection.OpenAsync();
            return new TenantSession(tenant.TenantId, connection, connection.BeginTransaction(IsolationLevel.Snapshot));
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    public Task<IResultSets> ExecuteAsync(string procedureName, IReadOnlyCollection<long> documentIds) =>
        ExecuteAsync(procedureName, new { DocumentIds = string.Join(',', documentIds) });

    public async Task<IResultSets> ExecuteAsync(string procedureName, object? parameters = null) =>
        new DapperResultSets(await _connection.QueryMultipleAsync(
            procedureName, parameters, _transaction, TimeoutSeconds, CommandType.StoredProcedure));

    public async Task<IReadOnlyList<T>> QueryAsync<T>(string sql, object? parameters = null) =>
        (await _connection.QueryAsync<T>(sql, parameters, _transaction, TimeoutSeconds)).AsList();

    public async ValueTask DisposeAsync()
    {
        await _transaction.DisposeAsync();   // read-only: nothing to commit
        await _connection.DisposeAsync();
    }

    private sealed class DapperResultSets(SqlMapper.GridReader reader) : IResultSets
    {
        public async Task<IReadOnlyList<T>> ReadAsync<T>() => (await reader.ReadAsync<T>()).AsList();
        public void Dispose() => reader.Dispose();
    }
}
