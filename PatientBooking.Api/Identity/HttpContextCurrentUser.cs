using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;
using Microsoft.IdentityModel.JsonWebTokens;
using PatientBooking.Api.Application.Abstractions.Identity;

namespace PatientBooking.Api.Identity;

[SuppressMessage("Performance", "CA1812", Justification = "Activated by DI via AddScoped<ICurrentUser, HttpContextCurrentUser>.")]
internal sealed class HttpContextCurrentUser(IHttpContextAccessor httpContextAccessor) : ICurrentUser
{
    public string UserId =>
        Principal?.FindFirst(JwtRegisteredClaimNames.Sub)?.Value ?? Principal?.FindFirst(
            ClaimTypes.NameIdentifier
        )?.Value ?? string.Empty;

    public string? IpAddress => httpContextAccessor.HttpContext?.Connection.RemoteIpAddress?.ToString();

    // Host comes from the request (Traefik-forwarded scheme). A configured public URL would remove host-header trust.
    public string Origin
    {
        get
        {
            var request = httpContextAccessor.HttpContext?.Request ??
                throw new InvalidOperationException("Origin requires an active HTTP request.");
            return $"{request.Scheme}://{request.Host}";
        }
    }

    private ClaimsPrincipal? Principal => httpContextAccessor.HttpContext?.User;
}
