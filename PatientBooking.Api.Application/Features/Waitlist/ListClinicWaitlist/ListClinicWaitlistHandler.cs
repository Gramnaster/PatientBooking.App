using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Features.Waitlist.Common;
using PatientBooking.Api.Common.Results;

namespace PatientBooking.Api.Application.Features.Waitlist.ListClinicWaitlist;

public sealed class ListClinicWaitlistHandler(IPatientBookingDbContext patientBookingDbContext, TimeProvider clock)
{
    public async Task<Outcome<IReadOnlyList<ClinicWaitlistEntryDto>>> HandleAsync(int clinicId, CancellationToken ct)
    {
        List<ClinicWaitlistEntryDto> entries = await patientBookingDbContext
            .WaitlistEntries
            .AsNoTracking()
            .Where(e => e.ClinicId == clinicId)
            .Where(e => e.Patient!.DeletedAtUtc == null && e.Patient.User!.DeletedAtUtc == null)
            .WhereActive(clock.GetUtcNow())
            .OrderBy(e => e.CreatedAtUtc)
            .ThenBy(e => e.Id)
            .Select(
                e => new ClinicWaitlistEntryDto(
                    e.Id,
                    e.PatientId,
                    FormatPatientName(e.Patient!.User!.LastName, e.Patient.User.FirstName),
                    e.PreferredDateUtc,
                    e.DurationMinutes,
                    e.Status,
                    e.OfferedSlotStartUtc,
                    e.OfferedSlotEndUtc,
                    e.OfferExpiresAtUtc,
                    e.CreatedAtUtc
                )
            )
            .ToListAsync(ct);

        return new Success<IReadOnlyList<ClinicWaitlistEntryDto>>(entries);
    }

    // Run after materialization so EF decrypts each column before combining the names.
    private static string FormatPatientName(string lastName, string firstName) => $"{lastName}, {firstName}";
}
