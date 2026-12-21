using System;
using System.Collections.Generic;
using System.Text;
using FluentValidation;
using PatientBooking.Api.Application.Abstractions.Identity;

namespace PatientBooking.Api.Application.Features.Employees.CreateEmployee;

public sealed class CreateEmployeeDtoValidator : AbstractValidator<CreateEmployeeDto>
{
    public CreateEmployeeDtoValidator(IBreachedPasswordChecker breachedPasswordChecker)
    {
        RuleFor(x => x.Email).NotEmpty().EmailAddress();
        RuleFor(x => x.Password)
            .Cascade(CascadeMode.Stop)
            .NotEmpty()
            .Must(PasswordPolicy.IsAtLeastMinimumLength)
            .WithMessage(PasswordPolicy.TooShortMessage)
            .Must(PasswordPolicy.IsWithinMaximumLength)
            .WithMessage(PasswordPolicy.TooLongMessage)
            .MustAsync(async (password, ct) => !await breachedPasswordChecker.IsBreachedAsync(password, ct))
            .WithMessage(PasswordPolicy.BreachedMessage);
        RuleFor(x => x.FirstName).NotEmpty().MaximumLength(100);
        RuleFor(x => x.LastName).NotEmpty().MaximumLength(100);
        RuleFor(x => x.ClinicId).GreaterThan(0);
    }
}
