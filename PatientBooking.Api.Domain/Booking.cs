using PatientBooking.Api.Common.Enums;
using PatientBooking.Api.Common.Results;

namespace PatientBooking.Api.Domain;

public class Booking
{
    public const int DefaultDurationMinutes = 30;
    public const int MinimumDurationMinutes = 15;
    public const int MaximumDurationMinutes = 120;
    public const int DurationStepMinutes = 15;

    private const decimal StandardFeeAmount = 75.00m;
    private const decimal FirstTimeFeeAmount = 20.00m;
    private static readonly TimeSpan MinimumCancellationNotice = TimeSpan.FromHours(6);

    public int Id { get; init; }
    public int ClinicId { get; init; }
    public Clinic? Clinic { get; init; }
    public int PatientId { get; init; }
    public Patient? Patient { get; init; }

    public string BookingNumber { get; init; } = string.Empty;
    public bool FirstTimeBooking { get; init; }

    public DateTimeOffset AppointmentStartUtc { get; init; }
    public DateOnly AppointmentDateUtc { get; init; }
    public DateTimeOffset AppointmentEndUtc { get; init; }
    public BookingStatus Status { get; private set; } = BookingStatus.Scheduled;
    public DateTimeOffset? CheckedInAtUtc { get; private set; }
    public DateTimeOffset? ConsultationStartedAtUtc { get; private set; }
    public DateTimeOffset? CompletedAtUtc { get; private set; }
    public string IdempotencyKey { get; init; } = string.Empty;

    public ICollection<BookingLineItem> LineItems { get; } = [];

    public DateTimeOffset? CreatedAtUtc { get; init; }
    public DateTimeOffset? UpdatedAtUtc { get; private set; }
    public DateTimeOffset? DeletedAtUtc { get; private set; }

    public static AppError? ValidateDuration(int durationMinutes) =>
        durationMinutes is >= MinimumDurationMinutes and <= MaximumDurationMinutes && durationMinutes %
            DurationStepMinutes == 0 ? null : BookingErrors.InvalidDuration;

    // Standard fee always; first-time surcharge only on the patient's first booking at this clinic.
    public static Booking Create(
        int clinicId,
        int patientId,
        string bookingNumber,
        DateTimeOffset appointmentStartUtc,
        string idempotencyKey,
        bool isFirstTime,
        DateTimeOffset now,
        int durationMinutes = DefaultDurationMinutes
    )
    {
        // Callers validate input first, so reaching this is a programmer error.
        if (ValidateDuration(durationMinutes) is { } invalid)
        {
            throw new ArgumentOutOfRangeException(nameof(durationMinutes), durationMinutes, invalid.Detail);
        }

        Booking booking = new()
        {
            ClinicId = clinicId,
            PatientId = patientId,
            BookingNumber = bookingNumber,
            FirstTimeBooking = isFirstTime,
            AppointmentStartUtc = appointmentStartUtc,
            AppointmentDateUtc = DateOnly.FromDateTime(appointmentStartUtc.UtcDateTime),
            AppointmentEndUtc = appointmentStartUtc.AddMinutes(durationMinutes),
            IdempotencyKey = idempotencyKey,
            CreatedAtUtc = now,
        };

        booking.LineItems.Add(new BookingLineItem
        {
            Price = StandardFeeAmount,
            LineItemType = LineItemType.Standard,
            CreatedAtUtc = now
        });

        if (isFirstTime)
        {
            booking.LineItems.Add(new BookingLineItem
            {
                Price = FirstTimeFeeAmount,
                LineItemType = LineItemType.FirstTime,
                CreatedAtUtc = now
            });
        }

        return booking;
    }

    // Soft-deletes the booking and every line item together, given at least 6 hours' notice.
    public Outcome Cancel(DateTimeOffset now)
    {
        if (Status == BookingStatus.Cancelled || DeletedAtUtc is not null)
        {
            return BookingErrors.AlreadyCancelled;
        }

        if (Status != BookingStatus.Scheduled)
        {
            return BookingErrors.InvalidStatusTransition;
        }

        // Subtraction rejects "inside the window" and "already started" the same way.
        if (AppointmentStartUtc - now < MinimumCancellationNotice)
        {
            return BookingErrors.CancellationWindowClosed;
        }

        Status = BookingStatus.Cancelled;
        UpdatedAtUtc = now;
        DeletedAtUtc = now;
        foreach (BookingLineItem lineItem in LineItems)
        {
            lineItem.MarkDeleted(now);
        }

        return Success.Instance;
    }

    public Outcome CheckIn(DateTimeOffset now)
    {
        if (!IsLiveIn(BookingStatus.Scheduled))
        {
            return BookingErrors.InvalidStatusTransition;
        }

        CheckedInAtUtc = now;
        return MoveTo(BookingStatus.CheckedIn, now);
    }

    public Outcome StartConsultation(DateTimeOffset now)
    {
        if (!IsLiveIn(BookingStatus.CheckedIn))
        {
            return BookingErrors.InvalidStatusTransition;
        }

        ConsultationStartedAtUtc = now;
        return MoveTo(BookingStatus.InConsultation, now);
    }

    public Outcome Complete(DateTimeOffset now)
    {
        if (!IsLiveIn(BookingStatus.InConsultation))
        {
            return BookingErrors.InvalidStatusTransition;
        }

        CompletedAtUtc = now;
        return MoveTo(BookingStatus.Completed, now);
    }

    public Outcome MarkNoShow(DateTimeOffset now)
    {
        if (!IsLiveIn(BookingStatus.Scheduled) || now < AppointmentStartUtc)
        {
            return BookingErrors.InvalidStatusTransition;
        }

        return MoveTo(BookingStatus.NoShow, now);
    }

    private bool IsLiveIn(BookingStatus required) => DeletedAtUtc is null && Status == required;

    private Outcome MoveTo(BookingStatus next, DateTimeOffset now)
    {
        Status = next;
        UpdatedAtUtc = now;
        return Success.Instance;
    }
}
