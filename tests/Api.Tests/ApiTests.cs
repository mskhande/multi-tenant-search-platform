using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Core.Rules;
using Core.Search;
using Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Api.Tests;

/// <summary>
/// The real API over HTTP, with SQL and Elasticsearch replaced by stand-ins. Proves status codes, token
/// checks and that the access filter is always sent. It does NOT prove document counts: that needs the
/// planted data in a real Elasticsearch (search.http now, the leak test suite next).
/// </summary>
public sealed class ApiTests : IDisposable
{
    private const string Key = "test-signing-key-with-at-least-32-characters";
    private const long Buyer = 10000000003, Inactive = 10000000008;

    private readonly FakeCallers _callers = new();
    private readonly FakeSearch _search = new();
    private readonly WebApplicationFactory<Program> _app;
    private readonly HttpClient _http;

    public ApiTests()
    {
        _app = App("Development");
        _http = _app.CreateClient();
    }

    private WebApplicationFactory<Program> App(string environment) => new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
    {
        b.UseEnvironment(environment);
        b.UseSetting("API_JWT_KEY", Key);
        b.UseSetting("REDIS_PASSWORD", "unused");
        b.ConfigureTestServices(s =>
        {
            s.Replace(ServiceDescriptor.Singleton<ICallerAccess>(_callers));
            s.Replace(ServiceDescriptor.Singleton<IDocumentSearchClient>(_search));
        });
    });

    public void Dispose() => _app.Dispose();

    private static HttpRequestMessage Post(string path, string json, string? token = null) =>
        With(new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(json, Encoding.UTF8, "application/json") }, token);

    private static HttpRequestMessage Open(long documentId, string? token) => With(new(HttpMethod.Get, $"/api/documents/{documentId}/access"), token);

    private static HttpRequestMessage With(HttpRequestMessage request, string? token)
    {
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return request;
    }

    private static string Token(long user = Buyer) => new Tokens(Key).Create(user);

    private async Task<HttpStatusCode> Status(HttpRequestMessage request) => (await _http.SendAsync(request)).StatusCode;

    [Fact]
    public async Task Bad_tokens_get_401_and_nothing_is_looked_up()
    {
        var tokens = new Tokens(Key);
        var soon = DateTime.UtcNow.AddMinutes(5);
        string?[] bad =
        [
            null, "rubbish",
            new Tokens("another-signing-key-with-32-characters!!").Create(Buyer),   // wrong signature
            tokens.Create(1, Buyer, DateTime.UtcNow.AddMinutes(-5)),                // expired
            tokens.Create(2, Buyer, soon),                                          // tenant 2, user of tenant 1
            tokens.Create(0, 3, soon),                                              // no tenant in the user ID
        ];
        foreach (var token in bad)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, await Status(Post("/api/search", "{}", token)));
            Assert.Equal(HttpStatusCode.Unauthorized, await Status(Open(1, token)));
        }
        Assert.Empty(_callers.Asked);
        Assert.Empty(_search.Bodies);
    }

    [Fact]
    public async Task Inactive_user_with_a_valid_token_gets_401()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, await Status(Post("/api/search", "{}", Token(Inactive))));
        Assert.Equal(HttpStatusCode.Unauthorized, await Status(Open(1, Token(Inactive))));
        Assert.Empty(_search.Bodies);
    }

    [Theory]
    [InlineData("""{"tenantId":2}""")]                    // the tenant only ever comes from the token
    [InlineData("""{"skipAccess":true}""")]
    [InlineData("""{"supplierId":[31]}""")]               // misspelled filter
    [InlineData("""{"docTypeIds":[]}""")]
    [InlineData("""{"docTypeIds":["PO"]}""")]
    [InlineData("""{"pageSize":101}""")]
    [InlineData("""{"createdFrom":"yesterday"}""")]
    [InlineData("null")]
    [InlineData("not json")]
    public async Task Unknown_or_invalid_input_gets_400_and_is_never_searched(string json)
    {
        Assert.Equal(HttpStatusCode.BadRequest, await Status(Post("/api/search", json, Token())));
        Assert.Empty(_search.Bodies);
    }

    [Fact]
    public async Task Search_sends_the_access_filter_to_the_callers_tenant_and_shapes_the_answer()
    {
        var response = await _http.SendAsync(Post("/api/search", """{"text":"laptop","docTypeIds":[2]}""", Token()));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var (tenant, body) = Assert.Single(_search.Bodies);
        Assert.Equal("acme", tenant.SearchIndexAlias);
        Assert.Equal(SearchQueryBuilder.AccessFilter(FakeCallers.Access).ToJsonString(), body["query"]!["bool"]!["filter"]![0]!.ToJsonString());
        Assert.Equal([Buyer], _callers.Asked);

        var json = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        Assert.Equal(55, json["total"]!.GetValue<int>());
        Assert.Equal("PO-2026-900001", (string?)json["items"]![0]!["code"]);
        Assert.Equal(1000.5m, (decimal?)json["items"]![0]!["totalAmount"]);

        var types = json["documentTypes"]!.AsArray();
        Assert.Equal("""{"docTypeId":2,"key":"purchaseOrder","name":"Purchase Order","count":55,"available":true}""", types[0]!.ToJsonString());
        Assert.Equal("""{"docTypeId":3,"key":"goodsReceipt","name":"Goods Receipt","count":0,"available":true}""", types[1]!.ToJsonString());
        Assert.Equal("""{"docTypeId":4,"key":"invoice","name":"Invoice","count":null,"available":false}""", types[2]!.ToJsonString());
    }

    [Theory]
    [InlineData(1, HttpStatusCode.OK)]
    [InlineData(0, HttpStatusCode.Forbidden)]      // hidden and not existing look the same
    public async Task Document_open_check(long found, HttpStatusCode expected)
    {
        _search.Count = found;
        Assert.Equal(expected, await Status(Open(42, Token())));
        Assert.Equal(SearchQueryBuilder.CanOpen(42, FakeCallers.Access).ToJsonString(), Assert.Single(_search.Bodies).Body.ToJsonString());
    }

    [Fact]
    public async Task Elasticsearch_down_gives_503_without_details()
    {
        _search.Error = new SearchUnavailableException("secret-host:9200 refused");
        foreach (var request in new[] { Post("/api/search", "{}", Token()), Open(42, Token()) })
        {
            var response = await _http.SendAsync(request);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.DoesNotContain("secret-host", await response.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task Dev_login_gives_a_working_identity_only_token()
    {
        var response = await _http.SendAsync(Post("/dev/login", """{"email":"buyer@acme.test"}"""));
        var token = (string)JsonNode.Parse(await response.Content.ReadAsStringAsync())!["token"]!;

        Assert.Equal(HttpStatusCode.OK, await Status(Post("/api/search", "{}", token)));
        var claims = new Microsoft.IdentityModel.JsonWebTokens.JsonWebToken(token).Claims.Select(c => c.Type).Order();
        Assert.Equal(["aud", "exp", "globalUserId", "iss", "tenantId"], claims);
        Assert.Equal(HttpStatusCode.Unauthorized, await Status(Post("/dev/login", """{"email":"nobody@acme.test"}""")));
    }

    [Fact]
    public async Task Dev_login_does_not_exist_outside_Development()
    {
        using var production = App("Production");
        var response = await production.CreateClient().SendAsync(Post("/dev/login", """{"email":"buyer@acme.test"}"""));
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public void Short_signing_key_is_refused() => Assert.Throws<InvalidOperationException>(() => new Tokens("short"));

    private sealed class FakeCallers : ICallerAccess
    {
        public static readonly AccessResult[] Access =
        [
            new(2, new JsonObject { ["term"] = new JsonObject { ["document.creatorId"] = Buyer } }, "rule", 21, false),
            new(3, AccessCompiler.MatchNone(), "no rule", null, false),
            new(4, AccessCompiler.MatchNone(), "blocked", null, true),
        ];

        public List<long> Asked { get; } = [];

        public Task<CallerContext?> FindAsync(long globalUserId)
        {
            Asked.Add(globalUserId);
            return Task.FromResult(globalUserId != Buyer ? null : new CallerContext(
                new Tenant { TenantId = 1, SearchIndexAlias = "acme", SearchEndpoint = "http://unused" }, Access,
                [new(2, "purchaseOrder", "Purchase Order"), new(3, "goodsReceipt", "Goods Receipt"), new(4, "invoice", "Invoice")],
                [new("allText", 1)]));
        }

        public Task<long?> FindLoginAsync(string email) => Task.FromResult<long?>(email == "buyer@acme.test" ? Buyer : null);
    }

    private sealed class FakeSearch : IDocumentSearchClient
    {
        public List<(Tenant Tenant, JsonObject Body)> Bodies { get; } = [];
        public long Count { get; set; } = 1;
        public Exception? Error { get; set; }

        public Task<JsonNode> SearchAsync(Tenant tenant, JsonObject body, CancellationToken cancellation)
        {
            if (Error is not null) throw Error;
            Bodies.Add((tenant, body));
            return Task.FromResult(JsonNode.Parse("""
                {"hits":{"total":{"value":55,"relation":"eq"},"hits":[{"_source":{"document":{
                  "documentId":1,"documentCode":"PO-2026-900001","documentName":"ZZ-P01-001","docTypeId":2,"statusId":5,"statusName":"Sent to Supplier",
                  "supplier":{"id":31,"name":"ZZ Test Supplier"},"creatorId":10000000001,"currency":"USD","totalAmount":1000.5,"createdOn":"2026-06-01T00:00:00Z"}}}]},
                 "aggregations":{"types":{"buckets":[{"key":2,"doc_count":55}]}}}
                """)!);
        }

        public Task<long> CountAsync(Tenant tenant, JsonObject body, CancellationToken cancellation)
        {
            if (Error is not null) throw Error;
            Bodies.Add((tenant, body));
            return Task.FromResult(Count);
        }
    }
}
