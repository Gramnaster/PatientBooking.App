using PatientBooking.Api.Common.Enums;
using PatientBooking.Api.Common.Results;

namespace PatientBooking.Api.Domain;

public class Booking
{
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
    public string IdempotencyKey { get; init; } = string.Empty;

    public ICollection<BookingLineItem> LineItems { get; } = [];

    public DateTimeOffset? CreatedAtUtc { get; init; }
    public DateTimeOffset? UpdatedAtUtc { get; private set; }
    public DateTimeOffset? DeletedAtUtc { get; private set; }

    // Standard fee always; first-time surcharge only on the patient's first booking at this clinic.
    public static Booking Create(
        int clinicId,
        int patientId,
        string bookingNumber,
        DateTimeOffset appointmentStartUtc,
        string idempotencyKey,
        bool isFirstTime,
        DateTimeOffset now
    )
    {
        Booking booking = new()
        {
            ClinicId = clinicId,
            PatientId = patientId,
            BookingNumber = bookingNumber,
            FirstTimeBooking = isFirstTime,
            AppointmentStartUtc = appointmentStartUtc,
            AppointmentDateUtc = DateOnly.FromDateTime(appointmentStartUtc.UtcDateTime),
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
        if (DeletedAtUtc is not null)
        {
            return BookingErrors.AlreadyCancelled;
        }

        // Subtraction rejects "inside the window" and "already started" the same way.
        if (AppointmentStartUtc - now < MinimumCancellationNotice)
        {
            return BookingErrors.CancellationWindowClosed;
        }

        UpdatedAtUtc = now;
        DeletedAtUtc = now;
        foreach (BookingLineItem lineItem in LineItems)
        {
            lineItem.MarkDeleted(now);
        }

        return Success.Instance;
    }
}
