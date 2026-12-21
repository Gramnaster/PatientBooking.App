using Microsoft.Extensions.Logging;

namespace PatientBooking.Api.Application.Features.Auth.Passkeys.Common;

// Reasons are fixed words and never carry emails, names, credential ids, or tokens.
internal static partial class PasskeyLoggerExtensions
{
    [LoggerMessage(EventId = 3600, Level = LogLevel.Warning, Message = "Passkey challenge store is unavailable; failing closed.")]
    public static partial void PasskeyStoreUnavailable(this ILogger logger);

    // Warning, not Debug: a spike here (bad signature, counter regression, replay) must be visible in production.
    [LoggerMessage(EventId = 3605, Level = LogLevel.Warning, Message = "Passkey {Ceremony} verification failed: {Reason}.")]
    public static partial void PasskeyVerificationFailed(this ILogger logger, string ceremony, string reason);

    [LoggerMessage(EventId = 3601, Level = LogLevel.Debug, Message = "Passkey login rejected: {Reason}.")]
    public static partial void PasskeyLoginRejected(this ILogger logger, string reason);

    [LoggerMessage(EventId = 3602, Level = LogLevel.Debug, Message = "Passkey registration rejected: {Reason}.")]
    public static partial void PasskeyRegistrationRejected(this ILogger logger, string reason);

    [LoggerMessage(EventId = 3603, Level = LogLevel.Debug, Message = "Passkey registered for user {UserId}.")]
    public static partial void PasskeyRegistered(this ILogger logger, string userId);

    [LoggerMessage(EventId = 3604, Level = LogLevel.Debug, Message = "Passkey removed for user {UserId}.")]
    public static partial void PasskeyRemoved(this ILogger logger, string userId);
}
