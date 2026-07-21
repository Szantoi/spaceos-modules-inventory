using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using FluentAssertions;
using Xunit;

namespace SpaceOS.Modules.Inventory.Tests.Api;

/// <summary>
/// WORLDS-INV-OFFCUT-ROUTEFIX regression coverage.
///
/// Builds the REAL <see cref="Program"/> route table (i.e. every MapXxxEndpoints() call as
/// registered in Program.cs — the exact composition that used to throw
/// AmbiguousMatchException at request time for GET /api/inventory/offcuts, because both
/// InventoryEndpoints and OffcutEndpoints mapped it). Auth is swapped for a deterministic
/// test scheme; the DB is in-memory (via <see cref="InventoryWebFactory"/>) — no Testcontainers,
/// no Docker dependency.
/// </summary>
public class OffcutRouteRegistrationTests : IClassFixture<AuthenticatedInventoryWebFactory>
{
    private readonly AuthenticatedInventoryWebFactory _factory;
    private readonly HttpClient _client;

    public OffcutRouteRegistrationTests(AuthenticatedInventoryWebFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
    }

    // ── Route-table uniqueness (the actual bug: two GET mappings for the same path) ─────────

    [Fact]
    public void RouteTable_HasExactlyOneGetEndpoint_ForApiInventoryOffcuts()
    {
        var dataSources = _factory.Services.GetRequiredService<IEnumerable<EndpointDataSource>>();

        var offcutsGetEndpoints = dataSources
            .SelectMany(ds => ds.Endpoints)
            .OfType<RouteEndpoint>()
            .Where(e => Normalize(e.RoutePattern.RawText) == "api/inventory/offcuts")
            .Where(e => e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains("GET") == true)
            .ToList();

        offcutsGetEndpoints.Should().HaveCount(1,
            "exactly one endpoint must own GET /api/inventory/offcuts — the historic bug was " +
            "InventoryEndpoints.GetOffcuts and OffcutEndpoints.GetOffcutList both mapping it, " +
            "which threw AmbiguousMatchException at request time");
    }

    private static string Normalize(string? rawText) => (rawText ?? string.Empty).Trim('/');

    // ── No more AmbiguousMatchException (500) — both slash forms resolve, no redirect ───────

    [Fact]
    public async Task GetOffcuts_NoTrailingSlash_Returns200_NotAmbiguous()
    {
        var response = await _client.GetAsync("/api/inventory/offcuts");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task GetOffcuts_TrailingSlash_Returns200_SameEndpoint_NoRedirect()
    {
        var response = await _client.GetAsync("/api/inventory/offcuts/");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        ((int)response.StatusCode).Should().BeLessThan(300, "there must be no redirect between the two trailing-slash forms");
    }

    // ── Canonical paginated contract ────────────────────────────────────────────────────────

    [Fact]
    public async Task GetOffcuts_Paginated_ReturnsPagedShape()
    {
        var response = await _client.GetAsync("/api/inventory/offcuts?page=1&pageSize=10");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        doc.RootElement.ValueKind.Should().Be(JsonValueKind.Object, "the canonical shape is a paged object, not a bare array");
        doc.RootElement.TryGetProperty("total", out _).Should().BeTrue();
        doc.RootElement.TryGetProperty("page", out _).Should().BeTrue();
        doc.RootElement.TryGetProperty("pageSize", out _).Should().BeTrue();
        doc.RootElement.TryGetProperty("offcuts", out _).Should().BeTrue();
    }

    [Fact]
    public async Task GetOffcuts_NoQueryAtAll_DefaultsToPaginated200()
    {
        var response = await _client.GetAsync("/api/inventory/offcuts");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        doc.RootElement.ValueKind.Should().Be(JsonValueKind.Object);
    }

    // ── Legacy compatibility branch (materialType → flat array, see OffcutEndpoints.cs) ────

    [Fact]
    public async Task GetOffcuts_LegacyMaterialTypeParam_ReturnsFlatArray()
    {
        // Mirrors SpaceOS.Modules.Cutting.Infrastructure.Adapters.InventoryProviderHttpAdapter
        // .GetOffcutsAsync, an active production HTTP consumer of this exact route+param.
        var response = await _client.GetAsync("/api/inventory/offcuts?materialType=MDF%2018mm");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        doc.RootElement.ValueKind.Should().Be(JsonValueKind.Array, "the legacy contract is a bare OffcutResponse[] array");
    }

    // ── Controlled 400s for invalid filter/page values (never a silent ignore or 500) ───────

    [Fact]
    public async Task GetOffcuts_UnknownStatus_Returns400()
    {
        var response = await _client.GetAsync("/api/inventory/offcuts?status=NotARealStatus");
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task GetOffcuts_ZeroPage_Returns400()
    {
        var response = await _client.GetAsync("/api/inventory/offcuts?page=0");
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task GetOffcuts_NegativePage_Returns400()
    {
        var response = await _client.GetAsync("/api/inventory/offcuts?page=-1");
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task GetOffcuts_ZeroPageSize_Returns400()
    {
        var response = await _client.GetAsync("/api/inventory/offcuts?pageSize=0");
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task GetOffcuts_TooLargePageSize_Returns400()
    {
        var response = await _client.GetAsync("/api/inventory/offcuts?pageSize=101");
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task GetOffcuts_NegativeMinVolume_Returns400()
    {
        var response = await _client.GetAsync("/api/inventory/offcuts?minVolumeM3=-1");
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task GetOffcuts_NonNumericPage_Returns400()
    {
        var response = await _client.GetAsync("/api/inventory/offcuts?page=abc");
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    // ── Unknown id → 404 (real handler, real in-memory DB, empty) ───────────────────────────

    [Fact]
    public async Task GetOffcutDetail_UnknownId_Returns404()
    {
        var response = await _client.GetAsync($"/api/inventory/offcuts/{Guid.NewGuid()}");
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}

/// <summary>
/// Swaps the real JwtBearer authentication (configured in Program.cs) for a deterministic
/// test scheme, while keeping every other Program.cs registration — including both
/// MapInventoryEndpoints() and MapOffcutEndpoints() — exactly as production wires them.
/// This is what actually exercises the route-collision bug end to end.
/// </summary>
public sealed class AuthenticatedInventoryWebFactory : InventoryWebFactory
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);

        builder.ConfigureServices(services =>
        {
            services.AddAuthentication("Test")
                .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>("Test", _ => { });

            services.PostConfigure<Microsoft.AspNetCore.Authentication.AuthenticationOptions>(options =>
            {
                options.DefaultScheme = "Test";
                options.DefaultAuthenticateScheme = "Test";
                options.DefaultChallengeScheme = "Test";
            });
        });
    }
}
