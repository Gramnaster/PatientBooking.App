using System.Globalization;
using PatientBooking.Api.Common.Results;

namespace PatientBooking.Api.Domain;

public static class ClinicErrors
{
    public static BadRequestError IncompleteWeek { get; } = new(
        "clinics.operating-hours-incomplete-week",
        "Exactly one entry per day of the week is required."
    );

    public static NotFoundError NotFound(int clinicId) =>
        new("clinics.not-found", string.Create(CultureInfo.InvariantCulture, $"Clinic {clinicId} not found."));

    public static ConflictError NameTaken(string name) =>
        new("clinics.name-taken", $"Clinic with name '{name}' already exists.");

    public static BadRequestError PartialWindow(DayOfWeek day) =>
        new("clinics.operating-hours-partial", $"{day} OpenTime and CloseTime must both be set or both be null.");

    public static BadRequestError WindowOutOfOrder(DayOfWeek day) =>
        new("clinics.operating-hours-out-of-order", $"{day}: OpenTime must be before CloseTime.");
}
