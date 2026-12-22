using PatientBooking.Api.Common.Enums;

namespace PatientBooking.Api.Application.Abstractions.Realtime;

// No PII. PatientUserId only routes the message to the patient's connections and is never sent to a client.
public sealed record BookingStateChangedNotification(
    int ClinicId,
    DateOnly Date,
    int BookingId,
    string BookingNumber,
    BookingStatus Status,
    string PatientUserId
);
