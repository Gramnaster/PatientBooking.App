using System.Buffers.Text;
using Microsoft.AspNetCore.Identity;

namespace PatientBooking.Api.Application.Features.Auth.Passkeys.Common;

// Hand-written on purpose: the source type holds the public key, which must never reach a response.
internal static class PasskeySummaryDtoFactory
{
    public static PasskeySummaryDto From(UserPasskeyInfo passkey) =>
        new()
        {
            CredentialId = Base64Url.EncodeToString(passkey.CredentialId),
            Name = passkey.Name,
            CreatedAt = passkey.CreatedAt,
        };
}
