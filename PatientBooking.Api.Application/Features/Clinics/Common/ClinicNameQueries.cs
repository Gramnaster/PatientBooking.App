using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Application.Abstractions.Persistence;

namespace PatientBooking.Api.Application.Features.Clinics.Common;

internal static class ClinicNameQueries
{
    // Shared by create and update: a live clinic other than excludingId already uses the trimmed name.
    public static Task<bool> IsClinicNameTakenAsync(
        this IPatientBookingDbContext patientBookingDbContext,
        string name,
        int? excludingId,
        CancellationToken ct
    )
    {
        return patientBookingDbContext
            .Clinics
            .Where(c => c.DeletedAtUtc == null && (excludingId == null || c.Id != excludingId))
            .AnyAsync(c => c.Name.Trim() == name.Trim(), ct);
    }
}
