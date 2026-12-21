namespace PatientBooking.Api.Application.Features.Auth.Common;

// Raw JWT claim names: JwtBearer runs with MapInboundClaims off, so the token's names are the principal's names.
public static class AuthClaimTypes
{
    public const string Role = "role";
}
