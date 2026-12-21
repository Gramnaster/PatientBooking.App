using Microsoft.Extensions.Logging;

namespace PatientBooking.Api.Infrastructure.Identity;

// Only the exception type is logged: a Redis message can echo the command and key, which embeds the challenge token.
internal static partial class PasskeyChallengeStoreLoggerExtensions
{
    [LoggerMessage(EventId = 3610, Level = LogLevel.Warning, Message = "Passkey challenge store operation failed: {ExceptionType}.")]
    public static partial void PasskeyChallengeStoreFailed(this ILogger logger, string exceptionType);

    [LoggerMessage(EventId = 3611, Level = LogLevel.Warning, Message = "Passkey challenge payload could not be decrypted; treating it as missing.")]
    public static partial void PasskeyChallengePayloadUndecryptable(this ILogger logger);
}
