using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Api;
using Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace SecurityTests;

/// <summary>One search answer, only the parts the tests compare.</summary>
public sealed record Found(long Total, IReadOnlyDictionary<int, long?> Counts, IReadOnlyList<(long Id, string Code)> Items);

/// <summary>
/// The real API (started inside the test process) on the real SQL Server and Elasticsearch. Nothing is
/// replaced and nothing is written to SQL Server or Elasticsearch. If either server is off, every test fails: a leak test never skips.
/// </summary>
public class LiveApi : IAsyncLifetime
{
    private const int PageSize = 100;
    private WebApplicationFactory<Program> _app = null!;
    private HttpClient _http = null!;

    public SqlFacts Sql { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        Sql = await ReadFactsAsync();
        _app = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Development");     // for /dev/login
            Configure(b);
        });
        _http = _app.CreateClient();
    }

    protected virtual Task<SqlFacts> ReadFactsAsync() => SqlFacts.ReadAsync();
    protected virtual void Configure(IWebHostBuilder builder) { }

    public Task DisposeAsync()
    {
        _app?.Dispose();
        return Task.CompletedTask;
    }

    /// <summary>A correctly signed token without the login step (to test what happens after login).</summary>
    public virtual string TokenWithoutLogin(long globalUserId) => new Tokens(DbConnections.Setting("API_JWT_KEY")).Create(globalUserId);

    public Task<HttpResponseMessage> LoginAsync(string email) => _http.PostAsJsonAsync("/dev/login", new { email });

    public async Task<string> TokenAsync(string email)
    {
        var response = await LoginAsync(email);
        Assert.True(response.IsSuccessStatusCode, $"{email} could not log in: HTTP {(int)response.StatusCode}");
        return (string)JsonNode.Parse(await response.Content.ReadAsStringAsync())!["token"]!;
    }

    public async Task<HttpStatusCode> OpenAsync(string token, long documentId) =>
        (await SendAsync(HttpMethod.Get, $"/api/documents/{documentId}/access", token)).StatusCode;

    public Task<HttpResponseMessage> SearchRawAsync(string token, JsonObject body) =>
        SendAsync(HttpMethod.Post, "/api/search", token, body);

    public async Task<Found> SearchAsync(string token, JsonObject? body = null)
    {
        var response = await SearchRawAsync(token, body ?? []);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"Search failed: HTTP {(int)response.StatusCode} {text}");

        var json = JsonNode.Parse(text)!;
        return new Found(
            json["total"]!.GetValue<long>(),
            json["documentTypes"]!.AsArray().ToDictionary(t => t!["docTypeId"]!.GetValue<int>(), t => (long?)t!["count"]),
            json["items"]!.AsArray().Select(i => (i!["documentId"]!.GetValue<long>(), (string)i["code"]!)).ToList());
    }

    /// <summary>Every document of a small result, page by page.</summary>
    public async Task<IReadOnlyList<long>> AllIdsAsync(string token, params int[] docTypeIds)
    {
        var ids = new List<long>();
        for (int page = 1; ; page++)
        {
            var body = new JsonObject { ["page"] = page, ["pageSize"] = PageSize };
            if (docTypeIds.Length > 0)
                body["docTypeIds"] = new JsonArray(docTypeIds.Select(t => (JsonNode)t).ToArray());

            var found = await SearchAsync(token, body);
            Assert.True(found.Total <= Expected.Groups.Values.Sum(),
                $"LEAK: this user sees {found.Total:N0} documents, more than all planted documents together.");
            ids.AddRange(found.Items.Select(i => i.Id));
            if (found.Items.Count < PageSize) return ids;
        }
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string token, JsonObject? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) request.Content = JsonContent.Create(body);
        return await _http.SendAsync(request);
    }
}
