using FluentValidation;
using PatientBooking.Api.Application.Abstractions.Identity;

namespace PatientBooking.Api.Application.Features.Auth.Register;

// Shape rules stay with Identity's PasswordOptions; this adds only the breach check.
public sealed class RegisterUserDtoValidator : AbstractValidator<RegisterUserDto>
{
    public RegisterUserDtoValidator(IBreachedPasswordChecker breachedPasswordChecker)
    {
        RuleFor(x => x.Password)
            .NotEmpty()
            .MustAsync(async (password, ct) => !await breachedPasswordChecker.IsBreachedAsync(password, ct))
            .WithMessage("This password has appeared in a known data breach. Please choose a different password.");
    }
}
