using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace PatientBooking.Api.Application.Features.Auth.Common;

// Only the SHA-256 hex of a refresh token is stored; the raw value goes to the client once.
internal static class RefreshTokenSecrets
{
    public static string GenerateRawToken() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    public static string HashToken(string rawToken) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawToken)));
}
