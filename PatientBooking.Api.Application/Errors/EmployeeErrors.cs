using System.Globalization;
using Microsoft.AspNetCore.Identity;
using PatientBooking.Api.Common.Results;

namespace PatientBooking.Api.Application.Errors;

internal static class EmployeeErrors
{
    public static NotFoundError ClinicNotFound { get; } = new("employees.clinic-not-found", "Clinic not found.");

    public static NotFoundError AccountNotFound { get; } = new(
        "employees.account-not-found",
        "Employee account not found."
    );

    public static ConflictError ProfileConflict { get; } = new(
        "employees.profile-conflict",
        "Could not create an employee profile. Please try again."
    );

    public static NotFoundError NotFound(int employeeId) =>
        new("employees.not-found", string.Create(CultureInfo.InvariantCulture, $"Employee {employeeId} not found."));

    public static BadRequestError IdentityRejected(IEnumerable<IdentityError> errors) =>
        new("employees.identity-rejected", errors.FirstDescription);
}
