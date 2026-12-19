using FluentValidation;

namespace PatientBooking.Api.Application.Features.Employees.UpdateEmployee;

public sealed class UpdateEmployeeDtoValidator : AbstractValidator<UpdateEmployeeDto>
{
    public UpdateEmployeeDtoValidator()
    {
        RuleFor(x => x.ClinicId).GreaterThan(0);
    }
}
