using System.Buffers.Text;
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using PatientBooking.Api.Infrastructure.Security;
using Xunit;

namespace PatientBooking.Api.Tests;

// Guards data and links written before Phase 2 moved these types into PatientBooking.Api.Infrastructure.
public sealed class InfrastructureCompatibilityTests
{
    [Fact]
    public void Unprotect_CiphertextFromPrePhase2Purpose_ReturnsPlaintext()
    {
        var provider = new EphemeralDataProtectionProvider();
        string legacyCiphertext = provider
            .CreateProtector("PatientBooking.Api.Domain.Security.PersonalDataProtector")
            .Protect("Dela Cruz");

        string? plaintext = new PersonalDataProtector(provider).Unprotect(legacyCiphertext);

        Assert.Equal("Dela Cruz", plaintext);
    }

    [Fact]
    public void Base64Url_TokensEncodedByWebEncoders_RoundTripIdentically()
    {
        for (int length = 0; length <= 64; length++)
        {
            byte[] token = RandomNumberGenerator.GetBytes(length);

            string legacyEncoded = WebEncoders.Base64UrlEncode(token);

            Assert.Equal(legacyEncoded, Base64Url.EncodeToString(token));
            Assert.Equal(token, Base64Url.DecodeFromChars(legacyEncoded));
        }
    }
}
