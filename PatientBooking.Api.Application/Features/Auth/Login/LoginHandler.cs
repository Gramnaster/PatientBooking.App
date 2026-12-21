using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using PatientBooking.Api.Application.Abstractions.Identity;
using PatientBooking.Api.Application.Errors;
using PatientBooking.Api.Application.Features.Auth.Common;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Auth.Login;

// Password sign-in. Without 2FA it issues an access token and a rotating refresh token, like 2FA, Google, and refresh logins.
public sealed class LoginHandler(
    UserManager<ApplicationUser> userManager,
    IPasswordSignInChecker passwordSignInChecker,
    IPasswordHasher<ApplicationUser> passwordHasher,
    ICurrentUser currentUser,
    TokenIssuer tokenIssuer,
    ILogger<LoginHandler> logger
)
{
    // Hashed once per process so an unknown email costs one hash verification, like a known account.
    private static readonly ApplicationUser DummyUser = new();
    private static readonly string DummyPasswordHash = new PasswordHasher<ApplicationUser>().HashPassword(
        DummyUser,
        Guid.NewGuid().ToString("N")
    );

    public async Task<Outcome<LoginResponseDto>> HandleAsync(LoginUserDto loginUserDto, CancellationToken ct)
    {
        var ipAddress = currentUser.IpAddress ?? "unknown";

        var user = await userManager.FindByEmailAsync(loginUserDto.Email);
        if (user is null)
        {
            _ = passwordHasher.VerifyHashedPassword(DummyUser, DummyPasswordHash, loginUserDto.Password);
            return AuthErrors.InvalidCredentials;
        }

        var signInResult = await passwordSignInChecker.CheckPasswordSignInAsync(
            user,
            loginUserDto.Password,
            lockoutOnFailure: true
        );

        if (signInResult.IsLockedOut)
        {
            return FailLockedOut(loginUserDto.Email, ipAddress);
        }

        if (signInResult.IsNotAllowed)
        {
            return await HandleNotAllowedAsync(user, loginUserDto, ipAddress);
        }

        if (!signInResult.Succeeded)
        {
            return FailWrongPassword(loginUserDto.Email, ipAddress);
        }

        if (user.TwoFactorEnabled)
        {
            LoginResponseDto loginResponseDto = new()
            {
                RequiresTwoFactor = true,
                PendingToken = tokenIssuer.CreatePendingToken(user),
            };
            return new Success<LoginResponseDto>(loginResponseDto);
        }

        return new Success<LoginResponseDto>(await tokenIssuer.IssueTokenPairAsync(user, ipAddress, ct));
    }

    // Identity skips the password check for an unconfirmed account, so lockout accounting happens here.
    private async Task<Outcome<LoginResponseDto>> HandleNotAllowedAsync(
        ApplicationUser user,
        LoginUserDto loginUserDto,
        string ipAddress
    )
    {
        if (await userManager.IsLockedOutAsync(user))
        {
            return FailLockedOut(loginUserDto.Email, ipAddress);
        }

        if (!await userManager.CheckPasswordAsync(user, loginUserDto.Password))
        {
            await userManager.AccessFailedAsync(user);
            return await userManager.IsLockedOutAsync(user)
                ? FailLockedOut(loginUserDto.Email, ipAddress)
                : FailWrongPassword(loginUserDto.Email, ipAddress);
        }

        await userManager.ResetAccessFailedCountAsync(user);
        return await userManager.IsEmailConfirmedAsync(user)
            ? FailWrongPassword(loginUserDto.Email, ipAddress)
            : FailEmailNotConfirmed(loginUserDto.Email, ipAddress);
    }

    private UnauthorizedError FailLockedOut(string email, string ipAddress)
    {
        logger.LoginBlockedLockedOut(email, ipAddress);
        return AuthErrors.InvalidCredentials;
    }

    private ForbiddenError FailEmailNotConfirmed(string email, string ipAddress)
    {
        logger.LoginBlockedEmailNotConfirmed(email, ipAddress);
        return AuthErrors.EmailNotConfirmed;
    }

    private UnauthorizedError FailWrongPassword(string email, string ipAddress)
    {
        logger.LoginFailedWrongPassword(email, ipAddress);
        return AuthErrors.InvalidCredentials;
    }
}
