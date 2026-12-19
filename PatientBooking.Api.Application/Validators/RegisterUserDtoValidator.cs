using FluentValidation;
using PatientBooking.Api.Application.Contracts;
using PatientBooking.Api.Application.DTOs.Auth;

namespace PatientBooking.Api.Application.Validators;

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
