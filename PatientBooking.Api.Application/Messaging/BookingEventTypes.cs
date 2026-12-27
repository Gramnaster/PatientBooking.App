namespace PatientBooking.Api.Application.Messaging;

public static class BookingEventTypes
{
    public const string Topic = "patientbooking.booking-events";

    public const string Created = "booking.created.v1";
    public const string CheckedIn = "booking.checked-in.v1";
    public const string ConsultationStarted = "booking.consultation-started.v1";
    public const string Completed = "booking.completed.v1";
    public const string Cancelled = "booking.cancelled.v1";
    public const string NoShow = "booking.no-show.v1";
}
