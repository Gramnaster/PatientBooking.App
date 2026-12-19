using System;
using System.Collections.Generic;
using System.Text;
using FluentValidation;

namespace PatientBooking.Api.Application.Features.Clinics.CreateClinic;

// Standard validator to check input
public sealed class CreateClinicDtoValidator : AbstractValidator<CreateClinicDto>
{
    public CreateClinicDtoValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(255);
        RuleFor(x => x.Address).NotEmpty().MaximumLength(255);
    }
}
