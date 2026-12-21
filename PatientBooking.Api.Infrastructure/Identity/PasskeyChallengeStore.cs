using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PatientBooking.Api.Application.Abstractions.Identity;
using StackExchange.Redis;

namespace PatientBooking.Api.Infrastructure.Identity;

// Fail closed, unlike the HybridCache path: a passkey ceremony may only start or finish when its single-use state can be
// written and atomically consumed (SET EX, then GETDEL). No Valkey endpoint, an unreachable server, or a command timeout
// all report Unavailable, which the API answers with 503. The stored value is Data Protection encrypted because the
// registration state carries the account name.
[SuppressMessage("Performance", "CA1812", Justification = "Activated by DI via InfrastructureModule.AddIdentityAdapters.")]
internal sealed class PasskeyChallengeStore(
    IServiceProvider services,
    IDataProtectionProvider dataProtectionProvider,
    ILogger<PasskeyChallengeStore> logger
) : IPasskeyChallengeStore
{
    // Same connection name the cache module registers from ConnectionStrings:cache.
    private const string ValkeyConnectionName = "cache";
    private const string ProtectorPurpose = "PatientBooking.PasskeyChallenge.v1";
    private const int TokenByteCount = 32;
    private const int TokenLength = 43;
    private const char PayloadSeparator = '\n';

    private static readonly TimeSpan ChallengeLifetime = TimeSpan.FromSeconds(60);

    private readonly IDataProtector protector = dataProtectionProvider.CreateProtector(ProtectorPurpose);

    public async Task<string?> StoreAsync(
        PasskeyChallengePurpose purpose,
        string? userId,
        string state,
        CancellationToken ct
    )
    {
        try
        {
            var database = GetDatabase();
            if (database is null)
            {
                return null;
            }

            var token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(TokenByteCount));
            var payload = protector.Protect(userId + PayloadSeparator + state);

            var stored = await database.StringSetAsync(
                KeyFor(purpose, token),
                payload,
                ChallengeLifetime,
                When.NotExists
            ).WaitAsync(ct);
            return stored ? token : null;
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException or CryptographicException)
        {
            logger.PasskeyChallengeStoreFailed(ex.GetType().Name);
            return null;
        }
    }

    public async Task<PasskeyChallengeLookup> ConsumeAsync(
        PasskeyChallengePurpose purpose,
        string token,
        CancellationToken ct
    )
    {
        RedisValue value;
        try
        {
            // The store is checked before the token shape so a broken store answers 503 for every input, not only valid-looking ones.
            var database = GetDatabase();
            if (database is null)
            {
                return new PasskeyChallengeLookup(PasskeyChallengeStatus.Unavailable, null);
            }

            if (!IsWellFormed(token))
            {
                return new PasskeyChallengeLookup(PasskeyChallengeStatus.Missing, null);
            }

            // GETDEL reads and deletes in one atomic step, so two concurrent requests cannot both obtain the state.
            value = await database.StringGetDeleteAsync(KeyFor(purpose, token)).WaitAsync(ct);
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            logger.PasskeyChallengeStoreFailed(ex.GetType().Name);
            return new PasskeyChallengeLookup(PasskeyChallengeStatus.Unavailable, null);
        }

        return value.IsNullOrEmpty ? new PasskeyChallengeLookup(PasskeyChallengeStatus.Missing, null) : Decode(value);
    }

    private PasskeyChallengeLookup Decode(RedisValue value)
    {
        string plaintext;
        try
        {
            plaintext = protector.Unprotect(value.ToString());
        }
        catch (CryptographicException)
        {
            logger.PasskeyChallengePayloadUndecryptable();
            return new PasskeyChallengeLookup(PasskeyChallengeStatus.Missing, null);
        }

        var separatorIndex = plaintext.IndexOf(PayloadSeparator, StringComparison.Ordinal);
        if (separatorIndex < 0)
        {
            return new PasskeyChallengeLookup(PasskeyChallengeStatus.Missing, null);
        }

        var userId = separatorIndex == 0 ? null : plaintext[..separatorIndex];
        var state = plaintext[(separatorIndex + 1)..];
        return new PasskeyChallengeLookup(PasskeyChallengeStatus.Found, new PasskeyChallenge(userId, state));
    }

    // Null when no multiplexer is registered, which is the case when ConnectionStrings:cache is unset.
    private IDatabase? GetDatabase() =>
        (services.GetKeyedService<IConnectionMultiplexer>(
            ValkeyConnectionName
        ) ?? services.GetService<IConnectionMultiplexer>())?.GetDatabase();

    // Rejects anything that is not a token this store issued before it can reach a key name.
    private static bool IsWellFormed(string token) => token.Length == TokenLength && Base64Url.IsValid(token);

    private static string KeyFor(PasskeyChallengePurpose purpose, string token) =>
        $"passkey-challenge:{(purpose == PasskeyChallengePurpose.Registration ? "register" : "login")}:{token}";
}
