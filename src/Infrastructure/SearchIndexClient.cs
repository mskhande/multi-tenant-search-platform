using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Core.Search;

namespace Infrastructure;

/// <summary>
/// Index administration and bulk writing for one Elasticsearch cluster (plain REST calls).
/// Not for searching: user searches go only through the query builder, which always adds the
/// access filter.
/// </summary>
public sealed class SearchIndexClient : IDisposable
{
    private const int MaxAttempts = 5;

    private readonly HttpClient _http;

    public SearchIndexClient(string endpoint) =>
        _http = new HttpClient { BaseAddress = new Uri(endpoint), Timeout = TimeSpan.FromMinutes(5) };

    /// <summary>The index behind an alias, or null if the alias does not exist yet.</summary>
    public async Task<string?> FindLiveIndexAsync(string alias)
    {
        var (status, body) = await SendAsync(HttpMethod.Get, $"/_alias/{alias}");
        if (status == HttpStatusCode.NotFound) return null;
        EnsureSuccess(status, body, $"read alias {alias}");

        var indexes = body!.AsObject().Select(p => p.Key).ToArray();
        return indexes.Length == 1
            ? indexes[0]
            : throw new InvalidOperationException($"Alias '{alias}' points to {indexes.Length} indexes ({string.Join(", ", indexes)}), expected 1.");
    }

    public async Task<bool> ExistsAsync(string index) =>
        (await SendAsync(HttpMethod.Head, $"/{index}")).Status == HttpStatusCode.OK;

    public async Task DeleteAsync(string index) => await CallAsync(HttpMethod.Delete, $"/{index}", null, $"delete {index}");

    public async Task CreateAsync(string index, JsonNode settingsAndMappings) =>
        await CallAsync(HttpMethod.Put, $"/{index}", settingsAndMappings, $"create {index}");

    public async Task SetRefreshIntervalAsync(string index, string interval) =>
        await CallAsync(HttpMethod.Put, $"/{index}/_settings",
            new JsonObject { ["index"] = new JsonObject { ["refresh_interval"] = interval } }, $"set refresh interval of {index}");

    public async Task RefreshAsync(string index) => await CallAsync(HttpMethod.Post, $"/{index}/_refresh", null, $"refresh {index}");

    /// <summary>
    /// Writes a batch. Each document carries its SQL RowVersion as external version, so older data
    /// never overwrites newer data. 409 = the same or a newer version is already there: fine.
    /// 429 / 503 / connection lost = busy: wait and send again. Anything else stops the load.
    /// </summary>
    public async Task BulkIndexAsync(string index, IReadOnlyCollection<SearchDoc> docs)
    {
        var payload = new StringBuilder();
        foreach (var doc in docs)
        {
            payload.Append($$$"""{"index":{"_id":"{{{doc.DocumentId}}}","version":{{{doc.Version}}},"version_type":"external"}}""").Append('\n');
            payload.Append(doc.ToJson()).Append('\n');
        }
        var bytes = Encoding.UTF8.GetBytes(payload.ToString());

        for (int attempt = 1; ; attempt++)
        {
            string problem;
            try
            {
                var (status, body) = await SendAsync(HttpMethod.Post,
                    $"/{index}/_bulk?filter_path=errors,items.*._id,items.*.status,items.*.error", bytes, "application/x-ndjson");

                if (status is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
                    problem = $"HTTP {(int)status}";
                else
                {
                    EnsureSuccess(status, body, $"bulk write to {index}");
                    if (!CheckItems(body!)) return;
                    problem = "some documents were refused (busy)";
                }
            }
            catch (HttpRequestException ex)
            {
                problem = ex.Message;
            }

            if (attempt == MaxAttempts)
                throw new InvalidOperationException($"Bulk write to {index} failed after {MaxAttempts} attempts: {problem}");
            await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, attempt)));   // 2, 4, 8, 16 s
        }
    }

    /// <summary>Returns true if the batch must be sent again. Throws on a rejected document.</summary>
    private static bool CheckItems(JsonNode body)
    {
        if (!body["errors"]!.GetValue<bool>()) return false;

        bool busy = false;
        foreach (var item in body["items"]!.AsArray())
        {
            var result = item!["index"]!;
            int status = result["status"]!.GetValue<int>();
            if (status is < 300 or 409) continue;
            if (status == 429) { busy = true; continue; }
            throw new InvalidOperationException($"Document {result["_id"]} rejected (status {status}): {result["error"]?.ToJsonString()}");
        }
        return busy;
    }

    /// <summary>Documents per DocTypeId.</summary>
    public async Task<Dictionary<int, long>> CountPerTypeAsync(string index)
    {
        var query = JsonNode.Parse($$"""{"size":0,"aggs":{"types":{"terms":{"field":"{{SearchFields.DocTypeId}}","size":1000} } } }""")!;
        var body = await CallAsync(HttpMethod.Post, $"/{index}/_search", query, $"count documents in {index}");
        return body!["aggregations"]!["types"]!["buckets"]!.AsArray()
            .ToDictionary(b => b!["key"]!.GetValue<int>(), b => b!["doc_count"]!.GetValue<long>());
    }

    /// <summary>
    /// Dev / proof only (SearchLoader "access"): counts what an access filter lets through.
    /// The filter is always placed in bool.filter, exactly as the search API will do it.
    /// </summary>
    public async Task<long> CountWithAccessFilterAsync(string alias, JsonObject accessFilter)
    {
        var query = new JsonObject
        {
            ["query"] = new JsonObject { ["bool"] = new JsonObject { ["filter"] = new JsonArray(accessFilter.DeepClone()) } }
        };
        var body = await CallAsync(HttpMethod.Post, $"/{alias}/_count", query, $"count documents in {alias}");
        return body!["count"]!.GetValue<long>();
    }

    public async Task<long> SizeInBytesAsync(string index)
    {
        var body = await CallAsync(HttpMethod.Get, $"/{index}/_stats/store", null, $"read size of {index}");
        return body!["_all"]!["primaries"]!["store"]!["size_in_bytes"]!.GetValue<long>();
    }

    /// <summary>
    /// Points the tenant's alias and its per-type aliases to the new index in ONE atomic call:
    /// searches see either the old index or the new one, never a mix.
    /// </summary>
    public async Task SwitchAliasesAsync(string tenantAlias, string newIndex, string? oldIndex, IEnumerable<ISearchDocSource> sources)
    {
        var actions = new JsonArray();
        void Move(string alias, JsonObject? filter)
        {
            if (oldIndex is not null)
                actions.Add(new JsonObject { ["remove"] = new JsonObject { ["index"] = oldIndex, ["alias"] = alias, ["must_exist"] = false } });
            var add = new JsonObject { ["index"] = newIndex, ["alias"] = alias };
            if (filter is not null) add["filter"] = filter;
            actions.Add(new JsonObject { ["add"] = add });
        }

        Move(tenantAlias, null);
        foreach (var source in sources)
            Move(SearchNames.DocTypeAlias(tenantAlias, source.Key),
                 new JsonObject { ["term"] = new JsonObject { [SearchFields.DocTypeId] = source.DocTypeId } });

        await CallAsync(HttpMethod.Post, "/_aliases", new JsonObject { ["actions"] = actions }, $"switch aliases to {newIndex}");
    }

    public void Dispose() => _http.Dispose();

    // ---------------------------------------------------------------- HTTP

    private async Task<JsonNode?> CallAsync(HttpMethod method, string path, JsonNode? json, string action)
    {
        var bytes = json is null ? null : Encoding.UTF8.GetBytes(json.ToJsonString());
        var (status, body) = await SendAsync(method, path, bytes);
        EnsureSuccess(status, body, action);
        return body;
    }

    private async Task<(HttpStatusCode Status, JsonNode? Body)> SendAsync(
        HttpMethod method, string path, byte[]? content = null, string contentType = "application/json")
    {
        using var request = new HttpRequestMessage(method, path);
        if (content is not null)
        {
            request.Content = new ByteArrayContent(content);
            request.Content.Headers.ContentType = new(contentType);
        }
        using var response = await _http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.StartsWith('{') ? JsonNode.Parse(text) : null);
    }

    private static void EnsureSuccess(HttpStatusCode status, JsonNode? body, string action)
    {
        if ((int)status is < 200 or > 299)
            throw new InvalidOperationException($"Elasticsearch could not {action} (HTTP {(int)status}): {body?["error"]?.ToJsonString()}");
    }
}
