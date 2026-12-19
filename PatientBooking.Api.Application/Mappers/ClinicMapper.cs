using PatientBooking.Api.Application.DTOs.Clinic;
using PatientBooking.Api.Domain;
using Riok.Mapperly.Abstractions;

namespace PatientBooking.Api.Application.Mappers;

[Mapper]
internal static partial class ClinicMapper
{
    public static partial IQueryable<GetClinicDto> ProjectToGetClinicDto(this IQueryable<Clinic> query);

    [MapperIgnoreSource(nameof(Clinic.EmployeeCount))]
    [MapperIgnoreSource(nameof(Clinic.Employees))]
    [MapperIgnoreSource(nameof(Clinic.Patients))]
    [MapperIgnoreSource(nameof(Clinic.OperatingHours))]
    [MapperIgnoreSource(nameof(Clinic.CreatedAtUtc))]
    [MapperIgnoreSource(nameof(Clinic.UpdatedAtUtc))]
    [MapperIgnoreSource(nameof(Clinic.DeletedAtUtc))]
    public static partial GetClinicDto ToGetClinicDto(Clinic clinic);
}
