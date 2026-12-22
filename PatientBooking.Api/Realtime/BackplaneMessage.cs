namespace PatientBooking.Api.Realtime;

// One shape for all three channels; Origin lets an instance skip its own messages.
internal sealed record BackplaneMessage(
    string Origin,
    RealtimeDispatchItem? Item = null,
    string? UserId = null,
    int? ClinicId = null,
    DateOnly? Date = null
);
