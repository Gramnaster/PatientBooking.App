namespace PatientBooking.Api.Application.Abstractions.Identity;

// The caller of the current request, supplied by the presentation layer.
public interface ICurrentUser
{
    // The "sub" claim (or NameIdentifier), empty when unauthenticated.
    string UserId { get; }

    // Remote client address, null when the connection has none.
    string? IpAddress { get; }

    // Scheme and host of the current request (its web origin); throws outside a request.
    string Origin { get; }
}
