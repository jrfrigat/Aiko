using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Npgsql;

// The smallest slice of a team host that exercises every uncertain piece at once: a slim ASP.NET host,
// cookie + OIDC authentication, PostgreSQL access through Npgsql, and JSON with reflection disabled.
// The authority is intentionally unreachable: the spike is compiled, not run against a real issuer.
var builder = WebApplication.CreateSlimBuilder(args);
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.TypeInfoResolverChain.Insert(0, SpikeJsonContext.Default));
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie()
    .AddOpenIdConnect(options =>
    {
        options.Authority = "https://issuer.example.invalid";
        options.ClientId = "aiko-team-spike";
        options.ClientSecret = "spike-only";
        options.ResponseType = "code";
        options.UsePkce = true;
        options.SaveTokens = false;
    });
builder.Services.AddAuthorization();

var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/me", (HttpContext context) =>
    new MeDto(context.User.Identity?.Name ?? "anonymous", ["board.read"]));

// Npgsql is referenced so the AOT/trim analyzers see the data provider in the same compilation as the
// authentication handler. The endpoint is never called by the spike itself.
app.MapGet("/db", async () =>
{
    await using var connection = new NpgsqlConnection("Host=localhost;Database=aiko_spike");
    await connection.OpenAsync();
    return connection.State.ToString();
});

app.Run();

/// <summary>The response shape the spike serializes through source-generated metadata.</summary>
public sealed record MeDto(string UserId, IReadOnlyList<string> Capabilities);

[JsonSerializable(typeof(MeDto))]
[JsonSerializable(typeof(string))]
internal sealed partial class SpikeJsonContext : JsonSerializerContext;
