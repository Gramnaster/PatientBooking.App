using System.Globalization;
using PatientBooking.Api.Common.Results;

namespace PatientBooking.Api.Domain;

public static class BookingErrors
{
    public static ForbiddenError PatientProfileMissing { get; } = new(
        "bookings.patient-profile-missing",
        "No patient profile is associated with the current account."
    );

    public static ConflictError CancellationWindowClosed { get; } = new(
        "bookings.cancellation-window-closed",
        "Bookings can only be cancelled at least 6 hours before the appointment."
    );

    public static ConflictError AlreadyCancelled { get; } = new(
        "bookings.already-cancelled",
        "This booking has already been cancelled."
    );

    public static ConflictError SlotUnavailable { get; } = new(
        "bookings.slot-unavailable",
        "This appointment slot is no longer available."
    );

    public static ConflictError ClinicClosed { get; } = new(
        "bookings.clinic-closed",
        "The clinic is closed at the requested appointment time. Try again the next day."
    );

    public static BadRequestError AppointmentInPast { get; } = new(
        "bookings.appointment-in-past",
        "Appointment time must be in the future."
    );

    public static NotFoundError NotFound(int bookingId) =>
        new("bookings.not-found", string.Create(CultureInfo.InvariantCulture, $"Booking {bookingId} not found."));

    public static NotFoundError PatientNotFound(int patientId) =>
        new(
            "bookings.patient-not-found",
            string.Create(CultureInfo.InvariantCulture, $"Patient {patientId} not found.")
        );
}
