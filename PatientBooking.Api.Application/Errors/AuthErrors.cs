using Microsoft.AspNetCore.Identity;
using PatientBooking.Api.Common.Results;

namespace PatientBooking.Api.Application.Errors;

// Locked-out, unknown-user, and wrong-password logins share one code so it reveals no more than the message.
internal static class AuthErrors
{
    public static UnauthorizedError InvalidCredentials { get; } = new(
        "auth.invalid-credentials",
        "Invalid Credentials."
    );

    public static ForbiddenError EmailNotConfirmed { get; } = new(
        "auth.email-not-confirmed",
        "Confirm your email before signing in. Request a new confirmation email if needed."
    );

    public static ForbiddenError InvalidRefreshToken { get; } = new(
        "auth.invalid-refresh-token",
        "Invalid or expired refresh tokens."
    );

    public static NotFoundError UserNotFound { get; } = new("auth.user-not-found", "User not found.");

    public static NotFoundError SessionNotFound { get; } = new("auth.session-not-found", "Session not found");

    public static ConflictError RegistrationConflict { get; } = new(
        "auth.registration-conflict",
        "Could not create a patient profile. Please try again."
    );

    public static BadRequestError InvalidConfirmationToken { get; } = new(
        "auth.invalid-confirmation-token",
        "Invalid confirmation token"
    );

    public static BadRequestError InvalidResetToken { get; } = new("auth.invalid-reset-token", "Invalid reset token");

    public static BadRequestError InvalidAuthenticatorCode { get; } = new(
        "auth.invalid-authenticator-code",
        "Invalid authenticator code"
    );

    public static ConflictError TwoFactorAlreadyEnabled { get; } = new(
        "auth.two-factor-already-enabled",
        "Two-factor authentication is already enabled. Turn it off before enrolling a new authenticator."
    );

    public static UnauthorizedError TwoFactorSessionExpired { get; } = new(
        "auth.two-factor-session-invalid",
        "Invalid or expired two-factor session. Please login again."
    );

    public static UnauthorizedError TwoFactorSessionUserMissing { get; } = new(
        "auth.two-factor-session-invalid",
        "Invalid two-factor session."
    );

    public static ForbiddenError AccountLocked { get; } = new(
        "auth.account-locked",
        "Account temporarily locked due to repeated failed attempts. Please try again later."
    );

    public static UnauthorizedError InvalidTwoFactorCode { get; } = new(
        "auth.invalid-two-factor-code",
        "invalid authentication code"
    );

    public static BadRequestError UnsupportedProvider { get; } = new(
        "auth.unsupported-provider",
        "Unsupported external provider"
    );

    public static UnauthorizedError InvalidExternalToken { get; } = new(
        "auth.invalid-external-token",
        "Invalid or expired external login token."
    );

    public static ForbiddenError ExternalLinkNotAllowed { get; } = new(
        "auth.external-link-not-allowed",
        "This email already has an account. Sign in with its password instead."
    );

    public static ForbiddenError ExternalEmailUnverified { get; } = new(
        "auth.external-email-unverified",
        "Google acount email is not verified."
    );

    public static ForbiddenError AccountDeactivated { get; } = new(
        "auth.account-deactivated",
        "This account has been deactivated."
    );

    public static BadRequestError PasswordConfirmationRequired { get; } = new(
        "auth.password-confirmation-required",
        "Password confirmation is required."
    );

    public static ForbiddenError IncorrectPassword { get; } = new("auth.incorrect-password", "Password is incorrect.");

    public static ConflictError LastAdmin { get; } = new(
        "auth.last-admin",
        "Cannot remove the last remaining admin account."
    );

    public static NotFoundError PasskeyNotFound { get; } = new("auth.passkey-not-found", "Passkey not found.");

    public static BadRequestError PasskeyRegistrationFailed { get; } = new(
        "auth.passkey-registration-failed",
        "The passkey registration could not be verified. Request new options and try again."
    );

    // Fail closed: the single-use challenge store is unreachable, so no passkey ceremony may start or finish.
    public static ServiceUnavailableError PasskeysUnavailable { get; } = new(
        "auth.passkeys-unavailable",
        "Passkeys are temporarily unavailable. Try again later."
    );

    public static BadRequestError IdentityRejected(IEnumerable<IdentityError> errors) =>
        new("auth.identity-rejected", errors.FirstDescription);
}
