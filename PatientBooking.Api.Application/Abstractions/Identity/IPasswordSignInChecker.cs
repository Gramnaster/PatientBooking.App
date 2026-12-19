using Microsoft.AspNetCore.Identity;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Abstractions.Identity;

// Password check with Identity's sign-in rules (lockout, confirmed email), without issuing a cookie.
public interface IPasswordSignInChecker
{
    Task<SignInResult> CheckPasswordSignInAsync(ApplicationUser user, string password, bool lockoutOnFailure);
}
