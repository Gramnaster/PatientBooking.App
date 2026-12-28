using Microsoft.AspNetCore.Identity;
using PatientBooking.Api.Application.Abstractions.Identity;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Errors;
using PatientBooking.Api.Application.Features.Auth.Common;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Auth.ExternalLogin;

// Google sign-in: finds, links, or creates the account, then issues a token pair, or a 2FA challenge when 2FA is on.
public sealed class ExternalLoginHandler(
    UserManager<ApplicationUser> userManager,
    IGoogleTokenValidator googleTokenValidator,
    IPatientBookingDbContext patientBookingDbContext,
    ICurrentUser currentUser,
    TokenIssuer tokenIssuer,
    TimeProvider clock
)
{
    public async Task<Outcome<LoginResponseDto>> HandleAsync(ExternalLoginDto externalLoginDto, CancellationToken ct)
    {
        if (!externalLoginDto.Provider.Equals("Google", StringComparison.Ordinal))
        {
            return AuthErrors.UnsupportedProvider;
        }

        GoogleIdentity? payload = await googleTokenValidator.ValidateAsync(externalLoginDto.IdToken);
        if (payload is null)
        {
            return AuthErrors.InvalidExternalToken;
        }

        if (!payload.EmailVerified)
        {
            return AuthErrors.ExternalEmailUnverified;
        }

        Outcome<ApplicationUser> userOutcome = await FindOrCreateGoogleUserAsync(payload, ct);
        // CA1508 misreads each arm of a switch over a C# 15 union as always true; the compiler checks exhaustiveness.
#pragma warning disable CA1508
        return userOutcome switch
        {
            Success<ApplicationUser> found => await SignInExternalUserAsync(found.Value, ct),
            AppError error => error,
        };
#pragma warning restore CA1508
    }

    private async Task<Outcome<LoginResponseDto>> SignInExternalUserAsync(ApplicationUser user, CancellationToken ct)
    {
        // External login bypasses SignInManager's lockout check entirely
        // Soft-delete needs its own explicit guard here - the only sign-in path
        // that does, since password login gets this for free via IsLockedOut
        if (user.DeletedAtUtc is not null)
        {
            return AuthErrors.AccountDeactivated;
        }

        if (user.TwoFactorEnabled)
        {
            return new Success<LoginResponseDto>(tokenIssuer.CreateTwoFactorChallenge(user));
        }

        var ipAddress = currentUser.IpAddress ?? "Unknown";
        return new Success<LoginResponseDto>(await tokenIssuer.IssueTokenPairAsync(user, ipAddress, ct));
    }

    private async Task<Outcome<ApplicationUser>> FindOrCreateGoogleUserAsync(
        GoogleIdentity payload,
        CancellationToken ct
    )
    {
        var linked = await userManager.FindByLoginAsync("Google", payload.Subject);
        if (linked is { EmailConfirmed: true })
        {
            return new Success<ApplicationUser>(linked);
        }

        var existing = linked ?? await userManager.FindByEmailAsync(payload.Email);
        if (existing is { DeletedAtUtc: not null })
        {
            return AuthErrors.AccountDeactivated;
        }

        if (linked is null && existing is not null && !payload.IsEmailAuthoritative)
        {
            return AuthErrors.ExternalLinkNotAllowed;
        }

        // One transaction, so a failure never leaves an account without its patient row or its Google login.
        await using var transaction = await patientBookingDbContext.Database.BeginTransactionAsync(ct);

        var user = existing ?? NewGoogleUser(payload);
        IdentityResult saveResult = existing is null
            ? await userManager.CreateAsync(user)
            : await ClaimUnconfirmedAccountAsync(user, payload);
        if (!saveResult.Succeeded)
        {
            return AuthErrors.IdentityRejected(saveResult.Errors);
        }

        if (existing is null)
        {
            patientBookingDbContext.Patients.Add(new Patient { UserId = user.Id, CreatedAtUtc = clock.GetUtcNow() });
            await patientBookingDbContext.SaveChangesAsync(ct);
        }

        // The second factor is still owed, so an account with 2FA is found by email each time and never linked here.
        if (linked is null && !user.TwoFactorEnabled)
        {
            UserLoginInfo googleLogin = new("Google", payload.Subject, "Google");
            IdentityResult linkResult = await userManager.AddLoginAsync(user, googleLogin);
            if (!linkResult.Succeeded)
            {
                return AuthErrors.IdentityRejected(linkResult.Errors);
            }
        }

        await transaction.CommitAsync(ct);
        return new Success<ApplicationUser>(user);
    }

    private ApplicationUser NewGoogleUser(GoogleIdentity payload) =>
        new()
        {
            Email = payload.Email,
            UserName = payload.Email,
            FirstName = payload.GivenName ?? string.Empty,
            LastName = payload.FamilyName ?? string.Empty,
            EmailConfirmed = true,
            CreatedAtUtc = clock.GetUtcNow(),
        };

    // Google proved who owns the address, so a password and names entered before that may be someone else's.
    private async Task<IdentityResult> ClaimUnconfirmedAccountAsync(ApplicationUser user, GoogleIdentity payload)
    {
        if (user.EmailConfirmed || !string.Equals(user.Email, payload.Email, StringComparison.OrdinalIgnoreCase))
        {
            return IdentityResult.Success;
        }

        user.EmailConfirmed = true;
        user.FirstName = payload.GivenName ?? string.Empty;
        user.LastName = payload.FamilyName ?? string.Empty;
        return await userManager.RemovePasswordAsync(user);
    }
}
