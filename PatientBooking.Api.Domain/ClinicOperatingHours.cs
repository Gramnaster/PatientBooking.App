using PatientBooking.Api.Common.Results;

namespace PatientBooking.Api.Domain;

public class ClinicOperatingHours(DayOfWeek dayOfWeek, TimeOnly? openTime, TimeOnly? closeTime)
{
    public int Id { get; init; }
    public int ClinicId { get; init; }
    public Clinic? Clinic { get; init; }

    public DayOfWeek DayOfWeek { get; init; } = dayOfWeek;

    // Both null - closed all day. Both set - open/close window for this day.
    public TimeOnly? OpenTime { get; private set; } = openTime;
    public TimeOnly? CloseTime { get; private set; } = closeTime;

    // Null when the window is valid: both times or neither, and open strictly before close.
    public static AppError? Validate(OperatingWindow window)
    {
        if ((window.OpenTime is null) != (window.CloseTime is null))
        {
            return ClinicErrors.PartialWindow(window.DayOfWeek);
        }

        return window.OpenTime is not null && window.OpenTime >= window.CloseTime
            ? ClinicErrors.WindowOutOfOrder(window.DayOfWeek)
            : null;
    }

    // Callers validate the whole week first, so a bad day never leaves the week half-applied.
    internal void SetWindow(OperatingWindow window)
    {
        OpenTime = window.OpenTime;
        CloseTime = window.CloseTime;
    }
}
