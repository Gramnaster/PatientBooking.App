namespace PatientBooking.Api.Application.Abstractions.Identity;

/// <summary>
/// Boundary check used by RegisterUserDtoValidator, ResetPasswordDtoValidator, CreateEmployeeDtoValidator.
/// Separate from Identity's password length rule, which only checks for
/// password SHAPE, not whether the password is already public knowledge.
/// </summary>
public interface IBreachedPasswordChecker
{
    Task<bool> IsBreachedAsync(string password, CancellationToken ct);
}
