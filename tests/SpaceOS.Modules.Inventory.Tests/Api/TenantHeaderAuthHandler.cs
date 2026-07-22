using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace SpaceOS.Modules.Inventory.Tests.Api;

/// <summary>
/// Test-only auth handler for WORLDS-INV-READ-API tenant-isolation integration tests: unlike
/// <see cref="TestAuthHandler"/> (random "tid" per request, fine for mocked-mediator tests),
/// this reads the tenant id from an "X-Test-Tenant" header so a single test can act as two
/// different, caller-controlled tenants against the SAME real repository/DB.
/// </summary>
public class TenantHeaderAuthHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    public const string TenantHeader = "X-Test-Tenant";

    public TenantHeaderAuthHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : base(options, logger, encoder) { }

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(TenantHeader, out var tenantValues) || tenantValues.Count == 0)
            return Task.FromResult(AuthenticateResult.Fail($"Missing {TenantHeader} header"));

        var claims = new[]
        {
            new Claim(ClaimTypes.Name, "testuser"),
            new Claim("tid", tenantValues.ToString()),
            new Claim(ClaimTypes.Role, "Manufacturer")
        };
        var identity = new ClaimsIdentity(claims, "Test");
        var principal = new ClaimsPrincipal(identity);
        var ticket = new AuthenticationTicket(principal, "Test");
        return Task.FromResult(AuthenticateResult.Success(ticket));
    }
}
