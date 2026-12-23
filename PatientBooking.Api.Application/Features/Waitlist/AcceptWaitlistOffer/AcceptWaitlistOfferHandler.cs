using System.Globalization;
using Microsoft.EntityFrameworkCore;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Features.Bookings.Common;
using PatientBooking.Api.Common.Enums;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Waitlist.AcceptWaitlistOffer;

public sealed class AcceptWaitlistOfferHandler(
    IPatientBookingDbContext patientBookingDbContext,
    CurrentPatientLookup currentPatient,
    BookingPlacement placement,
    TimeProvider clock
)
{
    public async Task<Outcome<GetBookingDto>> HandleAsync(
        int entryId,
        AcceptWaitlistOfferDto? dto,
        CancellationToken ct
    )
    {
        Patient? patient = await currentPatient.FindAsync(ct);
        if (patient is null)
        {
            return BookingErrors.PatientProfileMissing;
        }

        WaitlistEntry? entry = await patientBookingDbContext
            .WaitlistEntries
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.Id == entryId && e.PatientId == patient.Id, ct);
        if (entry is null)
        {
            return WaitlistErrors.NotFound(entryId);
        }

        // The patient may be looking at an earlier offer than the one now on the entry.
        if (
            dto?.OfferExpiresAtUtc is { } seen &&
            entry is { Status: WaitlistStatus.Offered or WaitlistStatus.Claimed, OfferExpiresAtUtc: { } stored } && ToMillisecond(
                seen
            ) != ToMillisecond(stored)
        )
        {
            return WaitlistErrors.OfferChanged;
        }

        // A claimed entry goes on to placement, where the offer's key replays the booking it produced.
        if (entry.Status != WaitlistStatus.Claimed && entry.Accept(clock.GetUtcNow()).Value is AppError notAcceptable)
        {
            return notAcceptable;
        }

        if (entry is not { OfferedSlotStartUtc: { } slotStart, OfferExpiresAtUtc: { } offerExpiry })
        {
            return WaitlistErrors.InvalidStatusTransition;
        }

        // One key per offer, so a double click or a retry returns the same booking.
        string idempotencyKey = string.Create(
            CultureInfo.InvariantCulture,
            $"waitlist:{entry.Id}:{offerExpiry.UtcTicks}"
        );
        Outcome<GetBookingDto> placed = await placement.PlaceOfferAsync(
            entry,
            slotStart,
            offerExpiry,
            idempotencyKey,
            ct
        );

        if (placed.Value is AppError error && error == BookingErrors.SlotUnavailable)
        {
            await ReturnToWaitingIfTakenAsync(entry.Id, offerExpiry, ct);
        }

        // The offer can also be replaced between the read above and the claim.
        if (
            dto?.OfferExpiresAtUtc is not null &&
            placed.Value is AppError lost && lost == WaitlistErrors.InvalidStatusTransition && await IsOfferReplacedAsync(
                entry.Id,
                slotStart,
                offerExpiry,
                ct
            )
        )
        {
            return WaitlistErrors.OfferChanged;
        }

        return placed;
    }

    private Task<bool> IsOfferReplacedAsync(
        int entryId,
        DateTimeOffset slotStart,
        DateTimeOffset offerExpiry,
        CancellationToken ct
    ) =>
        patientBookingDbContext.WaitlistEntries.AnyAsync(
            e => e.Id == entryId && (e.Status == WaitlistStatus.Offered || e.Status == WaitlistStatus.Claimed) &&
                (e.OfferExpiresAtUtc != offerExpiry || e.OfferedSlotStartUtc != slotStart),
            ct
        );

    // A JavaScript Date keeps only milliseconds.
    private static long ToMillisecond(DateTimeOffset value) => value.UtcTicks / TimeSpan.TicksPerMillisecond;

    // SlotUnavailable also covers exhausted retries, so the offer is only withdrawn when a booking really holds the slot.
    private async Task ReturnToWaitingIfTakenAsync(int entryId, DateTimeOffset offerExpiry, CancellationToken ct)
    {
        WaitlistEntry? entry = await patientBookingDbContext.WaitlistEntries.FirstOrDefaultAsync(
            e => e.Id == entryId && e.Status == WaitlistStatus.Offered && e.OfferExpiresAtUtc == offerExpiry,
            ct
        );
        if (entry is null)
        {
            return;
        }

        // Same rows the slot exclusion constraint covers.
        bool isTaken = await patientBookingDbContext.Bookings.AnyAsync(
            b => b.ClinicId == entry.ClinicId && b.DeletedAtUtc ==
                null && b.Status != BookingStatus.NoShow && b.AppointmentStartUtc < entry.OfferedSlotEndUtc && b.AppointmentEndUtc > entry.OfferedSlotStartUtc,
            ct
        );
        if (!isTaken || entry.ReturnToWaiting().Value is not Success)
        {
            return;
        }

        try
        {
            await patientBookingDbContext.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // The offer expired or was withdrawn meanwhile, which already settled the entry.
            patientBookingDbContext.ChangeTracker.Clear();
        }
    }
}
