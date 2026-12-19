namespace PatientBooking.Api.Application.Abstractions.Identity;

public interface IGoogleTokenValidator
{
    // Null when the ID token is invalid, expired, or issued for another client.
    Task<GoogleIdentity?> ValidateAsync(string idToken);
}
