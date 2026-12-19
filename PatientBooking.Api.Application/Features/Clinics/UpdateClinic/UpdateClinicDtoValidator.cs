using System;
using System.Collections.Generic;
using System.Text;
using FluentValidation;

namespace PatientBooking.Api.Application.Features.Clinics.UpdateClinic;

public sealed class UpdateClinicDtoValidator : AbstractValidator<UpdateClinicDto>
{
    public UpdateClinicDtoValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(255);
        RuleFor(x => x.Address).NotEmpty().MaximumLength(255);
    }
}
