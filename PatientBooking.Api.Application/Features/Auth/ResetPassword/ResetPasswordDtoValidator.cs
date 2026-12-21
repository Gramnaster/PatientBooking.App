using FluentValidation;
using PatientBooking.Api.Application.Abstractions.Identity;

namespace PatientBooking.Api.Application.Features.Auth.ResetPassword;

public sealed class ResetPasswordDtoValidator : AbstractValidator<ResetPasswordDto>
{
    public ResetPasswordDtoValidator(IBreachedPasswordChecker breachedPasswordChecker)
    {
        RuleFor(x => x.UserId).NotEmpty();
        RuleFor(x => x.Token).NotEmpty();

        // Stop at the first failure so a too-short or empty password never costs a breach lookup.
        RuleFor(x => x.NewPassword)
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
