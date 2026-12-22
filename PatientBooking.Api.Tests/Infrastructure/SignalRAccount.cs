namespace PatientBooking.Api.Tests.Infrastructure;

// A signed-in user: Client carries its bearer token and a client IP of its own, and targets the primary host.
public sealed record SignalRAccount(string UserId, string Email, string Token, HttpClient Client);
