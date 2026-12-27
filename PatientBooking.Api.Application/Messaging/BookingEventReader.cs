using System.Text.Json;
using PatientBooking.Api.Common.Enums;

namespace PatientBooking.Api.Application.Messaging;

// Trust boundary for consumed events: a value the database would reject must fail here, or its batch retries forever.
public static class BookingEventReader
{
    private const int SupportedVersion = 1;

    // The metrics column is numeric(18,2). This limit leaves room for a day's total.
    private const decimal MaxFeeTotal = 9_999_999_999.99m;

    // Npgsql stores the extreme .NET dates as infinity.
    private const int MinYear = 2000;
    private const int MaxYear = 9000;

    // Null when a consumer must skip the message.
    public static BookingEvent? Read(ReadOnlySpan<byte> payload)
    {
        try
        {
            BookingEvent? bookingEvent = JsonSerializer.Deserialize(
                payload,
                BookingEventJsonContext.Default.BookingEvent
            );
            return bookingEvent is not null && IsValid(bookingEvent) ? bookingEvent : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool IsValid(BookingEvent e) =>
        e.SchemaVersion == SupportedVersion && e.EventId != Guid.Empty && e.ClinicId > 0 && e.BookingId >
            0 && e.OccurredAtUtc.Offset == TimeSpan.Zero && e.OccurredAtUtc.Year is >= MinYear and <= MaxYear &&
            e.DurationMinutes is null or > 0 &&
            e.WaitTimeSeconds is null or (>= 0 and <= int.MaxValue) && HasStorableFee(e.FeeTotal) && HasMatchingStatus(
            e
        );

    private static bool HasStorableFee(decimal? feeTotal) =>
        feeTotal is not { } fee || (fee is >= 0m and <= MaxFeeTotal && decimal.Round(fee, 2) == fee);

    private static bool HasMatchingStatus(BookingEvent e) => (e.EventType, e.StatusFrom, e.StatusTo) switch
    {
        (BookingEventTypes.Created, null, BookingStatus.Scheduled) => true,
        (BookingEventTypes.CheckedIn, BookingStatus.Scheduled, BookingStatus.CheckedIn) => true,
        (BookingEventTypes.ConsultationStarted, BookingStatus.CheckedIn, BookingStatus.InConsultation) => true,
        (BookingEventTypes.Completed, BookingStatus.InConsultation, BookingStatus.Completed) => e.FeeTotal is not null,
        (BookingEventTypes.Cancelled, BookingStatus.Scheduled, BookingStatus.Cancelled) => true,
        (BookingEventTypes.NoShow, BookingStatus.Scheduled, BookingStatus.NoShow) => true,
        _ => false,
    };
}
