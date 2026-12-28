using System.Security.Cryptography;

namespace PatientBooking.Api.Tests.Infrastructure;

// RFC 6238 (SHA-1, 30 s, 6 digits) over Identity's unformatted Base32 authenticator key.
public static class AuthenticatorTotp
{
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5350:Do Not Use Weak Cryptographic Algorithms", Justification = "Authenticator apps and Identity's TOTP provider mandate HMAC-SHA1 per RFC 6238.")]
    public static string Compute(string base32Key)
    {
        const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        List<byte> key = [];
        int buffer = 0;
        int bits = 0;
        foreach (char c in base32Key.Replace(" ", string.Empty, StringComparison.Ordinal).ToUpperInvariant())
        {
            buffer = (buffer << 5) | Alphabet.IndexOf(c, StringComparison.Ordinal);
            bits += 5;
            if (bits >= 8)
            {
                key.Add((byte)((buffer >> (bits - 8)) & 0xFF));
                bits -= 8;
            }
        }

        long counter = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30;
        byte[] message = new byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(message, counter);
        byte[] hash = HMACSHA1.HashData(key.ToArray(), message);
        int offset = hash[^1] & 0x0F;
        int binary = ((hash[offset] & 0x7F) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset +
            3];
        return (binary % 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
    }
}
