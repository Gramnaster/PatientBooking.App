using PatientBooking.Api.Application.Messaging;
using PatientBooking.Api.Common.Enums;

namespace PatientBooking.Api.Tests.Infrastructure;

// One valid event of each type.
public static class BookingEvents
{
    public static BookingEvent Created(int clinicId, DateTimeOffset at) =>
        New(BookingEventTypes.Created, clinicId, at, null, BookingStatus.Scheduled) with { DurationMinutes = 30 };

    public static BookingEvent CheckedIn(int clinicId, DateTimeOffset at) =>
        New(BookingEventTypes.CheckedIn, clinicId, at, BookingStatus.Scheduled, BookingStatus.CheckedIn);

    public static BookingEvent Started(int clinicId, DateTimeOffset at, long? waitSeconds) =>
        New(
            BookingEventTypes.ConsultationStarted,
            clinicId,
            at,
            BookingStatus.CheckedIn,
            BookingStatus.InConsultation
        ) with
        { WaitTimeSeconds = waitSeconds };

    public static BookingEvent Completed(int clinicId, DateTimeOffset at, decimal fee) =>
        New(BookingEventTypes.Completed, clinicId, at, BookingStatus.InConsultation, BookingStatus.Completed) with
        {
            FeeTotal = fee,
        };

    public static BookingEvent Cancelled(int clinicId, DateTimeOffset at) =>
        New(BookingEventTypes.Cancelled, clinicId, at, BookingStatus.Scheduled, BookingStatus.Cancelled);

    public static BookingEvent NoShow(int clinicId, DateTimeOffset at) =>
        New(BookingEventTypes.NoShow, clinicId, at, BookingStatus.Scheduled, BookingStatus.NoShow);

    private static BookingEvent New(
        string type,
        int clinicId,
        DateTimeOffset at,
        BookingStatus? from,
        BookingStatus to
    ) =>
        new(
            EventId: Guid.CreateVersion7(),
            EventType: type,
            SchemaVersion: 1,
            OccurredAtUtc: at,
            ClinicId: clinicId,
            BookingId: 1,
            StatusTo: to,
            StatusFrom: from
        );
}
