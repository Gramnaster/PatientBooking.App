using System.Buffers.Binary;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PatientBooking.Api.Tests.Infrastructure;

// Software WebAuthn authenticator for tests: ES256 over P-256 with "none" attestation, no browser or hardware. It emits
// the same JSON that PublicKeyCredential.toJSON() produces, so the API verifies genuine, signed ceremonies end to end.
public sealed class SyntheticAuthenticator : IDisposable
{
    private const byte UserPresentFlag = 0x01;
    private const byte UserVerifiedFlag = 0x04;
    private const byte AttestedCredentialDataFlag = 0x40;
    private const int CoseKeyTypeEc2 = 2;
    private const int CoseAlgorithmEs256 = -7;
    private const int CoseCurveP256 = 1;

    private static readonly string[] InternalTransport = ["internal"];

    private readonly ECDsa signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly byte[] credentialId = RandomNumberGenerator.GetBytes(32);
    private readonly byte[] rpIdHash;
    private readonly string origin;
    private byte[] userHandle = [];
    private uint signCount;

    public SyntheticAuthenticator(Uri relyingPartyUri)
    {
        ArgumentNullException.ThrowIfNull(relyingPartyUri);

        origin = relyingPartyUri.GetLeftPart(UriPartial.Authority);
        rpIdHash = SHA256.HashData(Encoding.UTF8.GetBytes(relyingPartyUri.Host));
    }

    // Base64url text, as the API lists and routes it.
    public string CredentialId => Base64Url.EncodeToString(credentialId);

    // Answers navigator.credentials.create for the creation options JSON the API returned.
    public string CreateRegistrationCredential(string creationOptionsJson, CeremonyTweaks? tweaks = null)
    {
        tweaks ??= CeremonyTweaks.None;
        using JsonDocument options = JsonDocument.Parse(creationOptionsJson);
        string challenge = options.RootElement.GetProperty("challenge").GetString()!;
        userHandle = Base64Url.DecodeFromChars(options.RootElement.GetProperty("user").GetProperty("id").GetString()!);

        byte[] clientData = BuildClientData("webauthn.create", challenge, tweaks);
        byte[] authenticatorData = BuildAuthenticatorData(tweaks, withCredential: true);
        byte[] attestationObject = new CborWriter()
            .Map(3)
            .Text("fmt")
            .Text("none")
            .Text("attStmt")
            .Map(0)
            .Text("authData")
            .Bytes(authenticatorData)
            .ToArray();

        return JsonSerializer.Serialize(new
        {
            id = CredentialId,
            rawId = CredentialId,
            type = "public-key",
            authenticatorAttachment = "platform",
            clientExtensionResults = new { },
            response = new
            {
                clientDataJSON = Base64Url.EncodeToString(clientData),
                attestationObject = Base64Url.EncodeToString(attestationObject),
                transports = InternalTransport,
            },
        });
    }

    // Answers navigator.credentials.get for the request options JSON the API returned (a usernameless, discoverable sign-in).
    public string CreateAssertionCredential(string requestOptionsJson, CeremonyTweaks? tweaks = null)
    {
        tweaks ??= CeremonyTweaks.None;
        using JsonDocument options = JsonDocument.Parse(requestOptionsJson);
        string challenge = options.RootElement.GetProperty("challenge").GetString()!;

        byte[] clientData = BuildClientData("webauthn.get", challenge, tweaks);
        signCount++;
        byte[] authenticatorData = BuildAuthenticatorData(tweaks, withCredential: false);
        byte[] signedData = [.. authenticatorData, .. SHA256.HashData(clientData)];

        using ECDsa wrongKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        ECDsa signer = tweaks.WrongSignature ? wrongKey : signingKey;
        byte[] signature = signer.SignData(signedData, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);

        return JsonSerializer.Serialize(new
        {
            id = CredentialId,
            rawId = CredentialId,
            type = "public-key",
            authenticatorAttachment = "platform",
            clientExtensionResults = new { },
            response = new
            {
                clientDataJSON = Base64Url.EncodeToString(clientData),
                authenticatorData = Base64Url.EncodeToString(authenticatorData),
                signature = Base64Url.EncodeToString(signature),
                userHandle = Base64Url.EncodeToString(userHandle),
            },
        });
    }

    public void Dispose() => signingKey.Dispose();

    private byte[] BuildClientData(string type, string challenge, CeremonyTweaks tweaks) =>
        JsonSerializer.SerializeToUtf8Bytes(new
        {
            type,
            challenge,
            origin = tweaks.Origin ?? origin,
            crossOrigin = false,
        });

    // rpIdHash | flags | signCount, then for registration: AAGUID | credentialId length | credentialId | COSE key.
    private byte[] BuildAuthenticatorData(CeremonyTweaks tweaks, bool withCredential)
    {
        byte flags = UserPresentFlag;
        if (tweaks.UserVerified)
        {
            flags |= UserVerifiedFlag;
        }

        if (withCredential)
        {
            flags |= AttestedCredentialDataFlag;
        }

        byte[] counter = new byte[sizeof(uint)];
        BinaryPrimitives.WriteUInt32BigEndian(counter, signCount);
        byte[] hash = tweaks.WrongRpIdHash ? SHA256.HashData(Encoding.UTF8.GetBytes("evil.test")) : rpIdHash;
        byte[] data = [.. hash, flags, .. counter];
        if (!withCredential)
        {
            return data;
        }

        byte[] credentialIdLength = new byte[sizeof(ushort)];
        BinaryPrimitives.WriteUInt16BigEndian(credentialIdLength, (ushort)credentialId.Length);
        byte[] aaguid = new byte[16];
        return [.. data, .. aaguid, .. credentialIdLength, .. credentialId, .. BuildCoseKey()];
    }

    // COSE_Key in CTAP2 canonical order: kty, alg, crv, x, y.
    private byte[] BuildCoseKey()
    {
        ECParameters parameters = signingKey.ExportParameters(includePrivateParameters: false);
        return new CborWriter()
            .Map(5)
            .Integer(1)
            .Integer(CoseKeyTypeEc2)
            .Integer(3)
            .Integer(CoseAlgorithmEs256)
            .Integer(-1)
            .Integer(CoseCurveP256)
            .Integer(-2)
            .Bytes(parameters.Q.X!)
            .Integer(-3)
            .Bytes(parameters.Q.Y!)
            .ToArray();
    }

    // Minimal definite-length CBOR encoder, enough for attestation objects and COSE keys (values below 64 KiB).
    private sealed class CborWriter
    {
        private const int MajorUnsigned = 0;
        private const int MajorNegative = 1;
        private const int MajorBytes = 2;
        private const int MajorText = 3;
        private const int MajorMap = 5;

        private readonly List<byte> buffer = [];

        public CborWriter Map(int pairCount) => WriteHead(MajorMap, (ulong)pairCount);

        public CborWriter Integer(long value) =>
            value >= 0 ? WriteHead(MajorUnsigned, (ulong)value) : WriteHead(MajorNegative, (ulong)(-1 - value));

        public CborWriter Bytes(byte[] value)
        {
            WriteHead(MajorBytes, (ulong)value.Length);
            buffer.AddRange(value);
            return this;
        }

        public CborWriter Text(string value)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(value);
            WriteHead(MajorText, (ulong)utf8.Length);
            buffer.AddRange(utf8);
            return this;
        }

        public byte[] ToArray() => [.. buffer];

        // Shortest-form head, as CTAP2 canonical CBOR requires.
        private CborWriter WriteHead(int major, ulong value)
        {
            int prefix = major << 5;
            if (value < 24)
            {
                buffer.Add((byte)(prefix | (int)value));
            }
            else if (value <= byte.MaxValue)
            {
                buffer.Add((byte)(prefix | 24));
                buffer.Add((byte)value);
            }
            else if (value <= ushort.MaxValue)
            {
                buffer.Add((byte)(prefix | 25));
                buffer.Add((byte)(value >> 8));
                buffer.Add((byte)value);
            }
            else
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "Synthetic CBOR values stay below 64 KiB.");
            }

            return this;
        }
    }
}

// Ways a test bends one ceremony away from what a well-behaved authenticator and browser would send.
public sealed record CeremonyTweaks
{
    public static CeremonyTweaks None { get; } = new();

    // Overrides the origin written into clientDataJSON.
    public string? Origin { get; init; }

    // False leaves the UV flag unset in authenticator data.
    public bool UserVerified { get; init; } = true;

    // Writes the hash of a different relying party id into authenticator data.
    public bool WrongRpIdHash { get; init; }

    // Signs the assertion with a key the server never registered.
    public bool WrongSignature { get; init; }
}
