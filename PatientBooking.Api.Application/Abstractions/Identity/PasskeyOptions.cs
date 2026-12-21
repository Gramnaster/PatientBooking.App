namespace PatientBooking.Api.Application.Abstractions.Identity;

// WebAuthn options for the browser plus the opaque server-side state that must come back with the credential.
public sealed record PasskeyOptions(string OptionsJson, string State);
