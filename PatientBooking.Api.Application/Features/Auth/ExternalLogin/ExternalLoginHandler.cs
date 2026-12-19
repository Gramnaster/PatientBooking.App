using Microsoft.AspNetCore.Identity;
using PatientBooking.Api.Application.Abstractions.Identity;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Errors;
using PatientBooking.Api.Application.Features.Auth.Common;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Auth.ExternalLogin;

// Google sign-in: finds, links, or creates the account, then issues a full token pair.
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

        var ipAddress = currentUser.IpAddress ?? "Unknown";
        return new Success<LoginResponseDto>(await tokenIssuer.IssueTokenPairAsync(user, ipAddress, ct));
    }

    private async Task<Outcome<ApplicationUser>> FindOrCreateGoogleUserAsync(
        GoogleIdentity payload,
        CancellationToken ct
    )
    {
        var user = await userManager.FindByLoginAsync("Google", payload.Subject);
        if (user is not null)
        {
            return new Success<ApplicationUser>(user);
        }

        user = await userManager.FindByEmailAsync(payload.Email);
        if (user is null)
        {
            user = new ApplicationUser
            {
                Email = payload.Email,
                UserName = payload.Email,
                FirstName = payload.GivenName ?? string.Empty,
                LastName = payload.FamilyName ?? string.Empty,
                EmailConfirmed = true,
                CreatedAtUtc = clock.GetUtcNow(),
            };

            IdentityResult createResult = await userManager.CreateAsync(user);
            if (!createResult.Succeeded)
            {
                return AuthErrors.IdentityRejected(createResult.Errors);
            }

            patientBookingDbContext.Patients.Add(new Patient { UserId = user.Id, CreatedAtUtc = clock.GetUtcNow() });
            await patientBookingDbContext.SaveChangesAsync(ct);
        }

        var linkResult = await userManager.AddLoginAsync(user, new UserLoginInfo("Google", payload.Subject, "Google"));
        return linkResult.Succeeded
            ? new Success<ApplicationUser>(user)
            : AuthErrors.IdentityRejected(linkResult.Errors);
    }
}
