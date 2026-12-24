using System.Security.Claims;
using System.Text.Json.Serialization;
using Api;
using Core.Rules;
using Core.Search;
using Infrastructure;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics;

// dotnet run --project src/Api        http://localhost:5080, examples in src/Api/search.http

var builder = WebApplication.CreateBuilder(args);

var tokens = new Tokens(builder.Configuration["API_JWT_KEY"] ?? DbConnections.Setting("API_JWT_KEY"));
builder.Services.AddSingleton(tokens);
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(tokens.Configure);
builder.Services.AddAuthorization();
builder.Services.AddProblemDetails();

// An unknown field is an error (400), never silently ignored: a misspelled filter must not return more.
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow);
builder.Services.Configure<RouteHandlerOptions>(o => o.ThrowOnBadRequest = false);

builder.Services.AddSingleton<ITreePaths, MemoryTreePaths>();
builder.Services.AddSingleton(_ => MappingFields.FromFile(Path.Combine(DbConnections.RepoRoot, "es", "tenant-template", "index_v1.json")));
var redisPassword = builder.Configuration["REDIS_PASSWORD"] ?? DbConnections.Setting("REDIS_PASSWORD");
builder.Services.AddSingleton<ICacheStore>(_ => new RedisStore("127.0.0.1:6379", redisPassword));
builder.Services.AddSingleton<ITenantCache, TenantCache>();
builder.Services.AddSingleton<AccessService>();
builder.Services.AddSingleton<ICallerAccess, CallerAccess>();
builder.Services.AddHttpClient<IDocumentSearchClient, DocumentSearchClient>(c => c.Timeout = TimeSpan.FromSeconds(10));

var app = builder.Build();

// Details go to the log only. An error is never answered with results.
app.UseExceptionHandler(new ExceptionHandlerOptions
{
    StatusCodeSelector = ex => ex is SearchUnavailableException
        ? StatusCodes.Status503ServiceUnavailable
        : StatusCodes.Status500InternalServerError
});
app.UseStatusCodePages();
app.UseAuthentication();
app.UseAuthorization();

var api = app.MapGroup("/api").RequireAuthorization();

api.MapPost("/search", async (SearchRequest request, ClaimsPrincipal user, ICallerAccess callers, IDocumentSearchClient search, CancellationToken cancellation) =>
{
    var errors = request.Validate();
    if (errors.Count > 0) return Results.ValidationProblem(errors.ToDictionary());

    if (await callers.FindAsync(Tokens.UserIdOf(user)!.Value) is not { } caller)
        return Results.Unauthorized();

    var answer = await search.SearchAsync(caller.Tenant, SearchQueryBuilder.Search(request, caller.Access, caller.Boosts), cancellation);
    return Results.Ok(SearchResponse.From(answer, request, caller));
});

// 200 or 403. A document that does not exist also gives 403, so IDs cannot be probed.
api.MapGet("/documents/{documentId:long}/access", async (long documentId, ClaimsPrincipal user, ICallerAccess callers, IDocumentSearchClient search, CancellationToken cancellation) =>
{
    if (await callers.FindAsync(Tokens.UserIdOf(user)!.Value) is not { } caller)
        return Results.Unauthorized();

    var found = await search.CountAsync(caller.Tenant, SearchQueryBuilder.CanOpen(documentId, caller.Access), cancellation);
    return found == 1 ? Results.Ok(new { documentId, allowed = true }) : Results.StatusCode(StatusCodes.Status403Forbidden);
});

// Development only: a token for ONE existing active user, no password. Not mapped in any other environment.
if (app.Environment.IsDevelopment())
{
    app.MapPost("/dev/login", async (DevLogin login, ICallerAccess callers) =>
        await callers.FindLoginAsync(login.Email) is long globalUserId
            ? Results.Ok(new { token = tokens.Create(globalUserId), globalUserId, expiresInSeconds = (int)Tokens.Lifetime.TotalSeconds })
            : Results.Unauthorized());
}

app.Run();

public sealed record DevLogin(string Email);

public partial class Program;
