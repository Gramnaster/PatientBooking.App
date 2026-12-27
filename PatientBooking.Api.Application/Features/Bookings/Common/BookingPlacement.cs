using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using PatientBooking.Api.Application.Abstractions.Messaging;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Abstractions.Realtime;
using PatientBooking.Api.Application.Messaging;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Bookings.Common;

// Booking creation shared by the patient and clinic-staff slices: idempotency, slot checks,
// booking-number allocation, and the outbox rows in one transaction.
public sealed class BookingPlacement(
    IPatientBookingDbContext patientBookingDbContext,
    IPersistenceErrorClassifier errorClassifier,
    BookingRealtimePublisher publisher,
    IOutboxWakeUp outboxWakeUp,
    TimeProvider clock
)
{
    private const int MaxBookingNumberAttempts = 3;

    // Client keys must not collide with the ones waitlist offers generate.
    private const string ReservedKeyPrefix = "waitlist:";

    public Task<Outcome<GetBookingDto>> PlaceAsync(
        int clinicId,
        int patientId,
        DateTimeOffset appointmentStartUtc,
        string idempotencyKey,
        int? durationMinutes,
        CancellationToken ct
    )
    {
        if (idempotencyKey?.StartsWith(ReservedKeyPrefix, StringComparison.OrdinalIgnoreCase) == true)
        {
            return Task.FromResult<Outcome<GetBookingDto>>(BookingErrors.InvalidIdempotencyKey);
        }

        return PlaceCoreAsync(
            new PlacementRequest(
                clinicId,
                patientId,
                // Normalize so DayOfWeek/TimeOfDay checks aren't skewed by the client's Offset.
                appointmentStartUtc.ToUniversalTime(),
                durationMinutes ?? Booking.DefaultDurationMinutes,
                idempotencyKey!,
                WaitlistEntryId: null,
                ExpectedOfferExpiryUtc: null
            ),
            ct
        );
    }

    // Books an offered slot and marks the waitlist entry claimed in the same transaction.
    public Task<Outcome<GetBookingDto>> PlaceOfferAsync(
        WaitlistEntry entry,
        DateTimeOffset slotStartUtc,
        DateTimeOffset expectedOfferExpiryUtc,
        string idempotencyKey,
        CancellationToken ct
    )
    {
        ArgumentNullException.ThrowIfNull(entry);

        PlacementRequest request = new(
            entry.ClinicId,
            entry.PatientId,
            slotStartUtc,
            entry.DurationMinutes,
            idempotencyKey,
            entry.Id,
            expectedOfferExpiryUtc
        );
        return PlaceCoreAsync(request, ct);
    }

    private async Task<Outcome<GetBookingDto>> PlaceCoreAsync(PlacementRequest request, CancellationToken ct)
    {
        // Same key → Same result. Scoped to patient and clinic, so staff never replay another clinic's booking.
        GetBookingDto? existing = await FindByIdempotencyKeyAsync(
            request.IdempotencyKey,
            request.PatientId,
            request.ClinicId,
            ct
        );
        if (existing is not null)
        {
            return new Success<GetBookingDto>(existing);
        }

        if (Booking.ValidateDuration(request.DurationMinutes) is { } invalidDuration)
        {
            return invalidDuration;
        }

        if (
            await ValidateAppointmentSlotAsync(
                request.ClinicId,
                request.AppointmentStartUtc,
                request.DurationMinutes,
                ct
            ) is { } invalidSlot
        )
        {
            return invalidSlot;
        }

        return await InsertWithConflictHandlingAsync(request, ct);
    }

    private async Task<Outcome<GetBookingDto>> InsertWithConflictHandlingAsync(
        PlacementRequest request,
        CancellationToken ct
    )
    {
        bool isClaimLost = false;
        for (int attempt = 0; attempt < MaxBookingNumberAttempts; attempt++)
        {
            try
            {
                return await InsertAsync(request, ct);
            }
            catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || errorClassifier.Classify(
                ex
            ) != PersistenceConflictKind.None)
            {
                // The failed transaction is already disposed; an aborted one would reject this lookup (25P02).
                patientBookingDbContext.ChangeTracker.Clear();
                isClaimLost = ex is DbUpdateConcurrencyException;

                // PostgreSQL checks indexes in OID order, so a same-key replay can surface as any conflict.
                GetBookingDto? replayed = await FindByIdempotencyKeyAsync(
                    request.IdempotencyKey,
                    request.PatientId,
                    request.ClinicId,
                    ct
                );
                if (replayed is not null)
                {
                    return new Success<GetBookingDto>(replayed);
                }

                // Only these can heal on a fresh attempt. A concurrency failure means the waitlist entry moved.
                if (
                    ex is not DbUpdateConcurrencyException &&
                    errorClassifier.Classify(
                        ex
                    ) is not (PersistenceConflictKind.BookingNumberConflict or PersistenceConflictKind.FirstTimeBookingConflict or PersistenceConflictKind.Deadlock)
                )
                {
                    return BookingErrors.SlotUnavailable;
                }
            }
        }

        return request.WaitlistEntryId is { } entryId
            ? await ResolveExhaustedOfferAsync(request, entryId, isClaimLost, ct)
            : BookingErrors.SlotUnavailable;
    }

    // A double click may have booked it meanwhile; an offer no longer claimable reports why, not a taken slot.
    private async Task<Outcome<GetBookingDto>> ResolveExhaustedOfferAsync(
        PlacementRequest request,
        int entryId,
        bool isClaimLost,
        CancellationToken ct
    )
    {
        GetBookingDto? replayed = await FindByIdempotencyKeyAsync(
            request.IdempotencyKey,
            request.PatientId,
            request.ClinicId,
            ct
        );
        if (replayed is not null)
        {
            return new Success<GetBookingDto>(replayed);
        }

        AppError? notClaimable = await ClaimEntryAsync(entryId, request, ct);
        // Drops an unsaved claim, so nothing persists and the caller reads the stored entry.
        patientBookingDbContext.ChangeTracker.Clear();
        return notClaimable ?? (isClaimLost ? WaitlistErrors.InvalidStatusTransition : BookingErrors.SlotUnavailable);
    }

    // Booking and outbox rows commit together; any exception disposes the transaction and rolls all of them back.
    private async Task<Outcome<GetBookingDto>> InsertAsync(PlacementRequest request, CancellationToken ct)
    {
        // Runs again on every attempt, because a retry clears the tracker. Saved with the booking below.
        if (request.WaitlistEntryId is { } entryId && await ClaimEntryAsync(entryId, request, ct) is { } notClaimable)
        {
            // The other half of a double click may have claimed it and booked already.
            GetBookingDto? replayed = await FindByIdempotencyKeyAsync(
                request.IdempotencyKey,
                request.PatientId,
                request.ClinicId,
                ct
            );
            if (replayed is not null)
            {
                return new Success<GetBookingDto>(replayed);
            }

            return notClaimable;
        }

        // First-time surcharge is per clinic, and re-read on every attempt so a lost race isn't double-charged.
        bool isFirstTime =
            !await patientBookingDbContext.Bookings.AnyAsync(
                b => b.PatientId == request.PatientId && b.ClinicId == request.ClinicId && b.DeletedAtUtc == null,
                ct
            );

        Booking booking = await BuildBookingAsync(request, isFirstTime, ct);
        await patientBookingDbContext.Bookings.AddAsync(booking, ct);

        await using IDbContextTransaction transaction = await patientBookingDbContext.Database.BeginTransactionAsync(
            ct
        );
        await patientBookingDbContext.SaveChangesAsync(ct);

        GetBookingDto created = await ProjectByIdAsync(booking.Id, ct);
        PatientMailRecipient recipient = await PatientMailRecipient.FindAsync(
            patientBookingDbContext.Patients,
            request.PatientId,
            ct
        );

        if (recipient.MailAddress is { } email)
        {
            await EnqueueConfirmationAsync(email, created, ct);
        }

        // Added after the first save, which assigns the booking id the event carries.
        await patientBookingDbContext.OutboxMessages.AddAsync(
            BookingEventMessages.Create(booking, statusFrom: null, created.TotalPrice, booking.CreatedAtUtc!.Value),
            ct
        );
        await patientBookingDbContext.SaveChangesAsync(ct);

        await transaction.CommitAsync(ct);

        // Only a committed insert publishes. An idempotent replay created nothing.
        outboxWakeUp.NotifyKafka();
        await publisher.PublishAsync(
            new BookingStateChangedNotification(
                booking.ClinicId,
                booking.AppointmentDateUtc,
                booking.Id,
                booking.BookingNumber,
                booking.Status,
                recipient.UserId
            )
        );
        return new Success<GetBookingDto>(created);
    }

    // Null when the tracked entry is now claimed; otherwise the failure to return.
    private async Task<AppError?> ClaimEntryAsync(int entryId, PlacementRequest request, CancellationToken ct)
    {
        WaitlistEntry? entry = await patientBookingDbContext.WaitlistEntries.FirstOrDefaultAsync(
            e => e.Id == entryId && e.PatientId == request.PatientId,
            ct
        );
        if (entry is null)
        {
            return WaitlistErrors.NotFound(entryId);
        }

        // The entry may have moved on to a newer offer than the one this request is booking.
        if (
            entry.OfferExpiresAtUtc != request.ExpectedOfferExpiryUtc || entry.OfferedSlotStartUtc != request.AppointmentStartUtc
        )
        {
            return WaitlistErrors.InvalidStatusTransition;
        }

        return entry.Accept(clock.GetUtcNow()).Value as AppError;
    }

    private Task<GetBookingDto?> FindByIdempotencyKeyAsync(
        string idempotencyKey,
        int patientId,
        int clinicId,
        CancellationToken ct
    )
    {
        return patientBookingDbContext
            .Bookings
            .AsNoTracking()
            .Where(b => b.IdempotencyKey == idempotencyKey && b.PatientId == patientId && b.ClinicId == clinicId)
            .ProjectToGetBookingDto()
            .FirstOrDefaultAsync(ct);
    }

    private Task<GetBookingDto> ProjectByIdAsync(int bookingId, CancellationToken ct)
    {
        return patientBookingDbContext
            .Bookings
            .AsNoTracking()
            .Where(b => b.Id == bookingId)
            .ProjectToGetBookingDto()
            .FirstAsync(ct);
    }

    private async Task<Booking> BuildBookingAsync(PlacementRequest request, bool isFirstTime, CancellationToken ct)
    {
        var appointmentDate = DateOnly.FromDateTime(request.AppointmentStartUtc.UtcDateTime);
        string bookingNumber = await AllocateBookingNumberAsync(request.ClinicId, appointmentDate, ct);

        return Booking.Create(
            request.ClinicId,
            request.PatientId,
            bookingNumber,
            request.AppointmentStartUtc,
            request.IdempotencyKey,
            isFirstTime,
            clock.GetUtcNow(),
            request.DurationMinutes
        );
    }

    // Gives us triple digit numbers for booking purposes
    private async Task<string> AllocateBookingNumberAsync(int clinicId, DateOnly appointmentDate, CancellationToken ct)
    {
        string? lastNumber = await patientBookingDbContext
            .Bookings
            .Where(b => b.ClinicId == clinicId && b.AppointmentDateUtc == appointmentDate)
            .OrderByDescending(b => b.BookingNumber)
            .Select(b => b.BookingNumber)
            .FirstOrDefaultAsync(ct);

        int sequence = lastNumber is null
            ? 1
            : int.Parse(lastNumber.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture) + 1;

        return string.Create(CultureInfo.InvariantCulture, $"A{sequence:D3}");
    }

    // Null when the slot is bookable; otherwise the failure to return. Expects a UTC start time.
    private async Task<AppError?> ValidateAppointmentSlotAsync(
        int clinicId,
        DateTimeOffset appointmentStartUtc,
        int durationMinutes,
        CancellationToken ct
    )
    {
        if (appointmentStartUtc <= clock.GetUtcNow())
        {
            return BookingErrors.AppointmentInPast;
        }

        bool clinicExists = await patientBookingDbContext.Clinics.AnyAsync(
            c => c.Id == clinicId && c.DeletedAtUtc == null,
            ct
        );
        if (!clinicExists)
        {
            return ClinicErrors.NotFound(clinicId);
        }

        // TimeOnly wraps at midnight, so an end on the next date would compare as early.
        TimeSpan endOfAppointment = appointmentStartUtc.TimeOfDay + TimeSpan.FromMinutes(durationMinutes);
        if (endOfAppointment >= TimeSpan.FromDays(1))
        {
            return BookingErrors.ClinicClosed;
        }

        // The whole appointment must fit inside the clinic's hours for that UTC day.
        DayOfWeek appointmentDayOfWeek = appointmentStartUtc.DayOfWeek;
        var startTime = TimeOnly.FromTimeSpan(appointmentStartUtc.TimeOfDay);
        var endTime = TimeOnly.FromTimeSpan(endOfAppointment);

        bool isWithinOperatingHours = await patientBookingDbContext.ClinicOperatingHours.AnyAsync(
            h => h.ClinicId == clinicId && h.DayOfWeek == appointmentDayOfWeek && h.OpenTime != null && h.CloseTime !=
                null && startTime >= h.OpenTime && endTime <= h.CloseTime,
            ct
        );
        if (!isWithinOperatingHours)
        {
            return BookingErrors.ClinicClosed;
        }

        return null;
    }

    private async Task EnqueueConfirmationAsync(string patientEmail, GetBookingDto bookingDto, CancellationToken ct)
    {
        (string subject, string htmlBody) = ComposeConfirmationEmail(bookingDto);

        // Never expires - purely informational, no token whose validity window matters.
        EmailEnvelope evt = new(
            Guid.CreateVersion7(),
            patientEmail,
            subject,
            htmlBody,
            PlainTextBody: null,
            clock.GetUtcNow(),
            ExpiresAtUtc: null,
            Kind: "BookingConfirmation"
        );

        EmailOutboxMessage outboxMessage = new()
        {
            Id = evt.NotificationId,
            Recipient = patientEmail,
            Kind = evt.Kind,
            Payload = JsonSerializer.Serialize(evt),
            CreatedAtUtc = clock.GetUtcNow(),
        };

        await patientBookingDbContext.EmailOutboxMessages.AddAsync(outboxMessage, ct);
    }

    // Same subject/body a booking confirmation has always had - only the composition point moved,
    // from SmtpIdentityEmailSender (post-dequeue) to here (pre-stage), so the shared consumer never
    // needs booking-specific formatting knowledge.
    private static (string Subject, string HtmlBody) ComposeConfirmationEmail(GetBookingDto bookingDto) =>
        ($"Booking confirmed - {bookingDto.BookingNumber}", string.Create(
            CultureInfo.InvariantCulture,
            $"Hi {WebUtility.HtmlEncode(bookingDto.PatientFullName)}, your booking {WebUtility.HtmlEncode(bookingDto.BookingNumber)} at {WebUtility.HtmlEncode(bookingDto.ClinicName)} is confirmed for {bookingDto.AppointmentStartUtc.UtcDateTime:yyyy-MM-dd HH:mm} UTC. Total: PHP {bookingDto.TotalPrice:N2}."
        ));

    private sealed record PlacementRequest(
        int ClinicId,
        int PatientId,
        DateTimeOffset AppointmentStartUtc,
        int DurationMinutes,
        string IdempotencyKey,
        int? WaitlistEntryId,
        DateTimeOffset? ExpectedOfferExpiryUtc
    );
}
