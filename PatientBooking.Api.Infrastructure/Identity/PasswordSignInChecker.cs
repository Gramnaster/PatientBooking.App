using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Identity;
using PatientBooking.Api.Application.Abstractions.Identity;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Infrastructure.Identity;

[SuppressMessage("Performance", "CA1812", Justification = "Activated by DI via InfrastructureModule.AddInfrastructure.")]
internal sealed class PasswordSignInChecker(SignInManager<ApplicationUser> signInManager) : IPasswordSignInChecker
{
    public Task<SignInResult> CheckPasswordSignInAsync(ApplicationUser user, string password, bool lockoutOnFailure) =>
        signInManager.CheckPasswordSignInAsync(user, password, lockoutOnFailure);
}
