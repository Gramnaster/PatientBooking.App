using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Features.Bookings.Common;
using PatientBooking.Api.Application.Features.Waitlist.Common;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Waitlist.JoinWaitlist;

public sealed class JoinWaitlistHandler(
    IPatientBookingDbContext patientBookingDbContext,
    CurrentPatientLookup currentPatient,
    IPersistenceErrorClassifier errorClassifier,
    TimeProvider clock
)
{
    public async Task<Outcome<WaitlistEntryDto>> HandleAsync(int clinicId, JoinWaitlistDto dto, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dto);

        Patient? patient = await currentPatient.FindAsync(ct);
        if (patient is null)
        {
            return BookingErrors.PatientProfileMissing;
        }

        bool clinicExists = await patientBookingDbContext.Clinics.AnyAsync(
            c => c.Id == clinicId && c.DeletedAtUtc == null,
            ct
        );
        if (!clinicExists)
        {
            return ClinicErrors.NotFound(clinicId);
        }

        // Midnight can pass between the boundary validator and here, and Create throws on a past date.
        DateTimeOffset now = clock.GetUtcNow();
        if (WaitlistEntry.ValidatePreferredDate(dto.PreferredDateUtc, now) is { } past)
        {
            return past;
        }

        var entry = WaitlistEntry.Create(
            clinicId,
            patient.Id,
            dto.PreferredDateUtc,
            dto.DurationMinutes ?? Booking.DefaultDurationMinutes,
            now
        );
        await patientBookingDbContext.WaitlistEntries.AddAsync(entry, ct);

        try
        {
            await patientBookingDbContext.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (errorClassifier.Classify(
            ex
        ) == PersistenceConflictKind.ActiveWaitlistEntryConflict)
        {
            return WaitlistErrors.AlreadyOnWaitlist;
        }

        WaitlistEntryDto created = await patientBookingDbContext
            .WaitlistEntries
            .AsNoTracking()
            .Where(e => e.Id == entry.Id)
            .ProjectToWaitlistEntryDto()
            .FirstAsync(ct);
        return new Success<WaitlistEntryDto>(created);
    }
}
