using System.Diagnostics.CodeAnalysis;
using Google.Apis.Auth;
using Microsoft.Extensions.Options;
using PatientBooking.Api.Application.Abstractions.Identity;
using PatientBooking.Api.Common.Models.Config;

namespace PatientBooking.Api.Infrastructure.Identity;

[SuppressMessage("Performance", "CA1812", Justification = "Activated by DI via InfrastructureModule.AddInfrastructure.")]
internal sealed class GoogleTokenValidator(IOptions<GoogleAuthSettings> googleAuthOptions) : IGoogleTokenValidator
{
    public async Task<GoogleIdentity?> ValidateAsync(string idToken)
    {
        GoogleJsonWebSignature.Payload payload;
        try
        {
            GoogleJsonWebSignature.ValidationSettings validationSettings = new()
            {
                Audience = [googleAuthOptions.Value.ClientId],
            };
            payload = await GoogleJsonWebSignature.ValidateAsync(idToken, validationSettings);
        }
        catch (InvalidJwtException)
        {
            return null;
        }

        return new GoogleIdentity(
            payload.Subject,
            payload.Email,
            payload.EmailVerified,
            payload.GivenName,
            payload.FamilyName,
            payload.HostedDomain
        );
    }
}
