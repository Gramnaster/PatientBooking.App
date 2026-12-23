using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Application.Abstractions.Messaging;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Features.Bookings.Common;
using PatientBooking.Api.Application.Messaging;
using PatientBooking.Api.Common.Enums;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Waitlist.LeaveWaitlist;

public sealed class LeaveWaitlistHandler(
    IPatientBookingDbContext patientBookingDbContext,
    CurrentPatientLookup currentPatient,
    IOutboxWakeUp outboxWakeUp,
    TimeProvider clock
)
{
    public async Task<Outcome> HandleAsync(int entryId, CancellationToken ct)
    {
        Patient? patient = await currentPatient.FindAsync(ct);
        if (patient is null)
        {
            return BookingErrors.PatientProfileMissing;
        }

        WaitlistEntry? entry = await patientBookingDbContext.WaitlistEntries.FirstOrDefaultAsync(
            e => e.Id == entryId && e.PatientId == patient.Id,
            ct
        );
        if (entry is null)
        {
            return WaitlistErrors.NotFound(entryId);
        }

        // The expiry message goes stale once the entry is cancelled, so the slot is handed on here instead.
        SlotOpened? declinedSlot = entry is
        {
            Status: WaitlistStatus.Offered,
            OfferedSlotStartUtc: { } start,
            OfferedSlotEndUtc: { } end,

        } ? new SlotOpened(entry.ClinicId, start, end) : null;

        Outcome left = entry.Cancel();
        if (left.Value is not Success)
        {
            return left;
        }

        if (declinedSlot is not null)
        {
            await patientBookingDbContext.OutboxMessages.AddAsync(
                WorkflowMessages.SlotOpened(declinedSlot, clock.GetUtcNow()),
                ct
            );
        }

        await patientBookingDbContext.SaveChangesAsync(ct);

        if (declinedSlot is not null)
        {
            outboxWakeUp.NotifyRabbitMq();
        }

        return left;
    }
}
