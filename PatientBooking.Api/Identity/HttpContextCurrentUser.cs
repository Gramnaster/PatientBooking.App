using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using PatientBooking.Api.Application.Abstractions.Identity;
using PatientBooking.Api.Common.Models.Config;

namespace PatientBooking.Api.Identity;

[SuppressMessage("Performance", "CA1812", Justification = "Activated by DI via AddScoped<ICurrentUser, HttpContextCurrentUser>.")]
internal sealed class HttpContextCurrentUser(
    IHttpContextAccessor httpContextAccessor,
    IOptions<AppUrlSettings> appUrlSettings,
    IHostEnvironment environment
) : ICurrentUser
{
    public string UserId =>
        Principal?.FindFirst(JwtRegisteredClaimNames.Sub)?.Value ?? Principal?.FindFirst(
            ClaimTypes.NameIdentifier
        )?.Value ?? string.Empty;

    public string? IpAddress => httpContextAccessor.HttpContext?.Connection.RemoteIpAddress?.ToString();

    // The configured public URL avoids trusting the Host header; only Development falls back to the request.
    public string Origin
    {
        get
        {
            var configured = appUrlSettings.Value.PublicBaseUrl.Trim();
            if (configured.Length > 0)
            {
                return configured.TrimEnd('/');
            }

            // Unreachable outside Development once startup validation passes.
            return environment.IsDevelopment()
                ? RequestOrigin()
                : throw new InvalidOperationException("App:PublicBaseUrl is not configured.");
        }
    }

    private string RequestOrigin()
    {
        var request = httpContextAccessor.HttpContext?.Request ??
            throw new InvalidOperationException("Origin requires an active HTTP request.");
        return $"{request.Scheme}://{request.Host}";
    }

    private ClaimsPrincipal? Principal => httpContextAccessor.HttpContext?.User;
}
