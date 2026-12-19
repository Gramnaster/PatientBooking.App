using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using PatientBooking.Api.Application.Abstractions.Identity;
using PatientBooking.Api.Application.Abstractions.Persistence;
using PatientBooking.Api.Application.Contracts;
using PatientBooking.Api.Application.DTOs.Booking;
using PatientBooking.Api.Application.Mappers;
using PatientBooking.Api.Application.Messaging;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Services;

public sealed class BookingServices(
    IPatientBookingDbContext patientBookingDbContext,
    ICurrentUser currentUser,
    TimeProvider clock
) : IBookingService
{
    private const int MaxBookingNumberAttempts = 3;

    private string CurrentUserId => currentUser.UserId;

    public async Task<Outcome<IReadOnlyList<GetBookingDto>>> GetMyBookingsAsync(CancellationToken ct)
    {
        Patient? patient = await GetCurrentPatientAsync(ct);
        if (patient is null)
        {
            return BookingErrors.PatientProfileMissing;
        }

        List<GetBookingDto> bookings = await patientBookingDbContext
            .Bookings
            .AsNoTracking()
            .Where(b => b.PatientId == patient.Id && b.DeletedAtUtc == null)
            .OrderByDescending(b => b.AppointmentStartUtc)
            .ProjectToGetBookingDto()
            .ToListAsync(ct);

        return new Success<IReadOnlyList<GetBookingDto>>(bookings);
    }

    public async Task<Outcome<GetBookingDto>> GetByIdAsync(int id, CancellationToken ct)
    {
        Patient? patient = await GetCurrentPatientAsync(ct);
        if (patient is null)
        {
            return BookingErrors.PatientProfileMissing;
        }

        // Missing and not-owned both return NotFound. Caller can't tell which.
        GetBookingDto? booking = await patientBookingDbContext
            .Bookings
            .AsNoTracking()
            .Where(b => b.Id == id && b.PatientId == patient.Id && b.DeletedAtUtc == null)
            .ProjectToGetBookingDto()
            .FirstOrDefaultAsync(ct);

        if (booking is null)
        {
            return BookingErrors.NotFound(id);
        }

        return new Success<GetBookingDto>(booking);
    }

    public async Task<Outcome> CancelBookingAsync(int id, CancellationToken ct)
    {
        Patient? patient = await GetCurrentPatientAsync(ct);
        if (patient is null)
        {
            return BookingErrors.PatientProfileMissing;
        }

        Booking? booking = await patientBookingDbContext
            .Bookings
            .Include(b => b.LineItems)
            .FirstOrDefaultAsync(b => b.Id == id && b.PatientId == patient.Id && b.DeletedAtUtc == null, ct);

        if (booking is null)
        {
            return BookingErrors.NotFound(id);
        }

        // The booking enforces the 6-hour notice rule; only a successful cancel is saved.
        Outcome cancelled = booking.Cancel(clock.GetUtcNow());
        if (cancelled.Value is Success)
        {
            await patientBookingDbContext.SaveChangesAsync(ct);
        }

        return cancelled;
    }

    public async Task<Outcome<GetBookingDto>> CreateBookingAsync(
        CreateBookingDto dto,
        string idempotencyKey,
        CancellationToken ct
    )
    {
        Patient? patient = await GetCurrentPatientAsync(ct);
        if (patient is null)
        {
            return BookingErrors.PatientProfileMissing;
        }

        return await CreateBookingBodyAsync(dto.ClinicId, patient.Id, dto.AppointmentStartUtc, idempotencyKey, ct);
    }

    // Employee only method. Missing the GetCurrentPatientAsync.
    public async Task<Outcome<GetBookingDto>> CreateForClinicAsync(
        int clinicId,
        CreateBookingForPatientDto dto,
        string idempotencyKey,
        CancellationToken ct
    )
    {
        bool patientExists = await patientBookingDbContext.Patients.AnyAsync(
            p => p.Id == dto.PatientId && p.DeletedAtUtc == null,
            ct
        );

        if (!patientExists)
        {
            return BookingErrors.PatientNotFound(dto.PatientId);
        }

        return await CreateBookingBodyAsync(clinicId, dto.PatientId, dto.AppointmentStartUtc, idempotencyKey, ct);
    }

    private Task<Patient?> GetCurrentPatientAsync(CancellationToken ct)
    {
        return patientBookingDbContext
            .Patients
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.UserId == CurrentUserId && p.DeletedAtUtc == null, ct);
    }

    private Task<GetBookingDto?> FindByIdempotencyKeyAsync(string idempotencykey, int id, CancellationToken ct)
    {
        return patientBookingDbContext
            .Bookings
            .AsNoTracking()
            .Where(b => b.IdempotencyKey == idempotencykey && b.PatientId == id)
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

    private async Task<Booking> BuildBookingAsync(
        int clinicId,
        int patientId,
        DateTimeOffset appointmentStartUtc,
        string idempotencyKey,
        bool isFirstTime,
        DateOnly appointmentDate,
        CancellationToken ct
    )
    {
        string bookingNumber = await AllocateBookingNumberAsync(clinicId, appointmentDate, ct);

        return Booking.Create(
            clinicId,
            patientId,
            bookingNumber,
            appointmentStartUtc,
            idempotencyKey,
            isFirstTime,
            clock.GetUtcNow()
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

    private async Task<Outcome<GetBookingDto>> CreateBookingBodyAsync(
        int clinicId,
        int patientId,
        DateTimeOffset appointmentStartUtc,
        string idempotencyKey,
        CancellationToken ct
    )
    {
        // Same key -> Same result. Scoped to caller's own PatientId, as guard for request that made it.
        GetBookingDto? existing = await FindByIdempotencyKeyAsync(idempotencyKey, patientId, ct);
        if (existing is not null)
        {
            return new Success<GetBookingDto>(existing);
        }

        // Normalize so DayOfWeek/TimeOfDay checks aren't skewed by the client's Offset.
        appointmentStartUtc = appointmentStartUtc.ToUniversalTime();
        if (await ValidateAppointmentSlotAsync(clinicId, appointmentStartUtc, ct) is { } invalid)
        {
            return invalid;
        }

        // First-time surcharge is scoped per clinic. Patient can be "new patient" at more than one clinic.
        // Redone on every retry attempt so a concurrent request that wins the race is picked ip by the next attempt
        // instead of double-charging the surcharge.
        var appointmentDate = DateOnly.FromDateTime(appointmentStartUtc.UtcDateTime);

        for (int attempt = 0; attempt < MaxBookingNumberAttempts; attempt++)
        {
            bool isFirstTime =
                !await patientBookingDbContext.Bookings.AnyAsync(
                    b => b.PatientId == patientId && b.ClinicId == clinicId && b.DeletedAtUtc == null,
                    ct
                );

            Booking booking = await BuildBookingAsync(
                clinicId,
                patientId,
                appointmentStartUtc,
                idempotencyKey,
                isFirstTime,
                appointmentDate,
                ct
            );
            await patientBookingDbContext.Bookings.AddAsync(booking, ct);

            // Booking insert and its outbox row commit together - a crash between them rolls both
            // back rather than leaving a booking with no notification. On the caller's next attempt
            // with the same idempotency key, the short-circuit above finds nothing and safely retries.
            await using IDbContextTransaction transaction = await patientBookingDbContext.Database.BeginTransactionAsync(
                ct
            );

            try
            {
                await patientBookingDbContext.SaveChangesAsync(ct);
            }
            catch (DbUpdateException) when (attempt < MaxBookingNumberAttempts - 1)
            {
                // BookNumber race; self-heals - the next loop re-allocates
                // If some slot conflict on (ClinicId, AppointmentStartUtc), goes below instead
                patientBookingDbContext.ChangeTracker.Clear();
                continue;
            }
            catch (DbUpdateException)
            {
                return BookingErrors.SlotUnavailable;
            }

            GetBookingDto created = await ProjectByIdAsync(booking.Id, ct);
            string? patientEmail = await patientBookingDbContext
                .Patients
                .Where(p => p.Id == patientId)
                .Select(p => p.User!.Email)
                .FirstOrDefaultAsync(ct);

            if (!string.IsNullOrWhiteSpace(patientEmail))
            {
                await EnqueueConfirmationAsync(patientEmail, created, ct);
                await patientBookingDbContext.SaveChangesAsync(ct);
            }

            await transaction.CommitAsync(ct);
            return new Success<GetBookingDto>(created);
        }

        return BookingErrors.SlotUnavailable;
    }

    // Null when the slot is bookable; otherwise the failure to return. Expects a UTC start time.
    private async Task<AppError?> ValidateAppointmentSlotAsync(
        int clinicId,
        DateTimeOffset appointmentStartUtc,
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

        // AppointmentStartUtc's DayOfWeek and TimeOfDay are compared vs. clinic's hours
        DayOfWeek appointmentDayOfWeek = appointmentStartUtc.DayOfWeek;
        var appointmentTimeOfDay = TimeOnly.FromTimeSpan(appointmentStartUtc.TimeOfDay);

        bool isWithinOperatingHours = await patientBookingDbContext.ClinicOperatingHours.AnyAsync(
            h => h.ClinicId == clinicId && h.DayOfWeek == appointmentDayOfWeek && h.OpenTime != null && h.CloseTime !=
                null && appointmentTimeOfDay >= h.OpenTime && appointmentTimeOfDay < h.CloseTime,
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

    async Task<Outcome<GetBookingDto>> IBookingService.GetByIdForClinicAsync(
        int clinicId,
        int bookingId,
        CancellationToken ct
    )
    {
        GetBookingDto? booking = await patientBookingDbContext
            .Bookings
            .AsNoTracking()
            .Where(b => b.Id == bookingId && b.ClinicId == clinicId && b.DeletedAtUtc == null)
            .ProjectToGetBookingDto()
            .FirstOrDefaultAsync(ct);

        return booking is null ? BookingErrors.NotFound(bookingId) : new Success<GetBookingDto>(booking);
    }

    async Task<Outcome<IReadOnlyList<GetBookingDto>>> IBookingService.ListBookingsByClinicAsync(
        int clinicId,
        CancellationToken ct
    )
    {
        List<GetBookingDto> bookings = await patientBookingDbContext
            .Bookings
            .AsNoTracking()
            .Where(b => b.ClinicId == clinicId && b.DeletedAtUtc == null)
            .OrderByDescending(b => b.AppointmentStartUtc)
            .ProjectToGetBookingDto()
            .ToListAsync(ct);

        return new Success<IReadOnlyList<GetBookingDto>>(bookings);
    }

    async Task<Outcome> IBookingService.CancelForClinicAsync(int clinicId, int bookingId, CancellationToken ct)
    {
        Booking? booking = await patientBookingDbContext
            .Bookings
            .Include(b => b.LineItems)
            .FirstOrDefaultAsync(b => b.Id == bookingId && b.ClinicId == clinicId && b.DeletedAtUtc == null, ct);

        if (booking is null)
        {
            return BookingErrors.NotFound(bookingId);
        }

        // Same six-hour notice rule as the patient path - no staff override.
        Outcome cancelled = booking.Cancel(clock.GetUtcNow());
        if (cancelled.Value is Success)
        {
            await patientBookingDbContext.SaveChangesAsync(ct);
        }

        return cancelled;
    }
}
