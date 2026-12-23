using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Infrastructure;

/// <summary>Elasticsearch did not give a complete answer. The API returns 503, never partial results.</summary>
public sealed class SearchUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

public interface IDocumentSearchClient
{
    Task<JsonNode> SearchAsync(Tenant tenant, JsonObject body, CancellationToken cancellation);
    Task<long> CountAsync(Tenant tenant, JsonObject body, CancellationToken cancellation);
}

/// <summary>
/// Sends user searches to the tenant's own alias. Bodies come only from SearchQueryBuilder, which
/// always adds the access filter.
/// </summary>
public sealed class DocumentSearchClient(HttpClient http) : IDocumentSearchClient
{
    // Partial results would mean wrong counts, so Elasticsearch must fail instead.
    public Task<JsonNode> SearchAsync(Tenant tenant, JsonObject body, CancellationToken cancellation) =>
        PostAsync(tenant, "_search?allow_partial_search_results=false", body, cancellation);

    public async Task<long> CountAsync(Tenant tenant, JsonObject body, CancellationToken cancellation)
    {
        var answer = await PostAsync(tenant, "_count", body, cancellation);
        if (answer["_shards"]?["failed"]?.GetValue<int>() is not 0)
            throw new SearchUnavailableException("Elasticsearch count: some shards failed.");
        return answer["count"]!.GetValue<long>();
    }

    private async Task<JsonNode> PostAsync(Tenant tenant, string action, JsonObject body, CancellationToken cancellation)
    {
        var url = $"{tenant.SearchEndpoint.TrimEnd('/')}/{tenant.SearchIndexAlias}/{action}";
        try
        {
            using var response = await http.PostAsJsonAsync(url, body, cancellation);
            var text = await response.Content.ReadAsStringAsync(cancellation);
            if (!response.IsSuccessStatusCode)
                throw new SearchUnavailableException($"Elasticsearch HTTP {(int)response.StatusCode}: {text}");
            return JsonNode.Parse(text) ?? throw new SearchUnavailableException("Elasticsearch returned an empty answer.");
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException ||
                                   (ex is OperationCanceledException && !cancellation.IsCancellationRequested))
        {
            throw new SearchUnavailableException("Elasticsearch could not be reached or did not answer in time.", ex);
        }
    }
}
