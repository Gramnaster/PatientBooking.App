using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using PatientBooking.Api.Application.Abstractions.Identity;
using PatientBooking.Api.Application.Errors;
using PatientBooking.Api.Application.Features.Auth.Common;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Auth.Login;

// Password sign-in. Without 2FA it returns an access token only (no refresh token, no login email).
public sealed class LoginHandler(
    UserManager<ApplicationUser> userManager,
    IPasswordSignInChecker passwordSignInChecker,
    ICurrentUser currentUser,
    TokenIssuer tokenIssuer,
    ILogger<LoginHandler> logger
)
{
    public async Task<Outcome<LoginResponseDto>> HandleAsync(LoginUserDto loginUserDto, CancellationToken ct)
    {
        var ipAddress = currentUser.IpAddress ?? "unknown";

        var user = await userManager.FindByEmailAsync(loginUserDto.Email);
        if (user is null)
        {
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
            bool hasCorrectPassword = await userManager.CheckPasswordAsync(user, loginUserDto.Password);

            if (hasCorrectPassword && !await userManager.IsEmailConfirmedAsync(user))
            {
                return FailEmailNotConfirmed(loginUserDto.Email, ipAddress);
            }

            return FailWrongPassword(loginUserDto.Email, ipAddress);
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

        var token = await tokenIssuer.CreateAccessTokenAsync(user, ct);
        return new Success<LoginResponseDto>(new LoginResponseDto { Token = token });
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
