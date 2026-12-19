using Microsoft.AspNetCore.Identity;

namespace PatientBooking.Api.Application.Errors;

internal static class IdentityErrorExtensions
{
    extension(IEnumerable<IdentityError> errors)
    {
        // The response carries one detail, so only the first Identity error is shown.
        public string FirstDescription => errors.FirstOrDefault()?.Description ?? "The request was rejected.";
    }
}
