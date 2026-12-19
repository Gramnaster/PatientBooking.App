using PatientBooking.Api.Common.Enums;

namespace PatientBooking.Api.Domain;

public class BookingLineItem
{
    public int Id { get; init; }
    public int BookingId { get; init; }
    public Booking? Booking { get; init; }

    public decimal Price { get; init; }
    public LineItemType LineItemType { get; init; }

    public DateTimeOffset? CreatedAtUtc { get; init; }
    public DateTimeOffset? UpdatedAtUtc { get; private set; }
    public DateTimeOffset? DeletedAtUtc { get; private set; }

    // Only Booking.Cancel soft-deletes line items, so they never outlive their booking.
    internal void MarkDeleted(DateTimeOffset now)
    {
        UpdatedAtUtc = now;
        DeletedAtUtc = now;
    }
}
