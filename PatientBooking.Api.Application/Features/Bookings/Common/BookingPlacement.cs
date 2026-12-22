using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Abstractions.Realtime;
using PatientBooking.Api.Application.Messaging;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Bookings.Common;

// Booking creation shared by the patient and clinic-staff slices: idempotency, slot checks,
// booking-number allocation, and the confirmation outbox row in one transaction.
public sealed class BookingPlacement(
    IPatientBookingDbContext patientBookingDbContext,
    IPersistenceErrorClassifier errorClassifier,
    BookingRealtimePublisher publisher,
    TimeProvider clock
)
{
    private const int MaxBookingNumberAttempts = 3;

    public async Task<Outcome<GetBookingDto>> PlaceAsync(
        int clinicId,
        int patientId,
        DateTimeOffset appointmentStartUtc,
        string idempotencyKey,
        int? durationMinutes,
        CancellationToken ct
    )
    {
        // Same key → Same result. Scoped to patient and clinic, so staff never replay another clinic's booking.
        GetBookingDto? existing = await FindByIdempotencyKeyAsync(idempotencyKey, patientId, clinicId, ct);
        if (existing is not null)
        {
            return new Success<GetBookingDto>(existing);
        }

        int duration = durationMinutes ?? Booking.DefaultDurationMinutes;
        if (Booking.ValidateDuration(duration) is { } invalidDuration)
        {
            return invalidDuration;
        }

        // Normalize so DayOfWeek/TimeOfDay checks aren't skewed by the client's Offset.
        appointmentStartUtc = appointmentStartUtc.ToUniversalTime();
        if (await ValidateAppointmentSlotAsync(clinicId, appointmentStartUtc, duration, ct) is { } invalidSlot)
        {
            return invalidSlot;
        }

        PlacementRequest request = new(clinicId, patientId, appointmentStartUtc, duration, idempotencyKey);
        return await InsertWithConflictHandlingAsync(request, ct);
    }

    private async Task<Outcome<GetBookingDto>> InsertWithConflictHandlingAsync(
        PlacementRequest request,
        CancellationToken ct
    )
    {
        for (int attempt = 0; attempt < MaxBookingNumberAttempts; attempt++)
        {
            try
            {
                return new Success<GetBookingDto>(await InsertAsync(request, ct));
            }
            catch (DbUpdateException ex) when (errorClassifier.Classify(
                ex
            ) is var conflict and not PersistenceConflictKind.None)
            {
                // The failed transaction is already disposed; an aborted one would reject this lookup (25P02).
                patientBookingDbContext.ChangeTracker.Clear();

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

                // Only these can heal on a fresh attempt.
                if (
                    conflict is not (PersistenceConflictKind.BookingNumberConflict or PersistenceConflictKind.FirstTimeBookingConflict or PersistenceConflictKind.Deadlock)
                )
                {
                    return BookingErrors.SlotUnavailable;
                }
            }
        }

        return BookingErrors.SlotUnavailable;
    }

    // Booking and outbox row commit together; any exception disposes the transaction and rolls both back.
    private async Task<GetBookingDto> InsertAsync(PlacementRequest request, CancellationToken ct)
    {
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
        var recipient = await patientBookingDbContext
            .Patients
            .Where(p => p.Id == request.PatientId)
            .Select(p => new { p.UserId, p.User!.Email })
            .FirstAsync(ct);

        if (!string.IsNullOrWhiteSpace(recipient.Email))
        {
            await EnqueueConfirmationAsync(recipient.Email, created, ct);
            await patientBookingDbContext.SaveChangesAsync(ct);
        }

        await transaction.CommitAsync(ct);

        // Only a committed insert publishes. An idempotent replay created nothing.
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
        return created;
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
        string IdempotencyKey
    );
}
