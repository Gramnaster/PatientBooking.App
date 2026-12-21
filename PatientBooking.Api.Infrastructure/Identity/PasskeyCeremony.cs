using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using PatientBooking.Api.Application.Abstractions.Identity;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Infrastructure.Identity;

// Uses Identity's stateless IPasskeyHandler (no cookies), so the ceremony state travels through IPasskeyChallengeStore.
[SuppressMessage("Performance", "CA1812", Justification = "Activated by DI via InfrastructureModule.AddIdentityAdapters.")]
internal sealed class PasskeyCeremony(
    IPasskeyHandler<ApplicationUser> passkeyHandler,
    IHttpContextAccessor httpContextAccessor
) : IPasskeyCeremony
{
    private HttpContext HttpContext =>
        httpContextAccessor.HttpContext ??
            throw new InvalidOperationException("A passkey ceremony needs an active HTTP request.");

    public async Task<PasskeyOptions> CreateRegistrationOptionsAsync(
        string userId,
        string userName,
        string displayName,
        CancellationToken ct
    )
    {
        ct.ThrowIfCancellationRequested();

        PasskeyUserEntity userEntity = new() { Id = userId, Name = userName, DisplayName = displayName, };
        var result = await passkeyHandler.MakeCreationOptionsAsync(userEntity, HttpContext);
        return new PasskeyOptions(
            result.CreationOptionsJson,
            result.AttestationState ?? throw new InvalidOperationException("Identity returned no attestation state.")
        );
    }

    public async Task<PasskeyOptions> CreateLoginOptionsAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var result = await passkeyHandler.MakeRequestOptionsAsync(null, HttpContext);
        return new PasskeyOptions(
            result.RequestOptionsJson,
            result.AssertionState ?? throw new InvalidOperationException("Identity returned no assertion state.")
        );
    }

    public async Task<UserPasskeyInfo?> VerifyRegistrationAsync(
        string credentialJson,
        string state,
        string expectedUserId,
        CancellationToken ct
    )
    {
        ct.ThrowIfCancellationRequested();

        PasskeyAttestationContext context = new()
        {
            HttpContext = HttpContext,
            CredentialJson = credentialJson,
            AttestationState = state,
        };

        PasskeyAttestationResult result;
        try
        {
            result = await passkeyHandler.PerformAttestationAsync(context);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or ArgumentException)
        {
            return null;
        }

        // The state embeds the user entity it was created for; it must still be the caller.
        if (!result.Succeeded || !string.Equals(result.UserEntity.Id, expectedUserId, StringComparison.Ordinal))
        {
            return null;
        }

        return result.Passkey;
    }

    public async Task<PasskeyLoginVerification?> VerifyLoginAsync(
        string credentialJson,
        string state,
        CancellationToken ct
    )
    {
        ct.ThrowIfCancellationRequested();

        PasskeyAssertionContext context = new()
        {
            HttpContext = HttpContext,
            CredentialJson = credentialJson,
            AssertionState = state,
        };

        PasskeyAssertionResult<ApplicationUser> result;
        try
        {
            result = await passkeyHandler.PerformAssertionAsync(context);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or ArgumentException)
        {
            return null;
        }

        return result.Succeeded ? new PasskeyLoginVerification(result.User, result.Passkey) : null;
    }
}
