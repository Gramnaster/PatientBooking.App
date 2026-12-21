using Microsoft.AspNetCore.Identity;
using PatientBooking.Api.Application.Abstractions.Identity;
using PatientBooking.Api.Application.Errors;
using PatientBooking.Api.Application.Features.Auth.Passkeys.Common;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Auth.Passkeys.ListPasskeys;

// Scoped to the caller's own "sub" claim; the summary omits the public key and every other secret.
public sealed class ListPasskeysHandler(UserManager<ApplicationUser> userManager, ICurrentUser currentUser)
{
    public async Task<Outcome<IReadOnlyList<PasskeySummaryDto>>> HandleAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var user = await userManager.FindByIdAsync(currentUser.UserId);
        if (user is null || user.DeletedAtUtc is not null)
        {
            return AuthErrors.UserNotFound;
        }

        var passkeys = await userManager.GetPasskeysAsync(user);
        List<PasskeySummaryDto> summaries =
        [
            .. passkeys.OrderByDescending(p => p.CreatedAt).Select(PasskeySummaryDtoFactory.From),
        ];

        return new Success<IReadOnlyList<PasskeySummaryDto>>(summaries);
    }
}
