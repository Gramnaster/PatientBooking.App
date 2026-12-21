using FluentValidation;
using PatientBooking.Api.Application.Abstractions.Identity;

namespace PatientBooking.Api.Application.Features.Auth.Register;

// Length bounds plus the breach check; Identity's PasswordOptions keep only the matching minimum length.
public sealed class RegisterUserDtoValidator : AbstractValidator<RegisterUserDto>
{
    public RegisterUserDtoValidator(IBreachedPasswordChecker breachedPasswordChecker)
    {
        // Stop at the first failure so a too-short or empty password never costs a breach lookup.
        RuleFor(x => x.Password)
            .Cascade(CascadeMode.Stop)
            .NotEmpty()
            .Must(PasswordPolicy.IsAtLeastMinimumLength)
            .WithMessage(PasswordPolicy.TooShortMessage)
            .Must(PasswordPolicy.IsWithinMaximumLength)
            .WithMessage(PasswordPolicy.TooLongMessage)
            .MustAsync(async (password, ct) => !await breachedPasswordChecker.IsBreachedAsync(password, ct))
            .WithMessage(PasswordPolicy.BreachedMessage);
    }
}
